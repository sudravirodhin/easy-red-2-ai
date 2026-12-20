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
        [CompatDomain(CompatYieldFlags.AutoPeekOverCover)]
        [CompatDomain(CompatYieldFlags.LiveGrenadeReflexes)]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class SoldierAI_SequentialUpdate_Patch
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
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null) || AiCore.FastTimeScale <= 0.01f)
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
                        ModCompat.IsEnabled(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes))
                    {
                        float nowGren = AiCore.FastTime;
                        Vector3 myGrenPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, AiCore.FastFrameCount) : AiCore.VecZero;
                        bool onBridgeGren = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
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

                    if (!VisionConfig.EnableMod.Value || AiCore.FastTimeScale <= 0.01f || h == null || !AiCore.IsUnityAlive(soldier) || !AiCore.IsUnityAlive(h.Tr) || !AiCore.IsAliveFast(soldier) || AiCore.IsAnyHumanPlayerSoldier(soldier))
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
                            SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.VehicleRepairOrReboard);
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

                    bool isOnBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value &&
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
                    bool enterTankAndHvtBlock = VisionConfig.PreventSmallArmsFireAtTanks.Value &&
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

            private static void ResolveSequentialTargetHysteresisAndStanceLifts(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                SequentialUpdateState __state = ctx.State;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                Vector3 myFwd = ctx.MyFwd;
                float suppression = ctx.Suppression;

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

                                if (CoverAndStancePolicy.ShouldKeepCommittedTarget(prevDist, newDist, prevAngle, newAngle, committed) && soldier.CanSee(prevVis))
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
                    else if (ctx.IsOnBridge)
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
                    bool urgentDuck = CoverAndStancePolicy.ShouldDuckCoverForReload(AiCore.IsReloadingWithoutBoltFast(soldier), soldier.MustReload()) ||
                                      suppression > ctx.DuckBackSupp ||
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
                                                now >= h.Stance.PostDuckCrouchFloorUntil &&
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
                        h.Stance.NextPeekAllowedTime = now + ctx.PeekCooldown + cdJitter;
                        float postDuckDwell = CoverAndStancePolicy.ComputePostDuckCrouchDwellSeconds(
                            suppression,
                            (AiCore.GetDeterministicHash(ptr, 223) & 31) / 31.0f);
                        h.Stance.PostDuckCrouchFloorUntil = AiCore.Max(h.Stance.PostDuckCrouchFloorUntil, now + postDuckDwell);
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

                if (ctx.Personality == SoldierPersonality.Leader_Tactician &&
                    SoldierAI.next_requestingSupport > now + 6.0f)
                {
                    SoldierAI.next_requestingSupport = now + 6.0f;
                }

                ctx.CurVisPtr = curVisPtr;
                ctx.CurVisSolH = curVisSolH;
                ctx.CurVisVehH = curVisVehH;
                ctx.CurVisNonUnit = curVisNonUnit;
                ctx.CurVis = curVis;
                ctx.CurVisIsWheeledOrTank = curVisIsWheeledOrTank;
                ctx.IsPeeking = isPeeking;
            }

            private static void EvaluateSequentialArmorThreatDetection(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                bool isEvadingArmor = false;

                Vehicle targetVeh = ctx.CurVisVehH != null ? ctx.CurVisVehH.Ref : ctx.CurVis.TryCast<Vehicle>();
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
                                ctx.CurVis = crewSpottable;
                                ctx.CurVisPtr = !ReferenceEquals(crewSpottable, null) ? crewSpottable.Pointer : IntPtr.Zero;
                                ctx.CurVisSolH = crewH;
                                ctx.CurVisVehH = null;
                                ctx.CurVisIsWheeledOrTank = false;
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
                                ctx.CurVis = altEnemy;
                                ctx.CurVisPtr = !ReferenceEquals(altEnemy, null) ? altEnemy.Pointer : IntPtr.Zero;
                                ctx.CurVisVehH = null;
                                ctx.CurVisIsWheeledOrTank = false;
                                AiCore.TryGetSoldierHandles(ctx.CurVisPtr, out ctx.CurVisSolH);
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
                                        : ctx.CurVis.GetCenterOfUnit();
                                    h.Combat.LastSeenEnemyArmorUntil = now + 4.5f;
                                    __instance.visibleTarget = null;
                                    ctx.CurVis = null;
                                    ctx.CurVisPtr = IntPtr.Zero;
                                    ctx.CurVisSolH = null;
                                    ctx.CurVisVehH = null;
                                    ctx.CurVisIsWheeledOrTank = false;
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
                                    bestArmorVeh.Pointer != ctx.CurVisPtr &&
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

                                    if (CoverAndStancePolicy.ShouldAntiTankBotPrioritizeEnemyArmor(
                                            hasRangedAt,
                                            hasAtGren,
                                            bestArmorDist,
                                            ctx.CurVisIsWheeledOrTank,
                                            ctx.CurVisPtr != IntPtr.Zero ? __instance.distFromTarget : 999f,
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
                                            ctx.CurVis = bestArmorSpot;
                                            ctx.CurVisPtr = bestArmorSpot.Pointer;
                                            ctx.CurVisSolH = null;
                                            ctx.CurVisVehH = AiCore.GetOrCreateVehicleHandles(bestArmorVeh);
                                            ctx.CurVisIsWheeledOrTank = true;
                                            RecordAndBroadcastVisualContact(soldier, bestArmorSpot);
                                            TryEquipOrHoldStowedAtWeaponAgainstVehicle(soldier, bestArmorVeh, bestArmorDist);
                                            TryEmitVehicleContactCallout(
                                                soldier,
                                                AiCore.GetCachedSquad(h, now),
                                                ctx.CurVisVehH,
                                                bestGv.Position,
                                                now,
                                                0.25f);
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

                ctx.IsEvadingArmor = isEvadingArmor;
            }

            private static void EvaluateSequentialMultiTargetHvtPriority(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                bool isEvadingArmor = ctx.IsEvadingArmor;

                // Multi-Target Self-Threat Priority:
                // 1) Active shooter attacking me > 2) Closer CQB/flanking enemy (<= 18m) > 3) Infantry HVT Priority (20-160m).
                bool curTargetFireBlocked = ctx.CurVisPtr != IntPtr.Zero &&
                                            (now < h.Combat.FFBlockedUntil || now < h.Stance.WallBlockedUntil);
                if ((now >= h.Combat.PriorityTargetLockUntil || (curTargetFireBlocked && now < h.Vision.UnderFireUntil)) &&
                    !soldier.isInBodyAnimation &&
                    !soldier.isInHandsAnimation &&
                    AiCore.HasUsableSmallArmsAmmo(soldier))
                {
                    Spottable curVisPrio = ctx.CurVis;
                    float curDistPrio = ctx.CurVisPtr != IntPtr.Zero ? __instance.distFromTarget : 999f;
                    Spottable newPrioTarget = null;
                    float newPrioDist = curDistPrio;
                    bool switchedViaHvt = false;

                    if (now < h.Vision.UnderFireUntil &&
                        h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                        !ReferenceEquals(h.Vision.UnderFireAttacker, null) &&
                        ctx.CurVisPtr != h.Vision.UnderFireAttackerPtr &&
                        (curDistPrio > 12.0f || curTargetFireBlocked))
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
                                bool atHoldArmor = ctx.CurVisIsWheeledOrTank && HasUsableAntiTankCapability(soldier) && ufDist > 18.0f;
                                if (!atHoldArmor &&
                                    ufDist <= 120.0f &&
                                    (curTargetFireBlocked || CoverAndStancePolicy.ShouldAllowUnderFireAttackerSwitch(curDistPrio, ufDist)) &&
                                    soldier.CanSee(h.Vision.UnderFireAttacker))
                                {
                                    newPrioTarget = h.Vision.UnderFireAttacker;
                                    newPrioDist = ufDist;
                                }
                            }
                        }
                    }
                    bool bypassCqbThrottle = curTargetFireBlocked || now < h.Vision.UnderFireUntil;
                    if (curDistPrio > 14.0f &&
                        (ReferenceEquals(newPrioTarget, null) || newPrioDist > 22.0f) &&
                        (bypassCqbThrottle || now >= h.Combat.NextCqbPriorityScanTime))
                    {
                        string myFacPrio = AiCore.GetCachedFaction(h, now);
                        float cqbScanMult = AiCore.GetTacticalIntensityModifiersForFaction(myFacPrio).HvtScanIntervalMult;
                        h.Combat.NextCqbPriorityScanTime = now + (0.55f + ((AiCore.GetDeterministicHash(ptr, 313) & 7) * 0.03f)) * cqbScanMult;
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
                                ws.Ptr == ctx.CurVisPtr ||
                                ws.Ptr == newPrioId ||
                                ws.HasSurrendered ||
                                (ws.IsOnVehicle && !ws.IsExposedStaticGunner) ||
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

                    bool wkEnabled = VisionConfig.EnableWitnessedKillerPriority != null && VisionConfig.EnableWitnessedKillerPriority.Value;
                    if (h.Combat.WitnessedKillerPtr != IntPtr.Zero && now >= h.Combat.WitnessedKillerUntil)
                    {
                        h.Combat.WitnessedKillerPtr = IntPtr.Zero;
                        h.Combat.WitnessedKillerKills = 0;
                        h.Combat.WitnessedKillerUntil = 0f;
                    }
                    bool hasWitnessedKiller = wkEnabled &&
                                              h.Combat.WitnessedKillerPtr != IntPtr.Zero &&
                                              now < h.Combat.WitnessedKillerUntil;
                    bool hvtEnabled = VisionConfig.EnableInfantryHvtTargeting.Value;

                    if (ReferenceEquals(newPrioTarget, null) &&
                        (hvtEnabled || hasWitnessedKiller) &&
                        !isEvadingArmor &&
                        !AiCore.HasMovementsSlowedFast(soldier, now) &&
                        ctx.CurVisVehH == null &&
                        curDistPrio > 18.0f &&
                        (ctx.CurVisPtr != IntPtr.Zero || now < h.Vision.UnderFireUntil || hasWitnessedKiller) &&
                        now >= h.Combat.NextHvtPriorityScanTime)
                    {
                        string myFacHvtPre = AiCore.GetCachedFaction(h, now);
                        var tiModHvt = AiCore.GetTacticalIntensityModifiersForFaction(myFacHvtPre);
                        float wkMaxWindow = CoverAndStancePolicy.WitnessedKillerWindowSeconds * tiModHvt.WitnessedKillerWindowMult;
                        h.Combat.NextHvtPriorityScanTime = now + (1.45f + ((AiCore.GetDeterministicHash(ptr, 347) & 7) * 0.05f)) * tiModHvt.HvtScanIntervalMult;
                        GenericGun hvtGun = soldier.GetHeldGun();
                        bool hasHvtGun = AiCore.IsUnityAlive(hvtGun);
                        float shooterGunRange = hasHvtGun ? hvtGun.DamageRange() : 0f;
                        bool shooterIsMarksman = soldier.isMarksMan ||
                                                 soldier.IsMarksman() ||
                                                 (hasHvtGun && (hvtGun.IsSniperRifle() || hvtGun.HasScopeWithMagnification()));
                        float hvtMaxRange = AiCore.Min(shooterGunRange, shooterIsMarksman ? 160.0f : 125.0f);
                        if (hvtMaxRange > 18.0f)
                        {
                            Soldier curTargetSol = ctx.CurVisSolH != null
                                ? ctx.CurVisSolH.Ref
                                : (ctx.CurVisPtr != IntPtr.Zero ? curVisPrio.TryCast<Soldier>() : null);
                            bool hasCurTargetSol = AiCore.IsUnityAlive(curTargetSol);
                            if (ctx.CurVisPtr == IntPtr.Zero || hasCurTargetSol)
                            {
                                string myFacHvt = AiCore.GetCachedFaction(h, now);
                                float shooterVet01 = GetVeterancy01(soldier);
                                bool shooterTargetsMedics = CoverAndStancePolicy.DoesFactionTargetUnarmedMedics(myFacHvt, AiCore.GetBattleTheaterSnapshot().Atmosphere);
                                bool friendlyArmorNear = HasFriendlyCombatArmorWithin(myFacHvt, myPos, 90.0f);
                                bool bonusVsCrewOrMg = GetFactionCommandProfile(myFacHvt).NationSpecial == NationSpecialKind.ItalySpecialistEmplacement;
                                IntPtr wkPtr = hasWitnessedKiller ? h.Combat.WitnessedKillerPtr : IntPtr.Zero;
                                float wkRemSec = hasWitnessedKiller ? (h.Combat.WitnessedKillerUntil - now) : 0f;
                                int wkKills = hasWitnessedKiller ? h.Combat.WitnessedKillerKills : 0;

                                float curHvtScore = 0f;
                                if (hasCurTargetSol)
                                {
                                    bool curIsExposedStatic = ctx.CurVisSolH != null && AiCore.IsExposedStaticEmplacementGunner(ctx.CurVisSolH, now);
                                    bool curIsMg = curIsExposedStatic || (ctx.CurVisSolH != null ? ctx.CurVisSolH.CachedIsGunner : curTargetSol.IsGunner());
                                    bool curIsAt = ctx.CurVisSolH != null && ctx.CurVisSolH.Combat.CachedHasUsableAt;
                                    bool curIsSniper = ctx.CurVisSolH != null
                                        ? ctx.CurVisSolH.Combat.CachedIsSniper
                                        : (curTargetSol.isMarksMan || curTargetSol.IsMarksman());
                                    bool curIsUsingBipod = curIsExposedStatic || AiCore.UsingBipodFast(curTargetSol);
                                    curHvtScore = hvtEnabled
                                        ? CoverAndStancePolicy.ComputeInfantryHvtScore(
                                            curDistPrio,
                                            curIsMg,
                                            curIsAt,
                                            friendlyArmorNear,
                                            curTargetSol.IsSquadLeader(),
                                            curTargetSol.IsRadioman(),
                                            curIsSniper,
                                            curTargetSol.IsMedic(),
                                            VisionPatches.HasFiredRecently(curTargetSol, curIsUsingBipod ? 6.5f : 2.5f),
                                            ctx.CurVisSolH != null ? AiCore.IsOnCoverFast(ctx.CurVisSolH) : curTargetSol.IsOnCover(),
                                            shooterIsMarksman,
                                            shooterVet01,
                                            shooterTargetsMedics,
                                            bonusVsCrewOrMg,
                                            curIsUsingBipod)
                                        : 0f;
                                    if (wkPtr != IntPtr.Zero && curTargetSol.Pointer == wkPtr)
                                    {
                                        curHvtScore += CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(
                                            true, true, wkKills, wkRemSec, wkMaxWindow) * tiModHvt.WitnessedKillerBonusMult;
                                    }
                                }

                                float minRequiredScore = hasCurTargetSol ? (curHvtScore + 18.0f) : 10.0f;
                                AiCore.EnsureWorldSnapshot();
                                int wCount = AiCore.WorldSoldierCount;
                                var wSoldiers = AiCore.WorldSoldiers;
                                float hvtMaxSq = hvtMaxRange * hvtMaxRange;
                                IntPtr curTargetPtrHvt = hasCurTargetSol ? curTargetSol.Pointer : IntPtr.Zero;
                                bool wkSeenAliveInSnapshot = wkPtr != IntPtr.Zero && curTargetPtrHvt == wkPtr;

                                int topIdx0 = -1, topIdx1 = -1, topIdx2 = -1;
                                float topSc0 = minRequiredScore, topSc1 = minRequiredScore, topSc2 = minRequiredScore;
                                float topDist0 = 0f, topDist1 = 0f, topDist2 = 0f;
                                bool topWk0 = false, topWk1 = false, topWk2 = false;

                                for (int i = 0; i < wCount; i++)
                                {
                                    ref AiCore.SoldierSnapshot ws = ref wSoldiers[i];
                                    if (ws.Ptr == IntPtr.Zero ||
                                        ws.Ptr == ptr ||
                                        ws.Ptr == curTargetPtrHvt ||
                                        (ws.IsOnVehicle && !ws.IsExposedStaticGunner) ||
                                        ws.HasSurrendered)
                                    {
                                        continue;
                                    }
                                    if (!AiCore.AreEnemyFactions(myFacHvt, ws.Faction))
                                        continue;

                                    bool isWkCand = wkPtr != IntPtr.Zero && ws.Ptr == wkPtr;
                                    if (isWkCand)
                                        wkSeenAliveInSnapshot = true;

                                    float dSq = AiCore.VecDistSq(in ws.Pos, in myPos);
                                    if (dSq > hvtMaxSq)
                                        continue;

                                    if (!hvtEnabled && !isWkCand)
                                        continue;

                                    Soldier candRef = ws.Ref;
                                    bool candIsBipodOrStatic = ws.IsUsingBipod || ws.IsExposedStaticGunner;
                                    bool candIsMg = ws.IsMachineGunner || ws.IsExposedStaticGunner;
                                    bool candFired = ws.Ptr != IntPtr.Zero && VisionPatches.HasFiredRecently(candRef, candIsBipodOrStatic ? 6.5f : 2.5f);
                                    bool candFiringBipod = candIsBipodOrStatic && candFired;
                                    bool hasRoleFlag = candIsMg || ws.IsAntiTank || ws.IsSquadLeader || ws.IsRadioman || ws.IsSniper || ws.IsMedic || candFiringBipod;
                                    if (!isWkCand && !hasRoleFlag && !candFired && hasCurTargetSol)
                                        continue;

                                    float cDist = AiCore.Sqrt(dSq);
                                    if (!isWkCand && hasCurTargetSol && !CoverAndStancePolicy.ShouldAllowHvtTargetCandidate(curDistPrio, cDist, shooterIsMarksman, candFiringBipod))
                                        continue;
                                    bool candInCover = ws.Ptr != IntPtr.Zero && (ws.Handles != null ? AiCore.IsOnCoverFast(ws.Handles) : candRef.IsOnCover());
                                    float candScore = hvtEnabled
                                        ? CoverAndStancePolicy.ComputeInfantryHvtScore(
                                            cDist,
                                            candIsMg,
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
                                            candIsBipodOrStatic)
                                        : 0f;
                                    if (isWkCand)
                                    {
                                        candScore += CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(
                                            true, true, wkKills, wkRemSec, wkMaxWindow) * tiModHvt.WitnessedKillerBonusMult;
                                    }

                                    if (candScore < minRequiredScore)
                                        continue;

                                    if (candScore > topSc0)
                                    {
                                        topIdx2 = topIdx1; topSc2 = topSc1; topDist2 = topDist1; topWk2 = topWk1;
                                        topIdx1 = topIdx0; topSc1 = topSc0; topDist1 = topDist0; topWk1 = topWk0;
                                        topIdx0 = i;       topSc0 = candScore; topDist0 = cDist; topWk0 = isWkCand;
                                    }
                                    else if (candScore > topSc1)
                                    {
                                        topIdx2 = topIdx1; topSc2 = topSc1; topDist2 = topDist1; topWk2 = topWk1;
                                        topIdx1 = i;       topSc1 = candScore; topDist1 = cDist; topWk1 = isWkCand;
                                    }
                                    else if (candScore > topSc2)
                                    {
                                        topIdx2 = i;       topSc2 = candScore; topDist2 = cDist; topWk2 = isWkCand;
                                    }
                                }

                                if (wkPtr != IntPtr.Zero && !wkSeenAliveInSnapshot)
                                {
                                    h.Combat.WitnessedKillerPtr = IntPtr.Zero;
                                    h.Combat.WitnessedKillerKills = 0;
                                    h.Combat.WitnessedKillerUntil = 0f;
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
                                        bool pickedWk = c == 0 ? topWk0 : (c == 1 ? topWk1 : topWk2);
                                        if (pickedWk)
                                            WitnessedKillerSwitchesCount++;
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
                        ctx.CurVis = newPrioTarget;
                        ctx.CurVisPtr = newPrioTarget.Pointer;
                        ctx.CurVisSolH = null;
                        ctx.CurVisVehH = null;
                        AiCore.TryResolveSpottableByPtr(ctx.CurVisPtr, out ctx.CurVisSolH, out ctx.CurVisVehH, out _);
                        ctx.CurVisIsWheeledOrTank = ctx.CurVisVehH != null && ctx.CurVisVehH.IsWheeledOrTank;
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

            private static void HandleSequentialGrenadesMeleeAndEmergent(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                float suppression = ctx.Suppression;

                bool threwOrRetriedGrenade = false;
                if (h.Combat.AbortedThrowTargetPtr != IntPtr.Zero)
                {
                    Spottable retryTarget = (ctx.CurVisPtr == h.Combat.AbortedThrowTargetPtr && ctx.CurVisPtr != IntPtr.Zero)
                        ? ctx.CurVis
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
                        isVehRetry = retryTarget.Pointer == ctx.CurVisPtr ? ctx.CurVisIsWheeledOrTank : retryTarget.IsWheeledVehicleOrTank();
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
                    GrenadeReevalDecision reevalDecision = CombatAndSupportPolicy.EvaluateAbortedGrenadeReeval(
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

                if (!threwOrRetriedGrenade && !ctx.IsEvadingArmor && ctx.CurVisVehH == null)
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

                bool isCarryingBody = AiCore.IsCarryingBodyFast(soldier);
                MedicHealingDestination activeHealDest = null;
                bool isHealingTeammate = !isCarryingBody && IsActivelyHealingTeammate(soldier, out activeHealDest);
                if (isHealingTeammate && !ReferenceEquals(activeHealDest, null) && activeHealDest.Pointer != IntPtr.Zero)
                {
                    DriveMedicHealingApproach(__instance, soldier, h, activeHealDest, now);
                }

                if (!isHealingTeammate &&
                    !isRepairingVehicle &&
                    VisionConfig.EnablePointBlankMelee.Value)
                {
                    bool hasTargetForBayonet = __instance.HasEnemyAndCanFireAtHim || ctx.CurVisPtr != IntPtr.Zero;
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
                        AiCore.IsSquadActivelyChargingFast(bayonetSq, now);
                    bool inMeleeForBayonet =
                        h.Combat.CachedInPointBlankMelee ||
                        (hasTargetForBayonet && dist > 0.01f && dist <= 5.5f);

                    SituationalBayonetAction bayAction = CombatAndSupportPolicy.EvaluateSituationalBayonetState(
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
                        ctx.Personality,
                        ctx.Vet01,
                        suppression,
                        dist,
                        isGunner,
                        ctx.IsOnBridge,
                        inPointBlankMelee,
                        ctx.IsEvadingArmor,
                        isStaffingEmplacement);
                }
                else if (isCarryingBody)
                {
                    EmergentHandleCarryTick(__instance, soldier, ptr, now);
                }
                else if ((isRepairingVehicle || isHealingTeammate) &&
                         (standingOnVehicleHull || inHullStepOff) &&
                         (soldier.Params == null || soldier.Params.canMove))
                {
                    Squad utilSq = AiCore.GetCachedSquad(h, now);
                    SquadBlackboard utilBoard = GetOrUpdateSquadBlackboard(utilSq, soldier);
                    if (EmergentTryUnstick(__instance, soldier, ptr, ref utilBoard, myPos, suppression, ctx.IsOnBridge, dist, now) &&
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

                ctx.ThrewOrRetriedGrenade = threwOrRetriedGrenade;
                ctx.IsGunner = isGunner;
                ctx.Bipod = bipod;
                ctx.IsHighBipodStanding = isHighBipodStanding;
                ctx.Dist = dist;
                ctx.StandingOnVehicleHull = standingOnVehicleHull;
                ctx.InHullStepOff = inHullStepOff;
                ctx.IsRepairingVehicle = isRepairingVehicle;
                ctx.IsHealingTeammate = isHealingTeammate;
                ctx.IsStaffingEmplacement = isStaffingEmplacement;
                ctx.EmergentHandlesCqb = emergentHandlesCqb;
                ctx.InPointBlankMelee = inPointBlankMelee;
                ctx.MeleeEnemy = meleeEnemy;
            }

            private static void EvaluateSequentialCoverIntegrityAndStealth(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                Vector3 myFwd = ctx.MyFwd;
                float suppression = ctx.Suppression;

                bool hasMoveIntent = HasActiveEscapeOrMoveIntent(__instance, soldier, h, now);
                bool isEffectivelyMoving = AiCore.IsMovingFast(h, __instance, now) ||
                                           hasMoveIntent ||
                                           IsAsyncPathRefreshPending(__instance, soldier, myPos, now);
                bool inFallbackSprint = IsInIndividualOrGoapFallback(ptr, now);
                bool isFleeingOrCoverSeeking =
                    inFallbackSprint ||
                    ctx.IsEvadingArmor ||
                    (h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None && now < h.MoveOverride.ExpireTime) ||
                    (h.Emergent.HasDecision &&
                     (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                      h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                      h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.EvadeGrenade));

                if (!AiCore.IsOnVehicleFast(soldier) &&
                    AiCore.IsMovingFast(h, __instance, now) &&
                    !AiCore.IsChargingFast(h, now) &&
                    !isFleeingOrCoverSeeking &&
                    !ctx.IsHealingTeammate &&
                    !ctx.IsRepairingVehicle &&
                    !ctx.InPointBlankMelee &&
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
                    !ctx.IsEvadingArmor &&
                    !inFallbackSprint &&
                    !ctx.IsStaffingEmplacement &&
                    !ctx.InPointBlankMelee &&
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
                    if (!stealthEnemyFire && (!hasSqSeq || !sqSeq.IsEnemyAwareOfThisSquad))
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

                    if (CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, covertOrder, false, closeOrNightApproach, enemyPlaneOverhead, false, false, false))
                    {
                        h.Stance.StealthCrouchUntil = AiCore.Max(h.Stance.StealthCrouchUntil, now + 2.5f);
                    }
                }

                if (!AiCore.IsOnVehicleFast(soldier) && AiCore.CanBotMoveAutonomously(soldier))
                {
                    if (h.VehicleCrouchDwellUntil > 0f)
                        h.VehicleCrouchDwellUntil = 0f;
                    if (h.PendingEmplacementPtr != IntPtr.Zero)
                        TryResumePendingEmplacement(soldier, h, now);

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
                            else if (now >= h.Stance.NextLocalCoverSeekTime &&
                                     !AiCore.IsMovingFast(h, __instance, now) &&
                                     !IsActivelyHeadingToEmplacement(soldier, now))
                            {
                                bool onCovLull = AiCore.IsOnCoverFast(h);
                                bool covIntactLull = onCovLull &&
                                                     AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover &&
                                                     AiCore.IsCombatCoverIntact(h.CachedCover);
                                bool hasActiveContact = AiCore.HasEnemyAndCanFireAtHimFast(__instance) ||
                                                          (h.Vision.LastKnownTarget.LastSeenTime > 0f && (now - h.Vision.LastKnownTarget.LastSeenTime) <= 4.0f);
                                if (CoverAndStancePolicy.ShouldUpgradeCoverDuringLull(
                                        onCovLull,
                                        covIntactLull,
                                        h.Stance.LastWallSideExposed,
                                        suppression,
                                        now < h.Vision.UnderFireUntil,
                                        hasActiveContact))
                                {
                                    h.Stance.NextLocalCoverSeekTime = now + 4.5f;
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
                        bool isDefOrGarrisonSettle = inSettleObj ||
                                                     (hasSettleSq &&
                                                      IsSquadActivelyDefendingHeldObjective(settleSq, settleFac) &&
                                                      (ReferenceEquals(settleTask, null) || settleTask.Pointer == IntPtr.Zero || settleSq.IsInsideMoveOrderArea(myPos)));
                        bool engagedNow = AiCore.HasEnemyAndCanFireAtHimFast(__instance) ||
                                          VisionPatches.HasFiredRecently(soldier, 2.5f) ||
                                          (h.Vision.LastKnownTarget.LastSeenTime > 0f && now - h.Vision.LastKnownTarget.LastSeenTime <= 2.5f);
                        float settleScale = GetCoverDisciplineHoldScale();

                        if (curDestPtr != IntPtr.Zero &&
                            (h.Stance.SettledCoverPtr != curDestPtr || h.Stance.CoverSettledUntil <= 0f))
                        {
                            h.Stance.SettledCoverPtr = curDestPtr;
                            h.Stance.CoverArrivedTime = now;
                            float dur = CoverAndStancePolicy.ComputeCoverSettleDuration(isVantage, isDefOrGarrisonSettle, isOverwatchRoleSettle, engagedNow, settleScale);
                            h.Stance.CoverSettledUntil = now + dur;
                            h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + AiCore.Min(16.0f, dur * 0.65f));
                            CoverSettledHoldsCount++;
                        }

                        if (engagedNow)
                        {
                            h.Stance.LastCoverEngageTime = now;
                            float activeDur = CoverAndStancePolicy.ComputeCoverSettleDuration(isVantage, isDefOrGarrisonSettle, isOverwatchRoleSettle, true, settleScale);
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

                ctx.HasMoveIntent = hasMoveIntent;
                ctx.IsEffectivelyMoving = isEffectivelyMoving;
                ctx.InFallbackSprint = inFallbackSprint;
                ctx.IsFleeingOrCoverSeeking = isFleeingOrCoverSeeking;
                ctx.EnemyPlaneOverhead = enemyPlaneOverhead;
            }

            private static void ApplySequentialCombatAndCoverStance(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                Vector3 myFwd = ctx.MyFwd;
                float suppression = ctx.Suppression;
                float dist = ctx.Dist;

                bool seqHasEnemyFire = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                bool seqIsCharging = AiCore.IsChargingFast(h, now);
                bool seqReloadNoBolt = AiCore.IsReloadingWithoutBoltFast(soldier);
                bool seqMustReload = soldier.MustReload();

                if (AiCore.UsingBipodFast(soldier) || AiCore.IsBipodTransitioningFast(soldier))
                {
                    __instance.actualPose = soldier.m_pose;
                }
                else if ((ctx.IsRepairingVehicle && !ctx.StandingOnVehicleHull && !ctx.InHullStepOff) ||
                         (ctx.IsHealingTeammate && !ctx.StandingOnVehicleHull && !ctx.InHullStepOff && !ctx.IsEffectivelyMoving))
                {
                    SetBotPose(__instance, soldier, SoldierPose.Crouch);
                }
                else if (ctx.IsEffectivelyMoving && (AiCore.IsMovingFast(h, __instance, now) || ctx.IsFleeingOrCoverSeeking || !seqHasEnemyFire || seqIsCharging || ctx.InPointBlankMelee))
                {
                    Vector3 moveEndpoint = GetActualMoveEndpoint(__instance, soldier);
                    float remDistSq = AiCore.VecDistSq(in myPos, in moveEndpoint);
                    bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);

                    if (ctx.InPointBlankMelee)
                    {
                        SetBotPose(__instance, soldier, GetDesiredMeleePose(ctx.MeleeEnemy, dist), true);
                    }
                    else if (seqIsCharging || ctx.IsEvadingArmor || ctx.InFallbackSprint || ctx.IsStaffingEmplacement)
                    {
                        bool suppressSprintStand = CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(
                            now < h.Combat.PlayerFireLaneHoldUntil,
                            now < h.Stance.ArmorBlindCrouchUntil,
                            soldier.isBleeding,
                            seqIsCharging,
                            remDistSq);
                        if (suppressSprintStand)
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, soldier.m_pose == SoldierPose.Prone);
                        else
                            SetBotPose(__instance, soldier, SoldierPose.Idle, forceImmediate: soldier.m_pose == SoldierPose.Prone || seqIsCharging);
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

                    if (ctx.InPointBlankMelee)
                    {
                        SetBotPose(__instance, soldier, GetDesiredMeleePose(ctx.MeleeEnemy, dist), true);
                    }
                    else if (ctx.IsPeeking || ctx.IsHighBipodStanding || harmOwnsPose)
                    {
                        if (soldier.m_pose == SoldierPose.Prone && ctx.IsFleeingOrCoverSeeking && ctx.HasMoveIntent)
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

                            Vector3 overWallPeekPos = GetOverWallPeekTarget(ctx.CurVis, targetPos);
                            bool hasOverWallDiff = AiCore.VecDistSq(in overWallPeekPos, in targetPos) > 1e-6f;
                            bool crouchClear = HasClearLineOfFireFromCrouch(soldier, targetPos, dist, ctx.CurVisIsWheeledOrTank) ||
                                               (hasOverWallDiff && HasClearLineOfFireFromCrouch(soldier, overWallPeekPos, dist, ctx.CurVisIsWheeledOrTank));
                            bool standClear = !crouchClear &&
                                              (HasClearLineOfFireFromStanding(soldier, targetPos, dist, ctx.CurVisIsWheeledOrTank) ||
                                               (hasOverWallDiff && HasClearLineOfFireFromStanding(soldier, overWallPeekPos, dist, ctx.CurVisIsWheeledOrTank)));
                            bool autoPeekEnabled = ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover);
                            bool canPeekNow = CoverAndStancePolicy.CanResumeWindowPeekAfterDuck(
                                now,
                                h.Stance.PostDuckCrouchFloorUntil,
                                h.Stance.NextPeekAllowedTime,
                                suppression,
                                ctx.MaxPeekSupp);
                            bool ffBlockedNow = now < h.Combat.FFBlockedUntil;
                            bool blockedUnderFire = CoverAndStancePolicy.ShouldDropBlockedStandingPoseUnderFire(
                                ffBlockedNow,
                                now < h.Stance.WallBlockedUntil,
                                now < h.Vision.UnderFireUntil,
                                suppression);
                            bool mustStandToClearWall = autoPeekEnabled &&
                                                        canPeekNow &&
                                                        !ffBlockedNow &&
                                                        !crouchClear &&
                                                        standClear &&
                                                        !CoverAndStancePolicy.ShouldDuckCoverForReload(seqReloadNoBolt, seqMustReload);

                            if (mustStandToClearWall)
                            {
                                if (__instance.actualPose != SoldierPose.Idle || soldier.m_pose != SoldierPose.Idle)
                                {
                                    SetBotPose(__instance, soldier, SoldierPose.Idle);
                                    if (soldier.m_pose == SoldierPose.Idle)
                                    {
                                        h.Stance.NoProneUntil = now + 10.0f;
                                        h.Stance.PeekRestoreTime = now + GetJitteredPeekDuration(ptr, 4.0f);
                                        AutoPeeksTriggered++;
                                    }
                                }
                            }
                            else if (canPeekNow && !blockedUnderFire && !crouchClear && soldier.m_pose == SoldierPose.Idle && suppression < ctx.MaxPeekSupp && !seqReloadNoBolt)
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
                                                  !((seqReloadNoBolt || seqMustReload) && ShouldDeferBandageForShortCoverHop(soldier, h, now)) &&
                                                  (!inMidBoundFiringHalt || ctx.IsGunner || suppression >= 65f);

                                bool checkProne = canGoProne &&
                                                  (soldier.m_pose == SoldierPose.Prone ||
                                                   suppression >= 24f ||
                                                   now < h.Vision.UnderFireUntil ||
                                                   (h.Emergent.HasDecision &&
                                                    (h.Emergent.SmoothedHarmNow >= 0.25f || h.Emergent.CurrentDecision.TotalHarm >= 0.25f)) ||
                                                   (ctx.IsGunner && !onCoverCombat && dist >= 28f));

                                bool proneLofClear = checkProne && HasClearLineOfFireFromProne(soldier, targetPos, dist, ctx.CurVisIsWheeledOrTank);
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
                                                          wantsToMoveOrWinPush: inMidBoundFiringHalt && suppression < 65f && !ctx.IsGunner,
                                                          now: now);

                                bool shouldBeProne = suppression >= 62f ||
                                                     (ctx.IsGunner && !onCoverCombat && dist >= 28f);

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
                        bool canAttemptStand = !CoverAndStancePolicy.ShouldDuckCoverForReload(seqReloadNoBolt, seqMustReload) &&
                                               !soldier.isBleeding &&
                                               !stealthCrouch &&
                                               !hasMortar &&
                                               now >= h.Stance.PostDuckCrouchFloorUntil &&
                                               now >= h.Stance.CombatCrouchLockUntil &&
                                               suppression < ctx.DuckBackSupp;
                        bool shouldStandAtCoverOrTrench = false;
                        if ((holdDefensiveCrouch || inCombatHold) && canAttemptStand)
                        {
                            bool isIndoor = AiCore.HasLowCeilingOverhead(myPos, 4.2f);
                            bool inOutdoorTrenchWindow = false;
                            if (!isIndoor &&
                                ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover) &&
                                (soldier.m_pose == SoldierPose.Idle || now >= h.Stance.PoseLockUntil) &&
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
                                                   enemyPlaneOverhead: ctx.EnemyPlaneOverhead && !inCombatHold,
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
                            if (soldier.m_pose != SoldierPose.Idle)
                                SetBotPose(__instance, soldier, SoldierPose.Idle);
                            else
                                __instance.actualPose = SoldierPose.Idle;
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

                if (ctx.IsGunner && !ctx.IsEffectivelyMoving)
                {
                    Vector3 targetPos = AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 validGunnerPos)
                        ? validGunnerPos
                        : AiCore.VecAddScaled(in myPos, in myFwd, 25f);
                    HandleGunnerBipodAndWallMounting(__instance, soldier, ctx.Bipod, targetPos, dist);
                }

                ctx.SeqHasEnemyFire = seqHasEnemyFire;
                ctx.SeqReloadNoBolt = seqReloadNoBolt;
                ctx.SeqMustReload = seqMustReload;
            }

            private static void UpdateSequentialCornerLeanAndPosture(ref SeqUpdateContext ctx)
            {
                SoldierAI __instance = ctx.Ai;
                Soldier soldier = ctx.Soldier;
                AiCore.SoldierFastHandles h = ctx.H;
                IntPtr ptr = ctx.Ptr;
                float now = ctx.Now;
                Vector3 myPos = ctx.MyPos;
                Vector3 myFwd = ctx.MyFwd;
                float suppression = ctx.Suppression;
                float dist = ctx.Dist;

                bool isCornerLeaning = false;
                if (ModCompat.IsEnabled(VisionConfig.EnableAutoPeekOverCover, CompatYieldFlags.AutoPeekOverCover) && !AiCore.IsOnVehicleFast(soldier))
                {
                    if (h.Stance.DesiredLean != Soldier.LeanDirection.NotLeaning)
                    {
                        if (now < h.Stance.LeanHoldUntil &&
                            !ctx.IsEffectivelyMoving &&
                            soldier.m_pose != SoldierPose.Prone &&
                            !AiCore.UsingBipodFast(soldier) &&
                            !CoverAndStancePolicy.ShouldDuckCoverForReload(ctx.SeqReloadNoBolt, ctx.SeqMustReload) &&
                            !soldier.isBleeding &&
                            suppression < ctx.DuckBackSupp)
                        {
                            soldier.LeanState = h.Stance.DesiredLean;
                            isCornerLeaning = true;
                        }
                        else
                        {
                            h.Stance.DesiredLean = Soldier.LeanDirection.NotLeaning;
                            h.Stance.LeanHoldUntil = 0f;
                            h.Stance.NextPeekAllowedTime = AiCore.Max(h.Stance.NextPeekAllowedTime, now + ctx.PeekCooldown);
                            soldier.LeanState = Soldier.LeanDirection.NotLeaning;
                        }
                    }
                    else if (!ctx.IsEffectivelyMoving &&
                             soldier.m_pose != SoldierPose.Prone &&
                             !AiCore.UsingBipodFast(soldier) &&
                             !CoverAndStancePolicy.ShouldDuckCoverForReload(ctx.SeqReloadNoBolt, ctx.SeqMustReload) &&
                             !soldier.isBleeding &&
                             !ctx.InPointBlankMelee &&
                             suppression < ctx.DuckBackSupp &&
                             now >= h.Stance.NextLeanProbeTime &&
                             now >= h.Stance.NextPeekAllowedTime)
                    {
                        h.Stance.NextLeanProbeTime = now + 1.15f;
                        Vector3 laneAimPos = AiCore.VecZero;
                        float laneDist = 0f;
                        bool hasLane = false;
                        bool laneTargetIsVeh = false;

                        if (ctx.CurVisPtr != IntPtr.Zero &&
                            AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 visCenter))
                        {
                            laneAimPos = visCenter;
                            laneDist = dist > 1.0f ? dist : AiCore.VecDist(in myPos, in laneAimPos);
                            hasLane = laneDist >= 2.2f && laneDist <= 85.0f;
                            laneTargetIsVeh = ctx.CurVisIsWheeledOrTank;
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

                if (!ctx.InPointBlankMelee && !ctx.IsPeeking && !isCornerLeaning && !AiCore.IsMovingFast(h, __instance, now))
                {
                    TryApplyAntiStackSpacingStep(__instance, soldier, h, myPos, ctx.IsOnBridge, now, 3.5f);
                }

                // Stabilize upper-body aiming posture (pointGunEndTime) vs wall proximity (isTowardWallTps):
                // Native SoldierAI.SequentialUpdate (0x18055F7F2) and GetBestVisibleEnemy (0x18074AEEC) call
                // SetAlertedFor(10f) whenever visibleTarget != null, even if targetInWeaponRange is false,
                // the target is an invulnerable tank, or the soldier's muzzle is blocked by cover.
                bool isWallBlockedNow = now < h.Stance.WallBlockedUntil;
                bool activelyPeekingOrLeaning = ctx.IsPeeking || isCornerLeaning;
                if (!ctx.SeqHasEnemyFire || (isWallBlockedNow && !activelyPeekingOrLeaning))
                {
                    soldier.pointGunEndTime = (soldier.isTowardWallTps || (isWallBlockedNow && !activelyPeekingOrLeaning))
                        ? AiCore.Min(ctx.State.PrevPointGunEndTime, now)
                        : ctx.State.PrevPointGunEndTime;
                }
                else if (!isWallBlockedNow && soldier.isTowardWallTps)
                {
                    soldier.isTowardWallTps = false;
                }

                ctx.IsCornerLeaning = isCornerLeaning;
            }

        }

    }
}
