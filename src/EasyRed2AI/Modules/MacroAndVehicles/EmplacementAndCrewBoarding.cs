using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        private static bool IsShelteredStaticBunker(Vehicle veh, Vector3 vehPos)
        {
            if (AiCore.HasLowCeilingOverhead(vehPos, 3.8f))
                return true;
            if (veh == null)
                return false;
            var seats = veh.seats;
            if (seats != null && seats.Length > 0)
            {
                Seats primarySeat = veh.MainTurretSeat ?? seats[0];
                if (primarySeat != null && !primarySeat.showUnitSet)
                    return true;
            }
            string vName = veh.name;
            if (!string.IsNullOrEmpty(vName) &&
                (vName.IndexOf("Bunker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 vName.IndexOf("Pillbox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 vName.IndexOf("Casemate", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
            return false;
        }

        private static bool IsSoldierOnStaticEmplacement(Soldier soldier)
        {
            if (soldier == null || !soldier.IsOnVehicle())
                return false;
            Vehicle curVeh = soldier.GetCurrentVehicle();
            if (curVeh == null || curVeh.Pointer == IntPtr.Zero)
                return false;
            AiCore.VehicleFastHandles curVh = AiCore.GetOrCreateVehicleHandles(curVeh);
            return curVh != null && curVh.IsStaticEmplacement && !curVh.IsAir && !curVh.IsParachute;
        }

        private static void PrepareBotForEmplacementBoarding(Soldier bot)
        {
            if (bot == null || bot.Pointer == IntPtr.Zero)
                return;
            if (AiCore.TryGetSoldierHandles(bot.Pointer, out AiCore.SoldierFastHandles h))
            {
                h.Stance.CombatCrouchLockUntil = 0f;
                h.Stance.LocalCoverProtectedUntil = 0f;
                h.Stance.CoverSettledUntil = 0f;
                h.Stance.SettledCoverPtr = IntPtr.Zero;
                h.Goap.Plan.HasMoveOverride = false;
                h.Goap.Plan.LockUnitCoverChange = false;
                h.Goap.Plan.PlanExpireTime = 0f;
                if (h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None &&
                    h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.GrenadeReflex &&
                    h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.VehicleEvade)
                {
                    AiCore.ClearBotMoveOverride(h, h.MoveOverride.Kind);
                }
            }
            CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(bot.Pointer);
        }

        private static void RunProactiveEmplacementStaffing(float now)
        {
            var allVehicles = Vehicle.allVehicles;
            if (allVehicles == null)
                return;

            int vCount = allVehicles.Count;
            if (vCount == 0)
                return;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount == 0)
                return;

            RefreshCombinedArmsIntelIfNeeded();

            var squads = AiCore.WorldSquads;
            var soldiers = AiCore.WorldSoldiers;

            // Incremental round-robin scan: inspect at most 28 vehicles AND cap full squad-matching candidate evaluations
            // at 6 nearby open static guns per director slice so 60+ vehicle maps scan in ~2-3 slices without spiking a frame!
            int maxInspect = Mathf.Min(vCount, 28);
            if (_emplacementScanCursor < 0 || _emplacementScanCursor >= vCount)
                _emplacementScanCursor = 0;

            int stepsTaken = 0;
            int staticEvaluations = 0;

            for (int step = 0; step < maxInspect; step++)
            {
                stepsTaken++;
                int i = (_emplacementScanCursor + step) % vCount;
                Vehicle veh = allVehicles[i];
                if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                    continue;

                // Note: Vehicle.CanFight() (0x18085B7E0) returns false whenever a vehicle/emplacement is empty!
                // Match vanilla Vehicle.IsCoverAvailable (0x18085F9A0) by also rejecting IsLocked() and out-of-ammo turrets
                // so bots never walk toward Lua-locked/prop emplacements or dry guns.
                if (!AiCore.IsLocallyOwnedVehicle(veh) || veh.IsLocked() || veh.IsDisabled() || veh.IsCoverDestroyed() || veh.IsAirVehicle() || AiCore.IsAnyHumanPlayerInsideVehicle(veh))
                    continue;

                AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(veh);
                bool isStaticGun = vehH != null ? vehH.IsStaticEmplacement : veh.TryCast<MovableVehicle>() == null;
                bool isTransport = !isStaticGun && veh.IsTransportVehicle();
                bool isUnmannedCombatVehicle = !isStaticGun && !veh.HasDriver() && !isTransport;
                Vector3 vehPos = veh.transform.position;
                IntPtr vehPtr = veh.Pointer;

                // 0. Empty Map-Parked Transport Requisition (Jeeps, Trucks, Halftracks, APCs):
                //    Allow unengaged rear-echelon AI foot squads (> 125m from objective, out of contact) within <= 45m
                //    to motorize to the front when no human player is within 32m!
                if (isTransport &&
                    !veh.HasDriver() &&
                    veh.peopleInside <= 0 &&
                    !veh.CanBeRepaired() &&
                    (vehH == null || !vehH.CrewRetreatedFrom) &&
                    !IsAnyHumanPlayerWithinRadius(soldiers, AiCore.WorldSoldierCount, vehPos, 32.0f))
                {
                    string vehFac = veh.GetVehicleFaction();
                    int seatCap = veh.seats != null ? veh.seats.Length : 0;
                    if (seatCap >= 3)
                    {
                        Squad bestRearSq = null;
                        float bestRearDistSq = 45.0f * 45.0f;
                        for (int s = 0; s < sqCount; s++)
                        {
                            ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                            if (!sqSnap.LeaderIsAlive ||
                                sqSnap.IsVehicleCrew ||
                                sqSnap.LeaderOnVehicle ||
                                sqSnap.IsPlayerInSquad ||
                                sqSnap.UnitCount < 2 ||
                                sqSnap.UnitCount > seatCap ||
                                _squadOrderedToVehicle.ContainsKey(sqSnap.Ptr) ||
                                _garrisonAssignedObjectiveBySquad.ContainsKey(sqSnap.Ptr))
                            {
                                continue;
                            }

                            if (!string.IsNullOrEmpty(vehFac) && AiCore.AreEnemyFactions(vehFac, sqSnap.Faction))
                                continue;

                            float dSq = (sqSnap.RefPos - vehPos).sqrMagnitude;
                            if (dSq >= bestRearDistSq)
                                continue;

                            Squad candSq = sqSnap.Ref;
                            Soldier candLeader = sqSnap.Leader;
                            if (candSq == null ||
                                candLeader == null ||
                                !AiCore.IsLocallyOwnedBot(candLeader) ||
                                candSq.InChargeTime() ||
                                IsSquadActivelyRetreating(sqSnap.Ptr, now) ||
                                candLeader.GetSuppressionValue() >= 6.0f ||
                                candSq.currentTask == null ||
                                candSq.currentTask.Pointer == IntPtr.Zero)
                            {
                                continue;
                            }

                            if (_squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard tBoard) &&
                                (tBoard.HasActiveThreat || tBoard.IsDefendingObjective))
                            {
                                continue;
                            }

                            Vector3 taskDest = candSq.currentTask.GetTaskDestination();
                            if ((taskDest - sqSnap.RefPos).sqrMagnitude < 125.0f * 125.0f)
                                continue;

                            bestRearDistSq = dSq;
                            bestRearSq = candSq;
                        }

                        if (bestRearSq != null && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            try
                            {
                                _squadOrderedToVehicle[bestRearSq.Pointer] = vehPtr;
                                bestRearSq.SendUnitsToVehicle(veh);
                                AiCore.VehicleFastHandles rqVehH = AiCore.GetOrCreateVehicleHandles(veh);
                                float nowTime = UnityEngine.Time.time;
                                float waitCap = nowTime + 4.5f;
                                if (rqVehH != null)
                                {
                                    if (rqVehH.BoardingWaitUntil < waitCap)
                                        rqVehH.BoardingWaitUntil = waitCap;
                                    VehicleMotionArbiter.TryAcquire(ref rqVehH.MotionLease, VehicleMotionPriority.BoardingWait, nowTime, 4.5f);
                                }
                                StaticGunsStaffedCount++;
                                TrySayTacticalVoice(bestRearSq.Leader, bestRearSq, VoiceManager.VoiceClip.illTakeHisSeat, 0.15f);
                            }
                            catch { }
                            continue;
                        }
                    }
                }

                Turret mainTurret = veh.GetMainTurret(false);
                if (mainTurret == null || mainTurret.WeaponsCount() <= 0)
                    continue;

                bool hasAmmo = HasAnyEmplacementTurretAmmo(veh, mainTurret);

                if (isStaticGun)
                {
                    TryReleaseStaleStaticEmplacementCrew(veh, mainTurret, vehPos, hasAmmo, now, squads, sqCount);
                }

                if (!hasAmmo || (vehH != null && now < vehH.EmplacementHazardCooldownUntil))
                    continue;

                if (!isStaticGun && mainTurret.GetSittedUnit(veh) != null)
                    continue;

                string occupantFaction = GetFirstAliveVehicleOccupantFaction(veh);

                // 1. If this is an empty/abandoned movable combat vehicle (Tank, Armored Car)
                //    and a bailed-out Vehicle Crew (`sq.IsVehicleCrew`) with >= 2 alive crewmen (driver + gunner) is within 85m,
                //    order all alive members of that crew (including the Leader) to re-mount it!
                //    Skip vehicles already abandoned via RetreatCrew or damaged without an equipped crew mechanic (prevents mount/eject loops).
                if (isUnmannedCombatVehicle && (vehH == null || !vehH.CrewRetreatedFrom))
                {
                    Squad bestBailedCrew = null;
                    float bestCrewDistSq = 85.0f * 85.0f;
                    bool vehNeedsRepair = veh.CanBeRepaired();

                    for (int s = 0; s < sqCount; s++)
                    {
                        ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                        if (!sqSnap.IsVehicleCrew || !sqSnap.LeaderIsAlive || sqSnap.LeaderOnVehicle)
                            continue;

                        bool isPlayerSq = sqSnap.IsPlayerInSquad;
                        bool afkPlayerCrew = isPlayerSq &&
                                             sqSnap.Leader != null &&
                                             AiCore.IsAnyHumanPlayerSoldier(sqSnap.Leader) &&
                                             AiCore.IsHumanSoldierAfk(sqSnap.Leader, now, 25.0f) &&
                                             !AiCore.IsVehicleReservedByNearbyActiveHuman(veh, now);
                        if (isPlayerSq && !afkPlayerCrew)
                            continue;
                        if (!afkPlayerCrew && sqSnap.UnitCount < 2)
                            continue;

                        if (occupantFaction != null && AiCore.AreEnemyFactions(occupantFaction, sqSnap.Faction))
                            continue;

                        float dSq = (sqSnap.RefPos - vehPos).sqrMagnitude;
                        float maxRemountSq = afkPlayerCrew ? (45.0f * 45.0f) : bestCrewDistSq;
                        if (dSq >= maxRemountSq)
                            continue;

                        Squad sq = sqSnap.Ref;
                        Soldier leader = sqSnap.Leader;
                        if (sq == null || sq.SomeoneIsRepairing() || (!afkPlayerCrew && !AiCore.IsLocallyOwnedBot(leader)))
                            continue;

                        if (vehNeedsRepair)
                        {
                            Soldier mech = sq.GetMechanic();
                            if (mech == null || !mech.IsAlive || mech.GetRepairTools() == null)
                                continue;
                        }

                        int aliveFootCrew = 0;
                        int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                        for (int cIdx = sqSnap.UnitStartIndex; cIdx < uEnd; cIdx++)
                        {
                            if (!soldiers[cIdx].IsPlayer && !soldiers[cIdx].IsOnVehicle && AiCore.IsLocallyOwnedBot(soldiers[cIdx].Ref))
                                aliveFootCrew++;
                        }
                        if (aliveFootCrew < (afkPlayerCrew ? 1 : 2))
                            continue;

                        bestCrewDistSq = dSq;
                        bestBailedCrew = sq;
                    }

                    if (bestBailedCrew != null && bestBailedCrew.units != null)
                    {
                        try
                        {
                            _squadOrderedToVehicle[bestBailedCrew.Pointer] = vehPtr;
                            AiDestination crewVehDest = veh.Cast<AiDestination>();
                            for (int cIdx = 0; cIdx < bestBailedCrew.units.Count; cIdx++)
                            {
                                Soldier cUnit = bestBailedCrew.units[cIdx];
                                if (cUnit != null && AiCore.IsLocallyOwnedBot(cUnit) && !cUnit.IsOnVehicle())
                                {
                                    _assignedEmplacementUntil[cUnit.Pointer] = now + 20.0f;
                                    _assignedEmplacementVehicle[cUnit.Pointer] = vehPtr;
                                    cUnit.CoverPosition(crewVehDest);
                                }
                            }
                            StaticGunsStaffedCount++;
                            if (bestBailedCrew.Leader != null && !AiCore.IsAnyHumanPlayerSoldier(bestBailedCrew.Leader))
                                TrySayTacticalVoice(bestBailedCrew.Leader, bestBailedCrew, VoiceManager.VoiceClip.illTakeHisSeat, 0.15f);
                        }
                        catch { }
                        continue;
                    }

                    // 1B. Empty Map-Parked Operational Combat Vehicles (Armored Cars, Armed Halftracks, Gun-Trucks):
                    //     When no bailed crew is nearby and no human player is within 32m, allow a depleted 2-3 man
                    //     AI foot remnant squad within <= 55m to crew map-placed LIGHT combat vehicles — strictly
                    //     excluding tanks & aircraft (which require trained crews)!
                    if (!AiCore.RequiresTrainedVehicleCrew(vehH, veh) &&
                        !vehNeedsRepair &&
                        veh.peopleInside <= 0 &&
                        !IsAnyHumanPlayerWithinRadius(soldiers, AiCore.WorldSoldierCount, vehPos, 32.0f))
                    {
                        string vehFac = veh.GetVehicleFaction();
                        Squad bestRemnantSq = null;
                        float bestRemDistSq = 55.0f * 55.0f;
                        for (int s = 0; s < sqCount; s++)
                        {
                            ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                            if (sqSnap.IsVehicleCrew ||
                                !sqSnap.LeaderIsAlive ||
                                sqSnap.IsPlayerInSquad ||
                                sqSnap.LeaderOnVehicle ||
                                sqSnap.UnitCount < 2 ||
                                sqSnap.UnitCount > 3 ||
                                _squadOrderedToVehicle.ContainsKey(sqSnap.Ptr))
                            {
                                continue;
                            }

                            if (!string.IsNullOrEmpty(vehFac) && AiCore.AreEnemyFactions(vehFac, sqSnap.Faction))
                                continue;
                            if (occupantFaction != null && AiCore.AreEnemyFactions(occupantFaction, sqSnap.Faction))
                                continue;

                            float dSq = (sqSnap.RefPos - vehPos).sqrMagnitude;
                            if (dSq >= bestRemDistSq)
                                continue;

                            Squad sq = sqSnap.Ref;
                            Soldier leader = sqSnap.Leader;
                            if (sq == null || leader == null || !AiCore.IsLocallyOwnedBot(leader) || sq.InChargeTime() || IsSquadActivelyRetreating(sqSnap.Ptr, now))
                                continue;

                            bestRemDistSq = dSq;
                            bestRemnantSq = sq;
                        }

                        if (bestRemnantSq != null && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            try
                            {
                                _squadOrderedToVehicle[bestRemnantSq.Pointer] = vehPtr;
                                bestRemnantSq.SendUnitsToVehicle(veh);
                                StaticGunsStaffedCount++;
                                TrySayTacticalVoice(bestRemnantSq.Leader, bestRemnantSq, VoiceManager.VoiceClip.illTakeHisSeat, 0.15f);
                            }
                            catch { }
                            continue;
                        }
                    }
                }
                else if (!isStaticGun &&
                         !isTransport &&
                         veh.peopleInside > 0 &&
                         veh.HasSpace() &&
                         !veh.IsDisabled() &&
                         AiCore.GetVehicleRemainingHullLife(veh) > 0 &&
                         (vehH == null || !vehH.CrewRetreatedFrom))
                {
                    // 1A-Partial: Re-board alive foot crewmen back into their squad's partially-crewed operational tank/AFV
                    // (e.g., survivor who finished track repair or was revived via syringe while commander/driver fought on).
                    Squad partialCrewSq = veh.GetSquadInside();
                    if (partialCrewSq != null &&
                        partialCrewSq.Pointer != IntPtr.Zero &&
                        AiCore.IsTrueVehicleCrewSquad(partialCrewSq) &&
                        !partialCrewSq.InChargeTime() &&
                        !IsSquadActivelyRetreating(partialCrewSq.Pointer, now) &&
                        !AiCore.HasAnyHumanPlayerInSquad(partialCrewSq) &&
                        !AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(partialCrewSq) &&
                        partialCrewSq.units != null)
                    {
                        var crewUnits = partialCrewSq.units;
                        for (int cIdx = 0; cIdx < crewUnits.Count; cIdx++)
                        {
                            Soldier cUnit = crewUnits[cIdx];
                            if (cUnit == null || cUnit.Pointer == IntPtr.Zero)
                                continue;
                            bool onFootAlive = cUnit.IsAlive &&
                                               !cUnit.IsInjured &&
                                               !cUnit.isBleeding &&
                                               !cUnit.HasSurrended() &&
                                               !cUnit.IsOnVehicle() &&
                                               !AiCore.IsAnyHumanPlayerSoldier(cUnit) &&
                                               AiCore.IsLocallyOwnedBot(cUnit) &&
                                               !cUnit.dontLeaveVehicle &&
                                               (cUnit.Params == null || (!cUnit.Params.neverLeaveVehicle && cUnit.Params.canMove));
                            if (!onFootAlive || cUnit.GetSuppressionValue() >= 35.0f)
                                continue;
                            if (cUnit.transform == null || (cUnit.transform.position - vehPos).sqrMagnitude > 75.0f * 75.0f)
                                continue;
                            if (_assignedEmplacementUntil.TryGetValue(cUnit.Pointer, out float cUntil) && now < cUntil)
                                continue;

                            AiCore.SoldierFastHandles cH = AiCore.GetOrCreateSoldierHandles(cUnit);
                            AiCore.CachedDestKind cDestKind = cH != null ? AiCore.ResolveTargetDestination(cH) : AiCore.CachedDestKind.None;
                            bool busyRepairOrHeal = cUnit.IsCarryingBody() ||
                                                    cDestKind == AiCore.CachedDestKind.VehicleRepair ||
                                                    cDestKind == AiCore.CachedDestKind.MedicHeal;

                            if (!VehicleAndTurretPolicy.ShouldFootCrewmanRemountPartialTank(
                                    isVehicleCrewSquad: true,
                                    isHumanSquad: false,
                                    squadRetreating: false,
                                    vehOperational: true,
                                    vehHasCrewInside: true,
                                    vehHasSpace: true,
                                    vehCrewRetreatedFrom: false,
                                    crewmanAliveOnFoot: true,
                                    crewmanRepairingOrHealing: busyRepairOrHeal))
                            {
                                continue;
                            }

                            if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f))
                            {
                                _assignedEmplacementUntil[cUnit.Pointer] = now + 15.0f;
                                _assignedEmplacementVehicle[cUnit.Pointer] = vehPtr;
                                if (cH != null)
                                    cH.Stance.CombatCrouchLockUntil = 0f;
                                if (cUnit.aiController != null)
                                    SetBotPose(cUnit.aiController, cUnit, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                                AiCore.AssignBotCoverOrDestination(cUnit.aiController, cUnit, veh.Cast<AiDestination>());
                                StaticGunsStaffedCount++;
                                TrySayTacticalVoice(cUnit, partialCrewSq, VoiceManager.VoiceClip.illTakeHisSeat, 0.2f);
                            }
                        }
                    }
                }

                if (!isStaticGun &&
                         !isTransport &&
                         veh.HasDriver() &&
                         !AiCore.RequiresTrainedVehicleCrew(vehH, veh) &&
                         (vehH == null || !vehH.CrewRetreatedFrom) &&
                         !veh.CanBeRepaired() &&
                         veh.VehicleSlowEnoughtTogetOut() &&
                         TryGetAvailableTurretSeatIndex(veh, out _))
                {
                    // 1C. Re-Crew Empty Gunner Seat on Driver-Manned Light Wheeled Vehicles (Armored Cars, Halftracks, Gun-Trucks):
                    //     Never touch tanks/aircraft (trained crews only). Pull a nearby unengaged infantryman (<= 24m)
                    //     only when the vehicle is slow/stopped and not currently overrun or under immediate close blast.
                    int inboundGunners = CountActiveInboundEmplacementBots(vehPtr, vehPos, now, 45.0f, out float closestInboundDistSq);
                    if (inboundGunners >= 1)
                    {
                        if (closestInboundDistSq <= 14.0f * 14.0f)
                        {
                            AIVehicle waitAi = AiCore.GetOrCacheAIVehicle(veh, vehH);
                            if (waitAi != null && waitAi.resumeDriveTime < now + 2.5f)
                                waitAi.resumeDriveTime = now + 2.5f;
                        }
                        continue;
                    }

                    string targetFac = !string.IsNullOrEmpty(occupantFaction) ? occupantFaction : veh.GetVehicleFaction();
                    if (!string.IsNullOrEmpty(targetFac))
                    {
                        EvaluateEmplacementImmediateThreat(veh, mainTurret, vehPos, targetFac, out bool gunnerFlanked, out bool gunnerNearBlast, out _, out bool gunnerCloseOverrun);
                        if (!gunnerFlanked &&
                            !gunnerCloseOverrun &&
                            !gunnerNearBlast &&
                            !HasKnownEnemyClusterWithinRadius(vehPos, targetFac, 22.0f))
                        {
                            Soldier bestGunner = null;
                            float bestGunnerDistSq = 24.0f * 24.0f;
                            for (int s = 0; s < sqCount; s++)
                            {
                                ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                                if (!sqSnap.LeaderIsAlive ||
                                    sqSnap.UnitCount == 0 ||
                                    sqSnap.IsPlayerInSquad ||
                                    sqSnap.IsVehicleCrew ||
                                    AiCore.AreEnemyFactions(targetFac, sqSnap.Faction))
                                {
                                    continue;
                                }

                                Squad sq = sqSnap.Ref;
                                if (sq == null || sq.InChargeTime() || IsSquadActivelyRetreating(sqSnap.Ptr, now))
                                    continue;

                                if ((sqSnap.RefPos - vehPos).sqrMagnitude > 55.0f * 55.0f)
                                    continue;

                                _squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard sqWarnBb1C);
                                CountSquadEmplacementRoles(soldiers, in sqSnap, out int sqAlive1C, out int sqAt1C);

                                int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                                for (int uIdx = sqSnap.UnitStartIndex; uIdx < uEnd; uIdx++)
                                {
                                    ref AiCore.SoldierSnapshot uSnap = ref soldiers[uIdx];
                                    if (uSnap.IsOnVehicle || uSnap.IsPlayer || uSnap.HasSurrendered || uSnap.IsSquadLeader)
                                        continue;

                                    if (Mathf.Abs(vehPos.y - uSnap.Pos.y) > 3.5f)
                                        continue;

                                    float rawDistSq = (uSnap.Pos - vehPos).sqrMagnitude;
                                    if (rawDistSq >= bestGunnerDistSq)
                                        continue;

                                    if (_assignedEmplacementUntil.TryGetValue(uSnap.Ptr, out float aUntil))
                                    {
                                        if (now < aUntil)
                                            continue;
                                        ClearEmplacementAssignment(uSnap.Ptr, markUnreachable: true, 60.0f);
                                        continue;
                                    }

                                    if (_unreachableEmplacementUntil.TryGetValue(uSnap.Ptr, out float unUntil) && now < unUntil)
                                        continue;

                                    if (VehicleAndTurretPolicy.ShouldSkipUnreachableEmplacementByLocalShout(
                                            vehPtr,
                                            uSnap.Pos.x, uSnap.Pos.y, uSnap.Pos.z,
                                            now,
                                            sqWarnBb1C.UnreachableEmpVehPtr0, sqWarnBb1C.UnreachableEmpUntil0,
                                            sqWarnBb1C.UnreachableEmpWarnPos0.x, sqWarnBb1C.UnreachableEmpWarnPos0.y, sqWarnBb1C.UnreachableEmpWarnPos0.z,
                                            sqWarnBb1C.UnreachableEmpVehPtr1, sqWarnBb1C.UnreachableEmpUntil1,
                                            sqWarnBb1C.UnreachableEmpWarnPos1.x, sqWarnBb1C.UnreachableEmpWarnPos1.y, sqWarnBb1C.UnreachableEmpWarnPos1.z))
                                    {
                                        continue;
                                    }

                                    float roleMult1C = VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(
                                        isBailedCrew: false,
                                        isAntiTankGun: false,
                                        uSnap.IsMedic,
                                        false,
                                        uSnap.IsAntiTank,
                                        sqAlive1C,
                                        sqAt1C,
                                        out bool rejectByRole1C);
                                    if (rejectByRole1C || rawDistSq * roleMult1C >= bestGunnerDistSq)
                                        continue;

                                    Soldier u = uSnap.Ref;
                                    if (u == null || !AiCore.IsLocallyOwnedBot(u))
                                        continue;

                                    if (u.hasSyringe || u.IsRadioman() || u.isBleeding || u.dontLeaveVehicle || u.GetSuppressionValue() >= 25f)
                                        continue;

                                    if (u.aiController != null && u.aiController.HasEnemyAndCanFireAtHim && u.aiController.distFromTarget < 20.0f)
                                        continue;

                                    if (u.Params != null && (!u.Params.canMove || u.Params.neverLeaveVehicle))
                                        continue;

                                    bestGunnerDistSq = rawDistSq * roleMult1C;
                                    bestGunner = u;
                                }
                            }

                            if (bestGunner != null && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
                            {
                                _assignedEmplacementUntil[bestGunner.Pointer] = now + 15.0f;
                                _assignedEmplacementVehicle[bestGunner.Pointer] = vehPtr;
                                if (AiCore.TryGetSoldierHandles(bestGunner.Pointer, out var gH))
                                    gH.Stance.CombatCrouchLockUntil = 0f;
                                if (bestGunner.aiController != null)
                                    SetBotPose(bestGunner.aiController, bestGunner, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                                AiCore.AssignBotCoverOrDestination(bestGunner.aiController, bestGunner, veh.Cast<AiDestination>());
                                if (bestGunnerDistSq <= 14.0f * 14.0f)
                                {
                                    AIVehicle waitAi = AiCore.GetOrCacheAIVehicle(veh, vehH);
                                    if (waitAi != null && waitAi.resumeDriveTime < now + 3.0f)
                                        waitAi.resumeDriveTime = now + 3.0f;
                                }
                                StaticGunsStaffedCount++;
                                TrySayTacticalVoice(bestGunner, bestGunner.joinedSquad, VoiceManager.VoiceClip.illTakeHisSeat, 0.2f);
                                if (VisionConfig.DebugLogging.Value)
                                {
                                    AiCore.LogDebug("Emplacement", $"{targetFac} infantryman assigned to crew empty gunner seat on '{veh.name}' ({Mathf.Sqrt(bestGunnerDistSq):F0}m away).");
                                }
                            }
                        }
                    }
                    continue;
                }

                // Never assign regular foot soldiers to driverless movable vehicles (halftracks, trucks, jeeps, tanks) —
                // only staff true static guns/emplacements (`isStaticGun`) that have an open turret OR loader/assistant seat!
                if (!isStaticGun || !TryGetAvailableEmplacementOrTurretSeatIndex(veh, out _, out int openStaticSeats))
                    continue;

                // Count/expire inbound bots in O(K) over _assignedEmplacementVehicle instead of wrapping destinations!
                int inboundBotsCount = CountActiveInboundEmplacementBots(vehPtr, vehPos, now, 90.0f, out _);

                if (inboundBotsCount >= openStaticSeats)
                    continue;

                bool countedEval = false;
                ClassifyStaticEmplacementWeapon(veh, mainTurret, out bool isAntiTankGun, out bool atGunHasApOrHeat, out bool isMgGun);
                Soldier bestCandidate = null;
                float bestScoreDistSq = isAntiTankGun ? (85.0f * 85.0f) : (65.0f * 65.0f);
                float bestRealDistSq = 0f;
                bool canShoot360 = mainTurret.CanShoot360;
                Vector3 vehFwd = veh.transform.forward;
                bool staticInBunker = IsShelteredStaticBunker(veh, vehPos);
                bool playerOnThisStaticGun = isStaticGun && AiCore.IsAnyHumanPlayerInsideVehicle(veh);
                Squad staticSquadInside = playerOnThisStaticGun ? veh.GetSquadInside() : null;

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (!sqSnap.LeaderIsAlive || sqSnap.UnitCount == 0)
                        continue;

                    bool isPlayerJoiningEmplacement = false;
                    if (sqSnap.IsPlayerInSquad)
                    {
                        if (!playerOnThisStaticGun || sqSnap.Ref == null)
                            continue;

                        if (sqSnap.Ref.order == Order.defend &&
                            sqSnap.Ref.moveOrderPosition.sqrMagnitude > 0.1f &&
                            (vehPos - sqSnap.Ref.moveOrderPosition).sqrMagnitude > 35.0f * 35.0f)
                        {
                            continue;
                        }

                        bool playerFromSqOnGun = staticSquadInside != null && staticSquadInside.Pointer == sqSnap.Ptr;
                        if (!playerFromSqOnGun && veh.seats != null)
                        {
                            var seats = veh.seats;
                            int sLen = seats.Length;
                            for (int si = 0; si < sLen; si++)
                            {
                                Soldier occ = seats[si] != null ? seats[si].unitSet : null;
                                if (occ != null && AiCore.IsAnyHumanPlayerSoldier(occ) && occ.joinedSquad != null && occ.joinedSquad.Pointer == sqSnap.Ptr)
                                {
                                    playerFromSqOnGun = true;
                                    break;
                                }
                            }
                        }
                        if (!playerFromSqOnGun)
                            continue;
                        isPlayerJoiningEmplacement = true;
                    }
                    else if (sqSnap.RefOnPlane ||
                             sqSnap.LeaderOnGroundVehicle ||
                             (sqSnap.LeaderOnVehicle && !IsSoldierOnStaticEmplacement(sqSnap.Leader)))
                    {
                        continue;
                    }

                    // Never send a soldier to board a multi-seat gun that currently has a live enemy occupant!
                    if (occupantFaction != null && AiCore.AreEnemyFactions(occupantFaction, sqSnap.Faction))
                        continue;

                    Squad sq = sqSnap.Ref;
                    Soldier leader = sqSnap.Leader;
                    if (sq == null || leader == null)
                        continue;

                    bool isBailedCrew = sqSnap.IsVehicleCrew && !sq.SomeoneIsRepairing();
                    if (!isBailedCrew && (sq.InChargeTime() || IsSquadActivelyRetreating(sq.Pointer, now)))
                        continue;

                    bool isDefendingSquad = sq.order == Order.defend ||
                                            _garrisonAssignedObjectiveBySquad.ContainsKey(sqSnap.Ptr) ||
                                            (_squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard defBb) && defBb.IsDefendingObjective) ||
                                            IsSquadActivelyDefendingHeldObjective(sq, sqSnap.Faction);
                    bool emergencyAtGunCall = isAntiTankGun &&
                                              atGunHasApOrHeat &&
                                              !isPlayerJoiningEmplacement &&
                                              TryGetKnownEnemyArmorInEmplacementArc(vehPos, mainTurret, canShoot360, sqSnap.Faction, 360.0f, out _);
                    float empMult = GetFactionCommandProfile(sqSnap.Faction).EmplacementSearchMult;
                    float baseSquadReach = isPlayerJoiningEmplacement
                        ? 36.0f
                        : (isBailedCrew ? 75.0f : (emergencyAtGunCall ? 85.0f : (isDefendingSquad ? 55.0f : 42.0f)));
                    float maxSquadDist = isPlayerJoiningEmplacement ? 36.0f : (baseSquadReach * empMult);
                    if ((sqSnap.RefPos - vehPos).sqrMagnitude > maxSquadDist * maxSquadDist)
                        continue;

                    // Keep regular infantry squads tethered near their active squad order area so advancing squads
                    // never peel riflemen 50m+ backwards off an assault axis to chase distant rear bunkers,
                    // while allowing defenders up to 50m reach across their strongpoint's AT/AA/coastal/MG pits
                    // and emergency AT-gun crewing up to 85m when enemy armor enters the gun's arc!
                    if (!isPlayerJoiningEmplacement && !isBailedCrew && sq.order != Order.follow && sq.moveOrderPosition.sqrMagnitude > 0.1f)
                    {
                        float maxOrderOffset = emergencyAtGunCall
                            ? Mathf.Max(sq.moveOrderRadius + 55.0f, 85.0f)
                            : (isDefendingSquad
                                ? Mathf.Max(sq.moveOrderRadius + 36.0f, 52.0f)
                                : Mathf.Max(sq.moveOrderRadius + 22.0f, 34.0f));
                        if ((vehPos - sq.moveOrderPosition).sqrMagnitude > maxOrderOffset * maxOrderOffset)
                            continue;
                    }

                    if (!countedEval)
                    {
                        countedEval = true;
                        staticEvaluations++;
                    }

                    // Check symmetric close-flanker/blast hazard BEFORE computing threat direction!
                    EvaluateEmplacementImmediateThreat(veh, mainTurret, vehPos, sqSnap.Faction, out bool empFlanked, out bool empNearBlast, out _, out bool empCloseOverrun);
                    if (empFlanked || empCloseOverrun || (!staticInBunker && empNearBlast))
                        continue;

                    _squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard bb);
                    // Verify the turret can aim toward the squad's threat sector or enemy approach axis (fast blackboard lookup first!)
                    // Emergency AT-gun calls already verified enemy armor lies inside the gun's firing arc.
                    if (!canShoot360 && !isPlayerJoiningEmplacement && !emergencyAtGunCall)
                    {
                        Vector3 threatDir = (bb.HasActiveThreat &&
                                             bb.ThreatDirection.sqrMagnitude > 0.01f)
                            ? bb.ThreatDirection
                            : GetEffectiveThreatDirection(leader, sq, vehPos, vehFwd);

                        if (threatDir.sqrMagnitude > 0.01f)
                        {
                            Vector3 turretFwd = mainTurret.transform != null ? mainTurret.transform.forward : vehFwd;
                            Vector3 flatVehFwd = new Vector3(turretFwd.x, 0f, turretFwd.z);
                            Vector3 flatThreatDir = new Vector3(threatDir.x, 0f, threatDir.z);
                            float dotFwd = (flatVehFwd.sqrMagnitude > 0.001f && flatThreatDir.sqrMagnitude > 0.001f)
                                ? Vector3.Dot(flatVehFwd.normalized, flatThreatDir.normalized)
                                : 1.0f;
                            bool isDefBunkerMg = isMgGun && staticInBunker && isDefendingSquad;
                            if (!VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(
                                    isDefBunkerMg,
                                    dotFwd,
                                    !isDefBunkerMg && mainTurret.CanShootInDirection(threatDir, 1.8f),
                                    !isDefBunkerMg && mainTurret.IsPositionInDirection(threatDir)))
                            {
                                continue;
                            }
                        }
                    }

                    CountSquadEmplacementRoles(soldiers, in sqSnap, out int sqAliveEmp, out int sqAtEmp);
                    bool enemyArmorNear = emergencyAtGunCall || HasEnemyArmorWithinRadius(vehPos, sqSnap.Faction, 260.0f);
                    bool enemyInfNear = (bb.HasActiveThreat && !bb.ThreatIsArmor) || HasKnownEnemyClusterWithinRadius(vehPos, sqSnap.Faction, 180.0f);
                    float threatMult = VehicleAndTurretPolicy.ComputeEmplacementThreatScoreMultiplier(
                        isAntiTankGun,
                        atGunHasApOrHeat,
                        enemyArmorNear,
                        isMgGun,
                        enemyInfNear);
                    int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                    float maxSoldierDistSq = emergencyAtGunCall
                        ? (75.0f * 75.0f)
                        : ((isPlayerJoiningEmplacement || !isDefendingSquad)
                            ? (isBailedCrew ? (65.0f * 65.0f) : (32.0f * 32.0f))
                            : (50.0f * 50.0f));
                    float boardSuppCeiling = VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(staticInBunker, isDefendingSquad, emergencyAtGunCall);
                    for (int uIdx = sqSnap.UnitStartIndex; uIdx < uEnd; uIdx++)
                    {
                        ref AiCore.SoldierSnapshot uSnap = ref soldiers[uIdx];
                        if (uSnap.IsOnVehicle || uSnap.IsPlayer || uSnap.HasSurrendered)
                            continue;

                        // Avoid assigning ground infantry to unreachable rooftop/cliff emplacements (> 4.5m vertical delta)
                        if (Mathf.Abs(vehPos.y - uSnap.Pos.y) > 4.5f)
                            continue;

                        float rawDistSq = (uSnap.Pos - vehPos).sqrMagnitude;
                        if (rawDistSq > maxSoldierDistSq)
                            continue;

                        // Allow bailed-out vehicle crew leaders to crew static guns/artillery, but keep infantry Squad Leaders free
                        if (uSnap.IsSquadLeader && !isBailedCrew)
                            continue;

                        float roleMult = VehicleAndTurretPolicy.ComputeEmplacementRolePriorityMult(
                            isBailedCrew,
                            isAntiTankGun,
                            uSnap.IsMedic,
                            false,
                            uSnap.IsAntiTank,
                            sqAliveEmp,
                            sqAtEmp,
                            out bool rejectByRole);
                        if (rejectByRole)
                            continue;

                        float scoreDistSq = rawDistSq * roleMult * threatMult;
                        if (isPlayerJoiningEmplacement)
                            scoreDistSq *= 0.25f;
                        else if (!isBailedCrew && emergencyAtGunCall)
                            scoreDistSq *= 0.65f;

                        if (scoreDistSq >= bestScoreDistSq)
                            continue;

                        if (_assignedEmplacementUntil.TryGetValue(uSnap.Ptr, out float assignedUntil))
                        {
                            if (now < assignedUntil)
                                continue;
                            ClearEmplacementAssignment(uSnap.Ptr, markUnreachable: true, 90.0f);
                            continue;
                        }

                        if (_unreachableEmplacementUntil.TryGetValue(uSnap.Ptr, out float unreachableUntil) && now < unreachableUntil)
                            continue;

                        if (VehicleAndTurretPolicy.ShouldSkipUnreachableEmplacementByLocalShout(
                                vehPtr,
                                uSnap.Pos.x, uSnap.Pos.y, uSnap.Pos.z,
                                now,
                                bb.UnreachableEmpVehPtr0, bb.UnreachableEmpUntil0,
                                bb.UnreachableEmpWarnPos0.x, bb.UnreachableEmpWarnPos0.y, bb.UnreachableEmpWarnPos0.z,
                                bb.UnreachableEmpVehPtr1, bb.UnreachableEmpUntil1,
                                bb.UnreachableEmpWarnPos1.x, bb.UnreachableEmpWarnPos1.y, bb.UnreachableEmpWarnPos1.z))
                        {
                            continue;
                        }

                        Soldier u = uSnap.Ref;
                        if (u == null || !AiCore.IsLocallyOwnedBot(u))
                            continue;

                        if (u.hasSyringe || u.IsRadioman() || u.isBleeding || u.dontLeaveVehicle)
                            continue;

                        if (u.GetSuppressionValue() >= boardSuppCeiling ||
                            (u.aiController != null && u.aiController.HasEnemyAndCanFireAtHim && u.aiController.distFromTarget < 28f))
                        {
                            continue;
                        }

                        if (u.Params != null && (!u.Params.canMove || u.Params.neverLeaveVehicle))
                            continue;

                        bestScoreDistSq = scoreDistSq;
                        bestRealDistSq = rawDistSq;
                        bestCandidate = u;
                    }
                }

                if (bestCandidate != null)
                {
                    PrepareBotForEmplacementBoarding(bestCandidate);
                    AiDestination vehDest = veh.Cast<AiDestination>();
                    if (AiCore.AssignBotCoverOrDestination(bestCandidate.aiController, bestCandidate, vehDest))
                    {
                        float realDist = Mathf.Sqrt(bestRealDistSq);
                        _assignedEmplacementUntil[bestCandidate.Pointer] = now + Mathf.Clamp(16.0f + realDist * 0.25f, 18.0f, 28.0f);
                        _assignedEmplacementVehicle[bestCandidate.Pointer] = vehPtr;
                        if (bestCandidate.aiController != null)
                        {
                            SetBotPose(bestCandidate.aiController, bestCandidate, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                        }
                        StaticGunsStaffedCount++;
                        TrySayTacticalVoice(bestCandidate, bestCandidate.joinedSquad, VoiceManager.VoiceClip.illTakeHisSeat, 0.2f);
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug("Emplacement", $"{AiCore.GetCachedFaction(bestCandidate)} soldier assigned to crew emplacement seat ({realDist:F0}m away, openSeats:{openStaticSeats}).");
                        }
                    }
                }

                if (staticEvaluations >= 6)
                    break;
            }

            _emplacementScanCursor = (_emplacementScanCursor + stepsTaken) % vCount;
        }

        private static bool IsAnyHumanPlayerWithinRadius(
            AiCore.SoldierSnapshot[] soldiers,
            int soldierCount,
            Vector3 targetPos,
            float radius)
        {
            if (soldiers == null || soldierCount <= 0)
                return false;

            float rSq = radius * radius;
            for (int i = 0; i < soldierCount; i++)
            {
                if (soldiers[i].IsPlayer && (soldiers[i].Pos - targetPos).sqrMagnitude <= rSq)
                    return true;
            }
            return false;
        }

        private static string GetObjectiveDebugLabel(MissionObjective obj)
        {
            if (obj == null)
                return "unknown";
            string disp = obj.GetDisplayName();
            if (!string.IsNullOrWhiteSpace(disp))
                return disp;
            string raw = obj.objectiveName;
            if (!string.IsNullOrWhiteSpace(raw))
                return raw;
            Vector3 p = obj.GetTaskPosition();
            return $"({p.x:F0},{p.z:F0})";
        }

        internal static bool IsBotActivelyBoardingOrRepairingVehicle(Soldier soldier, Vehicle veh)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero || veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            IntPtr vehPtr = veh.Pointer;
            IntPtr sPtr = soldier.Pointer;
            if (_assignedEmplacementVehicle.TryGetValue(sPtr, out IntPtr assignedVehPtr) && assignedVehPtr == vehPtr)
                return true;

            if (AiCore.GetRawTargetDestinationPtr(soldier) == vehPtr)
                return true;

            bool hasHandles = AiCore.TryGetSoldierHandles(sPtr, out var sh);
            if (hasHandles &&
                AiCore.ResolveTargetDestination(sh) == AiCore.CachedDestKind.VehicleRepair &&
                sh.CachedRepairTask != null &&
                sh.CachedRepairTask.vehToRepair != null &&
                sh.CachedRepairTask.vehToRepair.Pointer == vehPtr)
            {
                return true;
            }

            Squad sq = hasHandles ? AiCore.GetCachedSquad(sh, Time.time) : soldier.joinedSquad;
            if (sq != null &&
                sq.Pointer != IntPtr.Zero &&
                _squadOrderedToVehicle.TryGetValue(sq.Pointer, out IntPtr sqVehPtr) &&
                sqVehPtr == vehPtr)
            {
                return true;
            }

            return false;
        }

        internal static bool IsActivelyHeadingToEmplacement(Soldier soldier, float now)
        {
            if (soldier == null)
                return false;

            IntPtr ptr = soldier.Pointer;
            if (!_assignedEmplacementUntil.TryGetValue(ptr, out float empUntil))
            {
                if (!soldier.IsOnVehicle() &&
                    !soldier.isBleeding &&
                    soldier.HasDestinationAssigned &&
                    soldier.targetDestination != null)
                {
                    Vehicle vanDestVeh = soldier.targetDestination.TryCast<Vehicle>();
                    if (AiCore.IsUnityAlive(vanDestVeh) &&
                        !vanDestVeh.IsLocked() &&
                        !vanDestVeh.IsCoverDestroyed() &&
                        !vanDestVeh.IsDisabled() &&
                        !vanDestVeh.CanBeRepaired() &&
                        vanDestVeh.HasSpace() &&
                        vanDestVeh.TryCast<MovableVehicle>() == null)
                    {
                        AiCore.VehicleFastHandles vanVh = AiCore.GetOrCreateVehicleHandles(vanDestVeh);
                        bool isStaticEmp = vanVh != null ? vanVh.IsStaticEmplacement : vanDestVeh.IsStatic();
                        string myFac = AiCore.TryGetSoldierHandles(ptr, out var vanSh)
                            ? AiCore.GetCachedFaction(vanSh, now)
                            : soldier.faction;
                        if (isStaticEmp &&
                            TryGetAvailableEmplacementOrTurretSeatIndex(vanDestVeh, out _, out _) &&
                            !HasHostileVehicleOccupant(vanDestVeh, myFac))
                        {
                            return true;
                        }
                    }
                }
                return false;
            }

            if (soldier.IsOnVehicle())
            {
                ClearEmplacementAssignment(ptr, markUnreachable: false);
                return false;
            }

            Squad sq = AiCore.TryGetSoldierHandles(ptr, out var empSh)
                ? AiCore.GetCachedSquad(empSh, now)
                : soldier.joinedSquad;
            bool skipUnreachableBlacklist = sq != null &&
                                            (_squadOrderedToVehicle.ContainsKey(sq.Pointer) ||
                                             AiCore.HasAnyHumanPlayerInSquad(sq));

            if (now >= empUntil)
            {
                ClearEmplacementAssignment(ptr, markUnreachable: !skipUnreachableBlacklist, 90.0f);
                return false;
            }

            if (!soldier.HasDestinationAssigned || soldier.targetDestination == null)
            {
                ClearEmplacementAssignment(ptr, markUnreachable: !skipUnreachableBlacklist, 45.0f);
                return false;
            }

            if (_assignedEmplacementVehicle.TryGetValue(ptr, out IntPtr expectedVehPtr) &&
                expectedVehPtr != IntPtr.Zero)
            {
                if (soldier.targetDestination.Pointer != expectedVehPtr)
                {
                    bool disruptedByThreat = empSh != null &&
                                             (soldier.GetSuppressionValue() >= 25f ||
                                              now < empSh.Vision.UnderFireUntil ||
                                              empSh.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex);
                    Vehicle disruptedVeh = disruptedByThreat &&
                                           AiCore.TryGetVehicleHandles(expectedVehPtr, out var expVh)
                        ? expVh.Ref
                        : null;
                    if (disruptedByThreat &&
                        AiCore.IsUnityAlive(disruptedVeh) &&
                        disruptedVeh.IsStatic() &&
                        disruptedVeh.TryCast<MovableVehicle>() == null)
                    {
                        empSh.PendingEmplacementPtr = expectedVehPtr;
                        empSh.PendingEmplacementUntil = now + 22.0f;
                        ClearEmplacementAssignment(ptr, markUnreachable: false);
                        return false;
                    }
                    ClearEmplacementAssignment(ptr, markUnreachable: !skipUnreachableBlacklist, 45.0f);
                    return false;
                }

                Vehicle destVeh = AiCore.TryGetVehicleHandles(expectedVehPtr, out AiCore.VehicleFastHandles tVh) && tVh.Ref != null
                    ? tVh.Ref
                    : soldier.targetDestination.TryCast<Vehicle>();
                if (!AiCore.IsUnityAlive(destVeh) ||
                    destVeh.IsLocked() ||
                    destVeh.IsCoverDestroyed() ||
                    destVeh.IsDisabled() ||
                    destVeh.CanBeRepaired() ||
                    !destVeh.HasSpace() ||
                    (destVeh.TryCast<MovableVehicle>() == null && !TryGetAvailableEmplacementOrTurretSeatIndex(destVeh, out _, out _)) ||
                    (!skipUnreachableBlacklist && destVeh.TryCast<MovableVehicle>() != null && !TryGetAvailableTurretSeatIndex(destVeh, out _)) ||
                    HasHostileVehicleOccupant(destVeh, empSh != null ? AiCore.GetCachedFaction(empSh, now) : soldier.faction))
                {
                    soldier.CoverPosition(null);
                    ClearEmplacementAssignment(ptr, markUnreachable: false);
                    return false;
                }
            }

            return true;
        }

        private static void CountSquadEmplacementRoles(
            AiCore.SoldierSnapshot[] soldiers,
            in AiCore.SquadSnapshot sqSnap,
            out int aliveCount,
            out int atCount)
        {
            aliveCount = 0;
            atCount = 0;
            int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
            for (int i = sqSnap.UnitStartIndex; i < uEnd; i++)
            {
                if (soldiers[i].HasSurrendered)
                    continue;
                aliveCount++;
                if (soldiers[i].IsAntiTank)
                    atCount++;
            }
        }

        private static void RecordSquadUnreachableEmplacementShout(IntPtr soldierPtr, IntPtr vehPtr, float now, float cooldownSeconds)
        {
            if (soldierPtr == IntPtr.Zero || vehPtr == IntPtr.Zero || cooldownSeconds <= 0f)
                return;

            if (!AiCore.TryGetSoldierHandles(soldierPtr, out AiCore.SoldierFastHandles sh) ||
                !AiCore.IsUnityAlive(sh.Ref) ||
                !sh.Ref.IsAlive ||
                sh.Ref.IsOnVehicle())
            {
                return;
            }

            Squad sq = AiCore.GetCachedSquad(sh, now);
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return;

            Vector3 shoutPos = sh.Tr != null ? sh.Tr.position : sh.Ref.transform.position;
            _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard sb);
            float expire = now + cooldownSeconds;
            if (sb.UnreachableEmpVehPtr0 == vehPtr || (sb.UnreachableEmpVehPtr1 != vehPtr && now >= sb.UnreachableEmpUntil0))
            {
                sb.UnreachableEmpVehPtr0 = vehPtr;
                sb.UnreachableEmpUntil0 = expire;
                sb.UnreachableEmpWarnPos0 = shoutPos;
            }
            else if (sb.UnreachableEmpVehPtr1 == vehPtr || now >= sb.UnreachableEmpUntil1 || sb.UnreachableEmpUntil1 <= sb.UnreachableEmpUntil0)
            {
                sb.UnreachableEmpVehPtr1 = vehPtr;
                sb.UnreachableEmpUntil1 = expire;
                sb.UnreachableEmpWarnPos1 = shoutPos;
            }
            else
            {
                sb.UnreachableEmpVehPtr0 = vehPtr;
                sb.UnreachableEmpUntil0 = expire;
                sb.UnreachableEmpWarnPos0 = shoutPos;
            }

            _squadBlackboards[sq.Pointer] = sb;
        }

        private static void ClearEmplacementAssignment(IntPtr soldierPtr, bool markUnreachable, float cooldownSeconds = 120.0f)
        {
            if (soldierPtr == IntPtr.Zero)
                return;
            _assignedEmplacementVehicle.TryGetValue(soldierPtr, out IntPtr prevVehPtr);
            _assignedEmplacementUntil.Remove(soldierPtr);
            _assignedEmplacementVehicle.Remove(soldierPtr);
            if (markUnreachable)
            {
                float now = Time.time;
                _unreachableEmplacementUntil[soldierPtr] = now + cooldownSeconds;
                RecordSquadUnreachableEmplacementShout(soldierPtr, prevVehPtr, now, cooldownSeconds);
            }
        }

        internal static void MarkVehicleUnreachableForBotAndSquad(Soldier soldier, Vehicle veh, float cooldownSeconds = 120.0f)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return;

            ClearEmplacementAssignment(soldier.Pointer, markUnreachable: true, cooldownSeconds);
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return;

            RecordSquadUnreachableEmplacementShout(soldier.Pointer, veh.Pointer, Time.time, cooldownSeconds);
            var nonReach = soldier.nonReachableCovers;
            if (nonReach != null)
            {
                AiDestination vehDest = veh.Cast<AiDestination>();
                if (vehDest != null && !nonReach.Contains(vehDest))
                {
                    if (nonReach.Count >= 30)
                        nonReach.RemoveAt(0);
                    nonReach.Add(vehDest);
                }
            }
        }

        private static int CountActiveInboundEmplacementBots(
            IntPtr vehPtr,
            Vector3 vehPos,
            float now,
            float unreachableCooldownSeconds,
            out float closestInboundDistSq)
        {
            int inboundCount = 0;
            closestInboundDistSq = float.MaxValue;
            if (_assignedEmplacementVehicle.Count == 0 || vehPtr == IntPtr.Zero)
                return 0;

            _reusableExpiredEmplacementBots.Clear();
            foreach (var kvp in _assignedEmplacementVehicle)
            {
                if (kvp.Value != vehPtr)
                    continue;

                IntPtr botPtr = kvp.Key;
                if (!AiCore.TryGetSoldierHandles(botPtr, out AiCore.SoldierFastHandles bHandles) ||
                    !bHandles.Ref.IsAlive ||
                    bHandles.Ref.IsOnVehicle())
                {
                    _reusableExpiredEmplacementBots.Add(botPtr);
                    continue;
                }

                if (_assignedEmplacementUntil.TryGetValue(botPtr, out float claimUntil) && now >= claimUntil)
                {
                    bHandles.Ref.CoverPosition(null);
                    _reusableExpiredEmplacementBots.Add(botPtr);
                    continue;
                }

                if (!bHandles.Ref.HasDestinationAssigned ||
                    AiCore.ResolveTargetDestination(bHandles) == AiCore.CachedDestKind.None ||
                    bHandles.CachedDestPtr != vehPtr)
                {
                    _reusableExpiredEmplacementBots.Add(botPtr);
                    continue;
                }

                if (bHandles.Ref.HasSurrended() || bHandles.Ref.isBleeding)
                    continue;

                inboundCount++;
                if (bHandles.Tr != null)
                {
                    float dSq = (bHandles.Tr.position - vehPos).sqrMagnitude;
                    if (dSq < closestInboundDistSq)
                        closestInboundDistSq = dSq;
                }
            }

            for (int eIdx = 0; eIdx < _reusableExpiredEmplacementBots.Count; eIdx++)
            {
                ClearEmplacementAssignment(_reusableExpiredEmplacementBots[eIdx], markUnreachable: true, unreachableCooldownSeconds);
            }
            _reusableExpiredEmplacementBots.Clear();
            return inboundCount;
        }

        private static void ClassifyStaticEmplacementWeapon(
            Vehicle veh,
            Turret mainTurret,
            out bool isAntiTankGun,
            out bool hasApOrHeatAmmo,
            out bool isMgOrAntiInfantryGun)
        {
            isAntiTankGun = false;
            hasApOrHeatAmmo = false;
            isMgOrAntiInfantryGun = false;
            if (veh == null || mainTurret == null)
                return;

            AiCore.TurretFastTraits traits = AiCore.GetCachedTurretTraits(mainTurret);
            if (traits.IsIndirectOrArty)
                return;

            TurretGun tg = mainTurret.TryCast<TurretGun>();
            if (tg == null || tg.weapons == null)
                return;

            InventoryManager inv = veh.GetInventory();
            var weapons = tg.weapons;
            for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
            {
                TurretWeapon w = weapons[wIdx];
                if (w == null || w.ammos == null)
                    continue;

                bool refreshedInv = false;
                bool isRapidFire = !w.IsLowFireRate();
                var ammos = w.ammos;
                for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                {
                    BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                    if (bd == null)
                        continue;

                    bool hasAmmo = HasTurretWeaponAmmoInSlot(w, aIdx, inv, ref refreshedInv);
                    if (bd.caliber >= 25.0f &&
                        (!traits.IsAA || bd.caliber >= 37.0f) &&
                        !IsTrueHeOrAntiInfantryRound(bd))
                    {
                        isAntiTankGun = true;
                        if (hasAmmo)
                            hasApOrHeatAmmo = true;
                    }
                    else if (hasAmmo && (isRapidFire && bd.caliber < 20.0f || (!isAntiTankGun && IsTrueHeOrAntiInfantryRound(bd))))
                    {
                        isMgOrAntiInfantryGun = true;
                    }
                }
            }

            if (isAntiTankGun)
                isMgOrAntiInfantryGun = false;
        }

        private static bool HasEnemyArmorWithinRadius(Vector3 pos, string friendlyFaction, float radius)
        {
            if (string.IsNullOrEmpty(friendlyFaction))
                return false;

            float rSq = radius * radius;
            int gvCount = _activeGroundVehicles.Count;
            for (int i = 0; i < gvCount; i++)
            {
                ActiveGroundVehicleInfo gv = _activeGroundVehicles[i];
                if (!gv.IsCombatArmored || gv.VehPtr == IntPtr.Zero || !AiCore.IsUnityAlive(gv.Veh))
                    continue;
                if (AiCore.AreSameSideFactions(friendlyFaction, gv.Faction))
                    continue;
                if ((gv.Position - pos).sqrMagnitude <= rSq && (gv.IsTank || GetVehicleMaxHullArmorMm(gv.Veh) >= 12.0f))
                    return true;
            }
            return false;
        }

        private static bool HasAnyLivingVehicleOccupant(Vehicle veh)
        {
            if (veh == null || veh.seats == null)
                return false;
            var seats = veh.seats;
            for (int i = 0; i < seats.Length; i++)
            {
                Seats s = seats[i];
                if (s != null && s.hasUnitSet && s.unitSet != null && s.unitSet.IsAlive)
                    return true;
            }
            return false;
        }

        private static bool _isModSettingVehiclePose;

        internal static void TryUpdateOpenMountGunnerDucking(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (soldier == null || h == null || !AiCore.IsLocallyOwnedBot(h) ||
                soldier.IsEnteringVehicle || soldier.IsExitingFromVehicle())
            {
                return;
            }

            if (now < h.NextVehicleCrouchEvalTime && now >= h.NextVehicleCrouchEvalTime - 2.0f)
                return;
            h.NextVehicleCrouchEvalTime = now + 0.35f;

            Seats seat = soldier.currentVehicleSeat;
            if (seat == null || seat.seat == null || !seat.seat.canCrouch)
                return;

            Vehicle seatVeh = seat.seatVehicle ?? soldier.GetCurrentVehicle();
            bool isDriverSeat = AiCore.IsVehicleDriverSeat(seatVeh, seat);
            bool isOpenExposed = seat.showUnitSet;
            bool isCrouched = soldier.m_pose == SoldierPose.Crouch;
            float supp = AiCore.GetSuppressionFast(soldier);
            bool closeFireNoReturn = now < h.Vision.UnderFireUntil && (h.Ai == null || !h.Ai.HasEnemyAndCanFireAtHim);
            float jitter01 = (AiCore.GetDeterministicHash(h.Ptr, 71) & 63) / 63.0f;

            if (VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                    true,
                    isDriverSeat,
                    isOpenExposed,
                    isCrouched,
                    supp,
                    closeFireNoReturn,
                    now,
                    h.VehicleCrouchDwellUntil,
                    jitter01,
                    out bool desiredStanding,
                    out float nextDwell))
            {
                if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.60f))
                {
                    h.VehicleCrouchDwellUntil = desiredStanding ? 0f : (now + nextDwell);
                    _isModSettingVehiclePose = true;
                    try
                    {
                        soldier.SetPoseVehicle(desiredStanding);
                    }
                    finally
                    {
                        _isModSettingVehiclePose = false;
                    }
                }
            }
        }

        internal static bool TryResumePendingEmplacement(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (h == null || h.PendingEmplacementPtr == IntPtr.Zero || soldier == null)
                return false;

            if (now > h.PendingEmplacementUntil || AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                !soldier.IsAlive || soldier.IsInjured || soldier.HasSurrended())
            {
                h.PendingEmplacementPtr = IntPtr.Zero;
                h.PendingEmplacementUntil = 0f;
                return false;
            }

            bool isCalm = soldier.GetSuppressionValue() < 22f &&
                          !soldier.isBleeding &&
                          now >= h.Vision.UnderFireUntil &&
                          (h.Ai == null || !h.Ai.HasEnemyAndCanFireAtHim);
            if (!isCalm)
                return false;

            IntPtr empPtr = h.PendingEmplacementPtr;
            Vehicle veh = AiCore.TryGetVehicleHandles(empPtr, out var vh) ? vh.Ref : null;
            if (!AiCore.IsUnityAlive(veh) ||
                veh.IsDisabled() ||
                veh.IsLocked() ||
                veh.IsCoverDestroyed() ||
                !veh.IsStatic() ||
                veh.transform == null)
            {
                h.PendingEmplacementPtr = IntPtr.Zero;
                h.PendingEmplacementUntil = 0f;
                return false;
            }

            string myFac = AiCore.GetCachedFaction(h, now);
            Vector3 vehPos = veh.transform.position;
            Vector3 myPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.FastGetPosition(h.Tr) : soldier.transform.position;
            float dist = Vector3.Distance(myPos, vehPos);
            Turret mainTurret = veh.MainTurretSeat != null ? veh.MainTurretSeat.connectedTurret : veh.GetMainTurret(false);

            bool gunEmpty = !HasAnyLivingVehicleOccupant(veh) &&
                            !HasHostileVehicleOccupant(veh, myFac) &&
                            TryGetAvailableEmplacementOrTurretSeatIndex(veh, out _, out int openSeats) &&
                            openSeats > 0 &&
                            CountActiveInboundEmplacementBots(empPtr, vehPos, now, 90.0f, out _) == 0;

            bool gunReachableAndSafe = false;
            if (gunEmpty &&
                Mathf.Abs(vehPos.y - myPos.y) <= 4.5f &&
                HasAnyEmplacementTurretAmmo(veh, mainTurret))
            {
                bool resumeInBunker = IsShelteredStaticBunker(veh, vehPos);
                EvaluateEmplacementImmediateThreat(veh, mainTurret, vehPos, myFac, out bool empFlanked, out bool empNearBlast, out _, out bool empCloseOverrun);
                gunReachableAndSafe = !empFlanked && !empCloseOverrun && (resumeInBunker || !empNearBlast);
            }

            if (!VehicleAndTurretPolicy.ShouldResumePendingEmplacement(
                    true,
                    now,
                    h.PendingEmplacementUntil,
                    gunEmpty,
                    gunReachableAndSafe,
                    true,
                    dist))
            {
                h.PendingEmplacementPtr = IntPtr.Zero;
                h.PendingEmplacementUntil = 0f;
                return false;
            }

            PrepareBotForEmplacementBoarding(soldier);
            bool assignedResume = AiCore.AssignBotCoverOrDestination(h.Ai, soldier, veh.Cast<AiDestination>());
            h.PendingEmplacementPtr = IntPtr.Zero;
            h.PendingEmplacementUntil = 0f;
            if (!assignedResume)
                return false;
            _assignedEmplacementUntil[h.Ptr] = now + 18.0f;
            _assignedEmplacementVehicle[h.Ptr] = empPtr;
            if (h.Ai != null)
                SetBotPose(h.Ai, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
            StaticGunsStaffedCount++;
            return true;
        }

        private static bool TryGetKnownEnemyArmorInEmplacementArc(
            Vector3 gunPos,
            Turret mainTurret,
            bool canShoot360,
            string friendlyFaction,
            float maxRange,
            out Vector3 armorDir)
        {
            armorDir = Vector3.zero;
            if (string.IsNullOrEmpty(friendlyFaction) || mainTurret == null)
                return false;

            float maxRangeSq = maxRange * maxRange;
            int count = _knownEnemyClusters.Count;
            for (int c = 0; c < count; c++)
            {
                KnownEnemyCluster cluster = _knownEnemyClusters[c];
                if (cluster.VehicleTarget == null || !AiCore.AreEnemyFactions(friendlyFaction, cluster.Faction))
                    continue;

                Vehicle enemyVeh = cluster.VehicleTarget.TryCast<Vehicle>();
                if (enemyVeh == null ||
                    enemyVeh.Pointer == IntPtr.Zero ||
                    enemyVeh.transform == null ||
                    enemyVeh.IsAirVehicle() ||
                    !enemyVeh.IsWheeledVehicleOrTank() ||
                    !enemyVeh.CanFight() ||
                    GetVehicleMaxHullArmorMm(enemyVeh) < 12.0f)
                {
                    continue;
                }

                Vector3 toArmor = enemyVeh.transform.position - gunPos;
                float dSq = toArmor.sqrMagnitude;
                if (dSq < 16.0f || dSq > maxRangeSq)
                    continue;

                Vector3 dir = toArmor / Mathf.Sqrt(dSq);
                if (!canShoot360 && !mainTurret.IsPositionInDirection(dir))
                    continue;

                armorDir = dir;
                return true;
            }

            return false;
        }

        private static bool HasKnownEnemyClusterWithinRadius(Vector3 pos, string friendlyFaction, float radius)
        {
            if (string.IsNullOrEmpty(friendlyFaction))
                return false;

            float rSq = radius * radius;
            for (int c = 0; c < _knownEnemyClusters.Count; c++)
            {
                if (!AiCore.AreSameSideFactions(_knownEnemyClusters[c].Faction, friendlyFaction) &&
                    (_knownEnemyClusters[c].Position - pos).sqrMagnitude <= rSq)
                {
                    return true;
                }
            }
            return false;
        }

        private static void EvaluateEmplacementImmediateThreat(
            Vehicle veh,
            Turret mainTurret,
            Vector3 vehPos,
            string friendlyFaction,
            out bool flankedBlindSpot,
            out bool nearBlast,
            out bool enemyInFiringSector,
            out bool closeOverrunOutOfReach)
        {
            flankedBlindSpot = false;
            nearBlast = false;
            enemyInFiringSector = false;
            closeOverrunOutOfReach = false;

            if (veh == null || mainTurret == null || string.IsNullOrEmpty(friendlyFaction))
                return;

            RefreshCombinedArmsIntelIfNeeded();

            bool canShoot360 = mainTurret.CanShoot360;
            for (int c = 0; c < _knownEnemyClusters.Count; c++)
            {
                var cluster = _knownEnemyClusters[c];
                if (!AiCore.AreEnemyFactions(friendlyFaction, cluster.Faction))
                    continue;

                Vector3 toEnemy = cluster.Position - vehPos;
                float dSq = toEnemy.sqrMagnitude;
                bool inArc = canShoot360 || (dSq > 0.25f && mainTurret.IsPositionInDirection(toEnemy / Mathf.Sqrt(dSq)));

                if (!canShoot360 && !inArc && dSq <= 22.0f * 22.0f)
                    flankedBlindSpot = true;
                if (inArc && dSq <= 155.0f * 155.0f)
                    enemyInFiringSector = true;
            }

            if (!flankedBlindSpot || !closeOverrunOutOfReach)
            {
                AiCore.EnsureWorldSnapshot();
                TurretGun mainGun = mainTurret.TryCast<TurretGun>();
                TurretWeapon selWep = mainGun != null ? mainGun.selectedWeapon : null;
                bool gunReloading = selWep != null && selWep.IsReloading();
                Vector3 gunFwd = mainTurret.GetFireDir();
                int solCount = AiCore.WorldSoldierCount;
                var soldiers = AiCore.WorldSoldiers;
                const float maxFlankSq = 18.0f * 18.0f;
                const float closeOverrunSq = 15.0f * 15.0f;
                const float stormSq = 8.5f * 8.5f;

                for (int j = 0; j < solCount; j++)
                {
                    ref AiCore.SoldierSnapshot sol = ref soldiers[j];
                    if (sol.HasSurrendered || sol.IsInjured || !AiCore.AreEnemyFactions(friendlyFaction, sol.Faction))
                        continue;

                    Vector3 toEnemy = sol.Pos - vehPos;
                    if (Mathf.Abs(toEnemy.y) > 6.0f)
                        continue;

                    float dSq = toEnemy.sqrMagnitude;
                    if (dSq > maxFlankSq)
                        continue;

                    if (!closeOverrunOutOfReach && dSq <= closeOverrunSq && !mainTurret.CanAimAt(sol.Pos))
                        closeOverrunOutOfReach = true;

                    if (!flankedBlindSpot)
                    {
                        bool inArc = canShoot360 || (dSq > 0.25f && mainTurret.IsPositionInDirection(toEnemy / Mathf.Sqrt(dSq)));
                        if (!canShoot360 && !inArc)
                        {
                            flankedBlindSpot = true;
                        }
                        else if (dSq <= stormSq && (gunReloading || Vector3.Angle(gunFwd, toEnemy) > 55.0f))
                        {
                            flankedBlindSpot = true;
                        }
                    }

                    if (flankedBlindSpot && closeOverrunOutOfReach)
                        break;
                }
            }

            bool inConcreteBunker = IsShelteredStaticBunker(veh, vehPos);
            nearBlast = VisionPatches.TryGetNearestRecentExplosion(vehPos, inConcreteBunker ? 6.5f : 13.5f, 2.5f, out _, out _);
        }

        internal static void TryReleaseStaleStaticEmplacementCrew(
            Vehicle veh,
            Turret mainTurret,
            Vector3 vehPos,
            bool hasAmmo,
            float now,
            AiCore.SquadSnapshot[] squads,
            int sqCount)
        {
            if (veh == null || mainTurret == null || veh.seats == null)
                return;

            var seats = veh.seats;
            int seatCount = seats.Length;
            Soldier firstOcc = null;
            for (int i = 0; i < seatCount; i++)
            {
                Seats s = seats[i];
                Soldier occ = s != null ? s.unitSet : null;
                if (occ != null && occ.IsAlive && AiCore.IsLocallyOwnedBot(occ))
                {
                    firstOcc = occ;
                    break;
                }
            }

            if (firstOcc == null)
                return;

            string occFaction = AiCore.GetCachedFaction(firstOcc);
            if (string.IsNullOrEmpty(occFaction))
                return;

            // If an unmodded Co-op client stands right next to a full bot-manned static gun facing it,
            // politely dismount one locally-owned bot so the vanilla client gets the [F] Enter prompt.
            if (!AiCore.IsAnyHumanPlayerInsideVehicle(veh) && !veh.HasSpace() && AiCore.IsInMultiplayerRoom())
            {
                var soldiers = AiCore.WorldSoldiers;
                int solCount = AiCore.WorldSoldierCount;
                for (int si = 0; si < solCount; si++)
                {
                    ref AiCore.SoldierSnapshot ss = ref soldiers[si];
                    if (!ss.IsPlayer ||
                        ss.IsOnVehicle ||
                        ss.Ref == null ||
                        ss.Ref.Pointer == IntPtr.Zero ||
                        ss.Ref.transform == null ||
                        AiCore.AreEnemyFactions(occFaction, ss.Faction))
                    {
                        continue;
                    }

                    Vector3 diff = vehPos - ss.Pos;
                    if (diff.sqrMagnitude > 2.2f * 2.2f)
                        continue;

                    if (AiCore.IsPlayerRunningBattleHardened(ss.Ref))
                        continue;

                    diff.y = 0f;
                    Vector3 pFwd = ss.Ref.transform.forward;
                    pFwd.y = 0f;
                    if (diff.sqrMagnitude > 0.01f &&
                        pFwd.sqrMagnitude > 0.01f &&
                        Vector3.Dot(diff.normalized, pFwd.normalized) < 0.55f)
                    {
                        continue;
                    }

                    Seats mtSeat = veh.MainTurretSeat;
                    Soldier mtOcc = mtSeat != null ? mtSeat.unitSet : null;
                    Soldier yieldBot = (mtOcc != null && mtOcc.IsAlive && AiCore.IsLocallyOwnedBot(mtOcc))
                        ? mtOcc
                        : firstOcc;
                    try
                    {
                        bool preserveStaticBinding = yieldBot.dontLeaveVehicle && !veh.IsLocked() && !veh.IsDisabled() && !veh.IsCoverDestroyed();
                        if (preserveStaticBinding)
                        {
                            ClearEmplacementAssignment(yieldBot.Pointer, markUnreachable: false);
                            if (AiCore.GetRawTargetDestinationPtr(yieldBot) != veh.Pointer)
                                yieldBot.CoverPosition(veh.Cast<AiDestination>());
                            yieldBot.leftEmplacementTime = now;
                            if (AiCore.TryGetSoldierHandles(yieldBot.Pointer, out AiCore.SoldierFastHandles ydh))
                            {
                                ydh.DisplacedByHumanUntil = now + 4.0f;
                                ydh.DisplacedFromVehiclePtr = veh.Pointer;
                            }
                            if (yieldBot.IsOnVehicle())
                            {
                                BotActionTrace.RecordEvent(yieldBot, BotTraceEventKind.EmplacementBail, "vanilla_client_yield_keep");
                                veh.GetOffVehicle(yieldBot);
                            }
                        }
                        else
                        {
                            ClearEmplacementAssignment(yieldBot.Pointer, markUnreachable: true, 22.0f);
                            if (yieldBot.dontLeaveVehicle)
                                yieldBot.dontLeaveVehicle = false;
                            yieldBot.CoverPosition(null);
                            if (yieldBot.IsOnVehicle())
                            {
                                BotActionTrace.RecordEvent(yieldBot, BotTraceEventKind.EmplacementBail, "vanilla_client_yield");
                                veh.GetOffVehicle(yieldBot);
                            }
                        }
                    }
                    catch { }
                    return;
                }
            }

            EvaluateEmplacementImmediateThreat(
                veh,
                mainTurret,
                vehPos,
                occFaction,
                out bool flankedBlindSpot,
                out bool nearBlast,
                out bool enemyInFiringSector,
                out bool closeOverrunOutOfReach);

            bool outOfAmmo = !hasAmmo;
            bool weaponDisabledOrDestroyed = veh.IsDisabled() || veh.IsCoverDestroyed();
            bool hasLiveTarget = veh.CurrentVisibleTarget != null && veh.CurrentVisibleTarget.Pointer != IntPtr.Zero;

            bool anyFriendlySquadNear = false;
            if (!hasLiveTarget && !enemyInFiringSector && !outOfAmmo && !flankedBlindSpot && !closeOverrunOutOfReach)
            {
                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.IsVehicleCrew ||
                        !sqSnap.LeaderIsAlive ||
                        AiCore.AreEnemyFactions(occFaction, sqSnap.Faction))
                    {
                        continue;
                    }

                    if ((sqSnap.RefPos - vehPos).sqrMagnitude <= 72.0f * 72.0f)
                    {
                        anyFriendlySquadNear = true;
                        break;
                    }
                }
            }

            bool inConcreteBunker = IsShelteredStaticBunker(veh, vehPos);

            for (int i = 0; i < seatCount; i++)
            {
                Seats s = seats[i];
                Soldier occ = s != null ? s.unitSet : null;
                if (occ == null || !occ.IsAlive || !AiCore.IsLocallyOwnedBot(occ))
                    continue;

                var occParams = occ.Params;
                bool canMoveParam = occParams == null || occParams.canMove;
                bool hasNeverLeaveParam = occParams != null && occParams.neverLeaveVehicle;
                bool isMissionBoundCrew = occ.dontLeaveVehicle;

                float occSupp = occ.GetSuppressionValue();
                bool selfPreservationBail = occ.isBleeding ||
                                            (!inConcreteBunker && nearBlast) ||
                                            (!inConcreteBunker && s.showUnitSet && (occSupp >= 62f || (occSupp >= 45f && !hasLiveTarget)));

                bool soldierSquadMovedOn = false;
                if (!isMissionBoundCrew && !hasLiveTarget && !enemyInFiringSector && !selfPreservationBail && !flankedBlindSpot && !closeOverrunOutOfReach && !outOfAmmo)
                {
                    Squad sq = occ.joinedSquad;
                    Soldier leader = sq != null ? sq.Leader : null;
                    if (leader != null &&
                        leader.IsAlive &&
                        leader.Pointer != occ.Pointer &&
                        !leader.IsOnVehicle() &&
                        leader.transform != null)
                    {
                        float leaderDistSq = (leader.transform.position - vehPos).sqrMagnitude;
                        if (leaderDistSq > 68.0f * 68.0f)
                        {
                            soldierSquadMovedOn = true;
                        }
                        else if (sq.currentTask != null &&
                                 leaderDistSq > 48.0f * 48.0f &&
                                 (sq.currentTask.GetTaskDestination() - vehPos).sqrMagnitude > 95.0f * 95.0f)
                        {
                            soldierSquadMovedOn = true;
                        }
                    }
                    else if (sq != null &&
                             leader != null &&
                             leader.Pointer == occ.Pointer &&
                             sq.order != Order.defend &&
                             sq.currentTask != null &&
                             (sq.currentTask.GetTaskDestination() - vehPos).sqrMagnitude > 105.0f * 105.0f)
                    {
                        soldierSquadMovedOn = true;
                    }
                }

                StaticEmplacementDismountAction action = VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(
                    isMissionBoundCrew: isMissionBoundCrew,
                    hasNeverLeaveParam: hasNeverLeaveParam,
                    canMoveParam: canMoveParam,
                    weaponDisabledOrDestroyed: weaponDisabledOrDestroyed,
                    outOfAmmo: outOfAmmo,
                    isBleeding: occ.isBleeding,
                    nearBlast: nearBlast,
                    inConcreteBunker: inConcreteBunker,
                    exposedSeat: s.showUnitSet,
                    suppression: occSupp,
                    hasLiveTarget: hasLiveTarget,
                    flankedBlindSpot: flankedBlindSpot,
                    closeOverrunOutOfReach: closeOverrunOutOfReach,
                    enemyInFiringSector: enemyInFiringSector,
                    anyFriendlySquadNear: anyFriendlySquadNear,
                    soldierSquadMovedOn: soldierSquadMovedOn);

                if (action == StaticEmplacementDismountAction.Stay)
                    continue;

                try
                {
                    if (action == StaticEmplacementDismountAction.TemporaryStepOff)
                    {
                        if (flankedBlindSpot || closeOverrunOutOfReach)
                        {
                            float hazardCd = VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(true, nearBlast, inConcreteBunker);
                            if (hazardCd > 0f)
                            {
                                AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(veh);
                                if (vehH != null && vehH.EmplacementHazardCooldownUntil < now + hazardCd)
                                    vehH.EmplacementHazardCooldownUntil = now + hazardCd;
                            }
                        }

                        if (veh.IsLocked())
                        {
                            MarkVehicleUnreachableForBotAndSquad(occ, veh, 120.0f);
                            occ.dontLeaveVehicle = false;
                            occ.CoverPosition(null);
                        }
                        else
                        {
                            ClearEmplacementAssignment(occ.Pointer, markUnreachable: false);
                            if (AiCore.GetRawTargetDestinationPtr(occ) != veh.Pointer)
                                occ.CoverPosition(veh.Cast<AiDestination>());
                        }
                        occ.leftEmplacementTime = now;
                        if (occ.IsOnVehicle())
                        {
                            string tempReason = occ.isBleeding ? "crew_temp_bleed" : "crew_temp_close_enemy";
                            BotActionTrace.RecordEvent(occ, BotTraceEventKind.EmplacementBail, tempReason);
                            veh.GetOffVehicle(occ);
                        }

                        if (occ.aiController != null)
                        {
                            SetBotPose(occ.aiController, occ, SoldierPose.Crouch, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                        }

                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug("Emplacement", $"{occFaction} mission static crew stepped off temporarily ({(occ.isBleeding ? "bleed" : "close_enemy")}).", 4.0f);
                        }
                        continue;
                    }

                    if (selfPreservationBail || flankedBlindSpot || closeOverrunOutOfReach)
                    {
                        float hazardCd = VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(
                            flankedBlindSpot || closeOverrunOutOfReach,
                            nearBlast,
                            inConcreteBunker);
                        if (hazardCd > 0f)
                        {
                            AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(veh);
                            if (vehH != null && vehH.EmplacementHazardCooldownUntil < now + hazardCd)
                                vehH.EmplacementHazardCooldownUntil = now + hazardCd;
                        }
                    }

                    string reason = weaponDisabledOrDestroyed
                        ? "weapon_disabled"
                        : (outOfAmmo
                            ? "out_of_ammo"
                            : (selfPreservationBail
                                ? "self_preservation"
                                : ((flankedBlindSpot || closeOverrunOutOfReach) ? "flanked_blind_spot" : "front_moved_on")));

                    ClearEmplacementAssignment(occ.Pointer, markUnreachable: true, (selfPreservationBail || flankedBlindSpot || closeOverrunOutOfReach) ? 45.0f : 90.0f);
                    if (occ.dontLeaveVehicle)
                        occ.dontLeaveVehicle = false;
                    occ.CoverPosition(null);
                    if (occ.IsOnVehicle())
                    {
                        BotActionTrace.RecordEvent(occ, BotTraceEventKind.EmplacementBail, reason);
                        veh.GetOffVehicle(occ);
                    }

                    if ((selfPreservationBail || flankedBlindSpot || closeOverrunOutOfReach) && occ.aiController != null)
                    {
                        TrySeekNearbyCover(occ.aiController, occ);
                        SetBotPose(occ.aiController, occ, SoldierPose.Crouch, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                    }

                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug("Emplacement", $"{occFaction} soldier dismounted static gun ({reason}).", 4.0f);
                    }
                }
                catch { }
            }
        }

        private static string GetFirstAliveVehicleOccupantFaction(Vehicle veh)
        {
            if (veh == null || veh.seats == null)
                return null;

            var seats = veh.seats;
            int count = seats.Length;
            for (int i = 0; i < count; i++)
            {
                Seats s = seats[i];
                Soldier occ = s != null ? s.unitSet : null;
                if (occ != null && occ.IsAlive)
                {
                    string f = AiCore.GetCachedFaction(occ);
                    if (!string.IsNullOrEmpty(f))
                        return f;
                }
            }
            return null;
        }

        private static bool HasHostileVehicleOccupant(Vehicle veh, string faction)
        {
            if (string.IsNullOrEmpty(faction))
                return false;
            string occFac = GetFirstAliveVehicleOccupantFaction(veh);
            return occFac != null && AiCore.AreEnemyFactions(occFac, faction);
        }

        internal static bool HasAnyEmplacementTurretAmmo(Vehicle veh, Turret mainTurret)
        {
            if (mainTurret != null)
            {
                TurretGun mainGun = mainTurret.TryCast<TurretGun>();
                if (mainGun != null && (mainGun.HasAmmo() || mainGun.HasAnyAmmo()))
                    return true;
                if (mainGun == null)
                    return true;
            }

            if (veh != null && veh.seats != null)
            {
                var seats = veh.seats;
                int count = seats.Length;
                for (int i = 0; i < count; i++)
                {
                    Seats s = seats[i];
                    if (s != null && s.hasTurret && s.connectedTurret != null)
                    {
                        TurretGun tg = s.connectedTurret.TryCast<TurretGun>();
                        if (tg != null && (tg.HasAmmo() || tg.HasAnyAmmo()))
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool TryGetAvailableTurretSeatIndex(Vehicle veh, out int turretSeatIndex)
        {
            turretSeatIndex = -1;
            if (veh == null || veh.seats == null)
                return false;

            var seats = veh.seats;
            int count = seats.Length;

            // Prefer the MainTurretSeat first if it is empty
            Seats mainSeat = veh.MainTurretSeat;
            if (mainSeat != null && mainSeat.hasTurret && !mainSeat.hasUnitSet &&
                mainSeat.connectedTurret != null && mainSeat.connectedTurret.WeaponsCount() > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (seats[i] != null && seats[i].Pointer == mainSeat.Pointer)
                    {
                        turretSeatIndex = i;
                        return true;
                    }
                }
            }

            for (int i = 0; i < count; i++)
            {
                Seats s = seats[i];
                if (s != null && s.hasTurret && !s.hasUnitSet &&
                    s.connectedTurret != null && s.connectedTurret.WeaponsCount() > 0)
                {
                    turretSeatIndex = i;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// For movable vehicles, returns only open armed turret seats (<see cref="TryGetAvailableTurretSeatIndex"/>).
        /// For static emplacements (AT guns, field guns, howitzers, AA guns with 2 crew seats), prioritizes the
        /// gunner/turret seat first, and once the gunner seat is filled, returns the open secondary loader/traverse seat
        /// so both seats of two-man emplacements are staffed!
        /// </summary>
        private static bool TryGetAvailableEmplacementOrTurretSeatIndex(Vehicle veh, out int seatIndex, out int openSeatCount)
        {
            seatIndex = -1;
            openSeatCount = 0;
            if (veh == null || veh.seats == null)
                return false;

            bool isStaticEmplacement = veh.TryCast<MovableVehicle>() == null &&
                                       veh.GetMainTurret(false) != null &&
                                       veh.GetMainTurret(false).WeaponsCount() > 0;

            bool hasTurretSeat = TryGetAvailableTurretSeatIndex(veh, out int turretIdx);
            if (!isStaticEmplacement)
            {
                if (hasTurretSeat)
                {
                    seatIndex = turretIdx;
                    openSeatCount = 1;
                    return true;
                }
                return false;
            }

            var seats = veh.seats;
            int count = seats.Length;
            int firstSecondaryIdx = -1;
            for (int i = 0; i < count; i++)
            {
                Seats s = seats[i];
                if (s != null && !s.hasUnitSet)
                {
                    openSeatCount++;
                    if (firstSecondaryIdx < 0)
                        firstSecondaryIdx = i;
                }
            }

            if (hasTurretSeat)
            {
                seatIndex = turretIdx;
                return true;
            }

            if (firstSecondaryIdx >= 0)
            {
                seatIndex = firstSecondaryIdx;
                return true;
            }

            return false;
        }

        private static int GetVehicleSeatPriorityRank(
            Vehicle veh,
            Seats seat,
            Seats mainTurretSeat,
            Turret mainTurret)
        {
            if (seat == null)
                return 99;

            if (AiCore.IsVehicleDriverSeat(veh, seat))
                return 0;

            if ((mainTurretSeat != null && seat.Pointer == mainTurretSeat.Pointer) ||
                (seat.hasTurret &&
                 seat.connectedTurret != null &&
                 mainTurret != null &&
                 seat.connectedTurret.Pointer == mainTurret.Pointer))
            {
                return 1;
            }

            if (seat.hasTurret &&
                seat.connectedTurret != null &&
                seat.connectedTurret.TryCast<TurretCommander>() == null &&
                seat.connectedTurret.WeaponsCount() > 0)
            {
                return 2;
            }

            if ((seat.hasTurret &&
                 seat.connectedTurret != null &&
                 seat.connectedTurret.TryCast<TurretCommander>() != null) ||
                seat.HasPeriscope())
            {
                return 3;
            }

            return 4;
        }

        private static bool TryGetBestPriorityVehicleSeatIndex(Vehicle veh, out int bestSeatIndex, int excludeSeatIdx = -1)
        {
            bestSeatIndex = -1;
            if (veh == null || veh.Pointer == IntPtr.Zero || veh.seats == null)
                return false;

            var seats = veh.seats;
            int count = seats.Length;
            if (count == 0)
                return false;

            Seats mainSeat = veh.MainTurretSeat;
            Turret mainTurret = veh.GetMainTurret(false);
            int bestRank = int.MaxValue;

            for (int i = 0; i < count; i++)
            {
                if (i == excludeSeatIdx)
                    continue;

                Seats s = seats[i];
                if (s == null || s.hasUnitSet)
                    continue;

                int rank = GetVehicleSeatPriorityRank(veh, s, mainSeat, mainTurret);
                if (rank < bestRank)
                {
                    bestRank = rank;
                    bestSeatIndex = i;
                }
            }

            return bestSeatIndex >= 0;
        }

        private static bool TryBoardAiByVehicleSeatPriority(Vehicle veh, Soldier soldier, out bool boarded)
        {
            boarded = false;
            if (!VisionConfig.EnableMod.Value ||
                veh == null ||
                veh.Pointer == IntPtr.Zero ||
                veh.IsLocked() ||
                veh.IsDisabled() ||
                veh.IsCoverDestroyed() ||
                soldier == null ||
                soldier.Pointer == IntPtr.Zero ||
                !soldier.IsAI() ||
                veh.TryCast<MovableVehicle>() == null ||
                veh.TryCast<AutoTransportVehicle>() != null)
            {
                return false;
            }

            if (TryGetBestPriorityVehicleSeatIndex(veh, out int bestSeatIdx))
            {
                veh.SetFaction(soldier.faction);
                veh.GetOnVehicle(bestSeatIdx, soldier);
                boarded = true;
            }
            return true;
        }

        [ThreadStatic]
        private static bool _inAiSwitchSeatCall;

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SwitchSeat))]
        public static class Soldier_SwitchSeat_Patch
        {
            public static void Prefix(Soldier __instance, Seats __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        VehicleSeatArbiter.IsInAutoSeatPromotion ||
                        _inAiSwitchSeatCall ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        !__instance.IsAI() ||
                        AiCore.IsAnyHumanPlayerSoldier(__instance))
                    {
                        return;
                    }

                    Vehicle curVeh = __instance.GetCurrentVehicle();
                    if (curVeh == null || curVeh.Pointer == IntPtr.Zero)
                        return;

                    Squad sq = __instance.joinedSquad;
                    bool humanControlledContext = AiCore.IsAnyHumanPlayerInsideVehicle(curVeh) ||
                                                  (sq != null && sq.Pointer != IntPtr.Zero && AiCore.HasAnyHumanPlayerInSquad(sq));
                    if (!humanControlledContext)
                        return;

                    int seatIdx = __0.GetSeatIndexInVehicle();
                    if (seatIdx >= 0)
                        VehicleSeatArbiter.MarkPlayerSeatOrder(__instance, curVeh, seatIdx, Time.time, 90.0f);
                }
                catch { }
            }
        }

        internal static void RecordMechanicCasualtyIfRepairing(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero || !soldier.IsAI())
                return;

            try
            {
                if (!soldier.HasDestinationAssigned || soldier.targetDestination == null)
                    return;

                VehicleRepairTask rTask = soldier.targetDestination.TryCast<VehicleRepairTask>();
                Vehicle v = rTask != null ? rTask.vehToRepair : null;
                if (v == null || v.Pointer == IntPtr.Zero)
                    return;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
                if (vh != null)
                    vh.LastMechanicCasualtyTime = Time.time;

                if (AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles sh))
                    SoldierOrderArbiter.Release(ref sh.OrderLease, SoldierOrderPriority.VehicleRepairOrReboard);
            }
            catch { }
        }

        private static bool TryPromoteVehicleCrewSeats(Vehicle veh)
        {
            if (veh == null ||
                veh.Pointer == IntPtr.Zero ||
                veh.IsDisabled() ||
                veh.IsCoverDestroyed() ||
                veh.IsLocked() ||
                veh.TryCast<MovableVehicle>() == null ||
                veh.TryCast<AutoTransportVehicle>() != null ||
                veh.seats == null ||
                veh.seats.Length < 2)
            {
                return false;
            }

            var seats = veh.seats;
            int count = seats.Length;
            Seats mainSeat = veh.MainTurretSeat;
            Turret mainTurret = veh.GetMainTurret(false);
            float now = Time.time;

            Seats bestEmptySeat = null;
            int bestEmptyRank = int.MaxValue;
            Soldier worstAi = null;
            int worstAiRank = -1;
            int worstAiDismountValue = int.MaxValue;

            for (int i = 0; i < count; i++)
            {
                Seats s = seats[i];
                if (s == null)
                    continue;

                int rank = GetVehicleSeatPriorityRank(veh, s, mainSeat, mainTurret);
                Soldier u = s.hasUnitSet ? s.unitSet : null;
                bool isDeadOrEmpty = !s.hasUnitSet ||
                                     u == null ||
                                     u.Pointer == IntPtr.Zero ||
                                     (!AiCore.IsAnyHumanPlayerSoldier(u) && (!u.IsAlive || u.IsDead));

                if (isDeadOrEmpty)
                {
                    if (rank < bestEmptyRank)
                    {
                        bestEmptyRank = rank;
                        bestEmptySeat = s;
                    }
                }
                else if (u.IsAlive &&
                         !u.IsInjured &&
                         !u.HasSurrended() &&
                         u.IsAI() &&
                         !AiCore.IsAnyHumanPlayerSoldier(u) &&
                         AiCore.IsLocallyOwnedBot(u) &&
                         !VehicleSeatArbiter.IsSeatLockedByPlayer(u, veh, now) &&
                         u.CanSwicthSeat())
                {
                    int dismountVal = ScoreTransportOccupantValue(u);
                    if (rank > worstAiRank || (rank == worstAiRank && dismountVal < worstAiDismountValue))
                    {
                        worstAiRank = rank;
                        worstAi = u;
                        worstAiDismountValue = dismountVal;
                    }
                }
            }

            if (bestEmptySeat != null && worstAi != null && bestEmptyRank < worstAiRank)
            {
                try
                {
                    VehicleSeatArbiter.BeginAutoSeatPromotion();
                    worstAi.SwitchSeat(bestEmptySeat);
                }
                finally
                {
                    VehicleSeatArbiter.EndAutoSeatPromotion();
                }

                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug(
                        "CrewSeatPriority",
                        $"Promoted AI crewman in '{veh.name}' from rank {worstAiRank} -> {bestEmptyRank}.",
                        3.0f);
                }
                return true;
            }

            return false;
        }

        private static bool IsVehicleExplicitlyOrderedByAnySquad(IntPtr vehPtr)
        {
            if (vehPtr == IntPtr.Zero || _squadOrderedToVehicle.Count == 0)
                return false;

            foreach (var kv in _squadOrderedToVehicle)
            {
                if (kv.Value == vehPtr)
                    return true;
            }
            return false;
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.SendUnitsToVehicle))]
        public static class Squad_SendUnitsToVehicle_Patch
        {
            public static void Prefix(Squad __instance, Vehicle __0)
            {
                try
                {
                    if (__instance != null && __instance.Pointer != IntPtr.Zero &&
                        __0 != null && __0.Pointer != IntPtr.Zero &&
                        !__0.IsLocked() && !__0.IsDisabled() && !__0.IsCoverDestroyed())
                    {
                        _squadOrderedToVehicle[__instance.Pointer] = __0.Pointer;
                    }
                }
                catch { }
            }

            public static void Postfix(Squad __instance, Vehicle __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        __0.IsLocked() ||
                        __0.IsDisabled() ||
                        __0.IsCoverDestroyed() ||
                        __instance.units == null)
                    {
                        return;
                    }

                    IntPtr vehPtr = __0.Pointer;
                    float now = Time.time;
                    var units = __instance.units;
                    int count = units.Count;
                    for (int i = 0; i < count; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || !u.IsAI() || !u.IsAlive || u.IsOnVehicle() || !AiCore.IsLocallyOwnedBot(u))
                            continue;

                        if (u.HasDestinationAssigned && u.targetDestination != null && u.targetDestination.Pointer == vehPtr)
                        {
                            _assignedEmplacementUntil[u.Pointer] = now + 22.0f;
                            _assignedEmplacementVehicle[u.Pointer] = vehPtr;
                            if (AiCore.TryGetSoldierHandles(u.Pointer, out var uh))
                                uh.Stance.CombatCrouchLockUntil = 0f;
                            if (u.aiController != null)
                                SetBotPose(u.aiController, u, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                        }
                    }

                    Soldier sqLeader = __instance.Leader;
                    int seatCap = __0.seats != null ? __0.seats.Length : 0;
                    if (sqLeader != null &&
                        sqLeader.IsAI() &&
                        sqLeader.IsAlive &&
                        !sqLeader.IsOnVehicle() &&
                        AiCore.IsLocallyOwnedBot(sqLeader) &&
                        __instance.units != null &&
                        __instance.units.Count <= seatCap &&
                        __0.HasSpace() &&
                        (!sqLeader.HasDestinationAssigned || sqLeader.targetDestination == null || sqLeader.targetDestination.Pointer != vehPtr))
                    {
                        sqLeader.CoverPosition(__0.Cast<AiDestination>());
                        _assignedEmplacementUntil[sqLeader.Pointer] = now + 22.0f;
                        _assignedEmplacementVehicle[sqLeader.Pointer] = vehPtr;
                        if (AiCore.TryGetSoldierHandles(sqLeader.Pointer, out var lh))
                            lh.Stance.CombatCrouchLockUntil = 0f;
                        if (sqLeader.aiController != null)
                            SetBotPose(sqLeader.aiController, sqLeader, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                    }

                    AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(__0);
                    if (vehH != null)
                    {
                        if (vehH.BoardingWaitUntil < now + 4.5f)
                            vehH.BoardingWaitUntil = now + 4.5f;
                        VehicleMotionArbiter.TryAcquire(ref vehH.MotionLease, VehicleMotionPriority.BoardingWait, now, 4.5f);
                    }

                    TrySendCoopVehicleOrderToHost(__instance, __0, 0, false);
                }
                catch { }
            }
        }

        private static Soldier FindBestLocalAiMechanic(Squad sq, Vehicle targetVeh)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null)
                return null;

            float now = Time.time;
            AiCore.VehicleFastHandles targetVh = (targetVeh != null && targetVeh.Pointer != IntPtr.Zero)
                ? AiCore.GetOrCreateVehicleHandles(targetVeh)
                : null;
            bool isHumanSq = AiCore.HasAnyHumanPlayerInSquad(sq);
            if (!isHumanSq && targetVh != null && targetVh.LastMechanicCasualtyTime > 0f && now < targetVh.LastMechanicCasualtyTime + 15.0f)
                return null;

            Soldier bestMech = null;
            float bestScore = float.MaxValue;
            IntPtr vehPtr = targetVeh != null ? targetVeh.Pointer : IntPtr.Zero;
            Vector3 vehPos = (targetVeh != null && targetVeh.transform != null) ? targetVeh.transform.position : Vector3.zero;
            Seats mainSeat = targetVeh != null ? targetVeh.MainTurretSeat : null;
            Turret mainTurret = targetVeh != null ? targetVeh.GetMainTurret(false) : null;
            var units = sq.units;
            int uCount = units.Count;

            for (int i = 0; i < uCount; i++)
            {
                Soldier u = units[i];
                if (u == null ||
                    u.Pointer == IntPtr.Zero ||
                    !u.IsAlive ||
                    u.IsInjured ||
                    u.HasSurrended() ||
                    !u.IsAI() ||
                    AiCore.IsAnyHumanPlayerSoldier(u) ||
                    !AiCore.IsLocallyOwnedBot(u))
                {
                    continue;
                }

                // Live toolbox verification (avoid stale u.hasTools after kit depletion)
                if (u.GetRepairTools() == null)
                {
                    if (u.hasTools)
                        u.DetectAndUpdateRole();
                    continue;
                }

                Vehicle curV = u.IsOnVehicle() ? u.GetCurrentVehicle() : null;
                bool insideTarget = curV != null && vehPtr != IntPtr.Zero && curV.Pointer == vehPtr;
                float distSq = u.transform != null ? (u.transform.position - vehPos).sqrMagnitude : 9999f;

                // Lowest seat priority leaves the tank FIRST (Passengers/Commanders/MG), Driver LAST!
                float seatPenalty = 0f;
                if (insideTarget)
                {
                    Seats curSeat = u.currentVehicleSeat;
                    int seatRank = curSeat != null ? GetVehicleSeatPriorityRank(curV, curSeat, mainSeat, mainTurret) : 4;
                    seatPenalty = (4 - seatRank) * 200.0f;
                    if (seatRank == 0)
                        seatPenalty += 500.0f;
                }

                float score = (insideTarget ? -2000f + seatPenalty : distSq);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestMech = u;
                }
            }
            return bestMech;
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.RepairVehicle))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class Soldier_RepairVehicle_Patch
        {
            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        !__instance.IsAlive)
                    {
                        return;
                    }

                    // Immediately refresh cached toolbox/role state when tool uses finish, and keep the
                    // repair/reboard arbiter lease alive so emergent cover-seeking cannot interrupt the
                    // repair animation or immediate post-repair tank reboard!
                    __instance.DetectAndUpdateRole();
                    if (__instance.IsAI() &&
                        AiCore.IsLocallyOwnedBot(__instance) &&
                        AiCore.TryGetSoldierHandles(__instance.Pointer, out AiCore.SoldierFastHandles sh))
                    {
                        float nowRep = Time.time;
                        VehicleRepairTask rTask = __instance.targetDestination != null
                            ? __instance.targetDestination.TryCast<VehicleRepairTask>()
                            : null;
                        if (rTask != null && rTask.vehToRepair != null && rTask.vehToRepair.Pointer != IntPtr.Zero)
                        {
                            sh.Goap.LastRepairVehiclePtr = rTask.vehToRepair.Pointer;
                            sh.Goap.LastRepairReboardUntil = nowRep + 40.0f;
                        }
                        SoldierOrderArbiter.TryAcquire(
                            ref sh.OrderLease,
                            SoldierOrderPriority.VehicleRepairOrReboard,
                            "tank_repair_anim",
                            nowRep,
                            10.0f);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(InvokeOrder), nameof(InvokeOrder.OrderRepairVehicle))]
        public static class InvokeOrder_OrderRepairVehicle_Patch
        {
            public static void Prefix(PlayerController __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __0 == null || __0.Pointer == IntPtr.Zero)
                        return;

                    if (__0.targetOrderVehicle == null &&
                        __0.ControlledCharacter != null &&
                        __0.ControlledCharacter.IsOnVehicle())
                    {
                        __0.targetOrderVehicle = __0.ControlledCharacter.GetCurrentVehicle();
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.OrderLeaveVehicle))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class Squad_OrderLeaveVehicle_Patch
        {
            public static bool Prefix(Squad __instance, Vehicle __0, bool __1)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero || __0 == null || __0.Pointer == IntPtr.Zero)
                        return true;

                    VehicleWithWheels wheeled = __0.TryCast<VehicleWithWheels>();
                    FloatingObject floater = wheeled != null ? wheeled.floatingObject : null;
                    bool inWater = (floater != null && floater.OnWater) || AiCore.IsVehicleInWater(__0);
                    if (!inWater)
                        return true;

                    bool isHumanSq = AiCore.HasAnyHumanPlayerInSquad(__instance) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance);
                    bool hullDoomed = AiCore.IsVehicleHullDoomed(__0, wheeled);
                    if (VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(__1, isHumanSq, inWater, hullDoomed))
                        return false;
                }
                catch { }
                return true;
            }

            public static void Postfix(Squad __instance, Vehicle __0, bool __1)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    _squadOrderedToVehicle.Remove(__instance.Pointer);
                    TrySendCoopVehicleOrderToHost(__instance, __0, 1, __1);

                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        !AiCore.HasAnyHumanPlayerInSquad(__instance))
                    {
                        return;
                    }

                    MovableVehicle mov = __0.TryCast<MovableVehicle>();
                    bool isPlayerTankSq = AiCore.IsTrueVehicleCrewSquad(__instance) || __0.TryCast<VehicleTank>() != null;
                    if (!isPlayerTankSq || mov == null)
                        return;

                    bool isDisabledOrBurning = AiCore.IsVehicleHullDoomed(__0, mov);
                    bool canRepair = !isDisabledOrBurning && __0.CanBeRepaired();
                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__0);
                    float now = Time.time;
                    string fac = __instance.Leader != null ? AiCore.GetCachedFaction(__instance.Leader) : __0.GetVehicleFaction();
                    Vector3 vehPos = __0.transform != null ? __0.transform.position : Vector3.zero;
                    bool hasCloseThreat = (vh != null && now < vh.UnderFireUntil) ||
                                          HasEnemySoldierNearPosition(vehPos, fac, 25.0f, 8.0f) ||
                                          HasKnownEnemyClusterWithinRadius(vehPos, fac, 28.0f);

                    Soldier bestMech = FindBestLocalAiMechanic(__instance, __0);
                    PlayerTankLeaveAction action = VehicleAndTurretPolicy.EvaluatePlayerTankLeaveOrder(
                        isPlayerTankSquad: true,
                        isMovableVehicle: true,
                        canBeRepaired: canRepair,
                        isDisabledOrBurning: isDisabledOrBurning,
                        exitForced: __1,
                        hasCloseThreatUnder25m: hasCloseThreat,
                        hasLocalAiMechanic: bestMech != null);

                    if (action == PlayerTankLeaveAction.NormalLeave)
                        return;

                    IntPtr humanPtr = IntPtr.Zero;
                    var units = __instance.units;
                    int uCount = units != null ? units.Count : 0;
                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u != null && u.Pointer != IntPtr.Zero && u.IsAlive && AiCore.IsAnyHumanPlayerSoldier(u))
                        {
                            humanPtr = u.Pointer;
                            break;
                        }
                    }

                    IntPtr mechPtr = IntPtr.Zero;
                    if (action == PlayerTankLeaveAction.AutoRouteMechanicRepairAndShelterCrew && bestMech != null)
                    {
                        if (!bestMech.hasTools)
                            bestMech.DetectAndUpdateRole();

                        _assignedEmplacementUntil.Remove(bestMech.Pointer);
                        _assignedEmplacementVehicle.Remove(bestMech.Pointer);
                        var repairTask = new VehicleRepairTask(__0, true);
                        AiCore.SoldierFastHandles mh = AiCore.GetOrCreateSoldierHandles(bestMech);
                        if (mh != null)
                        {
                            mh.Goap.LastRepairVehiclePtr = __0.Pointer;
                            mh.Goap.LastRepairReboardUntil = Time.time + 40.0f;
                        }
                        SoldierOrderArbiter.TryIssueCoverOrder(
                            bestMech,
                            mh,
                            repairTask.Cast<AiDestination>(),
                            SoldierOrderPriority.VehicleRepairOrReboard,
                            "tank_repair",
                            Time.time,
                            25.0f);
                        mechPtr = bestMech.Pointer;
                        BotActionTrace.RecordEvent(bestMech, BotTraceEventKind.VehicleBailout, "player_tank_crew_repair");
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug("TrackRepair", $"Auto-routed dismounted mechanic '{bestMech.name}' to sheltered tank repair instead of pistol charge.", 4.0f);
                        }
                    }

                    float shelterDuration = action == PlayerTankLeaveAction.AutoRouteMechanicRepairAndShelterCrew ? 22.0f : 24.0f;
                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u == null ||
                            u.Pointer == IntPtr.Zero ||
                            u.Pointer == mechPtr ||
                            !u.IsAlive ||
                            u.IsInjured ||
                            u.HasSurrended() ||
                            !u.IsAI() ||
                            AiCore.IsAnyHumanPlayerSoldier(u) ||
                            !AiCore.IsLocallyOwnedBot(u))
                        {
                            continue;
                        }

                        if (AiCore.TryGetSoldierHandles(u.Pointer, out AiCore.SoldierFastHandles uh))
                        {
                            uh.Goap.PlayerTankCrewShelterUntil = now + shelterDuration;
                            uh.Goap.PlayerTankCrewAnchorPlayerPtr = humanPtr;
                            if (action == PlayerTankLeaveAction.AbandonShipShelterWithPlayer)
                            {
                                BotActionTrace.RecordEvent(u, BotTraceEventKind.VehicleBailout, "player_tank_crew_shelter");
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // =====================================================================
        // Co-op Inventory Role Sync Fix & Client -> Host Vehicle Squad Orders
        // =====================================================================
        internal const byte CoopVehicleOrderPhotonEventCode = CoopProtocol.CoopVehicleOrderEventCode;

        [ThreadStatic]
        private static bool _inLocalOpenOrdersMenu;
        private static float _lastCoopVehicleOrderSentTime;

        [HarmonyPatch(typeof(InventoryManager), nameof(InventoryManager.ReceiveNetInventory))]
        public static class InventoryManager_ReceiveNetInventory_Patch
        {
            public static void Postfix(InventoryManager __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    Soldier sol = __instance.GetComponent<Soldier>();
                    if (sol != null && sol.Pointer != IntPtr.Zero && sol.IsAlive)
                    {
                        sol.DetectAndUpdateRole();
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OpenOrdersMenu))]
        public static class PlayerController_OpenOrdersMenu_Patch
        {
            public static void Prefix()
            {
                _inLocalOpenOrdersMenu = true;
            }

            public static Exception Finalizer(Exception __exception)
            {
                _inLocalOpenOrdersMenu = false;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.GetMechanic))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class Squad_GetMechanic_Patch
        {
            public static void Postfix(Squad __instance, ref Soldier __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    // Validate live toolbox so empty-kit crewmen are not selected again
                    if (__result != null && __result.Pointer != IntPtr.Zero && __result.IsAI() && __result.GetRepairTools() == null)
                    {
                        __result.DetectAndUpdateRole();
                        __result = null;
                    }

                    if (!_inLocalOpenOrdersMenu ||
                        __result != null ||
                        !Photon.Pun.PhotonNetwork.InRoom ||
                        Photon.Pun.PhotonNetwork.IsMasterClient ||
                        !__instance.IsPlayerInSquad())
                    {
                        return;
                    }

                    var units = __instance.units;
                    if (units == null)
                        return;

                    Soldier fallbackRemoteBot = null;
                    int count = units.Count;
                    for (int i = 0; i < count; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || u.IsInjured || u.HasSurrended() || AiCore.IsAnyHumanPlayerSoldier(u))
                            continue;

                        if (u.GetRepairTools() != null)
                        {
                            __result = u;
                            return;
                        }

                        if (fallbackRemoteBot == null)
                        {
                            SyncSoldier syn = u.soldierSyncher;
                            if (syn != null && !syn.OwnSyncher)
                                fallbackRemoteBot = u;
                        }
                    }

                    if (fallbackRemoteBot != null)
                        __result = fallbackRemoteBot;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.OrderRepairVehicle))]
        public static class Squad_OrderRepairVehicle_Patch
        {
            public static bool Prefix(Squad __instance, Vehicle __0, out bool __state)
            {
                __state = false;
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    bool isHumanSq = AiCore.HasAnyHumanPlayerInSquad(__instance) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance);
                    if (!isHumanSq && __0 != null && __0.Pointer != IntPtr.Zero && !__0.IsStatic())
                    {
                        float now = Time.time;
                        AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__0);
                        MovableVehicle mov = __0.TryCast<MovableVehicle>();
                        bool hullDoomed = AiCore.IsVehicleHullDoomed(__0, mov);
                        float lastCombat = vh != null ? Mathf.Max(vh.LastArmorCombatEventTime, vh.LastTurretFiredTime) : 0f;
                        float secSinceCombat = lastCombat > 0f ? (now - lastCombat) : 999f;
                        bool underFire = vh != null && now < vh.UnderFireUntil;
                        bool hasShelter = false;
                        if (!underFire && vh != null && vh.LastHazardPos.sqrMagnitude > 0.1f && __0.transform != null)
                        {
                            Vector3 hullPos = __0.transform.position + Vector3.up * 1.1f;
                            Vector3 toHaz = vh.LastHazardPos - hullPos;
                            float hDist = toHaz.magnitude;
                            if (hDist > 2.0f)
                                hasShelter = AiCore.RaycastEnvironment(hullPos, toHaz / hDist, hDist - 1.0f, __0.transform.root, out _);
                        }

                        if (VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, hullDoomed, secSinceCombat, underFire, hasShelter))
                            return false;
                    }

                    Soldier localAiMech = FindBestLocalAiMechanic(__instance, __0);
                    if (localAiMech != null)
                    {
                        if (!localAiMech.hasTools)
                            localAiMech.DetectAndUpdateRole();
                        __state = true;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Squad __instance, Vehicle __0, bool __state)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        __0.IsLocked())
                    {
                        return;
                    }

                    if (!__state && !AiCore.HasAnyHumanPlayerInSquad(__instance) && !AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance))
                        return;

                    bool inRoom = Photon.Pun.PhotonNetwork.InRoom;
                    bool isMaster = !inRoom || Photon.Pun.PhotonNetwork.IsMasterClient;
                    Soldier vanillaMech = __state ? __instance.GetMechanic() : null;
                    bool vanillaMechIsHuman = vanillaMech != null && AiCore.IsAnyHumanPlayerSoldier(vanillaMech);
                    PlayerRepairOrderDispatch dispatch = VehicleAndTurretPolicy.EvaluatePlayerRepairOrderDispatch(
                        foundLocalAiMechanic: __state,
                        vanillaMechIsHumanPlayer: vanillaMechIsHuman,
                        inRoom: inRoom,
                        isMasterClient: isMaster,
                        hasRemoteOwnedBot: !__state);

                    if (dispatch == PlayerRepairOrderDispatch.RelayToCoopHost)
                    {
                        if (TrySendCoopVehicleOrderToHost(__instance, __0, 2, false))
                        {
                            Soldier leader = __instance.Leader;
                            if (leader != null && leader.IsAlive)
                            {
                                leader.Say(VoiceManager.VoiceClip.getOut, 0f, -1, null);
                                leader.SyncSay(VoiceManager.VoiceClip.getOut, -1);
                                leader.PlayOrderAnimSynched("order_anim_getIn", 1);
                            }
                        }
                        return;
                    }

                    if (!__state || !__0.CanBeRepaired())
                        return;

                    bool anyAiHasRepairTask = false;
                    float nowOrder = Time.time;
                    AiCore.VehicleFastHandles orderVehH = AiCore.GetOrCreateVehicleHandles(__0);
                    var units = __instance.units;
                    int uCount = units != null ? units.Count : 0;
                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || !u.IsAI() || !AiCore.IsLocallyOwnedBot(u))
                            continue;
                        VehicleRepairTask rTask = (u.HasDestinationAssigned && u.targetDestination != null)
                            ? u.targetDestination.TryCast<VehicleRepairTask>()
                            : null;
                        if (rTask != null)
                        {
                            rTask.getOnVehicleAfter = true;
                            AiCore.SoldierFastHandles mh = AiCore.GetOrCreateSoldierHandles(u);
                            if (mh != null)
                            {
                                mh.Goap.LastRepairVehiclePtr = __0.Pointer;
                                mh.Goap.LastRepairReboardUntil = nowOrder + 40.0f;
                                SoldierOrderArbiter.TryAcquire(
                                    ref mh.OrderLease,
                                    SoldierOrderPriority.VehicleRepairOrReboard,
                                    "tank_repair",
                                    nowOrder,
                                    25.0f);
                            }
                            if (orderVehH != null && orderVehH.BoardingWaitUntil < nowOrder + 6.0f)
                                orderVehH.BoardingWaitUntil = nowOrder + 6.0f;
                            anyAiHasRepairTask = true;
                            break;
                        }
                    }

                    if (!anyAiHasRepairTask)
                    {
                        Soldier bestMech = FindBestLocalAiMechanic(__instance, __0);
                        if (bestMech != null)
                        {
                            if (!bestMech.hasTools)
                                bestMech.DetectAndUpdateRole();
                            Vehicle curV = bestMech.IsOnVehicle() ? bestMech.GetCurrentVehicle() : null;
                            if (curV != null)
                                curV.GetOffVehicle(bestMech);

                            _assignedEmplacementUntil.Remove(bestMech.Pointer);
                            _assignedEmplacementVehicle.Remove(bestMech.Pointer);
                            var repairTask = new VehicleRepairTask(__0, true);
                            AiCore.SoldierFastHandles mh = AiCore.GetOrCreateSoldierHandles(bestMech);
                            if (mh != null)
                            {
                                mh.Goap.LastRepairVehiclePtr = __0.Pointer;
                                mh.Goap.LastRepairReboardUntil = nowOrder + 40.0f;
                            }
                            if (orderVehH != null && orderVehH.BoardingWaitUntil < nowOrder + 6.0f)
                                orderVehH.BoardingWaitUntil = nowOrder + 6.0f;
                            SoldierOrderArbiter.TryIssueCoverOrder(
                                bestMech,
                                mh,
                                repairTask.Cast<AiDestination>(),
                                SoldierOrderPriority.VehicleRepairOrReboard,
                                "tank_repair",
                                nowOrder,
                                25.0f);
                            BotActionTrace.RecordEvent(bestMech, BotTraceEventKind.VehicleBailout, "order_repair_fallback");
                        }
                    }
                }
                catch { }
            }
        }

        private static bool TrySendCoopVehicleOrderToHost(Squad sq, Vehicle veh, int orderKind, bool exitForced)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !Photon.Pun.PhotonNetwork.InRoom ||
                    Photon.Pun.PhotonNetwork.IsMasterClient ||
                    sq == null ||
                    sq.Pointer == IntPtr.Zero ||
                    veh == null ||
                    veh.Pointer == IntPtr.Zero ||
                    !sq.IsPlayerInSquad())
                {
                    return false;
                }

                Soldier leader = sq.Leader;
                if (leader == null || leader.Pointer == IntPtr.Zero || !leader.IsAlive || !AiCore.IsLocalPlayerSoldier(leader))
                    return false;

                var units = sq.units;
                if (units == null)
                    return false;

                bool hasRemoteOwnedBot = false;
                int uCount = units.Count;
                for (int i = 0; i < uCount; i++)
                {
                    Soldier u = units[i];
                    if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || u.IsInjured || u.HasSurrended() || AiCore.IsAnyHumanPlayerSoldier(u))
                        continue;

                    SyncSoldier uSyn = u.soldierSyncher;
                    if (uSyn != null && !uSyn.OwnSyncher)
                    {
                        hasRemoteOwnedBot = true;
                        break;
                    }
                }

                if (!hasRemoteOwnedBot)
                    return false;

                float now = Time.time;
                if (now < _lastCoopVehicleOrderSentTime - 1.0f)
                    _lastCoopVehicleOrderSentTime = 0f;
                if (now < _lastCoopVehicleOrderSentTime + 0.55f)
                    return false;

                SyncVehicle vSyn = veh.vehicleSyncher ?? veh.GetSyncher();
                SyncSoldier lSyn = leader.soldierSyncher;
                int vehViewId = vSyn != null ? vSyn.ViewID : 0;
                int leaderViewId = lSyn != null ? lSyn.ViewID : 0;
                if (vehViewId <= 0 || leaderViewId <= 0)
                    return false;

                _lastCoopVehicleOrderSentTime = now;
                var payload = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(new string[]
                {
                    orderKind.ToString(CultureInfo.InvariantCulture),
                    vehViewId.ToString(CultureInfo.InvariantCulture),
                    leaderViewId.ToString(CultureInfo.InvariantCulture),
                    exitForced ? "1" : "0"
                });

                var opts = new Photon.Realtime.RaiseEventOptions
                {
                    Receivers = Photon.Realtime.ReceiverGroup.MasterClient
                };

                Photon.Pun.PhotonNetwork.RaiseEvent(
                    CoopVehicleOrderPhotonEventCode,
                    payload.Cast<Il2CppSystem.Object>(),
                    opts,
                    ExitGames.Client.Photon.SendOptions.SendReliable);
                return true;
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("CoopVehOrder.Send", ex);
                return false;
            }
        }

        private static Soldier ResolveSoldierByViewId(int viewId)
        {
            if (viewId <= 0)
                return null;

            Photon.Pun.PhotonView pv = Photon.Pun.PhotonView.Find(viewId);
            if (pv != null && pv.Pointer != IntPtr.Zero)
            {
                Soldier s = pv.GetComponent<Soldier>();
                if (s != null && s.Pointer != IntPtr.Zero)
                    return s;
            }

            AiCore.EnsureWorldSnapshot();
            int count = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < count; i++)
            {
                Soldier s = soldiers[i].Ref;
                if (s == null || s.Pointer == IntPtr.Zero)
                    continue;
                SyncSoldier syn = s.soldierSyncher;
                if (syn != null && syn.ViewID == viewId)
                    return s;
            }
            return null;
        }

        private static Vehicle ResolveVehicleByViewId(int viewId)
        {
            if (viewId <= 0)
                return null;

            Photon.Pun.PhotonView pv = Photon.Pun.PhotonView.Find(viewId);
            if (pv != null && pv.Pointer != IntPtr.Zero)
            {
                Vehicle v = pv.GetComponent<Vehicle>();
                if (v != null && v.Pointer != IntPtr.Zero)
                    return v;
            }

            var allVehicles = Vehicle.allVehicles;
            if (allVehicles != null)
            {
                int count = allVehicles.Count;
                for (int i = 0; i < count; i++)
                {
                    Vehicle v = allVehicles[i];
                    if (v == null || v.Pointer == IntPtr.Zero)
                        continue;
                    SyncVehicle syn = v.vehicleSyncher ?? v.GetSyncher();
                    if (syn != null && syn.ViewID == viewId)
                        return v;
                }
            }
            return null;
        }

        internal static void HandleCoopVehicleOrderPhotonEvent(ExitGames.Client.Photon.EventData ev)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !Photon.Pun.PhotonNetwork.InRoom ||
                    !Photon.Pun.PhotonNetwork.IsMasterClient ||
                    ev == null ||
                    ev.CustomData == null)
                {
                    return;
                }

                var arr = ev.CustomData.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray>();
                if (arr == null || arr.Length < 4)
                    return;

                if (!int.TryParse(arr[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int orderKind) ||
                    !int.TryParse(arr[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int vehViewId) ||
                    !int.TryParse(arr[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int leaderViewId) ||
                    orderKind < 0 || orderKind > 2 ||
                    vehViewId <= 0 || leaderViewId <= 0)
                {
                    return;
                }

                bool exitForced = arr[3] == "1";
                Soldier leader = ResolveSoldierByViewId(leaderViewId);
                if (leader == null ||
                    leader.Pointer == IntPtr.Zero ||
                    !leader.IsAlive ||
                    !AiCore.IsAnyHumanPlayerSoldier(leader) ||
                    leader.transform == null)
                {
                    return;
                }

                Squad sq = leader.joinedSquad;
                if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null)
                    return;

                int senderActor = ev.Sender;
                SyncSoldier leaderSyn = leader.soldierSyncher;
                if (senderActor > 0 && leaderSyn != null && leaderSyn.OwnerActorNr > 0 && leaderSyn.OwnerActorNr != senderActor)
                    return;

                float now = Time.time;
                AiCore.SoldierFastHandles leaderH = AiCore.GetOrCreateSoldierHandles(leader);
                if (leaderH != null)
                {
                    if (now < leaderH.NextCoopOrderRelayTime - 2.0f)
                        leaderH.NextCoopOrderRelayTime = 0f;
                    if (now < leaderH.NextCoopOrderRelayTime)
                        return;
                    leaderH.NextCoopOrderRelayTime = now + 0.45f;
                }

                Vehicle veh = ResolveVehicleByViewId(vehViewId);
                if (veh == null ||
                    veh.Pointer == IntPtr.Zero ||
                    veh.IsLocked() ||
                    veh.IsCoverDestroyed() ||
                    veh.transform == null)
                {
                    return;
                }

                if ((veh.transform.position - leader.transform.position).sqrMagnitude > 165.0f * 165.0f)
                    return;

                string vehFac = veh.GetVehicleFaction();
                if (!AiCore.IsNeutralFaction(vehFac) && !AiCore.AreSameSideFactions(leader.faction, vehFac))
                    return;

                var units = sq.units;
                int uCount = units.Count;
                IntPtr vehPtr = veh.Pointer;
                IntPtr sqPtr = sq.Pointer;

                if (orderKind == 0)
                {
                    ExecuteHostSquadBoardVehicleOrder(sq, leader, veh, now);
                }
                else if (orderKind == 1)
                {
                    _squadOrderedToVehicle.Remove(sqPtr);
                    int voiceIdx = 0;

                    var seats = veh.seats;
                    if (seats != null)
                    {
                        for (int i = 0; i < seats.Length; i++)
                        {
                            Seats s = seats[i];
                            if (s == null || !s.hasUnitSet || s.unitSet == null)
                                continue;

                            Soldier u = s.unitSet;
                            if (u.Pointer == IntPtr.Zero ||
                                u.Pointer == leader.Pointer ||
                                u.joinedSquad == null ||
                                u.joinedSquad.Pointer != sqPtr ||
                                !u.IsAlive ||
                                !u.IsAI() ||
                                !AiCore.IsLocallyOwnedBot(u))
                            {
                                continue;
                            }

                            if (!exitForced && u.IsInjured)
                                continue;

                            u.Say(VoiceManager.VoiceClip.yesSir, 1.0f + 0.5f * voiceIdx, -1, null);
                            voiceIdx++;
                            veh.GetOffVehicle(u);
                            u.CoverPosition(null);
                            _assignedEmplacementUntil.Remove(u.Pointer);
                            _assignedEmplacementVehicle.Remove(u.Pointer);
                        }
                    }

                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u == null ||
                            u.Pointer == IntPtr.Zero ||
                            u.Pointer == leader.Pointer ||
                            !u.IsAlive ||
                            !u.IsAI() ||
                            !AiCore.IsLocallyOwnedBot(u))
                        {
                            continue;
                        }

                        if (u.HasDestinationAssigned && u.targetDestination != null && u.targetDestination.Pointer == vehPtr)
                        {
                            u.CoverPosition(null);
                            _assignedEmplacementUntil.Remove(u.Pointer);
                            _assignedEmplacementVehicle.Remove(u.Pointer);
                        }
                    }
                }
                else if (orderKind == 2)
                {
                    if (!veh.CanBeRepaired())
                        return;

                    Soldier bestMech = null;
                    float bestScore = float.MaxValue;
                    Vector3 vehPos = veh.transform.position;

                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u == null ||
                            u.Pointer == IntPtr.Zero ||
                            u.Pointer == leader.Pointer ||
                            !u.IsAlive ||
                            u.IsInjured ||
                            u.HasSurrended() ||
                            !u.IsAI() ||
                            !AiCore.IsLocallyOwnedBot(u))
                        {
                            continue;
                        }

                        if (!u.hasTools && u.GetRepairTools() == null)
                            continue;

                        Vehicle curV = u.IsOnVehicle() ? u.GetCurrentVehicle() : null;
                        bool insideTarget = curV != null && curV.Pointer == vehPtr;
                        float distSq = u.transform != null ? (u.transform.position - vehPos).sqrMagnitude : 9999f;
                        float score = insideTarget ? -1000f : distSq;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestMech = u;
                        }
                    }

                    if (bestMech == null)
                        return;

                    if (!bestMech.hasTools)
                        bestMech.DetectAndUpdateRole();

                    Vehicle mechVeh = bestMech.IsOnVehicle() ? bestMech.GetCurrentVehicle() : null;
                    bool getOnAfter = (mechVeh != null && mechVeh.Pointer == vehPtr) ||
                                      (bestMech.HasDestinationAssigned &&
                                       bestMech.targetDestination != null &&
                                       bestMech.targetDestination.Pointer == vehPtr);

                    bestMech.Say(VoiceManager.VoiceClip.yesSir, 1.0f, -1, null);
                    if (mechVeh != null)
                        mechVeh.GetOffVehicle(bestMech);

                    _assignedEmplacementUntil.Remove(bestMech.Pointer);
                    _assignedEmplacementVehicle.Remove(bestMech.Pointer);

                    var repairTask = new VehicleRepairTask(veh, getOnAfter);
                    bestMech.CoverPosition(repairTask.Cast<AiDestination>());
                }
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("CoopVehOrder.Handle", ex);
            }
        }

        [ThreadStatic]
        internal static bool AllowExplicitSquadUnstallRelease;

        [HarmonyPatch(typeof(Squad), nameof(Squad.OrderLeaveAllVehiclesAndCovers))]
        public static class Squad_OrderLeaveAllVehiclesAndCovers_Patch
        {
            public static bool Prefix(Squad __instance, bool __0, bool __1, bool __2)
            {
                try
                {
                    // Guard SquadLeaderRoutine's 0.8s OrderLeaveAllVehiclesAndCovers(false, true, false) sweep so it
                    // never wipes active timed withdrawal/detour/pincer orders OR individual GOAP/stance cover locks
                    // (> 1.5x taskRadius from objective) before SeekEmergencyCover -> BandageInCover / Flank / Bound complete!
                    if (!VisionConfig.EnableMod.Value ||
                        AllowExplicitSquadUnstallRelease ||
                        __0 || !__1 || __2 ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        AiCore.HasAnyHumanPlayerInSquad(__instance))
                    {
                        return true;
                    }

                    float now = Time.time;
                    if (__instance.timed_order_end > now)
                    {
                        return false;
                    }

                    SquadTask curTask = __instance.currentTask;
                    var units = __instance.units;
                    if (curTask == null || units == null)
                        return true;

                    int count = units.Count;
                    Soldier sqLdr = __instance.Leader;
                    string sqDefFac = (sqLdr != null && sqLdr.Pointer != IntPtr.Zero) ? AiCore.GetCachedFaction(sqLdr) : null;
                    bool sqActivelyDefending = !string.IsNullOrEmpty(sqDefFac) &&
                                               !IsSquadOnRetreatTask(__instance) &&
                                               IsSquadActivelyDefendingHeldObjective(__instance, sqDefFac);
                    bool anyProtected = false;
                    for (int i = 0; i < count; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || u.Pointer == IntPtr.Zero || u.IsDead || !u.HasDestinationAssigned)
                            continue;

                        IntPtr uPtr = u.Pointer;
                        AiCore.TryGetSoldierHandles(uPtr, out var pH);
                        bool hasSettledOrLocalLock = pH != null &&
                                                     (now < pH.Stance.LocalCoverProtectedUntil || now < pH.Stance.CoverSettledUntil);
                        bool isFortifiedDef = false;
                        if (sqActivelyDefending &&
                            !hasSettledOrLocalLock &&
                            pH != null &&
                            AiCore.IsOnCoverFast(pH) &&
                            AiCore.ResolveTargetDestination(pH) == AiCore.CachedDestKind.CombatCover &&
                            AiCore.IsCombatCoverIntact(pH.CachedCover) &&
                            AiCore.IsUnityAlive(u.transform))
                        {
                            bool isFortCov = GetOrCacheStaticCoverMeta(pH.CachedCover, pH.CachedCover.Pointer).IsFortifiedOrTrench;
                            isFortifiedDef = AiCore.IsDefenderAnchoredInFortifiedPosition(
                                __instance, AiCore.FastGetPosition(u.transform), true, true, isFortCov);
                        }

                        if (HasActiveGoapCoverLock(uPtr, now) ||
                            IsActivelyHeadingToEmplacement(u, now) ||
                            hasSettledOrLocalLock ||
                            isFortifiedDef)
                        {
                            anyProtected = true;
                            break;
                        }
                    }

                    if (!anyProtected)
                        return true;

                    for (int i = 0; i < count; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || u.Pointer == IntPtr.Zero || u.IsDead || !AiCore.IsLocallyOwnedBot(u) || !u.HasDestinationAssigned)
                            continue;

                        IntPtr uPtr = u.Pointer;
                        AiCore.TryGetSoldierHandles(uPtr, out var uH);
                        bool hasSettledOrLocalLock = uH != null &&
                                                     (now < uH.Stance.LocalCoverProtectedUntil || now < uH.Stance.CoverSettledUntil);
                        bool isFortifiedDef = false;
                        if (sqActivelyDefending &&
                            !hasSettledOrLocalLock &&
                            uH != null &&
                            AiCore.IsOnCoverFast(uH) &&
                            AiCore.ResolveTargetDestination(uH) == AiCore.CachedDestKind.CombatCover &&
                            AiCore.IsCombatCoverIntact(uH.CachedCover) &&
                            AiCore.IsUnityAlive(u.transform))
                        {
                            bool isFortCov = GetOrCacheStaticCoverMeta(uH.CachedCover, uH.CachedCover.Pointer).IsFortifiedOrTrench;
                            isFortifiedDef = AiCore.IsDefenderAnchoredInFortifiedPosition(
                                __instance, AiCore.FastGetPosition(u.transform), true, true, isFortCov);
                        }

                        if (HasActiveGoapCoverLock(uPtr, now) ||
                            IsActivelyHeadingToEmplacement(u, now) ||
                            hasSettledOrLocalLock ||
                            isFortifiedDef)
                        {
                            continue;
                        }

                        AiDestination td = u.targetDestination;
                        if (td == null || td.Pointer == IntPtr.Zero)
                            continue;

                        if (td.TryCast<Vehicle>() != null ||
                            td.TryCast<VehicleRepairTask>() != null ||
                            td.TryCast<MedicHealingDestination>() != null)
                        {
                            continue;
                        }

                        if (!curTask.IsInsideTaskArea(td.GetCoverPosition(), 1.5f))
                        {
                            if (uH != null && uH.Ai != null)
                                uH.Ai.Stop(false);
                            u.CoverPosition(null);
                            AiCore.InvalidateTargetDestinationCache(u);
                        }
                    }

                    return false;
                }
                catch { }
                return true;
            }

            public static void Postfix(Squad __instance)
            {
                try
                {
                    if (__instance != null && __instance.Pointer != IntPtr.Zero)
                    {
                        _squadOrderedToVehicle.Remove(__instance.Pointer);
                    }
                }
                catch { }
            }
        }

        internal static void ExecuteHostSquadBoardVehicleOrder(Squad sq, Soldier leader, Vehicle veh, float now)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null ||
                leader == null || leader.Pointer == IntPtr.Zero ||
                veh == null || veh.Pointer == IntPtr.Zero ||
                veh.IsLocked() || veh.IsCoverDestroyed() || veh.IsDisabled() || !veh.HasSpace() || veh.seats == null)
            {
                return;
            }

            int freeSeats = 0;
            var seats = veh.seats;
            for (int i = 0; i < seats.Length; i++)
            {
                if (seats[i] != null && !seats[i].hasUnitSet)
                    freeSeats++;
            }
            if (freeSeats <= 0)
                return;

            IntPtr sqPtr = sq.Pointer;
            IntPtr vehPtr = veh.Pointer;
            var units = sq.units;
            int uCount = units.Count;

            _squadOrderedToVehicle[sqPtr] = vehPtr;
            AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(veh);
            if (vehH != null)
            {
                if (vehH.BoardingWaitUntil < now + 4.5f)
                    vehH.BoardingWaitUntil = now + 4.5f;
                VehicleMotionArbiter.TryAcquire(ref vehH.MotionLease, VehicleMotionPriority.BoardingWait, now, 4.5f);
            }

            int voiceIdx = 0;
            for (int i = 0; i < uCount && freeSeats > 0; i++)
            {
                Soldier u = units[i];
                if (u == null ||
                    u.Pointer == IntPtr.Zero ||
                    u.Pointer == leader.Pointer ||
                    !u.IsAlive ||
                    u.IsInjured ||
                    u.HasSurrended() ||
                    !u.IsAI() ||
                    u.IsOnVehicle() ||
                    !AiCore.IsLocallyOwnedBot(u))
                {
                    continue;
                }

                _assignedEmplacementUntil[u.Pointer] = now + 40.0f;
                _assignedEmplacementVehicle[u.Pointer] = vehPtr;
                if (AiCore.TryGetSoldierHandles(u.Pointer, out var uh))
                {
                    uh.Stance.CombatCrouchLockUntil = 0f;
                    AiCore.ClearBotMoveOverride(uh, AiCore.BotMoveOverrideKind.VehicleEvade);
                }
                u.CoverPosition(veh.Cast<AiDestination>());
                if (u.aiController != null)
                {
                    SetBotPose(u.aiController, u, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                    u.aiController.moveDirectlyToward_end = 0f;
                    try { u.aiController.UpdatePath(); } catch { }
                }

                u.Say(VoiceManager.VoiceClip.yesSir, 1.0f + 0.5f * voiceIdx, -1, null);
                voiceIdx++;
                freeSeats--;
            }
        }

        [HarmonyPatch(typeof(SyncSoldier), nameof(SyncSoldier.SyncSay))]
        public static class SyncSoldier_SyncSay_Patch
        {
            public static void Postfix(SyncSoldier __instance, VoiceManager.VoiceClip __0)
            {
                try
                {
                    if (__0 != VoiceManager.VoiceClip.getIn ||
                        !VisionConfig.EnableMod.Value ||
                        !Photon.Pun.PhotonNetwork.InRoom ||
                        !Photon.Pun.PhotonNetwork.IsMasterClient ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    Soldier leader = __instance.GetSoldier();
                    if (leader == null ||
                        leader.Pointer == IntPtr.Zero ||
                        !leader.IsAlive ||
                        AiCore.IsLocalPlayerSoldier(leader) ||
                        !AiCore.IsAnyHumanPlayerSoldier(leader) ||
                        leader.transform == null)
                    {
                        return;
                    }

                    Squad sq = leader.joinedSquad;
                    if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null)
                        return;

                    float now = Time.time;
                    AiCore.SoldierFastHandles leaderH = AiCore.GetOrCreateSoldierHandles(leader);
                    if (leaderH != null)
                    {
                        if (now < leaderH.NextCoopOrderRelayTime - 2.0f)
                            leaderH.NextCoopOrderRelayTime = 0f;
                        if (now < leaderH.NextCoopOrderRelayTime)
                            return;
                        leaderH.NextCoopOrderRelayTime = now + 1.25f;
                    }

                    Vehicle targetVeh = leader.IsOnVehicle() ? leader.GetCurrentVehicle() : null;
                    if (targetVeh == null || targetVeh.Pointer == IntPtr.Zero)
                    {
                        var allVehs = Vehicle.allVehicles;
                        if (allVehs != null)
                        {
                            Vector3 lPos = leader.transform.position;
                            Vector3 lFwd = leader.transform.forward;
                            lFwd.y = 0f;
                            float bestScore = float.MaxValue;
                            int vCount = allVehs.Count;
                            for (int i = 0; i < vCount; i++)
                            {
                                Vehicle v = allVehs[i];
                                if (v == null || v.Pointer == IntPtr.Zero || v.transform == null ||
                                    v.IsLocked() || v.IsCoverDestroyed() || v.IsDisabled() || !v.HasSpace())
                                {
                                    continue;
                                }

                                string vf = v.GetVehicleFaction();
                                if (!AiCore.IsNeutralFaction(vf) && !AiCore.AreSameSideFactions(leader.faction, vf))
                                    continue;

                                Vector3 d = v.transform.position - lPos;
                                float dSq = d.sqrMagnitude;
                                if (dSq > 14.0f * 14.0f)
                                    continue;

                                float score = dSq;
                                Vector3 dFlat = new Vector3(d.x, 0f, d.z);
                                if (dFlat.sqrMagnitude > 0.25f && lFwd.sqrMagnitude > 0.01f &&
                                    Vector3.Dot(dFlat.normalized, lFwd.normalized) > 0.45f)
                                {
                                    score *= 0.45f;
                                }
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    targetVeh = v;
                                }
                            }
                        }
                    }

                    if (targetVeh != null && targetVeh.Pointer != IntPtr.Zero)
                    {
                        ExecuteHostSquadBoardVehicleOrder(sq, leader, targetVeh, now);
                    }
                }
                catch { }
            }
        }

        private static bool IsVehicleCoverUnavailableForBots(Vehicle veh)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero || veh.IsLocked() || veh.IsDisabled() || veh.IsCoverDestroyed())
                return true;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            bool explicitOrder = IsVehicleExplicitlyOrderedByAnySquad(veh.Pointer);
            bool humanInsideVeh = AiCore.IsAnyHumanPlayerInsideVehicle(veh);
            if (vh != null && !explicitOrder && !humanInsideVeh && Time.time < vh.EmplacementHazardCooldownUntil)
                return true;

            if (veh.TryCast<MovableVehicle>() != null)
            {
                if (explicitOrder && veh.HasSpace())
                    return false;

                if (AiCore.RequiresTrainedVehicleCrew(vh, veh))
                    return true;

                if (!veh.HasDriver() || humanInsideVeh)
                    return true;

                if (!TryGetAvailableTurretSeatIndex(veh, out _))
                    return true;

                return false;
            }

            return !TryGetAvailableEmplacementOrTurretSeatIndex(veh, out _, out _);
        }

        /// <summary>
        /// Prevents CoverManager / Squad.SendUnitsToCovers from treating driverless movable vehicles
        /// (abandoned trucks, halftracks, jeeps, tanks), player-occupied movable vehicles, tanks/planes,
        /// recently bailed hazard emplacements, or full emplacements as valid cover.
        /// Allows both Gunner and Loader/Spotter seats on static emplacements.
        /// </summary>
        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.IsCoverAvailable))]
        public static class Vehicle_IsCoverAvailable_Patch
        {
            public static void Postfix(Vehicle __instance, ref bool __result)
            {
                try
                {
                    if (!__result || !VisionConfig.EnableMod.Value || __instance == null)
                        return;

                    if (IsVehicleCoverUnavailableForBots(__instance))
                        __result = false;
                }
                catch { }
            }
        }

        /// <summary>
        /// In vanilla (0x18085FD40), Vehicle.IsCoverOccupied returns false as long as ANY seat (including non-turret
        /// passenger seats on movable vehicles) is empty, causing extra foot soldiers to climb into non-turret seats.
        /// Mirrors <see cref="IsVehicleCoverUnavailableForBots"/> for both movable vehicles and static emplacements.
        /// </summary>
        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.IsCoverOccupied))]
        public static class Vehicle_IsCoverOccupied_Patch
        {
            public static void Postfix(Vehicle __instance, ref bool __result)
            {
                try
                {
                    if (__result || !VisionConfig.EnableMod.Value || __instance == null)
                        return;

                    if (IsVehicleCoverUnavailableForBots(__instance))
                        __result = true;
                }
                catch { }
            }
        }

        /// <summary>
        /// In vanilla, Vehicle.OnCoverReached (0x180860560) calls GetOnVehicleBestPos (0x18085E430 / 0x18087B070),
        /// which places AI foot soldiers into whichever empty seat is first or physically closest — including
        /// driver seats and non-turret passenger/loader seats on movable vehicles!
        /// This patch ensures:
        ///   1. Regular AI foot soldiers NEVER climb into tanks, aircraft, driverless movable vehicles,
        ///      player-driven movable vehicles (unless in the player's squad), or hazard-cooldown emplacements.
        ///   2. Bots on per-soldier bailout cooldown (`_unreachableEmplacementUntil`) or actively bleeding/suppressed
        ///      cannot be pushed straight back onto a static gun by vanilla cover pickers.
        ///   3. Static emplacements fill the Gunner seat first, then the Loader/Assistant seat (`TryGetAvailableEmplacementOrTurretSeatIndex`).
        ///   4. Movable ground vehicles, transports, and aircraft always fill seats by strict combat priority
        ///      (<see cref="TryGetBestPriorityVehicleSeatIndex"/>): Driver/Pilot &gt; Main Gunner &gt; Machine Gunner &gt; Commander &gt; Loader/Passenger.
        /// </summary>
        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.OnCoverReached))]
        public static class Vehicle_OnCoverReached_Patch
        {
            public static bool Prefix(Vehicle __instance, Soldier __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __0 == null || !__0.IsAI())
                        return true;

                    bool isMovablePre = __instance.TryCast<MovableVehicle>() != null;
                    Vehicle opVeh = !isMovablePre && __0.dontLeaveVehicle ? __0.VehicleToOperate() : null;
                    if (opVeh != null && opVeh.Pointer == __instance.Pointer)
                    {
                        float nowPre = Time.time;
                        bool destroyedOrDisabled = __instance.IsCoverDestroyed() || __instance.IsDisabled();
                        bool locked = __instance.IsLocked();
                        bool hostileOcc = HasHostileVehicleOccupant(__instance, __0.faction);
                        Turret mtPre = __instance.GetMainTurret(false);
                        bool outOfAmmo = mtPre == null || mtPre.WeaponsCount() <= 0 || !HasAnyEmplacementTurretAmmo(__instance, mtPre);
                        bool hasOpenSeat = TryGetAvailableEmplacementOrTurretSeatIndex(__instance, out int crewSeatIdx, out _);
                        bool humanInside = AiCore.IsAnyHumanPlayerInsideVehicle(__instance);
                        bool humanGraceActive = humanInside;
                        if (AiCore.TryGetSoldierHandles(__0.Pointer, out AiCore.SoldierFastHandles dsh))
                        {
                            if (humanInside)
                            {
                                dsh.DisplacedFromVehiclePtr = __instance.Pointer;
                                dsh.DisplacedByHumanUntil = nowPre + 4.0f;
                            }
                            else if (dsh.DisplacedFromVehiclePtr == __instance.Pointer && nowPre < dsh.DisplacedByHumanUntil)
                            {
                                humanGraceActive = true;
                            }
                        }

                        StaticEmplacementReboardAction reboardAction = VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(
                            weaponDestroyedOrDisabled: destroyedOrDisabled,
                            weaponLocked: locked,
                            hasHostileOccupant: hostileOcc,
                            weaponOutOfAmmo: outOfAmmo,
                            canReturnToEmplacement: __0.CanReturnToEmplacement,
                            isBleeding: __0.isBleeding,
                            hasOpenSeat: hasOpenSeat,
                            humanGraceActive: humanGraceActive);

                        if (reboardAction == StaticEmplacementReboardAction.PermanentRelease)
                        {
                            MarkVehicleUnreachableForBotAndSquad(__0, __instance, 120.0f);
                            __0.dontLeaveVehicle = false;
                            __0.CoverPosition(null);
                            return false;
                        }

                        if (reboardAction == StaticEmplacementReboardAction.WaitKeepingBinding)
                            return false;

                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        BotActionTrace.RecordEvent(__0, BotTraceEventKind.EmplacementBoard, "static_crew_return");
                        __instance.GetOnVehicle(crewSeatIdx, __0);
                        return false;
                    }

                    if (__instance.IsCoverDestroyed() || __instance.IsDisabled() || __instance.IsLocked() || HasHostileVehicleOccupant(__instance, __0.faction))
                    {
                        MarkVehicleUnreachableForBotAndSquad(__0, __instance, 120.0f);
                        __0.CoverPosition(null);
                        return false;
                    }

                    Squad sq = __0.joinedSquad;
                    bool isPlayerSquad = sq != null && AiCore.HasAnyHumanPlayerInSquad(sq);
                    if (isPlayerSquad)
                    {
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        if (__instance.TryCast<MovableVehicle>() != null &&
                            __instance.TryCast<AutoTransportVehicle>() == null &&
                            TryGetBestPriorityVehicleSeatIndex(__instance, out int pSeatIdx))
                        {
                            __instance.GetOnVehicle(pSeatIdx, __0);
                            return false;
                        }
                        return true;
                    }

                    bool isExplicitBoardOrder = sq != null &&
                                                _squadOrderedToVehicle.TryGetValue(sq.Pointer, out IntPtr orderedVehPtr) &&
                                                orderedVehPtr == __instance.Pointer;
                    bool isVehicleCrew = sq != null && AiCore.IsTrueVehicleCrewSquad(sq);
                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__instance);
                    bool isMovable = __instance.TryCast<MovableVehicle>() != null;
                    float now = Time.time;

                    bool hazardActive = vh != null && now < vh.EmplacementHazardCooldownUntil;
                    if (VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(
                            isExplicitBoardOrder,
                            isVehicleCrew,
                            isMovable,
                            hazardActive,
                            vh != null && vh.CrewRetreatedFrom))
                    {
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        __0.CoverPosition(null);
                        return false;
                    }

                    if (!isExplicitBoardOrder &&
                        !isVehicleCrew &&
                        _unreachableEmplacementUntil.TryGetValue(__0.Pointer, out float unreachUntil) &&
                        now < unreachUntil)
                    {
                        __0.CoverPosition(null);
                        return false;
                    }

                    // Prevent unrelated AI foot soldiers from climbing uninvited into a human player's movable vehicle,
                    // while still allowing the vehicle's own AI crew / explicit escort squads to re-board open seats!
                    if (isMovable && AiCore.IsAnyHumanPlayerInsideVehicle(__instance) && !isExplicitBoardOrder && !isVehicleCrew)
                    {
                        bool displacedEscort = vh != null &&
                                               AiCore.TryGetSoldierHandles(__0.Pointer, out AiCore.SoldierFastHandles dsh) &&
                                               dsh.DisplacedFromVehiclePtr == __instance.Pointer &&
                                               now < dsh.DisplacedByHumanUntil;
                        if (!displacedEscort)
                        {
                            ClearEmplacementAssignment(__0.Pointer, markUnreachable: true, 60.0f);
                            __0.CoverPosition(null);
                            return false;
                        }
                    }

                    if (isVehicleCrew && isMovable)
                    {
                        if (__instance.TryCast<AutoTransportVehicle>() == null &&
                            TryGetBestPriorityVehicleSeatIndex(__instance, out int crewSeatIdx))
                        {
                            ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                            __instance.GetOnVehicle(crewSeatIdx, __0);
                            return false;
                        }
                        if (TryGetAvailableTurretSeatIndex(__instance, out int crewTurretIdx))
                        {
                            ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                            __instance.GetOnVehicle(crewTurretIdx, __0);
                            return false;
                        }
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        return true;
                    }

                    if (isExplicitBoardOrder)
                    {
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        if (isMovable &&
                            __instance.TryCast<AutoTransportVehicle>() == null &&
                            TryGetBestPriorityVehicleSeatIndex(__instance, out int orderedSeatIdx))
                        {
                            __instance.GetOnVehicle(orderedSeatIdx, __0);
                            return false;
                        }
                        return true;
                    }

                    // Regular AI foot soldiers NEVER operate tanks or aircraft (require trained crews)
                    if (AiCore.RequiresTrainedVehicleCrew(vh, __instance))
                    {
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: true, 60.0f);
                        __0.CoverPosition(null);
                        return false;
                    }

                    // Regular AI foot soldier reaching a Vehicle as cover/emplacement:
                    // 1. Never climb into a driverless movable vehicle (truck, halftrack, jeep, armored car)
                    if (isMovable && !__instance.HasDriver())
                    {
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: true, 60.0f);
                        __0.CoverPosition(null);
                        return false;
                    }

                    // 2. Never climb onto an exposed static gun while bleeding or heavily suppressed (prevents immediate re-bail loops)
                    bool reachInBunker = !isMovable &&
                                         __instance.transform != null &&
                                         IsShelteredStaticBunker(__instance, __instance.transform.position);
                    float reachSuppCeiling = VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(reachInBunker, false, true);
                    if (!isMovable && (__0.isBleeding || __0.GetSuppressionValue() >= reachSuppCeiling))
                    {
                        if (!__0.isBleeding && AiCore.TryGetSoldierHandles(__0.Pointer, out var pauseSh))
                        {
                            pauseSh.PendingEmplacementPtr = __instance.Pointer;
                            pauseSh.PendingEmplacementUntil = now + 22.0f;
                            ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        }
                        __0.CoverPosition(null);
                        return false;
                    }

                    // 3. On movable vehicles, only board an open turret seat; on static emplacements,
                    //    board the Gunner seat first and the Loader/Assistant seat second!
                    if (TryGetAvailableEmplacementOrTurretSeatIndex(__instance, out int targetSeatIdx, out _))
                    {
                        ClearEmplacementAssignment(__0.Pointer, markUnreachable: false);
                        BotActionTrace.RecordEvent(__0, BotTraceEventKind.EmplacementBoard, isMovable ? "vehicle_turret" : "static_gun");
                        __instance.GetOnVehicle(targetSeatIdx, __0);
                        return false;
                    }

                    ClearEmplacementAssignment(__0.Pointer, markUnreachable: true, 45.0f);
                    __0.CoverPosition(null);
                    return false;
                }
                catch { }
                return true;
            }
        }

        /// <summary>
        /// 1) Replaces native static <c>AIVehicle.SwitchSeatAi(bool requiresDriver, Vehicle veh)</c> (0x18057C740)
        ///    for movable ground vehicles, transports, and aircraft with deterministic combat-role seat promotion
        ///    (<see cref="TryPromoteVehicleCrewSeats"/>): Driver/Pilot &gt; Main Gunner &gt; Machine Gunner &gt; Commander &gt; Loader/Passenger,
        ///    both for pure-AI crews and for AI crewmen sharing a vehicle/aircraft occupied by human players.
        /// 2) Pauses seat promotion when a nearby active human stepped outside (e.g. repairing/spotting).
        /// 3) When a 1-man combat vehicle scans for targets from the driver seat, bypasses the frozen empty
        ///    turret's narrow bore slit via driver hull-forward awareness, and holds the lone survivor in
        ///    <c>MainTurretSeat</c> for 10s while armed so they fight instead of bouncing back to drive circles.
        /// </summary>
        [HarmonyPatch(typeof(AIVehicle), nameof(AIVehicle.SwitchSeatAi))]
        public static class AIVehicle_SwitchSeatAi_Patch
        {
            public static bool Prefix(bool __0, Vehicle __1, out bool __state)
            {
                __state = false;
                _inAiSwitchSeatCall = true;
                try
                {
                    if (!VisionConfig.EnableMod.Value || __1 == null || __1.Pointer == IntPtr.Zero)
                        return true;

                    float now = Time.time;
                    bool humanInside = AiCore.IsAnyHumanPlayerInsideVehicle(__1);
                    if (!humanInside &&
                        __1.peopleInside <= 1 &&
                        AiCore.IsVehicleReservedByNearbyActiveHuman(__1, now))
                    {
                        return false;
                    }

                    if (humanInside)
                    {
                        if (TryPromoteVehicleCrewSeats(__1))
                            return false;
                        return !__0 ? false : true;
                    }

                    if (!AiCore.IsLocallyOwnedVehicle(__1))
                        return true;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__1);
                    if (vh != null && vh.IsWheeledOrTank && __1.peopleInside == 1 && !__1.IsTransportVehicle())
                    {
                        Seats mainSeat = __1.MainTurretSeat;
                        if (mainSeat != null && mainSeat.hasUnitSet && !AiCore.IsVehicleDriverSeat(__1, mainSeat))
                        {
                            Turret mt = mainSeat.connectedTurret;
                            bool hasAmmo = mt != null && HasAnyEmplacementTurretAmmo(__1, mt);
                            if (__1.CurrentVisibleTarget != null &&
                                __1.CurrentVisibleTarget.Pointer != IntPtr.Zero &&
                                now >= vh.LoneGunnerHoldUntil - 6.0f &&
                                vh.NextLoneDriverEvalTime <= now)
                            {
                                vh.LoneGunnerHoldUntil = now + 8.0f;
                                vh.NextLoneDriverEvalTime = now + 14.0f;
                            }

                            if (hasAmmo && now < vh.LoneGunnerHoldUntil && (!__0 || __1.CurrentVisibleTarget != null))
                            {
                                AIVehicle aiVeh = AiCore.GetOrCacheAIVehicle(__1, vh);
                                if (aiVeh != null && aiVeh.resumeDriveTime < now + 0.6f)
                                    aiVeh.resumeDriveTime = now + 0.6f;
                                return false;
                            }
                        }
                        else if (mainSeat != null && !mainSeat.hasUnitSet && __1.HasDriver())
                        {
                            if (now >= vh.EmplacementHazardCooldownUntil)
                            {
                                VisionPatches.AllowLoneDriverSeatSwitchFovBypass = true;
                                __state = true;
                            }
                        }
                    }

                    if (!__state &&
                        __1.TryCast<MovableVehicle>() != null &&
                        __1.TryCast<AutoTransportVehicle>() == null)
                    {
                        if (TryPromoteVehicleCrewSeats(__1))
                            return false;

                        // If driver is missing and custom promotion didn't swap (e.g., equal rank or injured driver edge case),
                        // let vanilla SwitchSeatAi fill the vacant driver seat cleanly!
                        return __0 && !__1.HasDriver();
                    }
                }
                catch { }
                return true;
            }

            public static Exception Finalizer(Vehicle __1, bool __state, Exception __exception)
            {
                _inAiSwitchSeatCall = false;
                if (__state)
                {
                    VisionPatches.AllowLoneDriverSeatSwitchFovBypass = false;
                }

                if (__exception == null && __1 != null && __1.Pointer != IntPtr.Zero && __1.peopleInside == 1)
                {
                    try
                    {
                        Seats mainSeat = __1.MainTurretSeat;
                        if (mainSeat != null && mainSeat.hasUnitSet && !AiCore.IsVehicleDriverSeat(__1, mainSeat))
                        {
                            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__1);
                            float holdUntil = Time.time + 8.0f;
                            if (vh != null && vh.LoneGunnerHoldUntil < holdUntil)
                                vh.LoneGunnerHoldUntil = holdUntil;
                        }
                    }
                    catch { }
                }

                return __exception;
            }
        }

        /// <summary>
        /// In vanilla PlayerController.SwitchSeat(int seatIndex) (0x1807D4EC1), multiplayer clients are blocked
        /// from switching into a seat (`!targetSeat.unitSet.GetSyncher().IsMine`) even when the occupant is an AI bot
        /// owned by the Host. Allow human players to always swap seats with AI bots (`occupant.IsAI() && !occupant.IsPlayer()`).
        /// </summary>
        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.SwitchSeat), new Type[] { typeof(int) })]
        public static class PlayerController_SwitchSeat_Patch
        {
            public static void Postfix(PlayerController __instance, int __0, ref bool __result)
            {
                try
                {
                    if (__result || !VisionConfig.EnableMod.Value || __instance == null)
                        return;

                    Vehicle veh = __instance.ControlledVehicle;
                    if (veh == null || veh.seats == null || __0 < 0 || __0 >= veh.seats.Length)
                        return;

                    if (veh.IsLocked() || veh.IsCoverDestroyed() || veh.IsDisabled() || __instance.selectedVehicleTurret == __0)
                        return;

                    Soldier playerSoldier = __instance.ControlledCharacter;
                    if (playerSoldier == null || !playerSoldier.IsAlive || !playerSoldier.CanSwicthSeat())
                        return;

                    Seats targetSeat = veh.seats[__0];
                    if (targetSeat == null || !targetSeat.hasUnitSet)
                        return;

                    Soldier occupant = targetSeat.unitSet;
                    if (occupant == null || !occupant.IsAI() || AiCore.IsAnyHumanPlayerSoldier(occupant))
                        return;

                    __instance.selectedVehicleTurret = __0;
                    Turret turret = targetSeat.connectedTurret;
                    if (VehicleGUI.instance != null)
                    {
                        VehicleGUI.instance.SelectTurret(turret, veh.name);
                    }
                    playerSoldier.SwitchSeat(targetSeat);
                    __result = true;
                }
                catch { }
            }
        }

        [ThreadStatic]
        private static bool _allowEmplacementTakeoverHasSpace;
        [ThreadStatic]
        private static Soldier _emplacementTakeoverInteractor;

        private static bool CanHumanTakeOverAiVehicleSeat(Vehicle veh, Soldier humanSoldier, out int takeSeatIdx, out bool isFullGroundTakeover)
        {
            takeSeatIdx = -1;
            isFullGroundTakeover = false;
            if (!VisionConfig.EnableMod.Value ||
                veh == null ||
                veh.Pointer == IntPtr.Zero ||
                humanSoldier == null ||
                humanSoldier.Pointer == IntPtr.Zero ||
                humanSoldier.IsAI() ||
                !humanSoldier.IsAlive ||
                humanSoldier.IsOnVehicle())
            {
                return false;
            }

            if (veh.IsLocked() || veh.IsDisabled() || veh.IsCoverDestroyed() || veh.IsAirVehicle())
                return false;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            bool isStatic = vh != null ? vh.IsStaticEmplacement : veh.TryCast<MovableVehicle>() == null;
            if (!isStatic)
            {
                if (!VisionConfig.EnableFullVehicleTakeover.Value)
                    return false;

                Rigidbody rb = AiCore.GetCachedVehicleRb(vh);
                // Only permit full-vehicle boarding displacement at <= 12 km/h (3.34 m/s)
                if (AiCore.IsUnityAlive(rb) && rb.velocity.sqrMagnitude > 3.35f * 3.35f)
                    return false;
                isFullGroundTakeover = true;
            }

            string vehFac = veh.GetVehicleFaction();
            string solFac = AiCore.GetCachedFaction(humanSoldier);
            if (!string.IsNullOrEmpty(vehFac) && !string.IsNullOrEmpty(solFac) && AiCore.AreEnemyFactions(vehFac, solFac))
                return false;

            var seats = veh.seats;
            if (seats == null || seats.Length == 0)
                return false;

            if (!isFullGroundTakeover)
            {
                Seats mainSeat = veh.MainTurretSeat;
                if (mainSeat != null &&
                    mainSeat.hasUnitSet &&
                    mainSeat.unitSet != null &&
                    mainSeat.unitSet.IsAI() &&
                    !AiCore.IsAnyHumanPlayerSoldier(mainSeat.unitSet))
                {
                    for (int i = 0; i < seats.Length; i++)
                    {
                        if (seats[i] != null && seats[i].Pointer == mainSeat.Pointer)
                        {
                            takeSeatIdx = i;
                            return true;
                        }
                    }
                }
            }

            // For movable ground vehicles, displace the lowest-priority AI seat first (Passenger > Commander > Secondary > Driver > Main Gunner)
            Seats mainTurretSeat = veh.MainTurretSeat;
            Turret mainTurret = veh.GetMainTurret(false);
            int bestDisplaceRank = -1;
            int bestSeat = -1;
            for (int i = 0; i < seats.Length; i++)
            {
                Seats s = seats[i];
                if (s == null ||
                    !s.hasUnitSet ||
                    s.unitSet == null ||
                    !s.unitSet.IsAI() ||
                    AiCore.IsAnyHumanPlayerSoldier(s.unitSet))
                {
                    continue;
                }

                if (!isFullGroundTakeover)
                {
                    takeSeatIdx = i;
                    return true;
                }

                int seatRank = GetVehicleSeatPriorityRank(veh, s, mainTurretSeat, mainTurret);
                // Prefer displacing non-gunner over main gunner
                int displaceScore = seatRank == 1 ? 0 : (seatRank == 0 ? 1 : seatRank);
                if (displaceScore > bestDisplaceRank)
                {
                    bestDisplaceRank = displaceScore;
                    bestSeat = i;
                }
            }

            takeSeatIdx = bestSeat;
            return takeSeatIdx >= 0;
        }

        private static bool ExecuteHumanTakeoverGetOnVehicle(Vehicle veh, Soldier humanSoldier)
        {
            if (!CanHumanTakeOverAiVehicleSeat(veh, humanSoldier, out int takeSeatIdx, out bool isFullGroundTakeover))
                return false;

            if (isFullGroundTakeover && veh.seats != null && takeSeatIdx >= 0 && takeSeatIdx < veh.seats.Length)
            {
                Seats targetSeat = veh.seats[takeSeatIdx];
                Soldier displaced = targetSeat != null ? targetSeat.unitSet : null;
                if (displaced != null && displaced.Pointer != IntPtr.Zero && displaced.IsAI() && !AiCore.IsAnyHumanPlayerSoldier(displaced))
                {
                    bool preserveStaticBinding = displaced.dontLeaveVehicle &&
                                                 veh.TryCast<MovableVehicle>() == null &&
                                                 !veh.IsLocked() &&
                                                 !veh.IsDisabled() &&
                                                 !veh.IsCoverDestroyed();
                    VehicleSeatArbiter.ClearPlayerSeatOrder(displaced);
                    ClearEmplacementAssignment(displaced.Pointer, markUnreachable: false);
                    if (preserveStaticBinding)
                    {
                        if (AiCore.GetRawTargetDestinationPtr(displaced) != veh.Pointer)
                            displaced.CoverPosition(veh.Cast<AiDestination>());
                        displaced.leftEmplacementTime = Time.time;
                    }
                    else if (displaced.dontLeaveVehicle)
                    {
                        displaced.dontLeaveVehicle = false;
                    }
                    if (displaced.IsOnVehicle())
                        veh.GetOffVehicle(displaced);

                    if (AiCore.TryGetSoldierHandles(displaced.Pointer, out AiCore.SoldierFastHandles dh))
                    {
                        dh.DisplacedByHumanUntil = Time.time + (preserveStaticBinding ? 4.0f : 45.0f);
                        dh.DisplacedFromVehiclePtr = veh.Pointer;
                    }
                    BotActionTrace.RecordEvent(displaced, BotTraceEventKind.EmplacementBail, preserveStaticBinding ? "player_takeover_keep" : "player_full_vehicle_takeover");
                }
            }

            veh.GetOnVehicle(takeSeatIdx, humanSoldier);
            return true;
        }

        [HarmonyPatch(typeof(VehicleDamagablePart), nameof(VehicleDamagablePart.GetInteractions))]
        public static class VehicleDamagablePart_GetInteractions_Patch
        {
            public static void Prefix(VehicleDamagablePart __instance, InventoryManager __0, out bool __state)
            {
                __state = false;
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.rootVeh == null || __0 == null)
                        return;

                    Soldier sol = __0.GetComponent<Soldier>();
                    if (sol != null && !sol.IsAI() && AiCore.IsLocalPlayerSoldier(sol) && !sol.IsOnVehicle())
                    {
                        _allowEmplacementTakeoverHasSpace = true;
                        _emplacementTakeoverInteractor = sol;
                        __state = true;
                    }
                }
                catch { }
            }

            public static Exception Finalizer(bool __state, Exception __exception)
            {
                if (__state)
                {
                    _allowEmplacementTakeoverHasSpace = false;
                    _emplacementTakeoverInteractor = null;
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.HasSpace))]
        public static class Vehicle_HasSpace_Patch
        {
            public static void Postfix(Vehicle __instance, ref bool __result)
            {
                if (__result || !_allowEmplacementTakeoverHasSpace || __instance == null || _emplacementTakeoverInteractor == null)
                    return;

                try
                {
                    if (CanHumanTakeOverAiVehicleSeat(__instance, _emplacementTakeoverInteractor, out _, out _))
                    {
                        __result = true;
                    }
                }
                catch { }
            }
        }

        private static bool ShouldBlockAiBoardingVehicle(Vehicle veh, Soldier soldier)
        {
            if (!VisionConfig.EnableMod.Value ||
                veh == null || veh.Pointer == IntPtr.Zero ||
                soldier == null || soldier.Pointer == IntPtr.Zero ||
                !soldier.IsAI())
            {
                return false;
            }

            if (!VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(
                    isAiSoldier: true,
                    vehicleLocked: veh.IsLocked(),
                    vehicleDisabled: veh.IsDisabled(),
                    vehicleCoverDestroyed: veh.IsCoverDestroyed(),
                    isAutoTransportOrLandingCraft: veh.TryCast<AutoTransportVehicle>() != null))
            {
                return false;
            }

            MarkVehicleUnreachableForBotAndSquad(soldier, veh, 120.0f);
            if (soldier.HasDestinationAssigned && AiCore.GetRawTargetDestinationPtr(soldier) == veh.Pointer)
                soldier.CoverPosition(null);
            return true;
        }

        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.GetOnVehicleBestPos))]
        public static class Vehicle_GetOnVehicleBestPos_Patch
        {
            public static bool Prefix(Vehicle __instance, Soldier __0, ref bool __result)
            {
                try
                {
                    if (ShouldBlockAiBoardingVehicle(__instance, __0))
                    {
                        __result = false;
                        return false;
                    }

                    if (TryBoardAiByVehicleSeatPriority(__instance, __0, out bool boarded))
                    {
                        __result = boarded;
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Vehicle __instance, Soldier __0, ref bool __result)
            {
                if (__result || !VisionConfig.EnableMod.Value || __instance == null || __0 == null || __0.IsAI())
                    return;

                try
                {
                    if (ExecuteHumanTakeoverGetOnVehicle(__instance, __0))
                        __result = true;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(VehicleWithWheels), nameof(VehicleWithWheels.GetOnVehicleBestPos))]
        public static class VehicleWithWheels_GetOnVehicleBestPos_Patch
        {
            public static bool Prefix(VehicleWithWheels __instance, Soldier __0, ref bool __result)
            {
                try
                {
                    if (ShouldBlockAiBoardingVehicle(__instance, __0))
                    {
                        __result = false;
                        return false;
                    }

                    if (TryBoardAiByVehicleSeatPriority(__instance, __0, out bool boarded))
                    {
                        __result = boarded;
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(VehicleWithWheels __instance, Soldier __0, ref bool __result)
            {
                if (__result || !VisionConfig.EnableMod.Value || __instance == null || __0 == null || __0.IsAI())
                    return;

                try
                {
                    if (ExecuteHumanTakeoverGetOnVehicle(__instance, __0))
                        __result = true;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(VehicleWithWheels), nameof(VehicleWithWheels.DropInfantry))]
        [CompatDomain(CompatYieldFlags.SmartApcDismount)]
        public static class VehicleWithWheels_DropInfantry_Patch
        {
            public static void Prefix(VehicleWithWheels __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartApcDismount, CompatYieldFlags.SmartApcDismount) ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    TrySwapTransportCrewSeats(__instance);
                }
                catch { }
            }
        }

        /// <summary>
        /// When a remote client human player switches into a vehicle seat occupied by a Host-owned AI bot,
        /// the Host receives `SyncSoldier.SyncUnitOnVehicle` -> `Vehicle.GetOnVehicle(seatIndex, playerSoldier)`.
        /// Relocate the displaced locally-owned AI bot into the player's previous seat (broadcasting its new seat
        /// across Photon), or cleanly dismount the bot when no spare seat exists (e.g., player taking over a full static gun).
        /// </summary>
        internal static void ReleaseAiClaimsOnPlayerTakeoverVehicle(Vehicle veh, Soldier player)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero || player == null)
                return;

            IntPtr vehPtr = veh.Pointer;
            Squad playerSq = player.joinedSquad;
            IntPtr playerSqPtr = playerSq != null ? playerSq.Pointer : IntPtr.Zero;
            bool isStaticEmp = veh.TryCast<MovableVehicle>() == null &&
                               veh.GetMainTurret(false) != null &&
                               veh.GetMainTurret(false).WeaponsCount() > 0;
            bool keepOwnSquadLoader = isStaticEmp &&
                                      playerSqPtr != IntPtr.Zero &&
                                      TryGetAvailableEmplacementOrTurretSeatIndex(veh, out _, out int openSeats) &&
                                      openSeats > 0;

            if (_assignedEmplacementVehicle.Count > 0)
            {
                _reusableExpiredEmplacementBots.Clear();
                foreach (var kv in _assignedEmplacementVehicle)
                {
                    if (kv.Value != vehPtr)
                        continue;

                    if (keepOwnSquadLoader &&
                        AiCore.TryGetSoldierHandles(kv.Key, out AiCore.SoldierFastHandles bh) &&
                        bh.Ref != null &&
                        bh.Ref.joinedSquad != null &&
                        bh.Ref.joinedSquad.Pointer == playerSqPtr)
                    {
                        continue;
                    }

                    _reusableExpiredEmplacementBots.Add(kv.Key);
                }

                for (int i = 0; i < _reusableExpiredEmplacementBots.Count; i++)
                {
                    IntPtr botPtr = _reusableExpiredEmplacementBots[i];
                    if (AiCore.TryGetSoldierHandles(botPtr, out AiCore.SoldierFastHandles bh) &&
                        AiCore.IsUnityAlive(bh.Ref) &&
                        !bh.Ref.IsOnVehicle() &&
                        !(bh.Ref.dontLeaveVehicle && isStaticEmp) &&
                        AiCore.ResolveTargetDestination(bh) != AiCore.CachedDestKind.None &&
                        bh.CachedDestPtr == vehPtr)
                    {
                        bh.Ref.CoverPosition(null);
                    }
                    ClearEmplacementAssignment(botPtr, markUnreachable: false);
                }
                _reusableExpiredEmplacementBots.Clear();
            }

            if (_squadOrderedToVehicle.Count > 0)
            {
                _reusableExpiredEmplacementBots.Clear();
                foreach (var kv in _squadOrderedToVehicle)
                {
                    if (kv.Value == vehPtr && (!keepOwnSquadLoader || kv.Key != playerSqPtr))
                        _reusableExpiredEmplacementBots.Add(kv.Key);
                }

                for (int i = 0; i < _reusableExpiredEmplacementBots.Count; i++)
                {
                    _squadOrderedToVehicle.Remove(_reusableExpiredEmplacementBots[i]);
                }
                _reusableExpiredEmplacementBots.Clear();
            }
        }

        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.GetOnVehicle))]
        [CompatDomain(CompatYieldFlags.SmartApcDismount)]
        public static class Vehicle_GetOnVehicle_Patch
        {
            public struct SeatSwapState
            {
                public Soldier DisplacedBot;
                public int OldSeatIdx;
            }

            public static void Prefix(Vehicle __instance, int __0, Soldier __1, out SeatSwapState __state)
            {
                __state = default;
                __state.OldSeatIdx = -1;
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __1 == null || __1.IsAI())
                        return;

                    var seats = __instance.seats;
                    if (seats == null || __0 < 0 || __0 >= seats.Length)
                        return;

                    Seats targetSeat = seats[__0];
                    Soldier existing = targetSeat != null ? targetSeat.unitSet : null;
                    if (existing == null || existing.Pointer == __1.Pointer || !AiCore.IsLocallyOwnedBot(existing))
                        return;

                    int oldIdx = -1;
                    if (__1.IsOnVehicle())
                    {
                        Vehicle curVeh = __1.GetCurrentVehicle();
                        if (curVeh != null && curVeh.Pointer == __instance.Pointer)
                        {
                            Seats oldSeat = __1.GetCurrentVehicleSeat();
                            if (oldSeat != null)
                                oldIdx = oldSeat.GetSeatIndexInVehicle();
                        }
                    }

                    if (oldIdx < 0)
                    {
                        TryGetBestPriorityVehicleSeatIndex(__instance, out oldIdx, excludeSeatIdx: __0);
                    }

                    if (oldIdx < 0)
                    {
                        bool preserveStaticBinding = existing.dontLeaveVehicle &&
                                                     __instance.TryCast<MovableVehicle>() == null &&
                                                     !__instance.IsLocked() &&
                                                     !__instance.IsDisabled() &&
                                                     !__instance.IsCoverDestroyed();
                        if (preserveStaticBinding)
                        {
                            ClearEmplacementAssignment(existing.Pointer, markUnreachable: false);
                            if (AiCore.GetRawTargetDestinationPtr(existing) != __instance.Pointer)
                                existing.CoverPosition(__instance.Cast<AiDestination>());
                            existing.leftEmplacementTime = Time.time;
                            if (AiCore.TryGetSoldierHandles(existing.Pointer, out AiCore.SoldierFastHandles edh))
                            {
                                edh.DisplacedFromVehiclePtr = __instance.Pointer;
                                edh.DisplacedByHumanUntil = Time.time + 4.0f;
                            }
                            if (existing.IsOnVehicle())
                            {
                                BotActionTrace.RecordEvent(existing, BotTraceEventKind.EmplacementBail, "player_takeover_keep");
                                __instance.GetOffVehicle(existing);
                            }
                        }
                        else
                        {
                            ClearEmplacementAssignment(existing.Pointer, markUnreachable: true, 22.0f);
                            if (existing.dontLeaveVehicle)
                                existing.dontLeaveVehicle = false;
                            existing.CoverPosition(null);
                            if (existing.IsOnVehicle())
                            {
                                BotActionTrace.RecordEvent(existing, BotTraceEventKind.EmplacementBail, "player_takeover");
                                __instance.GetOffVehicle(existing);
                            }
                        }
                        return;
                    }

                    __state.DisplacedBot = existing;
                    __state.OldSeatIdx = oldIdx;
                }
                catch { }
            }

            public static void Postfix(Vehicle __instance, int __0, Soldier __1, SeatSwapState __state)
            {
                try
                {
                    if (__instance != null && __instance.Pointer != IntPtr.Zero &&
                        __1 != null && !AiCore.IsNeutralFaction(__1.faction))
                    {
                        AiCore.VehicleFastHandles fvh = AiCore.GetOrCreateVehicleHandles(__instance);
                        if (fvh != null)
                            fvh.LastKnownFaction = __1.faction;
                        RegisterVehicleCrewSquad(__instance, __1);
                        if (AiCore.IsAnyHumanPlayerSoldier(__1))
                            ReleaseAiClaimsOnPlayerTakeoverVehicle(__instance, __1);
                        else if (fvh != null &&
                                 __instance.IsTransportVehicle() &&
                                 ModCompat.IsEnabled(VisionConfig.EnableSmartApcDismount, CompatYieldFlags.SmartApcDismount))
                        {
                            fvh.TransportCrewSwapDone = TrySwapTransportCrewSeats(__instance);
                            if (!fvh.TransportCrewSwapDone)
                                fvh.TransportSwapRetryUntil = Time.time + 3.0f;
                        }
                    }

                    if (__0 == 0 && __instance != null && __instance.IsAirVehicle() && __1 != null && __1.IsAlive)
                    {
                        VehiclePlane vp = __instance.TryCast<VehiclePlane>();
                        if (vp != null)
                        {
                            AiCore.VehicleFastHandles pvh = AiCore.GetOrCreateVehicleHandles(vp);
                            ReleaseAirborneSpawnHold(vp, pvh);
                            if (AiCore.IsLocallyOwnedSoldier(__1))
                            {
                                BeginPlaneHotStartWindow(vp, allowAiPilot: true, forceRecheck: AiCore.IsLocalPlayerSoldier(__1));
                            }
                        }
                    }

                    if (__state.DisplacedBot == null || !__state.DisplacedBot.IsAlive || __instance == null)
                        return;

                    if (__state.OldSeatIdx >= 0 && __state.OldSeatIdx != __0 &&
                        __instance.seats != null && __state.OldSeatIdx < __instance.seats.Length)
                    {
                        __instance.GetOnVehicle(__state.OldSeatIdx, __state.DisplacedBot);
                    }
                }
                catch { }
            }
        }

        // =====================================================================
        // Vanilla Co-op Fix: VehicleSpawner Reservation Lock (Double-Booking Prevention)
        // Prevents a second player in Co-op from spawning into the same freshly spawned
        // plane/tank during the Photon RespondSpawnOnvehicle -> SyncUnitOnVehicle round-trip.
        // =====================================================================
        private static readonly Dictionary<IntPtr, float> _spawnerReserveUntil = new Dictionary<IntPtr, float>(32);

        internal static void ResetSpawnerReservations()
        {
            _spawnerReserveUntil.Clear();
            _lastCoopVehicleOrderSentTime = 0f;
        }

        [HarmonyPatch(typeof(VehicleSpawner), nameof(VehicleSpawner.SpawnVehicle))]
        public static class VehicleSpawner_SpawnVehicle_Patch
        {
            public static void Postfix(VehicleSpawner __instance, Vehicle __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __result == null ||
                        __result.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    if (Photon.Pun.PhotonNetwork.InRoom && AiCore.IsMasterClient())
                    {
                        _spawnerReserveUntil[__instance.Pointer] = Time.time + 3.5f;
                    }

                    if (__result.IsAirVehicle())
                    {
                        VehiclePlane vp = __result.TryCast<VehiclePlane>();
                        if (vp != null)
                        {
                            TryStartAirborneSpawnHold(vp);
                        }
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(VehicleSpawner), nameof(VehicleSpawner.IsAvailable))]
        public static class VehicleSpawner_IsAvailable_Patch
        {
            public static bool Prefix(VehicleSpawner __instance, ref bool __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !Photon.Pun.PhotonNetwork.InRoom ||
                        !AiCore.IsMasterClient() ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return true;
                    }

                    if (_spawnerReserveUntil.TryGetValue(__instance.Pointer, out float reserveUntil))
                    {
                        if (Time.time < reserveUntil)
                        {
                            Vehicle sv = __instance.spawnedVehicle;
                            if (sv != null && sv.Pointer != IntPtr.Zero && sv.IsOperative() && !sv.IsDisabled())
                            {
                                __result = false;
                                return false;
                            }
                        }
                        _spawnerReserveUntil.Remove(__instance.Pointer);
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SetPoseVehicle))]
        internal static class Soldier_SetPoseVehicle_Patch
        {
            public static bool Prefix(Soldier __instance, bool __0)
            {
                try
                {
                    if (_isModSettingVehiclePose || !VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                        return true;

                    // Never interfere with boarding/exiting pose resets or off-vehicle calls (Soldier.SetOnVehicle)
                    if (!AiCore.IsOnVehicleFast(__instance) || __instance.IsEnteringVehicle || __instance.IsExitingFromVehicle())
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h))
                        return true;

                    Seats seat = __instance.currentVehicleSeat;
                    if (seat == null || seat.seat == null || !seat.seat.canCrouch)
                        return true;

                    Vehicle seatVeh = seat.seatVehicle ?? __instance.GetCurrentVehicle();
                    bool isDriverSeat = AiCore.IsVehicleDriverSeat(seatVeh, seat);
                    bool isOpenExposed = seat.showUnitSet;
                    if (isDriverSeat || !isOpenExposed)
                        return true;

                    float now = AiCore.FastTime;
                    if (__0) // standing == true
                    {
                        if (VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(
                                true,
                                false,
                                true,
                                AiCore.GetSuppressionFast(__instance),
                                now,
                                h.VehicleCrouchDwellUntil))
                        {
                            return false;
                        }
                    }
                    else // standing == false (vanilla AIVehicle.Update ducking at supp >= 50)
                    {
                        if (__instance.m_pose == SoldierPose.Crouch)
                            return false;
                        if (Photon.Pun.PhotonNetwork.InRoom && !AiCore.TryConsumeBotRpcBudget(0.60f))
                            return false;
                        float jitter01 = (AiCore.GetDeterministicHash(h.Ptr, 71) & 63) / 63.0f;
                        h.VehicleCrouchDwellUntil = now + 3.5f + jitter01 * 1.5f;
                    }
                }
                catch { }
                return true;
            }
        }
    }
}
