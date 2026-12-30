using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        public static int ProceduralMicroCoversFoundCount;
        public static int InfantryHvtSwitchesCount;
        public static int WitnessedKillerSwitchesCount;
        public static int CoverSettledHoldsCount;
        public static int RapidStanceReversalsCount;

        private static readonly float[] _microCoverFanAngles = { -30f, 30f, -65f, 65f, -105f, 105f };
        private static readonly float[] _terrainDepressionAngles = { -110f, 110f, -145f, 145f };
        private static int _microCoverBudgetFrame = -1;
        private static int _microCoverCallsThisFrame;

        // =====================================================================
        // Synchronized Bot Stance, Cover Seeking & Gunner Bipod Wall Mount
        // =====================================================================
        internal static void SetBotPose(
            SoldierAI ai,
            Soldier soldier,
            SoldierPose pose,
            bool forceImmediate = false,
            SoldierStancePriority priority = SoldierStancePriority.TacticalCoverOrCombat,
            float leaseSec = 0f,
            float poseLerpTime = 0.2f,
            bool allowCoverPeekStand = false)
        {
            if (!AiCore.IsUnityAlive(soldier) || AiCore.IsSoldierInVehicleOrTransition(soldier))
                return;

            bool hasAi = AiCore.IsUnityAlive(ai);
            float now = AiCore.FastTime;
            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            SoldierPose curPose = soldier.m_pose;
            bool isSurrenderImmediate = priority == SoldierStancePriority.EmergencyReflex && poseLerpTime < 0f;

            if (sh != null &&
                !isSurrenderImmediate &&
                !forceImmediate &&
                SoldierStanceArbiter.IsBlockedByHigherPriority(in sh.Stance.StanceLease, priority, now))
            {
                if (hasAi)
                    ai.actualPose = curPose;
                return;
            }

            if (isSurrenderImmediate)
            {
                if (hasAi)
                    ai.actualPose = pose;
                if (curPose != pose)
                {
                    soldier.SetPose(pose, true, false, poseLerpTime);
                }
                if (sh != null && leaseSec > 0f)
                    SoldierStanceArbiter.TryAcquire(ref sh.Stance.StanceLease, priority, soldier.m_pose, now, leaseSec);
                return;
            }

            bool isMoving = hasAi && AiCore.IsMovingFast(sh, ai, now);

            // Fast-path when already in desired non-prone pose to avoid allocating soldier.Params wrapper on redundant calls
            if (!forceImmediate && pose != SoldierPose.Prone && curPose == pose)
            {
                if (hasAi)
                    ai.actualPose = pose;
                if (pose == SoldierPose.Crouch &&
                    !isMoving &&
                    hasAi &&
                    (AiCore.HasEnemyAndCanFireAtHimFast(ai) || AiCore.GetSuppressionFast(soldier) >= 8f))
                {
                    float lockUntil = now + 3.5f;
                    if (sh != null && lockUntil > sh.Stance.CombatCrouchLockUntil)
                        sh.Stance.CombatCrouchLockUntil = lockUntil;
                }
                if (sh != null && leaseSec > 0f)
                    SoldierStanceArbiter.TryAcquire(ref sh.Stance.StanceLease, priority, pose, now, leaseSec);
                return;
            }

            if (AiCore.UsingBipodFast(soldier) || AiCore.IsBipodTransitioningFast(soldier) || (!forceImmediate && !AiCore.CanBotChangePoseAutonomously(soldier)))
            {
                if (hasAi)
                    ai.actualPose = curPose;
                return;
            }

            bool wantsToMove = isMoving || (hasAi && HasActiveEscapeOrMoveIntent(ai, soldier, sh, now));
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
                        if (hasAi)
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
                    if (hasAi)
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
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableIndoorCeilingPronePrevention) &&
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
                                if (AiCore.IsHotEnabled(AiCore.HotFlag.DebugLogging))
                                {
                                    AiCore.LogDebug("CeilingCrouch", $"{soldier.faction} indoor soldier kept in Crouch instead of Prone beneath low ceiling.");
                                }
                            }
                        }
                    }
                    else if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableBridgeCrossingDiscipline) &&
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

            bool hasEnemyFire = hasAi && AiCore.HasEnemyAndCanFireAtHimFast(ai);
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
                if (hasAi)
                    ai.actualPose = pose;
                if (sh != null && leaseSec > 0f)
                    SoldierStanceArbiter.TryAcquire(ref sh.Stance.StanceLease, priority, pose, now, leaseSec);
                return;
            }

            float crouchStandLockUntil = sh != null
                ? CoverAndStancePolicy.ComputeEffectiveCrouchStandLockUntil(
                    sh.Stance.PoseLockUntil,
                    sh.Stance.CombatCrouchLockUntil,
                    sh.Stance.PostDuckCrouchFloorUntil)
                : 0f;

            bool canBypassCombatCrouchForCoverPeek = allowCoverPeekStand &&
                                                     pose == SoldierPose.Idle &&
                                                     curPose >= SoldierPose.Crouch &&
                                                     sh != null &&
                                                     now >= sh.Stance.PoseLockUntil &&
                                                     now >= sh.Stance.PostDuckCrouchFloorUntil;

            bool blockCombativeStandOverride = !canBypassCombatCrouchForCoverPeek &&
                                               pose == SoldierPose.Idle &&
                                               curPose >= SoldierPose.Crouch &&
                                               !(curPose == SoldierPose.Prone && wantsToMove) &&
                                               hasEnemyFire &&
                                               !AiCore.IsChargingFast(sh, now) &&
                                               !soldier.IsJumping() &&
                                               sh != null &&
                                               now < crouchStandLockUntil;

            float curSupp = AiCore.GetSuppressionFast(soldier);
            bool inCombatCrouchLock = !canBypassCombatCrouchForCoverPeek && sh != null && now < sh.Stance.CombatCrouchLockUntil;
            bool inCrouchStandLock = !canBypassCombatCrouchForCoverPeek && sh != null && curPose == SoldierPose.Crouch && pose == SoldierPose.Idle && now < crouchStandLockUntil;
            bool isEmergencyImmediateBypass = priority >= SoldierStancePriority.EmergencyReflex ||
                                              (sh != null &&
                                               ((sh.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex &&
                                                 now < sh.MoveOverride.ExpireTime &&
                                                 priority >= SoldierStancePriority.MovementOverrideOrVault) ||
                                                sh.Combat.CachedInPointBlankMelee ||
                                                (hasAi && ai.knifeCharge) ||
                                                curPose == SoldierPose.Prone ||
                                                (isBleeding && !wantsToMove && pose >= SoldierPose.Crouch)));
            bool blockRapidPoseFlip = sh != null &&
                                      sh.Stance.LastPoseTransitionTime > 0f &&
                                      CoverAndStancePolicy.ShouldBlockRapidPoseReversal(
                                          AiCore.ToInfantryPose(curPose),
                                          AiCore.ToInfantryPose(pose),
                                          AiCore.ToInfantryPose(sh.Stance.LastTrackedPose),
                                          now - sh.Stance.LastPoseTransitionTime,
                                          isEmergencyImmediateBypass,
                                          curSupp,
                                          wantsToMove);
            if (blockRapidPoseFlip)
            {
                if (hasAi)
                    ai.actualPose = curPose;
                return;
            }
            bool isUrgentTransition = !blockCombativeStandOverride &&
                                      CoverAndStancePolicy.ShouldBypassPoseLockForTransition(
                                          forceImmediate,
                                          isBleeding,
                                          AiCore.ToInfantryPose(curPose),
                                          AiCore.ToInfantryPose(pose),
                                          wantsToMove,
                                          curSupp,
                                          inCombatCrouchLock);

            if (!isUrgentTransition && sh != null)
            {
                if (inBodyAnim || now < sh.Stance.PoseLockUntil || inCrouchStandLock)
                {
                    if (hasAi)
                        ai.actualPose = curPose;
                    return;
                }
            }

            if (hasAi)
                ai.actualPose = pose;
            soldier.SetPose(pose, true, false, poseLerpTime);
            SoldierPose afterPose = soldier.m_pose;

            // Native Soldier.SetPose (0x180767A70) checks 0.8m upward clearance for Prone -> Idle
            // but only 0.4m for Prone -> Crouch. If Prone -> Idle silently aborted under an overhang,
            // trench beam, branch, or steep bank, fall back to Crouch instead of belly-crawling.
            if (curPose == SoldierPose.Prone && pose == SoldierPose.Idle && afterPose == SoldierPose.Prone)
            {
                if (hasAi)
                    ai.actualPose = SoldierPose.Crouch;
                soldier.SetPose(SoldierPose.Crouch, true, false, poseLerpTime);
                afterPose = soldier.m_pose;
            }

            if (sh != null)
            {
                if (leaseSec > 0f && afterPose == pose)
                {
                    SoldierStanceArbiter.TryAcquire(ref sh.Stance.StanceLease, priority, afterPose, now, leaseSec);
                }
                if (afterPose != curPose)
                {
                    if (curPose != SoldierPose.Prone &&
                        afterPose != SoldierPose.Prone &&
                        sh.Stance.LastPoseTransitionTime > 0f &&
                        (now - sh.Stance.LastPoseTransitionTime) < 2.0f &&
                        afterPose == sh.Stance.LastTrackedPose)
                    {
                        RapidStanceReversalsCount++;
                        if (sh.Stance.RapidStanceFlipStreak < 250)
                            sh.Stance.RapidStanceFlipStreak++;
                        if (sh.Stance.RapidStanceFlipStreak >= 2 && now >= sh.Stance.LastRapidFlipAlertTime + 10.0f)
                        {
                            sh.Stance.LastRapidFlipAlertTime = now;
                            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.AnomalyAlert, "rapid_stance_flip", now - sh.Stance.LastPoseTransitionTime, (float)afterPose);
                        }
                    }
                    else if (sh.Stance.LastPoseTransitionTime <= 0f || (now - sh.Stance.LastPoseTransitionTime) >= 3.5f)
                    {
                        sh.Stance.RapidStanceFlipStreak = 0;
                    }
                    sh.Stance.LastTrackedPose = curPose;
                    sh.Stance.LastPoseTransitionTime = now;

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
                    // Upward lift silently failed (stopHandsAnim_end or tight < 0.4m/0.8m overhead obstruction).
                    // Sync ai.actualPose back to afterPose so 60 Hz Move/StopMove does not pop upright later
                    // outside PoseLockUntil once the overhang/animation clears (except intentional Prone move queue).
                    sh.Stance.NextStandLiftAttemptTime = AiCore.Max(now + 0.25f, stopHandsAnimEnd);
                    if (hasAi)
                    {
                        if (curPose == SoldierPose.Prone && wantsToMove)
                        {
                            ai.actualPose = SoldierPose.Crouch;
                        }
                        else
                        {
                            ai.actualPose = afterPose;
                        }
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

            SetBotPose(ai, soldier, pose, forceImmediate: true, priority: SoldierStancePriority.BandagingOrStabilize);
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
                IntPtr pathPtr = AiCore.GetRawAiPathPtr(ai);
                if (pathPtr != IntPtr.Zero && AiCore.TryGetPathDestinationFast(pathPtr, out ep))
                {
                    nc = AiCore.GetPathNodesCountFast(pathPtr);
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

            return false;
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

            return CoverAndStancePolicy.EvaluateProneSafetyVsWin(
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

            // Hold crouch through active dwell locks, 6.0m deadband, and suppression hysteresis (24 drop / 16 rise)
            bool inCrouchDwellLock = hMove != null &&
                                     (nowMove < hMove.Stance.CombatCrouchLockUntil ||
                                      nowMove < hMove.Stance.PostDuckCrouchFloorUntil ||
                                      nowMove < hMove.Stance.PoseLockUntil);
            InfantryPose curInfPose = !ReferenceEquals(soldier, null)
                ? AiCore.ToInfantryPose(soldier.m_pose)
                : InfantryPose.Standing;
            if (CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(curInfPose, remDistSq, suppression, stealthCrouch, inCrouchDwellLock))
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
                    SetBotPose(ai, soldier, SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.OutOfCombatStand);
            }
            else
            {
                SetBotPose(ai, soldier, SoldierPose.Crouch, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.TacticalCoverOrCombat);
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
                if (vh == null || vh.Tr == null || vh.IsAir || vh.IsStaticEmplacement || vh.IsParachute)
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
                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(hullHardOverlap, hullNearestSq, out float hullCrowdMult, out float hullCrowdAdd);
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
                CoverAndStancePolicy.ComputeCoverCrowdingPenalty(deckHardOverlap, deckNearestSq, out float deckCrowdMult, out _);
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

        private static bool TryFindSideEntranceDoorwayWaypoint(
            Vector3 myPos,
            Vector3 indoorCovPos,
            Transform ignoreRoot,
            bool hasActiveWater,
            float activeWaterY,
            out Vector3 doorwayPos)
        {
            doorwayPos = Vector3.zero;
            Vector3 toCov = new Vector3(indoorCovPos.x - myPos.x, 0f, indoorCovPos.z - myPos.z);
            float distSq = toCov.sqrMagnitude;
            if (distSq < 2.0f * 2.0f)
                return false;

            Vector3 dir = toCov / Mathf.Sqrt(distSq);
            Vector3 right = new Vector3(dir.z, 0f, -dir.x);
            Vector3 mid = Vector3.Lerp(myPos, indoorCovPos, 0.45f);
            float[] latOffsets = { 2.8f, -2.8f, 5.4f, -5.4f };

            for (int i = 0; i < latOffsets.Length; i++)
            {
                Vector3 cand = mid + right * latOffsets[i];
                if (!AiCore.TrySnapWalkableGroundProbe(myPos, cand, 2.5f, 5.5f, 0.68f, 1.8f, hasActiveWater, activeWaterY, out Vector3 snapped))
                    continue;

                Vector3 myChest = myPos + Vector3.up * 0.85f;
                Vector3 doorChest = snapped + Vector3.up * 0.85f;
                Vector3 covChest = indoorCovPos + Vector3.up * 0.85f;

                Vector3 leg1 = doorChest - myChest;
                float d1 = leg1.magnitude;
                if (d1 > 0.4f && AiCore.RaycastEnvironment(myChest, leg1 / d1, d1 - 0.25f, ignoreRoot, out _))
                    continue;

                Vector3 leg2 = covChest - doorChest;
                float d2 = leg2.magnitude;
                if (d2 > 0.4f && AiCore.RaycastEnvironment(doorChest, leg2 / d2, d2 - 0.35f, ignoreRoot, out _))
                    continue;

                doorwayPos = snapped;
                return true;
            }

            return false;
        }

        private static bool TryFindProceduralMicroCoverSpot(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            Vector3 threatDir,
            Vector3 threatOrigin3D,
            bool hasActiveWater,
            float activeWaterY,
            bool allowPropFan,
            float curSupp,
            bool underIncomingFire,
            bool hasDirectTarget,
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

            if (allowPropFan)
            {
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
                        !AiCore.RaycastEnvironment(crouchEye, toThreat / tDist, Mathf.Min(tDist, 3.5f), ignoreRoot, out RaycastHit shelterHit))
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

                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, microNearestSq, out float microCrowdMult, out _);
                    float moveDist = Vector3.Distance(myPos, cand);
                    float softCrowdPen = microCrowdMult > 1.0f ? (10.0f * (microCrowdMult - 1.0f)) : 0f;
                    byte hitMat = AiCore.GetHitImpactMaterialClass(in shelterHit);
                    float matBonus = hitMat == CoverAndStancePolicy.MaterialHard
                        ? 3.5f
                        : (hitMat == CoverAndStancePolicy.MaterialConcealment && (curSupp >= 15f || underIncomingFire) ? -4.5f : 0f);
                    float score = 20.0f - moveDist * 1.15f - softCrowdPen + matBonus;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestSpot = cand;
                        found = true;
                    }
                }
            }

            if (!found &&
                (curSupp >= 12f || underIncomingFire) &&
                now >= h.Stance.NextTerrainMicroCoverProbeTime)
            {
                h.Stance.NextTerrainMicroCoverProbeTime = now + 1.5f;
                Vector3 bestTerrainSpot = myPos;
                float bestTerrainScore = -999f;
                bool hasTerrainCand = false;

                for (int i = 0; i < _terrainDepressionAngles.Length; i++)
                {
                    float probeDist = i < 2 ? 5.2f : 6.8f;
                    Vector3 rayDir = Quaternion.Euler(0f, _terrainDepressionAngles[i], 0f) * threatFlat;
                    Vector3 basePt = myPos + rayDir * probeDist;
                    if (!Physics.Raycast(basePt + Vector3.up * 2.5f, Vector3.down, out RaycastHit gHit, 6.0f, envMask, QueryTriggerInteraction.Ignore))
                        continue;
                    if (!AiCore.IsTerrainCollider(gHit.collider))
                        continue;

                    Vector3 cand = gHit.point;
                    if (hasActiveWater && cand.y <= activeWaterY + 0.35f)
                        continue;

                    float ridgeY = myPos.y;
                    if (ridgeY - cand.y < 0.42f &&
                        Physics.Raycast(cand + threatFlat * 2.4f + Vector3.up * 2.5f, Vector3.down, out RaycastHit lipHit, 5.0f, envMask, QueryTriggerInteraction.Ignore) &&
                        AiCore.IsTerrainCollider(lipHit.collider) &&
                        lipHit.point.y > ridgeY)
                    {
                        ridgeY = lipHit.point.y;
                    }

                    float moveDist = Vector3.Distance(myPos, cand);
                    if (!CoverAndStancePolicy.EvaluateTerrainMicroDepression(myPos.y, cand.y, ridgeY, gHit.normal.y, moveDist, true, out float depScore))
                        continue;

                    if (VisionConfig.EnableFriendlyFireAvoidance.Value &&
                        AiCore.IsCoverInPlayerAimLane(cand, threatFlat))
                    {
                        continue;
                    }

                    AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, cand, myFac, selfPtr, now, checkLiveSoldiers: true, out _, out bool depOverlap, out float depNearestSq);
                    if (depOverlap)
                        continue;

                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, depNearestSq, out float depCrowdMult, out _);
                    float adjDepScore = depScore - (depCrowdMult > 1.0f ? 10.0f * (depCrowdMult - 1.0f) : 0f);
                    if (adjDepScore > bestTerrainScore)
                    {
                        bestTerrainScore = adjDepScore;
                        bestTerrainSpot = cand;
                        hasTerrainCand = true;
                    }
                }

                if (hasTerrainCand)
                {
                    Vector3 lowEye = bestTerrainSpot + Vector3.up * 0.58f;
                    Vector3 toThreat = threatOrigin3D - lowEye;
                    float tDist = toThreat.magnitude;
                    if (tDist > 0.6f &&
                        AiCore.RaycastEnvironment(lowEye, toThreat / tDist, Mathf.Min(tDist, 12.0f), ignoreRoot, out _))
                    {
                        bestSpot = bestTerrainSpot;
                        found = true;
                    }
                }
            }

            return found;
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

                    if (!board.IsDefendingObjective && !board.BuildingBunkerDown)
                    {
                        if (board.LeapfrogPhaseUntil <= 0f || now >= board.LeapfrogPhaseUntil)
                        {
                            board.LeapfrogOverwatchIsEven = !board.LeapfrogOverwatchIsEven;
                            board.LeapfrogPhaseUntil = now + 7.5f;
                        }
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

        internal static bool CheckLocalDirectionalCoverBreakThreat(Soldier soldier, AiCore.SoldierFastHandles h, float now)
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
            float visibleEnemyDist = -1f;
            float visibleEnemyDot = 1.0f;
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
                if (visSq > 0.04f)
                {
                    visibleEnemyDist = Mathf.Sqrt(visSq);
                    visibleEnemyDot = Vector3.Dot(toVis / visibleEnemyDist, frontDir);
                    if (visibleEnemyDist <= 12.0f && visibleEnemyDot < 0.15f)
                        hasVisibleCloseFlanker = true;
                }
                else
                {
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

            return CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(
                underIncomingFire,
                hasVisibleCloseFlanker,
                acousticDist,
                acousticDot,
                visibleEnemyDist,
                visibleEnemyDot);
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
            isDefenderOrGarrison = IsSquadActivelyDefendingHeldObjective(sq, fac) || task == null;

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

                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float crowdMult, out float crowdAdd);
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
            h.Stance.CoverSettledUntil = now + CoverAndStancePolicy.ComputeCoverSettleDuration(true, isDefenderOrGarrison, isOverwatchRole, false, holdScale);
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

                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float crowdMult, out float crowdAdd);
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

            float now = AiCore.FastTime;
            if (AiCore.IsSoldierHoldingOperativeStaticEmplacement(soldier) ||
                IsActivelyHeadingToEmplacement(soldier, now))
            {
                return false;
            }
            if (!soldier.isBleeding)
            {
                AiCore.CachedDestKind dk = AiCore.ResolveTargetDestination(h);
                if (dk == AiCore.CachedDestKind.MedicHeal ||
                    dk == AiCore.CachedDestKind.VehicleRepair ||
                    AiCore.ShouldBotYieldCoverForVehicleRepairOrReboard(h, soldier, now))
                {
                    return false;
                }
            }

            Vector3 myPos = AiCore.FastGetPosition(h.Tr);

            // Persist any active DestinationWaypoint onto SoldierFastHandles BEFORE a cover hop can replace targetDestination.
            Squad wpCheckSq = AiCore.GetCachedSquad(h, now);
            bool hasStagingWp = AiCore.TrySyncAndGetActiveFlankWaypoint(h, soldier, wpCheckSq, myPos, now, out _, out _, out bool stArrived);
            if (hasStagingWp && !stArrived && !soldier.isBleeding && now >= h.Vision.UnderFireUntil && soldier.GetSuppressionValue() < 12.0f)
            {
                return false;
            }

            AiCore.CachedDestKind coverDk = AiCore.ResolveTargetDestination(h);
            bool hasNoCoverDest = coverDk == AiCore.CachedDestKind.DestinationWithoutCover && !ReferenceEquals(h.CachedNoCoverDest, null) && h.CachedNoCoverDest.Pointer != IntPtr.Zero;
            bool hasIntactCombatCover = coverDk == AiCore.CachedDestKind.CombatCover && AiCore.IsCombatCoverIntact(h.CachedCover);
            Vector3 committedDestPos = AiCore.VecZero;
            float destDistSq = float.MaxValue;
            if (hasNoCoverDest)
            {
                committedDestPos = h.CachedNoCoverDest.GetCoverPosition();
                destDistSq = AiCore.VecDistSq(in committedDestPos, in myPos);
            }
            else if (hasIntactCombatCover)
            {
                committedDestPos = h.CachedCover.GetCoverPosition();
                destDistSq = AiCore.VecDistSq(in committedDestPos, in myPos);
            }

            bool isOnCoverNow = soldier.IsOnCover();
            bool isRearwardAttackerCover = false;
            if (!isOnCoverNow && (hasNoCoverDest || hasIntactCombatCover) && destDistSq > 2.5f * 2.5f && destDistSq <= 22.0f * 22.0f)
            {
                string commitFac = AiCore.GetCachedFaction(h, now);
                Squad commitSq = AiCore.GetCachedSquad(h, now);
                bool hasCommitSq = !ReferenceEquals(commitSq, null) && commitSq.Pointer != IntPtr.Zero;
                bool commitDefending = hasCommitSq && IsSquadActivelyDefendingHeldObjective(commitSq, commitFac);
                if (!commitDefending && hasCommitSq)
                {
                    SquadBlackboard commitBoard = default;
                    _squadBlackboards.TryGetValue(commitSq.Pointer, out commitBoard);
                    SquadTask commitTask = commitSq.currentTask;
                    Vector3 commitObjPos = commitBoard.HasActiveObjectiveTask
                        ? commitBoard.ObjectivePosition
                        : (!ReferenceEquals(commitTask, null) && commitTask.Pointer != IntPtr.Zero ? commitTask.GetTaskDestination() : AiCore.VecZero);
                    if (AiCore.VecSqrMag(in commitObjPos) > 0.001f)
                    {
                        float toObjX = commitObjPos.x - myPos.x;
                        float toObjZ = commitObjPos.z - myPos.z;
                        float toObjSq = toObjX * toObjX + toObjZ * toObjZ;
                        if (toObjSq > 6.0f * 6.0f)
                        {
                            float invObj = 1f / AiCore.Sqrt(toObjSq);
                            float advX = toObjX * invObj;
                            float advZ = toObjZ * invObj;
                            float toDestX = committedDestPos.x - myPos.x;
                            float toDestZ = committedDestPos.z - myPos.z;
                            float toDestFlatSq = toDestX * toDestX + toDestZ * toDestZ;
                            if (toDestFlatSq > 2.5f * 2.5f)
                            {
                                float toDestFlat = AiCore.Sqrt(toDestFlatSq);
                                float dotTowardAdvance = (toDestX * advX + toDestZ * advZ) / toDestFlat;
                                AiCore.EnsureWorldSnapshot();
                                bool isAmphibInv = AiCore.IsAmphibiousBeachheadInvader(commitFac, myPos);
                                isRearwardAttackerCover = CoverAndStancePolicy.IsCommittedCoverRearwardForAttacker(
                                    true,
                                    isAmphibInv,
                                    dotTowardAdvance,
                                    toDestFlat);
                            }
                        }
                    }
                }
            }

            if (isRearwardAttackerCover)
            {
                h.Stance.LocalCoverProtectedUntil = 0f;
                h.Stance.NextLocalCoverSeekTime = 0f;
            }

            bool isMovingOrPathingCover = AiCore.IsMovingFast(h, ai, now) || AiCore.HasPathFast(ai) || AiCore.HasPathRequestFast(ai);
            bool underFireOrSupp = now < h.Vision.UnderFireUntil || soldier.GetSuppressionValue() >= 12.0f || soldier.isBleeding;
            if (CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(
                    isOnCoverNow,
                    hasNoCoverDest,
                    hasIntactCombatCover,
                    now < h.Stance.LocalCoverProtectedUntil,
                    destDistSq,
                    isMovingOrPathingCover,
                    isBareGroundOpenBound: hasNoCoverDest && !h.Stance.NoCoverDestIsSheltered,
                    underFireOrSuppressed: underFireOrSupp,
                    isRearwardAttackerCover: isRearwardAttackerCover))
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
                                            IsSquadActivelyDefendingHeldObjective(covSqInit, myFaction);
                bool hasActiveWater = AiCore.TryGetActiveWaterLevel(out float activeWaterY);
                bool nearBeachOrWaterline = hasActiveWater && myPos.y <= activeWaterY + 4.5f;
                bool onDryGroundAboveWater = hasActiveWater && myPos.y > activeWaterY + 0.55f;
                float earlyPruneScoreMult = (wantsVantage || inObjExposedDefender) ? 0.08f : (nearBeachOrWaterline ? 0.12f : 0.20f);
                CombatCover bestCover = null;
                Vector3 bestCoverPos = AiCore.VecZero;
                bool bestCoverIsIndoor = false;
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
                                        (hasCovSqInit && IsSquadActivelyDefendingHeldObjective(covSqInit, myFaction));
                bool hasSlTether = false;
                Vector3 slAnchorPos = myPos;
                float curSlDistSq = 0f;
                float botInd01 = h.Emergent.WeightsInitialized
                    ? h.Emergent.Weights.Individualism
                    : (VisionConfig.AiIndividualismScale != null ? AiCore.Clamp01(VisionConfig.AiIndividualismScale.Value) * 0.42f : 0.42f);
                if (!isDefenderSpread && !inObjExposedDefender && hasCovSqInit && !soldier.IsSquadLeader())
                {
                    Soldier covSl = covSqInit.Leader;
                    if (AiCore.IsUnityAlive(covSl) && covSl.IsAlive && AiCore.IsUnityAlive(covSl.transform))
                    {
                        slAnchorPos = AiCore.FastGetPosition(covSl.transform);
                        curSlDistSq = AiCore.VecDistSq(in myPos, in slAnchorPos);
                        hasSlTether = curSlDistSq <= 48.0f * 48.0f;
                    }
                }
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
                bool isAmphibBeachInvader = !isDefenderSpread && AiCore.IsAmphibiousBeachheadInvader(myFaction, myPos);
                Vector3 advanceDir = threatDir;
                advanceDir.y = 0f;
                bool hasObjectiveAdvanceDir = false;
                if (!isDefenderSpread && hasCovSqInit)
                {
                    Vector3 objDest = bldgBoard.HasActiveObjectiveTask
                        ? bldgBoard.ObjectivePosition
                        : (!ReferenceEquals(initTask, null) && initTask.Pointer != IntPtr.Zero ? initTask.GetTaskDestination() : AiCore.VecZero);
                    if (AiCore.VecSqrMag(in objDest) > 0.001f)
                    {
                        Vector3 toObj = AiCore.VecSub(in objDest, in myPos);
                        toObj.y = 0f;
                        float toObjSq = toObj.x * toObj.x + toObj.z * toObj.z;
                        if (toObjSq > 6.0f * 6.0f)
                        {
                            advanceDir = AiCore.VecScale(in toObj, 1f / AiCore.Sqrt(toObjSq));
                            hasObjectiveAdvanceDir = true;
                        }
                    }
                }
                float advFlatSq = advanceDir.x * advanceDir.x + advanceDir.z * advanceDir.z;
                bool hasValidAdvanceDir = advFlatSq > 0.001f;
                if (hasValidAdvanceDir && !hasObjectiveAdvanceDir)
                    advanceDir = AiCore.VecScale(in advanceDir, 1f / AiCore.Sqrt(advFlatSq));

                bool isAttackerForward = hasValidAdvanceDir &&
                                         !isDefenderSpread &&
                                         (isAmphibBeachInvader || hasObjectiveAdvanceDir || (hasCovSqInit && bldgBoard.IsInvaderFaction));
                bool urgentSelfPreservation = soldier.isBleeding ||
                                              curSupp >= 55.0f ||
                                              (now < h.Combat.LastSeenEnemyArmorUntil && !HasUsableAntiTankCapability(soldier));
                if (isAttackerForward)
                    earlyPruneScoreMult = AiCore.Min(earlyPruneScoreMult, isAmphibBeachInvader ? 0.06f : 0.10f);

                var octree = CoverManager.staticCovers;
                if (octree != null)
                {
                    Vector3 coverSearchOrigin = inObjExposedDefender
                        ? AiCore.VecAddScaled(in myPos, in threatDir, 6.0f)
                        : ((isAttackerForward && !urgentSelfPreservation)
                            ? AiCore.VecAddScaled(in myPos, in advanceDir, isAmphibBeachInvader ? 5.0f : 3.5f)
                            : myPos);
                    float coverSearchRadius = inObjExposedDefender
                        ? AiCore.Max(26.0f, baseSeekRadius + 6.0f)
                        : (wantsVantage
                            ? AiCore.Max(18.5f, baseSeekRadius + 2.5f)
                            : ((isAttackerForward && !urgentSelfPreservation) ? AiCore.Max(baseSeekRadius + 2.0f, 16.0f) : baseSeekRadius));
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
                                    if (isAttackerForward)
                                    {
                                        float psdx = preMeta.Pos.x - myPos.x;
                                        float psdz = preMeta.Pos.z - myPos.z;
                                        float pStepDist = AiCore.Sqrt(psdx * psdx + psdz * psdz);
                                        float pDotAdv = pStepDist > 0.05f ? (psdx * advanceDir.x + psdz * advanceDir.z) / pStepDist : 1f;
                                        CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(
                                            true,
                                            isAmphibBeachInvader,
                                            urgentSelfPreservation,
                                            pDotAdv,
                                            pStepDist,
                                            out bool preRejectBackward,
                                            out _,
                                            out _);
                                        if (preRejectBackward)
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

                                float dirScoreMult = 1.0f;
                                float dirScoreAdd = 0f;
                                if (isAttackerForward)
                                {
                                    float sdx = covPos.x - myPos.x;
                                    float sdz = covPos.z - myPos.z;
                                    float stepFlatSq = sdx * sdx + sdz * sdz;
                                    float stepFlatDist = AiCore.Sqrt(stepFlatSq);
                                    float dotAdv = stepFlatDist > 0.05f ? (sdx * advanceDir.x + sdz * advanceDir.z) / stepFlatDist : 1f;
                                    CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(
                                        true,
                                        isAmphibBeachInvader,
                                        urgentSelfPreservation,
                                        dotAdv,
                                        stepFlatDist,
                                        out bool rejectBackwardCover,
                                        out dirScoreMult,
                                        out dirScoreAdd);
                                    if (rejectBackwardCover)
                                        continue;
                                }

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
                                    isDefenderSpread ? CoverAndStancePolicy.DefenderSpreadPreferredRadius : CoverAndStancePolicy.CoverPreferredSpacingRadius);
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
                                if (isAttackerForward)
                                    scoreSq = scoreSq * dirScoreMult + dirScoreAdd;
                                if (hasSlTether)
                                {
                                    float candSlDistSq = AiCore.VecDistSq(in covPos, in slAnchorPos);
                                    CoverAndStancePolicy.ComputeSquadTetherCoverPenalty(
                                        candSlDistSq,
                                        curSlDistSq,
                                        botInd01,
                                        out float tetherMult,
                                        out float tetherAdd);
                                    scoreSq = scoreSq * tetherMult + tetherAdd;
                                }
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
                                    CoverAndStancePolicy.ComputeCoverCrowdingPenalty(hardOverlap, nearestFriendlySq, out float crowdMult, out float crowdAdd);
                                    scoreSq = scoreSq * crowdMult + crowdAdd;
                                }
                                else if (nearestFriendlySq < CoverAndStancePolicy.DefenderSpreadPreferredRadius * CoverAndStancePolicy.DefenderSpreadPreferredRadius)
                                {
                                    CoverAndStancePolicy.EvaluateDefenderCoverSpread3D(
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
                        RaycastHit losHit = default;
                        bool breaksLos = dist > 0.6f &&
                                         AiCore.RaycastEnvironment(crouchShelterPos, AiCore.VecScale(in toThreat, 1f / dist), AiCore.Min(dist, 25.0f), ignoreRoot, out losHit);
                        float losFactor = breaksLos ? 0.48f : (candIsIndoor ? 1.10f : 1.55f);
                        if (breaksLos)
                        {
                            byte matClass = AiCore.GetHitImpactMaterialClass(in losHit);
                            losFactor *= CoverAndStancePolicy.ComputeCoverMaterialScoreMultiplier(
                                matClass,
                                curSupp,
                                now < h.Vision.UnderFireUntil,
                                hasDirectTarget);
                        }
                        float adjScore = rawScore * losFactor;
                        if (adjScore < bestScoreSq)
                        {
                            bestScoreSq = adjScore;
                            bestRawDistSq = candDistSq;
                            bestCover = cand;
                            bestCoverPos = candPos;
                            bestCoverIsIndoor = candIsIndoor;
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
                    float tankScoreSq = tankDistSq * 0.55f;
                    bool rejectTankCover = false;
                    if (isAttackerForward)
                    {
                        float tdx = tankCoverPos.x - myPos.x;
                        float tdz = tankCoverPos.z - myPos.z;
                        float tStepDist = AiCore.Sqrt(tdx * tdx + tdz * tdz);
                        float tDotAdv = tStepDist > 0.05f ? (tdx * advanceDir.x + tdz * advanceDir.z) / tStepDist : 1f;
                        CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(
                            true,
                            isAmphibBeachInvader,
                            urgentSelfPreservation,
                            tDotAdv,
                            tStepDist,
                            out rejectTankCover,
                            out float tankDirMult,
                            out float tankDirAdd);
                        tankScoreSq = tankDistSq * (0.55f * tankDirMult) + tankDirAdd;
                    }
                    if (!rejectTankCover && tankScoreSq < bestScoreSq)
                    {
                        DestinationWithoutCover tankDest = new DestinationWithoutCover(tankCoverPos, SoldierPose.Crouch);
                        h.Stance.NoLocalCoverUntil = 0f;
                        h.Stance.LocalCoverProtectedUntil = now + AiCore.Clamp((6.5f + coverHoldDelta) * holdScale, 4.5f, 16.0f);
                        if (AiCore.AssignBotCoverOrDestination(ai, soldier, tankDest.Cast<AiDestination>()))
                            h.Stance.NoCoverDestIsSheltered = true;
                        TankHullCoverUsesCount++;
                        return true;
                    }
                }

                if (AiCore.IsUnityAlive(bestCover))
                {
                    if (!isOnBridge && !currentlyIndoors && bestCoverIsIndoor)
                    {
                        Vector3 chestStart = AiCore.Vec3(myPos.x, myPos.y + 0.85f, myPos.z);
                        Vector3 chestEnd = AiCore.Vec3(bestCoverPos.x, bestCoverPos.y + 0.85f, bestCoverPos.z);
                        Vector3 toCov = AiCore.VecSub(in chestEnd, in chestStart);
                        float covDist = AiCore.VecMag(in toCov);
                        bool directWallBlocked = covDist > 1.2f &&
                                                 AiCore.RaycastEnvironment(chestStart, AiCore.VecScale(in toCov, 1f / covDist), covDist - 0.65f, rootTr, out _);
                        if (CoverAndStancePolicy.ShouldProbeSideEntranceDoorway(currentlyIndoors, true, covDist, directWallBlocked) &&
                            TryFindSideEntranceDoorwayWaypoint(myPos, bestCoverPos, rootTr, hasActiveWater, activeWaterY, out Vector3 doorwayPos))
                        {
                            DestinationWithoutCover doorDest = new DestinationWithoutCover(doorwayPos, SoldierPose.Idle);
                            h.Stance.NoLocalCoverUntil = 0f;
                            h.Stance.LocalCoverProtectedUntil = now + 2.2f;
                            h.Stance.NextLocalCoverSeekTime = now + 1.6f;
                            if (AiCore.AssignBotCoverOrDestination(ai, soldier, doorDest.Cast<AiDestination>()))
                                h.Stance.NoCoverDestIsSheltered = true;
                            return true;
                        }
                    }

                    if (AiCore.AssignBotCoverOrDestination(ai, soldier, bestCover.Cast<AiDestination>()))
                    {
                        h.Stance.NoLocalCoverUntil = 0f;
                        float settleDur = CoverAndStancePolicy.ComputeCoverSettleDuration(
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
                }

                // Procedural Micro-Cover Fallback: when map-authored CombatCover nodes are sparse (e.g. Pacific jungles,
                // boulders, trees, berms), probe solid nearby terrain/props for crouched 3D-LOS-shielded micro-cover.
                if (!isOnBridge &&
                    !currentlyIndoors &&
                    ModCompat.IsEnabled(VisionConfig.EnableProceduralMicroCover, CompatYieldFlags.ProceduralMicroCover))
                {
                    bool canRunPropFan = now >= h.Stance.NextMicroCoverProbeTime;
                    bool canRunTerrainProbe = (curSupp >= 12f || now < h.Vision.UnderFireUntil) &&
                                              now >= h.Stance.NextTerrainMicroCoverProbeTime;
                    if (canRunPropFan || canRunTerrainProbe)
                    {
                        if (canRunPropFan)
                            h.Stance.NextMicroCoverProbeTime = now + 6.5f;
                        if (TryFindProceduralMicroCoverSpot(
                                soldier,
                                h,
                                myPos,
                                threatDir,
                                threatOrigin3D,
                                hasActiveWater,
                                activeWaterY,
                                canRunPropFan,
                                curSupp,
                                now < h.Vision.UnderFireUntil,
                                hasDirectTarget,
                                out Vector3 microSpot))
                        {
                            DestinationWithoutCover microDest = new DestinationWithoutCover(microSpot, SoldierPose.Crouch);
                            h.Stance.NoLocalCoverUntil = 0f;
                            h.Stance.LocalCoverProtectedUntil = now + AiCore.Clamp((6.0f + coverHoldDelta) * holdScale, 4.5f, 16.0f);
                            if (AiCore.AssignBotCoverOrDestination(ai, soldier, microDest.Cast<AiDestination>()))
                                h.Stance.NoCoverDestIsSheltered = true;
                            ProceduralMicroCoversFoundCount++;
                            return true;
                        }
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
                    if (AiCore.AssignBotCoverOrDestination(ai, soldier, bridgeDest.Cast<AiDestination>()))
                        h.Stance.NoCoverDestIsSheltered = true;
                    return true;
                }

                h.Stance.NoLocalCoverUntil = now + 8.0f;
                if ((curSupp >= 35f || soldier.isBleeding) &&
                    !isOnBridge &&
                    !AiCore.IsOnVehicleFast(soldier) &&
                    !ai.IsMoving() &&
                    !HasActiveEscapeOrMoveIntent(ai, soldier, h, now) &&
                    soldier.m_pose == SoldierPose.Idle)
                {
                    SetBotPose(ai, soldier, currentlyIndoors ? SoldierPose.Crouch : SoldierPose.Prone, curSupp >= 55f || soldier.isBleeding, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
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
            return HasClearLineOfFireAtHeight(soldier, targetPos, dist, 0.30f, 0.42f, 12.0f, targetIsVehicle);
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
            bool isOnCover = soldier.IsOnCover();
            bool inTrench = !startIndoors && IsPositionInRecessedTrench(curPos, myRoot);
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

                    bool stepStaysIndoors = startIndoors && AiCore.HasLowCeilingOverhead(stepPos, 5.5f);
                    bool stepHasFrontCover = !startIndoors && IsPositionShelteredByFrontCover(stepPos, toTargetXZ, myRoot, 2.25f);
                    if (!CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(
                            isOnCover,
                            inTrench,
                            startIndoors,
                            stepStaysIndoors,
                            stepHasFrontCover,
                            stepPos.y - curPos.y))
                    {
                        continue;
                    }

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
                            AiCore.InvalidateTargetDestinationCache(soldier);
                            sh.Stance.NoCoverDestIsSheltered = true;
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
            int obsMask = AiCore.GetMovementObstacleMask();
            if (AiCore.IsMovementBlockedByObstacle(chkCovPos + Vector3.up * 0.42f, fwd, 2.45f))
                return true;

            if (Physics.Raycast(chkCovPos + Vector3.up * 0.26f, fwd, 2.65f, obsMask, QueryTriggerInteraction.Ignore))
                return true;

            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            Vector3 chestOrigin = chkCovPos + Vector3.up * 0.65f;
            if (Physics.Raycast(chestOrigin + right * 0.35f, fwd, 2.45f, obsMask, QueryTriggerInteraction.Ignore) ||
                Physics.Raycast(chestOrigin - right * 0.35f, fwd, 2.45f, obsMask, QueryTriggerInteraction.Ignore))
            {
                return true;
            }

            Vector3 rimDir = (fwd * 2.2f - Vector3.up * 0.55f).normalized;
            return Physics.Raycast(chkCovPos + Vector3.up * 0.45f, rimDir, 2.45f, obsMask, QueryTriggerInteraction.Ignore);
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

            bool isFortifiedOrTrench = false;
            try
            {
                Transform tr = cov.transform;
                for (int depth = 0; depth < 4 && tr != null && !isFortifiedOrTrench; depth++)
                {
                    if (CoverAndStancePolicy.IsFortifiedCoverName(tr.name))
                        isFortifiedOrTrench = true;
                    tr = tr.parent;
                }
            }
            catch { }

            meta = new StaticCoverMeta
            {
                Pos = pos,
                FwdFlat = fwdFlat,
                LookWideness = cov.localLookAngleWideness,
                Pose = (byte)cov.GetCoverPose(),
                IsFortifiedOrTrench = isFortifiedOrTrench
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

        internal static bool IsPositionInRecessedTrench(Vector3 pos, Transform ignoreRoot)
        {
            if (AiCore.HasLowCeilingOverhead(pos, 6.5f))
                return false;

            Vector3 waist = AiCore.Vec3(pos.x, pos.y + 0.62f, pos.z);
            if ((AiCore.IsMovementBlockedByObstacle(waist, Vector3.forward, 2.45f) &&
                 AiCore.IsMovementBlockedByObstacle(waist, Vector3.back, 2.45f)) ||
                (AiCore.IsMovementBlockedByObstacle(waist, Vector3.right, 2.45f) &&
                 AiCore.IsMovementBlockedByObstacle(waist, Vector3.left, 2.45f)))
            {
                return true;
            }

            int envMask = AiCore.GetSolidEnvironmentMask();
            const float topOffset = 1.65f;
            const float rayLen = 2.20f;
            const float minStepUp = 0.55f;

            if (Physics.Raycast(AiCore.Vec3(pos.x, pos.y + topOffset, pos.z + 2.0f), AiCore.VecDown, out RaycastHit zPlusHit, rayLen, envMask, QueryTriggerInteraction.Ignore) &&
                zPlusHit.point.y >= pos.y + minStepUp &&
                Physics.Raycast(AiCore.Vec3(pos.x, pos.y + topOffset, pos.z - 2.0f), AiCore.VecDown, out RaycastHit zMinusHit, rayLen, envMask, QueryTriggerInteraction.Ignore) &&
                zMinusHit.point.y >= pos.y + minStepUp)
            {
                return true;
            }

            return Physics.Raycast(AiCore.Vec3(pos.x + 2.0f, pos.y + topOffset, pos.z), AiCore.VecDown, out RaycastHit xPlusHit, rayLen, envMask, QueryTriggerInteraction.Ignore) &&
                   xPlusHit.point.y >= pos.y + minStepUp &&
                   Physics.Raycast(AiCore.Vec3(pos.x - 2.0f, pos.y + topOffset, pos.z), AiCore.VecDown, out RaycastHit xMinusHit, rayLen, envMask, QueryTriggerInteraction.Ignore) &&
                   xMinusHit.point.y >= pos.y + minStepUp;
        }

        private static bool IsPositionOnExposedSideOfWall(Vector3 pos, Vector3 threatDir, Transform ignoreRoot, out RaycastHit rearWallHit)
            => IsPositionOnExposedSideOfWall(pos, threatDir, ignoreRoot, out rearWallHit, out _);

        private static bool IsPositionOnExposedSideOfWall(Vector3 pos, Vector3 threatDir, Transform ignoreRoot, out RaycastHit rearWallHit, out bool isFrontSheltered)
        {
            rearWallHit = default;
            isFrontSheltered = false;
            if (threatDir.sqrMagnitude < 0.001f)
                return false;

            if (IsPositionShelteredByFrontCover(pos, threatDir, ignoreRoot, 2.35f) ||
                IsCombatCoverPhysicallySheltered(pos, threatDir))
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

            if (IsPositionInRecessedTrench(pos, ignoreRoot))
                return false;

            return true;
        }

        private static bool TryValidateLeewardCandidateGround(
            Vector3 currentPos,
            Vector3 candidateXZ,
            Vector3 threatDir,
            Transform ignoreRoot,
            bool currentIsOutdoor,
            out Vector3 validPos,
            bool blockTrenchClimbOut = false)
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
            if (blockTrenchClimbOut && candidatePos.y - currentPos.y > 0.45f)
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
            bool blockTrenchClimb = currentIsOutdoor && IsPositionInRecessedTrench(currentPos, ignoreRoot);
            int obsMask = AiCore.GetMovementObstacleMask();

            // 1. Direct Leeward Step-Behind for walls, sandbag parapets, fences, and earthen berms up to 2.85m thick
            Vector3 probeOrigin = rearWallPoint - threatDir * 3.15f;
            if (Physics.Raycast(probeOrigin, threatDir, out RaycastHit backFaceHit, 3.10f, obsMask, QueryTriggerInteraction.Ignore))
            {
                float wallThickness = Vector3.Distance(rearWallPoint, backFaceHit.point);
                if (wallThickness >= 0.03f && wallThickness <= 2.85f)
                {
                    Vector3 candidateXZ = backFaceHit.point - threatDir * 0.85f;
                    if (TryValidateLeewardCandidateGround(currentPos, candidateXZ, threatDir, ignoreRoot, currentIsOutdoor, out shelteredPos, blockTrenchClimb))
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
                    if (TryValidateLeewardCandidateGround(currentPos, wrapXZ, threatDir, ignoreRoot, currentIsOutdoor, out shelteredPos, blockTrenchClimb))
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
                bipH.Stance.ConsecutiveProneBipodFails = 0;
                bipH.Stance.BipodProneHoldUntil = 0f;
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

            float maxDeployAngle = isOnBridge ? 36f : 28f;
            if (soldier.isInBodyAnimation || AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in targetPos, in myPos)) > maxDeployAngle)
            {
                bipH.Stance.NextBipodDeployCheckTime = now + 0.40f;
                return;
            }

            if (!soldier.CanStartBipodDeploy())
            {
                bipH.Stance.NextBipodDeployCheckTime = now + 0.45f;
                return;
            }

            bipH.Stance.NextBipodDeployCheckTime = now + 1.25f;

            if (soldier.m_pose != SoldierPose.Prone)
            {
                if (soldier.ScanBipodSurface(bip, out Vector3 curAnchor, out Collider curSupport) && AiCore.IsUnityAlive(curSupport))
                {
                    SetBotPose(ai, soldier, soldier.m_pose, priority: SoldierStancePriority.TacticalCoverOrCombat);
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
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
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

                if (foundStandMount &&
                    now >= bipH.Stance.PostDuckCrouchFloorUntil &&
                    now >= bipH.Stance.PoseLockUntil)
                {
                    SetBotPose(ai, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.OutOfCombatStand);
                    if (soldier.m_pose == SoldierPose.Idle)
                    {
                        bipH.Stance.BipodStandUntil = now + 4.5f;
                        bipH.Stance.NextStanceDropAllowed = now + 4.5f;
                        bipH.Stance.NoProneUntil = now + 10.0f;
                        soldier.StartCoroutine(soldier.RetryBipodDeployAfterStanding());
                        BipodsDeployed++;
                    }
                    return;
                }
            }

            bool canTryProneBipod = now >= bipH.Stance.NoProneUntil &&
                                    !soldier.IsOnCover() &&
                                    !soldier.IsTowardWall();

            if (dist > 11.5f && canTryProneBipod &&
                HasClearLineOfFireFromProne(soldier, targetPos, dist, bipTargetIsVeh))
            {
                if (soldier.m_pose == SoldierPose.Prone)
                {
                    soldier.BipodCheck(true);
                    if (soldier.UsingBipod())
                    {
                        bipH.Stance.ConsecutiveProneBipodFails = 0;
                        bipH.Stance.BipodProneHoldUntil = 0f;
                        BipodsDeployed++;
                    }
                    else
                    {
                        CoverAndStancePolicy.EvaluateProneBipodRetryCooldown(
                            soldier.CanStartBipodDeploy(),
                            bipH.Stance.ConsecutiveProneBipodFails,
                            out float checkDelaySec,
                            out float noProneCooldownSec,
                            out byte nextFailCount);
                        bipH.Stance.NextBipodDeployCheckTime = now + checkDelaySec;
                        bipH.Stance.ConsecutiveProneBipodFails = nextFailCount;
                        if (noProneCooldownSec > 0f)
                        {
                            bipH.Stance.NoProneUntil = now + noProneCooldownSec;
                            bipH.Stance.BipodProneHoldUntil = 0f;
                        }
                        else
                        {
                            bipH.Stance.BipodProneHoldUntil = now + 1.8f;
                        }
                    }
                }
                else
                {
                    SetBotPose(ai, soldier, SoldierPose.Prone, priority: SoldierStancePriority.TacticalCoverOrCombat);
                    bipH.Stance.BipodProneHoldUntil = now + 2.4f;
                    bipH.Stance.NextBipodDeployCheckTime = now + 0.55f;
                }
            }
        }

    }
}
