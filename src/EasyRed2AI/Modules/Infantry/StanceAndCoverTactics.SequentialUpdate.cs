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
        private static IntPtr _activeSequentialUpdateSoldierPtr;

        // =====================================================================
        // PATCH 1A: Soldier.SetAlertedFor (Single-Pass Cold-Alert Unlock)
        // Eliminates the 2-cycle queue stall (> 30m) where vanilla calls
        // SetAlertedFor() mid-GetBestVisibleEnemy and rejects the target for 2.5s
        // before SequentialUpdate.Prefix ever sees now < alertEndTime.
        // =====================================================================
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SetAlertedFor))]
        [NativeDetourTarget(typeof(Soldier), nameof(Soldier.SetAlertedFor), typeof(float))]
        public static class Soldier_SetAlertedFor_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeSetAlertedForDelegate(IntPtr selfPtr, float time, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeSetAlertedForDelegate _nativeDetourDelegate;
            private static NativeSetAlertedForDelegate _origSetAlertedFor;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<Soldier, NativeSetAlertedForDelegate>(
                    "NativeMethodInfoPtr_SetAlertedFor_Public_Void_Single_0",
                    "SetAlertedFor",
                    "System.Void",
                    NativeSetAlertedForDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origSetAlertedFor,
                    "System.Single");
            }

            private static void NativeSetAlertedForDetour(IntPtr selfPtr, float time, IntPtr methodInfo)
            {
                _origSetAlertedFor?.Invoke(selfPtr, time, methodInfo);
                if (_activeSequentialUpdateSoldierPtr == IntPtr.Zero ||
                    selfPtr != _activeSequentialUpdateSoldierPtr ||
                    !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                    !AiCore.IsHotEnabled(AiCore.HotFlag.EnableDynamicHumanReactionTime))
                {
                    return;
                }

                if (AiCore.TryGetSoldierHandlesByPtr(selfPtr, out AiCore.SoldierFastHandles h) && AiCore.IsUnityAlive(h.Ref))
                {
                    float unlockedStart = AiCore.FastTime - 2.55f;
                    if (h.Ref.alertStartTime > unlockedStart)
                        h.Ref.alertStartTime = unlockedStart;
                }
            }

            public static void Postfix(Soldier __instance)
            {
                if (_activeSequentialUpdateSoldierPtr == IntPtr.Zero ||
                    ReferenceEquals(__instance, null) ||
                    __instance.Pointer != _activeSequentialUpdateSoldierPtr ||
                    !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                    !AiCore.IsHotEnabled(AiCore.HotFlag.EnableDynamicHumanReactionTime))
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
        [CompatDomain(CompatYieldFlags.AutoPeekOverCover)]
        [CompatDomain(CompatYieldFlags.LiveGrenadeReflexes)]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static partial class SoldierAI_SequentialUpdate_Patch
        {
            public struct SequentialUpdateState
            {
                public AiCore.SoldierFastHandles Handles;
                public bool WasBleeding;
                public bool SkippedForPing;
                public bool SkippedForGrenadeEvade;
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
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null) || AiCore.FastTimeScale <= 0.01f)
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    __state.Handles = h;
                    if (!AiCore.IsLocallyOwnedBot(h))
                        return true;
                    if (AiCore.IsSoldierInVehicleOrTransition(h.Ref))
                    {
                        if (AiCore.IsOnVehicleFast(h.Ref) &&
                            !h.Ref.IsEnteringVehicle &&
                            !h.Ref.IsExitingFromVehicle() &&
                            !AiCore.HasSurrendedFast(h.Ref))
                        {
                            TryUpdateOpenMountGunnerDucking(h.Ref, h, AiCore.FastTime);
                            if (h.PendingEmplacementPtr != IntPtr.Zero)
                            {
                                h.PendingEmplacementPtr = IntPtr.Zero;
                                h.PendingEmplacementUntil = 0f;
                            }
                        }
                        return true;
                    }
                    if (AiCore.HasSurrendedFast(h.Ref))
                        return true;

                    Soldier soldier = h.Ref;
                    __state.PrevPointGunEndTime = soldier.pointGunEndTime;

                    if (HasActiveLiveGrenadesFast() &&
                        AiCore.IsHotEnabled(AiCore.HotFlag.LiveGrenadeReflexes))
                    {
                        float nowGren = AiCore.FastTime;
                        Vector3 myGrenPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, AiCore.FastFrameCount) : AiCore.VecZero;
                        bool onBridgeGren = AiCore.IsHotEnabled(AiCore.HotFlag.EnableBridgeCrossingDiscipline) &&
                                            AiCore.IsOnBridgeOrNarrowCrossing(myGrenPos);
                        if (onBridgeGren)
                            h.Stance.NoProneUntil = nowGren + 3.5f;

                        if (TryHandleLiveGrenadeReflex(__instance, soldier, h, GetPersonality(soldier), GetVeterancy01(soldier), onBridgeGren, nowGren))
                        {
                            ClearCombatTargetingForGrenadeEscape(__instance, soldier, h);
                            __state.SkippedForGrenadeEvade = true;
                            runVanilla = false;
                            return false;
                        }
                    }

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
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableThreatSectorConcentration))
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
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableDynamicHumanReactionTime))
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
                        if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableThreatSectorConcentration) &&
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

                    // Smooth transition & anti-lockstep path refreshes (landing-dash handoff, deferred squad order
                    // pivots, and seamless async periodic refreshes without vanilla's 0x18055EFA9 Stop(true) freeze).
                    if (!AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                        !soldier.isInBodyAnimation &&
                        !AiCore.IsCarryingBodyFast(soldier) &&
                        !AiCore.HasSurrendedFast(soldier))
                    {
                        bool isEmergMove = seqPreSupp >= 18f ||
                                           soldier.isBleeding ||
                                           soldier.IsCharging() ||
                                           (AiCore.HasEnemyAndCanFireAtHimFast(__instance) && __instance.distFromTarget <= 16f) ||
                                           SoldierOrderArbiter.GetActivePriority(in h.OrderLease, nowSeq) >= SoldierOrderPriority.GrenadeEvade;

                        if (h.Combat.HasLandingDashActive)
                        {
                            bool reachedFanSpot = AiCore.IsUnityAlive(h.Tr) &&
                                                  AiCore.VecDistSq(AiCore.FastGetPosition(h.Tr), h.Combat.ReservedPathDestPos) <= 2.4f * 2.4f;
                            if (reachedFanSpot || nowSeq >= __instance.moveDirectlyToward_end || !AiCore.HasPathFast(__instance))
                            {
                                h.Combat.HasLandingDashActive = false;
                                if (nowSeq < __instance.moveDirectlyToward_end)
                                    __instance.moveDirectlyToward_end = 0f;

                                float dashJ = ((AiCore.GetDeterministicHash(h.Ptr, 197) ^ (int)(nowSeq * 2f)) & 63) / 63f;
                                float stagger = CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(
                                    soldier.IsSquadLeader(), GetVeterancy01(soldier), dashJ, isEmergMove);
                                if (stagger <= 0.12f)
                                {
                                    AiCore.ResetBotPathLockout(__instance);
                                    __instance.MoveDestination = __instance.CalculateMoveOrderDestination();
                                    __instance.UpdatePath();
                                }
                                else
                                {
                                    h.Combat.DeferredSquadOrderRepathAt = nowSeq + stagger;
                                    __instance.LockPathCalculationFor(stagger);
                                }
                            }
                        }

                        if (nowSeq >= __instance.moveDirectlyToward_end &&
                            AiCore.HasPathFast(__instance) &&
                            !__instance.HasPathRequest &&
                            !__instance.PathCalculationLocked)
                        {
                            bool deferredDue = h.Combat.DeferredSquadOrderRepathAt > 0f && nowSeq >= h.Combat.DeferredSquadOrderRepathAt;
                            bool periodicDue = nowSeq > __instance.pathRefreshTime;
                            if (deferredDue || periodicDue)
                            {
                                h.Combat.DeferredSquadOrderRepathAt = 0f;
                                __instance.MoveDestination = __instance.CalculateMoveOrderDestination();
                                __instance.UpdatePath();
                                MidStrideRefreshesCount++;
                            }
                        }
                    }

                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableEmergentDecisionEngine) &&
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

            private struct SeqUpdateContext
            {
                public SoldierAI Ai;
                public Soldier Soldier;
                public AiCore.SoldierFastHandles H;
                public SequentialUpdateState State;
                public IntPtr Ptr;
                public float Now;
                public Vector3 MyPos;
                public Vector3 MyFwd;
                public float Vet01;
                public SoldierPersonality Personality;
                public float Suppression;
                public bool IsOnBridge;
                public float MaxPeekSupp;
                public float DuckBackSupp;
                public float PeekCooldown;

                public IntPtr CurVisPtr;
                public AiCore.SoldierFastHandles CurVisSolH;
                public AiCore.VehicleFastHandles CurVisVehH;
                public bool CurVisNonUnit;
                public Spottable CurVis;
                public bool CurVisIsWheeledOrTank;

                public bool IsPeeking;
                public bool IsEvadingArmor;
                public bool ThrewOrRetriedGrenade;
                public bool IsGunner;
                public AttachmentBipod Bipod;
                public bool IsHighBipodStanding;
                public float Dist;
                public bool StandingOnVehicleHull;
                public bool InHullStepOff;
                public bool IsRepairingVehicle;
                public bool IsHealingTeammate;
                public bool IsStaffingEmplacement;
                public bool EmergentHandlesCqb;
                public bool InPointBlankMelee;
                public Soldier MeleeEnemy;

                public bool HasMoveIntent;
                public bool IsEffectivelyMoving;
                public bool InFallbackSprint;
                public bool IsFleeingOrCoverSeeking;
                public bool EnemyPlaneOverhead;
                public bool SeqHasEnemyFire;
                public bool SeqReloadNoBolt;
                public bool SeqMustReload;
                public bool IsCornerLeaning;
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

                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || AiCore.FastTimeScale <= 0.01f || h == null || !AiCore.IsUnityAlive(soldier) || !AiCore.IsUnityAlive(h.Tr) || !AiCore.IsAliveFast(soldier) || AiCore.IsAnyHumanPlayerSoldier(soldier))
                        return;

                    if (__state.SkippedForPing || __state.SkippedForGrenadeEvade || AiCore.ShouldSkipBotCycleForNetworkPing())
                    {
                        if (!__state.SkippedForGrenadeEvade &&
                            AiCore.IsLocallyOwnedBot(h) &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier))
                        {
                            __instance.actualPose = soldier.m_pose;
                        }
                        return;
                    }

                    IntPtr ptr = h.Ptr;
                    float now = AiCore.FastTime;

                    CheckAndApplyFieldPromotion(soldier);

                    if (!AiCore.IsLocallyOwnedBot(h) || AiCore.HasSurrendedFast(soldier))
                        return;

                    if (AiCore.IsSoldierInVehicleOrTransition(soldier))
                    {
                        h.Combat.WasInVehicleOrTransition = true;
                        if (AiCore.IsOnVehicleFast(soldier))
                        {
                            SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.VehicleRepairOrReboard);
                            h.Goap.LastRepairVehiclePtr = IntPtr.Zero;
                            h.Goap.LastRepairReboardUntil = 0f;
                            h.Goap.RemountCooldownUntil = 0f;
                            h.Goap.RemountTargetVehiclePtr = IntPtr.Zero;
                        }
                        return;
                    }

                    if (h.Combat.WasInVehicleOrTransition)
                    {
                        h.Combat.WasInVehicleOrTransition = false;
                        h.Combat.PostDismountReadyWindowUntil = now + 2.5f;
                        h.Combat.LastVehicleDismountTime = now;
                        if (!soldier.isSprinting && soldier.pointGunEndTime < now + 1.5f)
                            soldier.pointGunEndTime = now + 2.5f;
                        if (CoverAndStancePolicy.EvaluatePostDismountShotTimerClamp(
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

                    HandlePlayerTankCrewShelter(__instance, soldier, h, myPos, now);
                    TickBotInventoryWeightAndDelayedWeaponRefill(h, soldier, now);

                    float vet01 = GetVeterancy01(soldier);
                    SoldierPersonality personality = GetPersonality(soldier);
                    float suppression = AiCore.GetSuppressionFast(soldier);

                    if (TryTickSectorOverrunLastStandExpiry(__instance, soldier, h, now))
                    {
                        __instance.actualPose = soldier.m_pose;
                        return;
                    }

                    if (VisionConfig.EnableShellShockSurrender.Value &&
                        suppression >= 52f &&
                        TryEvaluateShellShockSurrender(__instance, soldier, personality, vet01, suppression))
                    {
                        __instance.actualPose = soldier.m_pose;
                        return;
                    }

                    bool isOnBridge = AiCore.IsHotEnabled(AiCore.HotFlag.EnableBridgeCrossingDiscipline) &&
                                      AiCore.IsOnBridgeOrNarrowCrossing(myPos);
                    if (isOnBridge)
                        h.Stance.NoProneUntil = now + 3.5f;

                    if (!HasActiveLiveGrenadesFast() &&
                        h.Stance.PostGrenadeCoverReselectUntil > 0f &&
                        TryHandleLiveGrenadeReflex(__instance, soldier, h, personality, vet01, isOnBridge, now))
                    {
                        __instance.actualPose = soldier.m_pose;
                        return;
                    }

                    if (TryTickAiBuddyFieldStabilization(__instance, soldier, h, suppression, now))
                    {
                        __instance.actualPose = soldier.m_pose;
                        return;
                    }

                    GetEffectivePeekParameters(soldier, vet01, out float maxPeekSupp, out float duckBackSupp, out float peekCooldown);

                    var ctx = new SeqUpdateContext
                    {
                        Ai = __instance,
                        Soldier = soldier,
                        H = h,
                        State = __state,
                        Ptr = ptr,
                        Now = now,
                        MyPos = myPos,
                        MyFwd = myFwd,
                        Vet01 = vet01,
                        Personality = personality,
                        Suppression = suppression,
                        IsOnBridge = isOnBridge,
                        MaxPeekSupp = maxPeekSupp,
                        DuckBackSupp = duckBackSupp,
                        PeekCooldown = peekCooldown
                    };

                    ResolveSequentialTargetHysteresisAndStanceLifts(ref ctx);
                    bool enterTankAndHvtBlock = AiCore.IsHotEnabled(AiCore.HotFlag.PreventSmallArmsFireAtTanks) &&
                                                ctx.CurVisPtr != IntPtr.Zero &&
                                                ctx.CurVisIsWheeledOrTank;
                    if (enterTankAndHvtBlock)
                    {
                        EvaluateSequentialArmorThreatDetection(ref ctx);
                    }
                    EvaluateSequentialMultiTargetHvtPriority(ref ctx);
                    HandleSequentialGrenadesMeleeAndEmergent(ref ctx);
                    EvaluateSequentialCoverIntegrityAndStealth(ref ctx);
                    ApplySequentialCombatAndCoverStance(ref ctx);
                    UpdateSequentialCornerLeanAndPosture(ref ctx);
                }
                catch { }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.ModSeqUpdate, modPostStart);
                }
            }

            private static void HandlePlayerTankCrewShelter(SoldierAI __instance, Soldier soldier, AiCore.SoldierFastHandles h, Vector3 myPos, float now)
            {
                if (h.Goap.PlayerTankCrewShelterUntil <= 0f)
                    return;

                Squad crewSq = AiCore.GetCachedSquad(h, now);
                if (now >= h.Goap.PlayerTankCrewShelterUntil ||
                    ReferenceEquals(crewSq, null) ||
                    crewSq.Pointer == IntPtr.Zero ||
                    !AiCore.HasAnyHumanPlayerInSquad(crewSq))
                {
                    h.Goap.PlayerTankCrewShelterUntil = 0f;
                    return;
                }

                if (AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.VehicleRepair ||
                    HasRealPrimaryWithAmmo(soldier))
                {
                    return;
                }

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
                        return;
                    }
                }

                if (!AiCore.IsOnCoverFast(h))
                {
                    if (TrySeekNearbyCover(__instance, soldier))
                        h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.0f);
                }
                else
                {
                    h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.0f);
                }
            }

        }
    }
}
