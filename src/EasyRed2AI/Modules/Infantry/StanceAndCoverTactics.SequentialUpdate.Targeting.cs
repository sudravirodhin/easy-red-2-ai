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
                if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableDynamicHumanReactionTime) && curVisPtr != IntPtr.Zero)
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
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableIndoorCeilingPronePrevention) &&
                        AiCore.HasLowCeilingOverhead(myPos, 3.0f))
                    {
                        if (now < h.Stance.BandageLowPoseUntil)
                            h.Stance.BandageTargetPose = SoldierPose.Crouch;
                        SetBotPose(__instance, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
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
                        SetBotPose(__instance, soldier, bridgeTargetPose, true, priority: SoldierStancePriority.MovementOverrideOrVault);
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
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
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
                                         AiCore.IsHotEnabled(AiCore.HotFlag.PreventSmallArmsFireAtTanks) &&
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
                            AiCore.IsHotEnabled(AiCore.HotFlag.PreventSmallArmsFireAtTanks) &&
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
                            if (!AiCore.IsEligibleInfantryCombatTarget(in ws) ||
                                ws.Ptr == ptr ||
                                ws.Ptr == ctx.CurVisPtr ||
                                ws.Ptr == newPrioId ||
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

                    bool wkEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.EnableWitnessedKillerPriority);
                    if (h.Combat.WitnessedKillerPtr != IntPtr.Zero && now >= h.Combat.WitnessedKillerUntil)
                    {
                        h.Combat.WitnessedKillerPtr = IntPtr.Zero;
                        h.Combat.WitnessedKillerKills = 0;
                        h.Combat.WitnessedKillerUntil = 0f;
                    }
                    bool hasWitnessedKiller = wkEnabled &&
                                              h.Combat.WitnessedKillerPtr != IntPtr.Zero &&
                                              now < h.Combat.WitnessedKillerUntil;
                    bool hvtEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.EnableInfantryHvtTargeting);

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
                                    bool curIsExposedStatic = AiCore.ShouldIgnoreVehiclesForTargetLos(ctx.CurVisSolH, now);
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
                                    if (!AiCore.IsEligibleInfantryCombatTarget(in ws) ||
                                        ws.Ptr == ptr ||
                                        ws.Ptr == curTargetPtrHvt)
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

        }
    }
}
