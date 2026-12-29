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
        public static partial class SoldierAI_SequentialUpdate_Patch
        {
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
                            AiCore.TryGetThrowablePrefabInfo(retryItem, out AiCore.ThrowablePrefabInfo rInfo);
                            bool rIsAtOrDemo = (retryItem.TryCast<VirtualATGrenade>() != null) ||
                                               (rInfo.IsValid && (rInfo.Type == GrenadeType.ATGrenade || rInfo.IsSatchelOrHeavyDemo)) ||
                                               rInfo.IsSatchelOrHeavyDemo;
                            bool rIsImpact = rInfo.IsValid && rInfo.Fuse == FuseType.ExplodeOnImpact;
                            bool rIsPhos = rInfo.IsValid && rInfo.Type == GrenadeType.phosporusGrenade;
                            CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(
                                isVehRetry,
                                rIsAtOrDemo,
                                rIsImpact,
                                rIsPhos,
                                rInfo.IsValid ? rInfo.ExplosionRadius : 0f,
                                out float rMinSelfDist,
                                out float rSafeRadius,
                                out float rPlayerSafeRadius);
                            if (retryDist < rMinSelfDist ||
                                retryDist > maxRetryRange ||
                                (isVehRetry && AiCore.IsHotEnabled(AiCore.HotFlag.PreventSmallArmsFireAtTanks) && !CanThrowableDamageOrFlushVehicle(soldier, retryItem, retryTarget.TryCast<Vehicle>())))
                            {
                                targetValid = false;
                            }
                            else
                            {
                                bool animReadyForRetry = !AiCore.HasMovementsSlowedFast(soldier, now) &&
                                                         !soldier.isInBodyAnimation &&
                                                         !soldier.isInHandsAnimation &&
                                                         now >= soldier.stopHandsAnim_end &&
                                                         now >= soldier.throw_end_time;
                                bool laneClearForRetry = animReadyForRetry &&
                                                         now >= h.Combat.NextGrenadeRetryAfterAbortTime &&
                                                         IsSafeToThrowGrenadeAt(soldier, retryPos, retryDist, rSafeRadius, rMinSelfDist, rPlayerSafeRadius, ignoreVehicles: isVehRetry) &&
                                                         HasClearBallisticThrowArc(soldier, retryItem, retryPos, isVehRetry);
                                GrenadeReevalDecision reevalDecisionEarly = CombatAndSupportPolicy.EvaluateAbortedGrenadeReeval(
                                    hasPendingAbortedTarget: true,
                                    now,
                                    h.Combat.AbortedThrowReevalUntil,
                                    h.Combat.NextGrenadeRetryAfterAbortTime,
                                    h.Combat.LastCompletedGrenadeThrowTime,
                                    true,
                                    laneClearForRetry);
                                if (reevalDecisionEarly == GrenadeReevalDecision.ExpirePending)
                                {
                                    h.Combat.AbortedThrowTargetPtr = IntPtr.Zero;
                                    h.Combat.AbortedThrowReevalUntil = 0f;
                                }
                                else if (reevalDecisionEarly == GrenadeReevalDecision.RetryThrowNow &&
                                         AiCore.TryConsumeBotRpcBudget(0.45f))
                                {
                                    h.Combat.AbortedThrowTargetPtr = IntPtr.Zero;
                                    h.Combat.AbortedThrowReevalUntil = 0f;
                                    soldier.Throw(retryItem, retryTarget);
                                    AiCore.InvalidateSoldierInventoryCache(h);
                                    if (isVehRetry)
                                    {
                                        TryEmitVehicleContactCallout(
                                            soldier,
                                            AiCore.GetCachedSquad(h, now),
                                            AiCore.GetOrCreateVehicleHandles(retryTarget.TryCast<Vehicle>()),
                                            retryPos,
                                            now,
                                            0.08f);
                                    }
                                    threwOrRetriedGrenade = true;
                                }
                                targetValid = false;
                            }
                        }
                    }

                    if (!targetValid && h.Combat.AbortedThrowTargetPtr != IntPtr.Zero && h.Combat.AbortedThrowReevalUntil > 0f && now >= h.Combat.AbortedThrowReevalUntil)
                    {
                        h.Combat.AbortedThrowTargetPtr = IntPtr.Zero;
                        h.Combat.AbortedThrowReevalUntil = 0f;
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
                if (AiCore.IsHotEnabled(AiCore.HotFlag.SmartTankCrewRepair) &&
                    AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.VehicleRepair)
                {
                    repairTask = h.CachedRepairTask;
                    if (!ReferenceEquals(repairTask, null) && repairTask.Pointer != IntPtr.Zero)
                    {
                        if (repairTask.VehicleStillneedsRepair && AiCore.IsUnityAlive(repairTask.vehToRepair))
                        {
                            isRepairingVehicle = true;
                            Vector3 shelterPos = GetShelteredRepairPosition(repairTask.vehToRepair, soldier, out _);
                            repairTask.targetPos = shelterPos;
                            repairTask.pose = SoldierPose.Crouch;
                            if (!standingOnVehicleHull && !inHullStepOff)
                                AiCore.SetBotMoveDestinationAndRefreshPath(__instance, shelterPos, 0.64f);
                        }
                        else if (repairTask.getOnVehicleAfter && AiCore.IsUnityAlive(repairTask.vehToRepair) && !soldier.isInBodyAnimation)
                        {
                            TryReboardVehicleAfterRepair(repairTask.vehToRepair, soldier);
                        }
                    }
                }

                if (!isRepairingVehicle &&
                    !soldier.isInBodyAnimation &&
                    !soldier.IsEnteringVehicle &&
                    AiCore.IsBotActivelyReboardingOperationalVehicle(h, now, out _))
                {
                    IntPtr rVehPtr = AiCore.GetRawTargetDestinationPtr(soldier);
                    Vehicle rVeh = AiCore.TryGetVehicleHandles(rVehPtr, out AiCore.VehicleFastHandles rvh) ? rvh.Ref : null;
                    if (rvh != null && !ReferenceEquals(rvh.Movable, null) && !rvh.IsAir && AiCore.IsUnityAlive(rVeh))
                    {
                        if (IsSoldierNearVehicleHullObb(rVeh, myPos, 3.6f, 3.2f))
                        {
                            TryImmediateCrewReboard(rVeh, soldier);
                        }
                        else if (!standingOnVehicleHull && !inHullStepOff)
                        {
                            Vector3 reboardPos = GetShelteredRepairPosition(rVeh, soldier, out _);
                            AiCore.SetBotMoveDestinationAndRefreshPath(__instance, reboardPos, 0.80f);
                        }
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
                    AiCore.IsHotEnabled(AiCore.HotFlag.EnablePointBlankMelee))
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
                    if (AiCore.IsUnityAlive(heldBayonetGun) &&
                        h.Combat.BayonetMountedByModGunPtr == heldBayonetGun.Pointer &&
                        !HasMountedBayonet(heldBayonetGun))
                    {
                        h.Combat.BayonetMountedByModGunPtr = IntPtr.Zero;
                    }
                    bool bayonetMountedByMod =
                        AiCore.IsUnityAlive(heldBayonetGun) &&
                        h.Combat.BayonetMountedByModGunPtr == heldBayonetGun.Pointer;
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
                        h.Combat.BayonetHoldUntil,
                        bayonetMountedByMod);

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
                bool emergentHandlesCqb = AiCore.IsHotEnabled(AiCore.HotFlag.EnableEmergentDecisionEngine) &&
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
                if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableEmergentDecisionEngine) && !isRepairingVehicle && !isHealingTeammate)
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

                if (AiCore.IsHotEnabled(AiCore.HotFlag.EnforceStandingWhenOutOfCombat) && !soldier.IsStealth)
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
                                SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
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
                    bool inCutoffAttackerLinkUp = hasSeqBoard &&
                                                  !seqBoard.IsDefendingObjective &&
                                                  now < seqBoard.CutoffLinkUpUntil;

                    if (inCutoffAttackerLinkUp)
                    {
                        h.Stance.StealthCrouchUntil = 0f;
                    }
                    else
                    {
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
                                float night01 = AiCore.IsHotEnabled(AiCore.HotFlag.EnableRealisticNightDarkness)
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
                            if (AiCore.IsEnemyAircraftOverhead(myPos, myFac, 130f, 12f, 170f) &&
                                !AiCore.HasLowCeilingOverhead(myPos, 5.5f))
                            {
                                enemyPlaneOverhead = true;
                            }
                        }

                        if (CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, covertOrder, false, closeOrNightApproach, enemyPlaneOverhead && !isEffectivelyMoving, false, false, false))
                        {
                            h.Stance.StealthCrouchUntil = AiCore.Max(h.Stance.StealthCrouchUntil, now + 2.5f);
                        }
                    }
                }

                if (!AiCore.IsOnVehicleFast(soldier) && AiCore.CanBotMoveAutonomously(soldier))
                {
                    if (h.VehicleCrouchDwellUntil > 0f)
                        h.VehicleCrouchDwellUntil = 0f;
                    if (h.ExposedGunnerSuppressHoldUntil > 0f)
                        h.ExposedGunnerSuppressHoldUntil = 0f;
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
                            bool isFortifiedCov = !coverDestroyed &&
                                                  GetOrCacheStaticCoverMeta(h.CachedCover, h.CachedCover.Pointer).IsFortifiedOrTrench;
                            bool underFireOrSuppressedNow = suppression >= 15f || now < h.Vision.UnderFireUntil;
                            if (!coverDestroyed &&
                                !isFortifiedCov &&
                                (underFireOrSuppressedNow || h.Stance.LastWallSideExposed) &&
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
                                    bool sheltered = AiCore.VecSqrMag(in chkFwd) <= 0.001f ||
                                                     IsCombatCoverPhysicallySheltered(chkCovPos, AiCore.VecNorm(in chkFwd));
                                    if (!sheltered)
                                    {
                                        if (h.Stance.CoverShelterFailStreak < 250)
                                            h.Stance.CoverShelterFailStreak++;
                                        Squad shltSq = AiCore.GetCachedSquad(h, now);
                                        string shltFac = AiCore.GetCachedFaction(h, now);
                                        bool isActDefShlt = IsSquadActivelyDefendingHeldObjective(shltSq, shltFac);
                                        coverGone = CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(
                                            false,
                                            false,
                                            false,
                                            h.Stance.CoverShelterFailStreak,
                                            underFireOrSuppressedNow,
                                            h.Stance.LastWallSideExposed,
                                            isActiveDefender: isActDefShlt);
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
                                BehaviorTelemetry.RecordDefenderCoverGoneEject(soldier, !coverDestroyed);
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
                            if (isDefOrGarrisonSettle &&
                                h.DestKind == AiCore.CachedDestKind.CombatCover &&
                                AiCore.IsCombatCoverIntact(h.CachedCover) &&
                                !h.Stance.LastWallSideExposed &&
                                (h.Stance.LocalCoverProtectedUntil - now) <= 4.0f)
                            {
                                h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + AiCore.Min(16.0f, activeDur * 0.65f));
                            }
                        }
                        else if (curDestPtr != IntPtr.Zero)
                        {
                            bool hasIntactSettleCov = h.DestKind == AiCore.CachedDestKind.CombatCover &&
                                                      AiCore.IsCombatCoverIntact(h.CachedCover);
                            bool inSettleArea = inSettleObj ||
                                                !hasSettleSq ||
                                                ReferenceEquals(settleTask, null) ||
                                                settleTask.Pointer == IntPtr.Zero ||
                                                settleSq.IsInsideMoveOrderArea(myPos);
                            bool isRetreatingSq = hasSettleSq && IsSquadOnRetreatTask(settleSq);
                            if (CoverAndStancePolicy.ShouldRenewQuietDefenderCoverSettle(
                                    isDefOrGarrisonSettle,
                                    hasIntactSettleCov,
                                    h.Stance.LastWallSideExposed,
                                    inSettleArea,
                                    isRetreatingSq,
                                    now,
                                    h.Stance.CoverSettledUntil,
                                    h.Stance.LocalCoverProtectedUntil))
                            {
                                float renewDur = CoverAndStancePolicy.ComputeCoverSettleDuration(isVantage, true, isOverwatchRoleSettle, false, settleScale);
                                h.Stance.CoverSettledUntil = AiCore.Max(h.Stance.CoverSettledUntil, now + renewDur);
                                h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + AiCore.Min(16.0f, renewDur * 0.50f));
                            }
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
                    SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                }
                else if (ctx.IsEffectivelyMoving && (AiCore.IsMovingFast(h, __instance, now) || ctx.IsFleeingOrCoverSeeking || !seqHasEnemyFire || seqIsCharging || ctx.InPointBlankMelee))
                {
                    Vector3 moveEndpoint = GetActualMoveEndpoint(__instance, soldier);
                    float remDistSq = AiCore.VecDistSq(in myPos, in moveEndpoint);
                    bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);

                    if (ctx.InPointBlankMelee)
                    {
                        SetBotPose(__instance, soldier, GetDesiredMeleePose(ctx.MeleeEnemy, dist), true, priority: SoldierStancePriority.EmergencyReflex);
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
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        else
                            SetBotPose(__instance, soldier, SoldierPose.Idle, forceImmediate: soldier.m_pose == SoldierPose.Prone || seqIsCharging || ctx.IsStaffingEmplacement, priority: ctx.IsStaffingEmplacement ? SoldierStancePriority.MovementOverrideOrVault : SoldierStancePriority.OutOfCombatStand);
                    }
                    else
                    {
                        ApplyDesiredMovingPose(__instance, soldier, remDistSq, suppression, stealthCrouch);
                    }
                }
                else
                {
                    bool harmOwnsPose = AiCore.IsHotEnabled(AiCore.HotFlag.EnableEmergentDecisionEngine) &&
                                        h.Emergent.HasDecision &&
                                        (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SelfBandage ||
                                         h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                                         h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup);

                    if (ctx.InPointBlankMelee)
                    {
                        SetBotPose(__instance, soldier, GetDesiredMeleePose(ctx.MeleeEnemy, dist), true, priority: SoldierStancePriority.EmergencyReflex);
                    }
                    else if (ctx.IsPeeking || ctx.IsHighBipodStanding || harmOwnsPose ||
                             (now < h.Stance.BipodProneHoldUntil && soldier.m_pose == SoldierPose.Prone && !AiCore.IsOnCoverFast(h) && !soldier.IsTowardWall()))
                    {
                        bool holdPinnedProne = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(
                            soldier.m_pose == SoldierPose.Prone,
                            AiCore.IsOnCoverFast(h),
                            ctx.IsOnBridge,
                            soldier.isBleeding,
                            ctx.IsEvadingArmor || (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime),
                            suppression,
                            h.Stance.CachedUnderFireCoverDist > 0f ? h.Stance.CachedUnderFireCoverDist : 99f,
                            now,
                            h.Stance.PinnedProneUntil);
                        if (soldier.m_pose == SoldierPose.Prone && ctx.IsFleeingOrCoverSeeking && ctx.HasMoveIntent && !holdPinnedProne)
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        else
                            __instance.actualPose = soldier.m_pose;
                    }
                    else if (seqHasEnemyFire && !seqIsCharging)
                    {
                        if (AiCore.IsHotEnabled(AiCore.HotFlag.NeverShootStandingInOpen) && dist > 11.0f)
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
                            bool autoPeekEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.AutoPeekOverCover);
                            bool canPeekNow = CoverAndStancePolicy.CanResumeWindowPeekAfterDuck(
                                now,
                                h.Stance.PostDuckCrouchFloorUntil,
                                h.Stance.NextPeekAllowedTime,
                                suppression,
                                ctx.MaxPeekSupp) &&
                                now >= h.Stance.PoseLockUntil;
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
                                    SetBotPose(__instance, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.TacticalCoverOrCombat, allowCoverPeekStand: true);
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
                                                   CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(ctx.IsGunner, onCoverCombat, dist));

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
                                                     CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(ctx.IsGunner, onCoverCombat, dist) ||
                                                     (now < h.Stance.BipodProneHoldUntil && soldier.m_pose == SoldierPose.Prone);

                                SoldierPose combatPose = SoldierPose.Crouch;
                                if (canGoProne &&
                                    ((shouldBeProne && proneLofClear) ||
                                     (harmWantsProne && (proneLofClear || suppression >= 62f || (h.Emergent.HasDecision && h.Emergent.CurrentDecision.TotalHarm >= 0.72f)))))
                                {
                                    combatPose = SoldierPose.Prone;
                                }

                                if (combatPose == SoldierPose.Prone && !onCoverCombat && !ctx.IsOnBridge && suppression >= 42.0f)
                                {
                                    float pinCovDist = h.Stance.CachedUnderFireCoverDist > 0f ? h.Stance.CachedUnderFireCoverDist : 99f;
                                    float pinDur = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(suppression, pinCovDist);
                                    if (pinDur > 0f)
                                        h.Stance.PinnedProneUntil = AiCore.Max(h.Stance.PinnedProneUntil, now + pinDur);
                                }

                                if (__instance.actualPose != combatPose || soldier.m_pose != combatPose)
                                {
                                    SetBotPose(__instance, soldier, combatPose, priority: SoldierStancePriority.TacticalCoverOrCombat);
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
                    else if (AiCore.IsHotEnabled(AiCore.HotFlag.EnforceStandingWhenOutOfCombat))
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
                        bool isShelteredByWall = AiCore.IsHotEnabled(AiCore.HotFlag.EnableSmartWallSideCover) &&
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
                                AiCore.IsHotEnabled(AiCore.HotFlag.AutoPeekOverCover) &&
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
                                               !ctx.IsStaffingEmplacement &&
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
                            if (!inCoverOrWall && !ctx.IsOnBridge && suppression >= 42.0f)
                            {
                                float pinCovDist = h.Stance.CachedUnderFireCoverDist > 0f ? h.Stance.CachedUnderFireCoverDist : 99f;
                                float pinDur = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(suppression, pinCovDist);
                                if (pinDur > 0f)
                                    h.Stance.PinnedProneUntil = AiCore.Max(h.Stance.PinnedProneUntil, now + pinDur);
                            }
                            __instance.pose = SoldierPose.Prone;
                            if (soldier.m_pose == SoldierPose.Prone)
                                __instance.actualPose = SoldierPose.Prone;
                            else
                                SetBotPose(__instance, soldier, SoldierPose.Prone, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                        }
                        else if (stealthCrouch && !hasMortar)
                        {
                            __instance.pose = SoldierPose.Crouch;
                            if (__instance.actualPose != SoldierPose.Crouch || soldier.m_pose != SoldierPose.Crouch)
                                SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                        }
                        else if (shouldStandAtCoverOrTrench)
                        {
                            if (soldier.m_pose != SoldierPose.Idle)
                                SetBotPose(__instance, soldier, SoldierPose.Idle, priority: SoldierStancePriority.OutOfCombatStand);
                            else
                                __instance.actualPose = SoldierPose.Idle;
                        }
                        else if (!holdDefensiveCrouch && !inCombatHold && suppression < 8f && !stealthCrouch && !hasMortar)
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Idle, priority: SoldierStancePriority.OutOfCombatStand);
                        }
                        else if (!stealthCrouch && !hasMortar)
                        {
                            __instance.pose = SoldierPose.Crouch;
                            if (__instance.actualPose != SoldierPose.Crouch || soldier.m_pose != SoldierPose.Crouch)
                            {
                                SetBotPose(__instance, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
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
                if (AiCore.IsHotEnabled(AiCore.HotFlag.AutoPeekOverCover) && !AiCore.IsOnVehicleFast(soldier))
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
