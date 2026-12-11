using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        public static int ProceduralMicroCoversFoundCount;
        public static int InfantryHvtSwitchesCount;
        public static int CoverSettledHoldsCount;

        private static readonly float[] _microCoverFanAngles = { -30f, 30f, -65f, 65f, -105f, 105f };
        private static int _microCoverBudgetFrame = -1;
        private static int _microCoverCallsThisFrame;

        internal static bool ShouldBypassPoseLockForTransition(
            bool forceImmediate,
            bool isBleeding,
            SoldierPose curPose,
            SoldierPose desiredPose,
            bool wantsToMove,
            float suppression,
            bool inCombatCrouchLock)
        {
            if (forceImmediate)
                return true;

            if (inCombatCrouchLock && curPose == SoldierPose.Crouch && desiredPose == SoldierPose.Idle)
                return false;

            if (isBleeding && desiredPose >= SoldierPose.Crouch)
                return true;

            if (curPose == SoldierPose.Prone && wantsToMove && desiredPose < SoldierPose.Prone)
                return true;

            if (curPose == SoldierPose.Idle && desiredPose >= SoldierPose.Crouch && !wantsToMove && suppression >= 25.0f)
                return true;

            return false;
        }

        internal static bool HasCommittedOrSettledCoverDestination(
            bool isOnCover,
            bool hasNoCoverDest,
            bool hasIntactCombatCover,
            bool isWithinLocalProtectWindow,
            float distToDestSq,
            bool isMovingOrPathing)
        {
            if (isOnCover)
                return true;

            if (hasNoCoverDest &&
                isWithinLocalProtectWindow &&
                (distToDestSq <= 2.4f * 2.4f || (isMovingOrPathing && distToDestSq <= 18.0f * 18.0f)))
            {
                return true;
            }

            if (hasIntactCombatCover &&
                isWithinLocalProtectWindow &&
                isMovingOrPathing &&
                distToDestSq <= 22.0f * 22.0f)
            {
                return true;
            }

            return false;
        }

        // =====================================================================
        // Synchronized Bot Stance, Cover Seeking & Gunner Bipod Wall Mount
        // =====================================================================
        private static void SetBotPose(SoldierAI ai, Soldier soldier, SoldierPose pose, bool forceImmediate = false)
        {
            if (!AiCore.IsUnityAlive(ai) || !AiCore.IsUnityAlive(soldier) || AiCore.IsSoldierInVehicleOrTransition(soldier))
                return;

            float now = AiCore.FastTime;
            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            SoldierPose curPose = soldier.m_pose;
            bool isMoving = AiCore.IsMovingFast(sh, ai, now);

            // Fast-path when already in desired non-prone pose to avoid allocating soldier.Params wrapper on redundant calls
            if (!forceImmediate && pose != SoldierPose.Prone && curPose == pose)
            {
                ai.actualPose = pose;
                if (pose == SoldierPose.Crouch &&
                    !isMoving &&
                    (AiCore.HasEnemyAndCanFireAtHimFast(ai) || AiCore.GetSuppressionFast(soldier) >= 8f))
                {
                    float lockUntil = now + 3.5f;
                    if (sh != null && lockUntil > sh.Stance.CombatCrouchLockUntil)
                        sh.Stance.CombatCrouchLockUntil = lockUntil;
                }
                return;
            }

            if (AiCore.UsingBipodFast(soldier) || AiCore.IsBipodTransitioningFast(soldier) || (!forceImmediate && !AiCore.CanBotChangePoseAutonomously(soldier)))
            {
                ai.actualPose = curPose;
                return;
            }

            bool wantsToMove = isMoving || HasActiveEscapeOrMoveIntent(ai, soldier, sh, now);
            bool inBodyAnim = soldier.isInBodyAnimation;

            if (pose == SoldierPose.Idle &&
                curPose != SoldierPose.Idle &&
                (soldier.isInHandsAnimation || AiCore.IsReloadingFast(soldier) || inBodyAnim))
            {
                if (curPose == SoldierPose.Prone && wantsToMove)
                {
                    if (!inBodyAnim && now >= soldier.stopHandsAnim_end)
                    {
                        // Allow moving prone bots to rise to Crouch while reloading / finishing non-locking hands anims
                        pose = SoldierPose.Crouch;
                    }
                    else
                    {
                        // Native Soldier.SetPose blocks leaving Prone while stopHandsAnim_end is active;
                        // queue Crouch on actualPose so Soldier.Move lifts him the exact frame it finishes.
                        ai.actualPose = SoldierPose.Crouch;
                        if (sh != null)
                        {
                            sh.Stance.NextStandLiftAttemptTime = AiCore.Max(now + 0.25f, soldier.stopHandsAnim_end);
                        }
                        return;
                    }
                }
                else
                {
                    ai.actualPose = curPose;
                    return;
                }
            }

            bool isBleeding = soldier.isBleeding;
            float stopHandsAnimEnd = soldier.stopHandsAnim_end;
            bool isActivelyBandaging = sh != null &&
                                       now < sh.Stance.BandageLowPoseUntil &&
                                       (isBleeding || stopHandsAnimEnd > now);
            if (sh != null && sh.Stance.BandageLowPoseUntil > 0f && !isBleeding && now >= stopHandsAnimEnd)
            {
                sh.Stance.BandageLowPoseUntil = 0f;
            }
            if (isActivelyBandaging && pose == SoldierPose.Idle && !soldier.IsJumping())
            {
                pose = isMoving
                    ? SoldierPose.Crouch
                    : (sh.Stance.BandageTargetPose >= SoldierPose.Crouch ? sh.Stance.BandageTargetPose : SoldierPose.Crouch);
            }

            // Never slam a fleeing or actively moving bot into Prone, even when bleeding
            if (pose == SoldierPose.Prone && wantsToMove)
            {
                pose = SoldierPose.Crouch;
            }

            // Indoor Ceiling & Bridge Prone Prevention + NoProneUntil guard:
            // prevent slamming NoProneUntil-locked bots into Prone (avoids Crouch<->Prone loops).
            if (pose == SoldierPose.Prone && !isBleeding)
            {
                if (sh != null && now < sh.Stance.NoProneUntil)
                {
                    pose = SoldierPose.Crouch;
                }
                else
                {
                    Vector3 feetPos = sh != null && AiCore.IsUnityAlive(sh.Tr)
                        ? AiCore.GetCachedPosition(sh, AiCore.FastFrameCount)
                        : AiCore.FastGetPosition(soldier.transform);
                    if (VisionConfig.EnableIndoorCeilingPronePrevention.Value &&
                        AiCore.HasLowCeilingOverhead(feetPos, 3.0f))
                    {
                        pose = SoldierPose.Crouch;
                        if (sh != null)
                        {
                            sh.Stance.NoProneUntil = now + 10.0f;
                            if (now >= sh.Stance.NextIndoorCeilingCountTime)
                            {
                                sh.Stance.NextIndoorCeilingCountTime = now + 5.0f;
                                IndoorPronePreventedCount++;
                                if (VisionConfig.DebugLogging.Value)
                                {
                                    AiCore.LogDebug("CeilingCrouch", $"{soldier.faction} indoor soldier kept in Crouch instead of Prone beneath low ceiling.");
                                }
                            }
                        }
                    }
                    else if (VisionConfig.EnableBridgeCrossingDiscipline.Value &&
                             AiCore.IsOnBridgeOrNarrowCrossing(feetPos))
                    {
                        pose = SoldierPose.Crouch;
                        if (sh != null)
                        {
                            sh.Stance.NoProneUntil = now + 4.0f;
                        }
                    }
                }
            }

            bool hasEnemyFire = AiCore.HasEnemyAndCanFireAtHimFast(ai);
            if (pose >= SoldierPose.Crouch &&
                !isMoving &&
                (hasEnemyFire || AiCore.GetSuppressionFast(soldier) >= 8f))
            {
                if (sh != null)
                {
                    float lockUntil = now + 3.5f;
                    if (lockUntil > sh.Stance.CombatCrouchLockUntil)
                    {
                        sh.Stance.CombatCrouchLockUntil = lockUntil;
                    }
                }
            }

            if (curPose == pose)
            {
                ai.actualPose = pose;
                return;
            }

            bool blockCombativeStandOverride = pose == SoldierPose.Idle &&
                                               curPose >= SoldierPose.Crouch &&
                                               !(curPose == SoldierPose.Prone && wantsToMove) &&
                                               hasEnemyFire &&
                                               !AiCore.IsChargingFast(sh, now) &&
                                               !soldier.IsJumping() &&
                                               sh != null &&
                                               now < sh.Stance.PoseLockUntil;

            bool inCombatCrouchLock = sh != null && now < sh.Stance.CombatCrouchLockUntil;
            bool isUrgentTransition = !blockCombativeStandOverride &&
                                      ShouldBypassPoseLockForTransition(
                                          forceImmediate,
                                          isBleeding,
                                          curPose,
                                          pose,
                                          wantsToMove,
                                          AiCore.GetSuppressionFast(soldier),
                                          inCombatCrouchLock);

            if (!isUrgentTransition && sh != null)
            {
                if (inBodyAnim || now < sh.Stance.PoseLockUntil)
                {
                    ai.actualPose = curPose;
                    return;
                }
            }

            ai.actualPose = pose;
            soldier.SetPose(pose, true, false, 0.2f);
            SoldierPose afterPose = soldier.m_pose;

            // Native Soldier.SetPose (0x180767A70) checks 0.8m upward clearance for Prone -> Idle
            // but only 0.4m for Prone -> Crouch. If Prone -> Idle silently aborted under an overhang,
            // trench beam, branch, or steep bank, fall back to Crouch instead of belly-crawling.
            if (curPose == SoldierPose.Prone && pose == SoldierPose.Idle && afterPose == SoldierPose.Prone)
            {
                ai.actualPose = SoldierPose.Crouch;
                soldier.SetPose(SoldierPose.Crouch, true, false, 0.2f);
                afterPose = soldier.m_pose;
            }

            if (sh != null)
            {
                if (afterPose != curPose)
                {
                    sh.Stance.PoseLockUntil = now + 2.8f;
                    sh.Stance.NextStandLiftAttemptTime = 0f;
                    if (curPose == SoldierPose.Prone && afterPose < SoldierPose.Prone && wantsToMove)
                    {
                        sh.Stance.NoProneUntil = AiCore.Max(sh.Stance.NoProneUntil, now + 4.5f);
                    }
                    if (afterPose > curPose)
                    {
                        sh.Stance.NextWallCheckTime = 0f;
                    }
                }
                else if (pose < curPose)
                {
                    // Upward lift silently failed (stopHandsAnim_end or tight < 0.4m overhead obstruction).
                    // Do not stamp PoseLockUntil for 2.8s; throttle 60 Hz retries briefly instead.
                    sh.Stance.NextStandLiftAttemptTime = AiCore.Max(now + 0.25f, stopHandsAnimEnd);
                    if (curPose == SoldierPose.Prone && wantsToMove)
                    {
                        ai.actualPose = SoldierPose.Crouch;
                    }
                }
            }
        }

        internal static SoldierPose GetPreferredBandagePose(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (soldier == null)
                return SoldierPose.Crouch;

            Vector3 pos = (h != null && h.Tr != null)
                ? h.Tr.position
                : (soldier.transform != null ? soldier.transform.position : Vector3.zero);

            bool forceCrouchForEnv = (h != null && now < h.Stance.NoProneUntil) ||
                                     (VisionConfig.EnableBridgeCrossingDiscipline.Value && AiCore.IsOnBridgeOrNarrowCrossing(pos)) ||
                                     (VisionConfig.EnableIndoorCeilingPronePrevention.Value && AiCore.HasLowCeilingOverhead(pos, 3.0f)) ||
                                     (AiCore.TryGetActiveWaterLevel(out float waterY) && pos.y <= waterY + 0.55f);
            if (forceCrouchForEnv)
                return SoldierPose.Crouch;

            if (soldier.IsOnCover() && soldier.GetSuppressionValue() < 48f)
                return SoldierPose.Crouch;

            return SoldierPose.Prone;
        }

        internal static void ApplyBandageLowPose(SoldierAI ai, Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (ai == null || soldier == null || !AiCore.IsLocallyOwnedBot(soldier) || AiCore.IsSoldierInVehicleOrTransition(soldier))
                return;

            SoldierPose pose = GetPreferredBandagePose(soldier, h, now);
            if (h != null)
            {
                h.Stance.BandageTargetPose = pose;
                float lowUntil = now + 4.35f;
                if (lowUntil > h.Stance.BandageLowPoseUntil)
                    h.Stance.BandageLowPoseUntil = lowUntil;
            }

            if (!soldier.IsOnCover() && (ai.IsMoving() || ai.HasPath || ai.moveDirectlyToward_end > now))
                ai.Stop(true);

            SetBotPose(ai, soldier, pose, forceImmediate: true);
        }

        internal static Vector3 GetCachedMoveEndpoint(AiCore.SoldierFastHandles h, SoldierAI ai, Soldier soldier, out int nodesCount)
        {
            int frame = AiCore.FastFrameCount;
            float now = AiCore.FastTime;
            bool hasPath = !ReferenceEquals(ai, null) && AiCore.HasPathFast(ai);

            if (h != null &&
                (h.LastEndpointFrame == frame ||
                 (now < h.NextEndpointCheckTime && (hasPath == (h.CachedNodesCount >= 0)))))
            {
                nodesCount = h.CachedNodesCount;
                return h.CachedEndpoint;
            }

            Vector3 ep;
            int nc = -1;
            if (hasPath)
            {
                var p = AiCore.GetCachedAiPath(h, ai);
                if (!ReferenceEquals(p, null) && p.Pointer != IntPtr.Zero)
                {
                    ep = p.destination;
                    int fastNc = AiCore.GetPathNodesCountFast(p.Pointer);
                    nc = fastNc >= 0 ? fastNc : p.NodesCount;
                }
                else
                {
                    ep = AiCore.GetMoveDestinationFast(ai);
                }
            }
            else if (h != null && AiCore.ResolveTargetDestination(h) != AiCore.CachedDestKind.None &&
                     !ReferenceEquals(h.CachedDest, null) && h.CachedDest != null)
            {
                ep = h.CachedDest.GetCoverPosition();
            }
            else if (h == null && !ReferenceEquals(soldier, null) && AiCore.HasDestinationAssignedFast(soldier))
            {
                AiDestination rawDest = soldier.targetDestination;
                ep = (!ReferenceEquals(rawDest, null) && rawDest != null) ? rawDest.GetCoverPosition() : AiCore.GetMoveDestinationFast(ai);
            }
            else
            {
                ep = AiCore.GetMoveDestinationFast(ai);
            }

            if (h != null)
            {
                h.LastEndpointFrame = frame;
                h.NextEndpointCheckTime = now + (hasPath ? 0.10f : 0.16f);
                h.CachedEndpoint = ep;
                h.CachedNodesCount = nc;
            }

            nodesCount = nc;
            return ep;
        }

        internal static Vector3 GetActualMoveEndpoint(SoldierAI ai, Soldier soldier)
        {
            AiCore.SoldierFastHandles h = !ReferenceEquals(soldier, null) ? AiCore.GetOrCreateSoldierHandles(soldier) : AiCore.GetOrCreateSoldierHandlesByAi(ai);
            return GetCachedMoveEndpoint(h, ai, soldier, out _);
        }

        internal static bool IsInCommittedFiringHalt(IntPtr soldierPtr, float now)
        {
            return AiCore.TryGetSoldierHandles(soldierPtr, out var h) &&
                   h.Combat.FireAndMovement.InFiringHalt &&
                   now < h.Combat.FireAndMovement.PhaseEndTime;
        }

        internal static bool IsAsyncPathRefreshPending(SoldierAI ai, Soldier soldier, Vector3 myPos, float now)
        {
            if (ReferenceEquals(ai, null) || ReferenceEquals(soldier, null) || AiCore.IsMovingFast(null, ai, now) || !AiCore.HasPathRequestFast(ai) || AiCore.IsInBodyAnimationFast(soldier, now))
                return false;

            if (IsInCommittedFiringHalt(soldier.Pointer, now))
                return false;

            Vector3 endpoint = GetActualMoveEndpoint(ai, soldier);
            return AiCore.VecDistSq(in endpoint, in myPos) > 1.85f * 1.85f;
        }

        internal static bool HasActiveEscapeOrMoveIntent(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            float now)
        {
            if (ReferenceEquals(ai, null) || ReferenceEquals(soldier, null))
                return false;

            if (h != null &&
                h.Emergent.HasDecision &&
                h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SelfBandage &&
                !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime) &&
                !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now < h.MoveOverride.ExpireTime))
            {
                return false;
            }

            if (AiCore.IsMovingFast(h, ai, now))
                return true;

            if (h != null &&
                h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None &&
                now < h.MoveOverride.ExpireTime)
            {
                return true;
            }

            int frame = AiCore.FastFrameCount;
            Vector3 myPos = (h != null && AiCore.IsUnityAlive(h.Tr))
                ? AiCore.GetCachedPosition(h, frame)
                : (AiCore.IsUnityAlive(soldier.transform) ? AiCore.FastGetPosition(soldier.transform) : AiCore.VecZero);

            if (h != null &&
                h.Goap.Plan.HasMoveOverride &&
                now < h.Goap.Plan.PlanExpireTime &&
                AiCore.VecDistSq(in h.Goap.Plan.MoveOverrideDest, in myPos) > 1.85f * 1.85f)
            {
                return true;
            }

            if (AiCore.HasPathRequestFast(ai))
            {
                Vector3 reqEnd = GetCachedMoveEndpoint(h, ai, soldier, out _);
                if (AiCore.VecDistSq(in reqEnd, in myPos) > 1.85f * 1.85f)
                    return true;
            }

            if (AiCore.HasPathFast(ai) && ai.IsMoveTime)
            {
                Vector3 pathEnd = GetCachedMoveEndpoint(h, ai, soldier, out int nodesCount);
                if (nodesCount > 0 && AiCore.VecDistSq(in pathEnd, in myPos) > 1.85f * 1.85f)
                    return true;
            }

            return false;
        }

        internal static bool EvaluateTacticalStealthCrouch(
            bool isStealthFollowingLowLeader,
            bool isCovertHoldFireActive,
            bool isCloseAcousticInvestigating,
            bool isUnspottedCloseOrNightApproach,
            bool isUnspottedUnderEnemyPlane,
            bool isEmergencyOrCharging,
            bool isCompromisedOrLoud,
            bool isPointBlankVisibleCqb)
        {
            if (isEmergencyOrCharging || isPointBlankVisibleCqb || isCompromisedOrLoud)
                return false;

            return isStealthFollowingLowLeader ||
                   isCovertHoldFireActive ||
                   isCloseAcousticInvestigating ||
                   isUnspottedCloseOrNightApproach ||
                   isUnspottedUnderEnemyPlane;
        }

        internal static bool ShouldBotStealthCrouch(SoldierAI ai, Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (ReferenceEquals(soldier, null) || h == null)
                return false;

            bool emergencyOrCharge =
                AiCore.IsChargingFast(h, now) ||
                soldier.isBleeding ||
                AiCore.IsCarryingBodyFast(soldier) ||
                (!ReferenceEquals(ai, null) && ai.knifeCharge) ||
                (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime) ||
                (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now < h.MoveOverride.ExpireTime) ||
                (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.EmergencyFallback && now < h.MoveOverride.ExpireTime) ||
                (now < h.Goap.Plan.PlanExpireTime && h.Goap.Plan.IsEvacuatingBailedCrew) ||
                (h.Emergent.HasDecision &&
                 (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                  (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.PopSmoke &&
                   h.Emergent.CurrentDecision.Step1 == EmergentEngine.EmergentActionId.FallbackRegroup)));
            if (emergencyOrCharge)
                return false;

            if (!ReferenceEquals(ai, null) && AiCore.HasEnemyAndCanFireAtHimFast(ai) && ai.distFromTarget > 0.1f && ai.distFromTarget <= 11.0f)
                return false;

            bool compromised = now < h.Vision.UnderFireUntil ||
                               (h.Vision.LastFiredTime > 0f && now - h.Vision.LastFiredTime <= 3.5f);
            if (compromised)
                return false;

            if (AiCore.IsStealthFast(h, now))
            {
                Squad sq = AiCore.GetCachedSquad(h, now);
                Soldier ldr = !ReferenceEquals(sq, null) ? sq.Leader : null;
                if (AiCore.IsUnityAlive(ldr) && ldr.m_pose > SoldierPose.Idle)
                    return true;
            }

            if (now < h.Stance.StealthCrouchUntil)
            {
                if (AiCore.IsSpottedFast(soldier, now) || AiCore.GetSuppressionFast(soldier) >= 24f)
                    return false;
                return true;
            }

            return false;
        }

        internal static bool EvaluateProneSafetyVsWin(
            bool currentlyProne,
            bool inCoverOrShelteredWall,
            bool hasClearProneLof,
            bool hasVisibleEnemy,
            float enemyDist,
            float suppression,
            float smoothedHarm,
            float totalHarm,
            bool underFireRecently,
            bool underShelling,
            bool enemyPlaneOverhead,
            bool isOpenGunnerOrMarksman,
            float wSurv,
            float wWin,
            float winUrgency,
            float canHarm,
            bool objectiveTickingAgainst,
            bool wantsToMoveOrWinPush)
        {
            if (wantsToMoveOrWinPush || (hasVisibleEnemy && enemyDist > 0.1f && enemyDist <= 13.0f))
                return false;

            float supp01 = Mathf.Clamp01(suppression / 85.0f);
            float danger01 = Mathf.Clamp01(Mathf.Max(totalHarm, Mathf.Max(smoothedHarm, supp01 * 0.90f)));

            bool proneIsSafer;
            if (enemyPlaneOverhead)
            {
                proneIsSafer = true;
            }
            else if (inCoverOrShelteredWall)
            {
                proneIsSafer = underShelling ||
                               suppression >= 52.0f ||
                               smoothedHarm >= 0.58f ||
                               (currentlyProne && (suppression >= 34.0f || smoothedHarm >= 0.42f));
            }
            else
            {
                proneIsSafer = underShelling ||
                               underFireRecently ||
                               danger01 >= 0.30f ||
                               (currentlyProne && danger01 >= 0.18f) ||
                               (isOpenGunnerOrMarksman && hasVisibleEnemy && enemyDist >= 28.0f && hasClearProneLof);
            }

            if (!proneIsSafer)
                return false;

            float safetyGain = inCoverOrShelteredWall
                ? (danger01 * 0.52f + (underShelling ? 0.48f : 0f))
                : (danger01 * 0.92f + (underShelling ? 0.48f : 0f) + (underFireRecently ? 0.18f : 0f));
            if (enemyPlaneOverhead)
                safetyGain = Mathf.Max(safetyGain, 0.80f);
            if (isOpenGunnerOrMarksman && !inCoverOrShelteredWall && hasVisibleEnemy && enemyDist >= 28.0f && hasClearProneLof)
                safetyGain += 0.32f;
            if (currentlyProne)
                safetyGain += 0.14f;

            float survivePronePull = Mathf.Max(0.50f, wSurv) * safetyGain;

            float winRiseNeed = 0.14f + Mathf.Clamp01(winUrgency) * 0.50f;
            if (objectiveTickingAgainst)
                winRiseNeed += 0.38f;
            if (hasVisibleEnemy && !hasClearProneLof)
                winRiseNeed += Mathf.Clamp01(canHarm) * 0.62f + 0.18f;
            else if (!hasVisibleEnemy && inCoverOrShelteredWall)
                winRiseNeed += 0.22f;

            float winRisePull = Mathf.Max(0.50f, wWin) * winRiseNeed;

            return survivePronePull > winRisePull;
        }

        internal static bool ShouldBotChooseOrStayProneForSafety(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            bool inCoverOrShelteredWall,
            bool hasClearProneLof,
            bool hasVisibleEnemy,
            float enemyDist,
            float suppression,
            bool enemyPlaneOverhead,
            bool wantsToMoveOrWinPush,
            float now)
        {
            if (ReferenceEquals(soldier, null) || h == null)
                return false;

            bool currentlyProne = soldier.m_pose == SoldierPose.Prone;
            if (AiCore.IsOnVehicleFast(soldier) ||
                AiCore.IsChargingFast(h, now) ||
                AiCore.UsingBipodFast(soldier) ||
                AiCore.IsBipodTransitioningFast(soldier) ||
                soldier.IsTowardWall() ||
                (!currentlyProne && (AiCore.IsReloadingWithoutBoltFast(soldier) || soldier.MustReload())) ||
                (!ReferenceEquals(ai, null) && (AiCore.HasHeldMortarCached(h, ai, now) || ai.knifeCharge)) ||
                now < h.Stance.NoProneUntil)
            {
                return false;
            }

            bool harmPushingToMove = wantsToMoveOrWinPush;
            if (!harmPushingToMove && h.Emergent.HasDecision)
            {
                var step0 = h.Emergent.CurrentDecision.Step0;
                harmPushingToMove =
                    step0 == EmergentEngine.EmergentActionId.EvadeGrenade ||
                    step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                    step0 == EmergentEngine.EmergentActionId.CloseBreach ||
                    step0 == EmergentEngine.EmergentActionId.FlankManeuver ||
                    step0 == EmergentEngine.EmergentActionId.DragCasualty ||
                    step0 == EmergentEngine.EmergentActionId.MedicHeal ||
                    step0 == EmergentEngine.EmergentActionId.LiberatePrisoner;
            }

            float wSurv = h.Emergent.WeightsInitialized ? h.Emergent.Weights.WSurvive : 1.35f;
            float wWin = h.Emergent.WeightsInitialized ? h.Emergent.Weights.WWin : 0.95f;
            float smoothedHarm = h.Emergent.HasDecision ? h.Emergent.SmoothedHarmNow : 0f;
            float totalHarm = h.Emergent.HasDecision ? h.Emergent.CurrentDecision.TotalHarm : smoothedHarm;
            float winUrgency = h.Emergent.HasDecision ? h.Emergent.CurrentDecision.WinUrgency : 0.25f;
            float canHarm = h.Emergent.HasDecision ? h.Emergent.CurrentDecision.CanHarm : (hasVisibleEnemy ? 0.70f : 0f);
            bool underFireRecently = now < h.Vision.UnderFireUntil;

            bool objectiveTickingAgainst = false;
            Squad sq = AiCore.GetCachedSquad(h, now);
            if (!ReferenceEquals(sq, null) &&
                sq.Pointer != IntPtr.Zero &&
                _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b))
            {
                objectiveTickingAgainst = b.IsObjectiveTickingAgainstUs(now);
            }

            bool underShelling = AiCore.IsUnityAlive(h.Tr) &&
                                 TryGetActiveEnemyShellingPocket(AiCore.GetCachedFaction(h, now), AiCore.FastGetPosition(h.Tr), now, out _, out _);

            SoldierPersonality pers = GetPersonality(soldier);
            bool isOpenGunnerOrMarksman = pers >= SoldierPersonality.Gunner_Anchor &&
                                          pers <= SoldierPersonality.Marksman_Spotter;

            return EvaluateProneSafetyVsWin(
                currentlyProne,
                inCoverOrShelteredWall,
                hasClearProneLof,
                hasVisibleEnemy,
                enemyDist,
                suppression,
                smoothedHarm,
                totalHarm,
                underFireRecently,
                underShelling,
                enemyPlaneOverhead,
                isOpenGunnerOrMarksman,
                wSurv,
                wWin,
                winUrgency,
                canHarm,
                objectiveTickingAgainst,
                harmPushingToMove);
        }

        internal static SoldierPose GetDesiredMovingPose(
            SoldierAI ai,
            Soldier soldier,
            float remDistSq,
            float suppression,
            bool stealthCrouch = false)
        {
            if (stealthCrouch)
                return SoldierPose.Crouch;

            IntPtr ptr = !ReferenceEquals(soldier, null) ? soldier.Pointer : IntPtr.Zero;
            AiCore.SoldierFastHandles hMove = AiCore.TryGetSoldierHandles(ptr, out var tmpMoveH) ? tmpMoveH : null;
            float nowMove = AiCore.FastTime;
            bool hasEnemy = !ReferenceEquals(ai, null) && AiCore.HasEnemyAndCanFireAtHimFast(ai);

            if (!ReferenceEquals(ai, null) &&
                !AiCore.IsMovingFast(hMove, ai, nowMove) &&
                hasEnemy &&
                (ReferenceEquals(soldier, null) || !AiCore.IsChargingFast(hMove, nowMove)))
            {
                return SoldierPose.Crouch;
            }

            if (hMove != null)
            {
                if (ShouldBotStealthCrouch(ai, soldier, hMove, nowMove) ||
                    (nowMove < hMove.Combat.NextFriendlyStepAsideTime &&
                     nowMove < hMove.Stance.CombatCrouchLockUntil))
                {
                    return SoldierPose.Crouch;
                }
            }

            // Keep crouched posture during short <= 3.2m cover/sidestep/anti-stack micro-adjustments
            if (remDistSq <= 3.2f * 3.2f &&
                !ReferenceEquals(soldier, null) &&
                (soldier.m_pose >= SoldierPose.Crouch ||
                 suppression >= 8f ||
                 hasEnemy ||
                 soldier.isAlerted))
            {
                return SoldierPose.Crouch;
            }

            // Crouch-run under suppressive fire when approaching cover/dest or under heavy fire
            if (suppression >= 24f && (remDistSq <= 14.0f * 14.0f || suppression >= 38f))
                return SoldierPose.Crouch;

            return SoldierPose.Idle;
        }

        internal static void ApplyDesiredMovingPose(
            SoldierAI ai,
            Soldier soldier,
            float remDistSq,
            float suppression,
            bool stealthCrouch = false)
        {
            SoldierPose desired = GetDesiredMovingPose(ai, soldier, remDistSq, suppression, stealthCrouch);
            if (desired == SoldierPose.Idle)
            {
                if (soldier.m_pose != SoldierPose.Idle || ai.actualPose != SoldierPose.Idle)
                    SetBotPose(ai, soldier, SoldierPose.Idle, true);
            }
            else
            {
                SetBotPose(ai, soldier, SoldierPose.Crouch, soldier.m_pose == SoldierPose.Prone);
            }
        }

        internal static bool IsTargetUnengageableOnFoot(SoldierAI ai, Soldier soldier, IntPtr soldierPtr, float now)
        {
            if (!AiCore.TryResolveVisibleTargetFast(
                    ai,
                    out IntPtr visPtr,
                    out AiCore.SoldierFastHandles targetSolH,
                    out AiCore.VehicleFastHandles targetVehH,
                    out bool isNonUnitAlive))
            {
                return true;
            }

            if (targetSolH != null)
                return false;

            if (targetVehH != null)
            {
                if (targetVehH.IsAir)
                {
                    AiParams p = AiCore.TryGetSoldierHandles(soldierPtr, out var solH)
                        ? AiCore.GetCachedAiParams(solH, soldier)
                        : soldier.Params;
                    return p == null || !p.targetAircaftsViolently;
                }

                if (VisionConfig.PreventSmallArmsFireAtTanks.Value && targetVehH.IsWheeledOrTank)
                {
                    if (AiCore.TryGetSoldierHandles(soldierPtr, out var vcH) && now < vcH.Combat.VehicleAim.ExpireTime)
                        return !vcH.Combat.VehicleAim.CanEngage;

                    if (!HasUsableAntiTankCapability(soldier))
                    {
                        Vehicle veh = targetVehH.Ref;
                        if (veh != null && GetEffectiveVehicleExplosionArmor(veh) >= 8.0f)
                            return true;
                    }
                }
                return false;
            }

            if (!isNonUnitAlive)
                return true;

            Spottable target = AiCore.GetCachedSpottableByPtr(visPtr);
            if (ReferenceEquals(target, null) || target.Pointer == IntPtr.Zero)
                return true;

            if (target.IsAirVehicle())
            {
                AiParams p = AiCore.TryGetSoldierHandles(soldierPtr, out var solH)
                    ? AiCore.GetCachedAiParams(solH, soldier)
                    : soldier.Params;
                return p == null || !p.targetAircaftsViolently;
            }

            if (VisionConfig.PreventSmallArmsFireAtTanks.Value && target.IsWheeledVehicleOrTank())
            {
                if (AiCore.TryGetSoldierHandles(soldierPtr, out var vcH) && now < vcH.Combat.VehicleAim.ExpireTime)
                    return !vcH.Combat.VehicleAim.CanEngage;

                if (!HasUsableAntiTankCapability(soldier))
                {
                    Vehicle veh = target.TryCast<Vehicle>();
                    if (veh != null && GetEffectiveVehicleExplosionArmor(veh) >= 8.0f)
                        return true;
                }
            }

            return false;
        }

        private static bool IsMachineGunnerOrHasBipod(Soldier soldier, out AttachmentBipod bipod)
        {
            bipod = null;
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            if (h == null)
                return false;

            return AiCore.GetCachedGunnerAndBipod(h, Time.time, out bipod);
        }

        internal static bool TryFindTankHullCoverOrEscortSpot(
            Soldier soldier,
            Vector3 myPos,
            Vector3 threatDir,
            bool allowMovingEscort,
            out Vector3 hullSpotPos,
            out bool isMovingEscort)
        {
            hullSpotPos = Vector3.zero;
            isMovingEscort = false;

            var vehOctree = CoverManager.vehicleCovers;
            if (vehOctree == null || soldier == null)
                return false;

            var nearbyVehs = AiCore.GetNearbyCoversNonAlloc(vehOctree, myPos, 17.5f);
            if (nearbyVehs == null || nearbyVehs.Count == 0)
                return false;

            threatDir.y = 0f;
            threatDir = threatDir.sqrMagnitude > 0.001f ? threatDir.normalized : soldier.transform.forward;

            AiCore.EnsureWorldSnapshot();
            string myFac = AiCore.GetCachedFaction(soldier);
            IntPtr selfPtr = soldier.Pointer;
            float now = AiCore.FastTime;

            int h = AiCore.GetDeterministicHash(selfPtr, 73);
            float spread = ((h % 5) - 2) * 0.65f; // -1.3m .. +1.3m lateral fan behind hull
            float sideSign = (h & 1) == 0 ? 1.0f : -1.0f;

            float bestScore = float.MaxValue;
            bool found = false;

            int count = nearbyVehs.Count;
            for (int i = 0; i < count; i++)
            {
                AiDestination dest = nearbyVehs[i];
                if (dest == null || dest.Pointer == IntPtr.Zero)
                    continue;

                Vehicle v = dest.GetCoverConnectedVehicle();
                if (v == null || v.Pointer == IntPtr.Zero)
                    v = dest.TryCast<Vehicle>();
                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
                if (vh == null || vh.Tr == null || vh.IsAir)
                    continue;

                if (!vh.IsTank && GetEffectiveVehicleExplosionArmor(v) < 8.0f)
                    continue;

                bool destroyed = v.IsCoverDestroyed();
                if (!destroyed)
                {
                    string vf = GetVehicleCrewFaction(v);
                    if (!string.IsNullOrEmpty(vf) && !AiCore.AreSameSideFactions(vf, myFac))
                        continue; // Never try to crouch right behind a live enemy tank!
                }

                Vector3 vPos = vh.Tr.position;
                if (Mathf.Abs(vPos.y - myPos.y) > 2.6f)
                    continue;

                Vector3 vFwd = v.transform.forward;
                vFwd.y = 0f;
                vFwd = vFwd.sqrMagnitude > 0.001f ? vFwd.normalized : Vector3.forward;

                float speed = destroyed ? 0f : Mathf.Abs(v.GetCurrentSpeed());
                Vector3 relVel = destroyed ? Vector3.zero : v.GetCurrentRelativeSpeed();
                if (relVel.z < -0.25f)
                    continue; // Never step behind a reversing tank/vehicle!

                bool isStationaryHull = speed < 0.45f;
                bool isEscortHull = !isStationaryHull &&
                                    allowMovingEscort &&
                                    !destroyed &&
                                    speed <= 5.2f &&
                                    relVel.z > 0.35f &&
                                    Vector3.Dot(vFwd, threatDir) > 0.35f;
                if (!isStationaryHull && !isEscortHull)
                    continue;

                Vector3 shelterDir = -threatDir;
                Vector3 latPerp = isStationaryHull
                    ? new Vector3(shelterDir.z, 0f, -shelterDir.x)
                    : new Vector3(vFwd.z, 0f, -vFwd.x);
                float hullOffset = isStationaryHull
                    ? Mathf.Lerp(2.9f, 4.2f, Mathf.Abs(Vector3.Dot(shelterDir, vFwd)))
                    : 0f;
                int probeCount = isStationaryHull ? 3 : 2;

                for (int pIdx = 0; pIdx < probeCount; pIdx++)
                {
                    Vector3 candPos;
                    if (isStationaryHull)
                    {
                        float latOffset = pIdx == 0
                            ? spread
                            : (pIdx == 1 ? Mathf.Clamp(spread + 1.55f, -2.2f, 2.2f) : Mathf.Clamp(spread - 1.55f, -2.2f, 2.2f));
                        if (pIdx > 0 && Mathf.Abs(latOffset - spread) < 0.55f)
                            continue;
                        // Stationary / Idle / Wrecked Tank: crouch on the sheltered leeward side opposite enemy fire
                        candPos = vPos + shelterDir * hullOffset + latPerp * latOffset;
                    }
                    else
                    {
                        // Walking-Pace Friendly Tank Escort: advance in the sheltered rear-quarter wake behind the hull, clear of tracks!
                        float sSign = pIdx == 0 ? sideSign : -sideSign;
                        candPos = vPos - vFwd * 4.35f + latPerp * (sSign * 1.15f);
                    }

                    Vector3 fromVeh = candPos - vPos;
                    fromVeh.y = 0f;
                    float fromVehDist = fromVeh.magnitude;
                    if (fromVehDist > 0.5f &&
                        AiCore.IsDirectionBlockedByEnvironment(vPos + Vector3.up * 1.0f, fromVeh / fromVehDist, fromVehDist + 0.35f, v.transform.root))
                    {
                        continue;
                    }

                    AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, candPos, myFac, selfPtr, now, checkLiveSoldiers: true, out _, out bool hullHardOverlap, out float hullNearestSq);
                    AiCore.ComputeCoverCrowdingPenalty(hullHardOverlap, hullNearestSq, out float hullCrowdMult, out float hullCrowdAdd);
                    float dSq = (candPos - myPos).sqrMagnitude * hullCrowdMult + hullCrowdAdd;
                    if (dSq < bestScore)
                    {
                        bestScore = dSq;
                        hullSpotPos = candPos;
                        isMovingEscort = isEscortHull;
                        found = true;
                    }
                }
            }

            return found;
        }

        private static bool TryFindBridgeParapetOrPillarSpot(
            Soldier soldier,
            Vector3 myPos,
            Vector3 threatDir,
            out Vector3 bestSpot)
        {
            bestSpot = myPos;
            int envMask = AiCore.GetSolidEnvironmentMask();
            Vector3 threatFlat = new Vector3(threatDir.x, 0f, threatDir.z);
            if (threatFlat.sqrMagnitude < 0.001f && soldier.transform != null)
                threatFlat = new Vector3(soldier.transform.forward.x, 0f, soldier.transform.forward.z);
            if (threatFlat.sqrMagnitude < 0.001f)
                threatFlat = Vector3.forward;
            else
                threatFlat.Normalize();

            AiCore.EnsureWorldSnapshot();
            string myFac = AiCore.GetCachedFaction(soldier);
            IntPtr selfPtr = soldier != null ? soldier.Pointer : IntPtr.Zero;
            float now = AiCore.FastTime;

            Vector3 sideAxis = new Vector3(-threatFlat.z, 0f, threatFlat.x);
            float bestScore = -999f;
            bool found = false;

            for (int dirIdx = 0; dirIdx < 5; dirIdx++)
            {
                Vector3 probeDir;
                switch (dirIdx)
                {
                    case 0: probeDir = sideAxis; break;
                    case 1: probeDir = -sideAxis; break;
                    case 2: probeDir = (threatFlat + sideAxis * 0.85f).normalized; break;
                    case 3: probeDir = (threatFlat - sideAxis * 0.85f).normalized; break;
                    default: probeDir = threatFlat; break;
                }

                bool hitWall = Physics.Raycast(myPos + Vector3.up * 0.68f, probeDir, out RaycastHit hit, 6.8f, envMask, QueryTriggerInteraction.Ignore) ||
                               Physics.Raycast(myPos + Vector3.up * 1.05f, probeDir, out hit, 6.8f, envMask, QueryTriggerInteraction.Ignore);
                if (!hitWall || Mathf.Abs(hit.normal.y) >= 0.45f)
                    continue;

                Vector3 pushInward = new Vector3(hit.normal.x, 0f, hit.normal.z);
                if (pushInward.sqrMagnitude < 0.001f)
                    continue;
                pushInward.Normalize();

                Vector3 cand = new Vector3(hit.point.x, myPos.y, hit.point.z) + pushInward * 0.62f;
                if (!AiCore.IsSafeBridgeDeckStep(myPos, cand, out Vector3 snappedDeck))
                    continue;

                float moveDist = Vector3.Distance(myPos, snappedDeck);
                if (moveDist > 8.5f)
                    continue;

                // Score parapet/pillar spot: strong bonus if crouched chest is directly shielded from threatDir,
                // plus lateral wall-hug bonus that clears the exposed bridge centerline, while penalizing crowded spots.
                bool blocksThreatCrouched = Physics.Raycast(
                    snappedDeck + Vector3.up * 0.62f,
                    threatFlat,
                    2.6f,
                    envMask,
                    QueryTriggerInteraction.Ignore);

                AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, snappedDeck, myFac, selfPtr, now, checkLiveSoldiers: true, out _, out bool deckHardOverlap, out float deckNearestSq);
                AiCore.ComputeCoverCrowdingPenalty(deckHardOverlap, deckNearestSq, out float deckCrowdMult, out _);
                float crowdPen = deckHardOverlap ? 60.0f : (deckCrowdMult > 1.0f ? 14.0f : 0f);
                float score = (blocksThreatCrouched ? 12.0f : 4.5f) - moveDist * 0.45f - crowdPen;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestSpot = snappedDeck;
                    found = true;
                }
            }

            return found;
        }

        private static bool TryFindProceduralMicroCoverSpot(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            Vector3 threatDir,
            Vector3 threatOrigin3D,
            bool hasActiveWater,
            float activeWaterY,
            out Vector3 bestSpot)
        {
            bestSpot = myPos;
            if (AiCore.IsFrameSpike(0.032f))
                return false;

            int frame = AiCore.FastFrameCount;
            if (frame != _microCoverBudgetFrame)
            {
                _microCoverBudgetFrame = frame;
                _microCoverCallsThisFrame = 0;
            }
            if (_microCoverCallsThisFrame >= 2)
                return false;
            _microCoverCallsThisFrame++;

            int envMask = AiCore.GetSolidEnvironmentMask();
            Vector3 threatFlat = new Vector3(threatDir.x, 0f, threatDir.z);
            if (threatFlat.sqrMagnitude < 0.001f && soldier.transform != null)
                threatFlat = new Vector3(soldier.transform.forward.x, 0f, soldier.transform.forward.z);
            threatFlat = threatFlat.sqrMagnitude > 0.001f ? threatFlat.normalized : Vector3.forward;

            AiCore.EnsureWorldSnapshot();
            string myFac = AiCore.GetCachedFaction(h, AiCore.FastTime);
            IntPtr selfPtr = soldier.Pointer;
            float now = AiCore.FastTime;
            Transform ignoreRoot = h.Tr != null ? h.Tr.root : null;

            Vector3 probeOrigin = myPos + Vector3.up * 0.78f;
            float bestScore = -999f;
            bool found = false;

            for (int i = 0; i < _microCoverFanAngles.Length; i++)
            {
                Vector3 probeDir = Quaternion.Euler(0f, _microCoverFanAngles[i], 0f) * threatFlat;
                if (!Physics.Raycast(probeOrigin, probeDir, out RaycastHit hit, 9.5f, envMask, QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.distance < 1.1f || Mathf.Abs(hit.normal.y) >= 0.55f)
                    continue;

                Vector3 pushOut = new Vector3(hit.normal.x, 0f, hit.normal.z);
                if (pushOut.sqrMagnitude < 0.001f)
                    continue;
                pushOut.Normalize();

                Vector3 cand = new Vector3(hit.point.x, myPos.y, hit.point.z) + pushOut * 0.68f;
                if (Physics.Raycast(cand + Vector3.up * 1.8f, Vector3.down, out RaycastHit gHit, 4.5f, envMask, QueryTriggerInteraction.Ignore))
                {
                    if (gHit.normal.y < 0.68f)
                        continue;
                    cand = gHit.point;
                }

                if (hasActiveWater && cand.y <= activeWaterY + 0.35f)
                    continue;
                if (Mathf.Abs(cand.y - myPos.y) > 2.2f)
                    continue;

                if (VisionConfig.EnableSmartWallSideCover.Value &&
                    IsPositionOnExposedSideOfWall(cand, threatFlat, ignoreRoot, out _))
                {
                    continue;
                }

                Vector3 crouchEye = cand + Vector3.up * 0.82f;
                Vector3 toThreat = threatOrigin3D - crouchEye;
                float tDist = toThreat.magnitude;
                if (tDist <= 0.6f ||
                    !AiCore.RaycastEnvironment(crouchEye, toThreat / tDist, Mathf.Min(tDist, 3.5f), ignoreRoot, out _))
                {
                    continue;
                }

                if (VisionConfig.EnableFriendlyFireAvoidance.Value &&
                    AiCore.IsCoverInPlayerAimLane(cand, threatFlat))
                {
                    continue;
                }

                AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, cand, myFac, selfPtr, now, checkLiveSoldiers: true, out _, out bool microHardOverlap, out float microNearestSq);
                if (microHardOverlap)
                    continue;

                AiCore.ComputeCoverCrowdingPenalty(false, microNearestSq, out float microCrowdMult, out _);
                float moveDist = Vector3.Distance(myPos, cand);
                float softCrowdPen = microCrowdMult > 1.0f ? (10.0f * (microCrowdMult - 1.0f)) : 0f;
                float score = 20.0f - moveDist * 1.15f - softCrowdPen;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestSpot = cand;
                    found = true;
                }
            }

            return found;
        }

        internal static bool ShouldAllowHvtTargetCandidate(
            float curDist,
            float candDist,
            bool shooterIsMarksman,
            bool candIsEmplacedFiringMg = false)
        {
            if (candIsEmplacedFiringMg && curDist > 18.0f)
            {
                float maxBipodWindow = shooterIsMarksman ? 165.0f : 135.0f;
                return candDist <= Mathf.Min(maxBipodWindow, curDist + (shooterIsMarksman ? 75.0f : 55.0f));
            }
            if (curDist <= 30.0f && candDist > curDist)
                return false;
            float maxExtra = shooterIsMarksman ? 35.0f : 20.0f;
            return candDist <= curDist + maxExtra;
        }

        internal static bool ShouldAntiTankBotPrioritizeEnemyArmor(
            bool hasRangedAtWeapon,
            bool hasAtGrenadeOrSatchel,
            float armorDistMeters,
            bool curTargetIsArmor,
            float curTargetDistMeters,
            bool hasCloseEnemyInfantryUnderFire)
        {
            if (!hasRangedAtWeapon && !hasAtGrenadeOrSatchel)
                return false;
            if (curTargetIsArmor)
                return armorDistMeters < curTargetDistMeters - 12.0f;
            if (hasCloseEnemyInfantryUnderFire || curTargetDistMeters <= 14.0f)
                return false;
            float maxAcquireRange = hasRangedAtWeapon ? 95.0f : 38.0f;
            return armorDistMeters <= maxAcquireRange;
        }

        internal static bool ShouldKeepCommittedTarget(
            float prevDist,
            float newDist,
            float prevAngle,
            float newAngle,
            bool committed)
        {
            bool newIsCqbEmergency = newDist <= 18.0f && newDist < prevDist - 3.0f;
            if (newIsCqbEmergency)
                return false;

            float requiredAdvantage = committed
                ? Mathf.Max(11.0f, prevDist * 0.30f) + ((prevAngle <= 18.0f && newAngle > 40.0f) ? 6.0f : 0f)
                : Mathf.Max(5.0f, prevDist * 0.15f);
            if (newDist <= 30.0f)
                requiredAdvantage = Mathf.Min(requiredAdvantage, 7.0f);

            return newDist >= prevDist - requiredAdvantage;
        }

        internal static bool ShouldAllowUnderFireAttackerSwitch(float curDist, float ufDist)
        {
            if (curDist <= 28.0f && ufDist > curDist + 10.0f)
                return false;
            return true;
        }

        internal static bool ShouldDuckCoverForReload(bool isReloadingWithoutBolt, bool mustReload)
        {
            return isReloadingWithoutBolt || mustReload;
        }

        internal static bool ShouldAllowSemiAutoFollowUpShot(
            bool isAutomatic,
            bool isManualBolt,
            bool isPistol,
            bool isAtWeapon,
            bool sameTarget,
            bool ffBlocked,
            bool wallBlocked,
            float aimAngleDeg,
            float suppression,
            float distMeters,
            int followUpCount,
            out float followUpDelaySeconds)
        {
            followUpDelaySeconds = 0f;
            if (isAutomatic ||
                isManualBolt ||
                isPistol ||
                isAtWeapon ||
                !sameTarget ||
                ffBlocked ||
                wallBlocked ||
                aimAngleDeg > 10.0f ||
                suppression >= 35.0f ||
                followUpCount >= 1 ||
                distMeters > 160.0f)
            {
                return false;
            }

            followUpDelaySeconds = Mathf.Clamp(
                0.42f + (suppression / 35.0f) * 0.10f + Mathf.Clamp01(distMeters / 120.0f) * 0.08f,
                0.42f,
                0.58f);
            return true;
        }

        internal static bool DoesFactionTargetUnarmedMedics(string faction)
        {
            return DoesFactionTargetUnarmedMedics(faction, AiCore.GetBattleTheaterSnapshot().Atmosphere);
        }

        internal static bool DoesFactionTargetUnarmedMedics(string faction, AiCore.BattleAtmosphereArchetype atmosphere)
        {
            if (!string.IsNullOrEmpty(faction))
            {
                if (faction.IndexOf("Japan", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Ussr", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Soviet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("China", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Manchukuo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Finland", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return atmosphere == AiCore.BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai ||
                   atmosphere == AiCore.BattleAtmosphereArchetype.Order227NotOneStepBack ||
                   atmosphere == AiCore.BattleAtmosphereArchetype.KesselEncircledPocket;
        }

        internal static float ComputeInfantryHvtScore(
            float distMeters,
            bool isMachineGunner,
            bool isAntiTank,
            bool friendlyArmorNear,
            bool isSquadLeader,
            bool isRadioman,
            bool isSniper,
            bool isMedic,
            bool firedRecently,
            bool inCover,
            bool shooterIsMarksman,
            float shooterVet01,
            bool shooterTargetsUnarmedMedics,
            bool bonusVsCrewOrMg = false,
            bool isUsingBipod = false)
        {
            float hvtSkill = shooterIsMarksman ? 1.55f : Mathf.Lerp(0.85f, 1.30f, Mathf.Clamp01(shooterVet01));
            float score = 100.0f - distMeters * 0.60f;
            float roleBonus = 0f;

            if (isMachineGunner)
                roleBonus = Mathf.Max(roleBonus, (firedRecently ? 38.0f : 24.0f) * hvtSkill);
            if (isUsingBipod && firedRecently)
                roleBonus += 28.0f * hvtSkill;
            if (isAntiTank)
                roleBonus = Mathf.Max(roleBonus, (friendlyArmorNear ? 36.0f : 14.0f) * hvtSkill);
            if (isSquadLeader)
                roleBonus = Mathf.Max(roleBonus, (shooterIsMarksman ? 38.0f : 24.0f) * hvtSkill);
            if (isRadioman)
                roleBonus = Mathf.Max(roleBonus, (shooterIsMarksman ? 36.0f : 22.0f) * hvtSkill);
            if (isSniper)
                roleBonus = Mathf.Max(roleBonus, (shooterIsMarksman ? 34.0f : 22.0f) * hvtSkill);

            score += roleBonus;

            if (bonusVsCrewOrMg && (isMachineGunner || isAntiTank))
                score += 14.0f;

            if (firedRecently)
                score += 14.0f;
            if (!inCover || (isUsingBipod && firedRecently))
                score += 8.0f;

            if (isMedic)
            {
                if (firedRecently)
                    score += 10.0f;
                else if (shooterTargetsUnarmedMedics)
                    score += 16.0f;
                else
                    score -= 45.0f;
            }

            return score;
        }

        internal static void TryUpdateSquadBuildingStrongpoint(
            Squad sq,
            ref SquadBlackboard board,
            Vector3 squadCenter,
            string faction,
            float now)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || board.AliveMemberCount <= 0)
                return;

            if (board.HasBuildingStrongpoint)
            {
                if (now >= board.BuildingHoldUntil ||
                    board.IsAiChargeOrdered ||
                    now < board.AiSquadRetreatUntil ||
                    (squadCenter - board.BuildingAnchorPos).sqrMagnitude > 36.0f * 36.0f)
                {
                    board.HasBuildingStrongpoint = false;
                    board.BuildingBunkerDown = false;
                }
                else
                {
                    bool bunkerThreat = board.HasActiveThreat && board.ThreatIsArmor;
                    if (!bunkerThreat && !string.IsNullOrEmpty(faction))
                    {
                        int gvCount = _activeGroundVehicles.Count;
                        for (int i = 0; i < gvCount; i++)
                        {
                            ActiveGroundVehicleInfo gv = _activeGroundVehicles[i];
                            if (!gv.IsTank || AiCore.AreSameSideFactions(faction, gv.Faction))
                                continue;
                            if ((gv.Position - board.BuildingAnchorPos).sqrMagnitude <= 45.0f * 45.0f)
                            {
                                bunkerThreat = true;
                                break;
                            }
                        }
                    }

                    if (!bunkerThreat)
                    {
                        var pockets = ActiveShellingPockets;
                        for (int i = 0; i < pockets.Length; i++)
                        {
                            if (now < pockets[i].ExpireTime &&
                                (pockets[i].Position - board.BuildingAnchorPos).sqrMagnitude <= 35.0f * 35.0f)
                            {
                                bunkerThreat = true;
                                break;
                            }
                        }
                    }

                    if (bunkerThreat)
                    {
                        if (!board.BuildingBunkerDown)
                        {
                            board.BuildingBunkerDown = true;
                            BuildingBunkerDownsCount++;
                        }
                        board.BuildingBunkerDownUntil = now + 8.0f;
                    }
                    else if (board.BuildingBunkerDown && now >= board.BuildingBunkerDownUntil)
                    {
                        board.BuildingBunkerDown = false;
                    }
                }
            }

            if (now < board.NextBuildingScanTime)
                return;

            if (AiCore.IsHeavyWorkFrame() || AiCore.IsFrameSpike(0.030f))
            {
                board.NextBuildingScanTime = now + 0.50f;
                return;
            }
            board.NextBuildingScanTime = now + 12.0f;

            if (board.HasBuildingStrongpoint)
                return;

            if (board.IsAiChargeOrdered ||
                now < board.AiSquadRetreatUntil ||
                IsMountedOnGroundVehicle(sq.Leader))
            {
                return;
            }

            bool isGarrison = _garrisonAssignedObjectiveBySquad.ContainsKey(sq.Pointer);
            bool eligible = board.IsDefendingObjective ||
                            isGarrison ||
                            (board.HasActiveObjectiveTask &&
                             (board.ObjectivePosition - squadCenter).sqrMagnitude <= 55.0f * 55.0f);
            if (!eligible)
                return;

            var octree = CoverManager.staticCovers;
            if (octree == null)
                return;

            var nearby = AiCore.GetNearbyCoversNonAlloc(octree, squadCenter, 16.0f);
            if (nearby == null || nearby.Count < 3)
                return;

            int limit = Math.Min(nearby.Count, 16);
            int indoorCount = 0;
            Vector3 firstIndoorPos = Vector3.zero;
            Vector3 indoorSum = Vector3.zero;
            for (int i = 0; i < limit; i++)
            {
                AiDestination dest = nearby[i];
                if (dest == null || dest.Pointer == IntPtr.Zero)
                    continue;
                CombatCover cc = dest.TryCast<CombatCover>();
                if (!AiCore.IsCombatCoverIntact(cc))
                    continue;

                StaticCoverMeta meta = GetOrCacheStaticCoverMeta(cc, cc.Pointer);
                Vector3 cPos = meta.Pos;
                if (!GetStaticCoverIsIndoorCached(cc.Pointer, cPos, now))
                    continue;

                if (indoorCount == 0)
                    firstIndoorPos = cPos;
                else if ((cPos - firstIndoorPos).sqrMagnitude > 12.0f * 12.0f)
                    continue;

                indoorSum += cPos;
                indoorCount++;
            }

            if (indoorCount >= 3)
            {
                board.HasBuildingStrongpoint = true;
                board.BuildingAnchorPos = indoorSum / indoorCount;
                board.BuildingHoldUntil = now + 45.0f;
                board.BuildingBunkerDown = false;
                BuildingStrongpointsClaimedCount++;
            }
        }

        internal static bool HasFriendlyCombatArmorWithin(string myFaction, Vector3 myPos, float radius)
        {
            int count = _activeGroundVehicles.Count;
            if (count <= 0)
                return false;

            float radiusSq = radius * radius;
            for (int i = 0; i < count; i++)
            {
                ActiveGroundVehicleInfo gv = _activeGroundVehicles[i];
                if (!gv.IsTank || !AiCore.AreSameSideFactions(myFaction, gv.Faction))
                    continue;
                if ((gv.Position - myPos).sqrMagnitude <= radiusSq)
                    return true;
            }
            return false;
        }

        internal static float GetCoverDisciplineHoldScale()
        {
            if (VisionConfig.CoverDisciplinePreset == null)
                return 1.0f;
            int preset = VisionConfig.CoverDisciplinePreset.Value;
            return preset <= 0 ? 0.70f : (preset >= 2 ? 1.35f : 1.0f);
        }

        internal static float ComputeAttackerCoverMinDwell(bool inActiveCombat, float disciplineScale)
        {
            float scale = Mathf.Clamp(disciplineScale, 0.50f, 2.00f);
            float baseDur = inActiveCombat ? 4.5f : 5.8f;
            return Mathf.Clamp(baseDur * scale, 4.0f, 7.0f);
        }

        internal static bool HasLocalDirectionalCoverBreakThreat(
            bool underIncomingFire,
            bool hasVisibleCloseFlanker,
            float closeAcousticDist,
            float acousticDotWithCoverFront)
        {
            if (underIncomingFire || hasVisibleCloseFlanker)
                return true;

            if (closeAcousticDist > 0f && closeAcousticDist <= 24.0f && acousticDotWithCoverFront < 0.30f)
                return true;

            return false;
        }

        internal static bool HasLocalDirectionalCoverBreakThreat(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (soldier == null || h == null || h.Tr == null)
                return false;

            bool underIncomingFire = now < h.Vision.UnderFireUntil;
            Vector3 myPos = h.Tr.position;
            AiCore.ResolveTargetDestination(h);
            Vector3 frontDir = Vector3.zero;
            if (h.DestKind == AiCore.CachedDestKind.CombatCover && h.CachedCover != null)
            {
                frontDir = h.CachedCover.GetLookRotation() * Vector3.forward;
                frontDir.y = 0f;
            }
            if (frontDir.sqrMagnitude < 0.001f)
            {
                frontDir = h.Tr.forward;
                frontDir.y = 0f;
            }
            frontDir = frontDir.sqrMagnitude > 0.001f ? frontDir.normalized : Vector3.forward;

            bool hasVisibleCloseFlanker = false;
            SoldierAI ai = h.Ai != null ? h.Ai : soldier.aiController;
            IntPtr visPtr = ai != null ? AiCore.GetRawVisibleTargetPtr(ai) : IntPtr.Zero;
            Spottable visSp = visPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(visPtr) : null;
            if (ai != null &&
                ai.HasEnemyAndCanFireAtHim &&
                visSp != null &&
                AiCore.TryGetSpottableCenter(visSp, out Vector3 visPos))
            {
                Vector3 toVis = visPos - myPos;
                toVis.y = 0f;
                float visSq = toVis.sqrMagnitude;
                if (visSq <= 16.0f * 16.0f)
                {
                    hasVisibleCloseFlanker = true;
                }
                else if (visSq <= 45.0f * 45.0f && visSq > 0.25f)
                {
                    float dot = Vector3.Dot(toVis / Mathf.Sqrt(visSq), frontDir);
                    if (dot < 0.35f)
                        hasVisibleCloseFlanker = true;
                }
            }

            float acousticDist = -1f;
            float acousticDot = 1.0f;
            string fac = AiCore.GetCachedFaction(h, now);
            if (!string.IsNullOrEmpty(fac) &&
                VisionPatches.TryGetNearestCloseAcousticThreat(myPos, fac, now, out Vector3 soundPos, out float sDist, out _) &&
                sDist <= 24.0f)
            {
                Vector3 toSound = soundPos - myPos;
                toSound.y = 0f;
                if (toSound.sqrMagnitude > 0.25f)
                {
                    acousticDist = sDist;
                    acousticDot = Vector3.Dot(toSound.normalized, frontDir);
                }
            }

            return HasLocalDirectionalCoverBreakThreat(underIncomingFire, hasVisibleCloseFlanker, acousticDist, acousticDot);
        }

        internal static float ComputeCoverSettleDuration(
            bool isVantageOrWindow,
            bool isDefenderOrGarrison,
            bool isOverwatchRole,
            bool inActiveCombat,
            float disciplineScale)
        {
            float scale = Mathf.Clamp(disciplineScale, 0.50f, 2.00f);
            if (inActiveCombat)
            {
                float activeBase = (isVantageOrWindow || isOverwatchRole) ? 18.0f : (isDefenderOrGarrison ? 15.0f : 10.0f);
                return Mathf.Clamp(activeBase * scale, 6.0f, 26.0f);
            }

            float quietBase = (isVantageOrWindow || isOverwatchRole) ? 40.0f : (isDefenderOrGarrison ? 32.0f : 25.0f);
            return Mathf.Clamp(quietBase * scale, 15.0f, 55.0f);
        }

        internal static bool IsCoverSpotVantageOrWindow(CombatCover cc, Vector3 soldierPos)
        {
            if (!AiCore.IsCombatCoverIntact(cc))
                return false;

            Vector3 pos = cc.GetCoverPosition();
            if (pos.y >= soldierPos.y + 1.6f)
                return true;

            return cc.GetCoverPose() == SoldierPose.Idle && AiCore.HasLowCeilingOverhead(pos, 5.5f);
        }

        private static bool CanBotPreferVantageOverwatch(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Squad sq,
            Vector3 myPos,
            float curSupp,
            float now,
            out bool isOverwatchRole,
            out bool isDefenderOrGarrison,
            out Vector3 taskCenter,
            out float taskRadius)
        {
            isOverwatchRole = false;
            isDefenderOrGarrison = false;
            taskCenter = Vector3.zero;
            taskRadius = 24f;

            if (soldier == null || h == null || sq == null || soldier.IsOnVehicle() || soldier.isBleeding || soldier.IsCarryingBody() || curSupp >= 42f)
                return false;

            if (soldier.aiController != null && soldier.aiController.HeldMortar != null)
                return false;

            SoldierPersonality pers = GetPersonality(soldier);
            isOverwatchRole = pers >= SoldierPersonality.Gunner_Anchor && pers <= SoldierPersonality.Marksman_Spotter;
            bool isDefensiveRifle = (pers >= SoldierPersonality.Rifleman_Regular && pers <= SoldierPersonality.Rifleman_Grenadier) ||
                                    (pers >= SoldierPersonality.Leader_Spearhead && pers <= SoldierPersonality.Leader_OldGuard);
            if (!isOverwatchRole && !isDefensiveRifle)
                return false;

            SquadTask task = sq.currentTask;
            if (task != null)
            {
                taskCenter = task.GetTaskDestination();
                taskRadius = Mathf.Max(10f, task.GetTaskAreaRadius());
            }

            string fac = AiCore.GetCachedFaction(h, now);
            isDefenderOrGarrison = AiCore.IsAsymmetricDefender(fac) ||
                                   task == null ||
                                   sq.order == Order.defend;

            if (!isDefenderOrGarrison && !isOverwatchRole)
                return false;

            int liveCount = 0;
            int vantageCount = 0;
            IntPtr sqPtr = sq.Pointer;
            int wsCount = AiCore.WorldSoldierCount;
            var ws = AiCore.WorldSoldiers;
            for (int i = 0; i < wsCount; i++)
            {
                if (ws[i].SquadPtr != sqPtr || ws[i].Ptr == soldier.Pointer)
                    continue;

                Soldier m = ws[i].Ref;
                if (m == null || m.IsDead)
                    continue;

                liveCount++;
                AiDestination td = m.targetDestination;
                if (td == null)
                    continue;

                CombatCover mcc = td.TryCast<CombatCover>();
                if (mcc == null || !AiCore.IsCombatCoverIntact(mcc))
                    continue;

                Vector3 mCovPos = mcc.GetCoverPosition();
                if (mCovPos.y >= myPos.y + 1.8f ||
                    (mcc.GetCoverPose() == SoldierPose.Idle && AiCore.HasLowCeilingOverhead(mCovPos, 5.5f)))
                {
                    vantageCount++;
                }
            }

            int maxSlots = isDefenderOrGarrison
                ? (liveCount <= 5 ? 2 : 3)
                : Mathf.Min(2, Mathf.Max(1, (liveCount * 2) / 5));

            return vantageCount < maxSlots;
        }

        private static bool TryUpgradeToVantageOrWindowCover(SoldierAI ai, Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (ai == null || soldier == null || h == null || h.Tr == null || soldier.joinedSquad == null)
                return false;

            Vector3 myPos = h.Tr.position;
            if (!CanBotPreferVantageOverwatch(
                    soldier,
                    h,
                    soldier.joinedSquad,
                    myPos,
                    soldier.GetSuppressionValue(),
                    now,
                    out bool isOverwatchRole,
                    out bool isDefenderOrGarrison,
                    out Vector3 taskCenter,
                    out float taskRadius))
            {
                return false;
            }

            var octree = CoverManager.staticCovers;
            if (octree == null)
                return false;

            var nearby = AiCore.GetNearbyCoversNonAlloc(octree, myPos, 18.5f);
            if (nearby == null || nearby.Count == 0)
                return false;

            string myFaction = AiCore.GetCachedFaction(h, now);
            Vector3 threatDir = GetEffectiveThreatDirection(soldier, soldier.joinedSquad, myPos, h.Tr.forward);
            var unreachable = soldier.nonReachableCovers;
            float maxObjDist = isDefenderOrGarrison ? (taskRadius * 1.25f + 10f) : (taskRadius * 1.05f);
            float maxObjDistSq = maxObjDist * maxObjDist;

            AiCore.EnsureWorldSnapshot();
            CombatCover bestVantage = null;
            float bestScore = float.MaxValue;

            IntPtr prevQuery = AiCore.BeginCoverQueryForSoldier(soldier.Pointer);
            try
            {
                int count = nearby.Count;
                int stride = AiCore.GetCoverScanParams(count, 40, soldier.Pointer, out int startOff);
                IntPtr coverCls = AiCore.CombatCoverClassPtr;
                for (int i = startOff; i < count; i += stride)
                {
                    AiDestination dest = nearby[i];
                    if (dest == null || dest.Pointer == IntPtr.Zero)
                        continue;
                    if (unreachable != null && unreachable.Contains(dest))
                        continue;

                    IntPtr destPtr = dest.Pointer;
                    if (TryGetCachedStaticCoverMeta(destPtr, out StaticCoverMeta preMeta))
                    {
                        float preDy = preMeta.Pos.y - myPos.y;
                        if (preDy < -1.0f || preDy > 7.5f)
                            continue;
                        if (taskCenter != Vector3.zero)
                        {
                            float dx = preMeta.Pos.x - taskCenter.x;
                            float dz = preMeta.Pos.z - taskCenter.z;
                            if (dx * dx + dz * dz > maxObjDistSq)
                                continue;
                        }
                    }
                    else if (!AiCore.IsNativePtrAssignableTo(destPtr, coverCls))
                    {
                        continue;
                    }

                    CombatCover cc = dest.TryCast<CombatCover>();
                    if (!AiCore.IsCombatCoverIntact(cc))
                        continue;

                    StaticCoverMeta meta = GetOrCacheStaticCoverMeta(cc, destPtr);
                    Vector3 covPos = meta.Pos;
                    float dy = covPos.y - myPos.y;
                    if (dy < -1.0f || dy > 7.5f)
                        continue;

                    bool isElevated = dy >= 2.0f;
                    bool isIndoorWindow = (SoldierPose)meta.Pose == SoldierPose.Idle && GetStaticCoverIsIndoorCached(destPtr, covPos, now);
                    if (!isElevated && !isIndoorWindow)
                        continue;

                    if (taskCenter != Vector3.zero)
                    {
                        float dx = covPos.x - taskCenter.x;
                        float dz = covPos.z - taskCenter.z;
                        if (dx * dx + dz * dz > maxObjDistSq)
                            continue;
                    }

                    float threatDot = AiCore.VecSqrMag(in meta.FwdFlat) > 0.001f ? Vector3.Dot(meta.FwdFlat, threatDir) : 0f;
                    if (threatDot < 0.45f)
                        continue;

                    if (!cc.IsCoverAvailable(threatDir, myFaction))
                        continue;

                    AiCore.EvaluateCoverSpotCrowding(
                        destPtr,
                        covPos,
                        myFaction,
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

                    AiCore.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float crowdMult, out float crowdAdd);
                    float dSq = (covPos - myPos).sqrMagnitude;
                    float score = dSq * (isElevated ? (isOverwatchRole ? 0.30f : 0.44f) : (isOverwatchRole ? 0.36f : 0.50f)) * crowdMult + crowdAdd;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestVantage = cc;
                    }
                }
            }
            finally
            {
                AiCore.EndCoverQueryForSoldier(prevQuery);
            }

            if (bestVantage == null)
                return false;

            if (!AiCore.AssignBotCoverOrDestination(ai, soldier, bestVantage.Cast<AiDestination>()))
                return false;

            float holdScale = GetCoverDisciplineHoldScale();
            h.Stance.SettledCoverPtr = bestVantage.Pointer;
            h.Stance.CoverSettledUntil = now + ComputeCoverSettleDuration(true, isDefenderOrGarrison, isOverwatchRole, false, holdScale);
            h.Stance.LocalCoverProtectedUntil = now + 35.0f * holdScale;
            h.Stance.NextVantageSeekTime = now + 45.0f;
            CoverSettledHoldsCount++;
            return true;
        }

        internal static bool EmergentTryDefenderPerimeterPatrol(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Squad sq,
            Vector3 myPos,
            float now)
        {
            if (ai == null || soldier == null || h == null || sq == null ||
                soldier.IsOnVehicle() || soldier.isBleeding || soldier.IsCarryingBody() ||
                soldier.IsOnCover() || ai.IsMoving() || AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero || soldier.GetSuppressionValue() >= 10f ||
                !AiCore.CanBotMoveAutonomously(soldier))
            {
                return false;
            }

            // Skip MGs/Marksmen already in elevated/window overwatch; keep ~12.5% of un-covered squad as roaming perimeter sentries.
            SoldierPersonality pers = GetPersonality(soldier);
            if (pers >= SoldierPersonality.Gunner_Anchor && pers <= SoldierPersonality.Marksman_Spotter)
                return false;
            if ((AiCore.GetDeterministicHash(h.Ptr, 503) & 7) != 0)
                return false;

            if (now < h.Stance.NextVantageSeekTime)
                return false;
            h.Stance.NextVantageSeekTime = now + 45.0f + (AiCore.GetDeterministicHash(h.Ptr, 509) & 15) * 1.5f;

            SquadTask task = sq.currentTask;
            if (task == null)
                return false;

            Vector3 objCenter = task.GetTaskDestination();
            float objRad = Mathf.Max(12f, task.GetTaskAreaRadius());
            if ((objCenter - myPos).sqrMagnitude > (objRad * 1.15f) * (objRad * 1.15f))
                return false;

            var octree = CoverManager.staticCovers;
            if (octree == null)
                return false;

            float phaseAngle = ((int)(now / 22f) + (AiCore.GetDeterministicHash(h.Ptr, 521) & 7)) * 0.785398f;
            Vector3 patrolAnchor = objCenter + new Vector3(Mathf.Cos(phaseAngle), 0f, Mathf.Sin(phaseAngle)) * (objRad * 0.65f);
            var nearby = AiCore.GetNearbyCoversNonAlloc(octree, patrolAnchor, 14.0f);
            if (nearby == null || nearby.Count == 0)
                return false;

            string fac = AiCore.GetCachedFaction(h, now);
            Vector3 threatDir = GetEffectiveThreatDirection(soldier, sq, patrolAnchor, h.Tr != null ? h.Tr.forward : Vector3.forward);
            var unreachable = soldier.nonReachableCovers;
            float maxObjDistSq = (objRad * 1.05f) * (objRad * 1.05f);

            AiCore.EnsureWorldSnapshot();
            CombatCover bestPatrolCover = null;
            float bestScore = float.MaxValue;
            IntPtr prevQuery = AiCore.BeginCoverQueryForSoldier(soldier.Pointer);
            try
            {
                int count = nearby.Count;
                int stride = AiCore.GetCoverScanParams(count, 40, soldier.Pointer, out int startOff);
                IntPtr coverCls = AiCore.CombatCoverClassPtr;
                for (int i = startOff; i < count; i += stride)
                {
                    AiDestination dest = nearby[i];
                    if (dest == null || dest.Pointer == IntPtr.Zero)
                        continue;
                    if (unreachable != null && unreachable.Contains(dest))
                        continue;

                    IntPtr destPtr = dest.Pointer;
                    if (TryGetCachedStaticCoverMeta(destPtr, out StaticCoverMeta preMeta))
                    {
                        if (Mathf.Abs(preMeta.Pos.y - myPos.y) > 6.5f ||
                            (preMeta.Pos - myPos).sqrMagnitude < 8.0f * 8.0f ||
                            (preMeta.Pos - objCenter).sqrMagnitude > maxObjDistSq)
                        {
                            continue;
                        }
                    }
                    else if (!AiCore.IsNativePtrAssignableTo(destPtr, coverCls))
                    {
                        continue;
                    }

                    CombatCover cc = dest.TryCast<CombatCover>();
                    if (!AiCore.IsCombatCoverIntact(cc))
                        continue;

                    StaticCoverMeta meta = GetOrCacheStaticCoverMeta(cc, destPtr);
                    Vector3 covPos = meta.Pos;
                    if (Mathf.Abs(covPos.y - myPos.y) > 6.5f)
                        continue;
                    if ((covPos - myPos).sqrMagnitude < 8.0f * 8.0f)
                        continue;
                    if ((covPos - objCenter).sqrMagnitude > maxObjDistSq)
                        continue;
                    if (!cc.IsCoverAvailable(threatDir, fac))
                        continue;

                    AiCore.EvaluateCoverSpotCrowding(
                        destPtr,
                        covPos,
                        fac,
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

                    AiCore.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float crowdMult, out float crowdAdd);
                    float dSq = (covPos - patrolAnchor).sqrMagnitude * crowdMult + crowdAdd;
                    if (dSq < bestScore)
                    {
                        bestScore = dSq;
                        bestPatrolCover = cc;
                    }
                }
            }
            finally
            {
                AiCore.EndCoverQueryForSoldier(prevQuery);
            }

            if (bestPatrolCover == null)
                return false;

            if (!AiCore.AssignBotCoverOrDestination(ai, soldier, bestPatrolCover.Cast<AiDestination>(), requestImmediatePath: true))
                return false;

            h.Stance.LocalCoverProtectedUntil = now + 35.0f;
            return true;
        }

        private static bool TrySeekNearbyCover(SoldierAI ai, Soldier soldier)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            if (!AiCore.IsUnityAlive(ai) || h == null || !AiCore.IsUnityAlive(h.Tr) || AiCore.IsOnVehicleFast(soldier))
                return false;

            var sParams = soldier.Params;
            if (sParams != null && (!sParams.canMove || !sParams.findCoverWhenSuppressed))
                return false;

            if (!soldier.isBleeding)
            {
                AiCore.CachedDestKind dk = AiCore.ResolveTargetDestination(h);
                if (dk == AiCore.CachedDestKind.MedicHeal || dk == AiCore.CachedDestKind.VehicleRepair)
                    return false;
            }

            Vector3 myPos = AiCore.FastGetPosition(h.Tr);
            float now = AiCore.FastTime;

            AiCore.CachedDestKind coverDk = AiCore.ResolveTargetDestination(h);
            bool hasNoCoverDest = coverDk == AiCore.CachedDestKind.DestinationWithoutCover && !ReferenceEquals(h.CachedNoCoverDest, null) && h.CachedNoCoverDest.Pointer != IntPtr.Zero;
            bool hasIntactCombatCover = coverDk == AiCore.CachedDestKind.CombatCover && AiCore.IsCombatCoverIntact(h.CachedCover);
            float destDistSq = float.MaxValue;
            if (hasNoCoverDest)
                destDistSq = AiCore.VecDistSq(h.CachedNoCoverDest.GetCoverPosition(), in myPos);
            else if (hasIntactCombatCover)
                destDistSq = AiCore.VecDistSq(h.CachedCover.GetCoverPosition(), in myPos);

            bool isMovingOrPathingCover = AiCore.IsMovingFast(h, ai, now) || AiCore.HasPathFast(ai) || AiCore.HasPathRequestFast(ai);
            if (HasCommittedOrSettledCoverDestination(
                    soldier.IsOnCover(),
                    hasNoCoverDest,
                    hasIntactCombatCover,
                    now < h.Stance.LocalCoverProtectedUntil,
                    destDistSq,
                    isMovingOrPathingCover))
            {
                return true;
            }

            if (now >= h.Stance.NextLocalCoverSeekTime)
            {
                h.Stance.NextLocalCoverSeekTime = now + 3.5f;

                string myFaction = AiCore.GetCachedFaction(h, now);
                Squad covSqInit = AiCore.GetCachedSquad(h, now);
                bool isOnBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
                                  AiCore.IsOnBridgeOrNarrowCrossing(myPos);
                bool currentlyIndoors = !isOnBridge && AiCore.HasLowCeilingOverhead(myPos, 5.5f);
                Vector3 trFwd = AiCore.FastGetForward(h.Tr);
                Vector3 threatDir = GetEffectiveThreatDirection(
                    soldier,
                    covSqInit,
                    myPos,
                    trFwd,
                    out bool isCrossfire,
                    out bool hasDirectTarget);
                Transform rootTr = AiCore.IsUnityAlive(h.RootTr) ? h.RootTr : h.Tr.root;
                bool indoorsAlreadySheltered = currentlyIndoors &&
                                               IsPositionShelteredByFrontCover(myPos, threatDir, rootTr, 2.35f);
                Vector3 threatOrigin3D;
                if (AiCore.TryGetVisibleTargetCenterFast(ai, out Vector3 visPos))
                    threatOrigin3D = visPos;
                else if (VisionPatches.TryGetNearestEnemyGunfirePosition(myPos, myFaction, 200f, 4.0f, out Vector3 gfPos))
                    threatOrigin3D = AiCore.Vec3(gfPos.x, gfPos.y + 1.4f, gfPos.z);
                else
                    threatOrigin3D = AiCore.Vec3(myPos.x + threatDir.x * 28.0f, myPos.y + threatDir.y * 28.0f + 1.8f, myPos.z + threatDir.z * 28.0f);

                float curSupp = AiCore.GetSuppressionFast(soldier);
                bool isOverwatchRole = false;
                bool isDefenderOrGarrison = false;
                Vector3 taskCenter = AiCore.VecZero;
                float taskRadius = 24f;
                bool wantsVantage = !isOnBridge &&
                                    CanBotPreferVantageOverwatch(
                                        soldier,
                                        h,
                                        covSqInit,
                                        myPos,
                                        curSupp,
                                        now,
                                        out isOverwatchRole,
                                        out isDefenderOrGarrison,
                                        out taskCenter,
                                        out taskRadius);
                float maxObjDistSq = 0f;
                if (wantsVantage && AiCore.VecSqrMag(in taskCenter) > 0.0001f)
                {
                    float maxObjDist = isDefenderOrGarrison ? (taskRadius * 1.25f + 10f) : (taskRadius * 1.05f);
                    maxObjDistSq = maxObjDist * maxObjDist;
                }
                bool hasCovSqInit = !ReferenceEquals(covSqInit, null) && covSqInit.Pointer != IntPtr.Zero;
                SquadTask initTask = hasCovSqInit ? covSqInit.currentTask : null;
                bool inObjExposedDefender = !isOnBridge &&
                                            curSupp < 25f &&
                                            hasCovSqInit &&
                                            !ReferenceEquals(initTask, null) &&
                                            initTask.Pointer != IntPtr.Zero &&
                                            initTask.IsInsideTaskArea(myPos, 1.15f) &&
                                            (AiCore.IsAsymmetricDefender(myFaction) || covSqInit.order == Order.defend);
                bool hasActiveWater = AiCore.TryGetActiveWaterLevel(out float activeWaterY);
                bool nearBeachOrWaterline = hasActiveWater && myPos.y <= activeWaterY + 4.5f;
                bool onDryGroundAboveWater = hasActiveWater && myPos.y > activeWaterY + 0.55f;
                float earlyPruneScoreMult = (wantsVantage || inObjExposedDefender) ? 0.08f : (nearBeachOrWaterline ? 0.12f : 0.20f);
                CombatCover bestCover = null;
                float bestScoreSq = float.MaxValue;
                float bestRawDistSq = float.MaxValue;

                CombatCover bestCov0 = null, bestCov1 = null, bestCov2 = null;
                Vector3 bestCovPos0 = AiCore.VecZero, bestCovPos1 = AiCore.VecZero, bestCovPos2 = AiCore.VecZero;
                float bestCovScore0 = float.MaxValue, bestCovScore1 = float.MaxValue, bestCovScore2 = float.MaxValue;
                float bestCovDistSq0 = float.MaxValue, bestCovDistSq1 = float.MaxValue, bestCovDistSq2 = float.MaxValue;
                bool bestCovIndoor0 = false, bestCovIndoor1 = false, bestCovIndoor2 = false;

                float coverHoldDelta = VisionConfig.CoverDisciplinePreset != null
                    ? (VisionConfig.CoverDisciplinePreset.Value <= 0 ? -1.5f : (VisionConfig.CoverDisciplinePreset.Value >= 2 ? 2.0f : 0f))
                    : 0f;
                float holdScale = GetCoverDisciplineHoldScale();
                float baseSeekRadius = VisionConfig.CoverSeekRadiusMeters != null
                    ? AiCore.Clamp(VisionConfig.CoverSeekRadiusMeters.Value, 10.0f, 32.0f)
                    : 14.0f;

                bool isDefenderSpread = isDefenderOrGarrison ||
                                        inObjExposedDefender ||
                                        (hasCovSqInit && covSqInit.order == Order.defend);
                IntPtr currentDestPtr = soldier.HasDestinationAssigned ? AiCore.GetRawTargetDestinationPtr(soldier) : IntPtr.Zero;
                bool hasBldgStrongpoint = false;
                SquadBlackboard bldgBoard = default;
                bool isBldgAssaulter = false;
                if (hasCovSqInit && _squadBlackboards.TryGetValue(covSqInit.Pointer, out bldgBoard))
                {
                    hasBldgStrongpoint = bldgBoard.HasBuildingStrongpoint && now < bldgBoard.BuildingHoldUntil;
                    if (hasBldgStrongpoint)
                    {
                        SoldierPersonality covPers = GetPersonality(soldier);
                        isBldgAssaulter = covPers >= SoldierPersonality.Assaulter_Shock &&
                                          covPers <= SoldierPersonality.Assaulter_Skirmisher;
                    }
                }

                AiCore.EnsureWorldSnapshot();
                var octree = CoverManager.staticCovers;
                if (octree != null)
                {
                    Vector3 coverSearchOrigin = inObjExposedDefender ? AiCore.VecAddScaled(in myPos, in threatDir, 6.0f) : myPos;
                    float coverSearchRadius = inObjExposedDefender
                        ? AiCore.Max(26.0f, baseSeekRadius + 6.0f)
                        : (wantsVantage ? AiCore.Max(18.5f, baseSeekRadius + 2.5f) : baseSeekRadius);
                    var nearby = AiCore.GetNearbyCoversNonAlloc(octree, coverSearchOrigin, coverSearchRadius);
                    if (nearby != null && nearby.Count > 0)
                    {
                        var unreachable = soldier.nonReachableCovers;
                        IntPtr prevQuery = AiCore.BeginCoverQueryForSoldier(soldier.Pointer);
                        try
                        {
                            int count = nearby.Count;
                            int stride = AiCore.GetCoverScanParams(count, 48, soldier.Pointer, out int startOff);
                            IntPtr coverCls = AiCore.CombatCoverClassPtr;
                            float minDyPre = isOnBridge ? -1.15f : -2.4f;
                            float maxDyPre = isOnBridge ? 1.15f : (wantsVantage ? 7.5f : 2.4f);
                            int uncachedWallProbes = 0;
                            int multiSidedProbes = 0;

                            for (int i = startOff; i < count; i += stride)
                            {
                                AiDestination dest = nearby[i];
                                if (ReferenceEquals(dest, null) || dest.Pointer == IntPtr.Zero)
                                    continue;
                                if (unreachable != null && unreachable.Contains(dest))
                                    continue;

                                IntPtr destPtr = dest.Pointer;
                                if (TryGetCachedStaticCoverMeta(destPtr, out StaticCoverMeta preMeta))
                                {
                                    float preDy = preMeta.Pos.y - myPos.y;
                                    if (preDy < minDyPre || preDy > maxDyPre)
                                        continue;
                                    if (wantsVantage && preDy >= 1.8f && maxObjDistSq > 0f)
                                    {
                                        float pdx = preMeta.Pos.x - taskCenter.x;
                                        float pdz = preMeta.Pos.z - taskCenter.z;
                                        if (pdx * pdx + pdz * pdz > maxObjDistSq)
                                            continue;
                                    }
                                    float preDSq = AiCore.VecDistSq(in preMeta.Pos, in myPos);
                                    if (indoorsAlreadySheltered && preDSq > 8.5f * 8.5f)
                                        continue;
                                    if (preDSq * earlyPruneScoreMult >= bestCovScore2)
                                        continue;
                                }
                                else if (!AiCore.IsNativePtrAssignableTo(destPtr, coverCls))
                                {
                                    continue;
                                }

                                CombatCover cc = dest.TryCast<CombatCover>();
                                if (!AiCore.IsCombatCoverIntact(cc))
                                    continue;

                                StaticCoverMeta covMeta = GetOrCacheStaticCoverMeta(cc, destPtr);
                                Vector3 covPos = covMeta.Pos;
                                float dy = covPos.y - myPos.y;
                                if (dy < minDyPre || dy > maxDyPre)
                                    continue;

                                if (wantsVantage && dy >= 1.8f && maxObjDistSq > 0f)
                                {
                                    float dx = covPos.x - taskCenter.x;
                                    float dz = covPos.z - taskCenter.z;
                                    if (dx * dx + dz * dz > maxObjDistSq)
                                        continue;
                                }

                                float dSq = AiCore.VecDistSq(in covPos, in myPos);
                                if (indoorsAlreadySheltered && dSq > 8.5f * 8.5f)
                                    continue;

                                if (dSq * earlyPruneScoreMult >= bestCovScore2)
                                    continue;

                                if (isOnBridge && !AiCore.IsSafeBridgeDeckStep(myPos, covPos, out _))
                                    continue;

                                if (!cc.IsCoverAvailable(threatDir, myFaction))
                                    continue;

                                AiCore.EvaluateCoverSpotCrowding(
                                    destPtr,
                                    covPos,
                                    myFaction,
                                    soldier.Pointer,
                                    now,
                                    checkLiveSoldiers: true,
                                    out bool exactResv,
                                    out bool hardOverlap,
                                    out float nearestFriendlySq,
                                    isDefenderSpread ? AiCore.DefenderSpreadPreferredRadius : AiCore.CoverPreferredSpacingRadius);
                                if (exactResv)
                                {
                                    AiCore.CoverReservationsBlockedCount++;
                                    continue;
                                }

                                // Reuse exposure + front-shelter result already computed by CombatCover.IsCoverAvailable
                                // so urban cover scans do not fire duplicate wall-side raycasts per candidate.
                                bool isLeewardSheltered;
                                if (TryGetCachedCoverExposure(destPtr, threatDir, now, out bool covExposed, out bool covFrontSheltered))
                                {
                                    if (VisionConfig.EnableSmartWallSideCover.Value && !isCrossfire && covExposed)
                                        continue;
                                    isLeewardSheltered = covFrontSheltered;
                                }
                                else
                                {
                                    if (VisionConfig.EnableSmartWallSideCover.Value && !isCrossfire)
                                    {
                                        if (uncachedWallProbes < 6)
                                        {
                                            uncachedWallProbes++;
                                            if (IsPositionOnExposedSideOfWall(covPos, threatDir, null, out _, out bool fbFront))
                                                continue;
                                            isLeewardSheltered = fbFront;
                                        }
                                        else
                                        {
                                            isLeewardSheltered = false;
                                        }
                                    }
                                    else
                                    {
                                        isLeewardSheltered = uncachedWallProbes < 6 &&
                                                             IsPositionShelteredByFrontCover(covPos, threatDir, null);
                                        if (isLeewardSheltered || uncachedWallProbes < 6)
                                            uncachedWallProbes++;
                                    }
                                }

                                float scoreMult = isLeewardSheltered ? 0.42f : 1.45f;

                                bool isIndoorCov = false;
                                if (!isOnBridge)
                                {
                                    if ((currentlyIndoors || isCrossfire || (!hasDirectTarget && curSupp >= 22f)) &&
                                        dSq <= 12.0f * 12.0f &&
                                        multiSidedProbes < 6)
                                    {
                                        multiSidedProbes++;
                                        if (IsPositionInMultiSidedOrIndoorShelter(covPos, out isIndoorCov, out int blockedDirs))
                                        {
                                            if (isIndoorCov)
                                                scoreMult = AiCore.Min(scoreMult, (isCrossfire || curSupp >= 22f) ? 0.22f : 0.35f);
                                            else if (blockedDirs >= 2 && (isCrossfire || (!hasDirectTarget && curSupp >= 22f)))
                                                scoreMult = AiCore.Min(scoreMult, 0.32f);
                                        }
                                    }
                                    else if (GetStaticCoverIsIndoorCached(destPtr, covPos, now))
                                    {
                                        isIndoorCov = true;
                                        scoreMult = AiCore.Min(scoreMult, 0.35f);
                                    }
                                }

                                if (indoorsAlreadySheltered && !isIndoorCov)
                                    continue;

                                if (currentlyIndoors && !isIndoorCov)
                                    scoreMult *= 2.4f;

                                bool isWindowSeat = (SoldierPose)covMeta.Pose == SoldierPose.Idle;
                                if (wantsVantage)
                                {
                                    float threatDot = AiCore.VecSqrMag(in covMeta.FwdFlat) > 0.001f ? AiCore.VecDot(in covMeta.FwdFlat, in threatDir) : 0f;
                                    if (threatDot >= 0.45f)
                                    {
                                        if (dy >= 2.0f)
                                            scoreMult *= (isOverwatchRole ? 0.30f : 0.44f);
                                        else if (dy >= 0.9f)
                                            scoreMult *= 0.65f;

                                        if (isIndoorCov && isWindowSeat && threatDot >= 0.50f)
                                            scoreMult *= (isOverwatchRole ? 0.36f : 0.50f);
                                    }
                                }

                                if (hasBldgStrongpoint && isIndoorCov && AiCore.VecDistSq(in covPos, in bldgBoard.BuildingAnchorPos) <= 14.0f * 14.0f)
                                {
                                    if (bldgBoard.BuildingBunkerDown)
                                    {
                                        scoreMult *= isWindowSeat ? 2.5f : 0.35f;
                                    }
                                    else if (isBldgAssaulter)
                                    {
                                        if (AiCore.Abs(covPos.y - bldgBoard.BuildingAnchorPos.y) <= 2.2f && !isWindowSeat)
                                            scoreMult *= 0.45f;
                                    }
                                    else if (isWindowSeat)
                                    {
                                        scoreMult *= 0.42f;
                                    }
                                }

                                float scoreSq = dSq * scoreMult;
                                if (hasActiveWater)
                                {
                                    if (covPos.y <= activeWaterY + 0.35f)
                                    {
                                        // Discourage retreating down into or selecting surf/waterline covers, while keeping them
                                        // available if a wading soldier truly has zero dry upland cover nearby.
                                        scoreSq = onDryGroundAboveWater ? (scoreSq * 14.0f + 400.0f) : (scoreSq * 6.0f + 120.0f);
                                    }
                                    else if (nearBeachOrWaterline)
                                    {
                                        if (covPos.y > myPos.y + 0.35f)
                                            scoreSq *= 0.62f;
                                        else if (covPos.y < myPos.y - 0.35f)
                                            scoreSq = scoreSq * 3.5f + 49.0f;
                                    }
                                }

                                bool isIncumbent = (currentDestPtr != IntPtr.Zero && destPtr == currentDestPtr) ||
                                                   (h.Stance.SettledCoverPtr != IntPtr.Zero && destPtr == h.Stance.SettledCoverPtr);
                                if (hardOverlap || !isDefenderSpread)
                                {
                                    AiCore.ComputeCoverCrowdingPenalty(hardOverlap, nearestFriendlySq, out float crowdMult, out float crowdAdd);
                                    scoreSq = scoreSq * crowdMult + crowdAdd;
                                }
                                else if (nearestFriendlySq < AiCore.DefenderSpreadPreferredRadius * AiCore.DefenderSpreadPreferredRadius)
                                {
                                    AiCore.EvaluateDefenderCoverSpread3D(
                                        AiCore.Sqrt(AiCore.Max(0f, nearestFriendlySq)),
                                        0f,
                                        0f,
                                        true,
                                        isIncumbent,
                                        out bool spreadPen,
                                        out float spreadMult,
                                        out float spreadAdd);
                                    if (spreadPen)
                                        scoreSq = scoreSq * spreadMult + spreadAdd;
                                }
                                if (scoreSq >= bestCovScore2)
                                    continue;

                                if (scoreSq < bestCovScore0)
                                {
                                    bestCov2 = bestCov1; bestCovPos2 = bestCovPos1; bestCovScore2 = bestCovScore1; bestCovDistSq2 = bestCovDistSq1; bestCovIndoor2 = bestCovIndoor1;
                                    bestCov1 = bestCov0; bestCovPos1 = bestCovPos0; bestCovScore1 = bestCovScore0; bestCovDistSq1 = bestCovDistSq0; bestCovIndoor1 = bestCovIndoor0;
                                    bestCov0 = cc;       bestCovPos0 = covPos;      bestCovScore0 = scoreSq;       bestCovDistSq0 = dSq;            bestCovIndoor0 = isIndoorCov;
                                }
                                else if (scoreSq < bestCovScore1)
                                {
                                    bestCov2 = bestCov1; bestCovPos2 = bestCovPos1; bestCovScore2 = bestCovScore1; bestCovDistSq2 = bestCovDistSq1; bestCovIndoor2 = bestCovIndoor1;
                                    bestCov1 = cc;       bestCovPos1 = covPos;      bestCovScore1 = scoreSq;       bestCovDistSq1 = dSq;            bestCovIndoor1 = isIndoorCov;
                                }
                                else
                                {
                                    bestCov2 = cc;       bestCovPos2 = covPos;      bestCovScore2 = scoreSq;       bestCovDistSq2 = dSq;            bestCovIndoor2 = isIndoorCov;
                                }
                            }
                        }
                        finally
                        {
                            AiCore.EndCoverQueryForSoldier(prevQuery);
                        }
                    }
                }

                // Evaluate up to 3 finalists with a single crouched 3D LOS-break raycast (+0.82m) each so bots
                // keep windowed building walls and waist-high parapets while still detecting exposed flanks.
                if (!ReferenceEquals(bestCov0, null))
                {
                    Transform ignoreRoot = rootTr;
                    for (int f = 0; f < 3; f++)
                    {
                        CombatCover cand = f == 0 ? bestCov0 : (f == 1 ? bestCov1 : bestCov2);
                        if (ReferenceEquals(cand, null))
                            break;

                        Vector3 candPos = f == 0 ? bestCovPos0 : (f == 1 ? bestCovPos1 : bestCovPos2);
                        float rawScore = f == 0 ? bestCovScore0 : (f == 1 ? bestCovScore1 : bestCovScore2);
                        float candDistSq = f == 0 ? bestCovDistSq0 : (f == 1 ? bestCovDistSq1 : bestCovDistSq2);
                        bool candIsIndoor = f == 0 ? bestCovIndoor0 : (f == 1 ? bestCovIndoor1 : bestCovIndoor2);

                        Vector3 crouchShelterPos = AiCore.Vec3(candPos.x, candPos.y + 0.82f, candPos.z);
                        Vector3 toThreat = AiCore.VecSub(in threatOrigin3D, in crouchShelterPos);
                        float dist = AiCore.VecMag(in toThreat);
                        bool breaksLos = dist > 0.6f &&
                                         AiCore.RaycastEnvironment(crouchShelterPos, AiCore.VecScale(in toThreat, 1f / dist), AiCore.Min(dist, 25.0f), ignoreRoot, out _);
                        float losFactor = breaksLos ? 0.48f : (candIsIndoor ? 1.10f : 1.55f);
                        float adjScore = rawScore * losFactor;
                        if (adjScore < bestScoreSq)
                        {
                            bestScoreSq = adjScore;
                            bestRawDistSq = candDistSq;
                            bestCover = cand;
                        }
                    }
                }

                // If already sheltered indoors behind a wall or window sill and no closer indoor node beats it, stay put.
                if (indoorsAlreadySheltered && ReferenceEquals(bestCover, null))
                {
                    h.Stance.NoLocalCoverUntil = 0f;
                    h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + AiCore.Clamp((5.0f + coverHoldDelta) * holdScale, 4.5f, 16.0f));
                    return true;
                }

                // Consider nearby idle/wrecked tank or armored vehicle hulls as leeward physical cover if closer/better than static cover!
                if (!currentlyIndoors &&
                    bestRawDistSq > 4.5f * 4.5f &&
                    TryFindTankHullCoverOrEscortSpot(soldier, myPos, threatDir, false, out Vector3 tankCoverPos, out _) &&
                    (!VisionConfig.EnableFriendlyFireAvoidance.Value || !AiCore.IsCoverInPlayerAimLane(tankCoverPos, threatDir)) &&
                    (!isOnBridge || AiCore.IsSafeBridgeDeckStep(myPos, tankCoverPos, out tankCoverPos)))
                {
                    float tankDistSq = AiCore.VecDistSq(in tankCoverPos, in myPos);
                    if (tankDistSq * 0.55f < bestScoreSq)
                    {
                        DestinationWithoutCover tankDest = new DestinationWithoutCover(tankCoverPos, SoldierPose.Crouch);
                        h.Stance.NoLocalCoverUntil = 0f;
                        h.Stance.LocalCoverProtectedUntil = now + AiCore.Clamp((6.5f + coverHoldDelta) * holdScale, 4.5f, 16.0f);
                        AiCore.AssignBotCoverOrDestination(ai, soldier, tankDest.Cast<AiDestination>());
                        TankHullCoverUsesCount++;
                        return true;
                    }
                }

                if (AiCore.IsUnityAlive(bestCover) &&
                    AiCore.AssignBotCoverOrDestination(ai, soldier, bestCover.Cast<AiDestination>()))
                {
                    h.Stance.NoLocalCoverUntil = 0f;
                    float settleDur = ComputeCoverSettleDuration(
                        IsCoverSpotVantageOrWindow(bestCover, myPos),
                        isDefenderOrGarrison,
                        isOverwatchRole,
                        true,
                        holdScale);
                    h.Stance.SettledCoverPtr = bestCover.Pointer;
                    h.Stance.CoverSettledUntil = AiCore.Max(h.Stance.CoverSettledUntil, now + settleDur);
                    h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + AiCore.Clamp((7.5f + coverHoldDelta) * holdScale, 5.5f, 16.0f));
                    return true;
                }

                // Procedural Micro-Cover Fallback: when map-authored CombatCover nodes are sparse (e.g. Pacific jungles,
                // boulders, trees, berms), probe solid nearby terrain/props for crouched 3D-LOS-shielded micro-cover.
                if (!isOnBridge &&
                    !currentlyIndoors &&
                    ModCompat.IsEnabled(VisionConfig.EnableProceduralMicroCover, CompatYieldFlags.ProceduralMicroCover) &&
                    now >= h.Stance.NextMicroCoverProbeTime)
                {
                    h.Stance.NextMicroCoverProbeTime = now + 6.5f;
                    if (TryFindProceduralMicroCoverSpot(
                            soldier,
                            h,
                            myPos,
                            threatDir,
                            threatOrigin3D,
                            hasActiveWater,
                            activeWaterY,
                            out Vector3 microSpot))
                    {
                        DestinationWithoutCover microDest = new DestinationWithoutCover(microSpot, SoldierPose.Crouch);
                        h.Stance.NoLocalCoverUntil = 0f;
                        h.Stance.LocalCoverProtectedUntil = now + AiCore.Clamp((6.0f + coverHoldDelta) * holdScale, 4.5f, 16.0f);
                        AiCore.AssignBotCoverOrDestination(ai, soldier, microDest.Cast<AiDestination>());
                        ProceduralMicroCoversFoundCount++;
                        return true;
                    }
                }

                // Bridge Parapet / Balustrade / Pillar wall-hug fallback when static cover nodes weren't baked onto the span
                if (isOnBridge &&
                    TryFindBridgeParapetOrPillarSpot(soldier, myPos, threatDir, out Vector3 parapetSpot) &&
                    (!VisionConfig.EnableFriendlyFireAvoidance.Value || !AiCore.IsCoverInPlayerAimLane(parapetSpot, threatDir)))
                {
                    DestinationWithoutCover bridgeDest = new DestinationWithoutCover(parapetSpot, SoldierPose.Crouch);
                    h.Stance.NoLocalCoverUntil = 0f;
                    h.Stance.LocalCoverProtectedUntil = now + AiCore.Clamp((6.5f + coverHoldDelta) * holdScale, 4.5f, 16.0f);
                    AiCore.AssignBotCoverOrDestination(ai, soldier, bridgeDest.Cast<AiDestination>());
                    return true;
                }

                h.Stance.NoLocalCoverUntil = now + 8.0f;
                if ((curSupp >= 35f || soldier.isBleeding) &&
                    !isOnBridge &&
                    !AiCore.IsOnVehicleFast(soldier) &&
                    soldier.m_pose == SoldierPose.Idle)
                {
                    SetBotPose(ai, soldier, currentlyIndoors ? SoldierPose.Crouch : SoldierPose.Prone, true);
                }
            }

            if (soldier.HasDestinationAssigned)
            {
                if (soldier.IsOnCover())
                {
                    soldier.TryToGetToActualCover();
                    return true;
                }

                CombatCover curCov = AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover
                    ? h.CachedCover
                    : null;
                if (AiCore.IsUnityAlive(curCov) && !curCov.destroyed)
                {
                    Vector3 curCovPos = curCov.GetCoverPosition();
                    bool staleWaterlineTrap = AiCore.TryGetActiveWaterLevel(out float curWaterY) &&
                                              myPos.y > curWaterY + 0.55f &&
                                              curCovPos.y <= curWaterY + 0.35f;
                    if (!staleWaterlineTrap && AiCore.VecDistSq(in curCovPos, in myPos) <= 14.0f * 14.0f)
                    {
                        soldier.TryToGetToActualCover();
                        if (!ai.IsMoving() && !ai.HasPath && !ai.HasPathRequest)
                        {
                            if (ai.moveDirectlyToward_end > now)
                                ai.moveDirectlyToward_end = 0f;
                            AiCore.ResetBotPathLockout(ai);
                            ai.UpdatePath();
                        }
                        return ai.IsMoving() || ai.HasPathRequest;
                    }
                }

                if (!AiCore.IsUnityAlive(curCov) &&
                    now < h.Stance.LocalCoverProtectedUntil)
                {
                    AiDestination curDest = soldier.targetDestination;
                    if (!ReferenceEquals(curDest, null) && curDest.Pointer != IntPtr.Zero)
                    {
                        Vector3 curDestPos = curDest.GetCoverPosition();
                        float curDestDistSq = AiCore.VecDistSq(in curDestPos, in myPos);
                        if (curDestDistSq > 1.8f * 1.8f &&
                            curDestDistSq <= 16.0f * 16.0f &&
                            (ai.IsMoving() || ai.HasPath || ai.HasPathRequest || ai.moveDirectlyToward_end > now))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool HasClearLineOfFireAtHeight(Soldier soldier, Vector3 targetPos, float dist, float lowerBarrelHeight, float upperBarrelHeight, float maxRayDist, bool targetIsVehicle = false)
        {
            if (!AiCore.IsUnityAlive(soldier) || dist <= 1.5f)
                return false;

            Transform tr = soldier.transform;
            if (!AiCore.IsUnityAlive(tr))
                return false;

            return HasClearLineOfFireFromPosition(AiCore.FastGetPosition(tr), tr.root, targetPos, dist, lowerBarrelHeight, upperBarrelHeight, maxRayDist, targetIsVehicle);
        }

        private static bool HasClearLineOfFireFromPosition(
            Vector3 basePos,
            Transform ignoreRoot,
            Vector3 targetPos,
            float dist,
            float lowerBarrelHeight,
            float upperBarrelHeight,
            float maxRayDist,
            bool targetIsVehicle = false)
        {
            if (dist <= 1.5f)
                return false;

            Vector3 lowerOrigin = AiCore.VecAddScaled(in basePos, in AiCore.VecUp, lowerBarrelHeight);
            Vector3 toTargetLower = AiCore.VecSub(in targetPos, in lowerOrigin);
            float lenLower = AiCore.VecMag(in toTargetLower);
            if (lenLower <= 1.0f)
                return true;

            Vector3 dirLower = AiCore.VecScale(in toTargetLower, 1f / lenLower);
            float checkDistLower = AiCore.Min(lenLower - 0.50f, maxRayDist);
            if (checkDistLower > 0.35f)
            {
                if (AiCore.RaycastEnvironment(AiCore.VecAddScaled(in lowerOrigin, in dirLower, -0.10f), dirLower, checkDistLower + 0.10f, ignoreRoot, out _, ignoreVehicles: targetIsVehicle))
                    return false;
            }

            Vector3 upperOrigin = AiCore.VecAddScaled(in basePos, in AiCore.VecUp, upperBarrelHeight);
            Vector3 toTargetUpper = AiCore.VecSub(in targetPos, in upperOrigin);
            float lenUpper = AiCore.VecMag(in toTargetUpper);
            if (lenUpper > 1.0f)
            {
                Vector3 dirUpper = AiCore.VecScale(in toTargetUpper, 1f / lenUpper);
                float checkDistUpper = AiCore.Min(lenUpper - 0.50f, maxRayDist);
                if (checkDistUpper > 0.35f)
                {
                    if (AiCore.RaycastEnvironment(AiCore.VecAddScaled(in upperOrigin, in dirUpper, -0.10f), dirUpper, checkDistUpper + 0.10f, ignoreRoot, out _, ignoreVehicles: targetIsVehicle))
                        return false;
                }
            }

            return true;
        }

        private static float GetJitteredPeekDuration(IntPtr ptr, float baseDuration)
        {
            float jitter = ((AiCore.GetDeterministicHash(ptr, 193) & 31) - 15) * 0.03f; // -0.45s .. +0.48s
            return AiCore.Max(2.6f, baseDuration + jitter);
        }

        private static bool HasClearLineOfFireAndSightFromPosition(
            Vector3 basePos,
            Transform ignoreRoot,
            Vector3 targetPos,
            float dist,
            float lowerBarrelHeight,
            float upperBarrelHeight,
            float maxRayDist,
            float eyeHeight,
            float maxEyeLintelDist,
            bool targetIsVehicle = false)
        {
            if (!HasClearLineOfFireFromPosition(basePos, ignoreRoot, targetPos, dist, lowerBarrelHeight, upperBarrelHeight, maxRayDist, targetIsVehicle))
                return false;

            if (maxEyeLintelDist > 0.25f)
            {
                // Verify local aperture/lintel clearance from actual eye height (Soldier.FacePosition: ~1.56m standing, ~1.04m crouched)
                // toward upper-torso SpotPosition so bots never stand up into blind pillbox headers or low attic/cottage window lintels.
                Vector3 eyeOrigin = AiCore.VecAddScaled(in basePos, in AiCore.VecUp, eyeHeight);
                Vector3 spotOffset = AiCore.VecAddScaled(in targetPos, in AiCore.VecUp, 0.25f);
                Vector3 toSpot = AiCore.VecSub(in spotOffset, in eyeOrigin);
                float lenEye = AiCore.VecMag(in toSpot);
                if (lenEye > 1.0f)
                {
                    Vector3 dirEye = AiCore.VecScale(in toSpot, 1f / lenEye);
                    float checkEyeDist = AiCore.Min(lenEye - 0.50f, maxEyeLintelDist);
                    if (checkEyeDist > 0.30f &&
                        AiCore.RaycastEnvironment(AiCore.VecAddScaled(in eyeOrigin, in dirEye, -0.08f), dirEye, checkEyeDist + 0.08f, ignoreRoot, out _, ignoreVehicles: targetIsVehicle))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool HasClearLineOfFireFromProne(Soldier soldier, Vector3 targetPos, float dist, bool targetIsVehicle = false)
        {
            return HasClearLineOfFireAtHeight(soldier, targetPos, dist, 0.22f, 0.32f, 15.0f, targetIsVehicle);
        }

        private static bool HasClearLineOfFireFromCrouch(Soldier soldier, Vector3 targetPos, float dist, bool targetIsVehicle = false)
        {
            if (!AiCore.IsUnityAlive(soldier) || dist <= 1.5f)
                return false;

            Transform tr = soldier.transform;
            if (!AiCore.IsUnityAlive(tr))
                return false;

            return HasClearLineOfFireAndSightFromPosition(
                AiCore.FastGetPosition(tr),
                tr.root,
                targetPos,
                dist,
                0.64f,
                0.78f,
                18.0f,
                1.04f,
                2.8f,
                targetIsVehicle);
        }

        private static Vector3 GetOverWallPeekTarget(Spottable target, Vector3 torsoPos)
        {
            if (ReferenceEquals(target, null) || target.Pointer == IntPtr.Zero || target.IsWheeledVehicleOrTank() || target.IsAirVehicle())
                return torsoPos;

            Vector3 spotPos = target.SpotPosition();
            return spotPos.y > torsoPos.y + 0.14f
                ? AiCore.VecLerp(in torsoPos, in spotPos, 0.80f)
                : torsoPos;
        }

        private static bool HasClearLineOfFireFromStanding(Soldier soldier, Vector3 targetPos, float dist, bool targetIsVehicle = false)
        {
            if (!AiCore.IsUnityAlive(soldier) || dist <= 1.5f)
                return false;

            Transform tr = soldier.transform;
            if (!AiCore.IsUnityAlive(tr))
                return false;

            return HasClearLineOfFireAndSightFromPosition(
                AiCore.FastGetPosition(tr),
                tr.root,
                targetPos,
                dist,
                1.26f,
                1.36f,
                18.0f,
                1.56f,
                3.5f,
                targetIsVehicle);
        }

        private static bool TrySidestepWallObstruction(SoldierAI ai, Soldier soldier, Vector3 targetPos, float dist, Vector3 altTargetPos = default, bool targetIsVehicle = false)
        {
            if (!AiCore.IsUnityAlive(ai) || !AiCore.IsUnityAlive(soldier))
                return false;

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            if (sh == null || !AiCore.IsUnityAlive(sh.Tr))
                return false;

            float now = AiCore.FastTime;
            if (now < sh.Stance.NextWallSidestepTime)
                return false;

            IntPtr ptr = sh.Ptr;
            sh.Stance.NextWallSidestepTime = now + 3.2f;

            Vector3 curPos = AiCore.FastGetPosition(sh.Tr);
            Vector3 toTargetXZ = AiCore.Vec3(targetPos.x - curPos.x, 0f, targetPos.z - curPos.z);
            float toTgtSq = AiCore.VecSqrMag(in toTargetXZ);
            if (toTgtSq < 0.25f)
                return false;
            toTargetXZ = AiCore.VecScale(in toTargetXZ, 1f / MathF.Sqrt(toTgtSq));

            Vector3 right = AiCore.Vec3(toTargetXZ.z, 0f, -toTargetXZ.x);
            Transform myRoot = AiCore.IsUnityAlive(sh.RootTr) ? sh.RootTr : sh.Tr.root;
            bool preferRight = (AiCore.GetDeterministicHash(ptr, 61) & 1) == 0;
            bool startIndoors = AiCore.HasLowCeilingOverhead(curPos, 5.5f);
            bool hasAlt = AiCore.VecSqrMag(in altTargetPos) > 0.01f && AiCore.VecDistSq(in altTargetPos, in targetPos) > 1e-6f;

            int envMask = AiCore.GetSolidEnvironmentMask();
            for (int dIdx = 0; dIdx < 3; dIdx++)
            {
                float stepDist = dIdx == 0 ? 0.90f : (dIdx == 1 ? 1.35f : 1.85f);
                for (int side = 0; side < 2; side++)
                {
                    bool pickRight = (side == 0) == preferRight;
                    Vector3 sideDir = pickRight ? right : AiCore.VecScale(in right, -1f);
                    if (AiCore.IsDirectionBlockedByEnvironment(AiCore.Vec3(curPos.x, curPos.y + 0.75f, curPos.z), sideDir, stepDist + 0.30f, myRoot))
                        continue;

                    Vector3 groundProbe = AiCore.Vec3(curPos.x + sideDir.x * stepDist, curPos.y + 1.25f, curPos.z + sideDir.z * stepDist);
                    if (!Physics.Raycast(groundProbe, AiCore.VecDown, out RaycastHit groundHit, 2.6f, envMask, QueryTriggerInteraction.Ignore))
                        continue;

                    if (groundHit.m_Normal.y < 0.65f)
                        continue;

                    Vector3 stepPos = groundHit.m_Point;
                    if (AiCore.Abs(stepPos.y - curPos.y) > 1.20f)
                        continue;

                    // Never sidestep a building defender out through a doorway/wall into the open
                    if (startIndoors && !AiCore.HasLowCeilingOverhead(stepPos, 5.5f))
                        continue;

                    bool crouchStepClear = HasClearLineOfFireAndSightFromPosition(stepPos, myRoot, targetPos, dist, 0.64f, 0.78f, 18.0f, 1.04f, 2.8f, targetIsVehicle) ||
                                           (hasAlt && HasClearLineOfFireAndSightFromPosition(stepPos, myRoot, altTargetPos, dist, 0.64f, 0.78f, 18.0f, 1.04f, 2.8f, targetIsVehicle));
                    bool standStepClear = !crouchStepClear &&
                                          (HasClearLineOfFireAndSightFromPosition(stepPos, myRoot, targetPos, dist, 1.26f, 1.36f, 18.0f, 1.56f, 3.5f, targetIsVehicle) ||
                                           (hasAlt && HasClearLineOfFireAndSightFromPosition(stepPos, myRoot, altTargetPos, dist, 1.26f, 1.36f, 18.0f, 1.56f, 3.5f, targetIsVehicle)));
                    if (crouchStepClear || standStepClear)
                    {
                        float doneNow = AiCore.FastTime;
                        sh.Stance.LocalCoverProtectedUntil = doneNow + 6.5f;
                        bool keepIndoorCover = startIndoors && soldier.IsOnCover() && stepDist <= 1.25f;
                        if (!keepIndoorCover && (soldier.IsOnCover() || soldier.HasDestinationAssigned))
                        {
                            SoldierPose stepPose = crouchStepClear ? SoldierPose.Crouch : SoldierPose.Idle;
                            DestinationWithoutCover sideDest = new DestinationWithoutCover(stepPos, stepPose);
                            soldier.CoverPosition(sideDest.Cast<AiDestination>());
                        }
                        Vector3 moveDest = ai.MoveDestination;
                        if (!keepIndoorCover && AiCore.VecDistSq(in moveDest, in curPos) <= 3.0f * 3.0f)
                        {
                            ai.MoveDestination = stepPos;
                        }
                        AiCore.MoveBotTowardPosition(ai, soldier, stepPos, 0.05f, 2.2f);
                        sh.Stance.NextWallSidestepTime = doneNow + 4.5f;
                        AntiStackNudges++;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryFindCornerLeanDirection(
            Soldier soldier,
            Vector3 aimPos,
            float dist,
            out Soldier.LeanDirection leanDir,
            bool targetIsVehicle = false)
        {
            leanDir = Soldier.LeanDirection.NotLeaning;
            if (!AiCore.IsUnityAlive(soldier) ||
                soldier.m_pose == SoldierPose.Prone ||
                AiCore.UsingBipodFast(soldier) ||
                dist <= 1.8f)
            {
                return false;
            }

            Transform tr = soldier.transform;
            if (!AiCore.IsUnityAlive(tr))
                return false;

            Vector3 myPos = AiCore.FastGetPosition(tr);
            Transform myRoot = tr.root;
            Vector3 toAim = AiCore.Vec3(aimPos.x - myPos.x, 0f, aimPos.z - myPos.z);
            if (AiCore.VecSqrMag(in toAim) < 0.25f)
                return false;

            Vector3 fwd = AiCore.VecNorm(in toAim);
            Vector3 right = AiCore.Vec3(fwd.z, 0f, -fwd.x);

            float lowerH, upperH, eyeH, clearH;
            if (soldier.m_pose == SoldierPose.Crouch)
            {
                lowerH = 0.64f;
                upperH = 0.78f;
                eyeH = 1.04f;
                clearH = 1.05f;
            }
            else
            {
                lowerH = 1.26f;
                upperH = 1.36f;
                eyeH = 1.56f;
                clearH = 1.55f;
            }

            float maxCheckDist = AiCore.Min(dist - 0.4f, 18.0f);
            bool preferRight = (AiCore.GetDeterministicHash(soldier.Pointer, 73) & 1) == 0;
            Vector3 clearOrigin = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, clearH);
            for (int side = 0; side < 2; side++)
            {
                bool tryRight = (side == 0) == preferRight;
                Vector3 sideDir = tryRight ? right : AiCore.VecScale(in right, -1f);
                if (AiCore.IsDirectionBlockedByEnvironment(clearOrigin, sideDir, 0.65f, myRoot))
                    continue;

                if (HasClearLineOfFireAndSightFromPosition(
                        AiCore.VecAddScaled(in myPos, in sideDir, 0.42f),
                        myRoot,
                        aimPos,
                        dist,
                        lowerH,
                        upperH,
                        maxCheckDist,
                        eyeH,
                        2.8f,
                        targetIsVehicle))
                {
                    leanDir = tryRight ? Soldier.LeanDirection.Right : Soldier.LeanDirection.Left;
                    return true;
                }
            }

            return false;
        }

        // =====================================================================
        // Smart Wall-Side Cover & Threat Direction (Stand Leeward of Weapons Fire)
        // =====================================================================
        private static Vector3 GetEffectiveThreatDirection(Soldier soldier, Squad squad, Vector3 referencePos, Vector3 fallbackDir)
        {
            return GetEffectiveThreatDirection(soldier, squad, referencePos, fallbackDir, out _, out _);
        }

        private static Vector3 GetEffectiveThreatDirection(
            Soldier soldier,
            Squad squad,
            Vector3 referencePos,
            Vector3 fallbackDir,
            out bool isCrossfire,
            out bool hasDirectTarget)
        {
            isCrossfire = false;
            hasDirectTarget = false;

            // 1. Direct personal target always takes priority: keep cover between the soldier and the enemy they are engaging!
            if (soldier != null && soldier.aiController != null &&
                AiCore.TryGetVisibleTargetCenterFast(soldier.aiController, out Vector3 ownTargetPos))
            {
                Vector3 toTarget = ownTargetPos - referencePos;
                toTarget.y = 0f;
                if (toTarget.sqrMagnitude > 0.25f)
                {
                    hasDirectTarget = true;
                    return toTarget.normalized;
                }
            }

            string faction = soldier != null
                ? AiCore.GetCachedFaction(soldier)
                : (squad != null && squad.Leader != null ? AiCore.GetCachedFaction(squad.Leader) : null);

            bool hasLiveGunfire = VisionPatches.TryGetDominantEnemyGunfireDirection(
                referencePos,
                faction,
                200.0f,
                3.8f,
                out Vector3 gunfireDir,
                out float gunfireDist,
                out isCrossfire);

            // 2. Fresh personal LastKnownTarget (< 5.0s) keeps cover anchored toward the enemy that just ducked,
            //    unless another enemy is firing from much closer (< 22m) on a different flank!
            if (soldier != null &&
                AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles sh) &&
                sh.Vision.LastKnownTarget.LastSeenTime > 0f &&
                (Time.time - sh.Vision.LastKnownTarget.LastSeenTime) <= 5.0f)
            {
                Vector3 toLk = sh.Vision.LastKnownTarget.LastSeenPos - referencePos;
                toLk.y = 0f;
                float lkDistSq = toLk.sqrMagnitude;
                if (lkDistSq > 0.25f)
                {
                    Vector3 lkDir = toLk / Mathf.Sqrt(lkDistSq);
                    if (hasLiveGunfire && gunfireDist <= 22.0f && Vector3.Dot(lkDir, gunfireDir) < 0.35f)
                    {
                        isCrossfire = true;
                        return gunfireDir;
                    }
                    hasDirectTarget = true;
                    return lkDir;
                }
            }

            if (squad != null && squad.units != null)
            {
                var units = squad.units;
                int count = units.Count;
                float bestDistSq = float.MaxValue;
                Vector3 bestToEnemy = Vector3.zero;

                for (int i = 0; i < count; i++)
                {
                    Soldier mate = units[i];
                    if (mate == null || !mate.IsAlive || mate.aiController == null) continue;
                    if (!AiCore.TryGetVisibleTargetCenterFast(mate.aiController, out Vector3 enemyPos)) continue;

                    Vector3 toEnemy = enemyPos - referencePos;
                    toEnemy.y = 0f;
                    float dSq = toEnemy.sqrMagnitude;
                    if (dSq > 0.25f && dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestToEnemy = toEnemy;
                    }
                }

                if (bestToEnemy.sqrMagnitude > 0.25f)
                {
                    Vector3 sqEnemyDir = bestToEnemy.normalized;
                    if (hasLiveGunfire && gunfireDist <= 65.0f && Vector3.Dot(sqEnemyDir, gunfireDir) < 0.35f)
                    {
                        isCrossfire = true;
                    }

                    // If an unseen enemy is actively firing much closer to this soldier (< 48m and < 0.65x squad target dist),
                    // take cover on the leeward side of the live gunfire rather than exposing our back to the shooter!
                    if (hasLiveGunfire && gunfireDist <= 48.0f && (gunfireDist * gunfireDist) < bestDistSq * 0.42f)
                        return gunfireDir;

                    return sqEnemyDir;
                }
            }

            if (hasLiveGunfire)
                return gunfireDir;

            if (AiCore.TryGetNearestAudibleEnemyVehicle(referencePos, faction, 90.0f, Time.time, out Vector3 nearVehPos, out _, out bool nearVehIsTank, out bool nearVehMoving) &&
                (nearVehIsTank || nearVehMoving))
            {
                Vector3 toVeh = nearVehPos - referencePos;
                toVeh.y = 0f;
                if (toVeh.sqrMagnitude > 0.25f)
                    return toVeh.normalized;
            }

            if (VisionConfig.EnableThreatSectorConcentration.Value &&
                soldier != null &&
                TryGetKnownThreatSectorDirection(soldier, out Vector3 sectorDir, out bool hasActiveContact) &&
                hasActiveContact &&
                sectorDir.sqrMagnitude > 0.01f)
            {
                return sectorDir;
            }

            if (AiCore.TryGetEnemySpawnDirection(faction, referencePos, out Vector3 enemySpawnDir))
            {
                return enemySpawnDir;
            }

            fallbackDir.y = 0f;
            return fallbackDir.sqrMagnitude > 0.001f ? fallbackDir.normalized : Vector3.forward;
        }

        internal static bool IsPositionShelteredByFrontCover(Vector3 pos, Vector3 threatDir, Transform ignoreRoot, float probeDist = 1.85f)
        {
            if (threatDir.sqrMagnitude < 0.001f)
                return false;

            return AiCore.IsMovementBlockedByObstacle(pos + Vector3.up * 0.46f, threatDir, probeDist) ||
                   AiCore.IsMovementBlockedByObstacle(pos + Vector3.up * 0.85f, threatDir, probeDist);
        }

        /// <summary>
        /// Checks whether an outdoor static CombatCover still has physical cover in front of it
        /// (3-ray waist/chest fan plus a low foxhole/berm rim probe so intact foxholes, trenches,
        /// snowbanks, rocks, and narrow trees are never falsely treated as destroyed).
        /// </summary>
        internal static bool IsCombatCoverPhysicallySheltered(Vector3 chkCovPos, Vector3 chkFwd)
        {
            if (chkFwd.sqrMagnitude < 0.001f)
                return true;

            Vector3 fwd = chkFwd.normalized;
            int envMask = AiCore.GetSolidEnvironmentMask();
            if (AiCore.IsMovementBlockedByObstacle(chkCovPos + Vector3.up * 0.42f, fwd, 2.45f))
                return true;

            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            Vector3 chestOrigin = chkCovPos + Vector3.up * 0.65f;
            if (Physics.Raycast(chestOrigin + right * 0.35f, fwd, 2.45f, envMask, QueryTriggerInteraction.Ignore) ||
                Physics.Raycast(chestOrigin - right * 0.35f, fwd, 2.45f, envMask, QueryTriggerInteraction.Ignore))
            {
                return true;
            }

            Vector3 rimDir = (fwd * 2.2f - Vector3.up * 0.55f).normalized;
            return Physics.Raycast(chkCovPos + Vector3.up * 0.45f, rimDir, 2.35f, envMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Checks whether <paramref name="pos"/> is inside a roofed building/bunker (<c>HasLowCeilingOverhead(6.5m)</c>)
        /// or surrounded by walls/parapets on multiple sides (trench, crater, or interior corner).
        /// </summary>
        internal static bool IsPositionInMultiSidedOrIndoorShelter(Vector3 pos, out bool isIndoorRoofed, out int blockedDirections)
        {
            isIndoorRoofed = AiCore.HasLowCeilingOverhead(pos, 6.5f);
            blockedDirections = 0;

            Vector3 waist = pos + Vector3.up * 0.62f;
            if (AiCore.IsMovementBlockedByObstacle(waist, Vector3.forward, 2.15f))
                blockedDirections++;
            if (AiCore.IsMovementBlockedByObstacle(waist, Vector3.back, 2.15f))
                blockedDirections++;
            if (AiCore.IsMovementBlockedByObstacle(waist, Vector3.right, 2.15f))
                blockedDirections++;
            if (AiCore.IsMovementBlockedByObstacle(waist, Vector3.left, 2.15f))
                blockedDirections++;

            return isIndoorRoofed || blockedDirections >= 2;
        }

        internal static bool TryGetCachedStaticCoverMeta(IntPtr covPtr, out StaticCoverMeta meta)
        {
            if (covPtr != IntPtr.Zero)
                return _staticCoverMetaCache.TryGetValue(covPtr, out meta);
            meta = default;
            return false;
        }

        internal static StaticCoverMeta GetOrCacheStaticCoverMeta(CombatCover cov, IntPtr covPtr, bool cacheIfStatic = true)
        {
            if (covPtr != IntPtr.Zero && _staticCoverMetaCache.TryGetValue(covPtr, out StaticCoverMeta meta))
                return meta;

            Vector3 pos = cov.GetCoverPosition();
            Quaternion rot = cov.GetLookRotation();
            Vector3 fwd = AiCore.QuaternionForward(in rot);
            fwd.y = 0f;
            float fSq = AiCore.VecSqrMag(in fwd);
            Vector3 fwdFlat = fSq > 0.001f ? AiCore.VecScale(in fwd, 1f / AiCore.Sqrt(fSq)) : AiCore.VecZero;

            meta = new StaticCoverMeta
            {
                Pos = pos,
                FwdFlat = fwdFlat,
                LookWideness = cov.localLookAngleWideness,
                Pose = (byte)cov.GetCoverPose()
            };

            if (cacheIfStatic && covPtr != IntPtr.Zero && !cov.IsVehicle())
            {
                if (_staticCoverMetaCache.Count > 4096)
                    _staticCoverMetaCache.Clear();
                _staticCoverMetaCache[covPtr] = meta;
            }
            return meta;
        }

        internal static bool GetStaticCoverIsIndoorCached(IntPtr covPtr, Vector3 covPos, float now)
        {
            if (covPtr != IntPtr.Zero &&
                _staticCoverMetaCache.TryGetValue(covPtr, out StaticCoverMeta meta) &&
                meta.IndoorFlag != 0 &&
                now < meta.IndoorExpireTime)
            {
                return meta.IndoorFlag == 2;
            }

            bool isIndoor = AiCore.HasLowCeilingOverhead(covPos, 5.5f);
            if (covPtr != IntPtr.Zero && _staticCoverMetaCache.TryGetValue(covPtr, out meta))
            {
                meta.IndoorFlag = isIndoor ? (byte)2 : (byte)1;
                meta.IndoorExpireTime = now + 25.0f;
                _staticCoverMetaCache[covPtr] = meta;
            }
            return isIndoor;
        }

        internal static bool TryGetCachedCoverExposure(
            IntPtr covPtr,
            Vector3 threatDir,
            float now,
            out bool isInvalid,
            out bool isFrontSheltered)
        {
            isInvalid = false;
            isFrontSheltered = false;
            if (covPtr == IntPtr.Zero || AiCore.VecSqrMag(in threatDir) < 0.001f)
                return false;

            int octant = ComputeDirectionOctant(threatDir);
            long cacheKey = ((long)covPtr << 4) | (uint)octant;
            if (_coverExposureCache.TryGetValue(cacheKey, out CoverExposureCacheEntry entry) && now < entry.ExpireTime)
            {
                isInvalid = entry.IsInvalid;
                isFrontSheltered = entry.IsFrontSheltered;
                return true;
            }
            return false;
        }

        private static bool IsPositionOnExposedSideOfWall(Vector3 pos, Vector3 threatDir, Transform ignoreRoot, out RaycastHit rearWallHit)
            => IsPositionOnExposedSideOfWall(pos, threatDir, ignoreRoot, out rearWallHit, out _);

        private static bool IsPositionOnExposedSideOfWall(Vector3 pos, Vector3 threatDir, Transform ignoreRoot, out RaycastHit rearWallHit, out bool isFrontSheltered)
        {
            rearWallHit = default;
            isFrontSheltered = false;
            if (threatDir.sqrMagnitude < 0.001f)
                return false;

            if (IsPositionShelteredByFrontCover(pos, threatDir, ignoreRoot))
            {
                isFrontSheltered = true;
                return false;
            }

            // Never mistake the interior back wall of a 1- or 2-story building, bunker, barn, or pillbox (<= 6.5m ceiling)
            // for an exposed exterior wall face!
            if (AiCore.HasLowCeilingOverhead(pos, 6.5f))
                return false;

            int obsMask = AiCore.GetMovementObstacleMask();
            bool hasRearWall =
                (Physics.Raycast(pos + Vector3.up * 0.82f, -threatDir, out rearWallHit, 1.95f, obsMask, QueryTriggerInteraction.Ignore) &&
                 Mathf.Abs(rearWallHit.normal.y) < 0.58f) ||
                (Physics.Raycast(pos + Vector3.up * 0.46f, -threatDir, out rearWallHit, 1.95f, obsMask, QueryTriggerInteraction.Ignore) &&
                 Mathf.Abs(rearWallHit.normal.y) < 0.58f);

            if (!hasRearWall)
                return false;

            // If flanked by walls/parapets on the left or right as well (e.g., inside a trench, alcove, or corner),
            // this is multi-sided cover, NOT an exposed freestanding wall face!
            Vector3 right = new Vector3(threatDir.z, 0f, -threatDir.x);
            Vector3 waist = pos + Vector3.up * 0.62f;
            if (AiCore.IsMovementBlockedByObstacle(waist, right, 2.10f) ||
                AiCore.IsMovementBlockedByObstacle(waist, -right, 2.10f))
            {
                return false;
            }

            return true;
        }

        private static bool TryValidateLeewardCandidateGround(
            Vector3 currentPos,
            Vector3 candidateXZ,
            Vector3 threatDir,
            Transform ignoreRoot,
            bool currentIsOutdoor,
            out Vector3 validPos)
        {
            validPos = Vector3.zero;
            int groundMask = AiCore.GetSolidEnvironmentMask();
            Vector3 groundRayStart = new Vector3(candidateXZ.x, currentPos.y + 1.35f, candidateXZ.z);
            if (!Physics.Raycast(groundRayStart, Vector3.down, out RaycastHit groundHit, 3.0f, groundMask, QueryTriggerInteraction.Ignore))
                return false;

            if (groundHit.normal.y < 0.65f || groundHit.collider == null || groundHit.collider.gameObject.layer == 4)
                return false;

            Vector3 candidatePos = groundHit.point;
            if (Mathf.Abs(candidatePos.y - currentPos.y) > 1.50f)
                return false;

            int obsMask = AiCore.GetMovementObstacleMask();
            if (Physics.CheckSphere(candidatePos + Vector3.up * 0.85f, 0.24f, obsMask, QueryTriggerInteraction.Ignore))
                return false;

            Vector3 right = new Vector3(threatDir.z, 0f, -threatDir.x);
            Vector3 chestPos = candidatePos + Vector3.up * 0.80f;
            if (AiCore.IsMovementBlockedByObstacle(chestPos, right, 0.35f) &&
                AiCore.IsMovementBlockedByObstacle(chestPos, -right, 0.35f))
            {
                return false;
            }

            // Allow stepping into an indoor building (HasLowCeilingOverhead) OR behind front cover!
            if (!IsPositionShelteredByFrontCover(candidatePos, threatDir, ignoreRoot) &&
                !AiCore.HasLowCeilingOverhead(candidatePos, 6.5f))
                return false;

            validPos = candidatePos;
            return true;
        }

        internal static int ComputeDirectionOctant(Vector3 flatDir)
        {
            float angleDeg = Mathf.Atan2(flatDir.x, flatDir.z) * Mathf.Rad2Deg;
            if (angleDeg < 0f) angleDeg += 360f;
            return Mathf.FloorToInt((angleDeg + 22.5f) / 45f) & 7;
        }

        private static bool TryFindShelteredSideOfWall(
            Vector3 currentPos,
            Vector3 threatDir,
            Transform ignoreRoot,
            out Vector3 shelteredPos,
            bool skipExposedCheck = false,
            Vector3 precomputedRearWallPoint = default)
        {
            shelteredPos = Vector3.zero;
            Vector3 rearWallPoint;
            if (skipExposedCheck)
            {
                rearWallPoint = precomputedRearWallPoint;
            }
            else
            {
                if (!IsPositionOnExposedSideOfWall(currentPos, threatDir, ignoreRoot, out RaycastHit rearWallHit))
                    return false;
                rearWallPoint = rearWallHit.point;
            }

            bool currentIsOutdoor = !AiCore.IsDirectionBlockedByEnvironment(currentPos + Vector3.up * 0.85f, Vector3.up, 6.0f, ignoreRoot);
            int obsMask = AiCore.GetMovementObstacleMask();

            // 1. Direct Leeward Step-Behind for walls, sandbag parapets, fences, and earthen berms up to 2.85m thick
            Vector3 probeOrigin = rearWallPoint - threatDir * 3.15f;
            if (Physics.Raycast(probeOrigin, threatDir, out RaycastHit backFaceHit, 3.10f, obsMask, QueryTriggerInteraction.Ignore))
            {
                float wallThickness = Vector3.Distance(rearWallPoint, backFaceHit.point);
                if (wallThickness >= 0.03f && wallThickness <= 2.85f)
                {
                    Vector3 candidateXZ = backFaceHit.point - threatDir * 0.85f;
                    if (TryValidateLeewardCandidateGround(currentPos, candidateXZ, threatDir, ignoreRoot, currentIsOutdoor, out shelteredPos))
                        return true;
                }
            }

            // 2. Corner Wrap-Around Fallback for solid buildings / thick bunkers (> 2.85m) where stepping straight through isn't possible
            Vector3 right = new Vector3(threatDir.z, 0f, -threatDir.x);
            for (int sideIdx = 0; sideIdx < 2; sideIdx++)
            {
                Vector3 latDir = sideIdx == 0 ? right : -right;
                for (int step = 0; step < 2; step++)
                {
                    float latDist = step == 0 ? 1.95f : 3.20f;
                    if (AiCore.IsMovementBlockedByObstacle(currentPos + Vector3.up * 0.80f, latDir, latDist))
                        break;

                    Vector3 wrapXZ = currentPos + latDir * latDist - threatDir * 1.35f;
                    if (TryValidateLeewardCandidateGround(currentPos, wrapXZ, threatDir, ignoreRoot, currentIsOutdoor, out shelteredPos))
                        return true;
                }
            }

            return false;
        }

        private static void HandleGunnerBipodAndWallMounting(SoldierAI ai, Soldier soldier, AttachmentBipod bip, Vector3 targetPos, float dist)
        {
            if (!VisionConfig.EnableGunnerBipodWallMounting.Value || !AiCore.IsUnityAlive(ai) || !AiCore.IsUnityAlive(soldier) || AiCore.IsOnVehicleFast(soldier))
                return;

            AiCore.SoldierFastHandles bipH = AiCore.GetOrCreateSoldierHandles(soldier);
            Transform tr = bipH != null ? bipH.Tr : soldier.transform;
            if (!AiCore.IsUnityAlive(tr))
                return;

            tr.GetPositionAndRotation(out Vector3 myPos, out Quaternion myRot);

            if (soldier.UsingBipod())
            {
                ai.actualPose = soldier.m_pose;
                if (ai.IsMoving() || soldier.IsCharging())
                {
                    soldier.PutAwayBipod(0.30f, false, false, false);
                    return;
                }

                if (ai.HasEnemyAndCanFireAtHim && dist > 2f)
                {
                    Vector3 toTarget = AiCore.VecSub(in targetPos, in myPos);
                    if (AiCore.HorizontalAngleToDirection(soldier, toTarget) > 60f)
                    {
                        soldier.PutAwayBipod(0.35f, false, false, false);
                    }
                }
                return;
            }

            if (soldier.IsBipodTransitioning())
            {
                ai.actualPose = soldier.m_pose;
                return;
            }

            if (!AiCore.IsUnityAlive(bip) || ai.IsMoving() || bipH == null)
                return;

            float now = AiCore.FastTime;
            if (now < bipH.Stance.NextBipodDeployCheckTime)
                return;

            bool isOnBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
                              AiCore.IsOnBridgeOrNarrowCrossing(myPos);
            bool bipHasVis = AiCore.TryResolveVisibleTargetFast(ai, out IntPtr bipVisPtr, out AiCore.SoldierFastHandles bipVisSolH, out AiCore.VehicleFastHandles bipVisVehH, out bool bipNonUnit);
            bool bipTargetIsVeh = false;
            if (bipVisVehH != null)
                bipTargetIsVeh = bipVisVehH.IsWheeledOrTank;
            else if (bipVisPtr != IntPtr.Zero && bipVisSolH == null && bipNonUnit)
                bipTargetIsVeh = AiCore.GetCachedSpottableByPtr(bipVisPtr)?.IsWheeledVehicleOrTank() ?? false;
            bool overwatchCoverMount = soldier.IsOnCover() &&
                                       (soldier.isAlerted || bipH.Vision.StationaryWatch.HasWatchDir);
            bool canEngageOrMountOverWall = ai.HasEnemyAndCanFireAtHim ||
                                            ((bipHasVis || bipVisPtr != IntPtr.Zero) && (soldier.IsOnCover() || soldier.IsTowardWall() || isOnBridge)) ||
                                            overwatchCoverMount;
            float effDist = dist > 0.1f ? dist : (overwatchCoverMount ? 25f : 0f);

            if (!canEngageOrMountOverWall || effDist <= 5.0f)
                return;

            bipH.Stance.NextBipodDeployCheckTime = now + 1.25f;

            float maxDeployAngle = isOnBridge ? 36f : 28f;
            if (soldier.isInBodyAnimation || AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in targetPos, in myPos)) > maxDeployAngle)
                return;

            if (!soldier.CanStartBipodDeploy())
                return;

            if (soldier.m_pose != SoldierPose.Prone)
            {
                if (soldier.ScanBipodSurface(bip, out Vector3 curAnchor, out Collider curSupport) && AiCore.IsUnityAlive(curSupport))
                {
                    SetBotPose(ai, soldier, soldier.m_pose);
                    if (soldier.m_pose == SoldierPose.Idle)
                    {
                        bipH.Stance.BipodStandUntil = now + 4.5f;
                    }
                    soldier.OperateBipod(bip, curAnchor, curSupport, true, false);
                    BipodsDeployed++;
                    return;
                }
            }

            Vector3 fwd = AiCore.QuaternionForward(in myRot);
            fwd.y = 0f;
            float fwdSq = AiCore.VecSqrMag(in fwd);
            fwd = fwdSq > 0.001f ? AiCore.VecScale(in fwd, 1f / MathF.Sqrt(fwdSq)) : AiCore.VecForward;
            Vector3 right = AiCore.Vec3(fwd.z, 0f, -fwd.x);
            Vector3 scanBase = AiCore.VecAddScaled(in myPos, in fwd, 0.35f);
            float feetY = myPos.y;

            // Waist-high wall / bridge balustrade mount (+0.85m scan -> Crouch)
            {
                Vector3 crouchAnchor = AiCore.VecZero;
                Collider crouchSupport = null;
                bool foundCrouchMount =
                    soldier.ScanBipodSurfaceAt(bip, AiCore.Vec3(scanBase.x, scanBase.y + 0.85f, scanBase.z), right, out crouchAnchor, out crouchSupport) &&
                    AiCore.IsUnityAlive(crouchSupport) &&
                    crouchAnchor.y > feetY + 0.45f &&
                    crouchAnchor.y < feetY + 1.05f;

                if (!foundCrouchMount && isOnBridge)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 diagRaw = AiCore.VecAddScaled(in fwd, in right, 0.52f * side);
                        Vector3 diagFwd = AiCore.VecNorm(in diagRaw);
                        Vector3 diagRight = AiCore.Vec3(diagFwd.z, 0f, -diagFwd.x);
                        Vector3 diagBase = AiCore.VecAddScaled(in myPos, in diagFwd, 0.40f);
                        if (soldier.ScanBipodSurfaceAt(bip, AiCore.Vec3(diagBase.x, diagBase.y + 0.85f, diagBase.z), diagRight, out crouchAnchor, out crouchSupport) &&
                            AiCore.IsUnityAlive(crouchSupport) &&
                            crouchAnchor.y > feetY + 0.45f &&
                            crouchAnchor.y < feetY + 1.05f)
                        {
                            foundCrouchMount = true;
                            break;
                        }
                    }
                }

                if (foundCrouchMount && (soldier.m_pose != SoldierPose.Crouch || isOnBridge || !ai.HasEnemyAndCanFireAtHim))
                {
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true);
                    bipH.Stance.BipodStandUntil = now + 3.5f;
                    bipH.Stance.NoProneUntil = now + 10.0f;
                    soldier.OperateBipod(bip, crouchAnchor, crouchSupport, true, false);
                    BipodsDeployed++;
                    return;
                }
            }

            if (soldier.m_pose != SoldierPose.Idle &&
                (isOnBridge ||
                 soldier.IsOnCover() ||
                 soldier.IsTowardWall() ||
                 IsMuzzleBlockedByWall(soldier, targetPos, dist, bipTargetIsVeh)))
            {
                Vector3 standAnchor = AiCore.VecZero;
                Collider standSupport = null;
                bool foundStandMount =
                    soldier.ScanBipodSurfaceAt(bip, AiCore.Vec3(scanBase.x, scanBase.y + 1.30f, scanBase.z), right, out standAnchor, out standSupport) &&
                    AiCore.IsUnityAlive(standSupport) &&
                    standAnchor.y > feetY + 0.92f;

                if (!foundStandMount && isOnBridge)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 diagRaw = AiCore.VecAddScaled(in fwd, in right, 0.52f * side);
                        Vector3 diagFwd = AiCore.VecNorm(in diagRaw);
                        Vector3 diagRight = AiCore.Vec3(diagFwd.z, 0f, -diagFwd.x);
                        Vector3 diagBase = AiCore.VecAddScaled(in myPos, in diagFwd, 0.40f);
                        if (soldier.ScanBipodSurfaceAt(bip, AiCore.Vec3(diagBase.x, diagBase.y + 1.30f, diagBase.z), diagRight, out standAnchor, out standSupport) &&
                            AiCore.IsUnityAlive(standSupport) &&
                            standAnchor.y > feetY + 0.92f)
                        {
                            foundStandMount = true;
                            break;
                        }
                    }
                }

                if (foundStandMount)
                {
                    SetBotPose(ai, soldier, SoldierPose.Idle, true);
                    bipH.Stance.BipodStandUntil = now + 4.5f;
                    bipH.Stance.NextStanceDropAllowed = now + 4.5f;
                    bipH.Stance.NoProneUntil = now + 10.0f;
                    soldier.StartCoroutine(soldier.RetryBipodDeployAfterStanding());
                    BipodsDeployed++;
                    return;
                }
            }

            bool canTryProneBipod = now >= bipH.Stance.NoProneUntil &&
                                    !soldier.IsOnCover() &&
                                    !soldier.IsTowardWall();

            if (dist > 8.5f && canTryProneBipod &&
                HasClearLineOfFireFromProne(soldier, targetPos, dist, bipTargetIsVeh))
            {
                if (soldier.m_pose == SoldierPose.Prone)
                {
                    soldier.BipodCheck(true);
                    if (soldier.UsingBipod())
                    {
                        BipodsDeployed++;
                    }
                    else
                    {
                        bipH.Stance.NoProneUntil = now + 12.0f;
                    }
                }
                else
                {
                    SetBotPose(ai, soldier, SoldierPose.Prone);
                }
            }
        }

        private static IntPtr _activeSequentialUpdateSoldierPtr;

        // =====================================================================
        // PATCH 1A: Soldier.SetAlertedFor (Single-Pass Cold-Alert Unlock)
        // Eliminates the 2-cycle queue stall (> 30m) where vanilla calls
        // SetAlertedFor() mid-GetBestVisibleEnemy and rejects the target for 2.5s
        // before SequentialUpdate.Prefix ever sees now < alertEndTime.
        // =====================================================================
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SetAlertedFor))]
        public static class Soldier_SetAlertedFor_Patch
        {
            public static void Postfix(Soldier __instance)
            {
                if (_activeSequentialUpdateSoldierPtr == IntPtr.Zero ||
                    ReferenceEquals(__instance, null) ||
                    __instance.Pointer != _activeSequentialUpdateSoldierPtr ||
                    !VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDynamicHumanReactionTime.Value)
                {
                    return;
                }

                float unlockedStart = AiCore.FastTime - 2.55f;
                if (__instance.alertStartTime > unlockedStart)
                    __instance.alertStartTime = unlockedStart;
            }
        }

        // =====================================================================
        // PATCH 1: SoldierAI.SequentialUpdate
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.SequentialUpdate))]
        public static class SoldierAI_SequentialUpdate_Patch
        {
            public struct SequentialUpdateState
            {
                public AiCore.SoldierFastHandles Handles;
                public bool WasBleeding;
                public bool SkippedForPing;
                public float PrevPointGunEndTime;
                public long VanillaStartStamp;
                public Spottable PrevVisibleTarget;
                public IntPtr PrevVisibleTargetPtr;
                public float PrevVisibleDist;
                public float PrevNextAvailableShotFires;
            }

            public static bool Prefix(SoldierAI __instance, out SequentialUpdateState __state)
            {
                __state = default;
                _activeSequentialUpdateSoldierPtr = IntPtr.Zero;
                long modPreStart = HitchProfiler.BeginModScope();
                bool runVanilla = true;
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null) || AiCore.FastTimeScale <= 0.01f)
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    __state.Handles = h;
                    if (!AiCore.IsLocallyOwnedBot(h) || AiCore.IsSoldierInVehicleOrTransition(h.Ref) || AiCore.HasSurrendedFast(h.Ref))
                        return true;

                    Soldier soldier = h.Ref;
                    __state.PrevPointGunEndTime = soldier.pointGunEndTime;

                    IntPtr seqVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                    if (seqVisPtr != IntPtr.Zero &&
                        AiCore.TryGetSoldierHandles(seqVisPtr, out AiCore.SoldierFastHandles seqVisSolH) &&
                        AiCore.IsSoldierNonCombatantOrSurrendered(seqVisSolH.Ref, seqVisSolH))
                    {
                        __instance.visibleTarget = null;
                        __instance.allowFireAtEnemy = false;
                        __instance.targetInWeaponRange = false;
                        __instance.aimingEnemy = false;
                        __instance.shotFiresEnd = 0f;
                        soldier.CurrentVisibleTarget = null;
                        soldier.SetGunTriggerPressed(false);
                        h.Combat.RotateFireFrame.Frame = -1;
                        if (!ReferenceEquals(h.Vision.LastKnownTarget.Target, null) && h.Vision.LastKnownTarget.Target.Pointer == seqVisPtr)
                            h.Vision.LastKnownTarget = default;
                        seqVisPtr = IntPtr.Zero;
                    }

                    __state.PrevVisibleTargetPtr = seqVisPtr;
                    __state.PrevVisibleTarget = seqVisPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(seqVisPtr) : null;
                    __state.PrevVisibleDist = __instance.distFromTarget;
                    __state.PrevNextAvailableShotFires = __instance.nextAvailableShotFires;

                    // Prioritize multiplayer ping & frame-time stability over bot brain cycles:
                    // When hosting a room with elevated frame time, let bots coast/hang for a cycle.
                    if (AiCore.ShouldSkipBotCycleForNetworkPing())
                    {
                        __state.SkippedForPing = true;
                        if (AiCore.IsMultiplayerWithRemotePlayers() &&
                            AiCore.IsFrameSpike(0.0205f) &&
                            (seqVisPtr == IntPtr.Zero || __instance.distFromTarget > 35f))
                        {
                            // Also skip native SoldierAI.SequentialUpdate (pathfinding/octree cover queries)
                            // for bots not in close combat so the host frame finishes immediately.
                            runVanilla = false;
                            return false;
                        }
                        return true;
                    }

                    bool hasActiveContact = false;
                    Squad jSq = soldier.joinedSquad;
                    bool isSquadAware = !ReferenceEquals(jSq, null) && jSq.Pointer != IntPtr.Zero && jSq.IsEnemyAwareOfThisSquad;
                    float seqPreSupp = AiCore.GetSuppressionFast(soldier);
                    if (VisionConfig.EnableThreatSectorConcentration.Value)
                    {
                        TryGetKnownThreatSectorDirection(soldier, out _, out hasActiveContact);
                        if (hasActiveContact || isSquadAware || seqPreSupp >= 3f)
                        {
                            AiCore.RefreshAlertnessWithoutRaisingGun(soldier, 20f);
                        }
                    }

                    // Eliminate vanilla's 2.5s SetAlertedFor statue freeze (Soldier.GetBestVisibleEnemy @ 0x18074B4A8)
                    // in a single pass so SightReaction in RotateAndFireToward is the single authoritative reaction clock.
                    _activeSequentialUpdateSoldierPtr = h.Ptr;
                    AiCore.SoldierFastHandles preH = h;
                    float nowSeq = AiCore.FastTime;
                    if (VisionConfig.EnableDynamicHumanReactionTime.Value)
                    {
                        if (nowSeq < soldier.alertEndTime)
                        {
                            float unlockedStart = nowSeq - 2.55f;
                            if (soldier.alertStartTime > unlockedStart)
                                soldier.alertStartTime = unlockedStart;
                        }
                    }
                    else
                    {
                        if (VisionConfig.EnableThreatSectorConcentration.Value &&
                            (hasActiveContact || isSquadAware || seqPreSupp >= 3f))
                        {
                            float vet01 = GetVeterancy01(soldier);
                            float minAlertElapsed = (!AiCore.IsMovingFast(h, __instance, nowSeq) && hasActiveContact)
                                ? AiCore.Lerp(1.95f, 2.35f, vet01)
                                : AiCore.Lerp(1.65f, 2.15f, vet01);
                            float maxStartTime = nowSeq - minAlertElapsed;
                            if (soldier.alertStartTime > maxStartTime)
                            {
                                soldier.alertStartTime = maxStartTime;
                            }
                        }
                    }

                    if (VisionConfig.EnableEmergentDecisionEngine.Value &&
                        soldier.isBleeding &&
                        !(preH != null && preH.Emergent.HasDecision && preH.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SelfBandage))
                    {
                        // Keep vanilla SequentialUpdate combat-responsive: let H.A.R.M. schedule SelfBandage explicitly!
                        soldier.isBleeding = false;
                        __state.WasBleeding = true;
                    }
                }
                catch
                {
                    _activeSequentialUpdateSoldierPtr = IntPtr.Zero;
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.ModSeqUpdate, modPreStart);
                    if (runVanilla)
                        __state.VanillaStartStamp = HitchProfiler.Begin();
                }
                return true;
            }

            public static void Postfix(SoldierAI __instance, SequentialUpdateState __state)
            {
                _activeSequentialUpdateSoldierPtr = IntPtr.Zero;
                if (__state.VanillaStartStamp > 0L)
                    HitchProfiler.End(HitchBucket.VanSoldierSeq, __state.VanillaStartStamp);

                long modPostStart = HitchProfiler.BeginModScope();
                try
                {
                    if (ReferenceEquals(__instance, null))
                        return;

                    AiCore.SoldierFastHandles h = __state.Handles ?? AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    Soldier soldier = h != null ? h.Ref : null;
                    if (__state.WasBleeding && AiCore.IsUnityAlive(soldier))
                    {
                        soldier.isBleeding = true;
                    }

                    if (!VisionConfig.EnableMod.Value || AiCore.FastTimeScale <= 0.01f || h == null || !AiCore.IsUnityAlive(soldier) || !AiCore.IsUnityAlive(h.Tr) || !AiCore.IsAliveFast(soldier) || AiCore.IsAnyHumanPlayerSoldier(soldier))
                        return;

                    if (__state.SkippedForPing || AiCore.ShouldSkipBotCycleForNetworkPing())
                        return;

                    IntPtr ptr = h.Ptr;
                    float now = AiCore.FastTime;

                    CheckAndApplyFieldPromotion(soldier);

                    if (!AiCore.IsLocallyOwnedBot(h) || AiCore.HasSurrendedFast(soldier))
                        return;

                    if (AiCore.IsSoldierInVehicleOrTransition(soldier))
                    {
                        h.Combat.WasInVehicleOrTransition = true;
                        return;
                    }

                    if (h.Combat.WasInVehicleOrTransition)
                    {
                        h.Combat.WasInVehicleOrTransition = false;
                        h.Combat.PostDismountReadyWindowUntil = now + 2.5f;
                        if (!soldier.isSprinting && soldier.pointGunEndTime < now + 1.5f)
                            soldier.pointGunEndTime = now + 2.5f;
                        if (EvaluatePostDismountShotTimerClamp(
                                inPostDismountWindow: true,
                                now,
                                h.Combat.ThrowFireHoldUntil,
                                __instance.nextAvailableShotFires,
                                out float dismountClampedShot))
                        {
                            __instance.nextAvailableShotFires = dismountClampedShot;
                        }
                    }

                    if (ModCompat.IsExternalRescueBot(soldier))
                        return;

                    h.Tr.GetPositionAndRotation(out Vector3 myPos, out Quaternion myRot);
                    Vector3 myFwd = AiCore.QuaternionForward(in myRot);

                    if (h.Goap.PlayerTankCrewShelterUntil > 0f)
                    {
                        Squad crewSq = AiCore.GetCachedSquad(h, now);
                        if (now >= h.Goap.PlayerTankCrewShelterUntil ||
                            ReferenceEquals(crewSq, null) ||
                            crewSq.Pointer == IntPtr.Zero ||
                            !AiCore.HasAnyHumanPlayerInSquad(crewSq))
                        {
                            h.Goap.PlayerTankCrewShelterUntil = 0f;
                        }
                        else if (AiCore.ResolveTargetDestination(h) != AiCore.CachedDestKind.VehicleRepair &&
                                 !HasRealPrimaryWithAmmo(soldier))
                        {
                            AiCore.SoldierFastHandles anchorH = null;
                            bool hasAnchor = h.Goap.PlayerTankCrewAnchorPlayerPtr != IntPtr.Zero &&
                                             AiCore.TryGetSoldierHandles(h.Goap.PlayerTankCrewAnchorPlayerPtr, out anchorH) &&
                                             anchorH != null && AiCore.IsUnityAlive(anchorH.Ref) && AiCore.IsAliveFast(anchorH.Ref) &&
                                             !AiCore.IsOnVehicleFast(anchorH.Ref) && AiCore.IsUnityAlive(anchorH.Tr);
                            if (hasAnchor)
                            {
                                anchorH.Tr.GetPositionAndRotation(out Vector3 anchorPos, out Quaternion anchorRot);
                                if (AiCore.VecDistSq(in anchorPos, in myPos) > 16.0f * 16.0f)
                                {
                                    if (now >= h.Goap.NextIndividualFallbackTime)
                                    {
                                        h.Goap.NextIndividualFallbackTime = now + 2.5f;
                                        Vector3 backDir = AiCore.Vec3(myPos.x - anchorPos.x, 0f, myPos.z - anchorPos.z);
                                        float backSq = AiCore.VecSqrMag(in backDir);
                                        Vector3 stepDir = backSq > 0.25f
                                            ? AiCore.VecScale(in backDir, 1f / MathF.Sqrt(backSq))
                                            : AiCore.VecScale(AiCore.QuaternionForward(in anchorRot), -1f);
                                        Vector3 rawRegroup = AiCore.VecAddScaled(in anchorPos, in stepDir, 7.5f);
                                        bool hasW = AiCore.TryGetActiveWaterLevel(out float wY);
                                        Vector3 destPt = AiCore.TrySnapWalkableGroundProbe(myPos, rawRegroup, 4.0f, 12.0f, 0.45f, 3.0f, hasW, wY, out Vector3 snapped)
                                            ? snapped
                                            : rawRegroup;
                                        AiCore.AssignBotCoverOrDestination(__instance, soldier, new DestinationWithoutCover(destPt, SoldierPose.Crouch).Cast<AiDestination>());
                                        h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 3.5f);
                                    }
                                }
                                else if (!AiCore.IsOnCoverFast(h))
                                {
                                    if (TrySeekNearbyCover(__instance, soldier))
                                    {
                                        h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.0f);
                                    }
                                }
                                else
                                {
                                    h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.0f);
                                }
                            }
                            else if (!AiCore.IsOnCoverFast(h))
                            {
                                if (TrySeekNearbyCover(__instance, soldier))
                                {
                                    h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.0f);
                                }
                            }
                            else
                            {
                                h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.0f);
                            }
                        }
                    }

                    TickBotInventoryWeightAndDelayedWeaponRefill(h, soldier, now);

                    float vet01 = GetVeterancy01(soldier);
                    SoldierPersonality personality = GetPersonality(soldier);
                    float suppression = AiCore.GetSuppressionFast(soldier);

                    if (VisionConfig.EnableShellShockSurrender.Value &&
                        suppression >= 52f &&
                        TryEvaluateShellShockSurrender(__instance, soldier, personality, vet01, suppression))
                    {
                        return;
                    }

                    bool isOnBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
                                      AiCore.IsOnBridgeOrNarrowCrossing(myPos);
                    if (isOnBridge)
                    {
                        h.Stance.NoProneUntil = now + 3.5f;
                    }

                    if (TryHandleLiveGrenadeReflex(__instance, soldier, h, personality, vet01, isOnBridge, now))
                    {
                        return;
                    }

                    GetEffectivePeekParameters(soldier, vet01, out float maxPeekSupp, out float duckBackSupp, out float peekCooldown);

                    IntPtr curVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                    AiCore.SoldierFastHandles curVisSolH = null;
                    AiCore.VehicleFastHandles curVisVehH = null;
                    bool curVisNonUnit = false;
                    Spottable curVis = null;
                    if (curVisPtr != IntPtr.Zero)
                    {
                        bool resolvedCurVis = AiCore.TryResolveSpottableByPtr(curVisPtr, out curVisSolH, out curVisVehH, out curVisNonUnit);
                        if (resolvedCurVis)
                            curVis = AiCore.GetCachedSpottableByPtr(curVisPtr);
                        if (ReferenceEquals(curVis, null) || curVis.Pointer == IntPtr.Zero)
                            curVisPtr = IntPtr.Zero;
                    }
                    bool curVisIsWheeledOrTank = curVisPtr != IntPtr.Zero &&
                        (curVisVehH != null
                            ? curVisVehH.IsWheeledOrTank
                            : (curVisSolH == null && curVisNonUnit && curVis.IsWheeledVehicleOrTank()));

                    // Target Commitment Hysteresis (Big Firefights):
                    // Native Soldier.GetBestVisibleEnemy (0x18074ADC0) wipes CurrentVisibleTarget and picks any enemy
                    // even 0.05m closer with zero hysteresis or aim-angle preference. Hold the current visible target
                    // unless it dies/loses LOS/is blocked, an enemy jumps into CQB range, the bot's active incoming
                    // attacker appears, or a rival is substantially closer.
                    if (__state.PrevVisibleTargetPtr != IntPtr.Zero &&
                        curVisPtr != IntPtr.Zero &&
                        curVisPtr != __state.PrevVisibleTargetPtr &&
                        !AiCore.HasHeldMortarCached(h, __instance, now) &&
                        now >= h.Stance.WallBlockedUntil &&
                        now >= h.Combat.FFBlockedUntil)
                    {
                        IntPtr prevPtr = __state.PrevVisibleTargetPtr;
                        Spottable prevVis = __state.PrevVisibleTarget ?? AiCore.GetCachedSpottableByPtr(prevPtr);
                        bool prevResolved = AiCore.TryResolveSpottableByPtr(prevPtr, out AiCore.SoldierFastHandles prevSolH, out AiCore.VehicleFastHandles prevVehH, out bool prevNonUnit);
                        bool prevValid = false;
                        bool prevIsVeh = false;
                        if (prevResolved && !ReferenceEquals(prevVis, null) && prevVis.Pointer != IntPtr.Zero)
                        {
                            if (prevSolH != null)
                            {
                                prevValid = true;
                            }
                            else if (prevVehH != null)
                            {
                                prevValid = !prevVehH.IsAir;
                                prevIsVeh = prevVehH.IsWheeledOrTank;
                            }
                            else if (prevNonUnit)
                            {
                                prevValid = !prevVis.IsAirVehicle();
                                prevIsVeh = prevValid && prevVis.IsWheeledVehicleOrTank();
                            }
                        }
                        if (prevValid)
                        {
                            bool allowHoldKind = (!prevIsVeh || curVisIsWheeledOrTank) && !(soldier.isAtUnit && curVisIsWheeledOrTank && !prevIsVeh);
                            bool newIsActiveAttacker = now < h.Vision.UnderFireUntil &&
                                                       h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                                       curVisPtr == h.Vision.UnderFireAttackerPtr &&
                                                       prevPtr != h.Vision.UnderFireAttackerPtr;
                            if (allowHoldKind && !newIsActiveAttacker)
                            {
                                Vector3 prevCenter = prevVis.GetCenterOfUnit();
                                float prevDist = AiCore.VecDist(in myPos, in prevCenter);
                                Vector3 curCenter = curVis.GetCenterOfUnit();
                                float newDist = __instance.distFromTarget;
                                if (newDist <= 0.1f)
                                    newDist = AiCore.VecDist(in myPos, in curCenter);

                                GenericGun heldGunSeq = soldier.GetHeldGun();
                                bool prevInGunRange = !AiCore.IsUnityAlive(heldGunSeq) || prevDist <= heldGunSeq.DamageRange();
                                if (prevInGunRange)
                                {
                                    float prevAngle = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in prevCenter, in myPos));
                                    float newAngle = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in curCenter, in myPos));
                                    bool committed = now < h.Combat.SightReaction.LockedUntil ||
                                                     now < __instance.shotFiresEnd ||
                                                     prevAngle <= 18.0f;

                                    if (ShouldKeepCommittedTarget(prevDist, newDist, prevAngle, newAngle, committed) && soldier.CanSee(prevVis))
                                    {
                                        float prevAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(
                                            prevDist, soldier.GetBulletSpeed(), soldier.GetBulletGravity(), out bool prevReach);
                                        if (prevReach)
                                        {
                                            __instance.visibleTarget = prevVis;
                                            soldier.CurrentVisibleTarget = prevVis;
                                            __instance.distFromTarget = prevDist;
                                            __instance.targetAngleAdjust = prevAngleAdj;
                                            __instance.targetInWeaponRange = true;
                                            if (!soldier.IsStealth && !AiCore.HasMovementsSlowedFast(soldier, now))
                                            {
                                                __instance.allowFireAtEnemy = true;
                                                __instance.moveLookingTarget = true;
                                            }
                                            if (now >= h.Combat.ThrowFireHoldUntil && now >= h.Stance.StanceDropHoldFireUntil)
                                            {
                                                __instance.nextAvailableShotFires = AiCore.Min(__instance.nextAvailableShotFires, __state.PrevNextAvailableShotFires);
                                            }
                                            curVis = prevVis;
                                            curVisPtr = prevPtr;
                                            curVisSolH = prevSolH;
                                            curVisVehH = prevVehH;
                                            curVisIsWheeledOrTank = prevIsVeh;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // Neutralize vanilla SoldierAI.SequentialUpdate's 0.8s-3.0s nextAvailableShotFires freeze (0x18055F225)
                    // unconditionally when EnableDynamicHumanReactionTime is enabled so SightReaction is the single
                    // authority for human reaction timing (while preserving grenade-throw and stance-drop fire holds),
                    // and stamp FirstSpotTime so reaction latency begins when the bot actually spots the target.
                    if (VisionConfig.EnableDynamicHumanReactionTime.Value && curVisPtr != IntPtr.Zero)
                    {
                        if (now >= h.Combat.ThrowFireHoldUntil &&
                            now >= h.Stance.StanceDropHoldFireUntil &&
                            __instance.nextAvailableShotFires > __state.PrevNextAvailableShotFires + 0.05f)
                        {
                            __instance.nextAvailableShotFires = __state.PrevNextAvailableShotFires;
                        }

                        InfantrySightReactionState rSnap = h.Combat.SightReaction;
                        if ((rSnap.FirstSpotTargetPtr != curVisPtr || rSnap.FirstSpotTime <= 0f || (now - rSnap.FirstSpotTime) > 2.2f) &&
                            (curVisPtr != rSnap.LastTargetPtr || rSnap.LastSeenTime <= 0f || (now - rSnap.LastSeenTime) > 2.2f))
                        {
                            rSnap.FirstSpotTargetPtr = curVisPtr;
                            rSnap.FirstSpotTime = now;
                            h.Combat.SightReaction = rSnap;
                        }
                    }

                    // Record visual contact for 15m Local Contact Callouts & Last-Known Suppression
                    if (curVisPtr != IntPtr.Zero)
                    {
                        RecordAndBroadcastVisualContact(soldier, curVis);
                    }

                    // Lift any indoor or bridge soldier that vanilla AI placed into Prone
                    if (soldier.m_pose == SoldierPose.Prone)
                    {
                        if (VisionConfig.EnableIndoorCeilingPronePrevention.Value &&
                            AiCore.HasLowCeilingOverhead(myPos, 3.0f))
                        {
                            if (now < h.Stance.BandageLowPoseUntil)
                                h.Stance.BandageTargetPose = SoldierPose.Crouch;
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, true);
                            h.Stance.NoProneUntil = now + 10.0f;
                            if (now >= h.Stance.NextIndoorCeilingCountTime)
                            {
                                h.Stance.NextIndoorCeilingCountTime = now + 5.0f;
                                IndoorPronePreventedCount++;
                            }
                        }
                        else if (isOnBridge)
                        {
                            bool bridgeMoving = AiCore.IsMovingFast(h, __instance, now) || IsAsyncPathRefreshPending(__instance, soldier, myPos, now);
                            bool activelyBandaging = now < h.Stance.BandageLowPoseUntil &&
                                                     (soldier.isBleeding || soldier.stopHandsAnim_end > now);
                            SoldierPose bridgeTargetPose = (bridgeMoving && !activelyBandaging) ? SoldierPose.Idle : SoldierPose.Crouch;
                            if (now < h.Stance.BandageLowPoseUntil)
                                h.Stance.BandageTargetPose = SoldierPose.Crouch;
                            SetBotPose(__instance, soldier, bridgeTargetPose, true);
                            h.Stance.NoProneUntil = now + 4.0f;
                        }
                    }

                    bool isPeeking = false;
                    float restoreAt = h.Stance.PeekRestoreTime;
                    if (restoreAt > 0f)
                    {
                        bool urgentDuck = ShouldDuckCoverForReload(AiCore.IsReloadingWithoutBoltFast(soldier), soldier.MustReload()) ||
                                          suppression > duckBackSupp ||
                                          !AiCore.HasEnemyAndCanFireAtHimFast(__instance);

                        bool timerExpiredAndCanCrouch = false;
                        if (!urgentDuck && now > restoreAt)
                        {
                            Vector3 peekTargetPos = AiCore.TryGetSpottableCenter(curVis, out Vector3 validPeekPos)
                                ? validPeekPos
                                : AiCore.VecAddScaled(in myPos, in myFwd, AiCore.Max(__instance.distFromTarget, 15f));
                            bool crouchClearNow = HasClearLineOfFireFromCrouch(soldier, peekTargetPos, __instance.distFromTarget, curVisIsWheeledOrTank);
                            bool calmIndoorWindow = !crouchClearNow &&
                                                    suppression < 12f &&
                                                    AiCore.HasLowCeilingOverhead(myPos, 4.2f);
                            if (calmIndoorWindow)
                            {
                                h.Stance.PeekRestoreTime = now + 2.8f;
                            }
                            else
                            {
                                // True Pop-Up / Burst / Duck Rhythm: after firing a burst over an outdoor low wall or trench parapet
                                // (or when taking return fire >= 12 at an indoor window), duck back into Crouch for peekCooldown!
                                timerExpiredAndCanCrouch = true;
                            }
                        }

                        if (urgentDuck || timerExpiredAndCanCrouch)
                        {
                            h.Stance.PeekRestoreTime = 0f;
                            float cdJitter = (AiCore.GetDeterministicHash(ptr, 211) & 15) * 0.05f;
                            h.Stance.NextPeekAllowedTime = now + peekCooldown + cdJitter;
                            if (!AiCore.IsMovingFast(h, __instance, now) &&
                                !IsAsyncPathRefreshPending(__instance, soldier, myPos, now) &&
                                soldier.m_pose == SoldierPose.Idle)
                            {
                                SetBotPose(__instance, soldier, SoldierPose.Crouch, true);
                                h.Stance.CombatStanceHoldUntil = now + 5.0f;
                                h.Stance.CombatCrouchLockUntil = now + 3.5f;
                            }
                        }
                        else
                        {
                            isPeeking = true;
                        }
                    }

                    if (personality == SoldierPersonality.Leader_Tactician &&
                        SoldierAI.next_requestingSupport > now + 6.0f)
                    {
                        SoldierAI.next_requestingSupport = now + 6.0f;
                    }

                    bool isEvadingArmor = false;
                    if (VisionConfig.PreventSmallArmsFireAtTanks.Value &&
                        curVisPtr != IntPtr.Zero &&
                        curVisIsWheeledOrTank)
                    {
                        Vehicle targetVeh = curVisVehH != null ? curVisVehH.Ref : curVis.TryCast<Vehicle>();
                        if (AiCore.IsUnityAlive(targetVeh))
                        {
                            TryThrowNormalGrenadeAtVehicle(soldier, targetVeh, __instance.distFromTarget);
                            bool hasStowedAtReady = TryEquipOrHoldStowedAtWeaponAgainstVehicle(soldier, targetVeh, __instance.distFromTarget);

                            bool canEngageVehicle = TryEvaluateVehicleTarget(
                                soldier,
                                targetVeh,
                                __instance.distFromTarget,
                                out Soldier exposedCrew,
                                out _,
                                out _);
                            if (canEngageVehicle)
                            {
                                if (AiCore.IsUnityAlive(exposedCrew))
                                {
                                    AiCore.SoldierFastHandles crewH = AiCore.GetOrCreateSoldierHandles(exposedCrew);
                                    Spottable crewSpottable = AiCore.GetCachedSpottable(crewH) ?? exposedCrew.Cast<Spottable>();
                                    Vector3 crewPos = (crewH != null && AiCore.IsUnityAlive(crewH.Tr))
                                        ? AiCore.FastGetPosition(crewH.Tr)
                                        : AiCore.FastGetPosition(exposedCrew.transform);
                                    float crewDist = AiCore.VecDist(in myPos, in crewPos);
                                    __instance.visibleTarget = crewSpottable;
                                    soldier.CurrentVisibleTarget = crewSpottable;
                                    curVis = crewSpottable;
                                    curVisPtr = !ReferenceEquals(crewSpottable, null) ? crewSpottable.Pointer : IntPtr.Zero;
                                    curVisSolH = crewH;
                                    curVisVehH = null;
                                    curVisIsWheeledOrTank = false;
                                    __instance.distFromTarget = crewDist;
                                    GenericGun heldGun = soldier.GetHeldGun();
                                    bool inRange = !AiCore.IsUnityAlive(heldGun) || heldGun.DamageRange() >= crewDist;
                                    __instance.targetInWeaponRange = inRange;
                                    if (inRange && !AiCore.HasMovementsSlowedFast(soldier, now))
                                    {
                                        __instance.allowFireAtEnemy = true;
                                        __instance.moveLookingTarget = true;
                                    }
                                    RecordAndBroadcastVisualContact(soldier, crewSpottable);
                                    if (now >= h.Combat.NextTankDisciplineCountTime)
                                    {
                                        h.Combat.NextTankDisciplineCountTime = now + 3.0f;
                                        ExposedCrewTargeted++;
                                    }
                                }
                            }
                            if (hasStowedAtReady && __instance.distFromTarget <= 42.0f)
                            {
                                TryStalkTankBlindFlank(__instance, soldier, targetVeh, myPos, __instance.distFromTarget, now);
                            }
                            else if (!canEngageVehicle && !hasStowedAtReady)
                            {
                                // Switch any rifleman, MG gunner, or dry AT unit away from an invulnerable tank
                                // to visible enemy infantry advancing with the tank — BUT if the enemy tank is close (<= 52m),
                                // only engage close-quarters infantry (<= 22m) so rifle muzzle flash and gunshot noise don't
                                // immediately attract the tank Commander's periscope onto our position!
                                float maxSafeInfDistNearTank = __instance.distFromTarget <= 52.0f ? 22.0f : 185.0f;
                                if (TryFindVisibleFootEnemy(soldier, out Spottable altEnemy, out float altDist) &&
                                    altDist <= maxSafeInfDistNearTank)
                                {
                                    __instance.visibleTarget = altEnemy;
                                    soldier.CurrentVisibleTarget = altEnemy;
                                    curVis = altEnemy;
                                    curVisPtr = !ReferenceEquals(altEnemy, null) ? altEnemy.Pointer : IntPtr.Zero;
                                    curVisVehH = null;
                                    curVisIsWheeledOrTank = false;
                                    AiCore.TryGetSoldierHandles(curVisPtr, out curVisSolH);
                                    __instance.distFromTarget = altDist;
                                    GenericGun heldGun = soldier.GetHeldGun();
                                    bool inRange = AiCore.IsUnityAlive(heldGun) && heldGun.DamageRange() >= altDist;
                                    __instance.targetInWeaponRange = inRange;
                                    if (inRange && !AiCore.HasMovementsSlowedFast(soldier, now))
                                    {
                                        __instance.allowFireAtEnemy = true;
                                        __instance.moveLookingTarget = true;
                                    }
                                    RecordAndBroadcastVisualContact(soldier, altEnemy);
                                }
                                else
                                {
                                    __instance.targetInWeaponRange = false;
                                    soldier.SetGunTriggerPressed(false);
                                    h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                    isEvadingArmor = __instance.distFromTarget <= 55.0f;
                                    if (isEvadingArmor)
                                    {
                                        h.Combat.LastSeenEnemyArmorPtr = targetVeh.Pointer;
                                        h.Combat.LastSeenEnemyArmorPos = AiCore.IsUnityAlive(targetVeh.transform)
                                            ? AiCore.FastGetPosition(targetVeh.transform)
                                            : curVis.GetCenterOfUnit();
                                        h.Combat.LastSeenEnemyArmorUntil = now + 4.5f;
                                        __instance.visibleTarget = null;
                                        curVis = null;
                                        curVisPtr = IntPtr.Zero;
                                        curVisSolH = null;
                                        curVisVehH = null;
                                        curVisIsWheeledOrTank = false;
                                    }
                                    if (now >= h.Combat.NextTankDisciplineCountTime)
                                    {
                                        h.Combat.NextTankDisciplineCountTime = now + 3.0f;
                                        UselessTankFirePrevented++;
                                    }
                                }
                            }
                        }

                        // Active Armor Threat Detection for Infantry (AT bots proactively acquire nearby armor;
                        // non-AT bots remember nearby threatening tanks even if vanilla GetBestVisibleEnemy skipped them).
                        if (!AiCore.IsOnVehicleFast(soldier) && !AiCore.IsSoldierInVehicleOrTransition(soldier))
                        {
                            RefreshCombinedArmsIntelIfNeeded();
                            int gvCount = _activeGroundVehicles.Count;
                            bool hasAtCapSeq = HasUsableAntiTankCapability(soldier);
                            if (gvCount > 0)
                            {
                                string myFacArmor = AiCore.GetCachedFaction(h, now);
                                int bestGvIdx = -1;
                                float bestArmorDistSq = 95.0f * 95.0f;
                                for (int gi = 0; gi < gvCount; gi++)
                                {
                                    ActiveGroundVehicleInfo gv = _activeGroundVehicles[gi];
                                    if (!gv.IsCombatArmored ||
                                        gv.VehPtr == IntPtr.Zero ||
                                        !AiCore.IsUnityAlive(gv.Veh) ||
                                        AiCore.AreSameSideFactions(myFacArmor, gv.Faction))
                                    {
                                        continue;
                                    }
                                    float dSq = AiCore.VecDistSq(in myPos, in gv.Position);
                                    if (dSq < bestArmorDistSq)
                                    {
                                        bestArmorDistSq = dSq;
                                        bestGvIdx = gi;
                                    }
                                }

                                if (bestGvIdx >= 0)
                                {
                                    ActiveGroundVehicleInfo bestGv = _activeGroundVehicles[bestGvIdx];
                                    Vehicle bestArmorVeh = bestGv.Veh;
                                    Spottable bestArmorSpot = bestGv.Spottable;
                                    float bestArmorDist = AiCore.Sqrt(bestArmorDistSq);

                                    if (hasAtCapSeq && !AiCore.IsValidAliveSpottable(bestArmorSpot))
                                        bestArmorSpot = null;

                                    if (hasAtCapSeq &&
                                        !ReferenceEquals(bestArmorSpot, null) &&
                                        bestArmorSpot.Pointer != IntPtr.Zero &&
                                        bestArmorVeh.Pointer != curVisPtr &&
                                        !soldier.isInBodyAnimation &&
                                        !soldier.isInHandsAnimation)
                                    {
                                        bool hasRangedAt = false;
                                        for (int slot = 0; slot <= 2; slot++)
                                        {
                                            GenericGun sg = soldier.GetHeldGun(slot);
                                            if (sg != null && sg.IsAtWeapon() && (sg.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(sg)))
                                            {
                                                hasRangedAt = true;
                                                break;
                                            }
                                        }
                                        bool hasAtGren = AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: true, findFragGrenade: false) != null;
                                        bool hasCloseInfUnderFire = false;
                                        if (now < h.Vision.UnderFireUntil &&
                                            h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                            AiCore.TryGetSoldierHandles(h.Vision.UnderFireAttackerPtr, out AiCore.SoldierFastHandles ufInfH) &&
                                            ufInfH != null &&
                                            AiCore.IsAliveFast(ufInfH) &&
                                            AiCore.IsUnityAlive(ufInfH.Tr) &&
                                            AiCore.VecDistSq(in myPos, ufInfH.Tr.position) <= 18.0f * 18.0f)
                                        {
                                            hasCloseInfUnderFire = true;
                                        }

                                        if (ShouldAntiTankBotPrioritizeEnemyArmor(
                                                hasRangedAt,
                                                hasAtGren,
                                                bestArmorDist,
                                                curVisIsWheeledOrTank,
                                                curVisPtr != IntPtr.Zero ? __instance.distFromTarget : 999f,
                                                hasCloseInfUnderFire))
                                        {
                                            bool canSeeArmor = soldier.CanSee(bestArmorSpot);
                                            if (!canSeeArmor && bestArmorDist <= 48.0f)
                                            {
                                                Vector3 eyePos = soldier.FacePosition();
                                                Vector3 tgtSpot = bestArmorSpot.SpotPosition();
                                                canSeeArmor = !AiCore.LinecastEnvironment(eyePos, tgtSpot, h.RootTr, out _, ignoreVehicles: true);
                                            }

                                            if (canSeeArmor)
                                            {
                                                float armorAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(
                                                    bestArmorDist, soldier.GetBulletSpeed(), soldier.GetBulletGravity(), out bool armorReach);
                                                __instance.visibleTarget = bestArmorSpot;
                                                soldier.CurrentVisibleTarget = bestArmorSpot;
                                                __instance.distFromTarget = bestArmorDist;
                                                __instance.targetAngleAdjust = armorReach ? armorAngleAdj : 0f;
                                                __instance.targetInWeaponRange = armorReach;
                                                if (!AiCore.HasMovementsSlowedFast(soldier, now))
                                                {
                                                    __instance.allowFireAtEnemy = true;
                                                    __instance.moveLookingTarget = true;
                                                }
                                                curVis = bestArmorSpot;
                                                curVisPtr = bestArmorSpot.Pointer;
                                                curVisSolH = null;
                                                curVisVehH = AiCore.GetOrCreateVehicleHandles(bestArmorVeh);
                                                curVisIsWheeledOrTank = true;
                                                RecordAndBroadcastVisualContact(soldier, bestArmorSpot);
                                                TryEquipOrHoldStowedAtWeaponAgainstVehicle(soldier, bestArmorVeh, bestArmorDist);
                                                TrySayTacticalVoice(soldier, AiCore.GetCachedSquad(h, now), VoiceManager.VoiceClip.attackThatTank, 0.25f);
                                                if (bestArmorDist <= 42.0f)
                                                    TryStalkTankBlindFlank(__instance, soldier, bestArmorVeh, myPos, bestArmorDist, now);
                                            }
                                        }
                                    }
                                    else if (!hasAtCapSeq &&
                                             VisionConfig.PreventSmallArmsFireAtTanks.Value &&
                                             bestArmorDist <= 55.0f &&
                                             (bestArmorDist <= 28.0f ||
                                              IsTankThreateningPosition(bestArmorVeh, myPos, 55.0f) ||
                                              (!ReferenceEquals(bestArmorSpot, null) && soldier.CanSee(bestArmorSpot))))
                                    {
                                        h.Combat.LastSeenEnemyArmorPtr = bestArmorVeh.Pointer;
                                        h.Combat.LastSeenEnemyArmorPos = bestGv.Position;
                                        h.Combat.LastSeenEnemyArmorUntil = now + 4.5f;
                                        isEvadingArmor = true;
                                    }
                                }
                            }

                            if (!isEvadingArmor &&
                                !hasAtCapSeq &&
                                VisionConfig.PreventSmallArmsFireAtTanks.Value &&
                                now < h.Combat.LastSeenEnemyArmorUntil &&
                                h.Combat.LastSeenEnemyArmorPtr != IntPtr.Zero &&
                                AiCore.VecDistSq(in myPos, in h.Combat.LastSeenEnemyArmorPos) <= 58.0f * 58.0f)
                            {
                                isEvadingArmor = true;
                            }
                        }

                        // Multi-Target Self-Threat Priority:
                        // 1) Active shooter attacking me > 2) Closer CQB/flanking enemy (<= 18m) > 3) Infantry HVT Priority (20-160m).
                        if (now >= h.Combat.PriorityTargetLockUntil &&
                            !soldier.isInBodyAnimation &&
                            !soldier.isInHandsAnimation &&
                            AiCore.HasUsableSmallArmsAmmo(soldier))
                        {
                            Spottable curVisPrio = curVis;
                            float curDistPrio = curVisPtr != IntPtr.Zero ? __instance.distFromTarget : 999f;
                            Spottable newPrioTarget = null;
                            float newPrioDist = curDistPrio;
                            bool switchedViaHvt = false;

                            if (now < h.Vision.UnderFireUntil &&
                                h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                !ReferenceEquals(h.Vision.UnderFireAttacker, null) &&
                                curVisPtr != h.Vision.UnderFireAttackerPtr &&
                                curDistPrio > 12.0f)
                            {
                                Soldier ufSol = AiCore.TryGetSoldierHandles(h.Vision.UnderFireAttackerPtr, out var ufSolH)
                                    ? ufSolH.Ref
                                    : h.Vision.UnderFireAttacker.TryCast<Soldier>();
                                if (AiCore.IsUnityAlive(ufSol) && AiCore.IsAliveFast(ufSol) && !AiCore.HasSurrendedFast(ufSol))
                                {
                                    Transform ufTr = ufSolH != null ? ufSolH.Tr : ufSol.transform;
                                    if (AiCore.IsUnityAlive(ufTr))
                                    {
                                        Vector3 ufPos = AiCore.FastGetPosition(ufTr);
                                        float ufDist = AiCore.VecDist(in myPos, in ufPos);
                                        bool atHoldArmor = curVisIsWheeledOrTank && HasUsableAntiTankCapability(soldier) && ufDist > 18.0f;
                                        if (!atHoldArmor &&
                                            ufDist <= 120.0f &&
                                            ShouldAllowUnderFireAttackerSwitch(curDistPrio, ufDist) &&
                                            soldier.CanSee(h.Vision.UnderFireAttacker))
                                        {
                                            newPrioTarget = h.Vision.UnderFireAttacker;
                                            newPrioDist = ufDist;
                                        }
                                    }
                                }
                            }
                            if (curDistPrio > 14.0f && (ReferenceEquals(newPrioTarget, null) || newPrioDist > 22.0f))
                            {
                                string myFacPrio = AiCore.GetCachedFaction(h, now);
                                AiCore.EnsureWorldSnapshot();
                                int wCount = AiCore.WorldSoldierCount;
                                var wSoldiers = AiCore.WorldSoldiers;
                                float closeCap = AiCore.Min(22.0f, curDistPrio - 3.0f);
                                float topEff0 = closeCap, topEff1 = closeCap, topEff2 = closeCap;
                                int topIdx0 = -1, topIdx1 = -1, topIdx2 = -1;
                                float topDist0 = 0f, topDist1 = 0f, topDist2 = 0f;
                                IntPtr newPrioId = !ReferenceEquals(newPrioTarget, null) ? newPrioTarget.Pointer : IntPtr.Zero;

                                for (int i = 0; i < wCount; i++)
                                {
                                    ref var ws = ref wSoldiers[i];
                                    if (ws.Ptr == IntPtr.Zero ||
                                        ws.Ptr == ptr ||
                                        ws.Ptr == curVisPtr ||
                                        ws.Ptr == newPrioId ||
                                        ws.HasSurrendered ||
                                        ws.IsOnVehicle ||
                                        ws.Handles == null)
                                    {
                                        continue;
                                    }
                                    if (!AiCore.AreEnemyFactions(myFacPrio, ws.Faction))
                                        continue;

                                    float cDist = AiCore.VecDist(in myPos, in ws.Pos);
                                    if (cDist > 22.0f || cDist >= closeCap)
                                        continue;

                                    float effDist = VisionPatches.HasFiredRecently(ws.Ref, 2.5f) ? cDist * 0.75f : cDist;
                                    if (effDist < topEff0)
                                    {
                                        topEff2 = topEff1; topIdx2 = topIdx1; topDist2 = topDist1;
                                        topEff1 = topEff0; topIdx1 = topIdx0; topDist1 = topDist0;
                                        topEff0 = effDist; topIdx0 = i;       topDist0 = cDist;
                                    }
                                    else if (effDist < topEff1)
                                    {
                                        topEff2 = topEff1; topIdx2 = topIdx1; topDist2 = topDist1;
                                        topEff1 = effDist; topIdx1 = i;       topDist1 = cDist;
                                    }
                                    else if (effDist < topEff2)
                                    {
                                        topEff2 = effDist; topIdx2 = i;       topDist2 = cDist;
                                    }
                                }

                                for (int c = 0; c < 3; c++)
                                {
                                    int cIdx = c == 0 ? topIdx0 : (c == 1 ? topIdx1 : topIdx2);
                                    if (cIdx < 0)
                                        break;
                                    Soldier cand = wSoldiers[cIdx].Ref;
                                    if (!AiCore.IsUnityAlive(cand) || !AiCore.IsAliveFast(cand) || AiCore.HasSurrendedFast(cand))
                                        continue;
                                    Spottable cSpot = AiCore.GetCachedSpottableByPtr(wSoldiers[cIdx].Ptr) ?? cand.TryCast<Spottable>();
                                    if (!ReferenceEquals(cSpot, null) && cSpot.Pointer != IntPtr.Zero && soldier.CanSee(cSpot))
                                    {
                                        newPrioTarget = cSpot;
                                        newPrioDist = c == 0 ? topDist0 : (c == 1 ? topDist1 : topDist2);
                                        break;
                                    }
                                }
                            }

                            if (ReferenceEquals(newPrioTarget, null) &&
                                VisionConfig.EnableInfantryHvtTargeting.Value &&
                                !isEvadingArmor &&
                                !AiCore.HasMovementsSlowedFast(soldier, now) &&
                                curVisVehH == null &&
                                curDistPrio > 18.0f)
                            {
                                GenericGun hvtGun = soldier.GetHeldGun();
                                bool hasHvtGun = AiCore.IsUnityAlive(hvtGun);
                                float shooterGunRange = hasHvtGun ? hvtGun.DamageRange() : 0f;
                                bool shooterIsMarksman = soldier.isMarksMan ||
                                                         soldier.IsMarksman() ||
                                                         (hasHvtGun && (hvtGun.IsSniperRifle() || hvtGun.HasScopeWithMagnification()));
                                float hvtMaxRange = AiCore.Min(shooterGunRange, shooterIsMarksman ? 160.0f : 125.0f);
                                if (hvtMaxRange > 18.0f)
                                {
                                    Soldier curTargetSol = curVisSolH != null
                                        ? curVisSolH.Ref
                                        : (curVisPtr != IntPtr.Zero ? curVisPrio.TryCast<Soldier>() : null);
                                    bool hasCurTargetSol = AiCore.IsUnityAlive(curTargetSol);
                                    if (curVisPtr == IntPtr.Zero || hasCurTargetSol)
                                    {
                                        string myFacHvt = AiCore.GetCachedFaction(h, now);
                                        float shooterVet01 = GetVeterancy01(soldier);
                                        bool shooterTargetsMedics = DoesFactionTargetUnarmedMedics(myFacHvt);
                                        bool friendlyArmorNear = HasFriendlyCombatArmorWithin(myFacHvt, myPos, 90.0f);
                                        bool bonusVsCrewOrMg = GetFactionCommandProfile(myFacHvt).NationSpecial == NationSpecialKind.ItalySpecialistEmplacement;

                                        float curHvtScore = 0f;
                                        if (hasCurTargetSol)
                                        {
                                            bool curIsMg = curVisSolH != null ? curVisSolH.CachedIsGunner : curTargetSol.IsGunner();
                                            bool curIsAt = curVisSolH != null && curVisSolH.Combat.CachedHasUsableAt;
                                            bool curIsSniper = curVisSolH != null
                                                ? curVisSolH.Combat.CachedIsSniper
                                                : (curTargetSol.isMarksMan || curTargetSol.IsMarksman());
                                            bool curIsUsingBipod = AiCore.UsingBipodFast(curTargetSol);
                                            curHvtScore = ComputeInfantryHvtScore(
                                                curDistPrio,
                                                curIsMg,
                                                curIsAt,
                                                friendlyArmorNear,
                                                curTargetSol.IsSquadLeader(),
                                                curTargetSol.IsRadioman(),
                                                curIsSniper,
                                                curTargetSol.IsMedic(),
                                                VisionPatches.HasFiredRecently(curTargetSol, curIsUsingBipod ? 6.5f : 2.5f),
                                                curVisSolH != null ? AiCore.IsOnCoverFast(curVisSolH) : curTargetSol.IsOnCover(),
                                                shooterIsMarksman,
                                                shooterVet01,
                                                shooterTargetsMedics,
                                                bonusVsCrewOrMg,
                                                curIsUsingBipod);
                                        }

                                        float minRequiredScore = hasCurTargetSol ? (curHvtScore + 18.0f) : 10.0f;
                                        AiCore.EnsureWorldSnapshot();
                                        int wCount = AiCore.WorldSoldierCount;
                                        var wSoldiers = AiCore.WorldSoldiers;
                                        float hvtMaxSq = hvtMaxRange * hvtMaxRange;
                                        IntPtr curTargetPtrHvt = hasCurTargetSol ? curTargetSol.Pointer : IntPtr.Zero;

                                        int topIdx0 = -1, topIdx1 = -1, topIdx2 = -1;
                                        float topSc0 = minRequiredScore, topSc1 = minRequiredScore, topSc2 = minRequiredScore;
                                        float topDist0 = 0f, topDist1 = 0f, topDist2 = 0f;

                                        for (int i = 0; i < wCount; i++)
                                        {
                                            ref AiCore.SoldierSnapshot ws = ref wSoldiers[i];
                                            if (ws.Ptr == IntPtr.Zero ||
                                                ws.Ptr == ptr ||
                                                ws.Ptr == curTargetPtrHvt ||
                                                ws.IsOnVehicle ||
                                                ws.HasSurrendered)
                                            {
                                                continue;
                                            }
                                            if (!AiCore.AreEnemyFactions(myFacHvt, ws.Faction))
                                                continue;

                                            float dSq = AiCore.VecDistSq(in ws.Pos, in myPos);
                                            if (dSq > hvtMaxSq)
                                                continue;

                                            Soldier candRef = ws.Ref;
                                            bool candFired = ws.Ptr != IntPtr.Zero && VisionPatches.HasFiredRecently(candRef, ws.IsUsingBipod ? 6.5f : 2.5f);
                                            bool candFiringBipod = ws.IsUsingBipod && candFired;
                                            bool hasRoleFlag = ws.IsMachineGunner || ws.IsAntiTank || ws.IsSquadLeader || ws.IsRadioman || ws.IsSniper || ws.IsMedic || candFiringBipod;
                                            if (!hasRoleFlag && !candFired && hasCurTargetSol)
                                                continue;

                                            float cDist = AiCore.Sqrt(dSq);
                                            if (hasCurTargetSol && !ShouldAllowHvtTargetCandidate(curDistPrio, cDist, shooterIsMarksman, candFiringBipod))
                                                continue;
                                            bool candInCover = ws.Ptr != IntPtr.Zero && (ws.Handles != null ? AiCore.IsOnCoverFast(ws.Handles) : candRef.IsOnCover());
                                            float candScore = ComputeInfantryHvtScore(
                                                cDist,
                                                ws.IsMachineGunner,
                                                ws.IsAntiTank,
                                                friendlyArmorNear,
                                                ws.IsSquadLeader,
                                                ws.IsRadioman,
                                                ws.IsSniper,
                                                ws.IsMedic,
                                                candFired,
                                                candInCover,
                                                shooterIsMarksman,
                                                shooterVet01,
                                                shooterTargetsMedics,
                                                bonusVsCrewOrMg,
                                                ws.IsUsingBipod);

                                            if (candScore < minRequiredScore)
                                                continue;

                                            if (candScore > topSc0)
                                            {
                                                topIdx2 = topIdx1; topSc2 = topSc1; topDist2 = topDist1;
                                                topIdx1 = topIdx0; topSc1 = topSc0; topDist1 = topDist0;
                                                topIdx0 = i;       topSc0 = candScore; topDist0 = cDist;
                                            }
                                            else if (candScore > topSc1)
                                            {
                                                topIdx2 = topIdx1; topSc2 = topSc1; topDist2 = topDist1;
                                                topIdx1 = i;       topSc1 = candScore; topDist1 = cDist;
                                            }
                                            else if (candScore > topSc2)
                                            {
                                                topIdx2 = i;       topSc2 = candScore; topDist2 = cDist;
                                            }
                                        }

                                        for (int c = 0; c < 3; c++)
                                        {
                                            int cIdx = c == 0 ? topIdx0 : (c == 1 ? topIdx1 : topIdx2);
                                            if (cIdx < 0)
                                                break;

                                            Soldier candSol = wSoldiers[cIdx].Ref;
                                            if (!AiCore.IsUnityAlive(candSol) || !AiCore.IsAliveFast(candSol) || AiCore.HasSurrendedFast(candSol))
                                                continue;

                                            Spottable cSpot = AiCore.GetCachedSpottableByPtr(wSoldiers[cIdx].Ptr) ?? candSol.TryCast<Spottable>();
                                            if (!ReferenceEquals(cSpot, null) && cSpot.Pointer != IntPtr.Zero && soldier.CanSee(cSpot))
                                            {
                                                newPrioTarget = cSpot;
                                                newPrioDist = c == 0 ? topDist0 : (c == 1 ? topDist1 : topDist2);
                                                switchedViaHvt = true;
                                                break;
                                            }
                                        }
                                    }
                                }
                            }

                            if (!ReferenceEquals(newPrioTarget, null) && newPrioTarget.Pointer != IntPtr.Zero)
                            {
                                __instance.visibleTarget = newPrioTarget;
                                soldier.CurrentVisibleTarget = newPrioTarget;
                                curVis = newPrioTarget;
                                curVisPtr = newPrioTarget.Pointer;
                                curVisSolH = null;
                                curVisVehH = null;
                                AiCore.TryResolveSpottableByPtr(curVisPtr, out curVisSolH, out curVisVehH, out _);
                                curVisIsWheeledOrTank = curVisVehH != null && curVisVehH.IsWheeledOrTank;
                                __instance.distFromTarget = newPrioDist;
                                h.Combat.PriorityTargetLockUntil = now + (switchedViaHvt ? 1.25f : 0.80f);
                                if (switchedViaHvt)
                                    InfantryHvtSwitchesCount++;
                                GenericGun heldGun = soldier.GetHeldGun();
                                bool inRange = AiCore.IsUnityAlive(heldGun) && heldGun.DamageRange() >= newPrioDist;
                                __instance.targetInWeaponRange = inRange;
                                if (inRange && !AiCore.HasMovementsSlowedFast(soldier, now))
                                {
                                    __instance.allowFireAtEnemy = true;
                                    __instance.moveLookingTarget = true;
                                }
                                RecordAndBroadcastVisualContact(soldier, newPrioTarget);
                            }
                        }
                    }

                    bool threwOrRetriedGrenade = false;
                    if (h.Combat.AbortedThrowTargetPtr != IntPtr.Zero)
                    {
                        Spottable retryTarget = (curVisPtr == h.Combat.AbortedThrowTargetPtr && curVisPtr != IntPtr.Zero)
                            ? curVis
                            : AiCore.GetCachedSpottableByPtr(h.Combat.AbortedThrowTargetPtr);
                        if (ReferenceEquals(retryTarget, null) &&
                            AiCore.TryResolveSpottableByPtr(h.Combat.AbortedThrowTargetPtr, out AiCore.SoldierFastHandles abSolH, out AiCore.VehicleFastHandles abVehH, out _))
                        {
                            if (abSolH != null && AiCore.IsUnityAlive(abSolH.Ref))
                                retryTarget = abSolH.Ref.Cast<Spottable>();
                            else if (abVehH != null && AiCore.IsUnityAlive(abVehH.Ref))
                                retryTarget = abVehH.Ref.Cast<Spottable>();
                        }

                        bool isVehRetry = false;
                        VirtualItem retryItem = null;
                        Vector3 retryPos = default;
                        float retryDist = 0f;
                        bool targetValid = !ReferenceEquals(retryTarget, null) &&
                                           retryTarget.Pointer != IntPtr.Zero &&
                                           AiCore.IsValidAliveSpottable(retryTarget) &&
                                           !retryTarget.IsAirVehicle();
                        if (targetValid)
                        {
                            isVehRetry = retryTarget.Pointer == curVisPtr ? curVisIsWheeledOrTank : retryTarget.IsWheeledVehicleOrTank();
                            retryItem = isVehRetry
                                ? AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: true, findFragGrenade: false)
                                : AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: false, findFragGrenade: true);
                            if (isVehRetry && (ReferenceEquals(retryItem, null) || retryItem.Pointer == IntPtr.Zero))
                                retryItem = AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: false, findFragGrenade: true);
                            if (ReferenceEquals(retryItem, null) || retryItem.Pointer == IntPtr.Zero)
                            {
                                targetValid = false;
                            }
                            else
                            {
                                retryPos = retryTarget.GetCenterOfUnit();
                                retryDist = AiCore.VecDist(in myPos, in retryPos);
                                float maxRetryRange = AiCore.Min(32.0f, soldier.GetGrenadeThrowRange(retryItem));
                                if (retryDist < 4.5f ||
                                    retryDist > maxRetryRange ||
                                    (isVehRetry && VisionConfig.PreventSmallArmsFireAtTanks.Value && !CanThrowableDamageOrFlushVehicle(soldier, retryItem, retryTarget.TryCast<Vehicle>())))
                                {
                                    targetValid = false;
                                }
                            }
                        }

                        bool animReadyForRetry = !AiCore.HasMovementsSlowedFast(soldier, now) &&
                                                 !soldier.isInBodyAnimation &&
                                                 !soldier.isInHandsAnimation &&
                                                 now >= soldier.stopHandsAnim_end &&
                                                 now >= soldier.throw_end_time;
                        bool laneClearForRetry = targetValid &&
                                                 animReadyForRetry &&
                                                 now >= h.Combat.NextGrenadeRetryAfterAbortTime &&
                                                 IsSafeToThrowGrenadeAt(soldier, retryPos, retryDist, ComputeThrowableFriendlySafeRadius(retryItem)) &&
                                                 HasClearBallisticThrowArc(soldier, retryItem, retryPos, isVehRetry);
                        GrenadeReevalDecision reevalDecision = EvaluateAbortedGrenadeReeval(
                            hasPendingAbortedTarget: true,
                            now,
                            h.Combat.AbortedThrowReevalUntil,
                            h.Combat.NextGrenadeRetryAfterAbortTime,
                            h.Combat.LastCompletedGrenadeThrowTime,
                            targetValid,
                            laneClearForRetry);
                        if (reevalDecision == GrenadeReevalDecision.ExpirePending)
                        {
                            h.Combat.AbortedThrowTargetPtr = IntPtr.Zero;
                            h.Combat.AbortedThrowReevalUntil = 0f;
                        }
                        else if (reevalDecision == GrenadeReevalDecision.RetryThrowNow &&
                                 AiCore.TryConsumeBotRpcBudget(0.45f))
                        {
                            h.Combat.AbortedThrowTargetPtr = IntPtr.Zero;
                            h.Combat.AbortedThrowReevalUntil = 0f;
                            soldier.Throw(retryItem, retryTarget);
                            AiCore.InvalidateSoldierInventoryCache(soldier);
                            threwOrRetriedGrenade = true;
                        }
                    }

                    if (!threwOrRetriedGrenade && !isEvadingArmor && curVisVehH == null)
                    {
                        TryOpportunisticAtGrenadeAgainstPassingVehicle(soldier, h, __instance, __instance.distFromTarget, now);
                    }

                    bool isGunner = IsMachineGunnerOrHasBipod(soldier, out AttachmentBipod bipod);
                    bool isHighBipodStanding = now < h.Stance.BipodStandUntil;
                    float dist = __instance.distFromTarget;

                    bool standingOnVehicleHull = !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                                                 AiCore.IsFootBotStandingOnVehicleHull(myPos);
                    bool inHullStepOff = now < h.Goap.FootStuck.UnstickOverrideUntil;

                    VehicleRepairTask repairTask = null;
                    bool isRepairingVehicle = false;
                    if (ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) &&
                        AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.VehicleRepair)
                    {
                        repairTask = h.CachedRepairTask;
                        if (!ReferenceEquals(repairTask, null) && repairTask.Pointer != IntPtr.Zero && repairTask.VehicleStillneedsRepair && AiCore.IsUnityAlive(repairTask.vehToRepair))
                        {
                            isRepairingVehicle = true;
                            Vector3 shelterPos = GetShelteredRepairPosition(repairTask.vehToRepair, soldier, out _);
                            repairTask.targetPos = shelterPos;
                            repairTask.pose = SoldierPose.Crouch;
                            if (!standingOnVehicleHull && !inHullStepOff)
                                AiCore.SetBotMoveDestinationAndRefreshPath(__instance, shelterPos, 0.64f);
                        }
                    }

                    bool isHealingTeammate = IsActivelyHealingTeammate(soldier, out MedicHealingDestination activeHealDest);
                    if (isHealingTeammate && !ReferenceEquals(activeHealDest, null) && activeHealDest.Pointer != IntPtr.Zero)
                    {
                        DriveMedicHealingApproach(__instance, soldier, h, activeHealDest, now);
                    }

                    if (!isHealingTeammate &&
                        !isRepairingVehicle &&
                        VisionConfig.EnablePointBlankMelee.Value)
                    {
                        bool hasTargetForBayonet = __instance.HasEnemyAndCanFireAtHim || curVisPtr != IntPtr.Zero;
                        bool underCloseFireForBayonet =
                            now < h.Vision.UnderFireUntil &&
                            AiCore.VecDistSq(in myPos, in h.Vision.UnderFireFromPos) <= 14.0f * 14.0f;
                        GenericGun heldBayonetGun = soldier.GetHeldGun(0);
                        bool isDryPrimaryForBayonet =
                            AiCore.IsUnityAlive(heldBayonetGun) &&
                            heldBayonetGun.GetCurrentAmmoCount() <= 0 &&
                            soldier.IsOutOfAmmosFor(heldBayonetGun);
                        bool hasStowableBayonetNow = HasStowableMountedBayonet(heldBayonetGun);
                        Squad bayonetSq = AiCore.GetCachedSquad(h, now);
                        bool isChargingForBayonet =
                            AiCore.IsChargingFast(h, now) ||
                            AiCore.IsSquadInChargeTimeFast(bayonetSq, now);
                        bool inMeleeForBayonet =
                            h.Combat.CachedInPointBlankMelee ||
                            (hasTargetForBayonet && dist > 0.01f && dist <= 5.5f);

                        SituationalBayonetAction bayAction = EvaluateSituationalBayonetState(
                            isChargingForBayonet,
                            hasTargetForBayonet,
                            dist,
                            underCloseFireForBayonet,
                            isDryPrimaryForBayonet,
                            inMeleeForBayonet,
                            hasStowableBayonetNow,
                            now,
                            h.Combat.BayonetHoldUntil);

                        if (bayAction == SituationalBayonetAction.Mount)
                        {
                            h.Combat.BayonetHoldUntil = now + 14.0f;
                            if (!HasMountedBayonet(heldBayonetGun))
                                TryEnsureBayonetMounted(soldier);
                        }
                        else if (bayAction == SituationalBayonetAction.Stow)
                        {
                            TryStowBayonetWhenCalm(soldier);
                        }
                    }

                    bool isStaffingEmplacement = IsActivelyHeadingToEmplacement(soldier, now);
                    bool emergentHandlesCqb = VisionConfig.EnableEmergentDecisionEngine.Value &&
                                              !isRepairingVehicle &&
                                              !isHealingTeammate &&
                                              !isStaffingEmplacement &&
                                              (AiCore.CanBotMoveAutonomously(soldier) || AiCore.CanBotChangePoseAutonomously(soldier));

                    bool inPointBlankMelee = IsEngagedInPointBlankMelee(
                        __instance,
                        soldier,
                        dist,
                        out Soldier meleeEnemy,
                        out _,
                        out _,
                        out float seqStrikeRange,
                        out int seqMeleeSlot);

                    // Single-authority emergence: only run fallback melee when H.A.R.M. isn't handling this bot
                    if (inPointBlankMelee && AiCore.IsUnityAlive(meleeEnemy) && !emergentHandlesCqb)
                    {
                        __instance.knifeCharge = soldier.HoldsMeleeWeapon || soldier.HasBayonetReady;
                        __instance.moveLookingTarget = true;

                        var invKnife = soldier.InventoryKnife;
                        if (!soldier.HasBayonetReady &&
                            !soldier.HoldsMeleeWeapon &&
                            !ReferenceEquals(invKnife, null) &&
                            invKnife.Pointer != IntPtr.Zero &&
                            !soldier.isInHandsAnimation)
                        {
                            GenericGun heldGun = soldier.GetHeldGun();
                            bool gunEmpty = AiCore.IsHeldGunEmptyOrReloading(soldier, heldGun);
                            if (gunEmpty && AiCore.TryConsumeBotRpcBudget(0.35f))
                            {
                                soldier.ToggleInventoryKnife();
                            }
                        }

                        UpdatePointBlankMeleeEngagement(
                            __instance,
                            soldier,
                            h,
                            meleeEnemy,
                            dist,
                            seqStrikeRange,
                            seqMeleeSlot,
                            now,
                            isPerFrameHook: false);
                    }

                    if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) || suppression >= 8f)
                    {
                        h.Stance.CombatStanceHoldUntil = now + 6.0f;
                    }

                    // Execute 3-Tier H.A.R.M. Emergent Decision Engine (Single Tactical Authority)
                    if (VisionConfig.EnableEmergentDecisionEngine.Value && !isRepairingVehicle && !isHealingTeammate)
                    {
                        EmergentRuntimeBridge.ExecuteEmergentSoldierTick(
                            __instance,
                            soldier,
                            personality,
                            vet01,
                            suppression,
                            dist,
                            isGunner,
                            isOnBridge,
                            inPointBlankMelee,
                            isEvadingArmor,
                            isStaffingEmplacement);
                    }
                    else if ((isRepairingVehicle || isHealingTeammate) &&
                             (standingOnVehicleHull || inHullStepOff) &&
                             (soldier.Params == null || soldier.Params.canMove))
                    {
                        Squad utilSq = AiCore.GetCachedSquad(h, now);
                        SquadBlackboard utilBoard = GetOrUpdateSquadBlackboard(utilSq, soldier);
                        if (EmergentTryUnstick(__instance, soldier, ptr, ref utilBoard, myPos, suppression, isOnBridge, dist, now) &&
                            !ReferenceEquals(utilSq, null) &&
                            utilSq.Pointer != IntPtr.Zero)
                        {
                            _squadBlackboards[utilSq.Pointer] = utilBoard;
                        }
                        inHullStepOff = now < h.Goap.FootStuck.UnstickOverrideUntil;
                    }

                    if (VisionConfig.EnforceStandingWhenOutOfCombat.Value && !soldier.IsStealth)
                    {
                        __instance.pose = SoldierPose.Idle;

                        if (AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.DestinationWithoutCover)
                        {
                            DestinationWithoutCover noCoverDest = h.CachedNoCoverDest;
                            if (!ReferenceEquals(noCoverDest, null) &&
                                noCoverDest.Pointer != IntPtr.Zero &&
                                noCoverDest.pose == SoldierPose.Prone &&
                                suppression < 62f &&
                                !ShouldBotChooseOrStayProneForSafety(__instance, soldier, h, false, true, AiCore.HasEnemyAndCanFireAtHimFast(__instance), dist, suppression, false, false, now))
                            {
                                noCoverDest.pose = SoldierPose.Crouch;
                            }
                        }
                    }

                    bool hasMoveIntent = HasActiveEscapeOrMoveIntent(__instance, soldier, h, now);
                    bool isEffectivelyMoving = AiCore.IsMovingFast(h, __instance, now) ||
                                               hasMoveIntent ||
                                               IsAsyncPathRefreshPending(__instance, soldier, myPos, now);
                    bool inFallbackSprint = IsInIndividualOrGoapFallback(ptr, now);
                    bool isFleeingOrCoverSeeking =
                        inFallbackSprint ||
                        isEvadingArmor ||
                        (h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None && now < h.MoveOverride.ExpireTime) ||
                        (h.Emergent.HasDecision &&
                         (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                          h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                          h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.EvadeGrenade));

                    if (!AiCore.IsOnVehicleFast(soldier) &&
                        AiCore.IsMovingFast(h, __instance, now) &&
                        !AiCore.IsChargingFast(h, now) &&
                        !isFleeingOrCoverSeeking &&
                        !isHealingTeammate &&
                        !isRepairingVehicle &&
                        !inPointBlankMelee &&
                        !h.Goap.Plan.IsEvacuatingBailedCrew &&
                        !AiCore.IsCarryingBodyFast(soldier))
                    {
                        Vector3 smokeMoveDir = __instance.dir;
                        smokeMoveDir.y = 0f;
                        if (AiCore.VecSqrMag(in smokeMoveDir) < 0.01f)
                        {
                            smokeMoveDir = myFwd;
                            smokeMoveDir.y = 0f;
                        }
                        if (AiCore.VecSqrMag(in smokeMoveDir) >= 0.01f)
                        {
                            Vector3 smokeNorm = AiCore.VecNorm(in smokeMoveDir);
                            Vector3 smokeProbeEnd = AiCore.VecAddScaled(in myPos, in smokeNorm, 12.0f);
                            if (AiCore.IsBlindSmokePathHighRisk(h, myPos, smokeProbeEnd, now, false, false, 0f, out _))
                            {
                                __instance.moveDirectlyToward_end = 0f;
                                __instance.Stop(true);
                                h.Stance.CombatStanceHoldUntil = AiCore.Max(h.Stance.CombatStanceHoldUntil, now + 2.5f);
                                if (soldier.m_pose == SoldierPose.Idle && AiCore.CanBotChangePoseAutonomously(soldier))
                                    SetBotPose(__instance, soldier, SoldierPose.Crouch);
                                isEffectivelyMoving = false;
                            }
                        }
                    }

                    bool enemyPlaneOverhead = false;
                    if (!AiCore.IsOnVehicleFast(soldier) &&
                        !AiCore.IsChargingFast(h, now) &&
                        !isEvadingArmor &&
                        !inFallbackSprint &&
                        !isStaffingEmplacement &&
                        !inPointBlankMelee &&
                        !soldier.isBleeding &&
                        !AiCore.IsCarryingBodyFast(soldier) &&
                        suppression < 15f &&
                        !AiCore.IsSpottedFast(soldier, now) &&
                        now >= h.Vision.UnderFireUntil &&
                        !VisionPatches.HasFiredRecently(soldier, 4.0f))
                    {
                        Squad sqSeq = AiCore.GetCachedSquad(h, now);
                        bool hasSqSeq = !ReferenceEquals(sqSeq, null) && sqSeq.Pointer != IntPtr.Zero;
                        SquadBlackboard seqBoard = default;
                        bool hasSeqBoard = hasSqSeq && _squadBlackboards.TryGetValue(sqSeq.Pointer, out seqBoard);
                        bool covertOrder = hasSeqBoard &&
                                           seqBoard.IsAiCovertHoldFireActive &&
                                           now < seqBoard.AiCovertHoldFireExpireTime &&
                                           (!hasSqSeq || !sqSeq.IsEnemyAwareOfThisSquad);

                        bool closeOrNightApproach = false;
                        bool stealthEnemyFire = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                        if (!stealthEnemyFire)
                        {
                            bool hasThreatPos = hasSeqBoard && seqBoard.HasActiveThreat;
                            Vector3 threatPos = hasThreatPos
                                ? seqBoard.ThreatPosition
                                : (h.Vision.LastKnownTarget.LastSeenTime > 0f && now - h.Vision.LastKnownTarget.LastSeenTime <= 12.0f
                                    ? h.Vision.LastKnownTarget.LastSeenPos
                                    : default);
                            if (hasThreatPos || (h.Vision.LastKnownTarget.LastSeenTime > 0f && now - h.Vision.LastKnownTarget.LastSeenTime <= 12.0f))
                            {
                                float threatDistSq = AiCore.VecDistSq(in threatPos, in myPos);
                                float night01 = (VisionConfig.EnableRealisticNightDarkness != null && VisionConfig.EnableRealisticNightDarkness.Value)
                                    ? AiCore.NightDarkness01
                                    : 0f;
                                float stealthRadius = night01 >= 0.35f ? 52.0f : 24.0f;
                                closeOrNightApproach = threatDistSq <= stealthRadius * stealthRadius;
                            }
                        }

                        if (AiCore.WorldAirSquadCount > 0 &&
                            !stealthEnemyFire &&
                            (!hasSqSeq || (!sqSeq.IsEnemyAwareOfThisSquad && !sqSeq.isMarked && !sqSeq.isHalfMarked && !sqSeq.isMarkedPinPoint)))
                        {
                            string myFac = AiCore.GetCachedFaction(h, now);
                            if (AiCore.IsEnemyAircraftOverhead(myPos, myFac, 260f, 12f) &&
                                !AiCore.HasLowCeilingOverhead(myPos, 5.5f))
                            {
                                enemyPlaneOverhead = true;
                            }
                        }

                        if (EvaluateTacticalStealthCrouch(false, covertOrder, false, closeOrNightApproach, enemyPlaneOverhead, false, false, false))
                        {
                            h.Stance.StealthCrouchUntil = AiCore.Max(h.Stance.StealthCrouchUntil, now + 2.5f);
                        }
                    }

                    if (!AiCore.IsOnVehicleFast(soldier) && AiCore.CanBotMoveAutonomously(soldier))
                    {
                        if (now >= h.Stance.NextCoverIntegrityCheckTime)
                        {
                            h.Stance.NextCoverIntegrityCheckTime = now + 1.5f;
                            AiCore.ResolveTargetDestination(h);
                            if (h.DestKind == AiCore.CachedDestKind.CombatCover && AiCore.IsUnityAlive(h.CachedCover) && !h.CachedCover.IsVehicle())
                            {
                                bool coverDestroyed = !AiCore.IsCombatCoverIntact(h.CachedCover);
                                bool coverGone = coverDestroyed;
                                if (!coverDestroyed &&
                                    AiCore.IsOnCoverFast(h) &&
                                    h.CachedCover.localLookAngleWideness < 175f &&
                                    h.CachedCover.GetCoverPose() != SoldierPose.Prone)
                                {
                                    Vector3 chkCovPos = h.CachedCover.GetCoverPosition();
                                    if (!AiCore.HasLowCeilingOverhead(chkCovPos, 5.5f))
                                    {
                                        Quaternion chkRot = h.CachedCover.GetLookRotation();
                                        Vector3 chkFwd = AiCore.QuaternionForward(in chkRot);
                                        chkFwd.y = 0f;
                                        if (AiCore.VecSqrMag(in chkFwd) > 0.001f &&
                                            !IsCombatCoverPhysicallySheltered(chkCovPos, AiCore.VecNorm(in chkFwd)))
                                        {
                                            if (h.Stance.CoverShelterFailStreak < 250)
                                                h.Stance.CoverShelterFailStreak++;
                                            if (h.Stance.CoverShelterFailStreak >= 2)
                                                coverGone = true;
                                        }
                                        else
                                        {
                                            h.Stance.CoverShelterFailStreak = 0;
                                        }
                                    }
                                    else
                                    {
                                        h.Stance.CoverShelterFailStreak = 0;
                                    }
                                }
                                else if (!coverDestroyed)
                                {
                                    h.Stance.CoverShelterFailStreak = 0;
                                }

                                if (coverGone)
                                {
                                    h.Stance.CoverShelterFailStreak = 0;
                                    soldier.targetDestination = null;
                                    AiCore.InvalidateTargetDestinationCache(soldier);
                                    h.Stance.LocalCoverProtectedUntil = 0f;
                                    h.Stance.CoverSettledUntil = 0f;
                                    h.Stance.CoverArrivedTime = 0f;
                                    h.Stance.SettledCoverPtr = IntPtr.Zero;
                                    h.Stance.NextLocalCoverSeekTime = 0f;
                                    if (suppression >= 15f || now < h.Vision.UnderFireUntil || AiCore.HasEnemyAndCanFireAtHimFast(__instance))
                                    {
                                        TrySeekNearbyCover(__instance, soldier);
                                    }
                                }
                            }
                        }

                        if (!AiCore.IsOnCoverFast(h) &&
                            AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover &&
                            AiCore.IsUnityAlive(h.CachedCover) &&
                            AiCore.IsMovingFast(h, __instance, now))
                        {
                            IntPtr transitPtr = h.CachedCover.Pointer;
                            float curCovDistSq = AiCore.VecDistSq(h.CachedCover.GetCoverPosition(), in myPos);
                            if (h.Stance.CoverTransitDestPtr != transitPtr)
                            {
                                h.Stance.CoverTransitDestPtr = transitPtr;
                                h.Stance.CoverTransitBestDistSq = curCovDistSq;
                                h.Stance.CoverTransitNoProgressSince = now;
                            }
                            else
                            {
                                float curDist = AiCore.Sqrt(curCovDistSq);
                                float bestDist = AiCore.Sqrt(h.Stance.CoverTransitBestDistSq);
                                if (curDist <= bestDist - 0.75f)
                                {
                                    h.Stance.CoverTransitBestDistSq = curCovDistSq;
                                    h.Stance.CoverTransitNoProgressSince = now;
                                }
                                else if (h.Stance.CoverTransitNoProgressSince > 0f &&
                                         (now - h.Stance.CoverTransitNoProgressSince) >= 4.5f)
                                {
                                    h.Stance.CoverTransitNoProgressSince = -(now + 3.5f);
                                    if (__instance.moveDirectlyToward_end > now)
                                        __instance.moveDirectlyToward_end = 0f;
                                    AiCore.ResetBotPathLockout(__instance);
                                    __instance.UpdatePath();
                                }
                                else if (h.Stance.CoverTransitNoProgressSince < 0f &&
                                         now >= -h.Stance.CoverTransitNoProgressSince)
                                {
                                    if (soldier.nonReachableCovers != null && !soldier.nonReachableCovers.Contains(h.CachedCover.Cast<AiDestination>()))
                                        soldier.nonReachableCovers.Add(h.CachedCover.Cast<AiDestination>());
                                    soldier.targetDestination = null;
                                    AiCore.InvalidateTargetDestinationCache(soldier);
                                    h.Stance.CoverTransitDestPtr = IntPtr.Zero;
                                    h.Stance.CoverTransitNoProgressSince = 0f;
                                    h.Stance.LocalCoverProtectedUntil = 0f;
                                    h.Stance.NextLocalCoverSeekTime = 0f;
                                }
                            }
                        }
                        else if (h.Stance.CoverTransitDestPtr != IntPtr.Zero)
                        {
                            h.Stance.CoverTransitDestPtr = IntPtr.Zero;
                            h.Stance.CoverTransitNoProgressSince = 0f;
                        }

                        if (AiCore.IsOnCoverFast(h))
                        {
                            IntPtr curDestPtr = AiCore.GetRawTargetDestinationPtr(soldier);
                            AiCore.ResolveTargetDestination(h);
                            bool isVantage = h.DestKind == AiCore.CachedDestKind.CombatCover &&
                                             IsCoverSpotVantageOrWindow(h.CachedCover, myPos);
                            SoldierPersonality settlePers = GetPersonality(soldier);
                            bool isOverwatchRoleSettle = settlePers >= SoldierPersonality.Gunner_Anchor && settlePers <= SoldierPersonality.Marksman_Spotter;
                            Squad settleSq = AiCore.GetCachedSquad(h, now);
                            bool hasSettleSq = !ReferenceEquals(settleSq, null) && settleSq.Pointer != IntPtr.Zero;
                            string settleFac = AiCore.GetCachedFaction(h, now);
                            SquadTask settleTask = hasSettleSq ? settleSq.currentTask : null;
                            bool inSettleObj = !ReferenceEquals(settleTask, null) && settleTask.Pointer != IntPtr.Zero && settleTask.IsInsideTaskArea(myPos, 1.15f);
                            bool isDefOrGarrisonSettle = AiCore.IsAsymmetricDefender(settleFac) ||
                                                         (hasSettleSq && settleSq.order == Order.defend) ||
                                                         inSettleObj;
                            bool engagedNow = AiCore.HasEnemyAndCanFireAtHimFast(__instance) ||
                                              VisionPatches.HasFiredRecently(soldier, 2.5f) ||
                                              (h.Vision.LastKnownTarget.LastSeenTime > 0f && now - h.Vision.LastKnownTarget.LastSeenTime <= 2.5f);
                            float settleScale = GetCoverDisciplineHoldScale();

                            if (curDestPtr != IntPtr.Zero &&
                                (h.Stance.SettledCoverPtr != curDestPtr || h.Stance.CoverSettledUntil <= 0f))
                            {
                                h.Stance.SettledCoverPtr = curDestPtr;
                                h.Stance.CoverArrivedTime = now;
                                float dur = ComputeCoverSettleDuration(isVantage, isDefOrGarrisonSettle, isOverwatchRoleSettle, engagedNow, settleScale);
                                h.Stance.CoverSettledUntil = now + dur;
                                h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + AiCore.Min(16.0f, dur * 0.65f));
                                CoverSettledHoldsCount++;
                            }

                            if (engagedNow)
                            {
                                h.Stance.LastCoverEngageTime = now;
                                float activeDur = ComputeCoverSettleDuration(isVantage, isDefOrGarrisonSettle, isOverwatchRoleSettle, true, settleScale);
                                h.Stance.CoverSettledUntil = AiCore.Max(h.Stance.CoverSettledUntil, now + activeDur);
                            }
                        }
                        else if (h.Stance.SettledCoverPtr != IntPtr.Zero &&
                                 AiCore.GetRawTargetDestinationPtr(soldier) != h.Stance.SettledCoverPtr)
                        {
                            h.Stance.SettledCoverPtr = IntPtr.Zero;
                            h.Stance.CoverArrivedTime = 0f;
                        }
                    }

                    bool seqHasEnemyFire = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                    bool seqIsCharging = AiCore.IsChargingFast(h, now);
                    bool seqReloadNoBolt = AiCore.IsReloadingWithoutBoltFast(soldier);
                    bool seqMustReload = soldier.MustReload();

                    if (AiCore.UsingBipodFast(soldier) || AiCore.IsBipodTransitioningFast(soldier))
                    {
                        __instance.actualPose = soldier.m_pose;
                    }
                    else if ((isRepairingVehicle && !standingOnVehicleHull && !inHullStepOff) ||
                             (isHealingTeammate && !standingOnVehicleHull && !inHullStepOff && !isEffectivelyMoving))
                    {
                        SetBotPose(__instance, soldier, SoldierPose.Crouch);
                    }
                    else if (isEffectivelyMoving && (AiCore.IsMovingFast(h, __instance, now) || isFleeingOrCoverSeeking || !seqHasEnemyFire || seqIsCharging || inPointBlankMelee))
                    {
                        Vector3 moveEndpoint = GetActualMoveEndpoint(__instance, soldier);
                        float remDistSq = AiCore.VecDistSq(in myPos, in moveEndpoint);
                        bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);

                        if (inPointBlankMelee)
                        {
                            SetBotPose(__instance, soldier, GetDesiredMeleePose(meleeEnemy, dist), true);
                        }
                        else if (seqIsCharging || isEvadingArmor || inFallbackSprint || isStaffingEmplacement)
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Idle, true);
                        }
                        else
                        {
                            ApplyDesiredMovingPose(__instance, soldier, remDistSq, suppression, stealthCrouch);
                        }
                    }
                    else
                    {
                        bool harmOwnsPose = VisionConfig.EnableEmergentDecisionEngine.Value &&
                                            h.Emergent.HasDecision &&
                                            (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SelfBandage ||
                                             h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                                             h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup);

                        if (inPointBlankMelee)
                        {
                            SetBotPose(__instance, soldier, GetDesiredMeleePose(meleeEnemy, dist), true);
                        }
                        else if (isPeeking || isHighBipodStanding || harmOwnsPose)
                        {
                            if (soldier.m_pose == SoldierPose.Prone && isFleeingOrCoverSeeking && hasMoveIntent)
                                SetBotPose(__instance, soldier, SoldierPose.Crouch, true);
                            else
                                __instance.actualPose = soldier.m_pose;
                        }
                        else if (seqHasEnemyFire && !seqIsCharging)
                        {
                            if (VisionConfig.NeverShootStandingInOpen.Value && dist > 11.0f)
                            {
                                Vector3 targetPos = AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 validStandTargetPos)
                                    ? validStandTargetPos
                                    : AiCore.VecAddScaled(in myPos, in myFwd, AiCore.Max(dist, 15f));

                                Vector3 overWallPeekPos = GetOverWallPeekTarget(curVis, targetPos);
                                bool hasOverWallDiff = AiCore.VecDistSq(in overWallPeekPos, in targetPos) > 1e-6f;
                                bool crouchClear = HasClearLineOfFireFromCrouch(soldier, targetPos, dist, curVisIsWheeledOrTank) ||
                                                   (hasOverWallDiff && HasClearLineOfFireFromCrouch(soldier, overWallPeekPos, dist, curVisIsWheeledOrTank));
                                bool standClear = !crouchClear &&
                                                  (HasClearLineOfFireFromStanding(soldier, targetPos, dist, curVisIsWheeledOrTank) ||
                                                   (hasOverWallDiff && HasClearLineOfFireFromStanding(soldier, overWallPeekPos, dist, curVisIsWheeledOrTank)));
                                bool autoPeekEnabled = ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover);
                                bool canPeekNow = now >= h.Stance.NextPeekAllowedTime;
                                bool mustStandToClearWall = autoPeekEnabled &&
                                                            canPeekNow &&
                                                            !crouchClear &&
                                                            standClear &&
                                                            suppression < maxPeekSupp &&
                                                            !ShouldDuckCoverForReload(seqReloadNoBolt, seqMustReload);

                                if (mustStandToClearWall)
                                {
                                    if (__instance.actualPose != SoldierPose.Idle || soldier.m_pose != SoldierPose.Idle)
                                    {
                                        SetBotPose(__instance, soldier, SoldierPose.Idle);
                                        h.Stance.NoProneUntil = now + 10.0f;
                                        h.Stance.PeekRestoreTime = now + GetJitteredPeekDuration(ptr, 4.0f);
                                        AutoPeeksTriggered++;
                                    }
                                }
                                else if (canPeekNow && !crouchClear && soldier.m_pose == SoldierPose.Idle && suppression < maxPeekSupp && !seqReloadNoBolt)
                                {
                                    __instance.actualPose = SoldierPose.Idle;
                                }
                                else
                                {
                                    bool inMidBoundFiringHalt = IsInCommittedFiringHalt(ptr, now);
                                    bool onCoverCombat = AiCore.IsOnCoverFast(h);
                                    bool canGoProne = now >= h.Stance.NoProneUntil &&
                                                      !onCoverCombat &&
                                                      !soldier.IsTowardWall() &&
                                                      (!inMidBoundFiringHalt || isGunner || suppression >= 65f);

                                    bool checkProne = canGoProne &&
                                                      (soldier.m_pose == SoldierPose.Prone ||
                                                       suppression >= 24f ||
                                                       now < h.Vision.UnderFireUntil ||
                                                       (h.Emergent.HasDecision &&
                                                        (h.Emergent.SmoothedHarmNow >= 0.25f || h.Emergent.CurrentDecision.TotalHarm >= 0.25f)) ||
                                                       (isGunner && !onCoverCombat && dist >= 28f));

                                    bool proneLofClear = checkProne && HasClearLineOfFireFromProne(soldier, targetPos, dist, curVisIsWheeledOrTank);
                                    bool harmWantsProne = canGoProne &&
                                                          ShouldBotChooseOrStayProneForSafety(
                                                              __instance,
                                                              soldier,
                                                              h,
                                                              inCoverOrShelteredWall: false,
                                                              hasClearProneLof: proneLofClear,
                                                              hasVisibleEnemy: true,
                                                              enemyDist: dist,
                                                              suppression: suppression,
                                                              enemyPlaneOverhead: false,
                                                              wantsToMoveOrWinPush: inMidBoundFiringHalt && suppression < 65f && !isGunner,
                                                              now: now);

                                    bool shouldBeProne = suppression >= 62f ||
                                                         (isGunner && !onCoverCombat && dist >= 28f);

                                    SoldierPose combatPose = SoldierPose.Crouch;
                                    if (canGoProne &&
                                        ((shouldBeProne && proneLofClear) ||
                                         (harmWantsProne && (proneLofClear || suppression >= 62f || (h.Emergent.HasDecision && h.Emergent.CurrentDecision.TotalHarm >= 0.72f)))))
                                    {
                                        combatPose = SoldierPose.Prone;
                                    }

                                    if (__instance.actualPose != combatPose || soldier.m_pose != combatPose)
                                    {
                                        SetBotPose(__instance, soldier, combatPose);
                                        if (now >= h.Stance.NextStanceDropAllowed)
                                        {
                                            h.Stance.NextStanceDropAllowed = now + 3.5f;
                                            SelfPreservationDrops++;
                                        }
                                    }
                                }
                            }
                            else
                            {
                                __instance.actualPose = soldier.m_pose;
                            }
                        }
                        else if (VisionConfig.EnforceStandingWhenOutOfCombat.Value)
                        {
                            if (!AiCore.IsOnVehicleFast(soldier) && AiCore.CanBotMoveAutonomously(soldier))
                            {
                                if (!AiCore.IsMovingFast(h, __instance, now) &&
                                    suppression < 20f &&
                                    !seqHasEnemyFire &&
                                    now >= h.Stance.NextVantageSeekTime)
                                {
                                    h.Stance.NextVantageSeekTime = now + 20.0f;
                                    CombatCover curCov = AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover
                                        ? h.CachedCover
                                        : null;
                                    bool hasCurCov = AiCore.IsUnityAlive(curCov);
                                    bool settledInIntactCover = AiCore.IsOnCoverFast(h) && hasCurCov && AiCore.IsCombatCoverIntact(curCov);
                                    SoldierPersonality vantagePers = GetPersonality(soldier);
                                    bool isOverwatchRole = vantagePers >= SoldierPersonality.Gunner_Anchor && vantagePers <= SoldierPersonality.Marksman_Spotter;
                                    bool alreadyVantage = hasCurCov &&
                                                          AiCore.IsCombatCoverIntact(curCov) &&
                                                          curCov.GetCoverPose() == SoldierPose.Idle &&
                                                          AiCore.HasLowCeilingOverhead(myPos, 5.5f);
                                    bool allowUpgrade = !alreadyVantage &&
                                                        (!settledInIntactCover || (now >= h.Stance.CoverSettledUntil && isOverwatchRole) || (!settledInIntactCover && isOverwatchRole));
                                    if (allowUpgrade &&
                                        !TryUpgradeToVantageOrWindowCover(__instance, soldier, h, now))
                                    {
                                        h.Stance.NextVantageSeekTime = now + 35.0f;
                                    }
                                }
                            }

                            bool inCombatHold = now < h.Stance.CombatStanceHoldUntil;
                            bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);
                            CombatCover activeCover = AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover
                                ? h.CachedCover
                                : null;
                            Transform myRoot = h.RootTr;
                            if (!AiCore.IsUnityAlive(myRoot))
                            {
                                myRoot = h.Tr.root;
                                h.RootTr = myRoot;
                            }
                            Squad seqPostSq = AiCore.GetCachedSquad(h, now);
                            bool hasSeqPostSq = !ReferenceEquals(seqPostSq, null) && seqPostSq.Pointer != IntPtr.Zero;
                            bool onActualCombatCover = AiCore.IsOnCoverFast(h) ||
                                                       (AiCore.IsUnityAlive(activeCover) && AiCore.VecDistSq(in myPos, activeCover.GetCoverPosition()) <= 3.2f * 3.2f);
                            SquadTask currentTask = hasSeqPostSq ? seqPostSq.currentTask : null;
                            bool inObjectiveZone = !ReferenceEquals(currentTask, null) && currentTask.Pointer != IntPtr.Zero && currentTask.IsInsideTaskArea(myPos, 1.15f);
                            bool isSquadAlerted = soldier.isAlerted || (hasSeqPostSq && seqPostSq.IsEnemyAwareOfThisSquad);
                            Vector3 threatDir = GetEffectiveThreatDirection(soldier, seqPostSq, myPos, myFwd);
                            bool isShelteredByWall = VisionConfig.EnableSmartWallSideCover.Value &&
                                                     IsPositionShelteredByFrontCover(myPos, threatDir, myRoot);
                            bool hasMortar = AiCore.HasHeldMortarCached(h, __instance, now);

                            bool holdDefensiveCrouch = onActualCombatCover || inObjectiveZone || isShelteredByWall || isSquadAlerted;
                            bool canAttemptStand = !ShouldDuckCoverForReload(seqReloadNoBolt, seqMustReload) &&
                                                   !soldier.isBleeding &&
                                                   !stealthCrouch &&
                                                   !hasMortar &&
                                                   suppression < duckBackSupp;
                            bool shouldStandAtCoverOrTrench = false;
                            if ((holdDefensiveCrouch || inCombatHold) && canAttemptStand)
                            {
                                bool isIndoor = AiCore.HasLowCeilingOverhead(myPos, 4.2f);
                                bool inOutdoorTrenchWindow = false;
                                if (!isIndoor &&
                                    ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover) &&
                                    now >= h.Stance.PoseLockUntil &&
                                    suppression < 18.0f)
                                {
                                    float cycleLen = (isSquadAlerted || inCombatHold) ? 11.0f : 13.0f;
                                    float phaseOffset = (AiCore.GetDeterministicHash(ptr, 197) & 127) * (cycleLen / 128f);
                                    bool canPeekTrenchNow = now >= h.Stance.NextPeekAllowedTime;
                                    inOutdoorTrenchWindow = canPeekTrenchNow &&
                                                            ((now + phaseOffset) % cycleLen) < 3.6f;
                                }

                                if (isIndoor || inOutdoorTrenchWindow)
                                {
                                    Vector3 lookFwd = myFwd;
                                    lookFwd.y = 0f;
                                    float lfSq = AiCore.VecSqrMag(in lookFwd);
                                    lookFwd = lfSq > 0.001f ? AiCore.VecScale(in lookFwd, 1f / MathF.Sqrt(lfSq)) : threatDir;

                                    bool lowCoverBlocked = AiCore.RaycastEnvironment(AiCore.Vec3(myPos.x, myPos.y + 0.76f, myPos.z), lookFwd, 2.2f, myRoot, out _);
                                    bool lintelClear = !AiCore.RaycastEnvironment(AiCore.Vec3(myPos.x, myPos.y + 1.56f, myPos.z), lookFwd, 2.6f, myRoot, out _);
                                    bool standLipClear = lowCoverBlocked &&
                                                         lintelClear &&
                                                         !AiCore.RaycastEnvironment(AiCore.Vec3(myPos.x, myPos.y + 1.36f, myPos.z), lookFwd, 5.5f, myRoot, out _);
                                    bool coverSuggestsStand = onActualCombatCover &&
                                                              AiCore.IsUnityAlive(activeCover) &&
                                                              activeCover.GetCoverPose() == SoldierPose.Idle &&
                                                              lintelClear;

                                    if (isIndoor)
                                    {
                                        // Indoor Window (lintel > 1.56m): stand to watch out window when unsuppressed;
                                        // pillboxes and low cottage/attic slits (lintel <= 1.56m) fail lintelClear and stay crouched!
                                        shouldStandAtCoverOrTrench = standLipClear || coverSuggestsStand;
                                    }
                                    else
                                    {
                                        // Outdoor Waist-High Wall (~0.75m-1.00m): if crouched eye height (~1.04m) ALREADY clears the rim,
                                        // stay crouched behind the sandbags/wall while scanning and only pop up when firing!
                                        // Outdoor Trench / Chest-High Parapet (~1.05m-1.40m): staggered sentry peek cycle (2-3 squadmates at a time).
                                        bool crouchEyeBlocked = lowCoverBlocked &&
                                                                AiCore.RaycastEnvironment(AiCore.Vec3(myPos.x, myPos.y + 1.04f, myPos.z), lookFwd, 2.3f, myRoot, out _);
                                        shouldStandAtCoverOrTrench = (crouchEyeBlocked && standLipClear) || coverSuggestsStand;
                                    }
                                }
                            }

                            bool inCoverOrWall = onActualCombatCover || isShelteredByWall;
                            bool wantSafetyProne = !hasMortar &&
                                                   (!soldier.isBleeding || (!inCoverOrWall && suppression >= 24f)) &&
                                                   !soldier.IsTowardWall() &&
                                                   now >= h.Stance.NoProneUntil &&
                                                   ShouldBotChooseOrStayProneForSafety(
                                                       __instance,
                                                       soldier,
                                                       h,
                                                       inCoverOrShelteredWall: inCoverOrWall,
                                                       hasClearProneLof: true,
                                                       hasVisibleEnemy: false,
                                                       enemyDist: dist,
                                                       suppression: suppression,
                                                       enemyPlaneOverhead: enemyPlaneOverhead && !inCombatHold,
                                                       wantsToMoveOrWinPush: false,
                                                       now: now);
                            if (wantSafetyProne)
                            {
                                __instance.pose = SoldierPose.Prone;
                                if (soldier.m_pose == SoldierPose.Prone)
                                    __instance.actualPose = SoldierPose.Prone;
                                else
                                    SetBotPose(__instance, soldier, SoldierPose.Prone);
                            }
                            else if (stealthCrouch && !hasMortar)
                            {
                                __instance.pose = SoldierPose.Crouch;
                                if (__instance.actualPose != SoldierPose.Crouch || soldier.m_pose != SoldierPose.Crouch)
                                    SetBotPose(__instance, soldier, SoldierPose.Crouch);
                            }
                            else if (shouldStandAtCoverOrTrench)
                            {
                                SetBotPose(__instance, soldier, SoldierPose.Idle);
                            }
                            else if (!holdDefensiveCrouch && !inCombatHold && suppression < 8f && !stealthCrouch && !hasMortar)
                            {
                                SetBotPose(__instance, soldier, SoldierPose.Idle);
                            }
                            else if (!stealthCrouch && !hasMortar)
                            {
                                __instance.pose = SoldierPose.Crouch;
                                if (__instance.actualPose != SoldierPose.Crouch || soldier.m_pose != SoldierPose.Crouch)
                                {
                                    SetBotPose(__instance, soldier, SoldierPose.Crouch);
                                }
                            }
                        }
                    }

                    if (isGunner && !isEffectivelyMoving)
                    {
                        Vector3 targetPos = AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 validGunnerPos)
                            ? validGunnerPos
                            : AiCore.VecAddScaled(in myPos, in myFwd, 25f);
                        HandleGunnerBipodAndWallMounting(__instance, soldier, bipod, targetPos, dist);
                    }

                    bool isCornerLeaning = false;
                    if (ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover) && !AiCore.IsOnVehicleFast(soldier))
                    {
                        if (h.Stance.DesiredLean != Soldier.LeanDirection.NotLeaning)
                        {
                            if (now < h.Stance.LeanHoldUntil &&
                                !isEffectivelyMoving &&
                                soldier.m_pose != SoldierPose.Prone &&
                                !AiCore.UsingBipodFast(soldier) &&
                                !ShouldDuckCoverForReload(seqReloadNoBolt, seqMustReload) &&
                                !soldier.isBleeding &&
                                suppression < duckBackSupp)
                            {
                                soldier.LeanState = h.Stance.DesiredLean;
                                isCornerLeaning = true;
                            }
                            else
                            {
                                h.Stance.DesiredLean = Soldier.LeanDirection.NotLeaning;
                                h.Stance.LeanHoldUntil = 0f;
                                h.Stance.NextPeekAllowedTime = AiCore.Max(h.Stance.NextPeekAllowedTime, now + peekCooldown);
                                soldier.LeanState = Soldier.LeanDirection.NotLeaning;
                            }
                        }
                        else if (!isEffectivelyMoving &&
                                 soldier.m_pose != SoldierPose.Prone &&
                                 !AiCore.UsingBipodFast(soldier) &&
                                 !ShouldDuckCoverForReload(seqReloadNoBolt, seqMustReload) &&
                                 !soldier.isBleeding &&
                                 !inPointBlankMelee &&
                                 suppression < duckBackSupp &&
                                 now >= h.Stance.NextLeanProbeTime &&
                                 now >= h.Stance.NextPeekAllowedTime)
                        {
                            h.Stance.NextLeanProbeTime = now + 1.15f;
                            Vector3 laneAimPos = AiCore.VecZero;
                            float laneDist = 0f;
                            bool hasLane = false;
                            bool laneTargetIsVeh = false;

                            if (curVisPtr != IntPtr.Zero &&
                                AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 visCenter))
                            {
                                laneAimPos = visCenter;
                                laneDist = dist > 1.0f ? dist : AiCore.VecDist(in myPos, in laneAimPos);
                                hasLane = laneDist >= 2.2f && laneDist <= 85.0f;
                                laneTargetIsVeh = curVisIsWheeledOrTank;
                            }
                            else if (h.Vision.LastKnownTarget.LastSeenTime > 0f &&
                                     (now - h.Vision.LastKnownTarget.LastSeenTime) <= 12.0f)
                            {
                                Vector3 lkPt = h.Vision.LastKnownTarget.LastSeenPos;
                                laneAimPos = AiCore.Vec3(lkPt.x, lkPt.y + 0.95f, lkPt.z);
                                laneDist = AiCore.VecDist(in myPos, in laneAimPos);
                                hasLane = laneDist >= 4.0f && laneDist <= 80.0f;
                            }
                            else if (soldier.isAlerted || now < h.Stance.CombatStanceHoldUntil)
                            {
                                Squad leanSq = AiCore.GetCachedSquad(h, now);
                                Vector3 laneDirGuess = GetEffectiveThreatDirection(soldier, leanSq, myPos, myFwd);
                                if (AiCore.VecSqrMag(in laneDirGuess) > 0.01f)
                                {
                                    laneAimPos = AiCore.Vec3(myPos.x + laneDirGuess.x * 16.0f, myPos.y + laneDirGuess.y * 16.0f + 1.0f, myPos.z + laneDirGuess.z * 16.0f);
                                    laneDist = 16.0f;
                                    hasLane = true;
                                }
                            }

                            if (hasLane)
                            {
                                Vector3 flatLane = AiCore.Vec3(laneAimPos.x - myPos.x, 0f, laneAimPos.z - myPos.z);
                                if (AiCore.VecSqrMag(in flatLane) > 0.25f)
                                {
                                    Vector3 laneDir = AiCore.VecNorm(in flatLane);
                                    float centerH = soldier.m_pose == SoldierPose.Crouch ? 0.90f : 1.42f;
                                    if (AiCore.RaycastEnvironment(AiCore.Vec3(myPos.x, myPos.y + centerH, myPos.z), laneDir, 2.2f, h.RootTr, out _) &&
                                        TryFindCornerLeanDirection(soldier, laneAimPos, laneDist, out Soldier.LeanDirection laneLean, laneTargetIsVeh))
                                    {
                                        h.Stance.DesiredLean = laneLean;
                                        h.Stance.LeanHoldUntil = now + GetJitteredPeekDuration(ptr, 3.2f);
                                        soldier.LeanState = laneLean;
                                        isCornerLeaning = true;
                                        AutoPeeksTriggered++;
                                    }
                                }
                            }
                        }
                    }

                    if (!inPointBlankMelee && !isPeeking && !isCornerLeaning && !AiCore.IsMovingFast(h, __instance, now))
                    {
                        TryApplyAntiStackSpacingStep(__instance, soldier, h, myPos, isOnBridge, now, 3.5f);
                    }

                    // Stabilize upper-body aiming posture (pointGunEndTime) vs wall proximity (isTowardWallTps):
                    // Native SoldierAI.SequentialUpdate (0x18055F7F2) and GetBestVisibleEnemy (0x18074AEEC) call
                    // SetAlertedFor(10f) whenever visibleTarget != null, even if targetInWeaponRange is false,
                    // the target is an invulnerable tank, or the soldier's muzzle is blocked by cover.
                    bool isWallBlockedNow = now < h.Stance.WallBlockedUntil;
                    bool activelyPeekingOrLeaning = isPeeking || isCornerLeaning;
                    if (!seqHasEnemyFire || (isWallBlockedNow && !activelyPeekingOrLeaning))
                    {
                        soldier.pointGunEndTime = (soldier.isTowardWallTps || (isWallBlockedNow && !activelyPeekingOrLeaning))
                            ? AiCore.Min(__state.PrevPointGunEndTime, now)
                            : __state.PrevPointGunEndTime;
                    }
                    else if (!isWallBlockedNow && soldier.isTowardWallTps)
                    {
                        soldier.isTowardWallTps = false;
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.ModSeqUpdate, modPostStart);
                }
            }
        }

        // =====================================================================
        // PATCH 2: SoldierAI.ProcessAiAccuracy
        // =====================================================================
        internal static float ComputePartialExposureSpreadMultiplier(float distMeters, bool isRapidAutoWeapon)
        {
            if (distMeters <= 12.0f)
                return 1.0f;

            float t = Mathf.Clamp01((distMeters - 12.0f) / 33.0f);
            return isRapidAutoWeapon
                ? Mathf.Lerp(1.32f, 1.58f, t)
                : Mathf.Lerp(1.25f, 1.45f, t);
        }

        private static void RecordExposedOverWallAim(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            in Vector3 exposedPos,
            in Vector3 rawTargetPos,
            float dist,
            float now)
        {
            GenericGun heldGun = soldier.GetHeldGun(0);
            h.Stance.ExposedAimYOffset = AiCore.Clamp(exposedPos.y - rawTargetPos.y, 0f, 0.72f);
            h.Stance.ExposedAimUntil = now + 0.32f;
            h.Stance.ExposedAimTargetDist = dist;
            h.Stance.ExposedAimIsAuto = heldGun != null && heldGun.IsFullAuto();
            h.Stance.WallBlockedUntil = 0f;
        }

        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.ProcessAiAccuracy))]
        public static class SoldierAI_ProcessAiAccuracy_Patch
        {
            public static void Postfix(Soldier __0, ref float __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __0 == null || __result <= 0f)
                        return;

                    float vet01 = GetVeterancy01(__0);
                    float spreadMult = 1.0f;

                    if (VisionConfig.EnableVeteranSystem.Value && vet01 > 0.02f)
                    {
                        float maxReduction = Mathf.Clamp(VisionConfig.VeteranMaxSpreadReduction.Value, 0f, 0.40f);
                        spreadMult *= (1.0f - (vet01 * maxReduction));
                    }

                    SoldierPersonality pers = GetPersonality(__0);
                    if (pers == SoldierPersonality.Marksman_Deadeye && __0.m_pose >= SoldierPose.Crouch)
                    {
                        spreadMult *= 0.88f;
                    }
                    else if (pers == SoldierPersonality.Rifleman_Cautious && __0.GetSuppressionValue() > 28f)
                    {
                        float cure = VisionConfig.VeterancyCuresSkittishness.Value ? vet01 : 0f;
                        spreadMult *= Mathf.Lerp(1.12f, 1.00f, cure);
                    }

                    if (AiCore.TryGetSoldierHandles(__0.Pointer, out AiCore.SoldierFastHandles sh) &&
                        AiCore.FastTime < sh.Stance.ExposedAimUntil)
                    {
                        spreadMult *= ComputePartialExposureSpreadMultiplier(
                            sh.Stance.ExposedAimTargetDist,
                            sh.Stance.ExposedAimIsAuto);
                    }

                    __result *= spreadMult;
                }
                catch { }
            }
        }

        // =====================================================================
        // PATCH 3: SoldierAI.OnSuppressed
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.OnSuppressed))]
        public static class SoldierAI_OnSuppressed_Patch
        {
            public static bool Prefix(SoldierAI __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null)
                        return true;

                    Soldier soldier = __instance.character;
                    if (!AiCore.IsLocallyOwnedBot(soldier))
                        return true;

                    float now = Time.time;
                    // Prevent vanilla OnSuppressed (0x18055DE16) from calling soldier.GetDestinationInsideArea() -> CoverPosition(nearestTree)
                    // when the bot is actively executing a protected raw-position override (bailed-crew evacuation, fallback sprint, casualty drag, etc.)!
                    if (TryGetProtectedBotMoveOverride(soldier.Pointer, now, out _))
                    {
                        __instance.nextSuppressionCheckTime = now + 2.2f;
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(SoldierAI __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null)
                        return;

                    Soldier soldier = __instance.character;
                    if (!AiCore.IsLocallyOwnedBot(soldier) || AiCore.IsSoldierInVehicleOrTransition(soldier))
                        return;

                    AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
                    IntPtr ptr = soldier.Pointer;
                    float now = Time.time;
                    if (sh != null)
                        sh.Stance.CombatStanceHoldUntil = now + 6.0f;

                    AddCombatExperienceBonus(soldier, 1.5f);

                    float vet01 = GetVeterancy01(soldier);
                    float curSupp = soldier.GetSuppressionValue();
                    SoldierPersonality pers = GetPersonality(soldier);

                    if (VisionConfig.EnableEmergentDecisionEngine.Value)
                    {
                        EmergentRuntimeBridge.NotifyIncomingSuppression(soldier, Vector3.zero, false, curSupp);
                    }

                    // Wake H.A.R.M. immediately after a brief human startle (0.16s-0.43s) so shot-at bots
                    // re-evaluate right away instead of continuing an old open-ground advance!
                    if (sh != null)
                    {
                        float startle = 0.16f + ((AiCore.GetDeterministicHash(ptr, 211) & 15) * 0.018f);
                        sh.Emergent.NextPlanTime = Mathf.Min(sh.Emergent.NextPlanTime, now + startle);
                        if (AiCore.GetRawVisibleTargetPtr(__instance) == IntPtr.Zero)
                            AiCore.EnqueueUrgentUnderFireWake(sh, now + startle);
                    }

                    if (VisionConfig.EnableShellShockSurrender.Value &&
                        curSupp >= 52f &&
                        TryEvaluateShellShockSurrender(__instance, soldier, pers, vet01, curSupp))
                    {
                        return;
                    }

                    float desiredCooldown = Mathf.Lerp(3.6f, 1.9f, vet01);
                    if (__instance.nextSuppressionCheckTime > now + desiredCooldown)
                    {
                        __instance.nextSuppressionCheckTime = now + desiredCooldown;
                    }
                }
                catch { }
            }
        }

        internal static float EvaluateInfantrySightReactionDelay(
            float dist,
            float turnDeg,
            float vet01,
            bool isMoving,
            bool isWatchingSector,
            bool inActiveFirefight,
            bool isNewTarget,
            bool isGunner,
            bool usingBipod,
            bool rapidCqbSwitch,
            bool acquiringUnderFireShooter,
            float suppression,
            float jitter01,
            bool eliteCqbReflex = false)
        {
            if (dist <= 6.0f)
            {
                if (rapidCqbSwitch)
                    return 0.10f;
                if (acquiringUnderFireShooter)
                    return AiCore.Lerp(0.16f, 0.10f, vet01);

                float closeBase = isWatchingSector
                    ? AiCore.Lerp(0.16f, 0.11f, vet01)
                    : (AiCore.Lerp(0.20f, 0.13f, vet01) + AiCore.Clamp01(turnDeg / 135.0f) * 0.09f + (isMoving ? 0.03f : 0f));
                float rawCloseDelay = AiCore.Clamp(closeBase + AiCore.Clamp01(jitter01) * 0.03f, 0.12f, 0.28f);
                if (eliteCqbReflex)
                    rawCloseDelay = AiCore.Max(0.12f, rawCloseDelay * 0.88f);
                return rawCloseDelay;
            }

            float baseDelay;
            if (inActiveFirefight && isNewTarget)
            {
                if (turnDeg <= 26.0f)
                    baseDelay = AiCore.Lerp(0.18f, 0.10f, vet01) + (turnDeg / 26.0f) * 0.06f;
                else
                    baseDelay = AiCore.Lerp(0.24f, 0.15f, vet01) + AiCore.Clamp01((turnDeg - 26.0f) / 110.0f) * 0.18f;
            }
            else if (isWatchingSector)
            {
                baseDelay = AiCore.Lerp(0.20f, 0.12f, vet01) + (dist > 95.0f ? 0.06f : 0f);
            }
            else
            {
                baseDelay = AiCore.Lerp(0.38f, 0.24f, vet01) +
                            AiCore.Clamp01(turnDeg / 135.0f) * 0.20f +
                            (isMoving ? 0.08f : 0f) +
                            ((isGunner && !usingBipod) ? 0.08f : 0f) -
                            ((dist <= 12.0f && !isGunner) ? 0.06f : 0f);
            }

            if (!acquiringUnderFireShooter && suppression >= 18.0f)
            {
                baseDelay += AiCore.Clamp01((suppression - 18.0f) / 60.0f) * 0.10f;
            }

            float minFloor = (inActiveFirefight || acquiringUnderFireShooter || rapidCqbSwitch) ? 0.10f : 0.12f;
            float totalDelay = AiCore.Clamp(baseDelay + AiCore.Clamp01(jitter01) * 0.09f, minFloor, 0.65f);

            if (dist <= 14.0f)
            {
                if (rapidCqbSwitch)
                    totalDelay = AiCore.Min(totalDelay, 0.10f);
                else if (acquiringUnderFireShooter)
                    totalDelay = AiCore.Min(totalDelay, 0.18f);
                else
                    totalDelay = AiCore.Min(totalDelay, AiCore.Lerp(0.35f, 0.22f, vet01));
            }
            else if (acquiringUnderFireShooter)
            {
                totalDelay = AiCore.Min(totalDelay, dist <= 18.0f ? 0.18f : AiCore.Lerp(0.28f, 0.14f, vet01));
            }

            if (eliteCqbReflex && dist <= 18.0f)
            {
                float reflexFloor = totalDelay < 0.12f ? totalDelay : 0.12f;
                totalDelay = AiCore.Max(reflexFloor, totalDelay * 0.88f);
            }

            return totalDelay;
        }

        internal static bool EvaluateCloseThreatChainSwitch(
            bool isNewTarget,
            float dist,
            float turnDeg,
            float timeSinceLastSeen,
            bool hasPersonalLos,
            bool isGunner)
        {
            return isNewTarget &&
                   hasPersonalLos &&
                   !isGunner &&
                   dist <= 16.0f &&
                   turnDeg <= 26.0f &&
                   timeSinceLastSeen >= 0f &&
                   timeSinceLastSeen <= 1.8f;
        }

        internal static void EvaluateFriendlyFireBlockRecovery(
            bool currentlyBlocked,
            bool lineStillBlocked,
            float now,
            float existingBlockedUntil,
            out bool shouldBlockFire,
            out float nextCheckTime,
            out float nextBlockedUntil,
            out bool laneJustCleared)
        {
            if (lineStillBlocked)
            {
                shouldBlockFire = true;
                nextCheckTime = now + 0.10f;
                nextBlockedUntil = now + 0.14f;
                laneJustCleared = false;
                return;
            }

            shouldBlockFire = false;
            nextCheckTime = now + 0.22f;
            nextBlockedUntil = 0f;
            laneJustCleared = currentlyBlocked && now < existingBlockedUntil;
        }

        internal static bool EvaluatePostDismountShotTimerClamp(
            bool inPostDismountWindow,
            float now,
            float throwFireHoldUntil,
            float currentNextShotFires,
            out float clampedNextShotFires)
        {
            if (inPostDismountWindow &&
                now >= throwFireHoldUntil &&
                currentNextShotFires > now + 0.15f)
            {
                clampedNextShotFires = now + 0.15f;
                return true;
            }

            clampedNextShotFires = currentNextShotFires;
            return false;
        }

        // =====================================================================
        // PATCH 5: SoldierAI.RotateAndFireToward
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.RotateAndFireToward))]
        public static class SoldierAI_RotateAndFireToward_Patch
        {
            private static void TryRefreshLiveAimingEnemy(
                SoldierAI ai,
                Soldier soldier,
                IntPtr curVisPtr,
                Vector3 myPos,
                Vector3 aimPos,
                float dist,
                float now)
            {
                if (curVisPtr == IntPtr.Zero || !ai.allowFireAtEnemy || AiCore.HasMovementsSlowedFast(soldier, now))
                    return;

                float aimThreshDeg = dist <= 10.0f ? 20.0f : 16.0f;
                if (AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in aimPos, in myPos)) <= aimThreshDeg)
                {
                    if (!ai.aimingEnemy)
                    {
                        ai.aimingEnemy = true;
                        if (!soldier.HoldsMeleeWeapon && !AiCore.IsAimingFast(soldier))
                            soldier.SetAiming(true);
                    }
                    if (!soldier.isSprinting && soldier.pointGunEndTime < now + 0.5f)
                        soldier.pointGunEndTime = now + 2.5f;
                }
            }
            public struct RotateAndFirePatchState
            {
                public long ProfStamp;
                public AiCore.SoldierFastHandles Handles;
                public float PrevShotFiresEnd;
                public IntPtr TargetPtr;
                public float Dist;
                public float AimAngleDeg;
                public bool BlockFire;
                public bool WallBlocked;
                public bool InPointBlankMelee;
            }

            public static bool Prefix(SoldierAI __instance, ref Vector3 __0, float __1, out RotateAndFirePatchState __state)
            {
                __state = new RotateAndFirePatchState { ProfStamp = HitchProfiler.Begin() };
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h) || !AiCore.IsUnityAlive(h.Tr))
                        return true;

                    __state.Handles = h;
                    __state.PrevShotFiresEnd = __instance.shotFiresEnd;
                    Soldier soldier = h.Ref;
                    IntPtr ptr = h.Ptr;
                    int curFrame = AiCore.FastFrameCount;
                    float now = AiCore.FastTime;

                    // Immediately abort firing if the current target is a surrendered prisoner, incapacitated casualty,
                    // or enemy undergoing syringe capture (prevents 1.0s-2.0s stale visibleTarget friendly executions!)
                    IntPtr curVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                    __state.TargetPtr = curVisPtr;
                    if (curVisPtr != IntPtr.Zero &&
                        AiCore.TryGetSoldierHandles(curVisPtr, out AiCore.SoldierFastHandles curVisSolH) &&
                        AiCore.IsSoldierNonCombatantOrSurrendered(curVisSolH.Ref, curVisSolH))
                    {
                        __instance.visibleTarget = null;
                        __instance.allowFireAtEnemy = false;
                        __instance.targetInWeaponRange = false;
                        __instance.aimingEnemy = false;
                        __instance.shotFiresEnd = 0f;
                        soldier.CurrentVisibleTarget = null;
                        soldier.SetGunTriggerPressed(false);
                        h.Combat.RotateFireFrame.Frame = -1;
                        if (!ReferenceEquals(h.Vision.LastKnownTarget.Target, null) && h.Vision.LastKnownTarget.Target.Pointer == curVisPtr)
                            h.Vision.LastKnownTarget = default;
                        __state.BlockFire = true;
                        return false;
                    }

                    // Hold gunfire during an active grenade throw (including Co-op's 1.5s delayed SynchItemThrow
                    // remote animation window so vanilla clients never see full-auto gunfire mid-throw).
                    if (now < h.Combat.ThrowFireHoldUntil)
                    {
                        __instance.shotFiresEnd = 0f;
                        soldier.SetGunTriggerPressed(false);
                        if (soldier.triggerState == Soldier.TriggerState.Firing)
                            soldier.StopFire();
                        bool throwMoving = AiCore.IsMovingFast(h, __instance, now);
                        h.Combat.RotateFireFrame = new RotateAndFireFrameState
                        {
                            Frame = curFrame,
                            BlockFire = true,
                            IsMoving = throwMoving
                        };
                        if (!throwMoving)
                        {
                            Vector3 myThrowPos = AiCore.GetCachedPosition(h, curFrame);
                            Vector3 faceDir = (now < h.Combat.PendingThrowFaceUntil && AiCore.VecSqrMag(in h.Combat.PendingThrowFaceDir) > 0.01f)
                                ? h.Combat.PendingThrowFaceDir
                                : AiCore.VecSub(in __0, in myThrowPos);
                            if (AiCore.HorizontalAngleToDirection(soldier, faceDir) > 8.0f)
                                AiCore.RotateBodyWithoutRaisingGun(soldier, faceDir, __1);
                        }
                        __state.BlockFire = true;
                        return false;
                    }

                    // Physics catch-up spiral guard (FixedSteps: 2..5 in the same render frame):
                    // Reuse frame N's fire-permission & aim-point decision without re-running raycasts,
                    // bridge grid probes, bipod lookups, or veterancy queries 5x in one frame!
                    RotateAndFireFrameState prevFrameState = h.Combat.RotateFireFrame;
                    if (prevFrameState.Frame == curFrame && curFrame > 0)
                    {
                        if (prevFrameState.HasCustomTarget)
                            __0 = prevFrameState.CustomTargetPos;

                        Vector3 myCatchPos = AiCore.GetCachedPosition(h, curFrame);
                        __state.Dist = AiCore.VecDist(in myCatchPos, in __0);
                        __state.AimAngleDeg = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in __0, in myCatchPos));
                        __state.BlockFire = prevFrameState.BlockFire;
                        __state.WallBlocked = prevFrameState.WallBlocked;
                        __state.InPointBlankMelee = prevFrameState.InPointBlankMelee;

                        if (!prevFrameState.BlockFire)
                        {
                            if (prevFrameState.ClampDistForEmplacementShoot && __instance.distFromTarget < 1.62f)
                                __instance.distFromTarget = 1.65f;
                            if (!prevFrameState.InPointBlankMelee && curVisPtr != IntPtr.Zero && !__instance.aimingEnemy)
                            {
                                TryRefreshLiveAimingEnemy(__instance, soldier, curVisPtr, myCatchPos, __0, __state.Dist, now);
                            }
                            return true;
                        }

                        __instance.shotFiresEnd = 0f;
                        soldier.SetGunTriggerPressed(false);
                        if (prevFrameState.WallBlocked && !prevFrameState.IsPeeking)
                            soldier.pointGunEndTime = AiCore.Min(soldier.pointGunEndTime, now);

                        if (!prevFrameState.InPointBlankMelee && !prevFrameState.IsMoving)
                        {
                            Vector3 toTarget = AiCore.VecSub(in __0, in myCatchPos);
                            if (AiCore.HorizontalAngleToDirection(soldier, toTarget) > 8.0f)
                                AiCore.RotateBodyWithoutRaisingGun(soldier, toTarget, __1);
                        }
                        return false;
                    }

                    h.Stance.CombatStanceHoldUntil = now + 6.0f;
                    Vector3 myPos = AiCore.GetCachedPosition(h, curFrame);

                    float dist = __instance.distFromTarget;
                    if (dist <= 0.1f)
                        dist = AiCore.VecDist(in myPos, in __0);

                    bool hasCustomTarget = false;
                    Vector3 customTargetPos = __0;

                    Spottable visTarget = null;
                    bool visTargetLoaded = false;
                    Spottable GetVisTarget()
                    {
                        if (!visTargetLoaded)
                        {
                            visTargetLoaded = true;
                            visTarget = curVisPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(curVisPtr) : null;
                        }
                        return visTarget;
                    }

                    AiCore.VehicleFastHandles visVehH = null;
                    bool visIsVeh = false;
                    bool visIsWheeledOrTank = false;
                    bool visIsAir = false;
                    if (curVisPtr != IntPtr.Zero)
                    {
                        if (AiCore.TryResolveSpottableByPtr(curVisPtr, out AiCore.SoldierFastHandles visSolH, out visVehH, out bool visNonUnit))
                        {
                            if (visVehH != null)
                            {
                                visIsVeh = true;
                                visIsWheeledOrTank = visVehH.IsWheeledOrTank;
                                visIsAir = visVehH.IsAir;
                            }
                            else if (visSolH == null && visNonUnit)
                            {
                                Spottable fallbackVis = GetVisTarget();
                                if (!ReferenceEquals(fallbackVis, null) && fallbackVis != null)
                                {
                                    visIsWheeledOrTank = fallbackVis.IsWheeledVehicleOrTank();
                                    visIsAir = !visIsWheeledOrTank && fallbackVis.IsAirVehicle();
                                }
                                else
                                {
                                    curVisPtr = IntPtr.Zero;
                                }
                            }
                        }
                        else
                        {
                            curVisPtr = IntPtr.Zero;
                        }
                    }

                    if (VisionConfig.PreventSmallArmsFireAtTanks.Value &&
                        visIsWheeledOrTank &&
                        !AiCore.IsOnVehicleFast(soldier))
                    {
                        Vehicle targetVeh = (visIsVeh && visVehH != null && !ReferenceEquals(visVehH.Ref, null) && AiCore.IsUnityNativePtrAlive(visVehH.Ptr))
                            ? visVehH.Ref
                            : (!visIsVeh ? GetVisTarget()?.TryCast<Vehicle>() : null);
                        if (AiCore.IsUnityAlive(targetVeh))
                        {
                            IntPtr vehPtr = targetVeh.Pointer;
                            VehicleAimCache aimCache = h.Combat.VehicleAim;
                            if (aimCache.VehiclePtr != vehPtr || now >= aimCache.ExpireTime)
                            {
                                bool canEngage = TryEvaluateVehicleTarget(
                                    soldier,
                                    targetVeh,
                                    dist,
                                    out _,
                                    out Vector3 evalAimPoint,
                                    out bool evalHasCustomAim);

                                aimCache = new VehicleAimCache
                                {
                                    VehiclePtr = vehPtr,
                                    ExpireTime = now + 0.40f,
                                    CanEngage = canEngage,
                                    HasCustomAimPoint = evalHasCustomAim,
                                    CustomAimPoint = evalAimPoint
                                };
                                h.Combat.VehicleAim = aimCache;
                            }

                            if (aimCache.CanEngage)
                            {
                                if (aimCache.HasCustomAimPoint)
                                {
                                    __0 = aimCache.CustomAimPoint;
                                    hasCustomTarget = true;
                                    customTargetPos = __0;
                                    dist = AiCore.VecDist(in myPos, in __0);
                                }
                            }
                            else if (TryFindVisibleFootEnemy(soldier, out Spottable rotAltEnemy, out float rotAltDist))
                            {
                                __instance.visibleTarget = rotAltEnemy;
                                soldier.CurrentVisibleTarget = rotAltEnemy;
                                curVisPtr = rotAltEnemy.Pointer;
                                visTarget = rotAltEnemy;
                                visTargetLoaded = true;
                                visIsVeh = false;
                                visVehH = null;
                                visIsWheeledOrTank = false;
                                visIsAir = false;
                                __instance.distFromTarget = rotAltDist;
                                __instance.targetInWeaponRange = true;
                                if (!AiCore.HasMovementsSlowedFast(soldier, now))
                                {
                                    __instance.allowFireAtEnemy = true;
                                    __instance.moveLookingTarget = true;
                                }
                                __0 = rotAltEnemy.GetCenterOfUnit();
                                hasCustomTarget = true;
                                customTargetPos = __0;
                                dist = rotAltDist;
                            }
                            else
                            {
                                __instance.targetInWeaponRange = false;
                                __instance.allowFireAtEnemy = false;
                                __instance.aimingEnemy = false;
                                __instance.shotFiresEnd = 0f;
                                soldier.SetGunTriggerPressed(false);
                                soldier.pointGunEndTime = AiCore.Min(soldier.pointGunEndTime, now);
                                if (now >= h.Combat.NextTankDisciplineCountTime)
                                {
                                    h.Combat.NextTankDisciplineCountTime = now + 3.0f;
                                    UselessTankFirePrevented++;
                                }
                                h.Combat.RotateFireFrame = new RotateAndFireFrameState
                                {
                                    Frame = curFrame,
                                    BlockFire = true,
                                    WallBlocked = true,
                                    IsMoving = true
                                };
                                return false;
                            }
                        }
                    }

                    Vector3 rawTargetPos = __0;
                    bool hasVehicleCustomTarget = hasCustomTarget;
                    if (!hasCustomTarget &&
                        now < h.Stance.ExposedAimUntil &&
                        h.Stance.ExposedAimYOffset > 0.01f &&
                        curVisPtr != IntPtr.Zero &&
                        !visIsWheeledOrTank &&
                        !visIsAir)
                    {
                        __0 = new Vector3(__0.x, __0.y + h.Stance.ExposedAimYOffset, __0.z);
                        hasCustomTarget = true;
                        customTargetPos = __0;
                    }

                    float vet01 = GetVeterancy01(soldier);
                    bool blockFire = false;
                    bool wallBlocked = false;
                    bool isMoving = AiCore.IsMovingFast(h, __instance, now);
                    bool isPeeking = h.Stance.PeekRestoreTime > 0f && now < h.Stance.PeekRestoreTime;
                    bool isHighBipodStanding = now < h.Stance.BipodStandUntil;
                    bool isGunner = AiCore.GetCachedGunnerAndBipod(h, now, out AttachmentBipod bipod);
                    bool onVehicle = AiCore.IsOnVehicleFast(soldier);
                    bool isOnBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
                                      !onVehicle &&
                                      AiCore.IsOnBridgeOrNarrowCrossing(myPos);
                    if (isOnBridge)
                    {
                        h.Stance.NoProneUntil = now + 3.5f;
                    }

                    if (!isMoving && !onVehicle)
                    {
                        __instance.actualPose = soldier.m_pose;
                    }

                    if (now < h.Combat.PostDismountReadyWindowUntil)
                    {
                        if (!soldier.isSprinting && soldier.pointGunEndTime < now + 1.0f)
                            soldier.pointGunEndTime = now + 2.0f;
                        if (EvaluatePostDismountShotTimerClamp(
                                inPostDismountWindow: true,
                                now,
                                h.Combat.ThrowFireHoldUntil,
                                __instance.nextAvailableShotFires,
                                out float dismountShot))
                        {
                            __instance.nextAvailableShotFires = dismountShot;
                        }
                    }

                    // Dynamic Human Reaction Time ("Watching vs. Caught Out"):
                    // Single authoritative timer across all ranges anchored to FirstSpotTime; physically rotates
                    // body, shoulders weapon, and acquires a sight picture before pulling the trigger.
                    if (VisionConfig.EnableDynamicHumanReactionTime.Value &&
                        curVisPtr != IntPtr.Zero)
                    {
                        IntPtr curTgtPtr = curVisPtr;
                        InfantrySightReactionState rState = h.Combat.SightReaction;
                        bool isNewTarget = curTgtPtr != rState.LastTargetPtr;
                        bool isColdReacquire = rState.LastSeenTime <= 0f || (now - rState.LastSeenTime) > 2.2f;
                        float spotAnchor = rState.FirstSpotTime;
                        if (isNewTarget || isColdReacquire)
                        {
                            bool inActiveFirefight = !isColdReacquire && rState.LastSeenTime > 0f && (now - rState.LastSeenTime) <= 1.8f;
                            float sinceLastSeen = rState.LastSeenTime > 0f ? (now - rState.LastSeenTime) : -1f;
                            float turnDeg = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in __0, in myPos));
                            bool preConeEligible = isNewTarget &&
                                                   !isGunner &&
                                                   dist <= 16.0f &&
                                                   turnDeg <= 26.0f &&
                                                   sinceLastSeen >= 0f &&
                                                   sinceLastSeen <= 1.8f &&
                                                   __instance.allowFireAtEnemy &&
                                                   curTgtPtr == AiCore.GetRawVisibleTargetPtr(__instance);
                            Spottable preConeSpot = preConeEligible ? GetVisTarget() : null;
                            bool hasPersonalLosForChain = preConeEligible &&
                                                          !ReferenceEquals(preConeSpot, null) &&
                                                          preConeSpot.Pointer != IntPtr.Zero &&
                                                          soldier.CanSee(preConeSpot);
                            bool forwardConeChain = EvaluateCloseThreatChainSwitch(
                                isNewTarget,
                                dist,
                                turnDeg,
                                sinceLastSeen,
                                hasPersonalLosForChain,
                                isGunner);
                            bool rapidCqbSwitch = forwardConeChain ||
                                                  (dist <= 14.0f && rState.LastSeenTime > 0f && (now - rState.LastSeenTime) <= 1.5f);
                            bool isWatchingSector = !isMoving &&
                                                    turnDeg <= 32.0f &&
                                                    (AiCore.IsOnCoverFast(h) || AiCore.UsingBipodFast(soldier) || now < soldier.pointGunEndTime || h.Vision.StationaryWatch.HasWatchDir);
                            bool acquiringUnderFireShooter = now < h.Vision.UnderFireUntil &&
                                                             h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                                             curTgtPtr == h.Vision.UnderFireAttackerPtr;
                            float curSuppForReact = AiCore.GetSuppressionFast(soldier);
                            float jitter01 = (AiCore.GetDeterministicHash(ptr, curTgtPtr.GetHashCode()) & 31) / 31.0f;
                            string myFacReact = AiCore.GetCachedFaction(h, now);
                            bool eliteCqbReflex = GetFactionCommandProfile(myFacReact).NationSpecial == NationSpecialKind.EliteCqbGurkhaNz;
                            float totalDelay = EvaluateInfantrySightReactionDelay(
                                dist,
                                turnDeg,
                                vet01,
                                isMoving,
                                isWatchingSector,
                                inActiveFirefight,
                                isNewTarget,
                                isGunner,
                                AiCore.UsingBipodFast(soldier),
                                rapidCqbSwitch,
                                acquiringUnderFireShooter,
                                curSuppForReact,
                                jitter01,
                                eliteCqbReflex);
                            if (forwardConeChain)
                                totalDelay = AiCore.Min(totalDelay, 0.08f);

                            spotAnchor = (rState.FirstSpotTargetPtr == curTgtPtr &&
                                          rState.FirstSpotTime > 0f &&
                                          now >= rState.FirstSpotTime &&
                                          (now - rState.FirstSpotTime) <= 2.2f)
                                ? rState.FirstSpotTime
                                : now;
                            float targetFireAt = spotAnchor + totalDelay;
                            if (!__instance.aimingEnemy && targetFireAt < now + 0.04f)
                                targetFireAt = now + 0.04f;

                            if (__instance.nextAvailableShotFires < targetFireAt)
                            {
                                __instance.nextAvailableShotFires = targetFireAt;
                                if ((!inActiveFirefight || turnDeg > 12.0f) && !forwardConeChain)
                                {
                                    __instance.shotFiresEnd = 0f;
                                    soldier.SetGunTriggerPressed(false);
                                }
                            }

                            if (rState.FirstSpotTargetPtr != curTgtPtr || rState.FirstSpotTime <= 0f || (now - rState.FirstSpotTime) > 2.2f)
                            {
                                rState.FirstSpotTargetPtr = curTgtPtr;
                                rState.FirstSpotTime = spotAnchor;
                            }

                            float commitJitter = (AiCore.GetDeterministicHash(ptr, curTgtPtr.GetHashCode() ^ 73) & 15) * 0.06f;
                            rState.LockedUntil = now + 2.6f + commitJitter;
                        }
                        else if (now < __instance.shotFiresEnd && rState.LockedUntil < now + 0.6f)
                        {
                            rState.LockedUntil = now + 0.6f;
                        }

                        rState.LastTargetPtr = curTgtPtr;
                        rState.LastSeenTime = now;
                        h.Combat.SightReaction = rState;
                    }

                    bool inPointBlankMelee = false;
                    if (dist <= 6.2f &&
                        IsEngagedInPointBlankMelee(
                            __instance,
                            soldier,
                            dist,
                            out Soldier meleeEnemy,
                            out _,
                            out float ceaseFireRange,
                            out float strikeRange,
                            out int rotMeleeSlot) &&
                        !ReferenceEquals(meleeEnemy, null) && AiCore.IsUnityAlive(meleeEnemy))
                    {
                        inPointBlankMelee = true;
                        AiCore.SoldierFastHandles enemyH = AiCore.GetOrCreateSoldierHandles(meleeEnemy);
                        Vector3 enemyPos = (enemyH != null && AiCore.IsUnityAlive(enemyH.Tr)) ? AiCore.GetCachedPosition(enemyH, curFrame) : __0;

                        UpdatePointBlankMeleeEngagement(
                            __instance,
                            soldier,
                            h,
                            meleeEnemy,
                            dist,
                            strikeRange,
                            rotMeleeSlot,
                            now,
                            isPerFrameHook: true);

                        bool shouldCeaseFireForMelee = soldier.HoldsMeleeWeapon ||
                                                       AiCore.IsHeldGunEmptyOrReloading(soldier, soldier.GetHeldGun()) ||
                                                       dist <= strikeRange + 0.10f;
                        if (dist <= ceaseFireRange && shouldCeaseFireForMelee)
                        {
                            blockFire = true;
                            Vector3 dirToEnemy = new Vector3(enemyPos.x - myPos.x, 0f, enemyPos.z - myPos.z);
                            float sq = AiCore.VecSqrMag(in dirToEnemy);
                            if (sq > 0.06f && AiCore.HorizontalAngleToDirection(soldier, dirToEnemy) > 6.0f)
                            {
                                float turnMult = dist < 1.10f ? 1.25f : 2.0f;
                                AiCore.RotateSoldierClamped(soldier, AiCore.VecScale(in dirToEnemy, 1f / AiCore.Sqrt(sq)), __1 * turnMult, 380f);
                            }
                        }
                    }

                    bool rotateTargetIsVeh = visIsWheeledOrTank;
                    if (!isMoving &&
                        !inPointBlankMelee &&
                        VisionConfig.NeverShootStandingInOpen.Value &&
                        !isPeeking &&
                        !isHighBipodStanding &&
                        !onVehicle &&
                        !AiCore.IsChargingFast(h, now) &&
                        !AiCore.UsingBipodFast(soldier))
                    {
                        if (soldier.m_pose == SoldierPose.Idle && dist > 11.0f && dist < 220f)
                        {
                            float curSupp = AiCore.GetSuppressionFast(soldier);
                            bool onCoverNow = AiCore.IsOnCoverFast(h);
                            float forceCrouchSupp = onCoverNow ? 52f : 48f;
                            bool canCheckCrouchLof = curSupp >= forceCrouchSupp || now >= h.Stance.NextStandCrouchLofCheckTime;
                            if (canCheckCrouchLof)
                            {
                                h.Stance.NextStandCrouchLofCheckTime = now + 0.25f;
                                if (curSupp >= forceCrouchSupp || HasClearLineOfFireFromCrouch(soldier, __0, dist, rotateTargetIsVeh))
                                {
                                    bool canGoProne = now >= h.Stance.NoProneUntil &&
                                                      !onCoverNow &&
                                                      !soldier.IsTowardWall();

                                    bool checkRotProne = canGoProne &&
                                                         (curSupp >= 26f ||
                                                          now < h.Vision.UnderFireUntil ||
                                                          (h.Emergent.HasDecision && h.Emergent.CurrentDecision.TotalHarm >= 0.30f) ||
                                                          (isGunner && !onCoverNow && dist >= 28f));

                                    SoldierPose fightPose = SoldierPose.Crouch;
                                    if (checkRotProne &&
                                        HasClearLineOfFireFromProne(soldier, __0, dist, rotateTargetIsVeh) &&
                                        (curSupp >= 62f ||
                                         (isGunner && !onCoverNow && dist >= 28f) ||
                                         ShouldBotChooseOrStayProneForSafety(__instance, soldier, h, false, true, true, dist, curSupp, false, false, now)))
                                    {
                                        fightPose = SoldierPose.Prone;
                                    }

                                    SetBotPose(__instance, soldier, fightPose);

                                    if (now >= h.Stance.NextStanceDropAllowed)
                                    {
                                        if (dist > 28.0f && now >= h.Vision.UnderFireUntil)
                                            h.Stance.StanceDropHoldFireUntil = now + 0.30f;
                                        h.Stance.NextStanceDropAllowed = now + 3.5f;
                                        SelfPreservationDrops++;
                                    }
                                }
                                else
                                {
                                    __instance.actualPose = SoldierPose.Idle;
                                }
                            }
                            else
                            {
                                __instance.actualPose = SoldierPose.Idle;
                            }
                        }

                        if (now < h.Stance.StanceDropHoldFireUntil)
                        {
                            blockFire = true;
                        }
                    }

                    if (VisionConfig.EnableWallShootingPrevention.Value && !onVehicle)
                    {
                        if (h.Stance.DesiredLean != Soldier.LeanDirection.NotLeaning)
                        {
                            if (!isMoving &&
                                now < h.Stance.LeanHoldUntil &&
                                soldier.m_pose != SoldierPose.Prone &&
                                !AiCore.UsingBipodFast(soldier) &&
                                !AiCore.IsReloadingFast(soldier))
                            {
                                soldier.LeanState = h.Stance.DesiredLean;
                                if (AiCore.Abs(soldier.LeanAngle) < 0.45f)
                                {
                                    blockFire = true;
                                }
                            }
                            else
                            {
                                h.Stance.DesiredLean = Soldier.LeanDirection.NotLeaning;
                                h.Stance.LeanHoldUntil = 0f;
                                soldier.LeanState = Soldier.LeanDirection.NotLeaning;
                            }
                        }

                        if (now >= h.Stance.NextWallCheckTime)
                        {
                            float angleToTarget = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in rawTargetPos, in myPos));
                            if (angleToTarget <= 35f)
                            {
                                h.Stance.NextWallCheckTime = now + 0.15f;
                                bool targetIsVehicle = visIsWheeledOrTank;
                                bool blockedAtRaw = IsMuzzleBlockedByWall(soldier, rawTargetPos, dist, targetIsVehicle);

                                // If the immediate muzzle is clear, still lift aim to exposed head/shoulders when the
                                // enemy's torso is behind a wall downrange (CanSee sees SpotPosition head-to-head!).
                                if (!blockedAtRaw &&
                                    !hasVehicleCustomTarget &&
                                    curVisPtr != IntPtr.Zero &&
                                    !visIsWheeledOrTank &&
                                    !visIsAir)
                                {
                                    bool torsoOccluded = false;
                                    if (dist > 3.5f)
                                    {
                                        Vector3 shOrigin = AiCore.Vec3(myPos.x, myPos.y + AiCore.GetBarrelHeightForPose(soldier.m_pose), myPos.z);
                                        float curLeanAngle = soldier.LeanAngle;
                                        if (AiCore.Abs(curLeanAngle) > 0.15f)
                                        {
                                            Vector3 rightV = AiCore.FastGetRight(h.Tr);
                                            shOrigin = AiCore.VecAddScaled(in shOrigin, in rightV, curLeanAngle * 0.40f);
                                        }
                                        Vector3 toRaw = AiCore.VecSub(in rawTargetPos, in shOrigin);
                                        float rawLen = AiCore.VecMag(in toRaw);
                                        if (rawLen > 1.2f &&
                                            AiCore.RaycastEnvironment(shOrigin, AiCore.VecScale(in toRaw, 1f / rawLen), rawLen - 0.35f, h.RootTr, out _))
                                        {
                                            torsoOccluded = true;
                                        }
                                    }

                                    if (torsoOccluded &&
                                        TryResolveExposedOverWallAim(soldier, GetVisTarget(), rawTargetPos, dist, out Vector3 farExposed))
                                    {
                                        __0 = farExposed;
                                        hasCustomTarget = true;
                                        customTargetPos = __0;
                                        RecordExposedOverWallAim(soldier, h, in farExposed, in rawTargetPos, dist, now);
                                    }
                                    else if (!torsoOccluded)
                                    {
                                        __0 = rawTargetPos;
                                        hasCustomTarget = false;
                                        customTargetPos = rawTargetPos;
                                        h.Stance.ExposedAimUntil = 0f;
                                        h.Stance.ExposedAimYOffset = 0f;
                                    }
                                }

                                if (blockedAtRaw &&
                                    curVisPtr != IntPtr.Zero &&
                                    !visIsWheeledOrTank &&
                                    !visIsAir &&
                                    TryResolveExposedOverWallAim(soldier, GetVisTarget(), rawTargetPos, dist, out Vector3 nearExposed))
                                {
                                    __0 = nearExposed;
                                    hasCustomTarget = true;
                                    customTargetPos = __0;
                                    RecordExposedOverWallAim(soldier, h, in nearExposed, in rawTargetPos, dist, now);
                                    blockedAtRaw = false;
                                }

                                if (blockedAtRaw)
                                {
                                    h.Stance.WallBlockedUntil = now + 0.28f;
                                    WallsBlocked++;

                                    bool canPeekNow = now >= h.Stance.NextPeekAllowedTime &&
                                                      now >= h.Stance.PoseLockUntil;
                                    GetEffectivePeekParameters(soldier, vet01, out float maxPeekSupp, out _, out _);
                                    // Only stand up / sidestep to peek when engaging an actual visible target (never during blind suppressive fire)
                                    if (!isMoving &&
                                        curVisPtr != IntPtr.Zero &&
                                        canPeekNow &&
                                        ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover) &&
                                        AiCore.GetSuppressionFast(soldier) < maxPeekSupp &&
                                        !AiCore.IsReloadingWithoutBoltFast(soldier) &&
                                        !AiCore.IsInBodyAnimationFast(soldier, now) &&
                                        !AiCore.UsingBipodFast(soldier) &&
                                        angleToTarget <= 35f)
                                    {
                                        Vector3 upperPeekPos = GetOverWallPeekTarget(GetVisTarget(), rawTargetPos);
                                        bool hasUpperPeek = AiCore.VecDistSq(in upperPeekPos, in rawTargetPos) > 1e-6f;
                                        bool crouchClear = HasClearLineOfFireFromCrouch(soldier, rawTargetPos, dist, targetIsVehicle) ||
                                                           (hasUpperPeek && HasClearLineOfFireFromCrouch(soldier, upperPeekPos, dist, targetIsVehicle));
                                        bool standClear = HasClearLineOfFireFromStanding(soldier, rawTargetPos, dist, targetIsVehicle) ||
                                                          (hasUpperPeek && HasClearLineOfFireFromStanding(soldier, upperPeekPos, dist, targetIsVehicle));
                                        bool isStaffingStaticGun = IsActivelyHeadingToEmplacement(soldier, now);
                                        // Allow short lateral jamb/embrasure sidestep even when snapped to cover once both crouch & standing shots are blocked!
                                        bool canSidestep = !AiCore.IsChargingFast(h, now) && !isOnBridge && !isStaffingStaticGun;
                                        float peekDur = GetJitteredPeekDuration(ptr, 4.1f);

                                        if (soldier.m_pose != SoldierPose.Prone &&
                                            h.Stance.DesiredLean == Soldier.LeanDirection.NotLeaning &&
                                            (TryFindCornerLeanDirection(soldier, rawTargetPos, dist, out Soldier.LeanDirection cornerLean, targetIsVehicle) ||
                                             (hasUpperPeek && TryFindCornerLeanDirection(soldier, upperPeekPos, dist, out cornerLean, targetIsVehicle))))
                                        {
                                            h.Stance.DesiredLean = cornerLean;
                                            h.Stance.LeanHoldUntil = now + peekDur;
                                            h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                            soldier.LeanState = cornerLean;
                                            AutoPeeksTriggered++;
                                        }
                                        else if (soldier.m_pose == SoldierPose.Prone)
                                        {
                                            if (crouchClear)
                                            {
                                                SetBotPose(__instance, soldier, SoldierPose.Crouch, true);
                                                h.Stance.NoProneUntil = now + 10.0f;
                                                h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                                h.Stance.PeekRestoreTime = now + 5.0f;
                                                h.Stance.NextStanceDropAllowed = now + 5.0f;
                                                AutoPeeksTriggered++;
                                            }
                                            else if (standClear)
                                            {
                                                SetBotPose(__instance, soldier, SoldierPose.Idle, true);
                                                h.Stance.NoProneUntil = now + 10.0f;
                                                h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                                h.Stance.PeekRestoreTime = now + peekDur;
                                                h.Stance.NextStanceDropAllowed = now + peekDur;
                                                if (isGunner && AiCore.IsUnityAlive(bipod))
                                                {
                                                    h.Stance.BipodStandUntil = now + 4.5f;
                                                    soldier.StartCoroutine(soldier.RetryBipodDeployAfterStanding());
                                                }
                                                AutoPeeksTriggered++;
                                            }
                                            else if (canSidestep)
                                            {
                                                TrySidestepWallObstruction(__instance, soldier, rawTargetPos, dist, upperPeekPos, targetIsVehicle);
                                            }
                                        }
                                        else if (soldier.m_pose == SoldierPose.Crouch)
                                        {
                                            if (standClear)
                                            {
                                                SetBotPose(__instance, soldier, SoldierPose.Idle, true);
                                                h.Stance.NoProneUntil = now + 10.0f;
                                                h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                                h.Stance.PeekRestoreTime = now + peekDur;
                                                h.Stance.NextStanceDropAllowed = now + peekDur;
                                                if (isGunner && AiCore.IsUnityAlive(bipod))
                                                {
                                                    h.Stance.BipodStandUntil = now + 4.5f;
                                                    soldier.StartCoroutine(soldier.RetryBipodDeployAfterStanding());
                                                }
                                                AutoPeeksTriggered++;
                                            }
                                            else if (canSidestep)
                                            {
                                                TrySidestepWallObstruction(__instance, soldier, rawTargetPos, dist, upperPeekPos, targetIsVehicle);
                                            }
                                        }
                                        else if (soldier.m_pose == SoldierPose.Idle && canSidestep)
                                        {
                                            TrySidestepWallObstruction(__instance, soldier, rawTargetPos, dist, upperPeekPos, targetIsVehicle);
                                        }
                                    }
                                }
                                else if (curVisPtr != IntPtr.Zero &&
                                         IsTargetFullyOccludedBySolidWall(soldier, GetVisTarget(), __0, dist))
                                {
                                    h.Stance.WallBlockedUntil = now + 0.22f;
                                    WallsBlocked++;
                                }
                                else
                                {
                                    h.Stance.WallBlockedUntil = 0f;
                                }
                            }
                        }

                        if (now < h.Stance.WallBlockedUntil)
                        {
                            blockFire = true;
                            wallBlocked = true;
                        }
                    }

                    if (VisionConfig.EnableFriendlyFireAvoidance.Value)
                    {
                        bool wasFFBlocked = now < h.Combat.FFBlockedUntil;
                        if (now >= h.Combat.NextFFCheckTime)
                        {
                            bool lineHitFriendly = IsFriendlyInLineOfFire(soldier, __0, dist, vet01, out _, out Soldier blockingFriend);
                            bool shootingDisguisedPlayer = lineHitFriendly &&
                                                           AiCore.HasAnyDisguisedHuman &&
                                                           AiCore.IsUnityAlive(blockingFriend) &&
                                                           blockingFriend.Pointer == curVisPtr &&
                                                           AiCore.IsNonSquadSameFactionAttackingDisguisedHuman(soldier, blockingFriend);
                            bool effectiveBlock = lineHitFriendly && !shootingDisguisedPlayer;
                            EvaluateFriendlyFireBlockRecovery(
                                wasFFBlocked,
                                effectiveBlock,
                                now,
                                h.Combat.FFBlockedUntil,
                                out _,
                                out float nextCheckTime,
                                out float nextBlockedUntil,
                                out bool laneJustCleared);
                            h.Combat.NextFFCheckTime = nextCheckTime;
                            h.Combat.FFBlockedUntil = nextBlockedUntil;
                            if (effectiveBlock)
                            {
                                FriendlyFirePrevented++;
                                if (AiCore.IsUnityAlive(blockingFriend))
                                {
                                    TryNudgeFriendlyOutOfFireCone(soldier, blockingFriend, __0);
                                }
                            }
                            else if (laneJustCleared &&
                                     __instance.nextAvailableShotFires > now + 0.06f &&
                                     now >= h.Combat.ThrowFireHoldUntil)
                            {
                                __instance.nextAvailableShotFires = now + 0.04f;
                            }
                        }

                        if (now < h.Combat.FFBlockedUntil)
                        {
                            blockFire = true;
                        }
                    }

                    if (!isMoving)
                    {
                        TryApplyAntiStackSpacingStep(__instance, soldier, h, myPos, isOnBridge, now, 2.5f);
                    }

                    bool clampDistForEmplacementShoot =
                        !inPointBlankMelee &&
                        !blockFire &&
                        dist < 1.62f &&
                        TryResolvePointBlankTargetSoldier(__instance, out _, out bool isExposedEmpGunner) &&
                        isExposedEmpGunner;

                    h.Combat.RotateFireFrame = new RotateAndFireFrameState
                    {
                        Frame = curFrame,
                        BlockFire = blockFire,
                        WallBlocked = wallBlocked,
                        InPointBlankMelee = inPointBlankMelee,
                        IsMoving = isMoving,
                        IsPeeking = isPeeking,
                        HasCustomTarget = hasCustomTarget,
                        ClampDistForEmplacementShoot = clampDistForEmplacementShoot,
                        CustomTargetPos = customTargetPos
                    };

                    __state.Dist = dist;
                    __state.AimAngleDeg = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in __0, in myPos));
                    __state.BlockFire = blockFire;
                    __state.WallBlocked = wallBlocked;
                    __state.InPointBlankMelee = inPointBlankMelee;
                    __state.TargetPtr = curVisPtr;

                    if (blockFire)
                    {
                        __instance.shotFiresEnd = 0f;
                        soldier.SetGunTriggerPressed(false);

                        if (wallBlocked && !isPeeking && dist > 6.0f)
                        {
                            soldier.pointGunEndTime = AiCore.Min(soldier.pointGunEndTime, now);
                        }

                        if (!inPointBlankMelee && !isMoving)
                        {
                            Vector3 toTarget = AiCore.VecSub(in __0, in myPos);
                            if (AiCore.HorizontalAngleToDirection(soldier, toTarget) > 8.0f)
                            {
                                AiCore.RotateBodyWithoutRaisingGun(soldier, toTarget, __1);
                            }
                        }
                        return false;
                    }

                    // Prevent vanilla SoldierAI.RotateAndFireToward (< 1.6m hardcoded melee trigger at 0x18055FA61)
                    // from aborting firearm fire into a whiffing 0.7m melee swing against a seated static-emplacement gunner!
                    if (clampDistForEmplacementShoot && __instance.distFromTarget < 1.62f)
                    {
                        __instance.distFromTarget = 1.65f;
                    }

                    if (soldier.isTowardWallTps)
                    {
                        soldier.isTowardWallTps = false;
                    }

                    if (!inPointBlankMelee)
                    {
                        TryRefreshLiveAimingEnemy(__instance, soldier, curVisPtr, myPos, __0, dist, now);
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(SoldierAI __instance, RotateAndFirePatchState __state)
            {
                try
                {
                    AiCore.SoldierFastHandles h = __state.Handles;
                    if (h != null &&
                        !__state.BlockFire &&
                        !__state.InPointBlankMelee &&
                        !ReferenceEquals(__instance, null) &&
                        __instance.shotFiresEnd > __state.PrevShotFiresEnd + 0.05f &&
                        AiCore.IsUnityAlive(h.Ref) &&
                        __state.TargetPtr != IntPtr.Zero)
                    {
                        float now = AiCore.FastTime;
                        if (__state.TargetPtr != h.Combat.LastSemiAutoTargetPtr ||
                            (now - h.Combat.LastSemiAutoShotTime) > 1.8f)
                        {
                            h.Combat.SemiAutoFollowUpCount = 0;
                        }

                        GenericGun gun = h.Ref.GetHeldGun();
                        if (AiCore.IsUnityAlive(gun) &&
                            ShouldAllowSemiAutoFollowUpShot(
                                gun.automaticFire,
                                gun.isManualBoltOperated,
                                gun.IsPistol(),
                                gun.IsAtWeapon(),
                                __state.TargetPtr == h.Combat.LastSemiAutoTargetPtr || h.Combat.SemiAutoFollowUpCount == 0,
                                false,
                                __state.WallBlocked,
                                __state.AimAngleDeg,
                                AiCore.GetSuppressionFast(h.Ref),
                                __state.Dist,
                                h.Combat.SemiAutoFollowUpCount,
                                out float followUpDelay))
                        {
                            __instance.shotFiresEnd = AiCore.Min(__instance.shotFiresEnd, now + 0.10f);
                            __instance.nextAvailableShotFires = AiCore.Min(__instance.nextAvailableShotFires, now + followUpDelay);
                            h.Combat.SemiAutoFollowUpCount = 1;
                        }
                        else if (h.Combat.SemiAutoFollowUpCount == 1)
                        {
                            h.Combat.SemiAutoFollowUpCount = 2;
                        }

                        h.Combat.LastSemiAutoTargetPtr = __state.TargetPtr;
                        h.Combat.LastSemiAutoShotTime = now;
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.RotateAndFire, __state.ProfStamp);
                }
            }
        }

        // =====================================================================
        // GOAP Cover Lock De-Confliction (SoldierAI.CalculateMoveOrderDestination)
        // Vanilla SquadOrdersRoutine (0x180560895 -> 0x180559CC8) bypasses UnitCanChangeCover
        // every 2.0s and overwrites soldier.CoverPosition(...) whenever a GOAP Flanker,
        // Scavenger, Wall-Side Repositioner, or Tank-Cover seeker steps outside the 15m
        // moveOrderRadius! Preserve their assigned GOAP destination while locked.
        // =====================================================================
        internal static bool ShouldPreserveFlankWaypointDestination(
            bool isAttackFromSideOrder,
            bool hasWaypointDest,
            bool waypointCoverReached,
            float distToWaypointMeters,
            bool isExpired)
        {
            return isAttackFromSideOrder &&
                   hasWaypointDest &&
                   !waypointCoverReached &&
                   !isExpired &&
                   distToWaypointMeters > 9.0f;
        }

        private static readonly List<MissionObjective> _reusableMoveOrderObjectives = new List<MissionObjective>(8);

        internal static bool TryResolveNextAttackObjectivePos(string faction, Vector3 fromPos, out Vector3 objPos)
        {
            objPos = Vector3.zero;
            if (string.IsNullOrEmpty(faction))
                return false;
            try
            {
                BattleManager bm = BattleManager.instance;
                BattlePhase phase = (bm != null && bm.phases != null && bm.currentPhaseNum >= 0 && bm.currentPhaseNum < bm.phases.Length)
                    ? bm.phases[bm.currentPhaseNum]
                    : null;
                if (phase == null)
                    return false;

                BattleData bd = bm.battleData;
                _reusableMoveOrderObjectives.Clear();
                AiCore.CollectActiveMissionObjectives(phase, _reusableMoveOrderObjectives);
                float bestSq = float.MaxValue;
                bool found = false;
                for (int i = 0; i < _reusableMoveOrderObjectives.Count; i++)
                {
                    MissionObjective obj = _reusableMoveOrderObjectives[i];
                    if (obj == null || obj.transform == null)
                        continue;
                    if (!AiCore.ClassifyMissionObjectiveForFaction(obj, faction, bd, out bool isHeld, out bool canAttract, out _))
                        continue;
                    if (!canAttract || isHeld)
                        continue;

                    Vector3 pos = obj.transform.position;
                    float dSq = (pos - fromPos).sqrMagnitude;
                    if (dSq < bestSq)
                    {
                        bestSq = dSq;
                        objPos = pos;
                        found = true;
                    }
                }
                _reusableMoveOrderObjectives.Clear();
                return found;
            }
            catch { }
            return false;
        }

        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.CalculateMoveOrderDestination))]
        public static class SoldierAI_CalculateMoveOrderDestination_Patch
        {
            public static bool Prefix(SoldierAI __instance, ref Vector3 __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null)
                        return true;

                    Soldier soldier = __instance.character;
                    if (!AiCore.IsLocallyOwnedBot(soldier) ||
                        soldier.IsOnVehicle())
                    {
                        return true;
                    }

                    AiCore.SoldierFastHandles covH = AiCore.GetOrCreateSoldierHandles(soldier);
                    IntPtr ptr = soldier.Pointer;
                    float now = Time.time;

                    if (soldier.IsCharging() &&
                        (covH == null || now >= covH.Stance.LocalCoverProtectedUntil))
                    {
                        return true;
                    }

                    // Preserve active raw-position GOAP/retreat/casualty-drag/scavenge/radio/lone-wolf move overrides
                    // even when soldier.targetDestination is null or still points at stale forward cover!
                    if (TryGetProtectedBotMoveOverride(ptr, now, out Vector3 moveOverride))
                    {
                        __result = moveOverride;
                        return false;
                    }

                    bool hasTargetDest = soldier.HasDestinationAssigned && AiCore.GetRawTargetDestinationPtr(soldier) != IntPtr.Zero;

                    Squad wpSq = covH != null ? AiCore.GetCachedSquad(covH, now) : soldier.joinedSquad;
                    if (wpSq != null && wpSq.order == Order.attackFromSide)
                    {
                        DestinationWaypoint wp = hasTargetDest && soldier.targetDestination != null
                            ? soldier.targetDestination.TryCast<DestinationWaypoint>()
                            : null;
                        Transform myTr = (covH != null && covH.Tr != null) ? covH.Tr : soldier.transform;
                        Vector3 myPos = myTr != null ? myTr.position : Vector3.zero;
                        if (wp != null && myTr != null)
                        {
                            Vector3 wpPos = wp.GetCoverPosition();
                            float wpDist = Vector3.Distance(myPos, wpPos);
                            bool wpExpired = wp.expireTime > 0f && now >= wp.expireTime;
                            if (ShouldPreserveFlankWaypointDestination(true, true, wp.coverReached, wpDist, wpExpired))
                            {
                                __result = wpPos;
                                return false;
                            }

                            if (_squadBlackboards.TryGetValue(wpSq.Pointer, out SquadBlackboard wpBb))
                            {
                                wpBb.PlayerFlankWaypointReached = true;
                                _squadBlackboards[wpSq.Pointer] = wpBb;
                            }
                            soldier.CoverPosition(null);
                            AiCore.InvalidateTargetDestinationCache(soldier);
                            hasTargetDest = false;
                            if (wp.nextCover != null && !ReferenceEquals(wp.nextCover, wp))
                            {
                                soldier.CoverPosition(wp.nextCover);
                                __result = wp.nextCover.GetCoverPosition();
                                return false;
                            }
                        }

                        if (!hasTargetDest && myTr != null)
                        {
                            bool moveOrderClose = wpSq.moveOrderPosition.sqrMagnitude > 0.1f &&
                                                  (myPos - wpSq.moveOrderPosition).sqrMagnitude <= 10.0f * 10.0f;
                            if (moveOrderClose || (_squadBlackboards.TryGetValue(wpSq.Pointer, out SquadBlackboard bReached) && bReached.PlayerFlankWaypointReached))
                            {
                                if (TryResolveNextAttackObjectivePos(soldier.faction, myPos, out Vector3 nextAttackPos))
                                {
                                    __result = nextAttackPos;
                                    return false;
                                }
                                if (wpSq.currentTask != null)
                                {
                                    Vector3 tDest = wpSq.currentTask.GetTaskDestination();
                                    if (tDest.sqrMagnitude > 0.01f && (tDest - myPos).sqrMagnitude > 14.0f * 14.0f)
                                    {
                                        __result = tDest;
                                        return false;
                                    }
                                }
                            }
                        }
                    }

                    // Pin AI Squad Leaders in Order.follow to their squad's active task destination instead of
                    // vanilla Soldier.GetBestMissionObjective(), so Squad Leaders never leave their squad behind.
                    if (soldier.IsSquadLeader() && !hasTargetDest)
                    {
                        Squad sq = covH != null ? AiCore.GetCachedSquad(covH, now) : soldier.joinedSquad;
                        if (sq != null && sq.order == Order.follow && sq.currentTask != null)
                        {
                            Vector3 taskDest = sq.currentTask.GetTaskDestination();
                            if (taskDest.sqrMagnitude > 0.01f)
                            {
                                __result = taskDest;
                                return false;
                            }
                        }
                    }

                    // Release bots from vanilla's 15m FollowLeader leash if their human Squad Leader is AFK (>= 25s
                    // with zero movement/rotation/animation), snapping back immediately when the player moves.
                    if (!soldier.IsSquadLeader() && !hasTargetDest)
                    {
                        Squad botSq = covH != null ? AiCore.GetCachedSquad(covH, now) : soldier.joinedSquad;
                        if (botSq != null &&
                            botSq.order == Order.follow &&
                            botSq.Leader != null &&
                            botSq.Leader.IsAlive &&
                            AiCore.IsAnyHumanPlayerSoldier(botSq.Leader) &&
                            AiCore.IsHumanSoldierAfk(botSq.Leader, now, 25.0f))
                        {
                            if (botSq.currentTask != null)
                            {
                                Vector3 taskDest = botSq.currentTask.GetTaskDestination();
                                if (taskDest.sqrMagnitude > 0.01f)
                                {
                                    __result = taskDest;
                                    return false;
                                }
                            }
                            Transform botTr = (covH != null && covH.Tr != null) ? covH.Tr : soldier.transform;
                            if (botTr != null &&
                                AiCore.TryFindFallbackObjectiveOrFriendlyPos(soldier.faction, botTr.position, out Vector3 fallbackPos))
                            {
                                __result = fallbackPos;
                                return false;
                            }
                        }
                    }

                    if (!hasTargetDest)
                    {
                        return true;
                    }

                    bool settledCoverLocked = false;
                    if (covH != null && soldier.IsOnCover())
                    {
                        bool intactCover = AiCore.ResolveTargetDestination(covH) == AiCore.CachedDestKind.CombatCover &&
                                           AiCore.IsCombatCoverIntact(covH.CachedCover);
                        float attackerMinDwell = ComputeAttackerCoverMinDwell(
                            now < covH.Vision.UnderFireUntil || (covH.Stance.LastCoverEngageTime > 0f && now - covH.Stance.LastCoverEngageTime <= 4.0f),
                            GetCoverDisciplineHoldScale());
                        bool inAttackerMinDwell = intactCover &&
                                                  covH.Stance.CoverArrivedTime > 0f &&
                                                  (now - covH.Stance.CoverArrivedTime) < attackerMinDwell &&
                                                  !HasLocalDirectionalCoverBreakThreat(soldier, covH, now);
                        if (inAttackerMinDwell)
                        {
                            settledCoverLocked = true;
                        }
                        else if (now < covH.Stance.CoverSettledUntil)
                        {
                            Squad lockSq = AiCore.GetCachedSquad(covH, now);
                            bool engagedRecently = covH.Stance.LastCoverEngageTime > 0f && (now - covH.Stance.LastCoverEngageTime) <= 6.0f;
                            settledCoverLocked = engagedRecently ||
                                                 lockSq == null ||
                                                 covH.Tr == null ||
                                                 lockSq.IsInsideMoveOrderArea(covH.Tr.position) ||
                                                 (intactCover && !HasLocalDirectionalCoverBreakThreat(soldier, covH, now));
                        }
                    }

                    bool protectedCover =
                        (VisionConfig.EnableEmergentDecisionEngine.Value && HasActiveGoapCoverLock(ptr, now)) ||
                        (covH != null && now < covH.Stance.LocalCoverProtectedUntil) ||
                        settledCoverLocked ||
                        IsActivelyHeadingToEmplacement(soldier, now);

                    if (protectedCover)
                    {
                        AiDestination cachedDest = (covH != null && AiCore.ResolveTargetDestination(covH) != AiCore.CachedDestKind.None)
                            ? covH.CachedDest
                            : soldier.targetDestination;
                        if (!ReferenceEquals(cachedDest, null) && cachedDest != null)
                        {
                            __result = cachedDest.GetCoverPosition();
                            return false;
                        }
                    }
                }
                catch { }
                return true;
            }
        }

        // =====================================================================
        // PATCH 10 & 11: Cover Reservation Lifecycle, Smart Wall-Side Cover & Squad
        // =====================================================================
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.CoverPosition))]
        public static class Soldier_CoverPosition_Patch
        {
            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null) || __instance.Pointer == IntPtr.Zero)
                        return;

                    AiCore.SyncCoverReservationForSoldier(__instance);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("CoverPos", ex);
                }
            }
        }

        [HarmonyPatch(typeof(CombatCover), nameof(CombatCover.IsCoverAvailable))]
        [NativeDetourTarget(typeof(CombatCover), nameof(CombatCover.IsCoverAvailable), typeof(Vector3), typeof(string))]
        public static class CombatCover_IsCoverAvailable_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte NativeIsCoverAvailableDelegate(IntPtr selfPtr, in Vector3 shootDirection, IntPtr factionStrPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeIsCoverAvailableDelegate _nativeDetourDelegate;
            private static NativeIsCoverAvailableDelegate _origIsCoverAvailable;
            private static int _coverExposureProbeFrame = -1;
            private static int _coverExposureUncachedProbesThisFrame;

            internal static bool InstallNativeDetour()
            {
                if (_nativeDetour != null && _origIsCoverAvailable != null)
                    return true;
                try
                {
                    // Windows x64 ABI passes 12-byte Vector3 by reference (`in Vector3` in rdx).
                    if (!OperatingSystem.IsWindows() || IntPtr.Size != 8)
                        return false;

                    RuntimeHelpers.RunClassConstructor(typeof(CombatCover).TypeHandle);
                    FieldInfo fi = typeof(CombatCover).GetField(
                        "NativeMethodInfoPtr_IsCoverAvailable_Public_Virtual_Final_New_Boolean_Vector3_String_0",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    IntPtr methodInfoPtr = fi != null ? (IntPtr)fi.GetValue(null) : IntPtr.Zero;
                    if (methodInfoPtr == IntPtr.Zero)
                    {
                        IntPtr cls = Il2CppClassPointerStore<CombatCover>.NativeClassPtr;
                        if (cls != IntPtr.Zero)
                            methodInfoPtr = IL2CPP.GetIl2CppMethod(cls, false, "IsCoverAvailable", "System.Boolean", "UnityEngine.Vector3", "System.String");
                    }
                    if (methodInfoPtr == IntPtr.Zero)
                        return false;
                    IntPtr fnPtr = Marshal.ReadIntPtr(methodInfoPtr);
                    if (!AiCore.IsNativeDetourSafeToInstall(fnPtr))
                        return false;

                    _nativeDetourDelegate = NativeIsCoverAvailableDetour;
                    _nativeDetour = INativeDetour.CreateAndApply(fnPtr, _nativeDetourDelegate, out _origIsCoverAvailable);
                    return _nativeDetour != null && _origIsCoverAvailable != null;
                }
                catch
                {
                    return false;
                }
            }

            private static byte NativeIsCoverAvailableDetour(
                IntPtr selfPtr,
                in Vector3 shootDirection,
                IntPtr factionStrPtr,
                IntPtr methodInfo)
            {
                byte orig = _origIsCoverAvailable != null
                    ? _origIsCoverAvailable(selfPtr, in shootDirection, factionStrPtr, methodInfo)
                    : (byte)0;
                if (orig == 0 || !VisionConfig.EnableMod.Value || selfPtr == IntPtr.Zero)
                    return orig;

                return EvaluateIsCoverAvailablePostfix(selfPtr, null, in shootDirection, factionStrPtr, null)
                    ? (byte)1
                    : (byte)0;
            }

            public static void Postfix(CombatCover __instance, Vector3 __0, string __1, ref bool __result)
            {
                if (!__result || !VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                    return;

                IntPtr covPtr = __instance.Pointer;
                if (covPtr == IntPtr.Zero)
                    return;

                __result = EvaluateIsCoverAvailablePostfix(covPtr, __instance, in __0, IntPtr.Zero, __1);
            }

            private static bool EvaluateIsCoverAvailablePostfix(
                IntPtr covPtr,
                CombatCover covOrNull,
                in Vector3 shootDirection,
                IntPtr factionStrPtr,
                string factionOrNull)
            {
                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (!AiCore.IsUnityNativePtrAlive(covPtr))
                        return true;

                    CombatCover cov = covOrNull ?? Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<CombatCover>(covPtr);
                    if (!AiCore.IsUnityAlive(cov))
                        return true;

                    if (!AiCore.IsCombatCoverIntact(cov))
                        return false;

                    float nowAvail = AiCore.FastTime;
                    IntPtr querySoldierPtr = AiCore.ActiveCoverQuerySoldierPtr;
                    if (AiCore.IsCombatCoverReservedByOther(covPtr, querySoldierPtr, nowAvail))
                    {
                        AiCore.CoverReservationsBlockedCount++;
                        return false;
                    }

                    string resolvedFaction = factionOrNull;
                    bool resolvedFactionChecked = factionOrNull != null;
                    StaticCoverMeta cachedMeta = default;
                    bool hasCovMeta = false;
                    bool isVehCov = false;

                    if (AiCore.ActiveCoverReservationCount > 0 || AiCore.WorldSoldierCount > 0)
                    {
                        if (!resolvedFactionChecked)
                        {
                            resolvedFactionChecked = true;
                            if (!AiCore.IsIl2CppStringNullOrEmptyFast(factionStrPtr))
                                AiCore.TryGetIl2CppStringCached(factionStrPtr, out resolvedFaction);
                        }
                        if (!string.IsNullOrEmpty(resolvedFaction))
                        {
                            isVehCov = cov.IsVehicle();
                            cachedMeta = GetOrCacheStaticCoverMeta(cov, covPtr, cacheIfStatic: !isVehCov);
                            hasCovMeta = true;

                            if (AiCore.IsCoverPositionBlockedForIsAvailable(covPtr, cachedMeta.Pos, resolvedFaction, querySoldierPtr, nowAvail))
                            {
                                AiCore.CoverReservationsBlockedCount++;
                                return false;
                            }
                        }
                    }

                    bool wallSideEnabled = VisionConfig.EnableSmartWallSideCover.Value;
                    bool ffEnabled = VisionConfig.EnableFriendlyFireAvoidance.Value;
                    bool vehRowEnabled = ModCompat.IsEnabled(VisionConfig.EnableFriendlyVehicleRightOfWay, CompatYieldFlags.FriendlyVehicleRightOfWay);
                    if (!wallSideEnabled && !ffEnabled && !vehRowEnabled)
                        return true;

                    Vector3 threatDir = AiCore.Vec3(shootDirection.x, 0f, shootDirection.z);
                    float tdSq = AiCore.VecSqrMag(in threatDir);
                    if (tdSq < 0.001f)
                        return true;

                    threatDir = AiCore.VecScale(in threatDir, 1f / AiCore.Sqrt(tdSq));

                    // Zero-raycast reject if this cover spot sits directly inside a friendly human aim lane OR moving friendly vehicle danger corridor
                    if (ffEnabled || vehRowEnabled)
                    {
                        if (ffEnabled)
                        {
                            AiCore.EnsurePlayerAimLanesUpdated();
                            if (AiCore.ActivePlayerAimLaneCount > 0)
                            {
                                if (!hasCovMeta)
                                {
                                    isVehCov = cov.IsVehicle();
                                    cachedMeta = GetOrCacheStaticCoverMeta(cov, covPtr, cacheIfStatic: !isVehCov);
                                    hasCovMeta = true;
                                }

                                if (AiCore.IsCoverInPlayerAimLane(cachedMeta.Pos, threatDir))
                                    return false;
                            }
                        }

                        if (vehRowEnabled && (factionOrNull != null ? factionOrNull.Length > 0 : !AiCore.IsIl2CppStringNullOrEmptyFast(factionStrPtr)))
                        {
                            AiCore.EnsureVehicleDangerCorridorsUpdated(nowAvail);
                            if (AiCore.ActiveVehicleDangerCorridorCount > 0)
                            {
                                if (!resolvedFactionChecked)
                                {
                                    resolvedFactionChecked = true;
                                    AiCore.TryGetIl2CppStringCached(factionStrPtr, out resolvedFaction);
                                }
                                if (!string.IsNullOrEmpty(resolvedFaction))
                                {
                                    if (!hasCovMeta)
                                    {
                                        isVehCov = cov.IsVehicle();
                                        cachedMeta = GetOrCacheStaticCoverMeta(cov, covPtr, cacheIfStatic: !isVehCov);
                                        hasCovMeta = true;
                                    }

                                    if (AiCore.IsPointInFriendlyVehicleDangerCorridor(cachedMeta.Pos, resolvedFaction, 0.45f))
                                        return false;
                                }
                            }
                        }
                    }

                    if (!wallSideEnabled)
                        return true;

                    if (!hasCovMeta)
                    {
                        isVehCov = cov.IsVehicle();
                        cachedMeta = GetOrCacheStaticCoverMeta(cov, covPtr, cacheIfStatic: !isVehCov);
                    }

                    if (cachedMeta.LookWideness < 175f)
                    {
                        if (AiCore.VecSqrMag(in cachedMeta.FwdFlat) > 0.001f && AiCore.VecAngle(in cachedMeta.FwdFlat, in threatDir) > 78f)
                            return false;
                    }

                    int octant = ComputeDirectionOctant(threatDir);
                    long cacheKey = ((long)covPtr << 4) | (uint)octant;
                    float now = AiCore.FastTime;

                    bool isInvalid;
                    if (_coverExposureCache.TryGetValue(cacheKey, out CoverExposureCacheEntry cachedEntry) && now < cachedEntry.ExpireTime)
                    {
                        isInvalid = cachedEntry.IsInvalid;
                    }
                    else
                    {
                        // Cap uncached IsPositionOnExposedSideOfWall raycast sweeps to <= 16 per frame
                        // so dense urban CoverManager.GetCovers octree sweeps never spike frame time!
                        int curFrame = AiCore.FastFrameCount;
                        if (curFrame != _coverExposureProbeFrame)
                        {
                            _coverExposureProbeFrame = curFrame;
                            _coverExposureUncachedProbesThisFrame = 0;
                        }
                        if (_coverExposureUncachedProbesThisFrame >= 16)
                            return true;

                        _coverExposureUncachedProbesThisFrame++;
                        HitchProfiler.RecordUncachedCoverProbe();
                        Vector3 coverPos = cachedMeta.Pos;
                        isInvalid = IsPositionOnExposedSideOfWall(coverPos, threatDir, null, out _, out bool isFrontSheltered);
                        if (!isInvalid &&
                            !isVehCov &&
                            cachedMeta.LookWideness < 175f &&
                            (SoldierPose)cachedMeta.Pose != SoldierPose.Prone &&
                            !GetStaticCoverIsIndoorCached(covPtr, coverPos, now))
                        {
                            Vector3 barrierDir = AiCore.VecSqrMag(in cachedMeta.FwdFlat) > 0.001f ? cachedMeta.FwdFlat : threatDir;
                            if (!IsPositionShelteredByFrontCover(coverPos, barrierDir, null, 1.85f) &&
                                !isFrontSheltered)
                            {
                                isInvalid = true;
                            }
                        }
                        _coverExposureCache[cacheKey] = new CoverExposureCacheEntry
                        {
                            ExpireTime = now + 12.0f,
                            IsInvalid = isInvalid,
                            IsFrontSheltered = isFrontSheltered
                        };
                    }

                    if (isInvalid)
                        return false;

                    if (!isVehCov && _coverExposureUncachedProbesThisFrame < 6)
                    {
                        _coverExposureUncachedProbesThisFrame++;
                        Vector3 covBasePos = cachedMeta.Pos;
                        Vector3 eyePos = AiCore.Vec3(covBasePos.x, covBasePos.y + 1.15f, covBasePos.z);
                        bool fwdBlocked = AiCore.VecSqrMag(in cachedMeta.FwdFlat) < 0.01f ||
                                          AiCore.IsDirectionBlockedByEnvironment(eyePos, cachedMeta.FwdFlat, 2.2f, null);
                        bool threatBlocked = AiCore.IsDirectionBlockedByEnvironment(eyePos, threatDir, 2.2f, null);
                        if (fwdBlocked && threatBlocked)
                            return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("CoverAvail", ex);
                    return true;
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.CoverAvail, profStart);
                }
            }
        }

        internal static bool TryComputeSquadObjectiveSectorAnchor(
            Squad sq,
            SquadTask task,
            Vector3 squadRefPos,
            out Vector3 sectorAnchor,
            out float sectorRadius,
            out bool isBoxTask)
        {
            sectorAnchor = Vector3.zero;
            sectorRadius = 16.0f;
            isBoxTask = false;
            if (sq == null || sq.Pointer == IntPtr.Zero || task == null || task.Pointer == IntPtr.Zero)
                return false;

            Vector3 center = task.GetTaskDestination();
            float taskRadius = Mathf.Max(8.0f, task.GetTaskAreaRadius());
            MissionTask mt = task.TryCast<MissionTask>();
            isBoxTask = mt != null && mt.shape == ObjectiveShape.Box;
            if (!isBoxTask && taskRadius < 10.0f)
                return false;

            int hash = AiCore.GetDeterministicHash(sq.Pointer, 313);
            Vector3 fromCenter = squadRefPos - center;
            fromCenter.y = 0f;
            float distSq = fromCenter.sqrMagnitude;

            Vector3 baseDir;
            float angleDeg;
            if (distSq > (taskRadius * 0.85f) * (taskRadius * 0.85f))
            {
                baseDir = fromCenter / Mathf.Sqrt(distSq);
                int slot = (int)((uint)hash % 9u) - 4;
                angleDeg = slot * 14.0f;
            }
            else
            {
                baseDir = Vector3.forward;
                angleDeg = ((hash & 7) * 45.0f) + (((hash >> 4) & 15) * 2.0f);
            }

            float rad = angleDeg * Mathf.Deg2Rad;
            float cosA = Mathf.Cos(rad);
            float sinA = Mathf.Sin(rad);
            Vector3 dir = new Vector3(
                baseDir.x * cosA - baseDir.z * sinA,
                0f,
                baseDir.x * sinA + baseDir.z * cosA);
            if (dir.sqrMagnitude < 0.01f)
                dir = Vector3.forward;
            dir.Normalize();

            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            float primaryFrac = 0.42f + (((hash >> 4) & 3) * 0.10f);
            for (int p = 0; p < 3; p++)
            {
                float frac = p == 0 ? primaryFrac : (p == 1 ? 0.48f : 0.30f);
                Vector3 raw = center + dir * (taskRadius * frac);
                if (!task.IsInsideTaskArea(raw, 0.88f))
                    continue;

                if (!AiCore.TrySnapWalkableGroundProbe(center, raw, 16.0f, 32.0f, 0.55f, 3.0f, hasWater, waterY, out Vector3 snapped))
                    continue;

                if (!task.IsInsideTaskArea(snapped, 0.90f))
                    continue;

                sectorAnchor = snapped;
                sectorRadius = isBoxTask ? Mathf.Max(taskRadius, 18.0f) : Mathf.Clamp(taskRadius * 0.52f, 8.5f, 20.0f);
                return true;
            }

            return false;
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.SendUnitsToCovers))]
        public static class Squad_SendUnitsToCovers_Patch
        {
            public static void Prefix(Squad __instance, ref Vector3 __0, ref float __1, out long __state)
            {
                __state = HitchProfiler.Begin();
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null)
                        return;

                    if (__instance.Leader != null && !AiCore.IsLocallyOwnedBot(__instance.Leader))
                        return;

                    // Keep squad members INSIDE the actual MissionTask capture radius without dogpiling the dead center!
                    if (ModCompat.IsEnabled(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector) &&
                        __instance.currentTask != null)
                    {
                        Vector3 taskCenter = __instance.currentTask.GetTaskDestination();
                        float dTaskX = taskCenter.x - __0.x;
                        float dTaskZ = taskCenter.z - __0.z;
                        float dTaskSqXZ = dTaskX * dTaskX + dTaskZ * dTaskZ;
                        float taskRadius = Mathf.Max(10.0f, __instance.currentTask.GetTaskAreaRadius());
                        MissionTask curMt = __instance.currentTask.TryCast<MissionTask>();
                        bool isBoxTask = curMt != null && curMt.shape == ObjectiveShape.Box;

                        if (dTaskSqXZ <= 8.0f * 8.0f)
                        {
                            Vector3 refPos = (__instance.Leader != null && __instance.Leader.transform != null)
                                ? __instance.Leader.transform.position
                                : __0;
                            if (TryComputeSquadObjectiveSectorAnchor(
                                    __instance,
                                    __instance.currentTask,
                                    refPos,
                                    out Vector3 sectorPos,
                                    out float sectorRad,
                                    out isBoxTask))
                            {
                                __0 = sectorPos;
                                __1 = isBoxTask
                                    ? Mathf.Max(__1, taskRadius)
                                    : Mathf.Clamp(__1, 10.0f, sectorRad);
                            }
                            else if (!isBoxTask)
                            {
                                float maxCapSpread = Mathf.Max(8.5f, taskRadius * 0.80f);
                                if (__1 > maxCapSpread)
                                    __1 = maxCapSpread;
                            }
                        }
                        else if (!isBoxTask && dTaskSqXZ <= 22.0f * 22.0f)
                        {
                            float maxCapSpread = Mathf.Max(8.5f, taskRadius * 0.80f);
                            if (__1 > maxCapSpread)
                                __1 = maxCapSpread;
                        }
                    }

                    if (VisionConfig.EnableSmartWallSideCover.Value)
                    {
                        Vector3 threatDir = GetEffectiveThreatDirection(__instance.Leader, __instance, __0, __instance.formationDirection);
                        if (threatDir.sqrMagnitude > 0.01f)
                        {
                            __instance.formationDirection = threatDir;
                        }
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("SendCovers", ex);
                }
            }

            public static void Postfix(long __state)
            {
                HitchProfiler.End(HitchBucket.VanSendCovers, __state);
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.GetCoveredPositionInArea))]
        [NativeDetourTarget(typeof(Squad), nameof(Squad.GetCoveredPositionInArea))]
        public static class Squad_GetCoveredPositionInArea_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate IntPtr NativeGetCoveredPositionDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeGetCoveredPositionDelegate _nativeDetourDelegate;
            private static NativeGetCoveredPositionDelegate _origGetCoveredPos;

            internal static bool InstallNativeDetour()
            {
                if (_nativeDetour != null && _origGetCoveredPos != null)
                    return true;
                try
                {
                    if (!OperatingSystem.IsWindows() || IntPtr.Size != 8)
                        return false;

                    RuntimeHelpers.RunClassConstructor(typeof(Squad).TypeHandle);
                    FieldInfo fi = typeof(Squad).GetField(
                        "NativeMethodInfoPtr_GetCoveredPositionInArea_Public_AiDestination_0",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    IntPtr methodInfoPtr = fi != null ? (IntPtr)fi.GetValue(null) : IntPtr.Zero;
                    if (methodInfoPtr == IntPtr.Zero)
                    {
                        IntPtr cls = Il2CppClassPointerStore<Squad>.NativeClassPtr;
                        if (cls != IntPtr.Zero)
                            methodInfoPtr = IL2CPP.GetIl2CppMethod(cls, false, "GetCoveredPositionInArea", "AiDestination");
                    }
                    if (methodInfoPtr == IntPtr.Zero)
                        return false;
                    IntPtr fnPtr = Marshal.ReadIntPtr(methodInfoPtr);
                    if (!AiCore.IsNativeDetourSafeToInstall(fnPtr))
                        return false;

                    _nativeDetourDelegate = NativeGetCoveredPositionDetour;
                    _nativeDetour = INativeDetour.CreateAndApply(fnPtr, _nativeDetourDelegate, out _origGetCoveredPos);
                    return _nativeDetour != null && _origGetCoveredPos != null;
                }
                catch
                {
                    return false;
                }
            }

            private static IntPtr NativeGetCoveredPositionDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                if (selfPtr == IntPtr.Zero)
                    return _origGetCoveredPos != null ? _origGetCoveredPos(selfPtr, methodInfo) : IntPtr.Zero;

                Squad sq = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Squad>(selfPtr);
                if (!EvaluateGetCoveredPositionPrefix(sq, out DestinationWithoutCover fallbackDest))
                {
                    IntPtr ptr = fallbackDest != null ? fallbackDest.Pointer : IntPtr.Zero;
                    GC.KeepAlive(fallbackDest);
                    return ptr;
                }

                return _origGetCoveredPos != null ? _origGetCoveredPos(selfPtr, methodInfo) : IntPtr.Zero;
            }

            public static bool Prefix(Squad __instance, ref AiDestination __result)
            {
                if (!EvaluateGetCoveredPositionPrefix(__instance, out DestinationWithoutCover fallbackDest))
                {
                    __result = fallbackDest != null ? fallbackDest.TryCast<AiDestination>() : null;
                    return false;
                }
                return true;
            }

            private static bool EvaluateGetCoveredPositionPrefix(Squad __instance, out DestinationWithoutCover fallbackDest)
            {
                fallbackDest = null;
                try
                {
                    if (__instance == null)
                        return true;

                    Order order = __instance.order;
                    bool leaderMissing = order == Order.follow &&
                                         (__instance.Leader == null || __instance.Leader.transform == null);
                    bool phaseObjMissing = order != Order.defend &&
                                           order != Order.follow &&
                                           (BattleManager.instance == null ||
                                            BattleManager.instance.currentPhase == null ||
                                            BattleManager.instance.currentPhase.GetNearestObjective(__instance.moveOrderPosition) == null);
                    if (leaderMissing || phaseObjMissing)
                    {
                        Vector3 basePos = (__instance.Leader != null && __instance.Leader.transform != null)
                            ? __instance.Leader.transform.position
                            : __instance.moveOrderPosition;
                        Vector3 groundPos = ResourcesManager.SetOnGround(basePos, Mathf.Max(5f, __instance.moveOrderRadius));
                        fallbackDest = new DestinationWithoutCover(groundPos, SoldierPose.Idle);
                        return false;
                    }

                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableSmartWallSideCover.Value)
                    {
                        return true;
                    }

                    if (__instance.Leader != null && !AiCore.IsLocallyOwnedBot(__instance.Leader))
                        return true;

                    Vector3 refPos = (__instance.Leader != null && __instance.Leader.transform != null)
                        ? __instance.Leader.transform.position
                        : Vector3.zero;
                    Vector3 threatDir = GetEffectiveThreatDirection(__instance.Leader, __instance, refPos, __instance.formationDirection);
                    if (threatDir.sqrMagnitude > 0.01f)
                    {
                        __instance.formationDirection = threatDir;
                    }
                }
                catch { }
                return true;
            }
        }
    }
}
