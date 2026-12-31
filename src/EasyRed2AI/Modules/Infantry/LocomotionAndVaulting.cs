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
        // PATCH 1B: SoldierAI.IsMoveTime (Committed Bounds vs. Firing Halts)
        // Replaces vanilla's 7.0s modulo duty cycle (0x180562080: 2.5s move / 4.5s stop),
        // which caused 1-step crouch-run-shoot stuttering, with hysteresis-locked bounds
        // (4.8s-6.8s upright dash <-> 3.7s-5.35s kneeling firing halt) and full commitment
        // into cover within <= 12m or under heavy open-ground suppression.
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.IsMoveTime), MethodType.Getter)]
        [NativeDetourTarget(typeof(SoldierAI), "get_IsMoveTime")]
        [CompatDomain(CompatYieldFlags.BoundingOverwatch)]
        public static class SoldierAI_IsMoveTime_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte NativeGetIsMoveTimeDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeGetIsMoveTimeDelegate _nativeDetourDelegate;
            private static NativeGetIsMoveTimeDelegate _origGetIsMoveTime;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<SoldierAI, NativeGetIsMoveTimeDelegate>(
                    "NativeMethodInfoPtr_get_IsMoveTime_Private_get_Boolean_0",
                    "get_IsMoveTime",
                    "System.Boolean",
                    NativeGetIsMoveTimeDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origGetIsMoveTime);
            }

            private static byte NativeGetIsMoveTimeDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                if (!VisionConfig.EnableMod.Value || selfPtr == IntPtr.Zero)
                    return _origGetIsMoveTime != null ? _origGetIsMoveTime(selfPtr, methodInfo) : (byte)0;

                long profStart = _inMovementRoutine ? 0L : HitchProfiler.BeginModScope();
                try
                {
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAiPtr(selfPtr);
                    if (h != null && !ReferenceEquals(h.Ai, null) && AiCore.IsLocallyOwnedBot(h) && AiCore.IsUnityAlive(h.Tr))
                    {
                        bool result = false;
                        if (!TryEvaluateIsMoveTime(h, h.Ai, ref result))
                            return result ? (byte)1 : (byte)0;
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("IsMoveTime", ex);
                }
                finally
                {
                    if (profStart != 0L)
                        HitchProfiler.EndModScope(HitchBucket.MovementRoutine, profStart);
                }
                return _origGetIsMoveTime != null ? _origGetIsMoveTime(selfPtr, methodInfo) : (byte)0;
            }

            public static bool Prefix(SoldierAI __instance, ref bool __result)
            {
                if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                    return true;

                long profStart = _inMovementRoutine ? 0L : HitchProfiler.BeginModScope();
                try
                {
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h) || !AiCore.IsUnityAlive(h.Tr))
                        return true;

                    return TryEvaluateIsMoveTime(h, __instance, ref __result);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("IsMoveTime", ex);
                }
                finally
                {
                    if (profStart != 0L)
                        HitchProfiler.EndModScope(HitchBucket.MovementRoutine, profStart);
                }
                return true;
            }

            private static bool TryEvaluateIsMoveTime(AiCore.SoldierFastHandles h, SoldierAI __instance, ref bool __result)
            {
                    // Memoize per rendered frame: FixedUpdate + MovementRoutine.Prefix both call IsMoving() -> IsMoveTime,
                    // and FixedSteps: 5 catch-up frames can invoke FixedUpdate up to 5x on the exact same Time.frameCount!
                    int frame = AiCore.FastFrameCount;
                    if (h.LastMoveTimeFrame == frame)
                    {
                        __result = h.CachedIsMoveTimeResult;
                        return false;
                    }

                    Soldier soldier = h.Ref;
                    IntPtr ptr = h.Ptr;
                    float now = AiCore.FastTime;

                    bool hasPath = AiCore.HasPathFast(__instance);
                    bool hasPathReq = AiCore.HasPathRequestFast(__instance);
                    if (!hasPath && !hasPathReq)
                    {
                        h.Combat.FireAndMovement = default;
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    if (__instance.moveDirectlyToward_end > now)
                    {
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    Squad sq = AiCore.GetCachedSquad(h, now);
                    AiCore.CachedDestKind destKind = AiCore.ResolveTargetDestination(h);
                    Vector3 myPos = AiCore.GetCachedPosition(h, frame);
                    Vector3 endpoint = GetCachedMoveEndpoint(h, __instance, soldier, out _);
                    float remDistSq = AiCore.VecDistSq(in endpoint, in myPos);
                    float supp = AiCore.GetSuppressionFast(soldier);

                    bool hasPersonalCoverLock = now < h.Stance.LocalCoverProtectedUntil;
                    bool hasEnemyFire = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                    bool isChargingNow = AiCore.IsChargingFast(h, now);
                    bool isInCoverDiveUnderFire = destKind == AiCore.CachedDestKind.CombatCover &&
                                                  remDistSq <= 5.0f * 5.0f &&
                                                  (now < h.Vision.UnderFireUntil || supp >= 18f);
                    bool exemptFromFlankHalt = AiCore.IsCarryingBodyFast(soldier) ||
                                               soldier.isBleeding ||
                                               destKind == AiCore.CachedDestKind.VehicleRepair ||
                                               destKind == AiCore.CachedDestKind.MedicHeal ||
                                               IsActivelyHeadingToEmplacement(soldier, now) ||
                                               IsInIndividualOrGoapFallback(ptr, now) ||
                                               (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now < h.MoveOverride.ExpireTime) ||
                                               (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime);

                    float liveVisDist = __instance.distFromTarget;
                    Vector3 closeVisPos = Vector3.zero;
                    bool hasLiveVisCenter = hasEnemyFire && AiCore.TryGetVisibleTargetCenterFast(__instance, out closeVisPos);
                    if (hasLiveVisCenter)
                    {
                        float dx = closeVisPos.x - myPos.x;
                        float dz = closeVisPos.z - myPos.z;
                        liveVisDist = AiCore.Sqrt(dx * dx + dz * dz);
                    }

                    if (hasLiveVisCenter &&
                        !exemptFromFlankHalt &&
                        liveVisDist > 0.1f &&
                        liveVisDist <= 12.0f &&
                        !IsTargetUnengageableOnFoot(__instance, soldier, ptr, now))
                    {
                        Vector3 fwdRef = __instance.dir;
                        fwdRef.y = 0f;
                        if (AiCore.VecSqrMag(in fwdRef) < 0.01f)
                            fwdRef = AiCore.GetCachedForward(h, frame);
                        Vector3 toClose = AiCore.Vec3(closeVisPos.x - myPos.x, 0f, closeVisPos.z - myPos.z);
                        float flankAngle = AiCore.VecSqrMag(in fwdRef) > 0.01f && AiCore.VecSqrMag(in toClose) > 0.01f
                            ? AiCore.VecHorizAngle(in fwdRef, in toClose)
                            : 0f;
                        if (CoverAndStancePolicy.ShouldHaltMovingBotForCloseFlank(liveVisDist, flankAngle, isChargingNow, isInCoverDiveUnderFire, now < h.Combat.CqbHaltUntil))
                        {
                            h.Combat.CqbHaltUntil = now + 0.60f;
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = false;
                            __result = false;
                            return false;
                        }
                    }
                    else if (!hasEnemyFire &&
                             !exemptFromFlankHalt &&
                             !isInCoverDiveUnderFire &&
                             now < h.Vision.UnderFireUntil &&
                             h.Emergent.HasDecision &&
                             h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                             AiCore.HasUsableSmallArmsAmmo(soldier))
                    {
                        Vector3 ufPos = AiCore.TryGetSpottableCenter(h.Vision.UnderFireAttacker, out Vector3 liveUfPos)
                            ? liveUfPos
                            : h.Vision.UnderFireFromPos;
                        float udx = ufPos.x - myPos.x;
                        float udz = ufPos.z - myPos.z;
                        float udSq = udx * udx + udz * udz;
                        if (udSq > 0.04f && udSq <= 16.0f * 16.0f)
                        {
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = false;
                            __result = false;
                            return false;
                        }
                    }

                    bool hasCloseEngageableEnemy = hasEnemyFire &&
                                                   liveVisDist >= 8.5f &&
                                                   liveVisDist <= 28.0f &&
                                                   !IsTargetUnengageableOnFoot(__instance, soldier, ptr, now);
                    bool inCoverNow = AiCore.IsOnCoverFast(h);

                    bool mustFinishMoveNow =
                        (remDistSq <= 10.5f * 10.5f && (!hasCloseEngageableEnemy || isInCoverDiveUnderFire)) ||
                        (!hasPersonalCoverLock && (isChargingNow || AiCore.IsSquadActivelyChargingFast(sq, now))) ||
                        exemptFromFlankHalt ||
                        (h.Combat.CachedInPointBlankMelee && liveVisDist <= 5.5f) ||
                        (supp >= 18f && !inCoverNow && destKind == AiCore.CachedDestKind.CombatCover && remDistSq <= 9.5f * 9.5f) ||
                        (VisionConfig.EnableBridgeCrossingDiscipline.Value && !inCoverNow && AiCore.IsOnBridgeOrNarrowCrossing(myPos));

                    if (mustFinishMoveNow)
                    {
                        if (h.Combat.FireAndMovement.InFiringHalt)
                        {
                            float dashDur = 4.8f + ((AiCore.GetDeterministicHash(ptr, 137) & 63) * (1.8f / 63f));
                            h.Combat.FireAndMovement.InFiringHalt = false;
                            h.Combat.FireAndMovement.PhaseStartTime = now;
                            h.Combat.FireAndMovement.PhaseEndTime = now + dashDur;
                            h.Combat.FireAndMovement.HaltLostSightTime = 0f;
                            h.Combat.FireAndMovement.AnchorMoveDest = AiCore.GetMoveDestinationFast(__instance);
                        }
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    if (now < h.Combat.WitnessHesitateUntil &&
                        !exemptFromFlankHalt &&
                        !inCoverNow &&
                        !(destKind == AiCore.CachedDestKind.CombatCover && remDistSq <= 4.0f * 4.0f))
                    {
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = false;
                        __result = false;
                        return false;
                    }

                    if (!ModCompat.IsEnabled(VisionConfig.EnableBoundingOverwatch, CompatYieldFlags.BoundingOverwatch))
                        return true;

                    Vector3 orderAnchor = AiCore.GetMoveDestinationFast(__instance);
                    int botHash = AiCore.GetDeterministicHash(ptr, 131);
                    FireAndMovementState st = h.Combat.FireAndMovement;
                    if (st.PhaseStartTime <= 0f ||
                        AiCore.VecDistSq(in st.AnchorMoveDest, in orderAnchor) > 5.0f * 5.0f)
                    {
                        float initDash = 4.8f + ((botHash & 63) * (1.8f / 63f));
                        st = new FireAndMovementState
                        {
                            InFiringHalt = false,
                            PhaseStartTime = now,
                            PhaseEndTime = now + initDash,
                            HaltLostSightTime = 0f,
                            AnchorMoveDest = orderAnchor
                        };
                        h.Combat.FireAndMovement = st;
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    if (sq != null &&
                        _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard lfBoard) &&
                        lfBoard.HasBuildingStrongpoint &&
                        now < lfBoard.BuildingHoldUntil)
                    {
                        float objDistMeters = lfBoard.HasActiveObjectiveTask
                            ? AiCore.Sqrt(AiCore.VecDistSq(in myPos, in lfBoard.ObjectivePosition))
                            : 0f;
                        StrongpointLeapfrogRole lfRole = CommandAndHqPolicy.EvaluateStrongpointLeapfrogRole(
                            true,
                            lfBoard.IsDefendingObjective,
                            lfBoard.BuildingBunkerDown,
                            lfBoard.IsAiChargeOrdered,
                            now < lfBoard.AiSquadRetreatUntil,
                            lfBoard.AliveMemberCount,
                            objDistMeters,
                            (botHash & 1) == 0,
                            lfBoard.LeapfrogOverwatchIsEven,
                            soldier.hasMg || h.Combat.CachedIsMachineGunner || AiCore.UsingBipodFast(soldier));

                        if (lfRole == StrongpointLeapfrogRole.HoldStrongpointOverwatch &&
                            inCoverNow &&
                            AiCore.VecDistSq(in myPos, in lfBoard.BuildingAnchorPos) <= 14.0f * 14.0f &&
                            (hasEnemyFire || lfBoard.HasActiveThreat))
                        {
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = false;
                            __result = false;
                            return false;
                        }
                        if (lfRole == StrongpointLeapfrogRole.BoundToNextCrossing &&
                            !st.InFiringHalt &&
                            remDistSq > 1.5f * 1.5f &&
                            (!hasLiveVisCenter || liveVisDist > 14.0f))
                        {
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = true;
                            __result = true;
                            return false;
                        }
                    }

                    if (st.InFiringHalt)
                    {
                        float dist = __instance.distFromTarget;
                        bool canStillEngage =
                            now < st.PhaseEndTime &&
                            hasEnemyFire &&
                            dist >= 8.5f &&
                            dist <= 165f &&
                            !IsTargetUnengageableOnFoot(__instance, soldier, ptr, now);

                        if (canStillEngage)
                        {
                            if (st.HaltLostSightTime > 0f)
                            {
                                st.HaltLostSightTime = 0f;
                                h.Combat.FireAndMovement = st;
                            }
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = false;
                            __result = false;
                            return false;
                        }

                        if (now < st.PhaseEndTime)
                        {
                            if (st.HaltLostSightTime <= 0f)
                            {
                                st.HaltLostSightTime = now;
                                h.Combat.FireAndMovement = st;
                            }

                            if ((now - st.PhaseStartTime) < 0.90f || (now - st.HaltLostSightTime) < 0.48f)
                            {
                                h.LastMoveTimeFrame = frame;
                                h.CachedIsMoveTimeResult = false;
                                __result = false;
                                return false;
                            }
                        }

                        float nextDash = 4.6f + (((botHash >> 6) & 63) * (1.6f / 63f));
                        st.InFiringHalt = false;
                        st.PhaseStartTime = now;
                        st.PhaseEndTime = now + nextDash;
                        st.HaltLostSightTime = 0f;
                        st.AnchorMoveDest = orderAnchor;
                        h.Combat.FireAndMovement = st;
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    bool hasCoverDest = destKind == AiCore.CachedDestKind.CombatCover || now < h.Stance.LocalCoverProtectedUntil;
                    bool alreadyOnCover = AiCore.IsOnCoverFast(h);
                    if (hasCoverDest &&
                        !alreadyOnCover &&
                        remDistSq > 0.35f * 0.35f &&
                        remDistSq <= 2.5f * 2.5f &&
                        hasEnemyFire)
                    {
                        if (h.Stance.ShortCoverDeferStartTime <= 0f || (now - h.Stance.ShortCoverDeferStartTime) > 1.5f)
                            h.Stance.ShortCoverDeferStartTime = now;
                        if (CoverAndStancePolicy.ShouldDeferFiringHaltToFinishCoverStep(
                                true,
                                false,
                                AiCore.Sqrt(remDistSq),
                                __instance.distFromTarget,
                                now - h.Stance.ShortCoverDeferStartTime))
                        {
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = true;
                            __result = true;
                            return false;
                        }
                    }
                    else if ((alreadyOnCover || remDistSq > 2.5f * 2.5f) && h.Stance.ShortCoverDeferStartTime > 0f)
                    {
                        h.Stance.ShortCoverDeferStartTime = 0f;
                    }

                    // Currently in Committed Dash (!st.InFiringHalt):
                    // Break open dash immediately when encountering a close enemy (<= 28m) or frontal contact (<= 45m within 42 deg)
                    // unless diving the final <= 7.5m into actual CombatCover!
                    if (now < st.PhaseEndTime)
                    {
                        bool breakDashForCloseContact = false;
                        if ((now - st.PhaseStartTime) >= 0.30f &&
                            !(destKind == AiCore.CachedDestKind.CombatCover && remDistSq <= 7.5f * 7.5f) &&
                            hasEnemyFire)
                        {
                            float cDist = __instance.distFromTarget;
                            if (cDist >= 8.5f && cDist <= 45.0f && !IsTargetUnengageableOnFoot(__instance, soldier, ptr, now))
                            {
                                if (cDist <= 28.0f)
                                {
                                    breakDashForCloseContact = true;
                                }
                                else if (AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 visC) &&
                                         AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in visC, in myPos)) <= 42.0f)
                                {
                                    breakDashForCloseContact = true;
                                }
                            }
                        }

                        if (!breakDashForCloseContact)
                        {
                            h.LastMoveTimeFrame = frame;
                            h.CachedIsMoveTimeResult = true;
                            __result = true;
                            return false;
                        }
                    }

                    float targetDist = __instance.distFromTarget;
                    bool hasCandidateTarget =
                        hasEnemyFire &&
                        targetDist >= 8.5f &&
                        targetDist <= 155f &&
                        !IsTargetUnengageableOnFoot(__instance, soldier, ptr, now);

                    if (!hasCandidateTarget)
                    {
                        // Stagger reaction windows during quiet marches so on sudden contact MGs + half of riflemen
                        // drop to a knee within 0.15-0.85s for base-of-fire while Assaulters + the other half keep bounding!
                        SoldierPersonality pers = GetPersonality(soldier);
                        bool isAssaulterBounder = pers == SoldierPersonality.Assaulter_Shock ||
                                                  pers == SoldierPersonality.Assaulter_Breacher ||
                                                  pers == SoldierPersonality.Assaulter_Skirmisher;
                        bool isBaseOfFireElement = soldier.hasMg ||
                                                   pers == SoldierPersonality.Gunner_Anchor ||
                                                   pers == SoldierPersonality.Gunner_Overwatch ||
                                                   (!isAssaulterBounder && ((botHash & 1) == 0));
                        float rollWindow = isBaseOfFireElement
                            ? (0.15f + (((botHash >> 8) & 31) * (0.70f / 31f)))
                            : (2.80f + (((botHash >> 8) & 31) * (2.00f / 31f)));

                        st.PhaseEndTime = now + rollWindow;
                        st.AnchorMoveDest = orderAnchor;
                        h.Combat.FireAndMovement = st;
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    // Evaluate clear kneeling LOF strictly ONCE at the Dash -> Halt phase boundary (zero per-frame raycasts)
                    bool clearToKneelAndFire = false;
                    if (AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 tPos))
                    {
                        IntPtr moveVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                        bool targetIsVeh = moveVisPtr != IntPtr.Zero &&
                                           AiCore.TryResolveSpottableByPtr(moveVisPtr, out AiCore.SoldierFastHandles moveSolH, out AiCore.VehicleFastHandles moveVh, out bool moveNonUnit) &&
                                           (moveVh != null
                                               ? moveVh.IsWheeledOrTank
                                               : (moveSolH == null && moveNonUnit &&
                                                  (AiCore.GetCachedSpottableByPtr(moveVisPtr)?.IsWheeledVehicleOrTank() ?? false)));
                        clearToKneelAndFire = HasClearLineOfFireFromCrouch(soldier, tPos, targetDist, targetIsVeh) ||
                                              ((targetDist <= 18.0f || !VisionConfig.NeverShootStandingInOpen.Value) && HasClearLineOfFireFromStanding(soldier, tPos, targetDist, targetIsVeh));
                    }

                    if (!clearToKneelAndFire)
                    {
                        // Reverse slope / berm blocks crouched shot here: keep sprinting another ~2.4s (~9-10m) toward crest/cover!
                        st.PhaseEndTime = now + 2.40f;
                        st.AnchorMoveDest = orderAnchor;
                        h.Combat.FireAndMovement = st;
                        h.LastMoveTimeFrame = frame;
                        h.CachedIsMoveTimeResult = true;
                        __result = true;
                        return false;
                    }

                    GenericGun heldGun = soldier.GetHeldGun();
                    bool isAutoOrMg = soldier.hasMg || (heldGun != null && !heldGun.bolt_required);
                    float baseHalt = isAutoOrMg ? 4.40f : 3.70f;
                    float haltJitter = ((botHash >> 13) & 63) * (0.95f / 63f);

                    st.InFiringHalt = true;
                    st.PhaseStartTime = now;
                    st.PhaseEndTime = now + baseHalt + haltJitter;
                    st.HaltLostSightTime = 0f;
                    st.AnchorMoveDest = orderAnchor;
                    h.Combat.FireAndMovement = st;

                    if (now >= h.Combat.NextBoundingHoldCountTime)
                    {
                        h.Combat.NextBoundingHoldCountTime = now + 5.0f;
                        BoundingOverwatchHoldsCount++;
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug("BoundingOverwatch", $"{soldier.faction} soldier entered {(baseHalt + haltJitter):F1}s committed firing halt ({targetDist:F0}m).");
                        }
                    }

                    h.LastMoveTimeFrame = frame;
                    h.CachedIsMoveTimeResult = false;
                    __result = false;
                    return false;
            }
        }

        // =====================================================================
        // PATCH 4: SoldierAI.UpdateMoveDirection (Wall, Trench-Exit & Stuck-Wire Vaulting)
        // =====================================================================
        internal struct BarbedWireStuckState
        {
            public Vector3 AnchorPos;
            public float FirstStuckTime;
            public float LastSeenTime;
        }

        internal static readonly Dictionary<IntPtr, bool> _barbedWireColliderCache = new Dictionary<IntPtr, bool>(256);

        private static bool IsBarbedWireName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            return name.IndexOf("wire", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("barbed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("concertina", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("chevaux", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("razor", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsBarbedWireCollider(Collider col)
        {
            if (!AiCore.IsUnityAlive(col))
                return false;

            IntPtr colPtr = col.Pointer;
            if (_barbedWireColliderCache.TryGetValue(colPtr, out bool cached))
                return cached;

            bool isWire = IsBarbedWireName(col.name);
            Transform tr = !isWire ? col.transform : null;
            if (!isWire && AiCore.IsUnityAlive(tr))
            {
                Transform p1 = tr.parent;
                if (AiCore.IsUnityAlive(p1))
                {
                    isWire = IsBarbedWireName(p1.name);
                    Transform p2 = !isWire ? p1.parent : null;
                    if (!isWire && AiCore.IsUnityAlive(p2))
                        isWire = IsBarbedWireName(p2.name);
                }
            }

            if (_barbedWireColliderCache.Count > 512)
                _barbedWireColliderCache.Clear();
            _barbedWireColliderCache[colPtr] = isWire;
            return isWire;
        }

        private static bool IsValidVaultObstacle(
            SoldierAI ai,
            Soldier soldier,
            IntPtr botPtr,
            Transform tr,
            ref Vector3 vaultPos,
            float now,
            out string vaultOrRejectReason)
        {
            vaultOrRejectReason = "wall_obstacle";
            tr.GetPositionAndRotation(out Vector3 myPos, out Quaternion trRot);

            Vector3 fwd = AiCore.QuaternionForward(in trRot);
            fwd.y = 0f;
            float fwdSq = AiCore.VecSqrMag(in fwd);
            if (fwdSq < 0.001f)
            {
                vaultOrRejectReason = "bad_forward";
                return false;
            }
            fwd = AiCore.VecScale(in fwd, 1f / MathF.Sqrt(fwdSq));

            // 1. Check current path-segment move vector (ai.dir) OR final MoveDestination so multi-node paths
            //    that turn a corner 50-150m later are never falsely rejected as "not_moving_across"!
            Vector3 curMoveDir = ai.dir;
            curMoveDir.y = 0f;
            float curMoveSq = AiCore.VecSqrMag(in curMoveDir);
            Vector3 curMoveNorm = curMoveSq > 0.04f ? AiCore.VecScale(in curMoveDir, 1f / MathF.Sqrt(curMoveSq)) : AiCore.VecZero;
            bool movingForwardAlongSegment = curMoveSq > 0.04f && AiCore.VecDot(in fwd, in curMoveNorm) >= 0.30f;
            if (!movingForwardAlongSegment)
            {
                Vector3 moveDest = ai.MoveDestination;
                Vector3 toDest = AiCore.Vec3(moveDest.x - myPos.x, 0f, moveDest.z - myPos.z);
                float toDestSq = AiCore.VecSqrMag(in toDest);
                if (toDestSq > 0.36f)
                {
                    Vector3 toDestNorm = AiCore.VecScale(in toDest, 1f / MathF.Sqrt(toDestSq));
                    if (AiCore.VecDot(in fwd, in toDestNorm) < 0.30f)
                    {
                        vaultOrRejectReason = "not_moving_across";
                        return false;
                    }
                }
            }

            // 2. Front-face probe using ResourcesManager.vaultMask | groundMask (Default | Terrain | InvisibleTrepassableWall):
            //    Matches native Soldier.CanVault (0x180742C40), which detects simplified InvisibleTrepassableWall collision
            //    boxes on sandbags, fences, parapets, and window sills via a r=0.30f CheckSphere at +0.50m.
            int vaultMask = AiCore.GetMovementObstacleMask();
            int groundMask = AiCore.GetSolidEnvironmentMask();
            RaycastHit frontHit;
            Vector3 sphereOrigin = AiCore.Vec3(myPos.x - fwd.x * 0.22f, myPos.y + 0.50f - fwd.y * 0.22f, myPos.z - fwd.z * 0.22f);
            bool foundFace = Physics.SphereCast(sphereOrigin, 0.22f, fwd, out frontHit, 1.15f, vaultMask, QueryTriggerInteraction.Ignore);
            if (!foundFace || frontHit.m_Distance <= 0.001f)
            {
                if (!Physics.Raycast(AiCore.Vec3(myPos.x - fwd.x * 0.15f, myPos.y + 0.38f, myPos.z - fwd.z * 0.15f), fwd, out frontHit, 1.05f, vaultMask, QueryTriggerInteraction.Ignore) &&
                    !Physics.Raycast(AiCore.Vec3(myPos.x - fwd.x * 0.15f, myPos.y + 0.78f, myPos.z - fwd.z * 0.15f), fwd, out frontHit, 1.05f, vaultMask, QueryTriggerInteraction.Ignore))
                {
                    vaultOrRejectReason = "no_solid_face";
                    return false;
                }
            }

            Vector3 frontPt = frontHit.m_Point;
            Vector3 frontNorm = frontHit.m_Normal;
            float frontDist = frontHit.m_Distance;
            float dxWall = frontPt.x - myPos.x;
            float dzWall = frontPt.z - myPos.z;
            float horizToWall = MathF.Sqrt(dxWall * dxWall + dzWall * dzWall);
            if (horizToWall > 0.88f)
            {
                vaultOrRejectReason = "too_far";
                return false;
            }

            // 2B. Validate & repair vanilla CanVault's vaultPos (allow up to 6.2m drop when trapped inside an elevated
            //     building shell with missing stairs, and wider trench-parapet slope tolerances when stuck in a trench):
            AiCore.SoldierFastHandles vaultH = AiCore.GetOrCreateSoldierHandles(soldier);
            float trapAge = (vaultH != null && vaultH.Goap.FootStuck.RoomTrapSince > 0f && now >= vaultH.Goap.FootStuck.RoomTrapSince)
                ? (now - vaultH.Goap.FootStuck.RoomTrapSince)
                : 0f;
            bool isRoomOrTrenchTrapped = trapAge >= 8.0f;
            bool stuckEscalated = isRoomOrTrenchTrapped || (vaultH != null && vaultH.Goap.FootStuck.ConsecutiveUnsticks >= 2);
            float maxVaultDropY = (isRoomOrTrenchTrapped && !soldier.isBleeding) ? 6.2f : 1.68f;
            bool hasVaultWater = AiCore.TryGetActiveWaterLevel(out float vaultWaterY);

            float landDx = vaultPos.x - myPos.x;
            float landDz = vaultPos.z - myPos.z;
            float landHorizSq = landDx * landDx + landDz * landDz;
            float initRise = vaultPos.y - myPos.y;
            float initDrop = myPos.y - vaultPos.y;
            bool landingValid = AiCore.VecSqrMag(in vaultPos) > 0.04f &&
                                landHorizSq >= 0.16f &&
                                landHorizSq <= 2.05f * 2.05f &&
                                initRise <= 1.68f &&
                                initDrop <= maxVaultDropY &&
                                (!hasVaultWater || vaultPos.y > vaultWaterY + 0.15f) &&
                                !Physics.CheckSphere(AiCore.Vec3(vaultPos.x, vaultPos.y + 0.95f, vaultPos.z), 0.20f, vaultMask | groundMask, QueryTriggerInteraction.Ignore);
            if (!landingValid)
            {
                float landFwd = AiCore.Clamp(frontDist + 0.68f, 0.95f, 1.38f);
                Vector3 landProbeStart = AiCore.Vec3(myPos.x + fwd.x * landFwd, myPos.y + 1.68f, myPos.z + fwd.z * landFwd);
                float rayDist = maxVaultDropY > 2.0f ? (1.68f + maxVaultDropY + 0.60f) : 3.20f;
                if (!Physics.Raycast(landProbeStart, AiCore.VecDown, out RaycastHit landHit, rayDist, groundMask, QueryTriggerInteraction.Ignore) ||
                    landHit.m_Normal.y < 0.62f ||
                    landHit.m_Collider == 0 ||
                    (hasVaultWater && landHit.m_Point.y <= vaultWaterY + 0.15f) ||
                    (landHit.m_Point.y - myPos.y) > 1.68f ||
                    (myPos.y - landHit.m_Point.y) > maxVaultDropY)
                {
                    vaultOrRejectReason = AiCore.IsVehicleColliderHit(in landHit) ? "vehicle_hull" : "no_landing";
                    return false;
                }
                if (AiCore.IsVehicleColliderHit(in landHit))
                {
                    vaultOrRejectReason = "vehicle_hull";
                    return false;
                }
                Collider landCol = landHit.collider;
                Vector3 landHitPt = landHit.m_Point;
                if (!AiCore.IsUnityAlive(landCol) ||
                    landCol.gameObject.layer == 4 ||
                    Physics.CheckSphere(AiCore.Vec3(landHitPt.x, landHitPt.y + 0.95f, landHitPt.z), 0.20f, vaultMask, QueryTriggerInteraction.Ignore))
                {
                    vaultOrRejectReason = "no_landing";
                    return false;
                }
                vaultPos = landHitPt;
            }

            if (AiCore.IsVehicleColliderHit(in frontHit))
            {
                vaultOrRejectReason = "vehicle_hull";
                return false;
            }
            Collider frontCol = frontHit.collider;
            bool frontIsTerrain = AiCore.IsTerrainCollider(frontCol);
            float vaultLandingRise = vaultPos.y - myPos.y;

            if (frontIsTerrain)
            {
                // Carved terrain trench walls are steep unwalkable cuts (>= ~52 deg normally, widened to ~40 deg when
                // stuck in a trench) with a genuine step-up onto the parapet lip; ordinary hills/bumps are rejected.
                float maxTerrainNormalY = stuckEscalated ? 0.76f : 0.62f;
                if (AiCore.Abs(frontNorm.y) > maxTerrainNormalY || vaultLandingRise < 0.45f)
                {
                    vaultOrRejectReason = "terrain_slope";
                    return false;
                }
            }
            else
            {
                float maxWallNormalY = vaultLandingRise >= 0.45f
                    ? (stuckEscalated ? 0.78f : 0.68f)
                    : 0.60f;
                if (AiCore.Abs(frontNorm.y) > maxWallNormalY)
                {
                    // Allow vertical walls AND battered wooden/earth trench revetment walls when stepping up onto a parapet
                    // lip, while rejecting walkable <= 45 deg sloped ramps.
                    vaultOrRejectReason = "sloped_surface";
                    return false;
                }
            }

            // 3. Reject full-height walls (> 1.68m) and measure true obstacle crest height at BOTH +3cm (thin 4-12cm wooden
            //    fences / stone walls where +16cm previously overshot onto the far-side floor!) AND +20cm (thicker parapets).
            Vector3 intoWall = AiCore.Vec3(-frontNorm.x, 0f, -frontNorm.z);
            float intoWallSq = AiCore.VecSqrMag(in intoWall);
            intoWall = intoWallSq > 0.01f ? AiCore.VecScale(in intoWall, 1f / MathF.Sqrt(intoWallSq)) : fwd;

            int wallProbeMask = vaultMask | groundMask;
            if (Physics.CheckSphere(
                    AiCore.Vec3(frontPt.x + intoWall.x * 0.06f, myPos.y + 1.76f, frontPt.z + intoWall.z * 0.06f),
                    0.12f,
                    wallProbeMask,
                    QueryTriggerInteraction.Ignore) ||
                Physics.CheckSphere(
                    AiCore.Vec3(frontPt.x + intoWall.x * 0.24f, myPos.y + 1.76f, frontPt.z + intoWall.z * 0.24f),
                    0.12f,
                    wallProbeMask,
                    QueryTriggerInteraction.Ignore))
            {
                vaultOrRejectReason = "too_high";
                return false;
            }

            float crestHeight = vaultLandingRise;
            RaycastHit bestCrestHit = default;
            bool hasCrestHit = false;
            for (int pIdx = 0; pIdx < 2; pIdx++)
            {
                float inset = pIdx == 0 ? 0.03f : 0.20f;
                Vector3 crestProbeOrigin = AiCore.Vec3(
                    frontPt.x + intoWall.x * inset,
                    myPos.y + 1.74f,
                    frontPt.z + intoWall.z * inset);
                if (Physics.Raycast(crestProbeOrigin, AiCore.VecDown, out RaycastHit crestHit, 1.50f, vaultMask, QueryTriggerInteraction.Ignore))
                {
                    float probedCrest = crestHit.m_Point.y - myPos.y;
                    if (probedCrest > crestHeight)
                    {
                        crestHeight = probedCrest;
                        bestCrestHit = crestHit;
                        hasCrestHit = true;
                    }
                }
            }

            // 3B. Vehicle Hull & Barbed Wire Discipline:
            // Never vault onto tank hulls, truck beds, or vehicle fenders; keep barbed wire unvaultable
            // during normal movement so wire lines act as real tactical obstacles until wedged >= 3.5s.
            if (hasCrestHit && AiCore.IsVehicleColliderHit(in bestCrestHit))
            {
                vaultOrRejectReason = "vehicle_hull";
                return false;
            }
            Collider crestCol = hasCrestHit ? bestCrestHit.collider : null;
            if (IsBarbedWireCollider(frontCol) || IsBarbedWireCollider(crestCol))
            {
                BarbedWireStuckState wireSt = vaultH != null ? vaultH.Combat.BarbedWireStuck : default;
                if (wireSt.LastSeenTime <= 0f ||
                    now - wireSt.LastSeenTime > 2.2f ||
                    AiCore.VecDistSq(in myPos, in wireSt.AnchorPos) > 1.35f)
                {
                    if (vaultH != null)
                    {
                        vaultH.Combat.BarbedWireStuck = new BarbedWireStuckState
                        {
                            AnchorPos = myPos,
                            FirstStuckTime = now,
                            LastSeenTime = now
                        };
                    }
                    vaultOrRejectReason = "barbed_wire";
                    return false;
                }

                wireSt.LastSeenTime = now;
                vaultH.Combat.BarbedWireStuck = wireSt;
                if (now - wireSt.FirstStuckTime < 3.5f)
                {
                    vaultOrRejectReason = "barbed_wire";
                    return false;
                }

                vaultH.Combat.BarbedWireStuck = default;
                vaultOrRejectReason = "barbed_wire_unstuck";
            }

            if (crestHeight < 0.38f)
            {
                vaultOrRejectReason = "flat_or_low";
                return false;
            }
            if (crestHeight > 1.68f || vaultLandingRise > 1.68f)
            {
                vaultOrRejectReason = "too_high";
                return false;
            }

            bool allowRooftopBailJump = vaultH != null && vaultH.Combat.ConsecutiveNoFloorVaultRejects >= 4;
            float effectiveMaxDropY = allowRooftopBailJump ? AiCore.Max(maxVaultDropY, 7.5f) : maxVaultDropY;
            if (!HasClearVaultArcAndLanding(myPos, vaultPos, vaultMask, crestHeight, out vaultOrRejectReason, effectiveMaxDropY))
            {
                if (vaultH != null && vaultOrRejectReason == "no_landing_floor" && vaultH.Combat.ConsecutiveNoFloorVaultRejects < 250)
                    vaultH.Combat.ConsecutiveNoFloorVaultRejects++;
                return false;
            }
            if (vaultH != null)
                vaultH.Combat.ConsecutiveNoFloorVaultRejects = 0;

            // 4. Far-side grade & trench-lip level-off check:
            // Reject staircases or continuous hills/bluffs that keep rising beyond the lip, while allowing
            // genuine trench exits where the ground levels off onto the parapet / battlefield above!
            float farDist = frontDist + 0.88f;
            Vector3 farOrigin = AiCore.Vec3(myPos.x + fwd.x * farDist, myPos.y + crestHeight + 0.65f, myPos.z + fwd.z * farDist);
            if (Physics.Raycast(farOrigin, AiCore.VecDown, out RaycastHit farHit, crestHeight + 1.85f, groundMask, QueryTriggerInteraction.Ignore))
            {
                if (AiCore.IsVehicleColliderHit(in farHit))
                {
                    vaultOrRejectReason = "vehicle_hull";
                    return false;
                }
                Vector3 farHitPt = farHit.m_Point;
                if (farHitPt.y > myPos.y + crestHeight + 0.18f)
                {
                    vaultOrRejectReason = "uphill_ramp";
                    return false;
                }

                bool farIsElevatedTerrain = farHitPt.y > myPos.y + 0.35f &&
                                            AiCore.IsTerrainCollider(farHit.collider);
                bool isBatteredTrenchRevetment = !frontIsTerrain && AiCore.Abs(frontNorm.y) > 0.58f;
                if (frontIsTerrain || farIsElevatedTerrain || isBatteredTrenchRevetment)
                {
                    if (farHit.m_Normal.y < 0.80f)
                    {
                        vaultOrRejectReason = "terrain_hillside";
                        return false;
                    }

                    float beyondDist = frontDist + 1.48f;
                    Vector3 beyondOrigin = AiCore.Vec3(myPos.x + fwd.x * beyondDist, myPos.y + crestHeight + 0.85f, myPos.z + fwd.z * beyondDist);
                    if (Physics.Raycast(beyondOrigin, AiCore.VecDown, out RaycastHit beyondHit, crestHeight + 2.05f, groundMask, QueryTriggerInteraction.Ignore) &&
                        beyondHit.m_Point.y > farHitPt.y + 0.24f)
                    {
                        vaultOrRejectReason = "terrain_hillside";
                        return false;
                    }

                    if (vaultOrRejectReason == "wall_obstacle")
                        vaultOrRejectReason = "trench_exit";
                }
            }

            return true;
        }

        private static bool TryCanVaultForBot(
            SoldierAI ai,
            Soldier soldier,
            Transform solTr,
            out Vector3 vaultPos,
            out bool stoodUpFromCrouch)
        {
            vaultPos = default;
            stoodUpFromCrouch = false;
            if (ReferenceEquals(soldier, null) || soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            SoldierPose curPose = soldier.m_pose;
            if (curPose == SoldierPose.Idle)
                return soldier.CanVault(out vaultPos);

            if (curPose != SoldierPose.Crouch ||
                !AiCore.IsUnityAlive(solTr) ||
                soldier.IsOnCover() ||
                AiCore.UsingBipodFast(soldier) ||
                AiCore.IsReloadingFast(soldier) ||
                soldier.isInHandsAnimation ||
                soldier.isInBodyAnimation)
            {
                return false;
            }

            Vector3 myPos = AiCore.FastGetPosition(solTr);
            if (AiCore.HasLowCeilingOverhead(myPos, 2.0f))
                return false;

            Vector3 rawFwd = !ReferenceEquals(ai, null) ? ai.dir : AiCore.VecZero;
            Vector3 dir = AiCore.Vec3(rawFwd.x, 0f, rawFwd.z);
            float dirSq = AiCore.VecSqrMag(in dir);
            if (dirSq < 0.01f)
            {
                Vector3 trFwd = solTr.forward;
                dir = AiCore.Vec3(trFwd.x, 0f, trFwd.z);
                dirSq = AiCore.VecSqrMag(in dir);
            }
            if (dirSq < 0.01f)
                return false;
            dir = AiCore.VecScale(in dir, 1f / AiCore.Sqrt(dirSq));

            Vector3 waistOrig = AiCore.Vec3(myPos.x, myPos.y + 0.65f, myPos.z);
            Vector3 headOrig = AiCore.Vec3(myPos.x, myPos.y + 1.55f, myPos.z);
            if (!AiCore.RaycastEnvironment(waistOrig, dir, 1.25f, solTr, out _, ignoreVehicles: true) ||
                AiCore.RaycastEnvironment(headOrig, dir, 1.35f, solTr, out _, ignoreVehicles: true))
            {
                return false;
            }

            bool ok = false;
            try
            {
                soldier.m_pose = SoldierPose.Idle;
                ok = soldier.CanVault(out vaultPos);
            }
            finally
            {
                soldier.m_pose = SoldierPose.Crouch;
            }

            if (ok)
            {
                stoodUpFromCrouch = true;
                return true;
            }

            vaultPos = default;
            return false;
        }

        /// <summary>
        /// Allows grounded dry foot bots on a trench rim to step directly off the side into a trench
        /// (<c>0.65m..2.65m</c> drop onto a walkable trench floor) when native <c>CPathFinding</c>
        /// (which symmetrically rejects <c>|slope| &gt;= 58°</c> in both directions) either fails or routes
        /// them <c>20m–40m</c> around the exposed parapet to a trench entrance.
        /// </summary>
        private static bool TryStepOffIntoTrench(SoldierAI ai, Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (ai.moveDirectlyToward_end > now || !AiCore.IsUnityAlive(h.Tr))
                return false;

            Vector3 myPos = AiCore.FastGetPosition(h.Tr);
            if (AiCore.IsOnBridgeOrNarrowCrossing(myPos))
                return false;

            if (AiCore.TryGetActiveWaterLevel(out float waterY) && myPos.y <= waterY + 0.35f)
                return false;

            Vector3 dest = ai.MoveDestination;
            Vector3 toDestFlat = AiCore.Vec3(dest.x - myPos.x, 0f, dest.z - myPos.z);
            float flatDistSq = AiCore.VecSqrMag(in toDestFlat);
            if (flatDistSq < 0.49f)
                return false;

            float flatDist = AiCore.Sqrt(flatDistSq);
            Vector3 toDestDir = AiCore.VecScale(in toDestFlat, 1f / flatDist);
            Vector3 rawDir = ai.dir;
            Vector3 curDirFlat = AiCore.Vec3(rawDir.x, 0f, rawDir.z);
            float curDirSq = AiCore.VecSqrMag(in curDirFlat);
            float dirAlignment = curDirSq > 0.01f
                ? AiCore.VecDot(AiCore.VecScale(in curDirFlat, 1f / MathF.Sqrt(curDirSq)), in toDestDir)
                : -1f;

            float destDropY = myPos.y - dest.y;
            bool destIsInsideTrench = flatDist <= 7.5f && destDropY >= 0.65f && destDropY <= 2.65f;
            bool pathDetouringOrFailed =
                ai.pathCreationFails > 0 ||
                (destIsInsideTrench ? dirAlignment < 0.60f : dirAlignment < 0.25f);

            if (!pathDetouringOrFailed)
                return false;

            float stepDist = AiCore.Clamp(flatDist, 1.35f, 2.35f);
            Vector3 rawStepTarget = AiCore.Vec3(
                myPos.x + toDestDir.x * stepDist,
                myPos.y - 1.35f,
                myPos.z + toDestDir.z * stepDist);

            if (!AiCore.TryValidateAndSnapDirectMicroStep(
                    myPos,
                    rawStepTarget,
                    out Vector3 snappedDropPos,
                    out _,
                    maxFlatDist: 2.8f,
                    maxStepDeltaY: 0.45f,
                    maxStepDownDeltaY: 2.65f))
            {
                return false;
            }

            float actualDrop = myPos.y - snappedDropPos.y;
            if (actualDrop < 0.65f || actualDrop > 2.65f)
                return false;

            if (destIsInsideTrench)
            {
                // Destination itself is at trench depth: ensure the step-off lands near the destination's floor level.
                if (AiCore.Abs(snappedDropPos.y - dest.y) > 1.10f)
                    return false;
            }
            else
            {
                // Crossing a trench toward a high-ground destination: only drop in if the trench is shallow enough
                // (<= 1.58m) to vault out the far side, and verify the floor doesn't keep plunging down a cliff/ravine.
                if (actualDrop > 1.58f || dest.y < snappedDropPos.y - 0.50f)
                    return false;

                int groundMask = AiCore.GetSolidEnvironmentMask();
                Vector3 aheadProbe = AiCore.Vec3(
                    snappedDropPos.x + toDestDir.x * 1.15f,
                    snappedDropPos.y + 1.20f,
                    snappedDropPos.z + toDestDir.z * 1.15f);
                if (!Physics.Raycast(aheadProbe, AiCore.VecDown, out RaycastHit aheadHit, 2.00f, groundMask, QueryTriggerInteraction.Ignore) ||
                    aheadHit.m_Point.y < snappedDropPos.y - 0.55f)
                {
                    return false;
                }
            }

            float stepDuration = AiCore.Clamp(stepDist / 2.2f, 0.55f, 1.10f);
            ai.MoveDirectlyToward(snappedDropPos, stepDuration);
            h.Combat.NextVaultCheckTime = now + stepDuration + 0.35f;
            return true;
        }

        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.UpdateMoveDirection))]
        [NativeDetourTarget(typeof(SoldierAI), nameof(SoldierAI.UpdateMoveDirection))]
        public static class SoldierAI_UpdateMoveDirection_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeUpdateMoveDirectionDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeUpdateMoveDirectionDelegate _nativeDetourDelegate;
            private static NativeUpdateMoveDirectionDelegate _origUpdateMoveDirection;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<SoldierAI, NativeUpdateMoveDirectionDelegate>(
                    "NativeMethodInfoPtr_UpdateMoveDirection_Private_Void_0",
                    "UpdateMoveDirection",
                    "System.Void",
                    NativeUpdateMoveDirectionDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origUpdateMoveDirection);
            }

            private static void NativeUpdateMoveDirectionDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                _origUpdateMoveDirection?.Invoke(selfPtr, methodInfo);
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableWallVaulting.Value || selfPtr == IntPtr.Zero)
                    return;

                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAiPtr(selfPtr);
                    if (h != null && !ReferenceEquals(h.Ai, null))
                        EvaluateUpdateMoveDirectionPostfix(h, h.Ai);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("UpdateMoveDirDetour", ex);
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UpdateMoveDir, profStart);
                }
            }

            public static void Postfix(SoldierAI __instance)
            {
                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableWallVaulting.Value || ReferenceEquals(__instance, null))
                        return;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (h != null)
                        EvaluateUpdateMoveDirectionPostfix(h, __instance);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("UpdateMoveDir", ex);
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UpdateMoveDir, profStart);
                }
            }

            private static void EvaluateUpdateMoveDirectionPostfix(AiCore.SoldierFastHandles h, SoldierAI __instance)
            {
                    int frameCount = AiCore.FastFrameCount;
                    if (h.Vision.LastUpdateMoveDirRenderFrame == frameCount)
                        return;
                    h.Vision.LastUpdateMoveDirRenderFrame = frameCount;

                    if (ModCompat.IsExternalRescueBot(h.Ref))
                        return;

                    float now = AiCore.FastTime;
                    bool needDeadzone = now >= h.Combat.NextDeadzoneNodeCheckTime || now < h.Combat.NextDeadzoneNodeCheckTime - 2.0f;
                    bool needVault = now >= h.Combat.NextVaultCheckTime || now < h.Combat.NextVaultCheckTime - 3.0f;
                    if (!needDeadzone && !needVault)
                        return;

                    IntPtr ptr = h.Ptr;
                    if (!AiCore.IsLocallyOwnedBot(h) || AiCore.IsSoldierInVehicleOrTransition(h.Ref))
                    {
                        h.Combat.NextDeadzoneNodeCheckTime = now + 1.50f;
                        h.Combat.NextVaultCheckTime = now + 1.50f;
                        return;
                    }

                    Soldier soldier = h.Ref;
                    if (needDeadzone)
                        TryPopVerticalDeadzonePathNode(__instance, h, soldier, now, frameCount);

                    if (!needVault)
                        return;

                    if (AiCore.FastUnscaledDeltaTime > 0.055f)
                    {
                        h.Combat.NextVaultCheckTime = now + 0.25f;
                        return;
                    }

                    h.Combat.NextVaultCheckTime = now + 0.50f;

                    if (soldier.m_pose == SoldierPose.Prone ||
                        AiCore.IsInBodyAnimationFast(soldier, now) ||
                        AiCore.IsJumpingFast(soldier, now) ||
                        AiCore.IsCarryingBodyFast(soldier) ||
                        AiCore.IsCarriedFast(soldier) ||
                        AiCore.HasSurrendedFast(soldier))
                    {
                        return;
                    }

                    bool isMoving = AiCore.IsMovingFast(h, __instance, now);
                    if (isMoving && TryCanVaultForBot(__instance, soldier, h.Tr, out Vector3 vaultPos, out bool stoodUpFromCrouch))
                    {
                        if (!IsValidVaultObstacle(__instance, soldier, ptr, h.Tr, ref vaultPos, now, out string vaultOrRejectReason))
                        {
                            SlopedVaultsRejectedCount++;
                            if (vaultOrRejectReason == "sloped_surface" ||
                                vaultOrRejectReason == "terrain_slope" ||
                                vaultOrRejectReason == "uphill_ramp" ||
                                vaultOrRejectReason == "no_solid_face")
                            {
                                byte streak = h.Combat.ConsecutiveSlopeVaultRejects;
                                if (streak < 2)
                                    h.Combat.ConsecutiveSlopeVaultRejects = (byte)(streak + 1);
                                float cd = streak == 0 ? 0.85f : (streak == 1 ? 1.50f : 2.35f);
                                h.Combat.NextVaultCheckTime = now + cd;
                            }
                            else
                            {
                                h.Combat.ConsecutiveSlopeVaultRejects = 0;
                                h.Combat.NextVaultCheckTime = now + (vaultOrRejectReason == "barbed_wire" ? 0.55f : 0.85f);
                            }
                            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.VaultRejected, vaultOrRejectReason);
                            return;
                        }

                        h.Combat.ConsecutiveSlopeVaultRejects = 0;
                        if (AiCore.TryConsumeBotRpcBudget(0.35f))
                        {
                            if (stoodUpFromCrouch)
                                SetBotPose(__instance, soldier, SoldierPose.Idle, forceImmediate: true, priority: SoldierStancePriority.MovementOverrideOrVault);
                            soldier.Vault(vaultPos);
                            h.Combat.NextVaultCheckTime = now + 2.20f;
                            WallsVaulted++;
                            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.Vault, vaultOrRejectReason);
                        }
                        return;
                    }

                    if (CoverAndStancePolicy.ShouldAllowTrenchStepOffCheck(
                            isMoving,
                            __instance.pathCreationFails,
                            soldier.IsOnCover(),
                            AiCore.UsingBipodFast(soldier)))
                    {
                        h.Combat.ConsecutiveSlopeVaultRejects = 0;
                        TryStepOffIntoTrench(__instance, soldier, h, now);
                    }
            }

            // Native SoldierAI.nodeReachedDist (0.30m) is 3D Euclidean; when terrain/rubble/trenches cause
            // a >=0.22m..1.40m height difference at a node, pop it horizontally so bots do not orbit.
            private static void TryPopVerticalDeadzonePathNode(SoldierAI ai, AiCore.SoldierFastHandles h, Soldier soldier, float now, int frameCount)
            {
                if (now < h.Combat.NextDeadzoneNodeCheckTime && now >= h.Combat.NextDeadzoneNodeCheckTime - 2.0f)
                    return;

                h.Combat.NextDeadzoneNodeCheckTime = now + 0.16f;

                if (!AiCore.IsUnityAlive(h.Tr) ||
                    !AiCore.IsMovingFast(h, ai, now) ||
                    AiCore.IsInBodyAnimationFast(soldier, now) ||
                    AiCore.IsCarryingBodyFast(soldier) ||
                    AiCore.IsCarriedFast(soldier) ||
                    AiCore.HasSurrendedFast(soldier))
                {
                    return;
                }

                IntPtr pathPtr = AiCore.GetRawAiPathPtr(ai);
                if (pathPtr == IntPtr.Zero || AiCore.GetPathNodesCountFast(pathPtr) <= 0)
                    return;

                if (!AiCore.TryGetCurrentPathNodePointFast(pathPtr, out Vector3 nodePos))
                    return;

                Vector3 myPos = AiCore.GetCachedPosition(h, frameCount);
                float dx = nodePos.x - myPos.x;
                float dz = nodePos.z - myPos.z;
                if (dx * dx + dz * dz > 0.48f * 0.48f)
                    return;

                float absDy = AiCore.Abs(nodePos.y - myPos.y);
                if (absDy < 0.22f || absDy > 1.40f)
                    return;

                AIUsingPath aiUsing = h.CachedAiUsingPath;
                if (ReferenceEquals(aiUsing, null))
                {
                    aiUsing = ai.TryCast<AIUsingPath>();
                    h.CachedAiUsingPath = aiUsing;
                }
                if (ReferenceEquals(aiUsing, null))
                    return;

                if (!AiCore.TryAdvancePathNextNode(pathPtr, aiUsing))
                    return;
                IntPtr postPathPtr = AiCore.GetRawAiPathPtr(ai);
                if (postPathPtr != IntPtr.Zero && AiCore.GetPathNodesCountFast(postPathPtr) > 0)
                {
                    if (!AiCore.TryGetCurrentPathNodePointFast(postPathPtr, out Vector3 nextPt))
                        return;
                    ai.dir = AiCore.VecSub(in nextPt, in myPos);
                    soldier.CheckInteractionInWalkRange(myPos, nextPt);
                }
                else
                {
                    ai.Stop(true);
                    if (ai.CloseToDest(myPos, 1.5f))
                    {
                        soldier.TryToGetToActualCover();
                    }
                }
            }
        }

        // =====================================================================
        // PATCH 4B: SoldierAI.GetSpacingFromSquad (Bridge Discipline & Player Crosshair Clearance)
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.GetSpacingFromSquad))]
        [CompatDomain(CompatYieldFlags.FriendlyVehicleRightOfWay)]
        public static class SoldierAI_GetSpacingFromSquad_Patch
        {
            public static void Postfix(SoldierAI __instance, ref Vector3 __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null) || __instance.Pointer == IntPtr.Zero)
                        return;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h) || !AiCore.IsUnityAlive(h.Tr) || AiCore.IsSoldierInVehicleOrTransition(h.Ref))
                        return;

                    float now = AiCore.FastTime;
                    if (TryGetProtectedBotMoveOverride(h.Ptr, now, out Vector3 moveOverride))
                    {
                        __result = moveOverride;
                        return;
                    }

                    bool bridgeEnabled = VisionConfig.EnableBridgeCrossingDiscipline.Value;
                    bool ffEnabled = VisionConfig.EnableFriendlyFireAvoidance.Value;
                    bool vehRowEnabled = ModCompat.IsEnabled(VisionConfig.EnableFriendlyVehicleRightOfWay, CompatYieldFlags.FriendlyVehicleRightOfWay);
                    bool antiStackEnabled = ModCompat.IsEnabled(VisionConfig.EnableAntiStacking, CompatYieldFlags.AntiStacking);
                    if (!bridgeEnabled && !ffEnabled && !vehRowEnabled && !antiStackEnabled)
                        return;

                    Soldier soldier = h.Ref;
                    Vector3 myPos = AiCore.FastGetPosition(h.Tr);
                    Vector3 moveDest = __instance.MoveDestination;
                    bool onBridgeSpan = false;
                    bool hasWater = AiCore.TryGetActiveWaterLevel(out float scatterWaterY);
                    bool botUnderCeiling = AiCore.HasLowCeilingOverhead(myPos, 8.5f);
                    bool destUnderCeiling = botUnderCeiling || AiCore.HasLowCeilingOverhead(moveDest, 8.5f);
                    bool enclosedScatterCancelled = false;

                    if (bridgeEnabled && AiCore.VecDistSq(in __result, in moveDest) > 1.0f)
                    {
                        // Cancel vanilla's 5m-35m sideways waypoint scatter when on, targeting, or approaching a bridge,
                        // OR when sideways scatter flings the waypoint from dry elevated ground into deep water or a ravine.
                        bool isBridge =
                            AiCore.IsApproachingOrOnBridge(__instance, h, myPos, moveDest) ||
                            AiCore.IsOnBridgeOrNarrowCrossing(__result);

                        bool dropOffEmbankment = false;
                        bool isWaterDrop = false;
                        bool isSheerCliffUpJump = false;
                        if (!isBridge)
                        {
                            float sdx = __result.x - myPos.x;
                            float sdz = __result.z - myPos.z;
                            float flatDistToScatter = AiCore.Sqrt(sdx * sdx + sdz * sdz);
                            dropOffEmbankment = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(
                                hasWater,
                                scatterWaterY,
                                myPos.y,
                                moveDest.y,
                                __result.y,
                                flatDistToScatter,
                                AiCore.IsPositionUnderground(myPos, 0.5f),
                                out isWaterDrop,
                                out isSheerCliffUpJump);
                        }

                        if (isBridge || dropOffEmbankment)
                        {
                            __result = moveDest;
                            onBridgeSpan = isBridge || isWaterDrop;
                            if (now >= h.Combat.NextBridgeAssistCountTime)
                            {
                                h.Combat.NextBridgeAssistCountTime = now + 8.0f;
                                if (isBridge || isWaterDrop)
                                {
                                    BridgeCrossingsAssistedCount++;
                                    if (VisionConfig.DebugLogging.Value)
                                    {
                                        AiCore.LogDebug(
                                            "BridgeDiscipline",
                                            isWaterDrop
                                                ? $"{soldier.faction} soldier prevented ravine/water scatter drop-off (kept on bridge approach centerline)."
                                                : $"{soldier.faction} soldier kept on bridge/causeway centerline (cancelled 5-35m lateral squad scatter).");
                                    }
                                }
                                else if (VisionConfig.DebugLogging.Value)
                                {
                                    AiCore.LogDebug(
                                        "CliffScatterGuard",
                                        isSheerCliffUpJump
                                            ? $"{soldier.faction} soldier cancelled sheer-cliff/roof uphill squad scatter jump."
                                            : $"{soldier.faction} soldier cancelled steep ravine downhill squad scatter drop-off.");
                                }
                            }
                        }
                    }

                    // Cancel vanilla sideways squad scatter inside tunnels/bunkers/rooms when it pushes
                    // the destination vertically onto a roof/hill (>2.5m) or through a solid wall.
                    if (!onBridgeSpan && destUnderCeiling && AiCore.VecDistSq(in __result, in moveDest) > 1.0f)
                    {
                        bool verticalJump = AiCore.Abs(__result.y - moveDest.y) > 2.5f;
                        bool scatterBlockedByWall = false;
                        if (!verticalJump)
                        {
                            int envMaskScatter = AiCore.GetSolidEnvironmentMask();
                            Vector3 destLift = AiCore.Vec3(moveDest.x, moveDest.y + 0.90f, moveDest.z);
                            Vector3 resLift = AiCore.Vec3(__result.x, __result.y + 0.90f, __result.z);
                            scatterBlockedByWall =
                                Physics.Linecast(destLift, resLift, envMaskScatter, QueryTriggerInteraction.Ignore) ||
                                Physics.Linecast(resLift, destLift, envMaskScatter, QueryTriggerInteraction.Ignore);
                        }

                        if (CoverAndStancePolicy.ShouldCancelEnclosedSpacingScatter(destUnderCeiling, moveDest.y, __result.y, scatterBlockedByWall))
                        {
                            __result = moveDest;
                            enclosedScatterCancelled = true;
                        }
                    }

                    // Keep squad-follower formation slots away from known armed mines
                    if (!onBridgeSpan &&
                        AiCore.TryGetNearbyKnownMine(__result, 4.5f, false, out Vector3 minePos) &&
                        AiCore.VecDistSq(in moveDest, in minePos) > 4.5f * 4.5f)
                    {
                        Vector3 away = AiCore.Vec3(__result.x - minePos.x, 0f, __result.z - minePos.z);
                        float awaySq = AiCore.VecSqrMag(in away);
                        Vector3 awayDir = awaySq > 0.04f ? AiCore.VecScale(in away, 1f / MathF.Sqrt(awaySq)) : AiCore.VecRight;
                        Vector3 mineAvoid = AiCore.VecAddScaled(in minePos, in awayDir, 5.0f);
                        if (AiCore.TrySnapWalkableGroundProbe(myPos, mineAvoid, 6.0f, 14.0f, 0.58f, 2.2f, hasWater, scatterWaterY, out Vector3 snappedMineAvoid))
                        {
                            __result = snappedMineAvoid;
                        }
                        else
                        {
                            __result = moveDest;
                        }
                    }

                    // Keep squad-follower formation slots out of friendly human players' aiming lanes!
                    if (ffEnabled &&
                        AiCore.TryGetBlockingFriendlyPlayerAimLane(
                            h.Ptr,
                            AiCore.GetCachedFaction(h, now),
                            __result,
                            0.25f,
                            out AiCore.PlayerAimLane lane,
                            out float fwdDist,
                            out _,
                            out Vector3 clearStepDir))
                    {
                        Vector3 deflected = fwdDist <= 4.5f
                            ? AiCore.Vec3(
                                lane.FeetPos.x - lane.AimDirFlat.x * 1.75f + clearStepDir.x * 1.15f,
                                lane.FeetPos.y - lane.AimDirFlat.y * 1.75f + clearStepDir.y * 1.15f,
                                lane.FeetPos.z - lane.AimDirFlat.z * 1.75f + clearStepDir.z * 1.15f)
                            : AiCore.VecAddScaled(in __result, in clearStepDir, 2.15f);

                        if (!onBridgeSpan || AiCore.IsSafeBridgeDeckStep(myPos, deflected, out deflected))
                        {
                            __result = deflected;
                        }
                    }

                    // Keep squad-follower formation slots out of moving friendly vehicles' forward danger corridors!
                    if (vehRowEnabled &&
                        AiCore.TryGetBlockingFriendlyVehicleDangerCorridor(
                            __result,
                            AiCore.GetCachedFaction(h, now),
                            0.35f,
                            out AiCore.VehicleDangerCorridor vCorr,
                            out _,
                            out float vSignedLat,
                            out Vector3 vClearDir))
                    {
                        float pushDist = AiCore.Max(2.2f, (vCorr.HalfWidth + 2.55f) - AiCore.Abs(vSignedLat));
                        Vector3 deflectedVeh = AiCore.VecAddScaled(in __result, in vClearDir, pushDist);
                        if (!onBridgeSpan || AiCore.IsSafeBridgeDeckStep(myPos, deflectedVeh, out deflectedVeh))
                        {
                            __result = deflectedVeh;
                        }
                    }

                    // Outdoor Destination & Lane Reservation: prevent same-faction units (including neighboring boats)
                    // from collapsing onto an identical open-ground destination or single-file beach transit lane.
                    if (antiStackEnabled && !onBridgeSpan)
                    {
                        AiCore.CachedDestKind dk = AiCore.ResolveTargetDestination(h);
                        bool skipLaneShift =
                            dk == AiCore.CachedDestKind.CombatCover ||
                            dk == AiCore.CachedDestKind.VehicleRepair ||
                            dk == AiCore.CachedDestKind.MedicHeal ||
                            (dk == AiCore.CachedDestKind.Other && !ReferenceEquals(h.CachedDest, null) && h.CachedDest.IsVehicle()) ||
                            soldier.isBleeding ||
                            AiCore.IsCarryingBodyFast(soldier) ||
                            __instance.knifeCharge ||
                            botUnderCeiling ||
                            destUnderCeiling ||
                            enclosedScatterCancelled ||
                            AiCore.HasLowCeilingOverhead(__result, 8.5f);

                        if (!skipLaneShift)
                        {
                            Vector3 toRes = AiCore.Vec3(__result.x - myPos.x, 0f, __result.z - myPos.z);
                            float toResSq = AiCore.VecSqrMag(in toRes);
                            if (toResSq >= 3.0f * 3.0f)
                            {
                                string myFaction = AiCore.GetCachedFaction(h, now);
                                AiCore.EnsureWorldSnapshot();
                                int wCount = AiCore.WorldSoldierCount;

                                bool vanillaDidNotScatter = AiCore.VecDistSq(in __result, in moveDest) <= 1.0f;
                                bool checkTransitCrowd = toResSq > 28.0f * 28.0f && vanillaDidNotScatter;
                                bool destConflict = false;
                                bool crowdConflict = false;
                                float bestConflictSq = float.MaxValue;
                                Vector3 nearestConflictPos = __result;
                                long myPtrVal = h.Ptr.ToInt64();

                                for (int i = 0; i < wCount; i++)
                                {
                                    ref AiCore.SoldierSnapshot s = ref AiCore.WorldSoldiers[i];
                                    if (s.Ptr == IntPtr.Zero || s.Ptr == h.Ptr || s.IsOnVehicle || s.HasSurrendered)
                                        continue;
                                    if (!AiCore.AreSameSideFactions(myFaction, s.Faction))
                                        continue;

                                    AiCore.SoldierFastHandles otherH = s.Handles;
                                    if (ReferenceEquals(otherH, null))
                                        continue;

                                    if (now < otherH.Combat.ReservedPathDestUntil)
                                    {
                                        Vector3 oRes = otherH.Combat.ReservedPathDestPos;
                                        if (AiCore.Abs(oRes.y - __result.y) <= 2.5f)
                                        {
                                            float dx = oRes.x - __result.x;
                                            float dz = oRes.z - __result.z;
                                            float dSq = dx * dx + dz * dz;
                                            if (dSq <= 4.5f * 4.5f && (!destConflict || dSq < bestConflictSq))
                                            {
                                                destConflict = true;
                                                bestConflictSq = dSq;
                                                nearestConflictPos = oRes;
                                            }
                                        }
                                    }
                                    else if (myPtrVal > s.Ptr.ToInt64() &&
                                             !ReferenceEquals(otherH.Ai, null) &&
                                             AiCore.HasPathFast(otherH.Ai))
                                    {
                                        Vector3 oDest = AiCore.GetMoveDestinationFast(otherH.Ai);
                                        if (AiCore.Abs(oDest.y - __result.y) <= 2.5f)
                                        {
                                            float dx = oDest.x - __result.x;
                                            float dz = oDest.z - __result.z;
                                            float dSq = dx * dx + dz * dz;
                                            if (dSq <= 4.5f * 4.5f && (!destConflict || dSq < bestConflictSq))
                                            {
                                                destConflict = true;
                                                bestConflictSq = dSq;
                                                nearestConflictPos = oDest;
                                            }
                                        }
                                    }

                                    if (!destConflict &&
                                        checkTransitCrowd &&
                                        myPtrVal > s.Ptr.ToInt64() &&
                                        AiCore.Abs(s.Pos.y - myPos.y) <= 2.0f)
                                    {
                                        float cdx = s.Pos.x - myPos.x;
                                        float cdz = s.Pos.z - myPos.z;
                                        float cdSq = cdx * cdx + cdz * cdz;
                                        if (cdSq <= 5.0f * 5.0f && (!crowdConflict || cdSq < bestConflictSq))
                                        {
                                            crowdConflict = true;
                                            bestConflictSq = cdSq;
                                            nearestConflictPos = s.Pos;
                                        }
                                    }
                                }

                                bool isLongTransit = toResSq > 28.0f * 28.0f;
                                if ((destConflict || crowdConflict) &&
                                    (!isLongTransit || !AiCore.HasLowCeilingOverhead(myPos, 5.5f)))
                                {
                                    float toResLen = AiCore.Sqrt(toResSq);
                                    Vector3 fwd = AiCore.VecScale(in toRes, 1f / toResLen);
                                    Vector3 right = AiCore.Vec3(-fwd.z, 0f, fwd.x);
                                    Vector3 anchor = isLongTransit
                                        ? AiCore.VecAddScaled(in myPos, in fwd, AiCore.Clamp(toResLen * 0.22f, 12.0f, 22.0f))
                                        : __result;

                                    Vector3 conflictRef = destConflict ? anchor : myPos;
                                    float sideDot = (nearestConflictPos.x - conflictRef.x) * right.x + (nearestConflictPos.z - conflictRef.z) * right.z;
                                    int preferredSign = AiCore.Abs(sideDot) > 0.25f
                                        ? (sideDot >= 0f ? -1 : 1)
                                        : (((myPtrVal >> 4) & 1) == 0 ? 1 : -1);

                                    int envMask = AiCore.GetSolidEnvironmentMask();
                                    for (int attempt = 0; attempt < 6; attempt++)
                                    {
                                        float lat = CoverAndStancePolicy.ComputeLaneReservationLateralOffset(attempt, preferredSign, 4.5f);
                                        Vector3 cand = AiCore.VecAddScaled(in anchor, in right, lat);
                                        if (!Physics.Raycast(
                                                AiCore.Vec3(cand.x, cand.y + 6.0f, cand.z),
                                                AiCore.VecDown,
                                                out RaycastHit gHit,
                                                14.0f,
                                                envMask,
                                                QueryTriggerInteraction.Ignore))
                                        {
                                            continue;
                                        }

                                        Vector3 hitPt = gHit.m_Point;
                                        if (gHit.m_Normal.y < 0.60f ||
                                            AiCore.Abs(hitPt.y - anchor.y) > 2.6f ||
                                            (hasWater && hitPt.y <= scatterWaterY - 0.30f) ||
                                            AiCore.HasLowCeilingOverhead(hitPt, 8.5f) ||
                                            AiCore.IsOnBridgeOrNarrowCrossing(hitPt) ||
                                            AiCore.TryGetNearbyKnownMine(hitPt, 4.2f, false, out _))
                                        {
                                            continue;
                                        }

                                        bool candClaimed = false;
                                        for (int i = 0; i < wCount; i++)
                                        {
                                            ref AiCore.SoldierSnapshot cs = ref AiCore.WorldSoldiers[i];
                                            if (cs.Ptr == IntPtr.Zero || cs.Ptr == h.Ptr || cs.IsOnVehicle || cs.HasSurrendered)
                                                continue;
                                            if (!AiCore.AreSameSideFactions(myFaction, cs.Faction))
                                                continue;

                                            AiCore.SoldierFastHandles cOther = cs.Handles;
                                            if (!ReferenceEquals(cOther, null) && now < cOther.Combat.ReservedPathDestUntil)
                                            {
                                                float rdx = cOther.Combat.ReservedPathDestPos.x - hitPt.x;
                                                float rdz = cOther.Combat.ReservedPathDestPos.z - hitPt.z;
                                                if (rdx * rdx + rdz * rdz <= 4.0f * 4.0f)
                                                {
                                                    candClaimed = true;
                                                    break;
                                                }
                                            }
                                        }
                                        if (candClaimed)
                                            continue;

                                        __result = hitPt;
                                        LaneReservationsShiftedCount++;
                                        break;
                                    }
                                }

                                h.Combat.ReservedPathDestPos = __result;
                                h.Combat.ReservedPathDestUntil = now + 10.0f;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // =====================================================================
        // PATCH 4C: LandingCraft Disembark Diagonal Fan-Out
        // Prevents boatloads of AI from funnelling out the ramp in one column.
        // =====================================================================
        [ThreadStatic]
        private static bool _inLandingCraftGetOffVehicle;
        private static float _nextLandingCraftGlobalSweepTime;

        [HarmonyPatch(typeof(LandingCraft), nameof(LandingCraft.GetOffVehicle))]
        [CompatDomain(CompatYieldFlags.AntiStacking)]
        public static class LandingCraft_GetOffVehicle_Patch
        {
            public static void Prefix(LandingCraft __instance, Soldier __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        ReferenceEquals(__instance, null) ||
                        ReferenceEquals(__0, null) ||
                        !AiCore.IsLocallyOwnedBot(__0))
                    {
                        return;
                    }

                    _inLandingCraftGetOffVehicle = true;
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__0);
                    if (!ReferenceEquals(h, null))
                    {
                        h.Combat.HasLandingDashActive = true;
                        h.Combat.LandingDashExemptUntil = AiCore.FastTime + 4.5f;
                    }
                }
                catch { }
            }

            public static void Finalizer()
            {
                _inLandingCraftGetOffVehicle = false;
            }

            public static void Postfix(LandingCraft __instance, Soldier __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        ReferenceEquals(__instance, null) ||
                        ReferenceEquals(__0, null) ||
                        !AiCore.IsLocallyOwnedBot(__0))
                    {
                        return;
                    }

                    SpawnAndEnterVehicleOnExitVehicle nextVehSpawner = __instance.ExitingAllPutsUnitsOnAnotherVehicle();
                    if (!ReferenceEquals(nextVehSpawner, null) &&
                        AiCore.IsUnityAlive(nextVehSpawner) &&
                        nextVehSpawner.enterVehicleImmediatly)
                    {
                        return;
                    }

                    SoldierAI ai = __0.aiController;
                    Transform soldierTr = __0.transform;
                    Transform craftTr = __instance.transform;
                    if (ReferenceEquals(ai, null) || !AiCore.IsUnityAlive(soldierTr) || !AiCore.IsUnityAlive(craftTr))
                        return;

                    float now = AiCore.FastTime;
                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__instance);
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__0);

                    Vector3 craftPos = AiCore.FastGetPosition(craftTr);
                    Vector3 worldRunOut = craftTr.TransformPoint(__instance.runOutsidePosition);
                    if (!ReferenceEquals(h, null))
                    {
                        h.Combat.ReservedPathDestPos = worldRunOut;
                        h.Combat.ReservedPathDestUntil = now + 6.0f;
                        h.Combat.HasLandingDashActive = true;
                        h.Combat.LandingDashExemptUntil = now + 4.5f;
                    }

                    if (!ModCompat.IsEnabled(VisionConfig.EnableAntiStacking, CompatYieldFlags.AntiStacking))
                        return;

                    int exitIdx = 0;
                    if (!ReferenceEquals(vh, null))
                    {
                        if (now - vh.LastLandingCraftExitTime > 12.0f)
                            vh.LandingCraftExitCounter = 0;
                        exitIdx = vh.LandingCraftExitCounter++;
                        vh.LastLandingCraftExitTime = now;
                    }

                    Vector3 toRunOut = AiCore.Vec3(worldRunOut.x - craftPos.x, 0f, worldRunOut.z - craftPos.z);
                    float toRunSq = AiCore.VecSqrMag(in toRunOut);
                    Vector3 rampFwd;
                    if (toRunSq > 0.04f)
                    {
                        rampFwd = AiCore.VecScale(in toRunOut, 1f / AiCore.Sqrt(toRunSq));
                    }
                    else
                    {
                        Vector3 cf = craftTr.forward;
                        Vector3 cfFlat = AiCore.Vec3(cf.x, 0f, cf.z);
                        float cfSq = AiCore.VecSqrMag(in cfFlat);
                        rampFwd = cfSq > 0.04f ? AiCore.VecScale(in cfFlat, 1f / AiCore.Sqrt(cfSq)) : AiCore.Vec3(0f, 0f, 1f);
                    }
                    Vector3 rampRight = AiCore.Vec3(-rampFwd.z, 0f, rampFwd.x);

                    CoverAndStancePolicy.ComputeLandingCraftFanOutSlot(exitIdx, out float fwdExtra, out float latOffset);
                    Vector3 myPos = AiCore.FastGetPosition(soldierTr);
                    bool insideOrOnHull = (__instance.exitPosition == LandingCraft.ExitPosition.SeatPosition) ||
                                          AiCore.IsFootBotStandingOnVehicleHull(myPos) ||
                                          AiCore.VecDistSq(in myPos, in craftPos) <= 5.5f * 5.5f;
                    bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
                    int envMask = AiCore.GetSolidEnvironmentMask();
                    int obsMask = AiCore.GetMovementObstacleMask();
                    Vector3 rayOriginLow = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 0.45f);
                    Vector3 rayOrigin = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 0.90f);

                    for (int t = 0; t < 3; t++)
                    {
                        float f = t == 2 ? fwdExtra * 0.85f : fwdExtra;
                        float l = t == 0 ? latOffset : (t == 1 ? -latOffset : latOffset * 0.45f);
                        if (insideOrOnHull)
                            l = Mathf.Clamp(l, -1.35f, 1.35f);
                        Vector3 cand = AiCore.Vec3(
                            myPos.x + rampFwd.x * f + rampRight.x * l,
                            myPos.y,
                            myPos.z + rampFwd.z * f + rampRight.z * l);

                        if (!Physics.Raycast(
                                AiCore.Vec3(cand.x, cand.y + 8.0f, cand.z),
                                AiCore.VecDown,
                                out RaycastHit hit,
                                18.0f,
                                envMask,
                                QueryTriggerInteraction.Ignore))
                        {
                            continue;
                        }

                        Vector3 hitPt = hit.m_Point;
                        Vector3 deltaFlat = AiCore.Vec3(hitPt.x - myPos.x, 0f, hitPt.z - myPos.z);
                        float distSq = AiCore.VecSqrMag(in deltaFlat);
                        if (!CoverAndStancePolicy.EvaluateLandingCraftFanOutCandidate(
                                myPos.y,
                                hitPt.y,
                                hit.m_Normal.y,
                                hasWater,
                                waterY,
                                distSq,
                                insideOrOnHull))
                        {
                            continue;
                        }

                        float distFlat = AiCore.Sqrt(distSq);
                        Vector3 dirFlat = AiCore.VecScale(in deltaFlat, 1f / distFlat);
                        float clearDist = AiCore.Max(0.5f, distFlat - 0.4f);
                        if (Physics.Raycast(rayOriginLow, dirFlat, clearDist, obsMask, QueryTriggerInteraction.Ignore) ||
                            Physics.Raycast(rayOrigin, dirFlat, clearDist, obsMask, QueryTriggerInteraction.Ignore))
                        {
                            continue;
                        }

                        float dashJitter = (AiCore.GetDeterministicHash(__0.Pointer, 211) & 63) / 63f;
                        float dashDur = CoverAndStancePolicy.ComputeLandingCraftDashDurationSeconds(distFlat, dashJitter);
                        if (!ReferenceEquals(h, null))
                        {
                            h.Combat.ReservedPathDestPos = hitPt;
                            h.Combat.ReservedPathDestUntil = now + 8.0f;
                            h.Combat.HasLandingDashActive = true;
                            h.Combat.LandingDashExemptUntil = now + dashDur + 0.5f;
                        }
                        ai.MoveDirectlyToward(hitPt, dashDur);
                        LandingFanOutsCount++;
                        if (VisionConfig.DebugLogging.Value && LandingFanOutsCount <= 12)
                        {
                            AiCore.LogDebug(
                                "LandingFanOut",
                                $"{__0.faction} slot #{exitIdx} fanned out from landing craft (fwd={f:F1}m, lat={l:+0.0;-0.0}m).");
                        }
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("LandingFanOut", ex);
                }
            }
        }

        private static bool TryResolveStrandedLandingCraftExitDest(
            LandingCraft craft,
            Transform craftTr,
            Vector3 craftPos,
            bool hasWater,
            float waterY,
            int envMask,
            out Vector3 exitDest)
        {
            Vector3 worldRunOut = craftTr.TransformPoint(craft.runOutsidePosition);
            exitDest = ResourcesManager.SetOnGround(worldRunOut, 4.0f);
            if (!hasWater || exitDest.y >= waterY - 0.65f)
                return true;

            Vector3 toRunOut = AiCore.Vec3(worldRunOut.x - craftPos.x, 0f, worldRunOut.z - craftPos.z);
            float toRunSq = AiCore.VecSqrMag(in toRunOut);
            Vector3 rampFwd;
            if (toRunSq > 0.04f)
            {
                rampFwd = AiCore.VecScale(in toRunOut, 1f / AiCore.Sqrt(toRunSq));
            }
            else
            {
                Vector3 cf = craftTr.forward;
                Vector3 cfFlat = AiCore.Vec3(cf.x, 0f, cf.z);
                float cfSq = AiCore.VecSqrMag(in cfFlat);
                rampFwd = cfSq > 0.04f ? AiCore.VecScale(in cfFlat, 1f / AiCore.Sqrt(cfSq)) : AiCore.Vec3(0f, 0f, 1f);
            }
            Vector3 craftRight = craftTr.right;
            Vector3 rightFlat = AiCore.Vec3(craftRight.x, 0f, craftRight.z);
            float rSq = AiCore.VecSqrMag(in rightFlat);
            rightFlat = rSq > 0.04f ? AiCore.VecScale(in rightFlat, 1f / AiCore.Sqrt(rSq)) : AiCore.Vec3(-rampFwd.z, 0f, rampFwd.x);

            bool foundBest = false;
            float bestY = exitDest.y;
            for (int c = 0; c < 3; c++)
            {
                Vector3 probe = c == 0
                    ? AiCore.Vec3(craftPos.x + rampFwd.x * 11.0f, craftPos.y, craftPos.z + rampFwd.z * 11.0f)
                    : (c == 1
                        ? AiCore.Vec3(craftPos.x + rightFlat.x * 7.5f, craftPos.y, craftPos.z + rightFlat.z * 7.5f)
                        : AiCore.Vec3(craftPos.x - rightFlat.x * 7.5f, craftPos.y, craftPos.z - rightFlat.z * 7.5f));

                if (!Physics.Raycast(
                        AiCore.Vec3(probe.x, probe.y + 8.0f, probe.z),
                        AiCore.VecDown,
                        out RaycastHit hit,
                        18.0f,
                        envMask,
                        QueryTriggerInteraction.Ignore))
                {
                    continue;
                }
                if (hit.m_Normal.y < 0.55f || AiCore.IsVehicleCollider(hit.collider))
                    continue;
                if (!foundBest || hit.m_Point.y > bestY)
                {
                    foundBest = true;
                    bestY = hit.m_Point.y;
                    exitDest = hit.m_Point;
                }
            }
            return true;
        }

        internal static void SweepStrandedLandingCraftOccupants(float now)
        {
            if (now < _nextLandingCraftGlobalSweepTime && _nextLandingCraftGlobalSweepTime - now <= 10.0f)
                return;
            _nextLandingCraftGlobalSweepTime = now + 2.5f;

            var allVehicles = Vehicle.allVehicles;
            if (allVehicles == null)
                return;

            int vCount = allVehicles.Count;
            if (vCount <= 0)
                return;

            bool worldSnapshotEnsured = false;
            bool hasWaterChecked = false;
            bool hasWater = false;
            float waterY = -9999f;
            int envMask = 0;

            for (int i = 0; i < vCount; i++)
            {
                Vehicle v = allVehicles[i];
                if (!AiCore.IsUnityAlive(v) || !AiCore.IsLandingCraftPtr(v.Pointer))
                    continue;

                LandingCraft craft = v.TryCast<LandingCraft>();
                if (ReferenceEquals(craft, null))
                    continue;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(craft);
                if (ReferenceEquals(vh, null))
                    continue;

                if (craft.phase != AutoTransportPhase.waitingDisload)
                {
                    vh.LandingCraftDisloadSince = 0f;
                    continue;
                }

                if (vh.LandingCraftDisloadSince <= 0f)
                {
                    vh.LandingCraftDisloadSince = now;
                    continue;
                }

                float elapsed = now - vh.LandingCraftDisloadSince;
                if (elapsed < 5.0f || now < vh.NextLandingCraftSweepTime)
                    continue;
                vh.NextLandingCraftSweepTime = now + 2.5f;

                // A. Re-eject any locally-owned AI bots still seated on an arrived LandingCraft.
                var seats = craft.seats;
                if (seats != null)
                {
                    int seatCount = seats.Length;
                    for (int si = 0; si < seatCount; si++)
                    {
                        Seats seat = seats[si];
                        if (ReferenceEquals(seat, null) || !seat.hasUnitSet)
                            continue;
                        Soldier occ = seat.unitSet;
                        if (!AiCore.IsUnityAlive(occ) || !occ.IsAlive || !AiCore.IsLocallyOwnedBot(occ))
                            continue;

                        if (CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(true, elapsed, true, false, 0f, false))
                        {
                            occ.dontLeaveVehicle = false;
                            occ.CoverPosition(null);
                            try { craft.GetOffVehicle(occ); } catch { }
                            if (VisionConfig.DebugLogging.Value)
                                AiCore.LogDebug("LandingSweep", $"Re-ejected seated bot from arrived '{craft.name}' (elapsed={elapsed:F1}s).");
                        }
                    }
                }

                // B. Recover unmounted locally-owned AI bots still standing on/inside the craft hull.
                Transform craftTr = AiCore.IsUnityAlive(vh.Tr) ? vh.Tr : craft.transform;
                if (!AiCore.IsUnityAlive(craftTr))
                    continue;
                Vector3 craftPos = AiCore.FastGetPosition(craftTr);

                if (!worldSnapshotEnsured)
                {
                    AiCore.EnsureWorldSnapshot();
                    worldSnapshotEnsured = true;
                }
                if (!hasWaterChecked)
                {
                    hasWater = AiCore.TryGetActiveWaterLevel(out waterY);
                    envMask = AiCore.GetSolidEnvironmentMask();
                    hasWaterChecked = true;
                }

                var worldSoldiers = AiCore.WorldSoldiers;
                int solCount = AiCore.WorldSoldierCount;
                for (int ui = 0; ui < solCount; ui++)
                {
                    ref AiCore.SoldierSnapshot uSnap = ref worldSoldiers[ui];
                    Soldier u = uSnap.Ref;
                    if (!AiCore.IsUnityAlive(u) ||
                        uSnap.IsInjured ||
                        !u.IsAlive ||
                        u.IsOnVehicle() ||
                        AiCore.IsSoldierInVehicleOrTransition(u) ||
                        !AiCore.IsLocallyOwnedBot(u))
                    {
                        continue;
                    }

                    Transform uTr = u.transform;
                    if (!AiCore.IsUnityAlive(uTr))
                        continue;
                    Vector3 botPos = AiCore.FastGetPosition(uTr);
                    float dx = botPos.x - craftPos.x;
                    float dz = botPos.z - craftPos.z;
                    float flatSq = dx * dx + dz * dz;
                    if (flatSq > 8.5f * 8.5f)
                        continue;

                    float flatDist = AiCore.Sqrt(flatSq);
                    bool onHull = AiCore.IsFootBotStandingOnVehicleHull(botPos) ||
                                  (flatDist <= 4.5f && botPos.y >= craftPos.y + 0.15f);
                    if (!onHull)
                        continue;

                    SoldierAI ai = u.aiController;
                    AiCore.SoldierFastHandles bh = AiCore.GetOrCreateSoldierHandles(u);
                    if (ReferenceEquals(ai, null) || ReferenceEquals(bh, null))
                        continue;

                    bool alreadyDashing = ai.moveDirectlyToward_end > now && bh.Combat.HasLandingDashActive;
                    if (!CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(true, elapsed, false, true, flatDist, alreadyDashing))
                        continue;

                    if (!TryResolveStrandedLandingCraftExitDest(craft, craftTr, craftPos, hasWater, waterY, envMask, out Vector3 exitDest))
                        continue;

                    SetBotPose(ai, u, SoldierPose.Idle, forceImmediate: true, priority: SoldierStancePriority.MovementOverrideOrVault);
                    if (AiCore.GetRawTargetDestinationPtr(u) == craft.Pointer)
                        u.CoverPosition(null);

                    bh.Combat.HasLandingDashActive = true;
                    bh.Combat.LandingDashExemptUntil = now + 4.5f;
                    bh.Combat.ReservedPathDestPos = exitDest;
                    bh.Combat.ReservedPathDestUntil = now + 6.0f;
                    ai.MoveDirectlyToward(exitDest, 3.8f);
                    if (VisionConfig.DebugLogging.Value)
                        AiCore.LogDebug("LandingSweep", $"Recovered stranded bot off '{craft.name}' toward shore (dist={flatDist:F1}m, elapsed={elapsed:F1}s).");
                }
            }
        }

        // =====================================================================
        // Strategic Door & Window Shutter Discipline (Soldier.CheckAndOpenDoor)
        // =====================================================================
        private static bool IsAnySquadmateApproachingDoor(Squad squad, Soldier self, Vector3 doorPos)
        {
            if (ReferenceEquals(squad, null) || squad.Pointer == IntPtr.Zero || squad.units == null)
                return false;

            var units = squad.units;
            int count = units.Count;
            IntPtr selfPtr = self.Pointer;
            for (int i = 0; i < count; i++)
            {
                Soldier ally = units[i];
                if (!AiCore.IsUnityAlive(ally) || !AiCore.IsAliveFast(ally) || ally.Pointer == selfPtr)
                    continue;

                AiCore.SoldierFastHandles allyH = AiCore.GetOrCreateSoldierHandles(ally);
                Transform allyTr = allyH != null ? allyH.Tr : ally.transform;
                if (!AiCore.IsUnityAlive(allyTr))
                    continue;

                Vector3 allyPos = AiCore.FastGetPosition(allyTr);
                Vector3 toDoor = AiCore.Vec3(doorPos.x - allyPos.x, 0f, doorPos.z - allyPos.z);
                float dSq = AiCore.VecSqrMag(in toDoor);
                if (dSq <= 2.25f)
                    return true;

                SoldierAI allyAi = allyH != null ? allyH.Ai : ally.aiController;
                if (dSq <= 16.0f && AiCore.IsUnityAlive(allyAi) && allyAi.IsMoving())
                {
                    Vector3 allyDest = allyAi.MoveDestination;
                    Vector3 allyMove = AiCore.Vec3(allyDest.x - allyPos.x, 0f, allyDest.z - allyPos.z);
                    if (AiCore.VecSqrMag(in allyMove) > 0.04f && AiCore.VecDot(AiCore.VecNorm(in allyMove), AiCore.VecNorm(in toDoor)) > 0.25f)
                        return true;
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.CheckAndOpenDoor))]
        public static class Soldier_CheckAndOpenDoor_Patch
        {
            public static bool Prefix(Soldier __instance, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider> __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableStrategicDoorDiscipline.Value ||
                        !AiCore.IsUnityAlive(__instance) ||
                        __0 == null)
                    {
                        return true;
                    }

                    AiCore.SoldierFastHandles doorH = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (!AiCore.IsLocallyOwnedBot(doorH))
                        return true;

                    int len = __0.Length;
                    if (len == 0)
                        return false;

                    float now = AiCore.FastTime;
                    if (now < doorH.Combat.NextBotDoorCheckTime)
                        return false;

                    doorH.Combat.NextBotDoorCheckTime = now + 0.30f;
                    IntPtr botPtr = doorH.Ptr;

                    Transform botTransform = doorH.Tr;
                    if (!AiCore.IsUnityAlive(botTransform))
                        return false;

                    botTransform.GetPositionAndRotation(out Vector3 botPos, out Quaternion botRot);
                    Vector3 botFwd = AiCore.QuaternionForward(in botRot);
                    botFwd.y = 0f;
                    float botFwdSq = AiCore.VecSqrMag(in botFwd);
                    if (botFwdSq > 0.001f)
                        botFwd = AiCore.VecScale(in botFwd, 1f / MathF.Sqrt(botFwdSq));

                    IntPtr botRootPtr = AiCore.IsUnityAlive(doorH.RootTr) ? doorH.RootTr.Pointer : IntPtr.Zero;

                    SoldierAI ai = doorH.Ai;
                    bool hasAi = AiCore.IsUnityAlive(ai);
                    bool isMoving = hasAi && ai.IsMoving();
                    Vector3 moveDir = botFwd;
                    if (isMoving)
                    {
                        Vector3 dest = ai.MoveDestination;
                        Vector3 toDest = AiCore.Vec3(dest.x - botPos.x, 0f, dest.z - botPos.z);
                        float toDestSq = AiCore.VecSqrMag(in toDest);
                        if (toDestSq > 0.04f)
                            moveDir = AiCore.VecScale(in toDest, 1f / MathF.Sqrt(toDestSq));
                    }

                    float curSupp = AiCore.GetSuppressionFast(__instance);
                    // Never slam open doors shut just because a soldier is reloading; only close exposed doorways
                    // under heavy suppression (>= 58) or while bleeding out so indoor defenders keep their firing lane!
                    bool isDoorVulnerable = curSupp >= 58f || __instance.isBleeding;
                    // Never close window shutters just because a soldier is reloading or lightly suppressed;
                    // only close shutters under severe suppression (>= 78) or while bleeding out.
                    bool isShutterVulnerable = curSupp >= 78f || __instance.isBleeding;

                    Squad squad = __instance.joinedSquad;
                    Vector3 threatDir = GetEffectiveThreatDirection(__instance, squad, botPos, botFwd);
                    float threatSq = AiCore.VecSqrMag(in threatDir);

                    for (int i = 0; i < len; i++)
                    {
                        Collider col = __0[i];
                        if (!AiCore.IsUnityAlive(col))
                            continue;

                        IntPtr colPtr = col.Pointer;
                        if (!_colliderDoorCache.TryGetValue(colPtr, out CachedDoorInfo info))
                        {
                            InteragibleDoor resolvedDoor = null;
                            InteragibleDoorAdditionalInteractor addInt = col.GetComponent<InteragibleDoorAdditionalInteractor>();
                            if (AiCore.IsUnityAlive(addInt) && AiCore.IsUnityAlive(addInt.connectedDoor))
                            {
                                resolvedDoor = addInt.connectedDoor;
                            }
                            else
                            {
                                resolvedDoor = col.GetComponent<InteragibleDoor>();
                            }

                            IntPtr rPtr = IntPtr.Zero;
                            bool isShutter = false;
                            if (AiCore.IsUnityAlive(resolvedDoor) && AiCore.IsUnityAlive(resolvedDoor.transform))
                            {
                                Transform dRoot = resolvedDoor.transform.root;
                                if (AiCore.IsUnityAlive(dRoot))
                                    rPtr = dRoot.Pointer;

                                Bounds b = col.bounds;
                                isShutter = b.size.y > 0.05f && b.size.y < 1.42f;
                                if (!isShutter)
                                {
                                    string dName = resolvedDoor.name;
                                    string cName = col.name;
                                    if ((!string.IsNullOrEmpty(dName) &&
                                         (dName.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          dName.IndexOf("shutter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          dName.IndexOf("finestra", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                                        (!string.IsNullOrEmpty(cName) &&
                                         (cName.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          cName.IndexOf("shutter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          cName.IndexOf("finestra", StringComparison.OrdinalIgnoreCase) >= 0)))
                                    {
                                        isShutter = true;
                                    }
                                }
                            }

                            info = new CachedDoorInfo
                            {
                                Door = resolvedDoor,
                                RootPtr = rPtr,
                                IsWindowShutter = isShutter
                            };
                            _colliderDoorCache[colPtr] = info;
                        }

                        InteragibleDoor door = info.Door;
                        if (!AiCore.IsUnityAlive(door) || !door.interactable)
                            continue;

                        if (info.RootPtr != IntPtr.Zero && info.RootPtr == botRootPtr)
                            continue;

                        Transform doorTr = door.transform;
                        if (!AiCore.IsUnityAlive(doorTr))
                            continue;

                        Vector3 doorPos = AiCore.FastGetPosition(doorTr);
                        Vector3 toDoor = AiCore.Vec3(doorPos.x - botPos.x, 0f, doorPos.z - botPos.z);
                        float distSq = AiCore.VecSqrMag(in toDoor);
                        Vector3 toDoorDir = distSq > 0.001f ? AiCore.VecScale(in toDoor, 1f / AiCore.Sqrt(distSq)) : botFwd;

                        IntPtr doorPtr = door.Pointer;
                        bool onCooldown = _nextDoorToggleTime.TryGetValue(doorPtr, out float nextToggle) && now < nextToggle;

                        if (!door.isOpen)
                        {
                            bool elevatedWindow = col.bounds.min.y > botPos.y + 0.50f;
                            if (info.IsWindowShutter || elevatedWindow)
                            {
                                if (!isMoving &&
                                    !onCooldown &&
                                    !isShutterVulnerable &&
                                    distSq <= 3.24f &&
                                    (AiCore.VecDot(in botFwd, in toDoorDir) > 0.35f ||
                                     (threatSq > 0.01f && AiCore.VecDot(in toDoorDir, in threatDir) > 0.35f)))
                                {
                                    if (AiCore.TryConsumeBotRpcBudget(0.25f, AiCore.BotRpcPriority.Low))
                                    {
                                        door.SetDoor(true);
                                        _nextDoorToggleTime[doorPtr] = now + 3.5f;
                                        InvalidateWatchWindowCache(botPtr);
                                    }
                                    else
                                    {
                                        _nextDoorToggleTime[doorPtr] = now + 1.5f;
                                    }
                                }
                            }
                            else
                            {
                                bool walkingThrough = isMoving && ((distSq <= 2.25f && AiCore.VecDot(in moveDir, in toDoorDir) > -0.15f) || AiCore.VecDot(in moveDir, in toDoorDir) > 0.20f);
                                bool facingClose = distSq <= 1.96f && AiCore.VecDot(in botFwd, in toDoorDir) > 0.35f;
                                bool openDoor = walkingThrough || facingClose;
                                if (!openDoor &&
                                    !isMoving &&
                                    !onCooldown &&
                                    !isDoorVulnerable &&
                                    distSq <= 6.25f &&
                                    threatSq > 0.01f &&
                                    AiCore.VecDot(in toDoorDir, in threatDir) > 0.45f &&
                                    AiCore.VecDot(in botFwd, in toDoorDir) > 0.35f)
                                {
                                    if (AiCore.TryConsumeBotRpcBudget(0.25f, AiCore.BotRpcPriority.Low))
                                        openDoor = true;
                                    else
                                        _nextDoorToggleTime[doorPtr] = now + 1.5f;
                                }
                                if (openDoor)
                                {
                                    door.SetDoor(true);
                                    _nextDoorToggleTime[doorPtr] = now + 3.5f;
                                }
                            }
                        }
                        else if (!onCooldown)
                        {
                            bool shouldClose = false;

                            if (info.IsWindowShutter)
                            {
                                if (!isMoving &&
                                    isShutterVulnerable &&
                                    distSq <= 5.76f &&
                                    (threatSq < 0.01f || AiCore.VecDot(in toDoorDir, in threatDir) > 0.15f))
                                {
                                    shouldClose = true;
                                }
                            }
                            else
                            {
                                bool passedThroughDoor = isMoving &&
                                                         distSq >= 1.44f &&
                                                         distSq <= 7.84f &&
                                                         AiCore.VecDot(in moveDir, in toDoorDir) < -0.35f;

                                bool exposedIndoorDoor = !isMoving &&
                                                         isDoorVulnerable &&
                                                         distSq <= 6.25f &&
                                                         threatSq > 0.01f &&
                                                         AiCore.VecDot(in toDoorDir, in threatDir) > 0.30f;

                                if ((passedThroughDoor || exposedIndoorDoor) &&
                                    !IsAnySquadmateApproachingDoor(squad, __instance, doorPos))
                                {
                                    shouldClose = true;
                                }
                            }

                            if (shouldClose)
                            {
                                if (AiCore.TryConsumeBotRpcBudget(0.35f, AiCore.BotRpcPriority.Low))
                                {
                                    door.SetDoor(false);
                                    _nextDoorToggleTime[doorPtr] = now + (info.IsWindowShutter ? 4.0f : 10.0f);
                                    if (info.IsWindowShutter)
                                    {
                                        InvalidateWatchWindowCache(botPtr);
                                    }
                                    DoorsStrategicallyClosedCount++;
                                    if (VisionConfig.DebugLogging.Value)
                                    {
                                        string kind = info.IsWindowShutter ? "window shutter" : "door";
                                        AiCore.LogDebug("DoorDiscipline", $"{__instance.faction} soldier strategically closed {kind} for cover/concealment.");
                                    }
                                }
                                else
                                {
                                    _nextDoorToggleTime[doorPtr] = now + 1.5f;
                                }
                            }
                        }
                    }

                    return false;
                }
                catch
                {
                    return true;
                }
            }
        }

        // =====================================================================
        // Player Hot-Swap Clean Trigger & GOAP State Reset (Soldier.OnSetPlayer)
        // Vanilla Soldier.OnSetPlayer (0x180758890) destroys soldier.aiController
        // without calling SetGunTriggerPressed(false)! Ensure trigger & bot locks
        // are cleanly released whenever the player takes control of an AI unit.
        // =====================================================================
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.OnSetPlayer))]
        public static class Soldier_OnSetPlayer_Patch
        {
            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    __instance.SetGunTriggerPressed(false);
                    IntPtr ptr = __instance.Pointer;
                    if (AiCore.TryGetSoldierHandles(ptr, out AiCore.SoldierFastHandles sh))
                    {
                        sh.Vision.IsTurningToWatchSector = false;
                        sh.Combat.FireAndMovement = default;
                        sh.Stance.LocalCoverProtectedUntil = 0f;
                        sh.Combat.FFBlockedUntil = 0f;
                        sh.Combat.FFBlockedSince = 0f;
                        sh.Combat.PlayerFireLaneHoldUntil = 0f;
                        sh.Combat.PlayerFireLaneHoldStartedAt = 0f;
                        sh.Combat.PlayerFireLaneHoldCooldownUntil = 0f;
                        sh.Stance.WallBlockedUntil = 0f;
                        sh.Vision.UnderFireTurnWakeStamp = 0f;
                        sh.Vision.LastPostTurnUnderFireWakeTime = 0f;
                        sh.Combat.PendingSmokeAimUntil = 0f;
                        sh.Combat.PendingSmokePrefabPtr = IntPtr.Zero;
                        sh.Combat.PendingLethalAimUntil = 0f;
                        sh.Combat.PendingLethalPrefabPtr = IntPtr.Zero;
                        sh.Goap.Plan = default;
                        sh.Goap.Scavenge = default;
                        sh.MoveOverride = default;
                    }

                    if (__instance.IsOnVehicle())
                    {
                        Vehicle veh = __instance.GetCurrentVehicle();
                        if (veh != null && veh.IsAirVehicle())
                        {
                            VehiclePlane vp = veh.TryCast<VehiclePlane>();
                            if (vp != null)
                            {
                                BeginPlaneHotStartWindow(vp, allowAiPilot: false, forceRecheck: true);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static bool HasClearVaultArcAndLanding(
            Vector3 myPos,
            Vector3 vaultPos,
            int vaultMask,
            float crestHeight,
            out string rejectReason,
            float maxDropDeltaY = 1.68f)
        {
            rejectReason = string.Empty;
            int solidMask = AiCore.GetSolidEnvironmentMask();
            int blockMask = vaultMask | solidMask;

            // Never trust vanilla's pre-filled (myPos + fwd * 1.12m) if there is no solid walkable landing surface beneath it.
            float downDist = maxDropDeltaY > 2.0f ? (1.15f + maxDropDeltaY + 0.35f) : 3.0f;
            if (!Physics.Raycast(AiCore.VecAddScaled(in vaultPos, in AiCore.VecUp, 1.15f), AiCore.VecDown, out RaycastHit landFloorHit, downDist, solidMask, QueryTriggerInteraction.Ignore) ||
                landFloorHit.normal.y < 0.55f ||
                (landFloorHit.point.y - myPos.y) > 1.68f ||
                (myPos.y - landFloorHit.point.y) > maxDropDeltaY)
            {
                rejectReason = "no_landing_floor";
                return false;
            }
            if (AiCore.IsVehicleCollider(landFloorHit.collider))
            {
                rejectReason = "vehicle_hull";
                return false;
            }
            if (AiCore.TryGetActiveWaterLevel(out float arcWaterY) && landFloorHit.point.y <= arcWaterY + 0.15f)
            {
                rejectReason = "no_landing_floor";
                return false;
            }

            Vector3 landPt = landFloorHit.point;
            Vector3 horizDelta = AiCore.Vec3(landPt.x - myPos.x, 0f, landPt.z - myPos.z);
            float horizDist = AiCore.VecMag(in horizDelta);
            if (horizDist < 0.20f)
            {
                rejectReason = "bad_landing_dist";
                return false;
            }

            Vector3 horizDir = AiCore.VecScale(in horizDelta, 1f / horizDist);
            float baseHeight = AiCore.Clamp(crestHeight, 0.55f, 1.55f);
            float arcLowY = AiCore.Max(myPos.y, landPt.y) + baseHeight + 0.24f;
            float arcHighY = arcLowY + 0.28f;

            if (Physics.SphereCast(AiCore.Vec3(myPos.x, arcLowY, myPos.z), 0.19f, horizDir, out RaycastHit lowArcHit, horizDist, blockMask, QueryTriggerInteraction.Ignore) &&
                AiCore.Abs(lowArcHit.normal.y) < 0.72f)
            {
                rejectReason = "blocked_behind_wall";
                return false;
            }

            if (Physics.SphereCast(AiCore.Vec3(myPos.x, arcHighY, myPos.z), 0.19f, horizDir, out RaycastHit highArcHit, horizDist, blockMask, QueryTriggerInteraction.Ignore) &&
                AiCore.Abs(highArcHit.normal.y) < 0.72f)
            {
                rejectReason = "blocked_behind_wall";
                return false;
            }

            float dropDist = arcLowY - (landPt.y + 0.34f);
            if (dropDist > 0.10f &&
                Physics.SphereCast(AiCore.Vec3(landPt.x, arcLowY, landPt.z), 0.18f, AiCore.VecDown, out RaycastHit dropHit, dropDist, blockMask, QueryTriggerInteraction.Ignore) &&
                AiCore.Abs(dropHit.normal.y) < 0.72f)
            {
                rejectReason = "landing_occupied";
                return false;
            }

            if (Physics.CheckCapsule(AiCore.VecAddScaled(in landPt, in AiCore.VecUp, 0.34f), AiCore.VecAddScaled(in landPt, in AiCore.VecUp, 1.48f), 0.19f, blockMask, QueryTriggerInteraction.Ignore))
            {
                rejectReason = "landing_occupied";
                return false;
            }

            return true;
        }

        private static bool GuardDirectMoveSegment(SoldierAI ai, ref Vector3 targetPos)
        {
            if (!VisionConfig.EnableMod.Value || ReferenceEquals(ai, null) || ai.Pointer == IntPtr.Zero)
                return true;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(ai);
            if (!AiCore.IsLocallyOwnedBot(h) || h.Tr == null)
                return true;

            Soldier s = h.Ref;
            if (AiCore.IsSoldierInVehicleOrTransition(s) || s.FallingWithParachute())
                return true;

            float now = Time.time;
            if (CoverAndStancePolicy.ShouldBypassDirectMoveGuardForLandingDash(
                    _inLandingCraftGetOffVehicle,
                    h.Combat.HasLandingDashActive,
                    now,
                    h.Combat.LandingDashExemptUntil))
            {
                return true;
            }

            Vector3 myPos = h.Tr.position;
            if (AiCore.TryGetActiveWaterLevel(out float waterY) && myPos.y <= waterY + 0.10f)
                return true;

            bool onVehicleHull = AiCore.IsFootBotStandingOnVehicleHull(myPos);
            bool isVehicleEvade = h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now < h.MoveOverride.ExpireTime;
            bool isCliffStepOff = now < h.Goap.FootStuck.CliffStepOffUntil;
            bool isUnstickRecovery =
                (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.UnstickSidestep && now < h.MoveOverride.ExpireTime) ||
                isVehicleEvade ||
                now < h.Goap.FootStuck.UnstickOverrideUntil;
            bool isRoomOrTrenchTrapped = isUnstickRecovery &&
                                         h.Goap.FootStuck.RoomTrapSince > 0f &&
                                         (now - h.Goap.FootStuck.RoomTrapSince) >= 8.0f;
            bool isTrenchOrLedgeStepDown = targetPos.y < myPos.y - 0.65f;

            if (AiCore.TryValidateAndSnapDirectMicroStep(
                    myPos,
                    targetPos,
                    out Vector3 snappedPos,
                    out _,
                    (isUnstickRecovery || isCliffStepOff || onVehicleHull) ? 5.0f : (isTrenchOrLedgeStepDown ? 3.6f : 2.8f),
                    isRoomOrTrenchTrapped ? 1.35f : 0.75f,
                    isCliffStepOff ? 6.2f : (onVehicleHull ? 4.2f : (isUnstickRecovery ? 2.95f : 2.65f)),
                    ignoreVehicleObstacles: isVehicleEvade || onVehicleHull))
            {
                targetPos = snappedPos;
                return true;
            }
            if (ai.moveDirectlyToward_end > now)
            {
                ai.moveDirectlyToward_end = 0f;
                ai.Stop(true);
            }

            ai.MoveDestination = targetPos;
            if (now >= h.NextMoveDirectRedirectPathTime || (h.LastRedirectedMoveDest - targetPos).sqrMagnitude > 2.25f)
            {
                h.NextMoveDirectRedirectPathTime = now + 0.35f;
                h.LastRedirectedMoveDest = targetPos;
                AiCore.ResetBotPathLockout(ai);
                ai.UpdatePath();
            }

            return false;
        }

        /// <summary>
        /// Guards <see cref="SoldierAI.MoveDirectlyToward"/> for locally owned grounded dry foot bots:
        /// allows unobstructed, floor-snapped micro-steps (&lt;= 2.8m), and redirects longer, wall-blocked,
        /// or floor-slab-crossing direct moves into vanilla <c>CPathFinding</c> so neither vanilla panic steps
        /// nor micro-nudge callers march bots through solid walls or floor slabs with CharacterController disabled.
        /// </summary>
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.MoveDirectlyToward))]
        public static class SoldierAI_MoveDirectlyToward_Patch
        {
            public static bool Prefix(SoldierAI __instance, ref Vector3 __0)
            {
                try
                {
                    return GuardDirectMoveSegment(__instance, ref __0);
                }
                catch { }
                return true;
            }
        }

        /// <summary>
        /// Guards <see cref="SoldierAI.MoveDirectlyTowardNonPhysical"/> (<c>0x18055D130</c>) with the exact
        /// same surface-snapping and floor-slab penetration checks as <see cref="SoldierAI_MoveDirectlyToward_Patch"/>.
        /// </summary>
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.MoveDirectlyTowardNonPhysical))]
        public static class SoldierAI_MoveDirectlyTowardNonPhysical_Patch
        {
            public static bool Prefix(SoldierAI __instance, ref Vector3 __0)
            {
                try
                {
                    return GuardDirectMoveSegment(__instance, ref __0);
                }
                catch { }
                return true;
            }
        }

        private static readonly Vector3[] AntiClipProbeDirs =
        {
            new Vector3(1f, 0f, 0f),
            new Vector3(0.7071f, 0f, 0.7071f),
            new Vector3(0f, 0f, 1f),
            new Vector3(-0.7071f, 0f, 0.7071f),
            new Vector3(-1f, 0f, 0f),
            new Vector3(-0.7071f, 0f, -0.7071f),
            new Vector3(0f, 0f, -1f),
            new Vector3(0.7071f, 0f, -0.7071f)
        };

        private static bool TryAntiClipValidatedSidestep(
            SoldierAI ai,
            Vector3 myPos,
            float maxFlatDist,
            float maxStepDeltaY,
            float probeStepDist,
            float moveDuration,
            Vector3 awayBiasDir = default)
        {
            bool hasBias = awayBiasDir.sqrMagnitude > 0.01f;
            Vector3 biasNorm = hasBias ? new Vector3(awayBiasDir.x, 0f, awayBiasDir.z).normalized : Vector3.zero;
            bool hasBest = false;
            float bestScore = float.MinValue;
            Vector3 bestStep = Vector3.zero;

            for (int i = 0; i < AntiClipProbeDirs.Length; i++)
            {
                Vector3 d = AntiClipProbeDirs[i];
                if (AiCore.TryValidateAndSnapDirectMicroStep(
                        myPos,
                        AiCore.VecAddScaled(in myPos, in d, probeStepDist),
                        out Vector3 safeStep,
                        out _,
                        maxFlatDist: maxFlatDist,
                        maxStepDeltaY: maxStepDeltaY))
                {
                    if (!hasBias)
                    {
                        ai.MoveDirectlyToward(safeStep, moveDuration);
                        return true;
                    }

                    float dot = d.x * biasNorm.x + d.z * biasNorm.z;
                    float score = Logic.AntiClipPolicy.ScoreAntiClipProbeDirection(dot, probeStepDist);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestStep = safeStep;
                        hasBest = true;
                    }
                }
            }

            if (hasBest)
            {
                ai.MoveDirectlyToward(bestStep, moveDuration);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Intercepts vanilla <see cref="SoldierAI.MakeSureAiIsNotClippedInsideCollider"/>'s blind 6-second
        /// random-direction <c>10m</c> <c>d.A(myPos, groundPt)</c> panic branch (<c>0x18055C322</c>) AND its
        /// unanimated <c>TeleportTo(bounds.center)</c> wall/barrier snap (<c>0x18055C018</c>):
        /// clears corrupted synthetic 3D paths, rejects vertical/lateral barrier pops same-frame, and uses
        /// validated surface-snapped micro-sidesteps or <c>UpdatePath()</c>.
        /// </summary>
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.MakeSureAiIsNotClippedInsideCollider))]
        public static class SoldierAI_MakeSureAiIsNotClippedInsideCollider_Patch
        {
            public struct AntiClipSnapshot
            {
                public float PrevMoveDirectEnd;
                public Vector3 PrevMoveDest;
                public AiDestination PrevTargetDest;
                public Vector3 PrevPos;
                public bool HasPrevPos;
            }

            public static void Prefix(SoldierAI __instance, out AntiClipSnapshot __state)
            {
                __state = default;
                try
                {
                    if (ReferenceEquals(__instance, null) || __instance.Pointer == IntPtr.Zero)
                        return;

                    __state.PrevMoveDirectEnd = __instance.moveDirectlyToward_end;
                    __state.PrevMoveDest = __instance.MoveDestination;
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (h != null && h.Ref != null && h.Ptr != IntPtr.Zero)
                    {
                        if (AiCore.ResolveTargetDestination(h) != AiCore.CachedDestKind.None)
                            __state.PrevTargetDest = h.CachedDest;

                        if (AiCore.IsLocallyOwnedBot(h) &&
                            AiCore.IsUnityAlive(h.Tr) &&
                            !AiCore.IsSoldierInVehicleOrTransition(h.Ref) &&
                            !h.Ref.FallingWithParachute())
                        {
                            __state.PrevPos = h.Tr.position;
                            __state.HasPrevPos = true;
                        }
                    }
                }
                catch { }
            }

            public static void Postfix(SoldierAI __instance, AntiClipSnapshot __state)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null) || __instance.Pointer == IntPtr.Zero)
                        return;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h) || !AiCore.IsUnityAlive(h.Tr))
                        return;

                    Soldier s = h.Ref;
                    if (AiCore.IsSoldierInVehicleOrTransition(s) || s.FallingWithParachute())
                        return;

                    // Detect vanilla's +6.0s blind IsInsideCollider escape without disrupting shorter normal steps.
                    if (__instance.moveDirectlyToward_end > __state.PrevMoveDirectEnd + 4.5f)
                    {
                        Vector3 myPos = h.Tr.position;
                        if (AiCore.TryGetActiveWaterLevel(out float waterY) && myPos.y <= waterY + 0.10f)
                            return;

                        // CRITICAL: Immediately wipe vanilla's d.A(myPos, random10mGround) synthetic path AND +6s timers
                        // BEFORE UpdateMoveDirection can translate the bot diagonally through an upper floor / foundation!
                        __instance.moveDirectlyToward_end = 0f;
                        __instance.pathRefreshTime = 0f;
                        __instance.Stop(true);

                        // Restore the bot's real combat/objective destination that vanilla overwrote at 0x18055C2EA..0x18055C2F9.
                        if (!ReferenceEquals(__state.PrevTargetDest, null) && __state.PrevTargetDest.Pointer != IntPtr.Zero)
                            s.CoverPosition(__state.PrevTargetDest);
                        if (__state.PrevMoveDest.sqrMagnitude > 0.01f)
                            __instance.MoveDestination = __state.PrevMoveDest;

                        float nowClip = AiCore.FastTime;
                        if (Logic.AntiClipPolicy.ShouldAllowAntiClipRecovery(nowClip, h.LastAntiClipRecoveryTime, s.IsOnCover()))
                        {
                            h.LastAntiClipRecoveryTime = nowClip;
                            Vector3 biasDir = h.Tr.forward;
                            if (TryAntiClipValidatedSidestep(__instance, myPos, 1.8f, 0.55f, 1.6f, 0.75f, -biasDir))
                                return;

                            AiCore.ResetBotPathLockout(__instance);
                            __instance.UpdatePath();
                        }
                        return;
                    }

                    // Intercept vanilla's unanimated TeleportTo(hit.collider.bounds.center) snap onto/across barriers
                    if (__state.HasPrevPos)
                    {
                        Vector3 curPos = h.Tr.position;
                        if (Logic.AntiClipPolicy.ShouldRejectAntiClipPop(
                                curPos.x - __state.PrevPos.x,
                                curPos.y - __state.PrevPos.y,
                                curPos.z - __state.PrevPos.z))
                        {
                            Vector3 awayHint = __state.PrevPos - curPos;
                            awayHint.y = 0f;
                            h.Tr.position = __state.PrevPos;
                            s.currentVelocity = AiCore.VecZero;

                            float now = AiCore.FastTime;
                            if (Logic.AntiClipPolicy.ShouldAllowAntiClipRecovery(now, h.LastAntiClipRecoveryTime, s.IsOnCover()) &&
                                (AiCore.IsMovingFast(h, __instance, now) || AiCore.HasPathFast(__instance)))
                            {
                                h.LastAntiClipRecoveryTime = now;
                                if (!TryAntiClipValidatedSidestep(__instance, __state.PrevPos, 1.35f, 0.38f, 1.25f, 0.55f, awayHint))
                                {
                                    AiCore.ResetBotPathLockout(__instance);
                                    __instance.UpdatePath();
                                }
                            }
                        }
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Prevents native <see cref="SoldierAI.TeleportAlongPathIfPlayerIsNotLooking"/> (<c>0x1805609A0</c>) from
        /// permanently blacking out <c>CPathFinding</c> within 100m of the camera in Singleplayer or teleporting bots
        /// 20m forward in front of human players in Multiplayer (<c>PhotonNetwork.InRoom</c>). Clears <c>mustTeleport</c>
        /// (<c>+0xB4</c>), <c>pathCreationFails</c> (<c>+0xB0</c>), and <c>lockPathCalculationRetryTime</c> (<c>+0x74</c>),
        /// drops unreachable <see cref="CombatCover"/> targets cleanly, and lets player-style unstick + <c>CPathFinding</c> recover.
        /// </summary>
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.TeleportAlongPathIfPlayerIsNotLooking))]
        public static class SoldierAI_TeleportAlongPathIfPlayerIsNotLooking_Patch
        {
            public static bool Prefix(SoldierAI __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null) || __instance.Pointer == IntPtr.Zero)
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h))
                        return true;

                    AiCore.ResetBotPathLockout(__instance);
                    Soldier s = h.Ref;
                    if (s != null && !AiCore.IsSoldierInVehicleOrTransition(s) && !s.FallingWithParachute())
                    {
                        s.TryChangeCombatCoverIfNotReachable();
                        AiCore.InvalidateTargetDestinationCache(s);
                        // Native SoldierAI (0x18055EF6C) skips pathRefreshTime (+0x68) whenever path == null,
                        // checking lockPathCalculationRetryTime (+0x74) at 0x18055EF25 instead.
                        __instance.LockPathCalculationFor(0.65f);
                        __instance.pathRefreshTime = Time.time + 0.65f;
                    }
                    return false;
                }
                catch { }
                return true;
            }
        }
    }
}
