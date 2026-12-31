using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        private static bool TryExecuteCloseAcousticInvestigate(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Squad sq,
            ref SquadBlackboard board,
            bool isBusy,
            float suppression,
            SoldierPersonality personality,
            float now)
        {
            if (isBusy ||
                ai == null ||
                soldier == null ||
                soldier.transform == null ||
                sq == null ||
                sq.Pointer == IntPtr.Zero ||
                ai.HasEnemyAndCanFireAtHim ||
                soldier.isBleeding ||
                suppression >= 15f ||
                soldier.IsRadioman() ||
                soldier.hasSyringe ||
                soldier.IsSquadLeader() ||
                soldier.UsingBipod() ||
                soldier.IsBipodTransitioning() ||
                AiCore.HasAnyHumanPlayerInSquad(sq) ||
                IsSoldierBailedOutVehicleCrew(soldier, sq) ||
                IsPilotOrVehicleCrewPersonality(personality) ||
                IsActivelyHeadingToEmplacement(soldier, now) ||
                !AiCore.CanBotMoveAutonomously(soldier))
            {
                return false;
            }

            if (soldier.IsOnCover() && h != null && now < h.Stance.CoverSettledUntil)
                return false;

            string invFac = h != null ? AiCore.GetCachedFaction(h, now) : AiCore.GetCachedFaction(soldier);
            bool isDefenderRole = IsSquadActivelyDefendingHeldObjective(sq, invFac);
            if (!CoverAndStancePolicy.ShouldAllowCloseAcousticInvestigateFromCover(
                    soldier.IsOnCover(),
                    isDefenderRole,
                    sq.IsEnemyAwareOfThisSquad,
                    board.HasActiveThreat))
            {
                return false;
            }

            if (h != null && h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None && now < h.MoveOverride.ExpireTime)
                return false;

            if (board.AcousticInvestigatorPtr != IntPtr.Zero &&
                board.AcousticInvestigatorPtr != soldier.Pointer &&
                now < board.AcousticInvestigateUntil)
            {
                return false;
            }

            Vector3 myPos = soldier.transform.position;
            string fac = AiCore.GetCachedFaction(soldier);
            if (!VisionPatches.TryGetNearestCloseAcousticThreat(myPos, fac, now, out Vector3 soundPos, out float soundDist, out _))
                return false;

            if (soundDist <= 3.5f || soundDist > 20.0f)
                return false;

            Vector3 toSound = soundPos - myPos;
            toSound.y = 0f;
            float flatMag = toSound.magnitude;
            if (flatMag <= 3.5f)
                return false;

            Vector3 stepDir = toSound / flatMag;
            float peekDist = Mathf.Max(1.0f, flatMag - 3.5f);
            Vector3 peekPos = myPos + stepDir * peekDist;
            float terrY = ResourcesManager.GetTerrainAltitude(peekPos, myPos.y);
            peekPos.y = Mathf.Abs(terrY - myPos.y) <= 4.0f ? terrY : myPos.y;

            board.AcousticInvestigatorPtr = soldier.Pointer;
            board.AcousticInvestigateUntil = now + 6.0f;

            DestinationWithoutCover peekDest = new DestinationWithoutCover(peekPos, SoldierPose.Crouch);
            if (h != null)
            {
                h.Stance.LocalCoverProtectedUntil = now + 5.5f;
                h.Stance.StealthCrouchUntil = Mathf.Max(h.Stance.StealthCrouchUntil, now + 5.5f);
                AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction, peekPos, now + 4.5f);
            }

            AiCore.AssignBotCoverOrDestination(ai, soldier, peekDest.Cast<AiDestination>());
            SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
            soldier.SetAlertedFor(5.0f);
            return true;
        }

        private static void TryAdvanceBoundTowardThreat(
            SoldierAI ai,
            Soldier soldier,
            Squad sq,
            Vector3 myPos,
            Vector3 threatPos,
            Vector3 threatDir,
            float now,
            ref BotGoapPlan plan,
            Vector3 shelterThreatDir = default)
        {
            AiCore.SoldierFastHandles covH = AiCore.GetOrCreateSoldierHandles(soldier);
            if (now < covH.Stance.NextLocalCoverSeekTime)
                return;

            covH.Stance.NextLocalCoverSeekTime = now + 3.0f;

            bool isOnBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
                              AiCore.IsOnBridgeOrNarrowCrossing(myPos);

            // Walking-Pace Friendly Tank Escort: if a friendly tank nearby (<= 17.5m) is rolling forward
            // toward the threat, advance in its sheltered rear-quarter wake using its hull as mobile armor cover!
            if (TryFindTankHullCoverOrEscortSpot(soldier, myPos, threatDir, true, out Vector3 tankSpot, out bool isMovingEscort) &&
                isMovingEscort &&
                (!isOnBridge || AiCore.IsSafeBridgeDeckStep(myPos, tankSpot, out tankSpot)))
            {
                SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                AiCore.MoveBotTowardPosition(ai, soldier, tankSpot, 0f, 1.2f);
                plan.LockUnitCoverChange = true;
                plan.PlanExpireTime = now + 3.8f;
                covH.Emergent.NextPlanTime = Mathf.Max(covH.Emergent.NextPlanTime, now + 2.4f);
                covH.Stance.LocalCoverProtectedUntil = now + 3.8f;
                TankHullCoverUsesCount++;
                GoapPlansExecutedCount++;
                return;
            }

            AiCore.EnsureWorldSnapshot();
            string advFaction = AiCore.GetCachedFaction(covH, now);

            Vector3 shelterDir = AiCore.VecSqrMag(in shelterThreatDir) > 0.01f ? shelterThreatDir : threatDir;
            float cfgSeekRadius = VisionConfig.CoverSeekRadiusMeters != null ? VisionConfig.CoverSeekRadiusMeters.Value : 14.0f;
            CoverAndStancePolicy.ComputeCoverSeekSearchParams(cfgSeekRadius, out _, out float boundSearchRadius, out float maxBoundDist);
            float maxBoundDistSq = maxBoundDist * maxBoundDist;
            var octree = CoverManager.staticCovers;
            CombatCover bestAdvanceCover = null;
            if (octree != null)
            {
                Vector3 searchCenter = myPos + threatDir * Mathf.Clamp(boundSearchRadius * 0.85f, 10.0f, 16.0f);
                var nearby = AiCore.GetNearbyCoversNonAlloc(octree, searchCenter, boundSearchRadius);
                if (nearby != null && nearby.Count > 0)
                {
                    float myDistToThreatSq = (threatPos - myPos).sqrMagnitude;
                    var unreachable = soldier.nonReachableCovers;
                    float bestScore = -999f;
                    IntPtr prevQuery = AiCore.BeginCoverQueryForSoldier(soldier.Pointer);
                    try
                    {
                        int count = nearby.Count;
                        int advStride = AiCore.GetCoverScanParams(count, 40, soldier.Pointer, out int advStart);
                        IntPtr coverCls = AiCore.CombatCoverClassPtr;
                        for (int i = advStart; i < count; i += advStride)
                        {
                            AiDestination dest = nearby[i];
                            if (dest == null || dest.Pointer == IntPtr.Zero)
                                continue;
                            if (unreachable != null && unreachable.Contains(dest))
                                continue;

                            IntPtr destPtr = dest.Pointer;
                            if (TryGetCachedStaticCoverMeta(destPtr, out StaticCoverMeta preAdv))
                            {
                                float preFromMeSq = (preAdv.Pos - myPos).sqrMagnitude;
                                if (preFromMeSq < 5.5f * 5.5f || preFromMeSq > maxBoundDistSq)
                                    continue;
                                float preMaxBoundDeltaY = isOnBridge ? 1.15f : Mathf.Max(2.8f, Mathf.Sqrt(preFromMeSq) * 0.48f);
                                if (Mathf.Abs(preAdv.Pos.y - myPos.y) > preMaxBoundDeltaY)
                                    continue;
                                float preCovDistToThreatSq = (threatPos - preAdv.Pos).sqrMagnitude;
                                if (preCovDistToThreatSq >= myDistToThreatSq - 25.0f || preCovDistToThreatSq < 8.0f * 8.0f)
                                    continue;
                                float preGain = Vector3.Dot(preAdv.Pos - myPos, threatDir);
                                if (preGain < 4.5f || (preGain - Mathf.Sqrt(preFromMeSq) * 0.25f) <= bestScore)
                                    continue;
                            }
                            else if (!AiCore.IsNativePtrAssignableTo(destPtr, coverCls))
                            {
                                continue;
                            }

                            CombatCover cc = dest.TryCast<CombatCover>();
                            if (!AiCore.IsCombatCoverIntact(cc))
                                continue;

                            StaticCoverMeta advMeta = GetOrCacheStaticCoverMeta(cc, destPtr);
                            Vector3 covPos = advMeta.Pos;
                            float dFromMeSq = (covPos - myPos).sqrMagnitude;
                            if (dFromMeSq < 5.5f * 5.5f || dFromMeSq > maxBoundDistSq)
                                continue;

                            float maxBoundDeltaY = isOnBridge ? 1.15f : Mathf.Max(2.8f, Mathf.Sqrt(dFromMeSq) * 0.48f);
                            if (Mathf.Abs(covPos.y - myPos.y) > maxBoundDeltaY)
                                continue;

                            if (covPos.y - myPos.y > 4.0f && !AiCore.IsWalkableHillsideClimb(myPos, covPos))
                                continue;

                            float covDistToThreatSq = (threatPos - covPos).sqrMagnitude;
                            if (covDistToThreatSq >= myDistToThreatSq - 25.0f || covDistToThreatSq < 8.0f * 8.0f)
                                continue;

                            float advanceGain = Vector3.Dot(covPos - myPos, threatDir);
                            if (advanceGain < 4.5f)
                                continue;

                            float score = advanceGain - Mathf.Sqrt(dFromMeSq) * 0.25f;
                            if (score <= bestScore)
                                continue;

                            if (isOnBridge && !AiCore.IsSafeBridgeDeckStep(myPos, covPos, out _))
                                continue;

                            if (AiCore.IsBlindSmokePathHighRisk(covH, myPos, covPos, now, false, false, 0f, out _))
                                continue;

                            bool advHasRadio = sq != null &&
                                               sq.Pointer != IntPtr.Zero &&
                                               _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard advKzBb) &&
                                               advKzBb.IsConnectedToRadioNet;
                            if (EmergentRuntimeBridge.IsPointInKnownKillzone(advFaction, covPos, myPos, advHasRadio, now, out bool advKzHasSh, out Vector3 advKzShPos, out _) &&
                                CommandAndHqPolicy.IsCoverExposedToKillzone(covPos.x, covPos.z, advMeta.FwdFlat.x, advMeta.FwdFlat.z, advMeta.LookWideness, advKzHasSh, advKzShPos.x, advKzShPos.z))
                            {
                                continue;
                            }

                            if (!cc.IsCoverAvailable(shelterDir, advFaction))
                                continue;

                            AiCore.EvaluateCoverSpotCrowding(
                                cc.Pointer,
                                covPos,
                                advFaction,
                                soldier.Pointer,
                                now,
                                checkLiveSoldiers: true,
                                out bool exactResv,
                                out bool hardOverlap,
                                out float nearestFriendlySq);
                            if (exactResv || hardOverlap)
                            {
                                if (exactResv)
                                    AiCore.CoverReservationsBlockedCount++;
                                continue;
                            }

                            CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float advCrowdMult, out _);
                            if (advCrowdMult > 1.0f)
                            {
                                score -= 10.0f;
                                if (score <= bestScore)
                                    continue;
                            }

                            bestScore = score;
                            bestAdvanceCover = cc;
                        }
                    }
                    finally
                    {
                        AiCore.EndCoverQueryForSoldier(prevQuery);
                    }
                }
            }

            if (bestAdvanceCover != null &&
                AiCore.AssignBotCoverOrDestination(ai, soldier, bestAdvanceCover.Cast<AiDestination>()))
            {
                Vector3 advPos = bestAdvanceCover.GetCoverPosition();
                float advDistSq = (advPos - myPos).sqrMagnitude;
                float noProneDur = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(Mathf.Sqrt(advDistSq), true);
                if (noProneDur > 0f)
                    covH.Stance.NoProneUntil = AiCore.Max(covH.Stance.NoProneUntil, now + noProneDur);
                if (soldier.m_pose == SoldierPose.Prone && advDistSq > 1.8f * 1.8f)
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                ApplyDesiredMovingPose(ai, soldier, advDistSq, soldier.GetSuppressionValue());
                plan.LockUnitCoverChange = true;
                plan.HasMoveOverride = advDistSq > 1.8f * 1.8f;
                plan.MoveOverrideDest = advPos;
                plan.PlanExpireTime = now + 5.5f;
                covH.Emergent.NextPlanTime = Mathf.Max(covH.Emergent.NextPlanTime, now + 3.6f);
                covH.Stance.LocalCoverProtectedUntil = now + 5.5f;
                GoapPlansExecutedCount++;
                TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.imMoving, 0.20f);
                return;
            }

            // Bridge Parapet-to-Parapet Forward Bound when staticCovers nodes aren't baked along the bridge span
            if (isOnBridge)
            {
                Vector3 probeAhead = myPos + threatDir * 10.5f;
                if (AiCore.IsSafeBridgeDeckStep(myPos, probeAhead, out Vector3 safeAheadDeck))
                {
                    Vector3 bridgeBoundSpot = safeAheadDeck;
                    if (TryFindBridgeParapetOrPillarSpot(soldier, safeAheadDeck, threatDir, out Vector3 aheadParapet) &&
                        AiCore.IsSafeBridgeDeckStep(myPos, aheadParapet, out Vector3 verifiedParapet))
                    {
                        bridgeBoundSpot = verifiedParapet;
                    }

                    AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, bridgeBoundSpot, advFaction, soldier.Pointer, now, checkLiveSoldiers: true, out _, out bool brHardOverlap, out _);
                    if (brHardOverlap)
                    {
                        Vector3 brSide = new Vector3(-threatDir.z, 0f, threatDir.x);
                        float brSign = ((AiCore.GetDeterministicHash(soldier.Pointer, 419) & 1) == 0) ? 1f : -1f;
                        for (int bLat = 0; bLat < 2; bLat++)
                        {
                            float sideOffset = (bLat == 0 ? brSign : -brSign) * 1.5f;
                            if (AiCore.IsSafeBridgeDeckStep(myPos, bridgeBoundSpot + brSide * sideOffset, out Vector3 shiftedBridge))
                            {
                                AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, shiftedBridge, advFaction, soldier.Pointer, now, checkLiveSoldiers: true, out _, out bool shiftedOverlap, out _);
                                if (!shiftedOverlap)
                                {
                                    bridgeBoundSpot = shiftedBridge;
                                    break;
                                }
                            }
                        }
                    }

                    float bridgeDistSq = (bridgeBoundSpot - myPos).sqrMagnitude;
                    if (bridgeDistSq >= 4.5f * 4.5f &&
                        Vector3.Dot(bridgeBoundSpot - myPos, threatDir) >= 3.5f &&
                        !AiCore.IsBlindSmokePathHighRisk(covH, myPos, bridgeBoundSpot, now, false, false, 0f, out _) &&
                        CommitDestinationWithoutCoverBound(ai, soldier, sq, covH, ref plan, bridgeBoundSpot, bridgeDistSq, 4.8f, 3.2f, now, isShelteredSpot: true))
                    {
                        return;
                    }
                }

                plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 0.85f);
                return;
            }

            // Don't abandon intact, non-exposed cover for bare-ground open bounds unless local directional threat breaks cover,
            // or supported by smoke/pinning/wave far from cap after minimum attacker cover dwell!
            bool onIntactCover = soldier.IsOnCover() &&
                                 !covH.Stance.LastWallSideExposed &&
                                 AiCore.ResolveTargetDestination(covH) == AiCore.CachedDestKind.CombatCover &&
                                 AiCore.IsCombatCoverIntact(covH.CachedCover);
            if (onIntactCover)
            {
                bool localThreatBreak = CheckLocalDirectionalCoverBreakThreat(soldier, covH, now);
                float attackerMinDwell = CoverAndStancePolicy.ComputeAttackerCoverMinDwell(localThreatBreak, GetCoverDisciplineHoldScale());
                bool inAttackerMinDwell = covH.Stance.CoverArrivedTime > 0f &&
                                          (now - covH.Stance.CoverArrivedTime) < attackerMinDwell;
                bool outsideMoveOrderArea = sq != null && !sq.IsInsideMoveOrderArea(myPos);
                SquadBlackboard bndBoard = default;
                bool hasBoard = sq != null && sq.Pointer != IntPtr.Zero && _squadBlackboards.TryGetValue(sq.Pointer, out bndBoard);
                bool smokeOrPin = hasBoard && (now < bndBoard.SmokeActiveUntil || bndBoard.IsThreatBeingPinned(now));
                bool desperate = covH.Emergent.CachedDesperation >= 0.25f;
                bool squadWaveFarFromCap = hasBoard && bndBoard.NearbyFriendlyCount25m >= 3 &&
                                           (threatPos - myPos).sqrMagnitude > 42.0f * 42.0f &&
                                           now >= covH.Stance.CoverSettledUntil &&
                                           !inAttackerMinDwell;
                if (!localThreatBreak && (inAttackerMinDwell || (!outsideMoveOrderArea && !smokeOrPin && !desperate && !squadWaveFarFromCap)))
                {
                    plan.PlanExpireTime = Mathf.Max(plan.PlanExpireTime, now + 2.0f);
                    return;
                }
            }

            // Open-field / hillside forward bound fallback when CoverManager.staticCovers has no cover node 5.5-22m ahead:
            // first probe nearby procedural micro-cover (rubble, low walls, berms), then bound 9.5-12.5m forward
            // along staggered diagonal lanes while steering wide around high-DangerStampRing corpse killzones.
            Vector3 flatFwd = new Vector3(threatDir.x, 0f, threatDir.z);
            if (flatFwd.sqrMagnitude > 0.01f)
            {
                flatFwd.Normalize();
                bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);

                if (!isOnBridge &&
                    !AiCore.HasLowCeilingOverhead(myPos, 5.5f) &&
                    ModCompat.IsEnabled(VisionConfig.EnableProceduralMicroCover, CompatYieldFlags.ProceduralMicroCover) &&
                    now >= covH.Stance.NextMicroCoverProbeTime)
                {
                    covH.Stance.NextMicroCoverProbeTime = now + 6.5f;
                    if (TryFindProceduralMicroCoverSpot(
                            soldier,
                            covH,
                            myPos,
                            flatFwd,
                            threatPos + Vector3.up * 1.4f,
                            hasWater,
                            waterY,
                            allowPropFan: true,
                            soldier.GetSuppressionValue(),
                            now < covH.Vision.UnderFireUntil,
                            ai.HasEnemyAndCanFireAtHim,
                            out Vector3 microBoundPos) &&
                        Vector3.Dot(microBoundPos - myPos, flatFwd) > 1.5f &&
                        (threatPos - microBoundPos).sqrMagnitude >= 9.0f * 9.0f &&
                        !AiCore.IsBlindSmokePathHighRisk(covH, myPos, microBoundPos, now, false, false, 0f, out _) &&
                        CommitDestinationWithoutCoverBound(ai, soldier, sq, covH, ref plan, microBoundPos, (microBoundPos - myPos).sqrMagnitude, 5.0f, 3.2f, now, isShelteredSpot: true))
                    {
                        ProceduralMicroCoversFoundCount++;
                        return;
                    }
                }

                Vector3 flatRight = new Vector3(flatFwd.z, 0f, -flatFwd.x);
                int bHash = AiCore.GetDeterministicHash(soldier.Pointer, 409);
                float latSign = ((bHash & 1) == 0) ? 1f : -1f;
                float boundLen = 9.5f + ((bHash >> 4) & 7) * 0.42f;
                Vector3 waist = myPos + Vector3.up * 0.55f;
                long boundSqId = (sq != null && sq.Pointer != IntPtr.Zero) ? sq.Pointer.ToInt64() : 0L;
                bool boundHasRadio = sq != null &&
                                     sq.Pointer != IntPtr.Zero &&
                                     _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard bndRadio) &&
                                     bndRadio.IsConnectedToRadioNet;

                bool hasBestUncrowded = false;
                Vector3 bestUncrowdedPos = Vector3.zero;
                float bestUncrowdedHarm = float.MaxValue;
                bool hasCrowdedFallback = false;
                Vector3 crowdedFallbackPos = Vector3.zero;

                for (int attempt = 0; attempt < 4; attempt++)
                {
                    float s = (attempt & 1) == 0 ? latSign : -latSign;
                    float fwdFactor = attempt < 2 ? 0.94f : 0.65f;
                    float latFactor = attempt < 2 ? 0.34f : 0.76f;
                    Vector3 bDir = (flatFwd * fwdFactor + flatRight * (latFactor * s)).normalized;
                    if (AiCore.IsMovementBlockedByObstacle(waist, bDir, 2.2f))
                        continue;

                    Vector3 rawCand = myPos + bDir * boundLen;
                    // +/-19.0m vertical window covers full 56.6 deg (normal.y >= 0.55, 12.44 * tan(56.6) = 18.88m)
                    // TerrainCollider climbs/descents AND catches tall hollow 3-story roofs from above while capping non-terrain at +/-2.0m!
                    if (!AiCore.TrySnapWalkableGroundProbe(myPos, rawCand, 19.0f, 38.0f, 0.55f, 2.0f, hasWater, waterY, out Vector3 openBoundPos))
                        continue;
                    if (AiCore.IsPositionUnderground(openBoundPos, 0.5f) || !AiCore.IsWalkableHillsideClimb(myPos, openBoundPos))
                        continue;
                    if ((threatPos - openBoundPos).sqrMagnitude < 9.0f * 9.0f)
                        continue;
                    if (AiCore.TryGetNearbyKnownMine(openBoundPos, 4.0f, false, out _))
                        continue;
                    if (AiCore.IsBlindSmokePathHighRisk(covH, myPos, openBoundPos, now, false, false, 0f, out _))
                        continue;

                    AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, openBoundPos, advFaction, soldier.Pointer, now, checkLiveSoldiers: true, out _, out bool boundHardOverlap, out _);
                    if (boundHardOverlap)
                    {
                        if (!hasCrowdedFallback)
                        {
                            hasCrowdedFallback = true;
                            crowdedFallbackPos = openBoundPos;
                        }
                        continue;
                    }

                    float spotHarm = EmergentRuntimeBridge.EvaluateSpotProjectedHarm(
                        advFaction,
                        openBoundPos,
                        myPos,
                        boundSqId,
                        boundHasRadio,
                        now);
                    if (EmergentRuntimeBridge.IsPointInKnownKillzone(advFaction, openBoundPos, myPos, boundHasRadio, now, out _, out _, out _))
                        spotHarm += 0.85f;
                    if (!hasBestUncrowded || spotHarm < bestUncrowdedHarm)
                    {
                        hasBestUncrowded = true;
                        bestUncrowdedPos = openBoundPos;
                        bestUncrowdedHarm = spotHarm;
                    }
                    if (spotHarm < 0.20f)
                        break;
                }

                if (hasBestUncrowded &&
                    CommitDestinationWithoutCoverBound(ai, soldier, sq, covH, ref plan, bestUncrowdedPos, (bestUncrowdedPos - myPos).sqrMagnitude, 4.6f, 3.0f, now, isShelteredSpot: false))
                {
                    return;
                }

                if (hasCrowdedFallback &&
                    CommitDestinationWithoutCoverBound(ai, soldier, sq, covH, ref plan, crowdedFallbackPos, (crowdedFallbackPos - myPos).sqrMagnitude, 4.6f, 3.0f, now, isShelteredSpot: false))
                {
                    return;
                }
            }

            plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 0.85f);
        }

        private static bool CommitDestinationWithoutCoverBound(
            SoldierAI ai,
            Soldier soldier,
            Squad sq,
            AiCore.SoldierFastHandles covH,
            ref BotGoapPlan plan,
            Vector3 boundPos,
            float boundDistSq,
            float protectDuration,
            float nextPlanDelay,
            float now,
            bool isShelteredSpot = false)
        {
            DestinationWithoutCover boundDest = new DestinationWithoutCover(boundPos, SoldierPose.Crouch);
            if (!AiCore.AssignBotCoverOrDestination(ai, soldier, boundDest.Cast<AiDestination>()))
                return false;

            covH.Stance.NoCoverDestIsSheltered = isShelteredSpot;

            if (soldier.m_pose == SoldierPose.Prone && boundDistSq > 1.8f * 1.8f)
                SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
            ApplyDesiredMovingPose(ai, soldier, boundDistSq, soldier.GetSuppressionValue());
            plan.LockUnitCoverChange = true;
            plan.HasMoveOverride = true;
            plan.MoveOverrideDest = boundPos;
            plan.PlanExpireTime = now + protectDuration;
            covH.Emergent.NextPlanTime = Mathf.Max(covH.Emergent.NextPlanTime, now + nextPlanDelay);
            covH.Stance.LocalCoverProtectedUntil = now + protectDuration;
            GoapPlansExecutedCount++;
            TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.imMoving, 0.20f);
            return true;
        }

        private static void HandleActiveCasualtyCarryTick(SoldierAI ai, Soldier soldier, IntPtr ptr, float now)
        {
            if (soldier == null)
                return;

            Vector3 myPos = soldier.transform != null ? soldier.transform.position : Vector3.zero;
            AiCore.SoldierFastHandles dragH = AiCore.GetOrCreateSoldierHandles(soldier);
            CasualtyDragState activeDrag = dragH != null ? dragH.Goap.CasualtyDrag : default;
            bool hasState = activeDrag.DragEndTime > 0f || activeDrag.Patient != null;
            Soldier carried = soldier.carryData != null ? soldier.carryData.carriedSoldier : activeDrag.Patient;

            bool stalled = false;
            if (hasState)
            {
                if (activeDrag.StallAnchorTime <= 0f || (myPos - activeDrag.StallAnchorPos).sqrMagnitude > 0.75f * 0.75f)
                {
                    activeDrag.StallAnchorPos = myPos;
                    activeDrag.StallAnchorTime = now;
                }
                else if ((now - activeDrag.StallAnchorTime) >= 3.0f)
                {
                    stalled = true;
                }
            }

            bool nearbyMedicOrCloseEnemy = false;
            bool closeEnemyAbort = false;
            SoldierPersonality carrierPers = GetPersonality(soldier);
            bool carrierIsMedic = (soldier.IsMedic() || AiCore.IsMedicSoldierOrPersonality(soldier, carrierPers)) && soldier.hasSyringe;
            string myFaction = AiCore.GetCachedFaction(soldier);
            if (!string.IsNullOrEmpty(myFaction))
            {
                AiCore.EnsureWorldSnapshot();
                var soldiers = AiCore.WorldSoldiers;
                int count = AiCore.WorldSoldierCount;
                for (int i = 0; i < count; i++)
                {
                    ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                    if (sSnap.Ptr == ptr || sSnap.HasSurrendered || sSnap.IsInjured || sSnap.IsOnVehicle)
                        continue;

                    float dSq = (sSnap.Pos - myPos).sqrMagnitude;
                    if (AiCore.AreSameSideFactions(myFaction, sSnap.Faction))
                    {
                        bool isOtherMedic = sSnap.IsMedic || (sSnap.IsPlayer && sSnap.Ref != null && sSnap.Ref.hasSyringe);
                        if (!carrierIsMedic && isOtherMedic && dSq <= 11.0f * 11.0f)
                        {
                            nearbyMedicOrCloseEnemy = true;
                            break;
                        }
                    }
                    else if (AiCore.AreEnemyFactions(myFaction, sSnap.Faction) && dSq <= 16.0f * 16.0f)
                    {
                        nearbyMedicOrCloseEnemy = true;
                        closeEnemyAbort = true;
                        break;
                    }
                }
            }

            float dropSupp = soldier.GetSuppressionValue();
            bool visEnemyCloseAbort = ai != null && (ai.HasEnemyAndCanFireAtHim || (ai.visibleTarget != null && ai.distFromTarget <= 20.0f));
            bool combatAbort = closeEnemyAbort || visEnemyCloseAbort || dropSupp >= (carrierIsMedic ? 20.0f : 28.0f);
            bool reachedDrop = hasState && (myPos - activeDrag.DropSpot).sqrMagnitude <= 2.6f * 2.6f;

            bool shouldDrop = !ModCompat.IsEnabled(VisionConfig.EnableBuddyCasualtyDragging, CompatYieldFlags.BuddyCasualtyDragging) ||
                              !hasState ||
                              carried == null ||
                              carried.IsDead ||
                              !carried.IsInjured ||
                              now >= activeDrag.DragEndTime ||
                              reachedDrop ||
                              stalled ||
                              nearbyMedicOrCloseEnemy ||
                              soldier.isBleeding ||
                              soldier.IsInjured ||
                              combatAbort;

            if (shouldDrop)
            {
                // Unconditional release: never skip CarryBodySynched(null) due to RPC budget contention,
                // otherwise the patient remains locked in pat.IsCarried() and medics cannot heal them!
                soldier.CarryBodySynched(null);
                if (dragH != null)
                {
                    dragH.Goap.CasualtyDrag = new CasualtyDragState { NextScanTime = activeDrag.NextScanTime };
                    AiCore.ClearBotMoveOverride(dragH, AiCore.BotMoveOverrideKind.CasualtyDrag);
                }
                if (carrierIsMedic &&
                    !stalled &&
                    !combatAbort &&
                    !soldier.isBleeding &&
                    !soldier.IsInjured &&
                    carried != null &&
                    !carried.IsDead &&
                    carried.IsInjured &&
                    ai != null &&
                    (!AiCore.AreEnemyFactions(myFaction, AiCore.GetCachedFaction(carried)) ||
                     IsMedicConfidentlySafeToHealEnemy(ai, soldier, dragH, carried, now)))
                {
                    if (dragH != null)
                    {
                        dragH.Goap.CasualtyDrag = new CasualtyDragState { NextScanTime = now + 8.0f };
                        dragH.Goap.DefensiveMedicReturnCoverUntil = now + 12.0f;
                    }
                    MedicHealingDestination healDest = new MedicHealingDestination(carried, soldier);
                    AiCore.AssignBotCoverOrDestination(ai, soldier, healDest.Cast<AiDestination>(), requestImmediatePath: true);
                }
                else if (ai != null && soldier.transform != null)
                {
                    Vector3 clearStep = myPos - soldier.transform.forward * 2.4f;
                    AiCore.MoveBotTowardPosition(ai, soldier, clearStep, 0.8f, 1.8f);
                }
                return;
            }

            if (dragH != null)
                dragH.Goap.CasualtyDrag = activeDrag;
            if (ai != null)
            {
                SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.BandagingOrStabilize);
                AiCore.MoveBotTowardPosition(ai, soldier, activeDrag.DropSpot, 1.4f, 2.6f);
            }
        }

        internal static bool IsBuddyDragRescuerEligible(
            SoldierAI ai,
            Soldier soldier,
            bool isMedicCoverDrag,
            bool smokeActive,
            float suppression,
            float visDist,
            float rawHarmNow,
            out float maxDragRadius)
        {
            maxDragRadius = 10.0f;
            if (!ModCompat.IsEnabled(VisionConfig.EnableBuddyCasualtyDragging, CompatYieldFlags.BuddyCasualtyDragging) || soldier == null)
                return false;

            if (soldier.IsCarryingBody())
            {
                maxDragRadius = 14.0f;
                return true;
            }

            if (soldier.isBleeding || soldier.IsSquadLeader() || soldier.IsRadioman() || soldier.carryData != null)
                return false;

            SoldierPersonality pers = GetPersonality(soldier);
            bool hasVisibleTarget = ai != null && ai.visibleTarget != null && ai.visibleTarget.Pointer != IntPtr.Zero;

            if (isMedicCoverDrag)
            {
                if (rawHarmNow >= 0.58f ||
                    suppression >= (smokeActive ? 34f : 26f) ||
                    (ai != null && ai.HasEnemyAndCanFireAtHim && visDist <= 24.0f) ||
                    (hasVisibleTarget && visDist <= 24.0f))
                {
                    return false;
                }
                maxDragRadius = 10.0f;
                return true;
            }

            if (soldier.IsMedic() || AiCore.IsMedicSoldierOrPersonality(soldier, pers))
                return false;

            FactionCommandProfile factionProfile = GetFactionCommandProfile(soldier.faction);
            float comradeMult = Mathf.Max(0.55f, factionProfile.ComradeAidAndDragMult);
            float maxDragSupp = smokeActive
                ? Mathf.Clamp(30f / comradeMult, 20f, 36f)
                : Mathf.Clamp(18f / comradeMult, 12f, 24f);
            bool unsafeVisEnemy = ai != null &&
                                  (ai.HasEnemyAndCanFireAtHim ||
                                   (hasVisibleTarget && (!soldier.IsOnCover() ? visDist <= 24.0f : visDist <= 14.0f)));
            if (suppression >= maxDragSupp || unsafeVisEnemy)
                return false;

            maxDragRadius = Mathf.Clamp(11.0f / comradeMult, 8.5f, 14.0f);
            return true;
        }

        internal static Soldier FindBestDragCasualtyCandidate(
            Soldier soldier,
            Squad sq,
            Vector3 myPos,
            float maxDragRadius,
            bool isMedicCoverDrag,
            Soldier preferredPatient,
            out bool isSameSquad)
        {
            isSameSquad = false;
            if (soldier == null)
                return null;

            string myFac = AiCore.GetCachedFaction(soldier);
            if (string.IsNullOrEmpty(myFac))
                return null;

            IntPtr myPtr = soldier.Pointer;
            IntPtr mySqPtr = sq != null ? sq.Pointer : IntPtr.Zero;
            float maxDistSq = maxDragRadius * maxDragRadius;

            if (isMedicCoverDrag && preferredPatient != null)
            {
                if (preferredPatient.Pointer != IntPtr.Zero &&
                    preferredPatient.Pointer != myPtr &&
                    !preferredPatient.IsDead &&
                    preferredPatient.IsInjured &&
                    !preferredPatient.IsOnVehicle() &&
                    !preferredPatient.IsCarried() &&
                    !preferredPatient.IsOnCover() &&
                    preferredPatient.transform != null)
                {
                    Vector3 pPos = preferredPatient.transform.position;
                    if (Mathf.Abs(pPos.y - myPos.y) <= 2.2f && (pPos - myPos).sqrMagnitude <= maxDistSq)
                    {
                        isSameSquad = mySqPtr != IntPtr.Zero && preferredPatient.joinedSquad != null && preferredPatient.joinedSquad.Pointer == mySqPtr;
                        return preferredPatient;
                    }
                }
                return null;
            }

            AiCore.EnsureWorldSnapshot(0.35f);
            Soldier bestPatient = null;
            float bestRankSq = float.MaxValue;
            int injCount = AiCore.WorldInjuredSoldierCount;
            var injured = AiCore.WorldInjuredSoldiers;
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;

            for (int i = 0; i < injCount; i++)
            {
                ref var candSnap = ref injured[i];
                Soldier cand = candSnap.Ref;
                if (candSnap.Ptr == IntPtr.Zero || candSnap.Ptr == myPtr || cand == null)
                    continue;
                if (!AiCore.AreSameSideFactions(myFac, candSnap.Faction))
                    continue;
                if (cand.IsDead || !cand.IsInjured || cand.IsOnVehicle() || cand.IsCarried() || cand.IsOnCover())
                    continue;

                Vector3 cPos = candSnap.Pos;
                if (Mathf.Abs(cPos.y - myPos.y) > 2.2f)
                    continue;

                float dSq = (cPos - myPos).sqrMagnitude;
                if (dSq > maxDistSq)
                    continue;

                if (!isMedicCoverDrag)
                {
                    bool medicNearPatient = false;
                    for (int m = 0; m < solCount; m++)
                    {
                        ref var mSnap = ref soldiers[m];
                        if (mSnap.Ptr == IntPtr.Zero || mSnap.IsInjured || mSnap.IsOnVehicle)
                            continue;
                        if (!(mSnap.IsMedic || (mSnap.IsPlayer && mSnap.Ref != null && mSnap.Ref.hasSyringe)))
                            continue;
                        if (AiCore.AreSameSideFactions(myFac, mSnap.Faction) && (mSnap.Pos - cPos).sqrMagnitude <= 6.0f * 6.0f)
                        {
                            medicNearPatient = true;
                            break;
                        }
                    }
                    if (medicNearPatient)
                        continue;
                }

                bool sameSq = mySqPtr != IntPtr.Zero && candSnap.SquadPtr == mySqPtr;
                float rankSq = sameSq ? (dSq * 0.55f) : dSq;
                if (rankSq < bestRankSq)
                {
                    bestRankSq = rankSq;
                    bestPatient = cand;
                    isSameSquad = sameSq;
                }
            }

            return bestPatient;
        }

        private static bool TryExecuteBuddyCasualtyDrag(
            SoldierAI ai,
            Soldier soldier,
            Squad sq,
            ref SquadBlackboard board,
            Vector3 myPos,
            float now,
            Soldier preferredPatient = null,
            bool isMedicCoverDrag = false,
            float visDist = 999f,
            float suppression = 0f,
            float rawHarmNow = 0f)
        {
            if (ai == null || soldier == null)
                return false;

            IntPtr ptr = soldier.Pointer;

            // 1. If already carrying a casualty, drag them to the sheltered drop spot or hand off to MedicHeal
            if (soldier.IsCarryingBody())
            {
                HandleActiveCasualtyCarryTick(ai, soldier, ptr, now);
                return true;
            }

            if (!IsBuddyDragRescuerEligible(ai, soldier, isMedicCoverDrag, now < board.SmokeActiveUntil, suppression, visDist, rawHarmNow, out float maxDragRadius))
                return false;

            // Prevent multiple squadmates from simultaneously walking over to drag a casualty in the same squad
            if (now < board.DragClaimUntil && board.DragRescuerPtr != IntPtr.Zero && board.DragRescuerPtr != ptr)
                return false;

            AiCore.SoldierFastHandles dragH = AiCore.GetOrCreateSoldierHandles(soldier);
            CasualtyDragState dragState = dragH != null ? dragH.Goap.CasualtyDrag : default;
            if (now < dragState.NextScanTime)
                return false;

            dragState.NextScanTime = now + 3.2f;
            if (dragH != null)
                dragH.Goap.CasualtyDrag = dragState;

            if (!board.HasActiveThreat && !isMedicCoverDrag)
                return false;

            Soldier bestPatient = FindBestDragCasualtyCandidate(soldier, sq, myPos, maxDragRadius, isMedicCoverDrag, preferredPatient, out _);
            if (bestPatient == null || bestPatient.transform == null)
                return false;

            Vector3 bestPatientPos = bestPatient.transform.position;
            float bestDistSq = (bestPatientPos - myPos).sqrMagnitude;

            Soldier squadMedic = null;
            Vector3 squadMedicPos = Vector3.zero;
            if (!isMedicCoverDrag && sq != null && sq.units != null)
            {
                int uCount = sq.units.Count;
                for (int i = 0; i < uCount; i++)
                {
                    Soldier u = sq.units[i];
                    if (u != null && u.IsAlive && u.IsMedic() && !u.IsInjured && u.transform != null)
                    {
                        squadMedic = u;
                        squadMedicPos = u.transform.position;
                        break;
                    }
                }
            }

            board.DragRescuerPtr = ptr;
            board.DragPatientPtr = bestPatient.Pointer;
            board.DragClaimUntil = now + 4.5f;

            Vector3 threatDir = (board.HasActiveThreat && board.ThreatDirection.sqrMagnitude > 0.01f)
                ? board.ThreatDirection
                : (soldier.transform != null ? soldier.transform.forward : Vector3.forward);

            Vector3 dropSpot;
            if (!isMedicCoverDrag && squadMedic != null && (squadMedicPos - bestPatientPos).sqrMagnitude <= 14.0f * 14.0f)
            {
                dropSpot = squadMedicPos - threatDir * 1.8f;
            }
            else if (!TryFindShelteredSideOfWall(bestPatientPos, threatDir, soldier.transform.root, out dropSpot))
            {
                dropSpot = bestPatientPos - threatDir * (isMedicCoverDrag ? 4.5f : 5.5f);
            }

            if (bestDistSq <= 2.35f * 2.35f)
            {
                if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.40f))
                {
                    soldier.SetGunTriggerPressed(false);
                    soldier.CarryBodySynched(bestPatient);
                    dragState.Patient = bestPatient;
                    dragState.DropSpot = dropSpot;
                    dragState.DragEndTime = now + 7.0f;
                    dragState.NextScanTime = now + 18.0f;
                    dragState.StallAnchorPos = myPos;
                    dragState.StallAnchorTime = now;
                    if (dragH != null)
                    {
                        dragH.Goap.CasualtyDrag = dragState;
                        AiCore.SetBotMoveOverride(dragH, AiCore.BotMoveOverrideKind.CasualtyDrag, dropSpot, dragState.DragEndTime);
                    }
                    if (soldier.HasDestinationAssigned && soldier.targetDestination != null && soldier.targetDestination.TryCast<MedicHealingDestination>() != null)
                    {
                        soldier.targetDestination = null;
                        AiCore.InvalidateTargetDestinationCache(soldier);
                    }
                    SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.BandagingOrStabilize);
                    AiCore.MoveBotTowardPosition(ai, soldier, dropSpot, 1.4f, 2.6f);
                    CasualtiesDraggedCount++;
                    GoapPlansExecutedCount++;
                    TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.imMoving, 0.25f);
                    if (VisionConfig.DebugLogging.Value)
                    {
                        SoldierPersonality pers = GetPersonality(soldier);
                        AiCore.LogDebug(
                            "CasualtyDrag",
                            $"{soldier.faction} {pers} dragging wounded {(isMedicCoverDrag ? "patient to shelter for safe healing" : "comrade out of fire line")}.",
                            3.0f);
                    }
                    return true;
                }
                return false;
            }

            ApplyDesiredMovingPose(ai, soldier, bestDistSq, soldier.GetSuppressionValue());

            AiCore.MoveBotTowardPosition(ai, soldier, bestPatientPos, 1.15f, 2.6f);
            dragState.NextScanTime = now + 0.45f;
            if (dragH != null)
                dragH.Goap.CasualtyDrag = dragState;
            return true;
        }

    }
}
