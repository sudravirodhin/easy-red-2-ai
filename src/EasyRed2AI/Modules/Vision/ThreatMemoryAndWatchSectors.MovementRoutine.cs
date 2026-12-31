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
        internal static bool _inMovementRoutine;

        // =====================================================================
        // Corner-Pieing & Stationary Threat-Sector Gaze (SoldierAI.MovementRoutine)
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.MovementRoutine))]
        [NativeDetourTarget(typeof(SoldierAI), nameof(SoldierAI.MovementRoutine), typeof(float))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class SoldierAI_MovementRoutine_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeMovementRoutineDelegate(IntPtr selfPtr, float deltaTime, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeMovementRoutineDelegate _nativeDetourDelegate;
            private static NativeMovementRoutineDelegate _origMovementRoutine;

            public struct MovementRoutineState
            {
                public long ProfStart;
                public AiCore.SoldierFastHandles Handles;
                public AiCore.CachedDestKind DestKind;
                public bool PieHandled;
                public bool SkipPostfix;
                public bool RelaxedCarryBodyAnim;
                public float SavedStopBodyAnimEnd;
            }

            // Vanilla Soldier.CarryBody sets stopBodyAnim_end = Time.time + 100000f, which makes
            // SoldierAI.IsMoving() return false even though Soldier.Move exempts IsCarryingBody().
            private static void TryRelaxCarryBodyAnimForMovementRoutine(ref MovementRoutineState state)
            {
                if (state.Handles == null || !AiCore.IsUnityAlive(state.Handles.Ref))
                    return;

                Soldier s = state.Handles.Ref;
                float now = AiCore.FastTime;
                if (AiCore.IsCarryingBodyFast(s) && s.stopBodyAnim_end > now + 60.0f)
                {
                    state.SavedStopBodyAnimEnd = s.stopBodyAnim_end;
                    state.RelaxedCarryBodyAnim = true;
                    s.stopBodyAnim_end = now - 0.01f;
                }
            }

            private static void RestoreCarryBodyAnimAfterMovementRoutine(ref MovementRoutineState state)
            {
                if (!state.RelaxedCarryBodyAnim)
                    return;

                state.RelaxedCarryBodyAnim = false;
                if (state.Handles != null && AiCore.IsUnityAlive(state.Handles.Ref))
                {
                    Soldier s = state.Handles.Ref;
                    if (AiCore.IsCarryingBodyFast(s) && s.stopBodyAnim_end < state.SavedStopBodyAnimEnd)
                        s.stopBodyAnim_end = state.SavedStopBodyAnimEnd;
                }
            }

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<SoldierAI, NativeMovementRoutineDelegate>(
                    "NativeMethodInfoPtr_MovementRoutine_Private_Void_Single_0",
                    "MovementRoutine",
                    "System.Void",
                    NativeMovementRoutineDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origMovementRoutine,
                    "System.Single");
            }

            private static void NativeMovementRoutineDetour(IntPtr selfPtr, float deltaTime, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.Begin();
                _inMovementRoutine = true;
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero)
                    {
                        _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo);
                        return;
                    }

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAiPtr(selfPtr);
                    if (h == null || ReferenceEquals(h.Ai, null))
                    {
                        _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo);
                        return;
                    }

                    MovementRoutineState state = new MovementRoutineState { ProfStart = profStart };
                    if (EvaluateMovementRoutinePrefix(h, h.Ai, deltaTime, ref state))
                    {
                        TryRelaxCarryBodyAnimForMovementRoutine(ref state);
                        try
                        {
                            _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo);
                        }
                        finally
                        {
                            RestoreCarryBodyAnimAfterMovementRoutine(ref state);
                        }
                    }

                    EvaluateMovementRoutinePostfix(deltaTime, ref state);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("MovementRoutineDetour", ex);
                    try { _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo); } catch { }
                }
                finally
                {
                    _inMovementRoutine = false;
                    HitchProfiler.End(HitchBucket.MovementRoutine, profStart);
                }
            }

            private static void TryEnqueueAcousticUrgentWake(AiCore.SoldierFastHandles h, SoldierAI ai, float now)
            {
                if (h == null)
                    return;

                IntPtr visPtr = AiCore.GetRawVisibleTargetPtr(ai);
                if (visPtr != IntPtr.Zero && ai.distFromTarget <= 16.0f)
                    return;

                if (now >= h.Vision.LastProximityWakeTime + 0.65f || now < h.Vision.LastProximityWakeTime)
                {
                    AiCore.EnqueueUrgentUnderFireWake(h, now + 0.10f);
                    h.Vision.LastProximityWakeTime = now;
                    if (visPtr != IntPtr.Zero)
                        AiCore.TotalCqbTargetSwitchWakes++;
                }
            }

            public static bool Prefix(SoldierAI __instance, float __0, out MovementRoutineState __state)
            {
                _inMovementRoutine = true;
                __state = new MovementRoutineState { ProfStart = HitchProfiler.Begin() };
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    bool runOrig = EvaluateMovementRoutinePrefix(h, __instance, __0, ref __state);
                    if (runOrig)
                        TryRelaxCarryBodyAnimForMovementRoutine(ref __state);
                    return runOrig;
                }
                catch { }
                return true;
            }

            private static bool EvaluateMovementRoutinePrefix(
                AiCore.SoldierFastHandles h,
                SoldierAI __instance,
                float __0,
                ref MovementRoutineState __state)
            {
                try
                {
                    if (!AiCore.IsLocallyOwnedBot(h) || ModCompat.IsExternalRescueBot(h.Ref))
                        return true;

                    __state.Handles = h;
                    Soldier soldier = h.Ref;
                    float throwNow = AiCore.FastTime;
                    if (!AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                        !AiCore.HasSurrendedFast(soldier) &&
                        !AiCore.IsCarriedFast(soldier))
                    {
                        if (SoldierOrderArbiter.GetActivePriority(in h.OrderLease, throwNow) >= SoldierOrderPriority.GrenadeEvade)
                        {
                            h.HasQueuedThrow = false;
                            h.QueuedThrowItem = null;
                        }
                        else if (h.HasQueuedThrow)
                        {
                            if (throwNow > h.QueuedThrowDeadline || !soldier.IsAlive || soldier.IsInjured)
                            {
                                h.HasQueuedThrow = false;
                                h.QueuedThrowItem = null;
                            }
                            else
                            {
                                __state.PieHandled = true;
                                if (__instance.IsMoving())
                                    __instance.Stop(false);
                                soldier.StopMove(soldier.m_pose, __0);
                                AiCore.RotateBodyWithoutRaisingGun(soldier, h.Combat.PendingThrowFaceDir, __0, 420f, unwindTorsoTwist: true);

                                if (soldier.stopBodyAnim_end <= throwNow &&
                                    AiCore.HorizontalAngleToDirection(soldier, h.Combat.PendingThrowFaceDir) <= 28.0f)
                                {
                                    Soldier_Throw_Patch.ExecuteQueuedThrowNow(soldier, h);
                                }
                                return false;
                            }
                        }
                        else if (throwNow < h.Combat.PendingThrowFaceUntil &&
                                 AiCore.IsInHandsAnimationFast(soldier, throwNow) &&
                                 AiCore.VecSqrMag(in h.Combat.PendingThrowFaceDir) > 0.01f)
                        {
                            __state.PieHandled = true;
                            if (__instance.IsMoving())
                                __instance.Stop(false);
                            soldier.StopMove(soldier.m_pose, __0);
                            AiCore.RotateBodyWithoutRaisingGun(soldier, h.Combat.PendingThrowFaceDir, __0, 420f, unwindTorsoTwist: true);
                            return false;
                        }
                    }

                    int frameCount = AiCore.FastFrameCount;
                    if (h.Vision.LastMovementRoutineRenderFrame == frameCount && frameCount > 0)
                    {
                        __state.SkipPostfix = true;
                        float catchUpNow = AiCore.FastTime;
                        bool catchUpCanMove =
                            Logic.GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation(
                                AiCore.HasPathFast(__instance),
                                AiCore.IsMovingFast(h, __instance, catchUpNow)) &&
                            !AiCore.IsInBodyAnimationFast(soldier, catchUpNow) &&
                            !AiCore.IsCarriedFast(soldier) &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                            !AiCore.HasSurrendedFast(soldier);
                        if (!catchUpCanMove && h.Vision.LastMovementRoutineCatchUpMode != 0)
                        {
                            h.Vision.LastMovementRoutineCatchUpMode = 0;
                            return true;
                        }

                        switch (h.Vision.LastMovementRoutineCatchUpMode)
                        {
                            case 1:
                                __state.PieHandled = true;
                                soldier.SetGunTriggerPressed(false);
                                __instance.MoveOptimized(true, __0);
                                return false;
                            case 2:
                                __state.PieHandled = true;
                                soldier.SetGunTriggerPressed(false);
                                __instance.MoveOptimized(false, __0);
                                return false;
                            case 3:
                                __state.PieHandled = true;
                                soldier.SetGunTriggerPressed(false);
                                __instance.MoveFPSOptimized(0.88f, __0);
                                soldier.RotateToward(h.Vision.CornerPie.PieLookDir, __0);
                                return false;
                            case 4:
                                __state.PieHandled = true;
                                __instance.MoveFPSOptimized(1.0f, __0);
                                if (AiCore.VecSqrMag(in h.Combat.PointBlankFaceDir) > 0.01f)
                                    AiCore.RotateSoldierClamped(soldier, h.Combat.PointBlankFaceDir, __0 * 1.8f, 360f);
                                return false;
                            case 5:
                                __state.PieHandled = true;
                                __instance.MoveFPSOptimized(h.Combat.MovingFireSpeedMult, __0);
                                if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) && AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero)
                                    __instance.RotateAndFireToward(h.Combat.MovingFireTargetPos, __0);
                                return false;
                            default:
                                return true;
                        }
                    }

                    h.Vision.LastMovementRoutineRenderFrame = frameCount;
                    h.Vision.LastMovementRoutineCatchUpMode = 0;

                    AiCore.CachedDestKind destKind = AiCore.ResolveTargetDestination(h);
                    __state.DestKind = destKind;

                    // Tank Crew Repair Priority: while assigned to a VehicleRepairTask, keep allowFireAtEnemy false
                    // (unless an enemy is point-blank <= 6.0m) so the crewman sprints to the sheltered hull side and
                    // repairs immediately without stopping to duel with a pistol/SMG!
                    if (ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) &&
                        destKind == AiCore.CachedDestKind.VehicleRepair)
                    {
                        bool pointBlankSelfDefense = AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                                                     __instance.distFromTarget > 0.1f &&
                                                     __instance.distFromTarget <= 6.0f;
                        if (!pointBlankSelfDefense)
                        {
                            __instance.allowFireAtEnemy = false;
                            __instance.shotFiresEnd = 0f;
                            soldier.SetGunTriggerPressed(false);
                        }
                    }

                    float now = AiCore.FastTime;
                    if (AiCore.IsCarriedFast(soldier) ||
                        AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                        AiCore.HasHeldMortarCached(h, __instance, now) ||
                        AiCore.HasSurrendedFast(soldier))
                    {
                        return true;
                    }

                    Vector3 myPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, frameCount) : AiCore.VecZero;
                    bool hasActiveEscapeMove = HasActiveEscapeOrMoveIntent(__instance, soldier, h, now);
                    bool hasValidPath = AiCore.HasPathFast(__instance);
                    bool isMovingNow = AiCore.IsMovingFast(h, __instance, now);
                    bool canTranslateNow = Logic.GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation(hasValidPath, isMovingNow);

                    if (__instance.actualPose == SoldierPose.Prone && hasActiveEscapeMove)
                    {
                        __instance.actualPose = SoldierPose.Crouch;
                    }

                    if (!isMovingNow && !hasActiveEscapeMove)
                    {
                        // Native MovementRoutine (0x18055D4BD) skips RotateAndFireToward even when stationary if moveLookingTarget is false!
                        if (AiCore.HasEnemyAndCanFireAtHimFast(__instance))
                        {
                            bool statSupSlow = AiCore.HasMovementsSlowedFast(soldier, now);
                            if (!statSupSlow ||
                                (__instance.distFromTarget <= 8.0f &&
                                 VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, __instance.distFromTarget) != CloseAmbushSuppressionResponse.None))
                            {
                                if (statSupSlow && soldier.suppress_time_end > now)
                                    soldier.suppress_time_end = 0f;
                                __instance.moveLookingTarget = true;
                            }
                        }

                        // Frame-1 Kneel on Committed Firing Halt (don't wait ~0.8s for next SequentialUpdate tick)
                        if (IsInCommittedFiringHalt(h.Ptr, now) &&
                            soldier.m_pose == SoldierPose.Idle &&
                            !soldier.isInBodyAnimation &&
                            !AiCore.UsingBipodFast(soldier) &&
                            !AiCore.IsBipodTransitioningFast(soldier))
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        }

                        return true;
                    }

                    // --- Moving Branch (IsMoving == true) ---
                    if (AiCore.IsInBodyAnimationFast(soldier, now) ||
                        AiCore.UsingBipodFast(soldier) ||
                        AiCore.IsBipodTransitioningFast(soldier))
                    {
                        return true;
                    }

                    Vector3 endpoint = GetCachedMoveEndpoint(h, __instance, soldier, out int nodesCount);
                    float remDistSq = AiCore.IsUnityAlive(h.Tr) ? AiCore.VecDistSq(in endpoint, in myPos) : 100f;

                    // Priority live-grenade sprint escape: exclusive control, blind to enemies, immediate escape heading,
                    // crisp turnaround pivot (drop sprint on >55 deg turns), and brace once at safe distance.
                    if (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex &&
                        now < h.MoveOverride.ExpireTime)
                    {
                        ClearCombatTargetingForGrenadeEscape(__instance, soldier, h);

                        Vector3 toEsc = AiCore.Vec3(h.MoveOverride.Dest.x - myPos.x, 0f, h.MoveOverride.Dest.z - myPos.z);
                        float escDistSq = AiCore.VecSqrMag(in toEsc);
                        bool bracedAtEsc = Logic.GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(
                            escDistSq,
                            AiCore.Abs(h.MoveOverride.Dest.y - myPos.y),
                            h.Combat.GrenadeBracingAtEscape);
                        h.Combat.GrenadeBracingAtEscape = bracedAtEsc;
                        if (!bracedAtEsc)
                        {
                            if (soldier.m_pose != SoldierPose.Idle)
                                SetBotPose(__instance, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.EmergencyReflex);

                            if (!canTranslateNow)
                            {
                                if (escDistSq > 0.0025f)
                                {
                                    Vector3 pivotDir = AiCore.VecScale(in toEsc, 1f / AiCore.Sqrt(escDistSq));
                                    AiCore.RotateSoldierClamped(soldier, pivotDir, __0, 540f);
                                }
                                __state.PieHandled = true;
                                h.Vision.LastMovementRoutineCatchUpMode = 0;
                                soldier.StopMove(soldier.m_pose, __0);
                                return false;
                            }

                            float escDist = AiCore.Sqrt(escDistSq);
                            Vector3 horizSteerDir = __instance.dir;
                            horizSteerDir.y = 0f;
                            if (AiCore.VecSqrMag(in horizSteerDir) < 0.01f)
                            {
                                horizSteerDir = AiCore.VecScale(in toEsc, 1f / escDist);
                            }

                            float turnDeg = 0f;
                            if (AiCore.IsUnityAlive(h.Tr))
                            {
                                Vector3 fwd = AiCore.GetCachedForward(h, frameCount);
                                fwd.y = 0f;
                                if (AiCore.VecSqrMag(in fwd) > 0.01f && AiCore.VecSqrMag(in horizSteerDir) > 0.01f)
                                    turnDeg = AiCore.VecAngle(in fwd, in horizSteerDir);
                            }

                            if (turnDeg > 55.0f)
                                AiCore.RotateSoldierClamped(soldier, horizSteerDir, __0, 540f);

                            bool shouldSprint = Logic.GrenadeAvoidancePolicy.ShouldSprintDuringGrenadeEscape(turnDeg, escDist);
                            __state.PieHandled = true;
                            h.Vision.LastMovementRoutineCatchUpMode = shouldSprint ? (byte)1 : (byte)2;
                            __instance.MoveOptimized(shouldSprint, __0);
                            return false;
                        }

                        if (__instance.IsMoving())
                            __instance.Stop(false);
                        SoldierPose bracePose = (h.Combat.GrenadeBraceProne &&
                                                 !(VisionConfig.EnableBridgeCrossingDiscipline.Value && AiCore.IsOnBridgeOrNarrowCrossing(myPos)))
                            ? SoldierPose.Prone
                            : SoldierPose.Crouch;
                        if (soldier.m_pose != bracePose)
                            SetBotPose(__instance, soldier, bracePose, true, priority: SoldierStancePriority.EmergencyReflex);
                        __state.PieHandled = true;
                        h.Vision.LastMovementRoutineCatchUpMode = 0;
                        soldier.StopMove(soldier.m_pose, __0);
                        return false;
                    }
                    else if (h.Combat.GrenadeBracingAtEscape)
                    {
                        h.Combat.GrenadeBracingAtEscape = false;
                    }

                    // Yield/Hold-Short for actively firing or mounted friendly player sightline
                    if (now < h.Combat.PlayerFireLaneHoldUntil &&
                        !AiCore.IsChargingFast(h, now) &&
                        !soldier.isBleeding &&
                        !hasActiveEscapeMove &&
                        !AiCore.IsCarryingBodyFast(soldier))
                    {
                        if (__instance.IsMoving())
                            __instance.Stop(false);
                        if (soldier.m_pose == SoldierPose.Idle && AiCore.CanBotChangePoseAutonomously(soldier))
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        soldier.StopMove(soldier.m_pose, __0);
                        __state.PieHandled = true;
                        h.Vision.LastMovementRoutineCatchUpMode = 0;
                        return false;
                    }

                    bool isChargingMoveFire = AiCore.IsChargingFast(h, now);
                    bool isBayonetCharging = AiCore.IsBayonetChargingFast(soldier);
                    bool seekingCoverOrFallback = IsBotSeekingCoverOrFallback(h, destKind, now);

                    // Frame-1 Prone-Crawl Recovery: never keep belly-crawling while moving once hands/bandage lock ends.
                    // Lift straight to Idle (or Crouch for short shifts, reloads, repair, stealth, or < 0.8m overhangs).
                    if (soldier.m_pose == SoldierPose.Prone)
                    {
                        bool intentionalBandageHold =
                            now < h.Stance.BandageLowPoseUntil &&
                            (soldier.isBleeding || soldier.stopHandsAnim_end > now) &&
                            !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime) &&
                            !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now < h.MoveOverride.ExpireTime);
                        if (intentionalBandageHold)
                        {
                            __instance.Stop(true);
                            return true;
                        }

                        if ((AiCore.HasPathFast(__instance) || __instance.moveDirectlyToward_end > now || hasActiveEscapeMove) &&
                            now >= h.Stance.NextStandLiftAttemptTime)
                        {
                            if (now < soldier.stopHandsAnim_end)
                            {
                                __instance.actualPose = SoldierPose.Crouch;
                                h.Stance.NextStandLiftAttemptTime = soldier.stopHandsAnim_end;
                                if (now < h.Stance.BandageLowPoseUntil &&
                                    !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime))
                                {
                                    __instance.Stop(false);
                                    return true;
                                }
                            }
                            else
                            {
                                bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);

                                SoldierPose desiredMovePose = (destKind == AiCore.CachedDestKind.VehicleRepair ||
                                                               AiCore.IsReloadingFast(soldier) ||
                                                               AiCore.IsInHandsAnimationFast(soldier, now))
                                    ? SoldierPose.Crouch
                                    : GetDesiredMovingPose(__instance, soldier, remDistSq, AiCore.GetSuppressionFast(soldier), stealthCrouch);
                                SetBotPose(__instance, soldier, desiredMovePose, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                            }
                        }
                    }
                    // Frame-1 Rise from Crouch to Upright Sprint when starting or resuming a bound (eliminates 0.8s crouch-waddle lag)
                    else if (CoverAndStancePolicy.ShouldRiseFromCrouchOnMoveStart(
                                 remDistSq,
                                 AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                                 !seekingCoverOrFallback &&
                                 !isChargingMoveFire &&
                                 __instance.distFromTarget > 0.1f &&
                                 __instance.distFromTarget <= 14.0f,
                                 isChargingMoveFire) &&
                             destKind != AiCore.CachedDestKind.VehicleRepair &&
                             !__instance.knifeCharge &&
                             (AiCore.HasPathFast(__instance) || __instance.moveDirectlyToward_end > now) &&
                             now >= h.Stance.StanceDropHoldFireUntil &&
                             now >= h.Stance.NextStandLiftAttemptTime &&
                             now >= h.Stance.CombatCrouchLockUntil &&
                             now >= h.Stance.PostDuckCrouchFloorUntil &&
                             now >= h.Stance.PoseLockUntil &&
                             now >= h.Combat.NextFriendlyStepAsideTime &&
                             (soldier.m_pose != SoldierPose.Idle || __instance.actualPose != SoldierPose.Idle) &&
                             !AiCore.IsInHandsAnimationFast(soldier, now) &&
                             !AiCore.IsReloadingFast(soldier))
                    {
                        bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);
                        if (GetDesiredMovingPose(__instance, soldier, remDistSq, AiCore.GetSuppressionFast(soldier), stealthCrouch) == SoldierPose.Idle)
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Idle, false, priority: SoldierStancePriority.OutOfCombatStand);
                        }
                    }

                    if (!canTranslateNow)
                        return true;

                    if (__instance.moveDirectlyToward_end > now)
                    {
                        float moveTargetDist = __instance.distFromTarget;
                        if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                            soldier.m_pose != SoldierPose.Prone &&
                            AiCore.IsUnityAlive(h.Tr) &&
                            AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 mdEnemyPos))
                        {
                            bool mdSupSlow = AiCore.HasMovementsSlowedFast(soldier, now);
                            bool mdCanMoveFire = !mdSupSlow;
                            bool mdSnapshotPause = false;
                            if (mdSupSlow && moveTargetDist <= 8.0f)
                            {
                                var mdAmb = VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, moveTargetDist);
                                if (mdAmb != CloseAmbushSuppressionResponse.None)
                                {
                                    if (soldier.suppress_time_end > now)
                                        soldier.suppress_time_end = 0f;
                                    mdCanMoveFire = mdAmb == CloseAmbushSuppressionResponse.SmgReturnFireMoving;
                                    mdSnapshotPause = mdAmb == CloseAmbushSuppressionResponse.RiflePauseSnapshot;
                                }
                            }
                            if (mdCanMoveFire || mdSnapshotPause)
                            {
                                Vector3 mdFwd = __instance.dir;
                                mdFwd.y = 0f;
                                if (AiCore.VecSqrMag(in mdFwd) < 0.01f)
                                {
                                    mdFwd = AiCore.GetCachedForward(h, frameCount);
                                    mdFwd.y = 0f;
                                }
                                Vector3 toMdEnemy = AiCore.Vec3(mdEnemyPos.x - myPos.x, 0f, mdEnemyPos.z - myPos.z);
                                float mdDistSq = AiCore.VecSqrMag(in toMdEnemy);
                                if (mdDistSq > 0.01f && mdDistSq <= 16.0f * 16.0f &&
                                    AiCore.VecSqrMag(in mdFwd) > 0.01f)
                                {
                                    float mdAngle = AiCore.VecAngle(in mdFwd, in toMdEnemy);
                                    bool useMdSnapshot = mdSnapshotPause && mdDistSq <= 14.0f * 14.0f && mdAngle <= 78f;
                                    bool useMdStrafe = !mdSnapshotPause && !isBayonetCharging && CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(
                                        mdAngle,
                                        mdDistSq,
                                        IsCloseAssaultWeaponFast(soldier),
                                        isChargingMoveFire,
                                        seekingCoverOrFallback);
                                    if (useMdSnapshot || useMdStrafe)
                                    {
                                        __instance.moveLookingTarget = true;
                                        if (useMdSnapshot)
                                        {
                                            if (__instance.IsMoving())
                                                __instance.Stop(false);
                                            soldier.StopMove(soldier.m_pose, __0);
                                            __instance.RotateAndFireToward(mdEnemyPos, __0);
                                            return false;
                                        }
                                        h.Combat.MovingFireSpeedMult = 0.72f;
                                        h.Combat.MovingFireTargetPos = mdEnemyPos;
                                        h.Vision.LastMovementRoutineCatchUpMode = 5;
                                        __state.PieHandled = true;
                                        __instance.MoveFPSOptimized(0.72f, __0);
                                        __instance.RotateAndFireToward(mdEnemyPos, __0);
                                        return false;
                                    }
                                }
                            }
                        }

                        if (VisionConfig.EnablePointBlankMelee.Value &&
                            !isBayonetCharging &&
                            (now < h.Combat.PointBlankFaceUntil || __instance.knifeCharge) &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                            soldier.m_pose != SoldierPose.Prone &&
                            AiCore.IsUnityAlive(h.Tr))
                        {
                            Soldier pbEnemy = h.Combat.CachedMeleeEnemy;
                            if (!AiCore.IsUnityAlive(pbEnemy) || AiCore.IsSoldierNonCombatantOrSurrendered(pbEnemy))
                            {
                                IntPtr pbVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                                pbEnemy = (pbVisPtr != IntPtr.Zero &&
                                           AiCore.TryResolveSpottableByPtr(pbVisPtr, out AiCore.SoldierFastHandles pbVisSolH, out _, out _) &&
                                           pbVisSolH != null)
                                    ? pbVisSolH.Ref
                                    : null;
                            }

                            if (AiCore.IsUnityAlive(pbEnemy) && !AiCore.IsSoldierNonCombatantOrSurrendered(pbEnemy))
                            {
                                AiCore.SoldierFastHandles pbH = AiCore.GetOrCreateSoldierHandles(pbEnemy);
                                Vector3 pbEnemyPos = (pbH != null && AiCore.IsUnityAlive(pbH.Tr)) ? AiCore.GetCachedPosition(pbH, frameCount) : AiCore.FastGetPosition(pbEnemy.transform);
                                Vector3 toPb = AiCore.Vec3(pbEnemyPos.x - myPos.x, 0f, pbEnemyPos.z - myPos.z);
                                float pbDistSq = AiCore.VecSqrMag(in toPb);
                                if (pbDistSq > 0.01f && pbDistSq <= 5.2f * 5.2f)
                                {
                                    Vector3 faceDir = AiCore.VecScale(in toPb, 1f / AiCore.Sqrt(pbDistSq));
                                    __state.PieHandled = true;
                                    h.Vision.LastMovementRoutineCatchUpMode = 4;
                                    h.Combat.PointBlankFaceDir = faceDir;
                                    __instance.MoveFPSOptimized(1.0f, __0);
                                    if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) && AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero)
                                        __instance.RotateAndFireToward(pbEnemyPos, __0);
                                    else
                                        AiCore.RotateSoldierClamped(soldier, faceDir, __0 * 1.8f, 360f);
                                    return false;
                                }
                            }
                        }
                        return true;
                    }

                    // Permit moving CQB fire inside a forward assault cone (<= 40 deg rifles/MGs, <= 52 deg SMGs/shotguns/charging),
                    // suppressed while actively seeking cover, repositioning, or falling back.
                    if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                        soldier.m_pose != SoldierPose.Prone &&
                        AiCore.IsUnityAlive(h.Tr) &&
                        AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 cqbPos))
                    {
                        bool cqbSupSlow = AiCore.HasMovementsSlowedFast(soldier, now);
                        bool cqbCanMoveFire = !cqbSupSlow;
                        bool cqbSnapshotPause = false;
                        if (cqbSupSlow && __instance.distFromTarget <= 8.0f)
                        {
                            var cqbAmb = VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, __instance.distFromTarget);
                            if (cqbAmb != CloseAmbushSuppressionResponse.None)
                            {
                                if (soldier.suppress_time_end > now)
                                    soldier.suppress_time_end = 0f;
                                cqbCanMoveFire = cqbAmb == CloseAmbushSuppressionResponse.SmgReturnFireMoving;
                                cqbSnapshotPause = cqbAmb == CloseAmbushSuppressionResponse.RiflePauseSnapshot;
                            }
                        }
                        if (cqbCanMoveFire || cqbSnapshotPause)
                        {
                            Vector3 toCqb = AiCore.Vec3(cqbPos.x - myPos.x, 0f, cqbPos.z - myPos.z);
                            float cqbDistSq = AiCore.VecSqrMag(in toCqb);
                            if (cqbDistSq > 0.01f && cqbDistSq <= 16.0f * 16.0f)
                            {
                                Vector3 fwdRef = __instance.dir;
                                fwdRef.y = 0f;
                                if (AiCore.VecSqrMag(in fwdRef) < 0.01f)
                                {
                                    fwdRef = AiCore.GetCachedForward(h, frameCount);
                                    fwdRef.y = 0f;
                                }

                                if (AiCore.VecSqrMag(in fwdRef) > 0.01f)
                                {
                                    float cqbAngle = AiCore.VecAngle(in fwdRef, in toCqb);
                                    bool useCqbSnapshot = cqbSnapshotPause && cqbDistSq <= 14.0f * 14.0f && cqbAngle <= 78f;
                                    bool useCqbStrafe = !cqbSnapshotPause && !isBayonetCharging && CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(
                                        cqbAngle,
                                        cqbDistSq,
                                        IsCloseAssaultWeaponFast(soldier),
                                        isChargingMoveFire,
                                        seekingCoverOrFallback);
                                    if (useCqbSnapshot || useCqbStrafe)
                                    {
                                        __instance.moveLookingTarget = true;
                                        if (useCqbSnapshot)
                                        {
                                            if (__instance.IsMoving())
                                                __instance.Stop(false);
                                            soldier.StopMove(soldier.m_pose, __0);
                                            __instance.RotateAndFireToward(cqbPos, __0);
                                            return false;
                                        }
                                        float spdMult = isChargingMoveFire ? 1.0f : 0.72f;
                                        h.Combat.MovingFireSpeedMult = spdMult;
                                        h.Combat.MovingFireTargetPos = cqbPos;
                                        h.Vision.LastMovementRoutineCatchUpMode = 5;
                                        __state.PieHandled = true;
                                        __instance.MoveFPSOptimized(spdMult, __0);
                                        __instance.RotateAndFireToward(cqbPos, __0);
                                        return false;
                                    }
                                }
                            }
                        }
                    }

                    // Clear stale moveLookingTarget when moving away from enemies so TPS animator never slides backward.
                    if (__instance.moveLookingTarget)
                        __instance.moveLookingTarget = false;

                    if (VisionConfig.EnableThreatSectorConcentration.Value &&
                        !AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                        !isChargingMoveFire &&
                        !seekingCoverOrFallback &&
                        now >= h.Vision.UnderFireUntil &&
                        !AiCore.IsCarryingBodyFast(soldier) &&
                        !soldier.isTowardWallTps &&
                        soldier.m_pose != SoldierPose.Prone &&
                        !h.Goap.Plan.IsEvacuatingBailedCrew &&
                        !IsInIndividualOrGoapFallback(h.Ptr, now) &&
                        TryGetActiveCornerPieDirection(__instance, h, out Vector3 pieDir, out bool raiseRifle) &&
                        raiseRifle)
                    {
                        __state.PieHandled = true;
                        h.Vision.LastMovementRoutineCatchUpMode = 3;
                        soldier.SetGunTriggerPressed(false);
                        __instance.MoveFPSOptimized(0.88f, __0);
                        soldier.RotateToward(pieDir, __0);
                        return false;
                    }

                    bool activeStealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);
                    if (activeStealthCrouch && remDistSq > 1.65f * 1.65f && !AiCore.IsCarryingBodyFast(soldier))
                    {
                        __state.PieHandled = true;
                        soldier.SetGunTriggerPressed(false);
                        if (soldier.m_pose == SoldierPose.Idle || __instance.actualPose == SoldierPose.Idle)
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, false, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        h.Vision.LastMovementRoutineCatchUpMode = 2;
                        __instance.MoveOptimized(false, __0);
                        return false;
                    }

                    // Committed Forward Bound: bypass vanilla's 2.0s ShouldLookTargetWhileMoving FPS strafe-shoot parity,
                    // vanilla's dist <= 60m sprint=false casual firefight stroll, and vanilla's NodesCount == 1 long slow-walk,
                    // while letting vanilla's MoveFPSOptimized settle smoothly inside 1.65m of the final endpoint and
                    // dropping sprint during sharp (>55 deg) turns so bots do not orbit waypoints.
                    // Do NOT suppress close-range visible enemies or active incoming fire from the side/rear.
                    if (remDistSq > 1.65f * 1.65f &&
                        !AiCore.IsCarryingBodyFast(soldier))
                    {
                        IntPtr rawVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                        bool hasFireableVis = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                        bool hasVisTarget = hasFireableVis || rawVisPtr != IntPtr.Zero;
                        bool underFireFromVis = now < h.Vision.UnderFireUntil &&
                                                h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                                h.Vision.UnderFireAttackerPtr == rawVisPtr;
                        bool allowBoundSuppress = CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(
                            hasVisTarget,
                            __instance.distFromTarget,
                            seekingCoverOrFallback,
                            underFireFromVis);
                        if (!allowBoundSuppress)
                        {
                            if (hasFireableVis &&
                                soldier.m_pose != SoldierPose.Prone &&
                                !AiCore.HasMovementsSlowedFast(soldier, now) &&
                                AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 closeSidePos))
                            {
                                __instance.moveDirectlyToward_end = 0f;
                                if (__instance.IsMoving())
                                    __instance.Stop(false);
                                soldier.StopMove(soldier.m_pose, __0);
                                __instance.moveLookingTarget = true;
                                __instance.RotateAndFireToward(closeSidePos, __0);
                                return false;
                            }
                        }
                        else if ((hasVisTarget || nodesCount == 1) &&
                                 !(now < h.Vision.UnderFireUntil && !hasVisTarget))
                        {
                            __state.PieHandled = true;
                            soldier.SetGunTriggerPressed(false);
                            bool sharpTurn = false;
                            if (AiCore.IsUnityAlive(h.Tr))
                            {
                                Vector3 steerDir = __instance.dir;
                                steerDir.y = 0f;
                                if (AiCore.VecSqrMag(in steerDir) < 0.01f)
                                {
                                    steerDir = AiCore.Vec3(endpoint.x - myPos.x, 0f, endpoint.z - myPos.z);
                                }
                                Vector3 fwd = AiCore.GetCachedForward(h, frameCount);
                                fwd.y = 0f;
                                if (AiCore.VecSqrMag(in steerDir) > 0.01f && AiCore.VecSqrMag(in fwd) > 0.01f)
                                {
                                    sharpTurn = AiCore.VecAngle(in fwd, in steerDir) > 55.0f;
                                }
                            }
                            bool shouldSprint = soldier.m_pose != SoldierPose.Prone &&
                                                !AiCore.IsStealthFast(h, now) &&
                                                !activeStealthCrouch &&
                                                !sharpTurn;
                            h.Vision.LastMovementRoutineCatchUpMode = shouldSprint ? (byte)1 : (byte)2;
                            __instance.MoveOptimized(shouldSprint, __0);
                            return false;
                        }
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(SoldierAI __instance, float __0, MovementRoutineState __state)
            {
                try
                {
                    RestoreCarryBodyAnimAfterMovementRoutine(ref __state);
                    EvaluateMovementRoutinePostfix(__0, ref __state);
                }
                catch { }
                finally
                {
                    RestoreCarryBodyAnimAfterMovementRoutine(ref __state);
                    _inMovementRoutine = false;
                    HitchProfiler.End(HitchBucket.MovementRoutine, __state.ProfStart);
                }
            }

            private static void EvaluateMovementRoutinePostfix(float __0, ref MovementRoutineState __state)
            {
                try
                {
                    AiCore.SoldierFastHandles h = __state.Handles;
                    if (h == null || __state.SkipPostfix)
                        return;

                    SoldierAI __instance = h.Ai;
                    if (ReferenceEquals(__instance, null))
                        return;

                    Soldier soldier = h.Ref;
                    IntPtr ptr = h.Ptr;

                    float now = AiCore.FastTime;
                    int frame = AiCore.FastFrameCount;
                    if (now < h.Combat.PendingThrowFaceUntil &&
                        AiCore.VecSqrMag(in h.Combat.PendingThrowFaceDir) > 0.01f &&
                        !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                        !AiCore.HasSurrendedFast(soldier) &&
                        !AiCore.IsCarriedFast(soldier))
                    {
                        AiCore.RotateBodyWithoutRaisingGun(soldier, h.Combat.PendingThrowFaceDir, __0, 420f, unwindTorsoTwist: true);
                        if (AiCore.IsInHandsAnimationFast(soldier, now))
                        {
                            h.Vision.IsTurningToWatchSector = false;
                            return;
                        }
                    }

                    if (__state.PieHandled)
                        return;

                    bool isMovingNow = AiCore.IsMovingFast(h, __instance, now);
                    if (isMovingNow)
                    {
                        h.Vision.WasMovingLastWatchTick = true;
                        if (__state.DestKind != AiCore.CachedDestKind.VehicleRepair &&
                            __state.DestKind != AiCore.CachedDestKind.MedicHeal &&
                            !AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                            !AiCore.HasHeldMortarCached(h, __instance, now) &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                            !AiCore.UsingBipodFast(soldier) &&
                            !AiCore.IsBipodTransitioningFast(soldier) &&
                            !AiCore.IsInBodyAnimationFast(soldier, now) &&
                            !AiCore.IsInHandsAnimationFast(soldier, now) &&
                            !AiCore.HasSurrendedFast(soldier) &&
                            !AiCore.IsCarriedFast(soldier) &&
                            !AiCore.IsCarryingBodyFast(soldier))
                        {
                            Vector3 reflexDir = AiCore.VecZero;
                            bool hasReflexDir = false;
                            Vector3 obsPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, frame) : AiCore.VecZero;
                            if (now < h.Vision.UnderFireUntil)
                            {
                                Vector3 ufPos = AiCore.TryGetSpottableCenter(h.Vision.UnderFireAttacker, out Vector3 liveUfPos)
                                    ? liveUfPos
                                    : h.Vision.UnderFireFromPos;
                                Vector3 toUf = AiCore.Vec3(ufPos.x - obsPos.x, 0f, ufPos.z - obsPos.z);
                                float ufSq = AiCore.VecSqrMag(in toUf);
                                if (ufSq > 0.04f)
                                {
                                    reflexDir = AiCore.VecScale(in toUf, 1f / AiCore.Sqrt(ufSq));
                                    hasReflexDir = true;
                                }
                            }
                            else if (now >= h.Vision.StationaryWatch.NextEvalTime)
                            {
                                h.Vision.StationaryWatch.NextEvalTime = now + 0.32f;
                                string obsFac = AiCore.GetCachedFaction(h, now);
                                Vector3 mSoundPos = AiCore.VecZero;
                                bool hasMovingAcoustic = !string.IsNullOrEmpty(obsFac) &&
                                    VisionPatches.TryGetNearestCloseAcousticThreat(obsPos, obsFac, now, out mSoundPos, out float mAcousticDist, out bool mAcousticIsGunfire) &&
                                    mAcousticDist <= (mAcousticIsGunfire ? 28.0f : 14.0f);
                                if (hasMovingAcoustic)
                                {
                                    Vector3 toSound = AiCore.Vec3(mSoundPos.x - obsPos.x, 0f, mSoundPos.z - obsPos.z);
                                    float tsSq = AiCore.VecSqrMag(in toSound);
                                    if (tsSq > 0.04f)
                                    {
                                        h.Vision.StationaryWatch.HasWatchDir = true;
                                        h.Vision.StationaryWatch.WatchDir = AiCore.VecScale(in toSound, 1f / AiCore.Sqrt(tsSq));
                                    }
                                    else
                                    {
                                        h.Vision.StationaryWatch.HasWatchDir = false;
                                    }
                                }
                                else
                                {
                                    h.Vision.StationaryWatch.HasWatchDir = false;
                                    if (!string.IsNullOrEmpty(obsFac) &&
                                        (obsPos.x != 0f || obsPos.y != 0f || obsPos.z != 0f) &&
                                        VeteranAndTacticsPatches.TryGetActiveFrontlineWatchForSoldier(obsFac, obsPos, out _) &&
                                        now >= soldier.alertEndTime - 1.0f)
                                    {
                                        soldier.SetAlertedFor(4.5f);
                                    }
                                }
                            }

                            if (!hasReflexDir && h.Vision.StationaryWatch.HasWatchDir && AiCore.VecSqrMag(in h.Vision.StationaryWatch.WatchDir) > 0.01f)
                            {
                                reflexDir = h.Vision.StationaryWatch.WatchDir;
                                hasReflexDir = true;
                            }

                            if (hasReflexDir)
                            {
                                bool isUnderFireMoving = now < h.Vision.UnderFireUntil;
                                float reflexTurnDt = isUnderFireMoving ? (__0 * 1.35f) : __0;
                                AiCore.RotateBodyWithoutRaisingGun(soldier, reflexDir, reflexTurnDt, isUnderFireMoving ? 290f : 220f);
                                if (now >= soldier.alertEndTime - 1.0f)
                                    soldier.SetAlertedFor(4.0f);
                                TryEnqueueAcousticUrgentWake(h, __instance, now);
                            }
                        }
                    }

                    bool hasFireableEnemy = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                    IntPtr curVisWatchPtr = hasFireableEnemy ? AiCore.GetRawVisibleTargetPtr(__instance) : IntPtr.Zero;
                    bool blockedUnderFireOverride = VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(
                        hasFireableEnemy,
                        now < h.Vision.UnderFireUntil,
                        now < h.Combat.FFBlockedUntil,
                        now < h.Stance.WallBlockedUntil,
                        h.Vision.UnderFireAttackerPtr != IntPtr.Zero && h.Vision.UnderFireAttackerPtr == curVisWatchPtr);

                    if (__state.DestKind == AiCore.CachedDestKind.VehicleRepair ||
                        __state.DestKind == AiCore.CachedDestKind.MedicHeal ||
                        isMovingNow ||
                        (hasFireableEnemy && !blockedUnderFireOverride) ||
                        AiCore.HasHeldMortarCached(h, __instance, now) ||
                        AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                        AiCore.IsInBodyAnimationFast(soldier, now) ||
                        AiCore.IsInHandsAnimationFast(soldier, now) ||
                        AiCore.HasSurrendedFast(soldier) ||
                        AiCore.IsCarriedFast(soldier) ||
                        AiCore.IsCarryingBodyFast(soldier))
                    {
                        h.Vision.IsTurningToWatchSector = false;
                        return;
                    }

                    if (h.Vision.WasMovingLastWatchTick)
                    {
                        h.Vision.WasMovingLastWatchTick = false;
                        h.Vision.ThreatSector.ExpireTime = 0f;
                        h.Vision.StationaryWatch.NextEvalTime = 0f;
                        h.Vision.WatchWindow.ExpireTime = 0f;
                    }

                    // Last-Known Position Suppressive Fire for stationary gunners / automatic weapons
                    if (VisionConfig.EnableLastKnownSuppression.Value &&
                        !blockedUnderFireOverride &&
                        AiCore.GetRawVisibleTargetPtr(__instance) == IntPtr.Zero &&
                        TryMaintainSuppressiveFireOnLastKnown(__instance, soldier, __0))
                    {
                        h.Vision.IsTurningToWatchSector = false;
                        return;
                    }

                    if (!VisionConfig.EnableThreatSectorConcentration.Value ||
                        AiCore.UsingBipodFast(soldier) ||
                        AiCore.IsBipodTransitioningFast(soldier))
                    {
                        h.Vision.IsTurningToWatchSector = false;
                        return;
                    }

                    Vector3 watchDir = AiCore.VecZero;
                    bool hasWatchDir = false;

                    StationaryWatchState wState = h.Vision.StationaryWatch;
                    if (now < wState.NextEvalTime)
                    {
                        hasWatchDir = wState.HasWatchDir;
                        watchDir = wState.WatchDir;
                    }
                    else
                    {
                        bool hasActiveWatchContact = false;
                        Vector3 obsPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, frame) : AiCore.VecZero;
                        bool hasObsPos = obsPos.x != 0f || obsPos.y != 0f || obsPos.z != 0f;
                        string obsFac = AiCore.GetCachedFaction(h, now);
                        if (now < h.Vision.UnderFireUntil)
                        {
                            Vector3 ufPos = AiCore.TryGetSpottableCenter(h.Vision.UnderFireAttacker, out Vector3 liveUfPos)
                                ? liveUfPos
                                : h.Vision.UnderFireFromPos;
                            Vector3 toUf = AiCore.Vec3(ufPos.x - obsPos.x, 0f, ufPos.z - obsPos.z);
                            float ufSq = AiCore.VecSqrMag(in toUf);
                            if (ufSq > 0.04f)
                            {
                                Vector3 rawDir = AiCore.VecScale(in toUf, 1f / AiCore.Sqrt(ufSq));
                                float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                Vector3 eyeOrigin = AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z);
                                if (hasObsPos && AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, rawDir, 3.8f, h.RootTr))
                                {
                                    Vector3 clearDir = PickClearWatchDirection(soldier, obsPos, rawDir, 14f);
                                    watchDir = AiCore.VecSqrMag(in clearDir) > 0.01f ? clearDir : rawDir;
                                }
                                else
                                {
                                    watchDir = rawDir;
                                }
                                hasWatchDir = true;
                                hasActiveWatchContact = true;
                                if (now >= soldier.alertEndTime - 1.0f)
                                    soldier.SetAlertedFor(5.0f);
                            }
                        }

                        if (!hasWatchDir && !blockedUnderFireOverride)
                        {
                            Vector3 acousticPos = AiCore.VecZero;
                            bool heardCloseAcoustic = !string.IsNullOrEmpty(obsFac) &&
                                                      VisionPatches.TryGetNearestCloseAcousticThreat(obsPos, obsFac, now, out acousticPos, out _, out _);
                            if (heardCloseAcoustic)
                            {
                                Vector3 toSound = AiCore.Vec3(acousticPos.x - obsPos.x, 0f, acousticPos.z - obsPos.z);
                                float tsSq = AiCore.VecSqrMag(in toSound);
                                if (tsSq > 0.04f)
                                {
                                    Vector3 rawDir = AiCore.VecScale(in toSound, 1f / AiCore.Sqrt(tsSq));
                                    float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                    Vector3 eyeOrigin = AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z);
                                    if (hasObsPos && AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, rawDir, 3.8f, h.RootTr))
                                    {
                                        Vector3 clearDir = PickClearWatchDirection(soldier, obsPos, rawDir, 14f);
                                        watchDir = AiCore.VecSqrMag(in clearDir) > 0.01f ? clearDir : rawDir;
                                    }
                                    else
                                    {
                                        watchDir = rawDir;
                                    }
                                    hasWatchDir = true;
                                    hasActiveWatchContact = true;
                                    if (now >= soldier.alertEndTime - 1.0f)
                                        soldier.SetAlertedFor(4.0f);
                                    TryEnqueueAcousticUrgentWake(h, __instance, now);
                                }
                            }
                        }

                        if (!hasWatchDir && !blockedUnderFireOverride)
                        {
                            hasWatchDir = TryGetKnownThreatSectorDirection(soldier, out watchDir, out hasActiveWatchContact) && AiCore.VecSqrMag(in watchDir) > 0.01f;
                            if (!hasActiveWatchContact &&
                                VisionConfig.EnableLocalContactCallouts.Value &&
                                !string.IsNullOrEmpty(obsFac) &&
                                hasObsPos &&
                                VisionPatches.TryGetFriendlyGunfireGlanceDirection(
                                    ptr,
                                    obsPos,
                                    obsFac,
                                    soldier.joinedSquad != null ? soldier.joinedSquad.Pointer : IntPtr.Zero,
                                    now,
                                    out Vector3 glanceRawDir))
                            {
                                float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                Vector3 eyeOrigin = AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z);
                                if (AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, glanceRawDir, 3.8f, h.RootTr))
                                {
                                    Vector3 clearDir = PickClearWatchDirection(soldier, obsPos, glanceRawDir, 14f);
                                    watchDir = AiCore.VecSqrMag(in clearDir) > 0.01f ? clearDir : glanceRawDir;
                                }
                                else
                                {
                                    watchDir = glanceRawDir;
                                }
                                hasWatchDir = true;
                                if (now >= soldier.alertEndTime - 1.0f)
                                    AiCore.RefreshAlertnessWithoutRaisingGun(soldier, 4.0f);
                            }
                            if (!hasWatchDir &&
                                !string.IsNullOrEmpty(obsFac) &&
                                hasObsPos &&
                                VeteranAndTacticsPatches.TryGetActiveFrontlineWatchForSoldier(obsFac, obsPos, out Vector3 frontWatchDir))
                            {
                                watchDir = frontWatchDir;
                                hasWatchDir = true;
                                if (now >= soldier.alertEndTime - 1.0f)
                                    soldier.SetAlertedFor(4.5f);
                            }
                        }

                        if (hasWatchDir &&
                            AiCore.IsOnCoverFast(h) &&
                            !ReferenceEquals(h.CachedCover, null))
                        {
                            CombatCover activeCover = h.CachedCover;
                            if (activeCover.localLookAngleWideness < 145f)
                            {
                                Quaternion covRot = activeCover.GetLookRotation();
                                Vector3 coverFwd = AiCore.QuaternionForward(in covRot);
                                coverFwd.y = 0f;
                                float cfSq = AiCore.VecSqrMag(in coverFwd);
                                if (cfSq > 0.01f)
                                {
                                    coverFwd = AiCore.VecScale(in coverFwd, 1f / AiCore.Sqrt(cfSq));
                                    float flankAngle = AiCore.VecAngle(in coverFwd, in watchDir);
                                    if (hasActiveWatchContact && flankAngle > 55.0f)
                                    {
                                        // Active threat/gunfire/explosion on the flank (> 55 deg): allow the defender to turn
                                        // his body toward the flanking threat instead of clamping gaze to old coverFwd!
                                        if (soldier.m_pose == SoldierPose.Idle && AiCore.CanBotChangePoseAutonomously(soldier))
                                        {
                                            SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                                        }
                                    }
                                    else
                                    {
                                        IntPtr covPtr = activeCover.Pointer;
                                        SoldierPose pose = soldier.m_pose;
                                        bool coverFwdBlockedAtEye;

                                        CoverEyeBlockState eyeState = h.Vision.CoverEyeBlock;
                                        if (eyeState.CoverPtr == covPtr &&
                                            eyeState.Pose == pose &&
                                            now < eyeState.ExpireTime)
                                        {
                                            coverFwdBlockedAtEye = eyeState.Blocked;
                                        }
                                        else
                                        {
                                            float eyeH = pose == SoldierPose.Prone ? 0.34f : (pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                            coverFwdBlockedAtEye = AiCore.IsUnityAlive(h.Tr) && AiCore.IsDirectionBlockedByEnvironment(
                                                AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z),
                                                coverFwd,
                                                4.2f,
                                                h.RootTr);
                                            h.Vision.CoverEyeBlock = new CoverEyeBlockState
                                            {
                                                CoverPtr = covPtr,
                                                Pose = pose,
                                                ExpireTime = now + 2.5f,
                                                Blocked = coverFwdBlockedAtEye
                                            };
                                        }

                                        if (!coverFwdBlockedAtEye)
                                        {
                                            float maxHalfArc = AiCore.Clamp(activeCover.localLookAngleWideness * 0.5f, 22f, 52f);
                                            if (flankAngle > maxHalfArc)
                                            {
                                                float maxRad = maxHalfArc * AiCore.Deg2Rad;
                                                float sign = (coverFwd.x * watchDir.z - coverFwd.z * watchDir.x) < 0f ? 1f : -1f;
                                                float sinA = MathF.Sin(maxRad) * sign;
                                                float cosA = MathF.Cos(maxRad);
                                                watchDir = AiCore.VecNorm(AiCore.Vec3(
                                                    coverFwd.x * cosA + coverFwd.z * sinA,
                                                    0f,
                                                    -coverFwd.x * sinA + coverFwd.z * cosA));
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        if (hasWatchDir && wState.HasWatchDir && AiCore.VecSqrMag(in wState.WatchDir) > 0.01f)
                        {
                            float angleDelta = AiCore.VecAngle(in wState.WatchDir, in watchDir);
                            if (!VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(now, h.Vision.WatchDirHoldUntil, true, angleDelta, hasActiveWatchContact))
                            {
                                watchDir = wState.WatchDir;
                            }
                            else
                            {
                                h.Vision.WatchDirHoldUntil = now + (hasActiveWatchContact ? 0.85f : 1.65f);
                            }
                        }
                        else if (hasWatchDir)
                        {
                            h.Vision.WatchDirHoldUntil = now + (hasActiveWatchContact ? 0.85f : 1.65f);
                        }

                        float jitter = (AiCore.GetDeterministicHash(ptr, 89) & 15) * 0.01f;
                        float watchEvalInterval = (now < h.Vision.UnderFireUntil || hasActiveWatchContact) ? 0.28f : 0.55f;
                        h.Vision.StationaryWatch = new StationaryWatchState
                        {
                            NextEvalTime = now + watchEvalInterval + jitter,
                            HasWatchDir = hasWatchDir,
                            WatchDir = watchDir
                        };
                    }

                    if (hasWatchDir)
                    {
                        if (blockedUnderFireOverride &&
                            soldier.m_pose == SoldierPose.Idle &&
                            AiCore.CanBotChangePoseAutonomously(soldier))
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        }

                        float angle = AiCore.HorizontalAngleToDirection(soldier, watchDir);
                        bool underFireWatch = now < h.Vision.UnderFireUntil;
                        float turnDt = underFireWatch ? (__0 * 1.35f) : __0;
                        float maxWatchDegPerSec = underFireWatch ? 290f : 210f;
                        bool wasTurning = h.Vision.IsTurningToWatchSector;
                        if (h.Vision.IsTurningToWatchSector)
                        {
                            if (angle <= 4.0f)
                            {
                                h.Vision.IsTurningToWatchSector = false;
                            }
                            else
                            {
                                AiCore.RotateBodyWithoutRaisingGun(soldier, watchDir, turnDt, maxWatchDegPerSec);
                            }
                        }
                        else if (angle > 14.0f)
                        {
                            h.Vision.IsTurningToWatchSector = true;
                            ThreatSectorOrientationsCount++;
                            AiCore.RotateBodyWithoutRaisingGun(soldier, watchDir, turnDt, maxWatchDegPerSec);
                        }

                        if (VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(
                                underFireWatch,
                                AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero,
                                blockedUnderFireOverride,
                                angle,
                                wasTurning,
                                now,
                                h.Vision.UnderFireStartedAt,
                                h.Vision.UnderFireTurnWakeStamp,
                                h.Vision.LastPostTurnUnderFireWakeTime))
                        {
                            AiCore.EnqueueUrgentUnderFireWake(h, now + 0.04f);
                            h.Vision.UnderFireTurnWakeStamp = h.Vision.UnderFireStartedAt;
                            h.Vision.LastPostTurnUnderFireWakeTime = now;
                            if (blockedUnderFireOverride)
                                AiCore.TotalCqbTargetSwitchWakes++;
                        }
                    }
                }
                catch { }
            }
        }
    }
}
