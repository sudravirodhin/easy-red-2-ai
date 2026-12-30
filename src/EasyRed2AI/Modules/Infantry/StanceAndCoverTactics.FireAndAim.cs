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
        // =====================================================================
        // PATCH 2: SoldierAI.ProcessAiAccuracy
        // =====================================================================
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
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __0 == null || __result <= 0f)
                        return;

                    float vet01 = GetVeterancy01(__0);
                    float spreadMult = 1.0f;

                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableVeteranSystem) && vet01 > 0.02f)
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
                        spreadMult *= CoverAndStancePolicy.ComputePartialExposureSpreadMultiplier(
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
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __instance == null)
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
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __instance == null)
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

                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableEmergentDecisionEngine))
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
                        !(sh != null && sh.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < sh.MoveOverride.ExpireTime) &&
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

        // =====================================================================
        // PATCH 5: SoldierAI.RotateAndFireToward
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.RotateAndFireToward))]
        [NativeDetourTarget(typeof(SoldierAI), nameof(SoldierAI.RotateAndFireToward), typeof(Vector3), typeof(float))]
        [CompatDomain(CompatYieldFlags.AutoPeekOverCover)]
        public static class SoldierAI_RotateAndFireToward_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeRotateAndFireDelegate(IntPtr selfPtr, in Vector3 pos, float deltaTime, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeRotateAndFireDelegate _nativeDetourDelegate;
            private static NativeRotateAndFireDelegate _origRotateAndFire;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<SoldierAI, NativeRotateAndFireDelegate>(
                    "NativeMethodInfoPtr_RotateAndFireToward_Private_Void_Vector3_Single_0",
                    "RotateAndFireToward",
                    "System.Void",
                    NativeRotateAndFireDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origRotateAndFire,
                    "UnityEngine.Vector3", "System.Single");
            }

            private static void NativeRotateAndFireDetour(IntPtr selfPtr, in Vector3 pos, float deltaTime, IntPtr methodInfo)
            {
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero)
                {
                    _origRotateAndFire?.Invoke(selfPtr, in pos, deltaTime, methodInfo);
                    return;
                }

                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAiPtr(selfPtr);
                if (h == null || ReferenceEquals(h.Ai, null) || !AiCore.IsLocallyOwnedBot(h) || !AiCore.IsUnityAlive(h.Tr))
                {
                    _origRotateAndFire?.Invoke(selfPtr, in pos, deltaTime, methodInfo);
                    return;
                }

                Vector3 targetPos = pos;
                float effDt = deltaTime;
                long preModStart = HitchProfiler.BeginModScope();
                bool runOrig = EvaluateRotateAndFirePrefix(h.Ai, h, ref targetPos, ref effDt, out RotateAndFirePatchState state);
                HitchProfiler.EndModScope(HitchBucket.RotateAndFire, preModStart);
                if (runOrig)
                    _origRotateAndFire?.Invoke(selfPtr, in targetPos, effDt, methodInfo);
                long postModStart = HitchProfiler.BeginModScope();
                EvaluateRotateAndFirePostfix(h.Ai, ref state);
                HitchProfiler.EndModScope(HitchBucket.RotateAndFire, postModStart);
            }
            private static void TryRefreshLiveAimingEnemy(
                SoldierAI ai,
                Soldier soldier,
                IntPtr curVisPtr,
                Vector3 myPos,
                Vector3 aimPos,
                float dist,
                float now)
            {
                if (curVisPtr == IntPtr.Zero || !ai.allowFireAtEnemy)
                    return;

                if (AiCore.HasMovementsSlowedFast(soldier, now))
                {
                    if (VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, dist) == CloseAmbushSuppressionResponse.None)
                        return;
                    if (soldier.suppress_time_end > now)
                        soldier.suppress_time_end = 0f;
                }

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
                public float RawDeltaTime;
                public float PrevLeftRight;
                public float MaxTorsoDegPerSec;
                public bool ClampTorsoTwist;
            }

            private static void PrepareBoundedCombatTurn(
                AiCore.SoldierFastHandles h,
                Soldier soldier,
                float aimAngleDeg,
                ref float deltaTime,
                ref RotateAndFirePatchState state)
            {
                if (h == null || AiCore.IsOnVehicleFast(soldier) || deltaTime <= 0f)
                    return;

                state.RawDeltaTime = deltaTime;
                float maxBodyRate = CoverAndStancePolicy.ComputeCombatTurnRateCapDegPerSec(
                    AiCore.ToInfantryPose(soldier.m_pose),
                    AiCore.UsingBipodFast(soldier));
                if (aimAngleDeg > 1.0f)
                    deltaTime = CoverAndStancePolicy.ClampTurnDeltaForMaxRate(aimAngleDeg, deltaTime, maxBodyRate);

                LookParameters lookRot = h.CachedLookRot;
                if (!h.LookRotChecked)
                {
                    lookRot = soldier.lookRotation;
                    h.CachedLookRot = lookRot;
                    h.LookRotChecked = true;
                }
                if (lookRot != null)
                {
                    state.PrevLeftRight = lookRot.leftRight;
                    state.MaxTorsoDegPerSec = 140.0f;
                    state.ClampTorsoTwist = true;
                }
            }

            private struct RotateFireContext
            {
                public SoldierAI Ai;
                public Soldier Soldier;
                public AiCore.SoldierFastHandles H;
                public IntPtr Ptr;
                public int CurFrame;
                public float Now;
                public Vector3 TargetPos;
                public float DeltaTime;
                public Vector3 MyPos;
                public float Dist;
                public IntPtr CurVisPtr;
                public bool HasCustomTarget;
                public Vector3 CustomTargetPos;
                public Spottable VisTarget;
                public bool VisTargetLoaded;
                public AiCore.VehicleFastHandles VisVehH;
                public bool VisIsVeh;
                public bool VisIsWheeledOrTank;
                public bool VisIsAir;
                public Vector3 RawTargetPos;
                public bool HasVehicleCustomTarget;
                public float Vet01;
                public bool BlockFire;
                public bool WallBlocked;
                public bool IsMoving;
                public bool IsPeeking;
                public bool IsHighBipodStanding;
                public bool IsGunner;
                public AttachmentBipod Bipod;
                public bool OnVehicle;
                public bool IsOnBridge;
                public bool InPointBlankMelee;
                public float PrevShotFiresEnd;
                public long ProfStamp;

                public Spottable GetVisTarget()
                {
                    if (!VisTargetLoaded)
                    {
                        VisTargetLoaded = true;
                        VisTarget = CurVisPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(CurVisPtr) : null;
                    }
                    return VisTarget;
                }
            }

            public static bool Prefix(SoldierAI __instance, ref Vector3 __0, ref float __1, out RotateAndFirePatchState __state)
            {
                __state = default;
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null))
                    return true;

                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                if (!AiCore.IsLocallyOwnedBot(h) || !AiCore.IsUnityAlive(h.Tr))
                    return true;

                long preModStart = HitchProfiler.BeginModScope();
                try
                {
                    return EvaluateRotateAndFirePrefix(__instance, h, ref __0, ref __1, out __state);
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.RotateAndFire, preModStart);
                }
            }

            private static bool EvaluateRotateAndFirePrefix(
                SoldierAI __instance,
                AiCore.SoldierFastHandles h,
                ref Vector3 __0,
                ref float __1,
                out RotateAndFirePatchState __state)
            {
                __state = default;
                try
                {
                    __state.Handles = h;
                    __state.PrevShotFiresEnd = __instance.shotFiresEnd;
                    Soldier soldier = h.Ref;
                    IntPtr ptr = h.Ptr;
                    int curFrame = AiCore.FastFrameCount;
                    float now = AiCore.FastTime;

                    if (SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(BattleManager.isBattleEnded, true, false))
                    {
                        __instance.visibleTarget = null;
                        __instance.allowFireAtEnemy = false;
                        __instance.targetInWeaponRange = false;
                        __instance.aimingEnemy = false;
                        __instance.shotFiresEnd = 0f;
                        soldier.CurrentVisibleTarget = null;
                        soldier.SetGunTriggerPressed(false);
                        __state.BlockFire = true;

                        if (VeteranAndTacticsPatches.IsLosingSideAfterMatchEnd(AiCore.GetCachedFaction(h, now)) &&
                            soldier.IsAlive &&
                            !soldier.IsDead &&
                            !soldier.IsInjured &&
                            !soldier.HasSurrended() &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                            AiCore.TryConsumeBotRpcBudget(0.50f))
                        {
                            VeteranAndTacticsPatches.InvokeInternalBypassSurrender(soldier);
                        }
                        return false;
                    }

                    if (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime)
                    {
                        ClearCombatTargetingForGrenadeEscape(__instance, soldier, h);
                        __state.BlockFire = true;
                        return false;
                    }

                    // Immediately abort firing if the current target is a surrendered prisoner (with 0.35s reaction window),
                    // incapacitated casualty, or enemy undergoing syringe capture!
                    IntPtr curVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                    __state.TargetPtr = curVisPtr;
                    if (curVisPtr != IntPtr.Zero &&
                        AiCore.TryGetSoldierHandles(curVisPtr, out AiCore.SoldierFastHandles curVisSolH) &&
                        AiCore.IsSoldierNonCombatantOrSurrendered(curVisSolH.Ref, curVisSolH))
                    {
                        bool visSurrendered = curVisSolH.Ref != null && curVisSolH.Ref.HasSurrended();
                        if (visSurrendered && curVisSolH.SurrenderedSinceTime <= 0f)
                            curVisSolH.SurrenderedSinceTime = now;

                        if (!visSurrendered ||
                            CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(true, now, curVisSolH.SurrenderedSinceTime, 0.35f))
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
                            if (visSurrendered && curVisSolH.Ref != null)
                                ClearAllFriendlyTargetLocksOnSoldier(curVisSolH.Ref);
                            __state.BlockFire = true;
                            return false;
                        }
                        __instance.allowFireAtEnemy = false;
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
                        if (__instance.IsMoving())
                            __instance.Stop(false);
                        soldier.StopMove(soldier.m_pose, __1);
                        Vector3 myThrowPos = AiCore.GetCachedPosition(h, curFrame);
                        Vector3 faceDir = (now < h.Combat.PendingThrowFaceUntil && AiCore.VecSqrMag(in h.Combat.PendingThrowFaceDir) > 0.01f)
                            ? h.Combat.PendingThrowFaceDir
                            : AiCore.VecSub(in __0, in myThrowPos);
                        if (AiCore.HorizontalAngleToDirection(soldier, faceDir) > 8.0f)
                            AiCore.RotateBodyWithoutRaisingGun(soldier, faceDir, __1, 420f, unwindTorsoTwist: true);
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
                            PrepareBoundedCombatTurn(h, soldier, __state.AimAngleDeg, ref __1, ref __state);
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

                    var ctx = new RotateFireContext
                    {
                        Ai = __instance,
                        Soldier = soldier,
                        H = h,
                        Ptr = ptr,
                        CurFrame = curFrame,
                        Now = now,
                        TargetPos = __0,
                        DeltaTime = __1,
                        MyPos = myPos,
                        Dist = dist,
                        CurVisPtr = curVisPtr,
                        CustomTargetPos = __0,
                        PrevShotFiresEnd = __state.PrevShotFiresEnd,
                        ProfStamp = __state.ProfStamp
                    };

                    if (ResolveRotateTargetAndArmorSuppression(ref ctx))
                    {
                        __0 = ctx.TargetPos;
                        return false;
                    }

                    EvaluateRotateSightReactionAndMelee(ref ctx);
                    EvaluateRotateStanceAndWallMuzzleCheck(ref ctx);
                    bool continueVanilla = EvaluateRotateFriendlyFireAndFinalize(ref ctx, out __state);
                    __0 = ctx.TargetPos;
                    if (continueVanilla)
                        PrepareBoundedCombatTurn(h, soldier, __state.AimAngleDeg, ref __1, ref __state);
                    return continueVanilla;
                }
                catch { }
                return true;
            }

            private static bool ResolveRotateTargetAndArmorSuppression(ref RotateFireContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;

                if (ctx.CurVisPtr != IntPtr.Zero)
                {
                    if (AiCore.TryResolveSpottableByPtr(ctx.CurVisPtr, out AiCore.SoldierFastHandles visSolH, out AiCore.VehicleFastHandles visVehH, out bool visNonUnit))
                    {
                        ctx.VisVehH = visVehH;
                        if (visVehH != null)
                        {
                            ctx.VisIsVeh = true;
                            ctx.VisIsWheeledOrTank = visVehH.IsWheeledOrTank;
                            ctx.VisIsAir = visVehH.IsAir;
                        }
                        else if (visSolH == null && visNonUnit)
                        {
                            Spottable fallbackVis = ctx.GetVisTarget();
                            if (!ReferenceEquals(fallbackVis, null) && fallbackVis != null)
                            {
                                ctx.VisIsWheeledOrTank = fallbackVis.IsWheeledVehicleOrTank();
                                ctx.VisIsAir = !ctx.VisIsWheeledOrTank && fallbackVis.IsAirVehicle();
                            }
                            else
                            {
                                ctx.CurVisPtr = IntPtr.Zero;
                            }
                        }
                    }
                    else
                    {
                        ctx.CurVisPtr = IntPtr.Zero;
                    }
                }

                if (AiCore.IsHotEnabled(AiCore.HotFlag.PreventSmallArmsFireAtTanks) &&
                    ctx.VisIsWheeledOrTank &&
                    !AiCore.IsOnVehicleFast(soldier))
                {
                    Vehicle targetVeh = (ctx.VisIsVeh && ctx.VisVehH != null && !ReferenceEquals(ctx.VisVehH.Ref, null) && AiCore.IsUnityNativePtrAlive(ctx.VisVehH.Ptr))
                        ? ctx.VisVehH.Ref
                        : (!ctx.VisIsVeh ? ctx.GetVisTarget()?.TryCast<Vehicle>() : null);
                    if (AiCore.IsUnityAlive(targetVeh))
                    {
                        IntPtr vehPtr = targetVeh.Pointer;
                        bool pendingDrawToAt = now < h.Combat.PendingWeaponSwitchUntil && h.Combat.PendingSwitchToAt;
                        bool committedAtOnThisTank = now < h.Combat.AtCommitUntil && h.Combat.AtCommitTargetPtr == vehPtr;
                        VehicleAimCache aimCache = h.Combat.VehicleAim;
                        if (pendingDrawToAt)
                        {
                            GenericGun g0Now = soldier.GetHeldGun(0);
                            if (g0Now != null && g0Now.IsAtWeapon())
                                aimCache = default;
                        }
                        if (aimCache.VehiclePtr != vehPtr || now >= aimCache.ExpireTime)
                        {
                            bool canEngage = TryEvaluateVehicleTarget(
                                soldier,
                                targetVeh,
                                ctx.Dist,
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
                                ctx.TargetPos = aimCache.CustomAimPoint;
                                ctx.HasCustomTarget = true;
                                ctx.CustomTargetPos = ctx.TargetPos;
                                ctx.Dist = AiCore.VecDist(in myPos, in ctx.TargetPos);
                            }
                        }
                        else if (TryFindVisibleFootEnemy(soldier, out Spottable rotAltEnemy, out float rotAltDist) &&
                                 ((!pendingDrawToAt && !committedAtOnThisTank) || rotAltDist <= 18.0f))
                        {
                            __instance.visibleTarget = rotAltEnemy;
                            soldier.CurrentVisibleTarget = rotAltEnemy;
                            ctx.CurVisPtr = rotAltEnemy.Pointer;
                            ctx.VisTarget = rotAltEnemy;
                            ctx.VisTargetLoaded = true;
                            ctx.VisIsVeh = false;
                            ctx.VisVehH = null;
                            ctx.VisIsWheeledOrTank = false;
                            ctx.VisIsAir = false;
                            __instance.distFromTarget = rotAltDist;
                            __instance.targetInWeaponRange = true;
                            if (!AiCore.HasMovementsSlowedFast(soldier, now) ||
                                (rotAltDist <= 8.0f && VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, rotAltDist) != CloseAmbushSuppressionResponse.None))
                            {
                                __instance.allowFireAtEnemy = true;
                                __instance.moveLookingTarget = true;
                            }
                            ctx.TargetPos = rotAltEnemy.GetCenterOfUnit();
                            ctx.HasCustomTarget = true;
                            ctx.CustomTargetPos = ctx.TargetPos;
                            ctx.Dist = rotAltDist;
                        }
                        else if (pendingDrawToAt || committedAtOnThisTank)
                        {
                            // Finish equipping the AT launcher on this tank rather than abandoning it for distant infantry
                            __instance.allowFireAtEnemy = false;
                            __instance.aimingEnemy = false;
                            __instance.shotFiresEnd = 0f;
                            soldier.SetGunTriggerPressed(false);
                            soldier.pointGunEndTime = AiCore.Min(soldier.pointGunEndTime, now);
                            h.Combat.RotateFireFrame = new RotateAndFireFrameState
                            {
                                Frame = ctx.CurFrame,
                                BlockFire = true,
                                WallBlocked = false,
                                IsMoving = true
                            };
                            return true;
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
                                Frame = ctx.CurFrame,
                                BlockFire = true,
                                WallBlocked = true,
                                IsMoving = true
                            };
                            return true;
                        }
                    }
                }

                return false;
            }

            private static void EvaluateRotateSightReactionAndMelee(ref RotateFireContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                float dist = ctx.Dist;

                Vector3 rawTargetPos = ctx.TargetPos;
                bool hasVehicleCustomTarget = ctx.HasCustomTarget;
                if (!ctx.HasCustomTarget &&
                    now < h.Stance.ExposedAimUntil &&
                    h.Stance.ExposedAimYOffset > 0.01f &&
                    ctx.CurVisPtr != IntPtr.Zero &&
                    !ctx.VisIsWheeledOrTank &&
                    !ctx.VisIsAir)
                {
                    ctx.TargetPos = new Vector3(ctx.TargetPos.x, ctx.TargetPos.y + h.Stance.ExposedAimYOffset, ctx.TargetPos.z);
                    ctx.HasCustomTarget = true;
                    ctx.CustomTargetPos = ctx.TargetPos;
                }

                float vet01 = GetVeterancy01(soldier);
                bool isMoving = AiCore.IsMovingFast(h, __instance, now);
                bool isPeeking = h.Stance.PeekRestoreTime > 0f && now < h.Stance.PeekRestoreTime;
                bool isHighBipodStanding = now < h.Stance.BipodStandUntil;
                bool isGunner = AiCore.GetCachedGunnerAndBipod(h, now, out AttachmentBipod bipod);
                bool onVehicle = AiCore.IsOnVehicleFast(soldier);
                bool isOnBridge = AiCore.IsHotEnabled(AiCore.HotFlag.EnableBridgeCrossingDiscipline) &&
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

                if (isMoving &&
                    h.Stance.ShortCoverDeferStartTime > 0f &&
                    (now - h.Stance.ShortCoverDeferStartTime) <= 0.90f &&
                    dist > 12.0f)
                {
                    ctx.BlockFire = true;
                }

                if (now < h.Combat.PostDismountReadyWindowUntil)
                {
                    if (!soldier.isSprinting && soldier.pointGunEndTime < now + 1.0f)
                        soldier.pointGunEndTime = now + 2.0f;
                    if (CoverAndStancePolicy.EvaluatePostDismountShotTimerClamp(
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
                if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableDynamicHumanReactionTime) &&
                    ctx.CurVisPtr != IntPtr.Zero)
                {
                    IntPtr curTgtPtr = ctx.CurVisPtr;
                    InfantrySightReactionState rState = h.Combat.SightReaction;
                    bool isNewTarget = curTgtPtr != rState.LastTargetPtr;
                    bool isColdReacquire = rState.LastSeenTime <= 0f || (now - rState.LastSeenTime) > 2.2f;
                    float spotAnchor = rState.FirstSpotTime;
                    if (isNewTarget || isColdReacquire)
                    {
                        bool inActiveFirefight = !isColdReacquire && rState.LastSeenTime > 0f && (now - rState.LastSeenTime) <= 1.8f;
                        float sinceLastSeen = rState.LastSeenTime > 0f ? (now - rState.LastSeenTime) : -1f;
                        float turnDeg = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in ctx.TargetPos, in myPos));
                        bool preConeEligible = isNewTarget &&
                                               !isGunner &&
                                               dist <= 16.0f &&
                                               turnDeg <= 26.0f &&
                                               sinceLastSeen >= 0f &&
                                               sinceLastSeen <= 1.8f &&
                                               __instance.allowFireAtEnemy &&
                                               curTgtPtr == AiCore.GetRawVisibleTargetPtr(__instance);
                        Spottable preConeSpot = preConeEligible ? ctx.GetVisTarget() : null;
                        bool hasPersonalLosForChain = preConeEligible &&
                                                      !ReferenceEquals(preConeSpot, null) &&
                                                      preConeSpot.Pointer != IntPtr.Zero &&
                                                      soldier.CanSee(preConeSpot);
                        bool forwardConeChain = CoverAndStancePolicy.EvaluateCloseThreatChainSwitch(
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
                        float totalDelay = CoverAndStancePolicy.EvaluateInfantrySightReactionDelay(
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
                        float reactMult = AiCore.GetTacticalIntensityModifiersForFaction(myFacReact).ReactionDelayMult;
                        if (reactMult < 0.999f)
                            totalDelay = AiCore.Max(0.12f, totalDelay * reactMult);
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
                    Vector3 enemyPos = (enemyH != null && AiCore.IsUnityAlive(enemyH.Tr)) ? AiCore.GetCachedPosition(enemyH, ctx.CurFrame) : ctx.TargetPos;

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
                        ctx.BlockFire = true;
                        Vector3 dirToEnemy = new Vector3(enemyPos.x - myPos.x, 0f, enemyPos.z - myPos.z);
                        float sq = AiCore.VecSqrMag(in dirToEnemy);
                        if (sq > 0.06f && AiCore.HorizontalAngleToDirection(soldier, dirToEnemy) > 6.0f)
                        {
                            float turnMult = dist < 1.10f ? 1.25f : 2.0f;
                            AiCore.RotateSoldierClamped(soldier, AiCore.VecScale(in dirToEnemy, 1f / AiCore.Sqrt(sq)), ctx.DeltaTime * turnMult, 380f);
                        }
                    }
                }

                ctx.RawTargetPos = rawTargetPos;
                ctx.HasVehicleCustomTarget = hasVehicleCustomTarget;
                ctx.Vet01 = vet01;
                ctx.IsMoving = isMoving;
                ctx.IsPeeking = isPeeking;
                ctx.IsHighBipodStanding = isHighBipodStanding;
                ctx.IsGunner = isGunner;
                ctx.Bipod = bipod;
                ctx.OnVehicle = onVehicle;
                ctx.IsOnBridge = isOnBridge;
                ctx.InPointBlankMelee = inPointBlankMelee;
            }

            private static void EvaluateRotateStanceAndWallMuzzleCheck(ref RotateFireContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                float dist = ctx.Dist;
                Vector3 rawTargetPos = ctx.RawTargetPos;

                bool rotateTargetIsVeh = ctx.VisIsWheeledOrTank;
                if (!ctx.IsMoving &&
                    !ctx.InPointBlankMelee &&
                    AiCore.IsHotEnabled(AiCore.HotFlag.NeverShootStandingInOpen) &&
                    !ctx.IsPeeking &&
                    !ctx.IsHighBipodStanding &&
                    !ctx.OnVehicle &&
                    !AiCore.IsChargingFast(h, now) &&
                    !AiCore.UsingBipodFast(soldier))
                {
                    if (soldier.m_pose == SoldierPose.Idle && dist > 11.0f && dist < 220f)
                    {
                        float curSupp = AiCore.GetSuppressionFast(soldier);
                        bool onCoverNow = AiCore.IsOnCoverFast(h);
                        float forceCrouchSupp = onCoverNow ? 52f : 48f;
                        bool blockedUnderFire = CoverAndStancePolicy.ShouldDropBlockedStandingPoseUnderFire(
                            now < h.Combat.FFBlockedUntil,
                            now < h.Stance.WallBlockedUntil,
                            now < h.Vision.UnderFireUntil,
                            curSupp);
                        bool canCheckCrouchLof = curSupp >= forceCrouchSupp || blockedUnderFire || now >= h.Stance.NextStandCrouchLofCheckTime;
                        if (canCheckCrouchLof)
                        {
                            h.Stance.NextStandCrouchLofCheckTime = now + 0.25f;
                            if (curSupp >= forceCrouchSupp || blockedUnderFire || HasClearLineOfFireFromCrouch(soldier, ctx.TargetPos, dist, rotateTargetIsVeh))
                            {
                                bool canGoProne = now >= h.Stance.NoProneUntil &&
                                                  !onCoverNow &&
                                                  !soldier.IsTowardWall();

                                bool checkRotProne = canGoProne &&
                                                     (curSupp >= 26f ||
                                                      now < h.Vision.UnderFireUntil ||
                                                      (h.Emergent.HasDecision && h.Emergent.CurrentDecision.TotalHarm >= 0.30f) ||
                                                      CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(ctx.IsGunner, onCoverNow, dist));

                                SoldierPose fightPose = SoldierPose.Crouch;
                                if (checkRotProne &&
                                    HasClearLineOfFireFromProne(soldier, ctx.TargetPos, dist, rotateTargetIsVeh) &&
                                    (curSupp >= 62f ||
                                     CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(ctx.IsGunner, onCoverNow, dist) ||
                                     ShouldBotChooseOrStayProneForSafety(__instance, soldier, h, false, true, true, dist, curSupp, false, false, now)))
                                {
                                    fightPose = SoldierPose.Prone;
                                    if (!onCoverNow && !ctx.IsOnBridge && curSupp >= 42.0f)
                                    {
                                        float pinCovDist = h.Stance.CachedUnderFireCoverDist > 0f ? h.Stance.CachedUnderFireCoverDist : 99f;
                                        float pinDur = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(curSupp, pinCovDist);
                                        if (pinDur > 0f)
                                            h.Stance.PinnedProneUntil = AiCore.Max(h.Stance.PinnedProneUntil, now + pinDur);
                                    }
                                }

                                SetBotPose(__instance, soldier, fightPose, priority: SoldierStancePriority.TacticalCoverOrCombat);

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
                        ctx.BlockFire = true;
                    }
                }

                if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableWallShootingPrevention) && !ctx.OnVehicle)
                {
                    if (h.Stance.DesiredLean != Soldier.LeanDirection.NotLeaning)
                    {
                        if (!ctx.IsMoving &&
                            now < h.Stance.LeanHoldUntil &&
                            soldier.m_pose != SoldierPose.Prone &&
                            !AiCore.UsingBipodFast(soldier) &&
                            !AiCore.IsReloadingFast(soldier))
                        {
                            soldier.LeanState = h.Stance.DesiredLean;
                            if (AiCore.Abs(soldier.LeanAngle) < 0.45f)
                            {
                                ctx.BlockFire = true;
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
                            h.Stance.NextWallCheckTime = now + CoverAndStancePolicy.ComputeWallCheckInterval(dist, AiCore.FastUnscaledDeltaTime);
                            bool targetIsVehicle = VisionAcousticsPolicy.ShouldTreatInfantryTargetAsVehicleMountedForLos(
                                ctx.VisIsWheeledOrTank,
                                ctx.CurVisPtr != IntPtr.Zero &&
                                !ctx.VisIsVeh &&
                                AiCore.TryGetSoldierHandles(ctx.CurVisPtr, out AiCore.SoldierFastHandles wallTgtH) &&
                                AiCore.ShouldIgnoreVehiclesForTargetLos(wallTgtH, now));
                            bool blockedAtRaw = IsMuzzleBlockedByWall(soldier, rawTargetPos, dist, targetIsVehicle);

                            // If the immediate muzzle is clear, still lift aim to exposed head/shoulders when the
                            // enemy's torso is behind a wall downrange (CanSee sees SpotPosition head-to-head!).
                            if (!blockedAtRaw &&
                                !ctx.HasVehicleCustomTarget &&
                                ctx.CurVisPtr != IntPtr.Zero &&
                                !ctx.VisIsWheeledOrTank &&
                                !ctx.VisIsAir)
                            {
                                bool torsoOccluded = false;
                                if (dist > 3.5f)
                                {
                                    Vector3 shOrigin = AiCore.Vec3(myPos.x, myPos.y + CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(soldier.m_pose)), myPos.z);
                                    float curLeanAngle = soldier.LeanAngle;
                                    if (AiCore.Abs(curLeanAngle) > 0.15f)
                                    {
                                        Vector3 rightV = AiCore.FastGetRight(h.Tr);
                                        shOrigin = AiCore.VecAddScaled(in shOrigin, in rightV, curLeanAngle * 0.40f);
                                    }
                                    Vector3 toRaw = AiCore.VecSub(in rawTargetPos, in shOrigin);
                                    float rawLen = AiCore.VecMag(in toRaw);
                                    if (rawLen > 1.2f &&
                                        AiCore.RaycastEnvironment(shOrigin, AiCore.VecScale(in toRaw, 1f / rawLen), rawLen - 0.35f, h.RootTr, out _, ignoreVehicles: targetIsVehicle))
                                    {
                                        torsoOccluded = true;
                                    }
                                }

                                if (torsoOccluded &&
                                    TryResolveExposedOverWallAim(soldier, ctx.GetVisTarget(), rawTargetPos, dist, out Vector3 farExposed))
                                {
                                    ctx.TargetPos = farExposed;
                                    ctx.HasCustomTarget = true;
                                    ctx.CustomTargetPos = ctx.TargetPos;
                                    RecordExposedOverWallAim(soldier, h, in farExposed, in rawTargetPos, dist, now);
                                }
                                else if (!torsoOccluded)
                                {
                                    ctx.TargetPos = rawTargetPos;
                                    ctx.HasCustomTarget = false;
                                    ctx.CustomTargetPos = rawTargetPos;
                                    h.Stance.ExposedAimUntil = 0f;
                                    h.Stance.ExposedAimYOffset = 0f;
                                }
                            }

                            if (blockedAtRaw &&
                                ctx.CurVisPtr != IntPtr.Zero &&
                                !ctx.VisIsWheeledOrTank &&
                                !ctx.VisIsAir &&
                                TryResolveExposedOverWallAim(soldier, ctx.GetVisTarget(), rawTargetPos, dist, out Vector3 nearExposed))
                            {
                                ctx.TargetPos = nearExposed;
                                ctx.HasCustomTarget = true;
                                ctx.CustomTargetPos = ctx.TargetPos;
                                RecordExposedOverWallAim(soldier, h, in nearExposed, in rawTargetPos, dist, now);
                                blockedAtRaw = false;
                            }

                            bool fullyOccludedThisTick = false;
                            if (blockedAtRaw)
                            {
                                h.Stance.WallBlockedUntil = now + 0.28f;
                                WallsBlocked++;

                                GetEffectivePeekParameters(soldier, ctx.Vet01, out float maxPeekSupp, out _, out _);
                                bool canPeekNow = CoverAndStancePolicy.CanResumeWindowPeekAfterDuck(
                                    now,
                                    h.Stance.PostDuckCrouchFloorUntil,
                                    h.Stance.NextPeekAllowedTime,
                                    AiCore.GetSuppressionFast(soldier),
                                    maxPeekSupp) &&
                                    now >= h.Stance.PoseLockUntil;
                                // Only stand up / sidestep to peek when engaging an actual visible target (never during blind suppressive fire)
                                if (!ctx.IsMoving &&
                                    ctx.CurVisPtr != IntPtr.Zero &&
                                    canPeekNow &&
                                    AiCore.IsHotEnabled(AiCore.HotFlag.AutoPeekOverCover) &&
                                    !AiCore.IsReloadingWithoutBoltFast(soldier) &&
                                    !AiCore.IsInBodyAnimationFast(soldier, now) &&
                                    !AiCore.UsingBipodFast(soldier) &&
                                    angleToTarget <= 35f)
                                {
                                    Vector3 upperPeekPos = GetOverWallPeekTarget(ctx.GetVisTarget(), rawTargetPos);
                                    bool hasUpperPeek = AiCore.VecDistSq(in upperPeekPos, in rawTargetPos) > 1e-6f;
                                    bool crouchClear = HasClearLineOfFireFromCrouch(soldier, rawTargetPos, dist, targetIsVehicle) ||
                                                       (hasUpperPeek && HasClearLineOfFireFromCrouch(soldier, upperPeekPos, dist, targetIsVehicle));
                                    bool standClear = HasClearLineOfFireFromStanding(soldier, rawTargetPos, dist, targetIsVehicle) ||
                                                      (hasUpperPeek && HasClearLineOfFireFromStanding(soldier, upperPeekPos, dist, targetIsVehicle));
                                    bool isStaffingStaticGun = IsActivelyHeadingToEmplacement(soldier, now);
                                    // Allow short lateral jamb/embrasure sidestep even when snapped to cover once both crouch & standing shots are blocked!
                                    bool canSidestep = !AiCore.IsChargingFast(h, now) && !ctx.IsOnBridge && !isStaffingStaticGun;
                                    float peekDur = GetJitteredPeekDuration(ctx.Ptr, 4.1f);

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
                                            SetBotPose(__instance, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                                            if (soldier.m_pose == SoldierPose.Crouch)
                                            {
                                                h.Stance.NoProneUntil = now + 10.0f;
                                                h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                                h.Stance.PeekRestoreTime = now + 5.0f;
                                                h.Stance.NextStanceDropAllowed = now + 5.0f;
                                                AutoPeeksTriggered++;
                                            }
                                        }
                                        else if (standClear)
                                        {
                                            SetBotPose(__instance, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.TacticalCoverOrCombat, allowCoverPeekStand: true);
                                            if (soldier.m_pose == SoldierPose.Idle)
                                            {
                                                h.Stance.NoProneUntil = now + 10.0f;
                                                h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                                h.Stance.PeekRestoreTime = now + peekDur;
                                                h.Stance.NextStanceDropAllowed = now + peekDur;
                                                if (ctx.IsGunner && AiCore.IsUnityAlive(ctx.Bipod))
                                                {
                                                    h.Stance.BipodStandUntil = now + 4.5f;
                                                    soldier.StartCoroutine(soldier.RetryBipodDeployAfterStanding());
                                                }
                                                AutoPeeksTriggered++;
                                            }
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
                                            SetBotPose(__instance, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.TacticalCoverOrCombat, allowCoverPeekStand: true);
                                            if (soldier.m_pose == SoldierPose.Idle)
                                            {
                                                h.Stance.NoProneUntil = now + 10.0f;
                                                h.Stance.CombatStanceHoldUntil = now + 6.0f;
                                                h.Stance.PeekRestoreTime = now + peekDur;
                                                h.Stance.NextStanceDropAllowed = now + peekDur;
                                                if (ctx.IsGunner && AiCore.IsUnityAlive(ctx.Bipod))
                                                {
                                                    h.Stance.BipodStandUntil = now + 4.5f;
                                                    soldier.StartCoroutine(soldier.RetryBipodDeployAfterStanding());
                                                }
                                                AutoPeeksTriggered++;
                                            }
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
                            else if (ctx.CurVisPtr != IntPtr.Zero &&
                                     IsTargetFullyOccludedBySolidWall(soldier, ctx.GetVisTarget(), ctx.TargetPos, dist))
                            {
                                h.Stance.WallBlockedUntil = now + 0.22f;
                                fullyOccludedThisTick = true;
                                WallsBlocked++;
                            }
                            else
                            {
                                h.Stance.WallBlockedUntil = 0f;
                                h.Stance.WallBlockedSince = 0f;
                                h.Stance.WallBlockedTargetPtr = IntPtr.Zero;
                            }

                            if (blockedAtRaw || fullyOccludedThisTick)
                            {
                                if (h.Stance.WallBlockedSince <= 0f ||
                                    h.Stance.WallBlockedTargetPtr != ctx.CurVisPtr ||
                                    (now - h.Stance.WallBlockedSince) > 8.0f)
                                {
                                    h.Stance.WallBlockedSince = now;
                                    h.Stance.WallBlockedTargetPtr = ctx.CurVisPtr;
                                }

                                PersistentWallBlockAction wallEsc = CoverAndStancePolicy.EvaluatePersistentWallBlockEscape(
                                    true,
                                    h.Stance.WallBlockedSince,
                                    now,
                                    fullyOccludedThisTick);
                                if (wallEsc == PersistentWallBlockAction.BreakTargetLock &&
                                    ctx.CurVisPtr != IntPtr.Zero &&
                                    !ctx.VisIsWheeledOrTank &&
                                    !ctx.VisIsAir)
                                {
                                    h.Stance.WallBlockedIgnoreTargetPtr = ctx.CurVisPtr;
                                    h.Stance.WallBlockedTargetIgnoreUntil = now + 3.0f;
                                    __instance.visibleTarget = null;
                                    soldier.CurrentVisibleTarget = null;
                                    __instance.allowFireAtEnemy = false;
                                    __instance.aimingEnemy = false;
                                    __instance.shotFiresEnd = 0f;
                                    soldier.SetGunTriggerPressed(false);
                                    h.Stance.WallBlockedSince = 0f;
                                    h.Stance.WallBlockedTargetPtr = IntPtr.Zero;
                                    h.Stance.WallBlockedUntil = 0f;
                                    h.Emergent.NextPlanTime = AiCore.Min(h.Emergent.NextPlanTime, now);
                                    AiCore.EnqueueUrgentUnderFireWake(h, now + 0.12f);
                                }
                            }
                        }
                    }

                    if (now < h.Stance.WallBlockedUntil)
                    {
                        ctx.BlockFire = true;
                        ctx.WallBlocked = true;
                    }
                }
            }

            private static bool EvaluateRotateFriendlyFireAndFinalize(ref RotateFireContext ctx, out RotateAndFirePatchState outState)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                float dist = ctx.Dist;

                if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableFriendlyFireAvoidance))
                {
                    bool wasFFBlocked = now < h.Combat.FFBlockedUntil;
                    if (now >= h.Combat.NextFFCheckTime)
                    {
                        bool lineHitFriendly = IsFriendlyInLineOfFire(soldier, ctx.TargetPos, dist, ctx.Vet01, out Vector3 ffSidestepDir, out Soldier blockingFriend);
                        bool shootingDisguisedPlayer = lineHitFriendly &&
                                                       AiCore.HasAnyDisguisedHuman &&
                                                       AiCore.IsUnityAlive(blockingFriend) &&
                                                       blockingFriend.Pointer == ctx.CurVisPtr &&
                                                       AiCore.IsNonSquadSameFactionAttackingDisguisedHuman(soldier, blockingFriend);
                        bool effectiveBlock = lineHitFriendly && !shootingDisguisedPlayer;
                        CoverAndStancePolicy.EvaluateFriendlyFireBlockRecovery(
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
                            if (!wasFFBlocked || h.Combat.FFBlockedSince <= 0f || now < h.Combat.FFBlockedSince)
                                h.Combat.FFBlockedSince = now;

                            FriendlyFirePrevented++;
                            if (AiCore.IsUnityAlive(blockingFriend))
                            {
                                TryNudgeFriendlyOutOfFireCone(soldier, blockingFriend, ctx.TargetPos);
                            }

                            bool blockingFriendAnchoredOrPlayer = AiCore.IsUnityAlive(blockingFriend) &&
                                (AiCore.IsAnyHumanPlayerSoldier(blockingFriend) ||
                                 blockingFriend.IsOnCover() ||
                                 (!ReferenceEquals(blockingFriend.aiController, null) && !blockingFriend.aiController.IsMoving()));
                            if (!ctx.OnVehicle &&
                                !AiCore.IsChargingFast(h, now) &&
                                !soldier.isBleeding &&
                                !soldier.isInBodyAnimation &&
                                !soldier.isInHandsAnimation &&
                                !IsActivelyHeadingToEmplacement(soldier, now) &&
                                AiCore.CanBotMoveAutonomously(soldier) &&
                                CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(
                                    true,
                                    now,
                                    h.Combat.FFBlockedSince,
                                    h.Combat.NextFFSidestepTime,
                                    ctx.IsMoving,
                                    soldier.m_pose == SoldierPose.Prone,
                                    AiCore.UsingBipodFast(soldier),
                                    ctx.IsOnBridge,
                                    ctx.InPointBlankMelee,
                                    blockingFriendAnchoredOrPlayer))
                            {
                                TrySidestepFriendlyFireLane(
                                    __instance,
                                    soldier,
                                    h,
                                    myPos,
                                    ctx.TargetPos,
                                    dist,
                                    ffSidestepDir,
                                    blockingFriend,
                                    ctx.IsOnBridge,
                                    ctx.VisIsWheeledOrTank,
                                    now);
                            }
                        }
                        else
                        {
                            h.Combat.FFBlockedSince = 0f;
                            if (laneJustCleared &&
                                __instance.nextAvailableShotFires > now + 0.06f &&
                                now >= h.Combat.ThrowFireHoldUntil)
                            {
                                __instance.nextAvailableShotFires = now + 0.04f;
                            }
                        }
                    }

                    if (now < h.Combat.FFBlockedUntil)
                    {
                        ctx.BlockFire = true;
                    }
                }

                if (!ctx.IsMoving)
                {
                    TryApplyAntiStackSpacingStep(__instance, soldier, h, myPos, ctx.IsOnBridge, now, 2.5f);
                }

                bool clampDistForEmplacementShoot =
                    !ctx.InPointBlankMelee &&
                    !ctx.BlockFire &&
                    dist < 1.62f &&
                    TryResolvePointBlankTargetSoldier(__instance, out _, out bool isExposedEmpGunner) &&
                    isExposedEmpGunner;

                h.Combat.RotateFireFrame = new RotateAndFireFrameState
                {
                    Frame = ctx.CurFrame,
                    BlockFire = ctx.BlockFire,
                    WallBlocked = ctx.WallBlocked,
                    InPointBlankMelee = ctx.InPointBlankMelee,
                    IsMoving = ctx.IsMoving,
                    IsPeeking = ctx.IsPeeking,
                    HasCustomTarget = ctx.HasCustomTarget,
                    ClampDistForEmplacementShoot = clampDistForEmplacementShoot,
                    CustomTargetPos = ctx.CustomTargetPos
                };

                outState = new RotateAndFirePatchState
                {
                    ProfStamp = ctx.ProfStamp,
                    Handles = h,
                    PrevShotFiresEnd = ctx.PrevShotFiresEnd,
                    Dist = dist,
                    AimAngleDeg = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in ctx.TargetPos, in myPos)),
                    BlockFire = ctx.BlockFire,
                    WallBlocked = ctx.WallBlocked,
                    InPointBlankMelee = ctx.InPointBlankMelee,
                    TargetPtr = ctx.CurVisPtr
                };

                if (ctx.BlockFire)
                {
                    __instance.shotFiresEnd = 0f;
                    soldier.SetGunTriggerPressed(false);

                    if (ctx.WallBlocked && !ctx.IsPeeking && dist > 6.0f)
                    {
                        soldier.pointGunEndTime = AiCore.Min(soldier.pointGunEndTime, now);
                    }

                    bool blockedUnderFireTurn = VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(
                        AiCore.HasEnemyAndCanFireAtHimFast(__instance),
                        now < h.Vision.UnderFireUntil,
                        now < h.Combat.FFBlockedUntil,
                        now < h.Stance.WallBlockedUntil,
                        h.Vision.UnderFireAttackerPtr != IntPtr.Zero && h.Vision.UnderFireAttackerPtr == ctx.CurVisPtr);
                    if (!ctx.InPointBlankMelee && !ctx.IsMoving && !blockedUnderFireTurn)
                    {
                        Vector3 toTarget = AiCore.VecSub(in ctx.TargetPos, in myPos);
                        if (AiCore.HorizontalAngleToDirection(soldier, toTarget) > 8.0f)
                        {
                            AiCore.RotateBodyWithoutRaisingGun(soldier, toTarget, ctx.DeltaTime);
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

                if (!ctx.InPointBlankMelee)
                {
                    TryRefreshLiveAimingEnemy(__instance, soldier, ctx.CurVisPtr, myPos, ctx.TargetPos, dist, now);
                }

                return true;
            }

            public static void Postfix(SoldierAI __instance, RotateAndFirePatchState __state)
            {
                if (__state.Handles == null)
                    return;
                long postModStart = HitchProfiler.BeginModScope();
                try
                {
                    EvaluateRotateAndFirePostfix(__instance, ref __state);
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.RotateAndFire, postModStart);
                }
            }

            private static void EvaluateRotateAndFirePostfix(SoldierAI __instance, ref RotateAndFirePatchState __state)
            {
                try
                {
                    AiCore.SoldierFastHandles h = __state.Handles;
                    if (h != null && __state.ClampTorsoTwist && !__state.BlockFire && h.CachedLookRot != null)
                    {
                        h.CachedLookRot.leftRight = CoverAndStancePolicy.ClampTorsoTwistStep(
                            __state.PrevLeftRight,
                            h.CachedLookRot.leftRight,
                            __state.RawDeltaTime,
                            __state.MaxTorsoDegPerSec);
                    }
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
                            CoverAndStancePolicy.ShouldAllowSemiAutoFollowUpShot(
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
            }
        }

        // =====================================================================
        // GOAP Cover Lock De-Confliction (SoldierAI.CalculateMoveOrderDestination)
        // Vanilla SquadOrdersRoutine (0x180560895 -> 0x180559CC8) bypasses UnitCanChangeCover
        // every 2.0s and overwrites soldier.CoverPosition(...) whenever a GOAP Flanker,
        // Scavenger, Wall-Side Repositioner, or Tank-Cover seeker steps outside the 15m
        // moveOrderRadius! Preserve their assigned GOAP destination while locked.
        // =====================================================================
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
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __instance == null)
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
                        Transform myTr = (covH != null && covH.Tr != null) ? covH.Tr : soldier.transform;
                        Vector3 myPos = myTr != null ? myTr.position : Vector3.zero;
                        if (myTr != null && covH != null &&
                            AiCore.TrySyncAndGetActiveFlankWaypoint(covH, soldier, wpSq, myPos, now, out Vector3 activeWpPos, out Vector3 activeFinalPos, out bool wpArrived))
                        {
                            if (!wpArrived)
                            {
                                bool inTempCover = AiCore.ResolveTargetDestination(covH) == AiCore.CachedDestKind.CombatCover &&
                                                   AiCore.IsCombatCoverIntact(covH.CachedCover);
                                float holdSec = covH.Stance.PendingFlankEnRouteCoverEnteredAt > 0f
                                    ? (now - covH.Stance.PendingFlankEnRouteCoverEnteredAt)
                                    : 0f;
                                float enemyDist = __instance.HasEnemyAndCanFireAtHim ? __instance.distFromTarget : 999f;
                                if (inTempCover &&
                                    CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(
                                        soldier.isBleeding,
                                        AiCore.GetSuppressionFast(soldier),
                                        enemyDist,
                                        holdSec))
                                {
                                    return true;
                                }

                                __result = activeWpPos;
                                return false;
                            }

                            bool hasHumanInSq = AiCore.TryFindHumanPlayerInSquad(wpSq, out bool humanAlive, out Vector3 humanPos);
                            Vector3 finalObjRef = AiCore.VecSqrMag(in activeFinalPos) > 0.1f ? activeFinalPos : wpSq.moveOrderPosition;
                            float playerDistToWp = (hasHumanInSq && humanAlive) ? Vector3.Distance(humanPos, activeWpPos) : 999f;
                            float wpDistToObj = AiCore.VecSqrMag(in finalObjRef) > 0.1f ? Vector3.Distance(activeWpPos, finalObjRef) : 0f;
                            float playerDistToObj = (hasHumanInSq && humanAlive && AiCore.VecSqrMag(in finalObjRef) > 0.1f)
                                ? Vector3.Distance(humanPos, finalObjRef)
                                : -1f;
                            float rallyElapsed = covH.Stance.PendingFlankRallyStartedAt > 0f
                                ? (now - covH.Stance.PendingFlankRallyStartedAt)
                                : 0f;

                            if (!CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(
                                    hasHumanInSq,
                                    humanAlive,
                                    playerDistToWp,
                                    playerDistToObj,
                                    wpDistToObj,
                                    rallyElapsed,
                                    9.0f))
                            {
                                if (AiCore.ResolveTargetDestination(covH) == AiCore.CachedDestKind.CombatCover &&
                                    AiCore.IsCombatCoverIntact(covH.CachedCover) &&
                                    (covH.CachedCover.GetCoverPosition() - activeWpPos).sqrMagnitude <= 14.0f * 14.0f)
                                {
                                    return true;
                                }
                                __result = activeWpPos;
                                return false;
                            }

                            AiDestination nextCov = covH.Stance.PendingFlankNextCover;
                            AiCore.ClearPendingFlankWaypoint(covH);
                            if (AiCore.ResolveTargetDestination(covH) == AiCore.CachedDestKind.DestinationWaypoint)
                            {
                                soldier.CoverPosition(null);
                                AiCore.InvalidateTargetDestinationCache(soldier);
                                hasTargetDest = false;
                            }
                            if (!ReferenceEquals(nextCov, null) && nextCov.Pointer != IntPtr.Zero && !nextCov.IsCoverDestroyed())
                            {
                                soldier.CoverPosition(nextCov);
                                AiCore.InvalidateTargetDestinationCache(soldier);
                                __result = nextCov.GetCoverPosition();
                                return false;
                            }
                            if (AiCore.VecSqrMag(in finalObjRef) > 0.1f)
                            {
                                __result = finalObjRef;
                                return false;
                            }
                        }

                        if (!hasTargetDest && myTr != null)
                        {
                            bool moveOrderClose = wpSq.moveOrderPosition.sqrMagnitude > 0.1f &&
                                                  (myPos - wpSq.moveOrderPosition).sqrMagnitude <= 10.0f * 10.0f;
                            if (moveOrderClose)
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

                    if (!soldier.IsSquadLeader() && covH != null)
                    {
                        Squad followSq = AiCore.GetCachedSquad(covH, now) ?? soldier.joinedSquad;
                        if (followSq != null &&
                            followSq.order == Order.follow &&
                            followSq.Leader != null &&
                            followSq.Leader.IsAlive &&
                            AiCore.IsAnyHumanPlayerSoldier(followSq.Leader) &&
                            covH.Tr != null &&
                            followSq.Leader.transform != null)
                        {
                            Vector3 myFollowPos = covH.Tr.position;
                            Vector3 ldrFollowPos = followSq.Leader.transform.position;
                            float distSqToLeader = AiCore.VecDistSq(in myFollowPos, in ldrFollowPos);
                            if (CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(
                                    true,
                                    AiCore.IsHumanSoldierAfk(followSq.Leader, now, 25.0f),
                                    distSqToLeader,
                                    soldier.isBleeding,
                                    AiCore.IsReloadingFast(soldier),
                                    AiCore.GetSuppressionFast(soldier)))
                            {
                                covH.Stance.CoverSettledUntil = 0f;
                                covH.Stance.LocalCoverProtectedUntil = 0f;
                                covH.Stance.CoverArrivedTime = 0f;
                                covH.Stance.SettledCoverPtr = IntPtr.Zero;
                                covH.Goap.Plan.LockUnitCoverChange = false;
                                return true;
                            }
                        }
                    }

                    bool settledCoverLocked = false;
                    bool attackerLeftBehind = false;
                    if (covH != null && soldier.IsOnCover())
                    {
                        bool intactCover = AiCore.ResolveTargetDestination(covH) == AiCore.CachedDestKind.CombatCover &&
                                           AiCore.IsCombatCoverIntact(covH.CachedCover);
                        float attackerMinDwell = CoverAndStancePolicy.ComputeAttackerCoverMinDwell(
                            now < covH.Vision.UnderFireUntil || (covH.Stance.LastCoverEngageTime > 0f && now - covH.Stance.LastCoverEngageTime <= 4.0f),
                            GetCoverDisciplineHoldScale());
                        bool inAttackerMinDwell = intactCover &&
                                                  covH.Stance.CoverArrivedTime > 0f &&
                                                  (now - covH.Stance.CoverArrivedTime) < attackerMinDwell &&
                                                  !CheckLocalDirectionalCoverBreakThreat(soldier, covH, now);
                        Squad lockSq = AiCore.GetCachedSquad(covH, now);
                        bool inMoveArea = lockSq == null || covH.Tr == null || lockSq.IsInsideMoveOrderArea(covH.Tr.position);
                        string lockFac = AiCore.GetCachedFaction(covH, now);
                        bool isDefLock = IsSquadActivelyDefendingHeldObjective(lockSq, lockFac);
                        bool engagedRecently = covH.Stance.LastCoverEngageTime > 0f && (now - covH.Stance.LastCoverEngageTime) <= 6.0f;
                        SquadTask lockTask = lockSq != null ? lockSq.currentTask : null;
                        bool inObjZone = (lockTask == null || lockTask.Pointer == IntPtr.Zero || covH.Tr == null)
                            ? inMoveArea
                            : lockTask.IsInsideTaskArea(covH.Tr.position, 1.0f);
                        SquadBlackboard lockBoard = default;
                        bool objTickingAgainst = lockSq != null &&
                                                 _squadBlackboards.TryGetValue(lockSq.Pointer, out lockBoard) &&
                                                 lockBoard.IsObjectiveTickingAgainstUs(now);
                        bool criticalContest = objTickingAgainst && lockBoard.ObjectiveCaptureProgress >= 0.20f;
                        bool isFortifiedBeachCover = intactCover &&
                                                     covH.CachedCover != null &&
                                                     covH.CachedCover.Pointer != IntPtr.Zero &&
                                                     GetOrCacheStaticCoverMeta(covH.CachedCover, covH.CachedCover.Pointer).IsFortifiedOrTrench;
                        bool anchoredBeach = covH.Tr != null &&
                                             AiCore.IsDefenderAnchoredOverlookingActiveBeach(
                                                 lockSq, covH.Tr.position, isDefLock, intactCover, isFortifiedBeachCover);
                        bool anchoredFortified = anchoredBeach ||
                                                 (covH.Tr != null &&
                                                  AiCore.IsDefenderAnchoredInFortifiedPosition(
                                                      lockSq, covH.Tr.position, isDefLock, intactCover, isFortifiedBeachCover));
                        float contestSuppCap = (isDefLock && objTickingAgainst) ? 48.0f : 22.0f;
                        attackerLeftBehind = CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(
                            isDefLock,
                            inMoveArea,
                            inObjZone,
                            objTickingAgainst,
                            engagedRecently,
                            inAttackerMinDwell,
                            keepSpecialTask: soldier.isBleeding || soldier.GetSuppressionValue() >= contestSuppCap,
                            anchoredOverlookingBeach: anchoredBeach,
                            isFortifiedDefenderPosition: anchoredFortified,
                            isCriticalContest: criticalContest);
                        if (attackerLeftBehind &&
                            isDefLock &&
                            objTickingAgainst &&
                            !inObjZone &&
                            !EmergentRuntimeBridge.TryAuthorizeDefenderCoverReleaseForContest(
                                soldier, covH, lockSq, lockTask, lockFac, lockBoard.ObjectiveCaptureProgress, isFortifiedBeachCover, now))
                        {
                            attackerLeftBehind = false;
                        }
                        if (attackerLeftBehind)
                        {
                            covH.Goap.Plan.LockUnitCoverChange = false;
                        }
                        if (inAttackerMinDwell)
                        {
                            settledCoverLocked = true;
                        }
                        else if (!attackerLeftBehind && now < covH.Stance.CoverSettledUntil)
                        {
                            settledCoverLocked = engagedRecently ||
                                                 inMoveArea ||
                                                 isDefLock ||
                                                 (intactCover && !CheckLocalDirectionalCoverBreakThreat(soldier, covH, now));
                        }
                    }

                    bool protectedCover =
                        (!attackerLeftBehind && AiCore.IsHotEnabled(AiCore.HotFlag.EnableEmergentDecisionEngine) && HasActiveGoapCoverLock(ptr, now)) ||
                        (covH != null && !attackerLeftBehind && now < covH.Stance.LocalCoverProtectedUntil) ||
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
            public static bool Prefix(Soldier __instance, AiDestination __0)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                        ReferenceEquals(__0, null) ||
                        __0.Pointer == IntPtr.Zero ||
                        ReferenceEquals(__instance, null) ||
                        __instance.Pointer == IntPtr.Zero ||
                        !__instance.IsAI())
                    {
                        return true;
                    }

                    IntPtr destPtr = __0.Pointer;
                    Vehicle v = AiCore.TryGetVehicleHandles(destPtr, out AiCore.VehicleFastHandles vh)
                        ? vh.Ref
                        : (__0.IsVehicle() ? __0.TryCast<Vehicle>() : null);
                    if (v == null || v.Pointer == IntPtr.Zero)
                        return true;

                    if (VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(
                            isAiSoldier: true,
                            vehicleLocked: v.IsLocked(),
                            vehicleDisabled: v.IsDisabled(),
                            vehicleCoverDestroyed: v.IsCoverDestroyed(),
                            isAutoTransportOrLandingCraft: v.TryCast<AutoTransportVehicle>() != null))
                    {
                        if (__instance.IsOnVehicle() && __instance.GetCurrentVehicle()?.Pointer == v.Pointer)
                            return true;

                        MarkVehicleUnreachableForBotAndSquad(__instance, v, 120.0f);
                        if (__instance.HasDestinationAssigned && AiCore.GetRawTargetDestinationPtr(__instance) != IntPtr.Zero)
                            __instance.CoverPosition(null);
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null) || __instance.Pointer == IntPtr.Zero)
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
        [CompatDomain(CompatYieldFlags.FriendlyVehicleRightOfWay)]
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
                return NativeDetourHelper.TryInstall<CombatCover, NativeIsCoverAvailableDelegate>(
                    "NativeMethodInfoPtr_IsCoverAvailable_Public_Virtual_Final_New_Boolean_Vector3_String_0",
                    "IsCoverAvailable",
                    "System.Boolean",
                    NativeIsCoverAvailableDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origIsCoverAvailable,
                    "UnityEngine.Vector3", "System.String");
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
                if (orig == 0 || !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero)
                    return orig;

                return EvaluateIsCoverAvailablePostfix(selfPtr, null, in shootDirection, factionStrPtr, null)
                    ? (byte)1
                    : (byte)0;
            }

            public static void Postfix(CombatCover __instance, Vector3 __0, string __1, ref bool __result)
            {
                if (!__result || !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null))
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
                    IntPtr querySoldierPtr = CoverAndStancePolicy.ActiveCoverQuerySoldierPtr;
                    if (CoverAndStancePolicy.CoverReservations.IsReservedByOther(covPtr, querySoldierPtr, nowAvail))
                    {
                        AiCore.CoverReservationsBlockedCount++;
                        return false;
                    }

                    string resolvedFaction = factionOrNull;
                    bool resolvedFactionChecked = factionOrNull != null;
                    StaticCoverMeta cachedMeta = default;
                    bool hasCovMeta = false;
                    bool isVehCov = false;

                    if (CoverAndStancePolicy.CoverReservations.Count > 0 || AiCore.WorldSoldierCount > 0)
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

                    bool wallSideEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.EnableSmartWallSideCover);
                    bool ffEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.EnableFriendlyFireAvoidance);
                    bool vehRowEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.FriendlyVehicleRightOfWay);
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
                                if (!resolvedFactionChecked)
                                {
                                    resolvedFactionChecked = true;
                                    if (!AiCore.IsIl2CppStringNullOrEmptyFast(factionStrPtr))
                                        AiCore.TryGetIl2CppStringCached(factionStrPtr, out resolvedFaction);
                                }
                                if (!hasCovMeta)
                                {
                                    isVehCov = cov.IsVehicle();
                                    cachedMeta = GetOrCacheStaticCoverMeta(cov, covPtr, cacheIfStatic: !isVehCov);
                                    hasCovMeta = true;
                                }

                                if (AiCore.IsCoverInPlayerAimLane(cachedMeta.Pos, threatDir, resolvedFaction))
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

                    if (VisionConfig.EnableEmergentDecisionEngine != null &&
                        VisionConfig.EnableEmergentDecisionEngine.Value &&
                        querySoldierPtr != IntPtr.Zero &&
                        !isVehCov &&
                        AiCore.TryGetSoldierHandles(querySoldierPtr, out AiCore.SoldierFastHandles qH) &&
                        qH != null &&
                        AiCore.IsUnityAlive(qH.Tr))
                    {
                        if (!resolvedFactionChecked)
                        {
                            resolvedFactionChecked = true;
                            if (!AiCore.IsIl2CppStringNullOrEmptyFast(factionStrPtr))
                                AiCore.TryGetIl2CppStringCached(factionStrPtr, out resolvedFaction);
                        }
                        if (!string.IsNullOrEmpty(resolvedFaction))
                        {
                            if (!hasCovMeta)
                            {
                                cachedMeta = GetOrCacheStaticCoverMeta(cov, covPtr, cacheIfStatic: true);
                                hasCovMeta = true;
                            }
                            bool qHasRadio = !ReferenceEquals(qH.CachedSquad, null) &&
                                             qH.CachedSquad.Pointer != IntPtr.Zero &&
                                             _squadBlackboards.TryGetValue(qH.CachedSquad.Pointer, out SquadBlackboard qKzBb) &&
                                             qKzBb.IsConnectedToRadioNet;
                            if (EmergentRuntimeBridge.IsPointInKnownKillzone(
                                    resolvedFaction,
                                    cachedMeta.Pos,
                                    AiCore.FastGetPosition(qH.Tr),
                                    qHasRadio,
                                    nowAvail,
                                    out bool kzHasSh,
                                    out Vector3 kzShPos,
                                    out _) &&
                                CommandAndHqPolicy.IsCoverExposedToKillzone(
                                    cachedMeta.Pos.x,
                                    cachedMeta.Pos.z,
                                    cachedMeta.FwdFlat.x,
                                    cachedMeta.FwdFlat.z,
                                    cachedMeta.LookWideness,
                                    kzHasSh,
                                    kzShPos.x,
                                    kzShPos.z))
                            {
                                return false;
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
                            !cachedMeta.IsFortifiedOrTrench &&
                            cachedMeta.LookWideness < 175f &&
                            (SoldierPose)cachedMeta.Pose != SoldierPose.Prone &&
                            !GetStaticCoverIsIndoorCached(covPtr, coverPos, now))
                        {
                            Vector3 barrierDir = AiCore.VecSqrMag(in cachedMeta.FwdFlat) > 0.001f ? cachedMeta.FwdFlat : threatDir;
                            if (!IsCombatCoverPhysicallySheltered(coverPos, barrierDir) &&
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
                        Vector3 eyePos = AiCore.Vec3(covBasePos.x, covBasePos.y + 1.52f, covBasePos.z);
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

        private static bool _insideSendUnitsToCovers;
        private static int _sendUnitsToCoversFrame;

        [HarmonyPatch(typeof(Squad), nameof(Squad.SendUnitsToCovers))]
        [CompatDomain(CompatYieldFlags.MacroObjectiveDirector)]
        public static class Squad_SendUnitsToCovers_Patch
        {
            public static void Prefix(Squad __instance, ref Vector3 __0, ref float __1, out long __state)
            {
                __state = HitchProfiler.Begin();
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __instance == null)
                        return;

                    if (__instance.Leader != null && !AiCore.IsLocallyOwnedBot(__instance.Leader))
                        return;

                    _insideSendUnitsToCovers = true;
                    _sendUnitsToCoversFrame = AiCore.FastFrameCount;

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

                        bool preserveDefenderPerimeterCover =
                            __instance.order == Order.defend ||
                            IsSquadActivelyDefendingHeldObjective(__instance, __instance.Leader != null ? AiCore.GetCachedFaction(__instance.Leader) : null);

                        if (preserveDefenderPerimeterCover)
                        {
                            float maxDefSpread = taskRadius * 1.15f;
                            __1 = Mathf.Min(Mathf.Max(__1, taskRadius), maxDefSpread);
                        }
                        else if (dTaskSqXZ <= 8.0f * 8.0f)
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

                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableSmartWallSideCover))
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

            public static void Postfix(Squad __instance, long __state)
            {
                try
                {
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) &&
                        !ReferenceEquals(__instance, null) &&
                        !ReferenceEquals(__instance.units, null) &&
                        (__instance.Leader == null || AiCore.IsLocallyOwnedBot(__instance.Leader)))
                    {
                        float now = AiCore.FastTime;
                        var units = __instance.units;
                        int count = units.Count;
                        for (int i = 0; i < count; i++)
                        {
                            Soldier u = units[i];
                            if (!AiCore.IsUnityAlive(u) ||
                                !AiCore.IsLocallyOwnedBot(u) ||
                                AiCore.IsSoldierInVehicleOrTransition(u) ||
                                AiCore.HasSurrendedFast(u))
                            {
                                continue;
                            }

                            AiCore.SoldierFastHandles uh = AiCore.GetOrCreateSoldierHandles(u);
                            if (ReferenceEquals(uh, null))
                                continue;
                            SoldierAI uAi = uh.Ai ?? u.aiController;
                            if (ReferenceEquals(uAi, null))
                                continue;

                            // Stagger stationary peel-outs so a quiet squad responds like humans (SL & vets first).
                            if (!AiCore.HasPathFast(uAi) && !uAi.HasPathRequest && now >= uAi.moveDirectlyToward_end)
                            {
                                bool isEmerg = AiCore.GetSuppressionFast(u) >= 18f ||
                                               u.isBleeding ||
                                               u.IsCharging() ||
                                               (AiCore.HasEnemyAndCanFireAtHimFast(uAi) && uAi.distFromTarget <= 16f) ||
                                               SoldierOrderArbiter.GetActivePriority(in uh.OrderLease, now) >= SoldierOrderPriority.GrenadeEvade;
                                if (!isEmerg)
                                {
                                    float j = ((AiCore.GetDeterministicHash(uh.Ptr, 223) ^ (int)(now * 2f)) & 63) / 63f;
                                    float delay = CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(
                                        u.IsSquadLeader(), GetVeterancy01(u), j, false);
                                    if (delay > 0.05f)
                                        uAi.LockPathCalculationFor(delay);
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    _insideSendUnitsToCovers = false;
                    HitchProfiler.End(HitchBucket.VanSendCovers, __state);
                }
            }
        }

        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.Stop))]
        public static class SoldierAI_Stop_Patch
        {
            public static bool Prefix(SoldierAI __instance, bool __0)
            {
                try
                {
                    if (!_insideSendUnitsToCovers ||
                        __0 ||
                        _sendUnitsToCoversFrame != AiCore.FastFrameCount ||
                        ReferenceEquals(__instance, null) ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return true;
                    }

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h) ||
                        AiCore.IsSoldierInVehicleOrTransition(h.Ref) ||
                        !AiCore.HasPathFast(__instance))
                    {
                        return true;
                    }

                    float now = AiCore.FastTime;
                    if (now < __instance.moveDirectlyToward_end)
                        return true;

                    bool isEmerg = AiCore.GetSuppressionFast(h.Ref) >= 18f ||
                                   h.Ref.isBleeding ||
                                   h.Ref.IsCharging() ||
                                   (AiCore.HasEnemyAndCanFireAtHimFast(__instance) && __instance.distFromTarget <= 16f) ||
                                   SoldierOrderArbiter.GetActivePriority(in h.OrderLease, now) >= SoldierOrderPriority.GrenadeEvade;
                    if (isEmerg)
                        return true;

                    float j = ((AiCore.GetDeterministicHash(h.Ptr, 193) ^ (int)(now * 2f)) & 63) / 63f;
                    float delay = CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(
                        h.Ref.IsSquadLeader(), GetVeterancy01(h.Ref), j, false);
                    h.Combat.DeferredSquadOrderRepathAt = now + delay;
                    __instance.pathRefreshTime = AiCore.Max(__instance.pathRefreshTime, now + delay + 0.15f);
                    SmoothOrderPivotsCount++;
                    return false;
                }
                catch { }
                return true;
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
                return NativeDetourHelper.TryInstall<Squad, NativeGetCoveredPositionDelegate>(
                    "NativeMethodInfoPtr_GetCoveredPositionInArea_Public_AiDestination_0",
                    "GetCoveredPositionInArea",
                    "AiDestination",
                    NativeGetCoveredPositionDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origGetCoveredPos);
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

                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                        !AiCore.IsHotEnabled(AiCore.HotFlag.EnableSmartWallSideCover))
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
