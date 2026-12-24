using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        /// <summary>
        /// Vanilla LostVehicles Casualty Attribution Fix:
        /// In vanilla OnDisableVehicle, BattleManager.OnTankKilled(GetVehicleFaction()) fails whenever the blast/hit
        /// kills the last seated crewman first or the crew bailed out seconds before cook-off (GetVehicleFaction() returns null/"").
        /// Cache the last non-civilian crew faction per vehicle and credit BattleManager.OnTankKilled once on MasterClient!
        /// </summary>
        private static void TryCreditDestroyedVehicleCasualty(Vehicle veh, bool hadNoLiveCrewFaction)
        {
            if (!VisionConfig.EnableMod.Value ||
                !AiCore.IsMasterClient() ||
                veh == null ||
                veh.Pointer == IntPtr.Zero ||
                veh.TryCast<MovableVehicle>() == null)
            {
                return;
            }

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh == null || vh.CreditedDestroyed)
                return;
            vh.CreditedDestroyed = true;

            if (!hadNoLiveCrewFaction)
                return;

            string lastFaction = vh.LastKnownFaction;
            if (!string.IsNullOrEmpty(lastFaction) &&
                lastFaction != "Civilian")
            {
                BattleManager.OnTankKilled(lastFaction);
                AiCore.LogDebug("CasualtyFix", $"Credited destroyed {lastFaction} vehicle '{veh.name}' (crew already dead/bailed).");
            }
        }

        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.OnDisableVehicle))]
        public static class Vehicle_OnDisableVehicle_Patch
        {
            public static bool Prefix(Vehicle __instance, out bool __state)
            {
                __state = false;
                try
                {
                    if (__instance != null)
                    {
                        if (__instance.IsDisabled() &&
                            VisionConfig.EnableMod.Value &&
                            VisionConfig.EnableMultiplayerBattleStatSyncFix.Value)
                        {
                            return false;
                        }

                        if (!__instance.IsDisabled())
                        {
                            string curFac = __instance.GetVehicleFaction();
                            __state = string.IsNullOrEmpty(curFac) || curFac == "Civilian";
                        }
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Vehicle __instance, bool __state)
            {
                try
                {
                    if (__instance != null && __instance.IsDisabled())
                    {
                        if (BehaviorTelemetry.IsEnabled)
                            BehaviorTelemetry.RecordVehicleDisabled(__instance);
                        TryCreditDestroyedVehicleCasualty(__instance, __state);
                        TryCreditEnemyVehicleDisableToLocalPlayer(__instance, directPlayerHit: false);
                        RecordVehicleDisabledAttribution(__instance);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(MovableVehicle), nameof(MovableVehicle.OnDisableVehicle))]
        public static class MovableVehicle_OnDisableVehicle_Patch
        {
            public static bool Prefix(MovableVehicle __instance, out bool __state)
            {
                __state = false;
                try
                {
                    if (__instance != null)
                    {
                        if (__instance.IsDisabled() &&
                            VisionConfig.EnableMod.Value &&
                            VisionConfig.EnableMultiplayerBattleStatSyncFix.Value)
                        {
                            return false;
                        }

                        if (!__instance.IsDisabled())
                        {
                            string curFac = __instance.GetVehicleFaction();
                            __state = string.IsNullOrEmpty(curFac) || curFac == "Civilian";
                        }
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(MovableVehicle __instance, bool __state)
            {
                try
                {
                    if (__instance != null && __instance.IsDisabled())
                    {
                        if (BehaviorTelemetry.IsEnabled)
                            BehaviorTelemetry.RecordVehicleDisabled(__instance);
                        TryCreditDestroyedVehicleCasualty(__instance, __state);
                        TryCreditEnemyVehicleDisableToLocalPlayer(__instance, directPlayerHit: false);
                        RecordVehicleDisabledAttribution(__instance);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Vehicle), nameof(Vehicle.OnRepaired))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class Vehicle_OnRepaired_Patch
        {
            public static void Postfix(Vehicle __instance)
            {
                try
                {
                    if (__instance != null && __instance.Pointer != IntPtr.Zero)
                    {
                        AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__instance);
                        if (vh != null)
                        {
                            vh.CreditedDestroyed = false;
                            vh.CrewRetreatedFrom = false;
                        }
                        if (VisionConfig.EnableMod.Value &&
                            ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair))
                        {
                            MovableVehicle mov = __instance.TryCast<MovableVehicle>();
                            if (mov != null && mov.Pointer != IntPtr.Zero)
                            {
                                if (vh != null && !vh.MobilityPartsChecked)
                                {
                                    CheckBrokenWheelsOrTracks(mov, vh, out _, out _);
                                }
                                bool anyTrackStillBroken = false;
                                if (vh != null && vh.CachedTrackParts != null)
                                {
                                    var tracks = vh.CachedTrackParts;
                                    for (int i = 0; i < tracks.Length; i++)
                                    {
                                        VehicleDamageableTrackPart tp = tracks[i];
                                        if (tp != null && tp.Pointer != IntPtr.Zero && tp.TrackIsBroken)
                                        {
                                            anyTrackStillBroken = true;
                                            tp.SetTracksDestroyed(false);
                                        }
                                    }
                                }
                                if (mov.GetDamageFor(VehicleInternalPart.tracks) <= 0)
                                {
                                    mov.RepairPart(VehicleInternalPart.tracks, 100);
                                }
                                if (anyTrackStillBroken)
                                {
                                    mov.SetTracksMeshDestroyed(false);
                                }
                            }
                        }
                        NotifyVehicleRepairedForPtfo(__instance.Pointer);
                    }
                }
                catch { }
            }
        }

        private static void RegisterVehicleCrewSquad(Vehicle veh, Soldier occupant)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero || occupant == null || occupant.Pointer == IntPtr.Zero)
                return;

            Squad sq = occupant.joinedSquad;
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.isChargeSquad || veh.IsTransportVehicle())
                return;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh == null || vh.IsParachute || vh.IsStaticEmplacement)
                return;

            if (vh.IsPlane || vh.IsAir)
            {
                if (sq.isOpenForJoiners)
                {
                    var units = sq.units;
                    int uCount = units != null ? units.Count : 0;
                    Vector3 vPos = veh.transform != null ? veh.transform.position : Vector3.zero;
                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive)
                            continue;
                        if (AiCore.IsCoreInfantrySpecialist(u))
                            return;
                        if (!u.IsOnVehicle() && u.transform != null && (u.transform.position - vPos).sqrMagnitude > 40.0f * 40.0f)
                            return;
                    }
                }

                AiCore.MarkConfirmedPlaneCrewSquad(sq);
                if (AiCore.IsConfirmedPlaneCrewSquad(sq))
                    vh.LastKnownCrewSquad = sq;
                return;
            }

            if (sq.isOpenForJoiners)
                return;

            if (vh.IsTank)
            {
                AiCore.MarkConfirmedVehicleCrewSquad(sq);
                if (AiCore.IsTrueVehicleCrewSquad(sq))
                    vh.LastKnownCrewSquad = sq;
                return;
            }

            VehicleWithWheels wheeled = veh.TryCast<VehicleWithWheels>();
            if (wheeled != null && wheeled.RetreatCrewOnDestroy() && !wheeled.IsTransportVehicle())
            {
                AiCore.MarkConfirmedVehicleCrewSquad(sq);
                if (AiCore.IsTrueVehicleCrewSquad(sq))
                    vh.LastKnownCrewSquad = sq;
            }
        }

        private static void RegisterPlaneCrewFromSeats(VehiclePlane vp)
        {
            if (vp == null || vp.Pointer == IntPtr.Zero || vp.IsTransportVehicle() || vp.seats == null)
                return;

            AiCore.VehicleFastHandles pvh = AiCore.GetOrCreateVehicleHandles(vp);
            var seats = vp.seats;
            int len = seats.Length;
            for (int i = 0; i < len; i++)
            {
                Seats s = seats[i];
                Soldier u = s != null ? s.unitSet : null;
                if (u != null && u.Pointer != IntPtr.Zero)
                {
                    if (!AiCore.IsNeutralFaction(u.faction) && pvh != null)
                        pvh.LastKnownFaction = u.faction;
                    RegisterVehicleCrewSquad(vp, u);
                }
            }
        }

        internal static bool AssignCrewSquadRetreatTask(
            Squad crewSq,
            string faction,
            Vector3 originPos,
            bool allowWaterSurface,
            bool replaceExistingIfFar)
        {
            if (crewSq == null || crewSq.Pointer == IntPtr.Zero || crewSq.CountMembers <= 0)
                return false;

            if (AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(crewSq))
                return false;

            MissionTaskRetreat existingRet = crewSq.currentTask != null
                ? crewSq.currentTask.TryCast<MissionTaskRetreat>()
                : null;
            if (existingRet != null)
            {
                if (!replaceExistingIfFar)
                    return false;

                Vector3 curDest = existingRet.GetTaskDestination();
                Vector3 dFlat = curDest - originPos;
                dFlat.y = 0f;
                if (dFlat.sqrMagnitude <= 210.0f * 210.0f)
                    return false;

                try
                {
                    if (existingRet.gui != null && existingRet.gui.gameObject != null)
                        UnityEngine.Object.Destroy(existingRet.gui.gameObject);
                    existingRet.RemoveTaskForever();
                }
                catch { }
            }
            else if (IsSquadOnRetreatTask(crewSq))
            {
                return false;
            }

            if (AiCore.IsNeutralFaction(faction))
            {
                var units = crewSq.units;
                int uCount = units != null ? units.Count : 0;
                for (int i = 0; i < uCount; i++)
                {
                    Soldier u = units[i];
                    if (u != null && u.Pointer != IntPtr.Zero && !AiCore.IsNeutralFaction(u.faction))
                    {
                        faction = u.faction;
                        break;
                    }
                }
            }

            if (AiCore.IsNeutralFaction(faction))
                return false;

            if (!AiCore.TryComputeCrewRetreatDestination(faction, originPos, out Vector3 retreatPos, allowWaterSurface))
                return false;

            var retTask = new MissionTaskRetreat(retreatPos, crewSq, false);
            crewSq.currentTask = retTask.Cast<SquadTask>();
            if (crewSq.IsPlayerInSquad())
            {
                RecordNotifiedPlayerSquadTask(crewSq.currentTask);
                NotifyPlayerSquadTaskUpdated(crewSq);
                AiCore.TryShowLocalPlayerRadioHint(
                    crewSq,
                    $"Squad Order: Retreat to friendly lines \u2014 {AiCore.FormatRelativeBearingAndDistance(originPos, retreatPos)}",
                    requireLeader: false,
                    minInterval: 8.0f);
            }

            Soldier leader = crewSq.Leader;
            if (!AiCore.HasAnyHumanPlayerInSquad(crewSq) && leader != null && leader.IsAlive && AiCore.IsLocallyOwnedBot(leader))
            {
                TrySayTacticalVoice(leader, crewSq, VoiceManager.VoiceClip.timeToRetreat, 0.25f);
                crewSq.HoldArea(retreatPos, 15.0f, false);
            }

            if (VisionConfig.DebugLogging.Value)
            {
                AiCore.LogDebug(
                    "CrewBailout",
                    $"{faction} crew '{crewSq.squadName}' assigned Retreat ({Vector3.Distance(originPos, retreatPos):F0}m rearward, playerSquad={crewSq.IsPlayerInSquad()}).");
            }

            return true;
        }

        internal static bool HandlePlaneRetreatCrew(AIPlane aiPlane)
        {
            if (aiPlane == null)
                return true;

            VehiclePlane veh = aiPlane.veh;
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return true;

            // Replace vanilla AIPlane.RetreatCrew (0x180572ED0), which:
            //   1) Crashes with NullReferenceException on all sp_ME_ / V2 maps where BattleManager.instance.currentPhase == null,
            //   2) Silently skips MissionTaskRetreat over water/ocean or outside Terrain bounds, and
            //   3) Computes the retreat point mid-air before parachutes drift 200m-500m away!
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh != null)
                vh.CrewRetreatedFrom = true;

            Soldier sampleCrew = null;
            var seats = veh.seats;
            if (seats != null)
            {
                int seatCount = seats.Length;
                for (int i = 0; i < seatCount; i++)
                {
                    Seats seat = seats[i];
                    Soldier unit = seat != null ? seat.unitSet : null;
                    if (unit == null || unit.Pointer == IntPtr.Zero)
                        continue;

                    if (sampleCrew == null)
                        sampleCrew = unit;

                    RegisterVehicleCrewSquad(veh, unit);

                    Syncher syn = unit.GetSyncher();
                    if (syn == null || !syn.OwnSyncher)
                        continue;

                    unit.CoverPosition(null);
                    if (AiCore.TryGetSoldierHandles(unit.Pointer, out var unitHandles))
                        unitHandles.Stance.LocalCoverProtectedUntil = 0f;
                    ClearEmplacementAssignment(unit.Pointer, markUnreachable: false);

                    if (unit.IsAI() && unit.IsAlive && !unit.IsInjured && !unit.IsDead)
                    {
                        BotActionTrace.RecordEvent(unit, BotTraceEventKind.VehicleBailout, "disabled_vehicle_bailout");
                        veh.GetOffVehicle(unit);
                    }
                }
            }

            if (veh.IsTransportVehicle())
                return false;

            Squad crewSq = sampleCrew != null ? sampleCrew.joinedSquad : null;
            if ((crewSq == null || crewSq.Pointer == IntPtr.Zero) &&
                vh != null &&
                vh.LastKnownCrewSquad != null &&
                vh.LastKnownCrewSquad.Pointer != IntPtr.Zero)
            {
                crewSq = vh.LastKnownCrewSquad;
            }

            if (crewSq != null)
            {
                AiCore.MarkConfirmedPlaneCrewSquad(crewSq);

                // If the plane crashed/burned on the ground, assign Retreat immediately.
                // If airborne, UpdateGroundedCrewRetreatTasks() assigns Retreat right where the parachutes actually touch down!
                if (veh.isGrounded && veh.transform != null)
                {
                    string fac = sampleCrew != null ? sampleCrew.faction : null;
                    if (string.IsNullOrEmpty(fac) && vh != null)
                        fac = vh.LastKnownFaction;
                    AssignCrewSquadRetreatTask(crewSq, fac, veh.transform.position, allowWaterSurface: true, replaceExistingIfFar: true);
                }
            }

            return false;
        }

        private static bool HasIntactFlyablePlaneNearby(Vector3 pos, float maxRadius)
        {
            var allVehicles = Vehicle.allVehicles;
            if (allVehicles == null)
                return false;

            float rSq = maxRadius * maxRadius;
            int vCount = allVehicles.Count;
            for (int i = 0; i < vCount; i++)
            {
                Vehicle veh = allVehicles[i];
                if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null || veh.IsDisabled())
                    continue;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
                if (vh == null || vh.CrewRetreatedFrom || (!vh.IsPlane && !vh.IsAir) || vh.IsParachute || veh.IsTransportVehicle())
                    continue;

                if (!veh.CanFight())
                    continue;

                Vector3 d = veh.transform.position - pos;
                d.y = 0f;
                if (d.sqrMagnitude <= rSq)
                    return true;
            }

            return false;
        }

        private static bool IsNearFriendlyAirfieldOrSpawn(string faction, Vector3 pos)
        {
            if (!string.IsNullOrEmpty(faction) &&
                AiCore.TryGetNearestFriendlySpawnPosition(faction, pos, out Vector3 spawnPos))
            {
                Vector3 d = spawnPos - pos;
                d.y = 0f;
                if (d.sqrMagnitude <= 260.0f * 260.0f)
                    return true;
            }

            int rsCount = _activeRepairStations.Count;
            for (int i = 0; i < rsCount; i++)
            {
                RepairStation rs = _activeRepairStations[i];
                if (rs == null || rs.Pointer == IntPtr.Zero || rs.transform == null)
                    continue;

                Vector3 d = rs.transform.position - pos;
                d.y = 0f;
                if (d.sqrMagnitude <= 200.0f * 200.0f)
                    return true;
            }

            return false;
        }

        private static void EvaluateGroundedAircrewSquad(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.CountMembers <= 0)
                return;

            Soldier localPlayerGrounded = null;
            Vector3 groundSum = Vector3.zero;
            int groundedCount = 0;
            bool anyAliveInActivePlane = false;
            bool anyAliveInParachute = false;
            bool localPlayerInPlaneOrChute = false;
            string faction = null;

            var units = sq.units;
            int uCount = units != null ? units.Count : 0;
            for (int uIdx = 0; uIdx < uCount; uIdx++)
            {
                Soldier u = units[uIdx];
                if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || u.transform == null)
                    continue;

                if (string.IsNullOrEmpty(faction) && !AiCore.IsNeutralFaction(u.faction))
                    faction = u.faction;

                bool isLocalPlayer = AiCore.IsLocalPlayerSoldier(u);
                if (u.IsOnVehicle())
                {
                    Vehicle curVeh = u.GetCurrentVehicle();
                    AiCore.VehicleFastHandles cvh = AiCore.GetOrCreateVehicleHandles(curVeh);
                    if (cvh != null && cvh.IsParachute)
                    {
                        anyAliveInParachute = true;
                        if (isLocalPlayer)
                            localPlayerInPlaneOrChute = true;
                        continue;
                    }

                    if (curVeh != null && !curVeh.IsDisabled() && (cvh == null || !cvh.CrewRetreatedFrom))
                    {
                        anyAliveInActivePlane = true;
                        if (isLocalPlayer)
                            localPlayerInPlaneOrChute = true;
                    }
                    continue;
                }

                Vector3 uPos = u.transform.position;
                float groundY = Mathf.Max(0f, ResourcesManager.GetTerrainAltitude(uPos, 0f));
                if (uPos.y > groundY + 18.0f &&
                    !AiCore.RaycastEnvironment(uPos + Vector3.up * 0.8f, Vector3.down, 18.0f, u.transform.root, out _))
                {
                    anyAliveInParachute = true;
                    if (isLocalPlayer)
                        localPlayerInPlaneOrChute = true;
                    continue;
                }

                groundSum += uPos;
                groundedCount++;
                if (isLocalPlayer)
                    localPlayerGrounded = u;
            }

            if (groundedCount == 0 || localPlayerInPlaneOrChute)
                return;

            if (localPlayerGrounded == null && (anyAliveInActivePlane || anyAliveInParachute))
                return;

            Vector3 groundPos = localPlayerGrounded != null
                ? localPlayerGrounded.transform.position
                : (groundSum / groundedCount);

            if (HasIntactFlyablePlaneNearby(groundPos, 45.0f) && IsNearFriendlyAirfieldOrSpawn(faction, groundPos))
                return;

            AssignCrewSquadRetreatTask(sq, faction, groundPos, allowWaterSurface: true, replaceExistingIfFar: true);
        }

        private static void EvaluateGroundedLocalPlayerTankCrew(Soldier localPlayer, Squad sq)
        {
            if (localPlayer == null ||
                sq == null ||
                !localPlayer.IsAlive ||
                localPlayer.IsOnVehicle() ||
                localPlayer.transform == null ||
                IsSquadOnRetreatTask(sq) ||
                sq.SomeoneIsRepairing())
            {
                return;
            }

            var allVehicles = Vehicle.allVehicles;
            if (allVehicles == null)
                return;

            Vector3 pPos = localPlayer.transform.position;
            Soldier mech = sq.GetMechanic();
            bool squadHasMechanic = mech != null && mech.IsAlive && mech.GetRepairTools() != null;
            bool hasDisabledCrewVehNearby = false;

            int vCount = allVehicles.Count;
            for (int i = 0; i < vCount; i++)
            {
                Vehicle veh = allVehicles[i];
                if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null || veh.IsAirVehicle() || veh.IsTransportVehicle())
                    continue;

                float dSq = (veh.transform.position - pPos).sqrMagnitude;
                if (dSq > 65.0f * 65.0f)
                    continue;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
                if ((vh != null && vh.CrewRetreatedFrom) ||
                    (veh.IsDisabled() && (!veh.CanBeRepaired() || !squadHasMechanic)))
                {
                    if (vh != null &&
                        vh.LastKnownCrewSquad != null &&
                        vh.LastKnownCrewSquad.Pointer == sq.Pointer)
                    {
                        hasDisabledCrewVehNearby = true;
                    }
                    continue;
                }

                if (dSq <= 45.0f * 45.0f &&
                    !veh.IsLocked() &&
                    !veh.IsCoverDestroyed() &&
                    (!veh.IsDisabled() || (veh.CanBeRepaired() && squadHasMechanic)))
                {
                    string vf = GetVehicleCrewFaction(veh);
                    if (string.IsNullOrEmpty(vf) || vf == "Civilian" || AiCore.AreSameSideFactions(localPlayer.faction, vf))
                        return;
                }
            }

            if (hasDisabledCrewVehNearby)
            {
                AssignCrewSquadRetreatTask(sq, localPlayer.faction, pPos, allowWaterSurface: false, replaceExistingIfFar: false);
            }
        }

        /// <summary>
        /// Returns true if the soldier carries a non-pistol, non-AT primary firearm with loaded or reserve ammo.
        /// </summary>
        internal static bool HasRealPrimaryWithAmmo(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            for (int slot = 0; slot <= 2; slot++)
            {
                GenericGun g = soldier.GetHeldGun(slot);
                if (g != null && !g.IsPistol() && !g.IsAtWeapon() && (g.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g)))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Returns true if an eligible open friendly infantry squad with an alive foot leader exists within <paramref name="maxRadius"/>.
        /// </summary>
        internal static bool HasNearbyOpenFriendlyInfantrySquad(Squad selfSq, string faction, Vector3 originPos, float maxRadius)
        {
            if (string.IsNullOrEmpty(faction))
                return false;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var squads = AiCore.WorldSquads;
            IntPtr mySqPtr = selfSq != null ? selfSq.Pointer : IntPtr.Zero;
            float maxSq = maxRadius * maxRadius;

            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot other = ref squads[i];
                if (!other.LeaderIsAlive ||
                    other.Ptr == mySqPtr ||
                    other.IsVehicleCrew ||
                    other.LeaderOnVehicle ||
                    other.Faction != faction)
                {
                    continue;
                }

                int cap = other.IsPlayerInSquad ? 8 : 10;
                if (other.UnitCount >= cap)
                    continue;

                if ((other.RefPos - originPos).sqrMagnitude <= maxSq)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true if a grounded AI tank/vehicle crew should stay on foot to reinforce nearby friendly infantry instead of retreating.
        /// </summary>
        internal static bool ShouldGroundedTankCrewStayAndJoinInfantry(Squad sq, string faction, Vector3 originPos)
        {
            if (sq == null ||
                sq.Pointer == IntPtr.Zero ||
                sq.units == null ||
                string.IsNullOrEmpty(faction) ||
                AiCore.IsConfirmedPlaneCrewSquad(sq))
            {
                return false;
            }

            bool optInScavengeAndFight = VisionConfig.BailedCrewScavengeAndFight != null &&
                                         VisionConfig.BailedCrewScavengeAndFight.Value;
            if (optInScavengeAndFight)
            {
                return VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(
                    optInScavengeAndFight: true,
                    isAirCrew: false,
                    isOnRetreatTask: IsSquadOnRetreatTask(sq),
                    hasNearbyOpenFriendlyInfantrySquad: false,
                    hasRealPrimaryWithAmmo: false,
                    isAggressiveCrewPersonality: false);
            }

            bool hasNearbyOpenInf = HasNearbyOpenFriendlyInfantrySquad(sq, faction, originPos, 85.0f);
            if (!hasNearbyOpenInf)
                return false;

            int uCount = sq.units.Count;
            for (int i = 0; i < uCount; i++)
            {
                Soldier u = sq.units[i];
                if (u == null || u.Pointer == IntPtr.Zero || u.IsDead || u.IsInjured || u.HasSurrended())
                    continue;

                SoldierPersonality pers = GetPersonality(u);
                bool isAggressiveCrew = pers == SoldierPersonality.TankCrew_Brawler ||
                                        pers == SoldierPersonality.LightCrew_Outrider ||
                                        pers == SoldierPersonality.LightCrew_Escort;
                if (VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(
                        optInScavengeAndFight: false,
                        isAirCrew: false,
                        isOnRetreatTask: false,
                        hasNearbyOpenFriendlyInfantrySquad: hasNearbyOpenInf,
                        hasRealPrimaryWithAmmo: HasRealPrimaryWithAmmo(u),
                        isAggressiveCrewPersonality: isAggressiveCrew))
                {
                    return true;
                }
            }

            return false;
        }

        private static void EvaluateGroundedAiTankCrewSquad(Squad sq)
        {
            if (sq == null ||
                sq.units == null ||
                sq.units.Count == 0 ||
                AiCore.IsConfirmedPlaneCrewSquad(sq) ||
                !AiCore.IsTrueVehicleCrewSquad(sq) ||
                IsSquadOnRetreatTask(sq) ||
                sq.SomeoneIsRepairing())
            {
                return;
            }

            Soldier sampleCrew = null;
            int uCount = sq.units.Count;
            for (int i = 0; i < uCount; i++)
            {
                Soldier u = sq.units[i];
                if (u == null || u.Pointer == IntPtr.Zero || u.IsDead || u.HasSurrended() || u.transform == null)
                    continue;

                if (u.IsOnVehicle() || u.IsReachingVehicleToMount() || u.IsEnteringVehicle || u.VehicleToOperate() != null)
                    return;

                if (sampleCrew == null && !u.IsInjured)
                    sampleCrew = u;
            }

            if (sampleCrew == null)
                return;

            Vector3 crewPos = sampleCrew.transform.position;
            Soldier mech = sq.GetMechanic();
            bool squadHasMechanic = mech != null && mech.IsAlive && mech.GetRepairTools() != null;
            string myFaction = AiCore.GetCachedFaction(sampleCrew);

            var allVehicles = Vehicle.allVehicles;
            if (allVehicles != null)
            {
                int vCount = allVehicles.Count;
                for (int i = 0; i < vCount; i++)
                {
                    Vehicle veh = allVehicles[i];
                    if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null || veh.IsAirVehicle() || veh.IsTransportVehicle())
                        continue;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
                    if ((vh != null && vh.CrewRetreatedFrom) || veh.IsLocked() || veh.IsCoverDestroyed())
                        continue;

                    if (veh.IsDisabled() && (!veh.CanBeRepaired() || !squadHasMechanic))
                        continue;

                    if ((veh.transform.position - crewPos).sqrMagnitude > 48.0f * 48.0f)
                        continue;

                    string vf = GetVehicleCrewFaction(veh);
                    if (string.IsNullOrEmpty(vf) || vf == "Civilian" || AiCore.AreSameSideFactions(myFaction, vf))
                        return;
                }
            }

            // Allow local self-defense if enemy soldiers are already within close-quarters 24m
            AiCore.EnsureWorldSnapshot();
            var soldiers = AiCore.WorldSoldiers;
            int sCount = AiCore.WorldSoldierCount;
            for (int i = 0; i < sCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                if (!sSnap.HasSurrendered &&
                    !sSnap.IsInjured &&
                    AiCore.AreEnemyFactions(myFaction, sSnap.Faction) &&
                    (sSnap.Pos - crewPos).sqrMagnitude <= 24.0f * 24.0f)
                {
                    return;
                }
            }

            if (ShouldGroundedTankCrewStayAndJoinInfantry(sq, myFaction, crewPos))
                return;

            AssignCrewSquadRetreatTask(sq, myFaction, crewPos, allowWaterSurface: false, replaceExistingIfFar: false);
        }

        public static void UpdateGroundedCrewRetreatTasks()
        {
            if (!VisionConfig.EnableMod.Value)
                return;

            float now = Time.time;
            if (now < _nextGroundedCrewRetreatCheckTime)
                return;
            _nextGroundedCrewRetreatCheckTime = now + 1.0f;

            try
            {
                AiCore.FlushExpiredRetreatDespawningSoldiers(now);
                IntPtr localPlayerSqPtr = IntPtr.Zero;
                PlayerController pc = PlayerController.currentController;
                Soldier localPlayer = pc != null ? pc.ControlledCharacter : null;
                if (localPlayer != null && localPlayer.Pointer != IntPtr.Zero && localPlayer.IsAlive)
                {
                    Squad pSq = localPlayer.joinedSquad;
                    if (pSq != null && pSq.Pointer != IntPtr.Zero)
                    {
                        localPlayerSqPtr = pSq.Pointer;
                        if (AiCore.IsConfirmedPlaneCrewSquad(pSq))
                        {
                            EvaluateGroundedAircrewSquad(pSq);
                        }
                        else if (AiCore.IsTrueVehicleCrewSquad(pSq))
                        {
                            EvaluateGroundedLocalPlayerTankCrew(localPlayer, pSq);
                        }
                    }
                }

                AiCore.EnsureWorldSnapshot();
                int sqCount = AiCore.WorldSquadCount;
                var squads = AiCore.WorldSquads;
                for (int i = 0; i < sqCount; i++)
                {
                    Squad sq = squads[i].Ref;
                    if (sq == null || sq.Pointer == IntPtr.Zero || sq.Pointer == localPlayerSqPtr)
                        continue;

                    if (AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(sq))
                        continue;

                    if (AiCore.IsConfirmedPlaneCrewSquad(sq))
                    {
                        EvaluateGroundedAircrewSquad(sq);
                    }
                    else if (AiCore.IsTrueVehicleCrewSquad(sq))
                    {
                        EvaluateGroundedAiTankCrewSquad(sq);
                    }
                }
            }
            catch { }
        }

        private struct PendingStaggeredBailout
        {
            public Soldier Unit;
            public Vehicle Veh;
            public float ExitAtTime;
            public Vector3 WreckPos;
        }

        private static readonly List<PendingStaggeredBailout> _pendingStaggeredBailouts = new List<PendingStaggeredBailout>(16);

        private static bool IsPendingStaggeredBailout(IntPtr unitPtr)
        {
            for (int i = 0; i < _pendingStaggeredBailouts.Count; i++)
            {
                Soldier u = _pendingStaggeredBailouts[i].Unit;
                if (u != null && u.Pointer == unitPtr)
                    return true;
            }
            return false;
        }

        private static void ExecuteCrewmanHatchExit(Soldier unit, Vehicle veh, Vector3 wreckPos, float now, bool shoutBailout)
        {
            if (unit == null || unit.Pointer == IntPtr.Zero || veh == null || veh.Pointer == IntPtr.Zero)
                return;
            if (!unit.IsAI() || !unit.IsAlive || unit.IsInjured || unit.IsDead || !unit.IsOnVehicle() || !AiCore.IsLocallyOwnedBot(unit))
                return;

            unit.CoverPosition(null);
            ClearEmplacementAssignment(unit.Pointer, markUnreachable: false);
            if (AiCore.TryGetSoldierHandles(unit.Pointer, out var unitHandles))
            {
                unitHandles.Stance.LocalCoverProtectedUntil = 0f;
                SoldierPersonality crewPers = GetPersonality(unit);
                float baseShock = (crewPers == SoldierPersonality.TankCrew_Brawler || crewPers == SoldierPersonality.Pilot_Disciplined)
                    ? 2.1f
                    : ((crewPers == SoldierPersonality.TankCrew_Support || crewPers == SoldierPersonality.LightCrew_Escort) ? 3.5f : 2.8f);
                unitHandles.Goap.BailoutShockUntil = now + baseShock + (AiCore.GetDeterministicHash(unit.Pointer, 79) & 7) * 0.08f;
                unitHandles.Goap.BailoutWreckPos = wreckPos;
            }

            if (shoutBailout)
            {
                VoiceManager.VoiceClip bailClip = AiCore.GetVehicleHullDamage01(veh) >= 0.90f
                    ? VoiceManager.VoiceClip.getOutTankOnFire
                    : VoiceManager.VoiceClip.getOutTankDestroyed;
                TrySayTacticalVoice(unit, unit.joinedSquad, bailClip, 0.05f);
            }

            BotActionTrace.RecordEvent(unit, BotTraceEventKind.VehicleBailout, "disabled_vehicle_bailout");
            veh.GetOffVehicle(unit);
        }

        internal static void ProcessPendingStaggeredBailouts(float now)
        {
            if (_pendingStaggeredBailouts.Count == 0)
                return;

            for (int i = _pendingStaggeredBailouts.Count - 1; i >= 0; i--)
            {
                PendingStaggeredBailout entry = _pendingStaggeredBailouts[i];
                if (now < entry.ExitAtTime)
                    continue;

                _pendingStaggeredBailouts.RemoveAt(i);
                try
                {
                    ExecuteCrewmanHatchExit(entry.Unit, entry.Veh, entry.WreckPos, now, shoutBailout: false);
                }
                catch { }
            }
        }

        private static bool HasEnemySoldierNearPosition(
            Vector3 center,
            string friendlyFaction,
            float maxHorizDist,
            float maxVertDist)
        {
            if (string.IsNullOrEmpty(friendlyFaction))
                return false;

            AiCore.EnsureWorldSnapshot();
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            float maxDistSq = maxHorizDist * maxHorizDist;
            for (int i = 0; i < solCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                if (sSnap.HasSurrendered || sSnap.IsInjured || !AiCore.AreEnemyFactions(friendlyFaction, sSnap.Faction))
                    continue;

                Vector3 d = sSnap.Pos - center;
                if (Mathf.Abs(d.y) > maxVertDist)
                    continue;

                if ((d.x * d.x + d.z * d.z) <= maxDistSq)
                    return true;
            }
            return false;
        }

        internal static void TryEvaluateLoneDriverCombatOrBailout(
            AIVehicle aiVeh,
            Vehicle veh,
            AiCore.VehicleFastHandles vh,
            float now)
        {
            if (aiVeh == null || veh == null || vh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                return;

            if (!AiCore.IsLocallyOwnedVehicle(veh) ||
                AiCore.IsAnyHumanPlayerInsideVehicle(veh) ||
                veh.IsAirVehicle() ||
                veh.IsTransportVehicle() ||
                veh.IsDisabled() ||
                AiCore.IsVehicleInWater(veh) ||
                !vh.IsWheeledOrTank)
            {
                return;
            }

            int inside = veh.peopleInside;
            if (vh.LastObservedPeopleInside > 0 && inside < vh.LastObservedPeopleInside)
                vh.LastCrewLossTime = now;
            vh.LastObservedPeopleInside = inside;

            if (now < vh.NextLoneDriverEvalTime)
                return;
            vh.NextLoneDriverEvalTime = now + 0.6f;

            if (inside != 1)
                return;

            var seats = veh.seats;
            if (seats == null || seats.Length == 0)
                return;

            Soldier sole = null;
            Seats fallbackArmedTurretSeat = null;
            Seats anyArmedTurretSeat = null;
            int seatCount = seats.Length;
            for (int i = 0; i < seatCount; i++)
            {
                Seats s = seats[i];
                if (s == null)
                    continue;

                Soldier u = s.unitSet;
                if (sole == null && u != null && u.IsAlive)
                    sole = u;

                if (s.hasTurret && s.connectedTurret != null && s.connectedTurret.WeaponsCount() > 0)
                {
                    if (anyArmedTurretSeat == null)
                        anyArmedTurretSeat = s;
                    if (fallbackArmedTurretSeat == null && HasAnyEmplacementTurretAmmo(veh, s.connectedTurret))
                        fallbackArmedTurretSeat = s;
                }
            }

            if (sole == null ||
                !sole.IsAlive ||
                AiCore.IsAnyHumanPlayerSoldier(sole) ||
                !AiCore.IsLocallyOwnedBot(sole) ||
                sole.dontLeaveVehicle ||
                (sole.Params != null && sole.Params.neverLeaveVehicle))
            {
                return;
            }

            Seats mainSeat = veh.MainTurretSeat;
            Seats activeWeaponSeat = mainSeat != null ? mainSeat : (fallbackArmedTurretSeat ?? anyArmedTurretSeat);
            Turret mainTurret = activeWeaponSeat != null ? activeWeaponSeat.connectedTurret : veh.GetMainTurret(false);
            bool vehicleHasWeaponSystem = mainTurret != null && mainTurret.WeaponsCount() > 0;
            bool hasUsableWeapon = vehicleHasWeaponSystem && HasAnyEmplacementTurretAmmo(veh, mainTurret);

            // Condition A: Dry/unarmed 1-man combat vehicle (had turret weapon(s), now dry) -> bail out to scavenge/join infantry or retreat.
            if (vehicleHasWeaponSystem && !hasUsableWeapon)
            {
                aiVeh.RetreatCrew();
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug("CrewBailout", $"{AiCore.GetCachedFaction(sole)} lone driver abandoned dry combat vehicle '{veh.name}'.");
                }
                return;
            }

            Vector3 vehPos = veh.transform.position;
            string soleFac = AiCore.GetCachedFaction(sole);

            // Condition B: Open-top/exposed turret seat lost its gunner under close threat/blast -> bail out cleanly
            // instead of driving aimless circles or climbing straight into the exposed seat under close fire.
            if (activeWeaponSeat != null && activeWeaponSeat.showUnitSet && !activeWeaponSeat.hasUnitSet)
            {
                bool selfDanger = sole.isBleeding || sole.GetSuppressionValue() >= 48f;
                bool nearBlast = VisionPatches.TryGetNearestRecentExplosion(vehPos, 14.0f, 2.5f, out _, out _);
                bool enemySwarmed = !selfDanger && !nearBlast && HasEnemySoldierNearPosition(vehPos, soleFac, 28.0f, 8.0f);

                if (selfDanger || nearBlast || (enemySwarmed && (!vh.IsTank || (now - vh.LastCrewLossTime) <= 20.0f)))
                {
                    vh.EmplacementHazardCooldownUntil = now + 28.0f;
                    aiVeh.RetreatCrew();
                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug("CrewBailout", $"{soleFac} lone driver bailed exposed/swarmed vehicle '{veh.name}'.");
                    }
                    return;
                }
            }

            // Condition C: Armed vehicle without MainTurretSeat (e.g., gun-truck/halftrack with secondary turret seat only)
            // while lone driver is stuck at the wheel: stop and hop onto the gun when enemies are nearby!
            if (mainSeat == null &&
                fallbackArmedTurretSeat != null &&
                !fallbackArmedTurretSeat.hasUnitSet &&
                veh.HasDriver() &&
                hasUsableWeapon &&
                now >= vh.EmplacementHazardCooldownUntil)
            {
                bool threatNear = HasEnemySoldierNearPosition(vehPos, soleFac, 75.0f, 12.0f);
                if (!threatNear && !string.IsNullOrEmpty(soleFac))
                {
                    RefreshCombinedArmsIntelIfNeeded();
                    const float engageDistSq = 75.0f * 75.0f;
                    for (int c = 0; c < _knownEnemyClusters.Count; c++)
                    {
                        var cl = _knownEnemyClusters[c];
                        if (AiCore.AreEnemyFactions(soleFac, cl.Faction) &&
                            (cl.Position - vehPos).sqrMagnitude <= engageDistSq)
                        {
                            threatNear = true;
                            break;
                        }
                    }
                }

                if (threatNear)
                {
                    if (aiVeh.resumeDriveTime < now + 1.5f)
                        aiVeh.resumeDriveTime = now + 1.5f;
                    sole.SwitchSeat(fallbackArmedTurretSeat);
                    vh.LoneGunnerHoldUntil = now + 10.0f;
                }
            }
        }

        [HarmonyPatch(typeof(AIVehicle), nameof(AIVehicle.RetreatCrew))]
        public static class AIVehicle_RetreatCrew_Patch
        {
            public static bool Prefix(AIVehicle __instance)
            {
                if (!VisionConfig.EnableMod.Value || __instance == null)
                    return true;

                Vehicle veh = __instance.veh;
                if (veh == null || veh.Pointer == IntPtr.Zero)
                    return true;

                try
                {
                    if (!veh.IsAirVehicle())
                    {
                        MovableVehicle mov = veh.TryCast<MovableVehicle>();
                        bool hullDoomed = AiCore.IsVehicleHullDoomed(veh, mov);
                        Turret mainTurret = veh.MainTurretSeat != null ? veh.MainTurretSeat.connectedTurret : veh.GetMainTurret(false);
                        bool hasWeaponSys = mainTurret != null && mainTurret.WeaponsCount() > 0;
                        bool hasUsableAmmo = hasWeaponSys && HasAnyEmplacementTurretAmmo(veh, mainTurret);
                        bool tracksBroken = veh.TryCast<VehicleTank>() != null &&
                                            mov != null &&
                                            mov.GetDamageFor(VehicleInternalPart.tracks) <= 0;
                        bool engineDead = mov != null &&
                                          (!mov.CanStartEngine || mov.GetPercentageDamageFor(VehicleInternalPart.engine) <= 0.05f);
                        bool canDrive = !engineDead && !tracksBroken;
                        bool crewHasTool = false;
                        var crewSeats = veh.seats;
                        if (crewSeats != null)
                        {
                            for (int s = 0; s < crewSeats.Length; s++)
                            {
                                Soldier u = crewSeats[s]?.unitSet;
                                if (u != null && u.IsAlive && (u.hasTools || u.GetRepairTools() != null))
                                {
                                    crewHasTool = true;
                                    break;
                                }
                            }
                        }

                        if (!Logic.ArmorFacingAndBailoutPolicy.ShouldAbandonImmobilizedVehicle(
                                hullBurningOrDoomed: hullDoomed,
                                crewHasRepairTool: crewHasTool,
                                hasWeaponSystem: hasWeaponSys,
                                hasUsableAmmo: hasUsableAmmo,
                                canDrive: canDrive,
                                weaponOperational: hasWeaponSys))
                        {
                            return false;
                        }
                    }
                    if (VisionConfig.EnableEmergentDecisionEngine != null &&
                        VisionConfig.EnableEmergentDecisionEngine.Value &&
                        EmergentRuntimeBridge.TryEvaluateEmergentVehicleCrew(veh, out bool allowEmergentBail, out _) &&
                        !allowEmergentBail)
                    {
                        return false;
                    }

                    // Replace vanilla AIVehicle.RetreatCrew (0x18057B980), which crashes/fails on V2 & water spawns.
                    // Short-circuit once all crew have already exited an empty burning hulk so destroyed tanks stop thrashing!
                    AiCore.VehicleFastHandles bailVh = AiCore.GetOrCreateVehicleHandles(veh);
                    bool alreadyRetreated = bailVh != null && bailVh.CrewRetreatedFrom;
                    if (bailVh != null)
                        bailVh.CrewRetreatedFrom = true;

                    float now = Time.time;
                    Vector3 wreckPos = veh.transform != null ? veh.transform.position : Vector3.zero;
                    int exitOrderIdx = 0;
                    Soldier sampleCrew = null;
                    var seats = veh.seats;
                    if (seats != null)
                    {
                        int seatCount = seats.Length;
                        for (int i = 0; i < seatCount; i++)
                        {
                            Seats seat = seats[i];
                            Soldier unit = seat != null ? seat.unitSet : null;
                            if (unit == null || unit.Pointer == IntPtr.Zero)
                                continue;

                            if (sampleCrew == null)
                                sampleCrew = unit;

                            if (unit.joinedSquad != null)
                            {
                                // Classify while unit is still seated inside veh (even for remote-owned crew in Co-op)!
                                RegisterVehicleCrewSquad(veh, unit);
                                AiCore.IsTrueVehicleCrewSquad(unit.joinedSquad);
                            }

                            Syncher syn = unit.GetSyncher();
                            if (syn == null || !syn.OwnSyncher)
                                continue;

                            sampleCrew = unit;
                            if (IsPendingStaggeredBailout(unit.Pointer))
                                continue;

                            if (unit.IsAI() && unit.IsAlive && !unit.IsInjured && !unit.IsDead)
                            {
                                if (exitOrderIdx == 0)
                                {
                                    ExecuteCrewmanHatchExit(unit, veh, wreckPos, now, shoutBailout: true);
                                }
                                else if (_pendingStaggeredBailouts.Count < 32)
                                {
                                    float delay = exitOrderIdx * 0.35f + (AiCore.GetDeterministicHash(unit.Pointer, 41) & 7) * 0.05f;
                                    _pendingStaggeredBailouts.Add(new PendingStaggeredBailout
                                    {
                                        Unit = unit,
                                        Veh = veh,
                                        ExitAtTime = now + delay,
                                        WreckPos = wreckPos
                                    });
                                }
                                exitOrderIdx++;
                            }
                            else
                            {
                                unit.CoverPosition(null);
                                if (AiCore.TryGetSoldierHandles(unit.Pointer, out var unitHandles))
                                    unitHandles.Stance.LocalCoverProtectedUntil = 0f;
                                ClearEmplacementAssignment(unit.Pointer, markUnreachable: false);
                            }
                        }
                    }

                    if (alreadyRetreated && sampleCrew == null)
                        return false;

                    VehicleWithWheels wheeled = veh.TryCast<VehicleWithWheels>();
                    if (wheeled != null && !wheeled.RetreatCrewOnDestroy())
                        return false;

                    if (veh.IsTransportVehicle())
                        return false;

                    Squad crewSq = sampleCrew != null ? sampleCrew.joinedSquad : null;
                    if ((crewSq == null || crewSq.Pointer == IntPtr.Zero) &&
                        bailVh != null &&
                        bailVh.LastKnownCrewSquad != null &&
                        bailVh.LastKnownCrewSquad.Pointer != IntPtr.Zero)
                    {
                        crewSq = bailVh.LastKnownCrewSquad;
                    }

                    if (crewSq != null && !crewSq.isOpenForJoiners)
                    {
                        AiCore.MarkConfirmedVehicleCrewSquad(crewSq);
                    }

                    if (crewSq != null && AiCore.IsTrueVehicleCrewSquad(crewSq) && !AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(crewSq))
                    {
                        string fac = sampleCrew != null ? sampleCrew.faction : null;
                        if (string.IsNullOrEmpty(fac) && bailVh != null)
                            fac = bailVh.LastKnownFaction;

                        Vector3 originPos = veh.transform != null
                            ? veh.transform.position
                            : (crewSq.Leader != null && crewSq.Leader.transform != null ? crewSq.Leader.transform.position : Vector3.zero);

                        if (AiCore.HasAnyHumanPlayerInSquad(crewSq) || !ShouldGroundedTankCrewStayAndJoinInfantry(crewSq, fac, originPos))
                        {
                            AssignCrewSquadRetreatTask(crewSq, fac, originPos, allowWaterSurface: false, replaceExistingIfFar: false);
                        }
                        else if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug(
                                "CrewBailout",
                                $"{fac} tank crew '{crewSq.squadName}' staying on foot to scavenge & reinforce nearby infantry.");
                        }
                    }
                }
                catch { }

                return false;
            }
        }

        // =====================================================================
        // Vanilla AI Fix: Smart Emplacement, Tank & Plane Munition Selection (TurretGun.SelectBestAmmo)
        // Fixes four compounding vanilla issues in TurretGun.SelectBestAmmo (0x18083C3D0) & BulletData (0x1807ABB80):
        // 1) Vanilla BulletData.IsHe() (0x1807ABB80) returns TRUE for ShellType.APHE (3)! Almost every tank and
        //    AT-gun emplacement (Pak 38/40, ZiS-3, 88mm, Panzer III/IV/Tiger, T-34, Sherman) uses APHE in slot 0.
        // 2) Vanilla GetBestAmmoIndexForInfantry (0x180836A9C) and GetBestAmmoIndexForPlane (0x180836D8E) skip any
        //    TurretWeapon where reloadEndTime > Time.time, so single-gun emplacements (which immediately start
        //    reloading after firing) never switch from AP/APHE to HE!
        // 3) Vanilla classifies unarmored trucks/jeeps (VehicleWithWheels) as tanks requiring APCR, and classifies
        //    soldiers seated inside enclosed tanks as foot infantry.
        // 4) Against armor, vanilla ignores distance penetration falloff (CalculateMmPenetrationWithFallof) and
        //    post-penetration APHE lethality vs solid APCR/HEAT.
        // =====================================================================
        internal static bool IsTrueHeOrAntiInfantryRound(BulletData bd)
        {
            if (bd == null)
                return false;
            ShellType st = bd.shellType;
            return st == ShellType.HE ||
                   st == ShellType.Rocket ||
                   bd.IsFire() ||
                   bd.IsShotgun() ||
                   bd.IsFlak();
        }

        internal static bool IsSmokeShellRound(BulletData bd)
        {
            return bd != null && (bd.shellType == ShellType.Smoke || bd.IsSmoke());
        }

        internal static bool HasTurretSmokeShellAmmo(Turret turret)
        {
            TurretGun tg = turret != null ? turret.TryCast<TurretGun>() : null;
            if (tg == null || tg.weapons == null || tg.weapons.Length == 0)
                return false;

            Vehicle rootVeh = tg.rootVehicle;
            InventoryManager inv = rootVeh != null ? rootVeh.GetInventory() : null;
            var weapons = tg.weapons;
            for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
            {
                TurretWeapon w = weapons[wIdx];
                if (w == null || w.ammos == null)
                    continue;

                bool refreshedInv = false;
                var ammos = w.ammos;
                for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                {
                    if (!HasTurretWeaponAmmoInSlot(w, aIdx, inv, ref refreshedInv))
                        continue;

                    BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                    if (IsSmokeShellRound(bd))
                        return true;
                }
            }
            return false;
        }

        internal static float GetVehicleMaxHullArmorMm(Vehicle veh, AiCore.VehicleFastHandles vh = null)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return 0f;

            if (vh == null)
                vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh != null && vh.CachedMaxHullArmorMm >= 0f)
                return vh.CachedMaxHullArmorMm;

            if (veh.IsStatic() || veh.IsAirVehicle())
            {
                if (vh != null)
                    vh.CachedMaxHullArmorMm = 0f;
                return 0f;
            }

            float maxArmor = (vh != null ? vh.IsTank : veh.TryCast<VehicleTank>() != null) ? 25f : 0f;
            var parts = veh.damageableParts;
            if (parts != null)
            {
                int count = parts.Count;
                for (int i = 0; i < count; i++)
                {
                    VehicleDamagablePart p = parts[i];
                    if (p == null) continue;
                    if (p.TryCast<VehicleDamageableWheelPart>() != null ||
                        p.TryCast<VehicleDamageableTrackPart>() != null ||
                        p.TryCast<VehicleDamagableDetachablePart>() != null)
                    {
                        continue;
                    }
                    float a = (float)(int)p.armorThickness;
                    if (a > maxArmor)
                        maxArmor = a;
                }
            }
            if (vh != null)
                vh.CachedMaxHullArmorMm = maxArmor;
            return maxArmor;
        }

        /// <summary>
        /// Returns true if a weapon <paramref name="turret"/> possesses an available munition capable of
        /// penetrating or disabling <paramref name="targetVeh"/> at <paramref name="dist"/> meters.
        /// Commander cupolas (<c>TurretCommander</c>) always return true so commanders keep spotting armor,
        /// while bow/coax MGs or out-of-AP light guns return false so they stop fruitlessly plinking heavy tanks.
        /// </summary>
        internal static bool CanTurretEffectivelyDamageArmoredVehicle(Turret turret, Vehicle targetVeh, float dist, AiCore.VehicleFastHandles targetVh = null)
        {
            if (targetVeh == null || targetVeh.Pointer == IntPtr.Zero || targetVeh.IsAirVehicle())
                return true;

            float armorMm = GetVehicleMaxHullArmorMm(targetVeh, targetVh);
            if (armorMm < 8.0f)
                return true;

            if (turret == null || turret.Pointer == IntPtr.Zero || turret.TryCast<TurretCommander>() != null)
                return true;

            TurretGun tg = turret.TryCast<TurretGun>();
            if (tg == null || tg.weapons == null || tg.weapons.Length == 0)
                return true;

            Vehicle rootVeh = tg.rootVehicle;
            InventoryManager inv = rootVeh != null ? rootVeh.GetInventory() : null;
            float penNeed = armorMm * 0.65f;
            float checkDist = Mathf.Max(5.0f, dist);
            var weapons = tg.weapons;

            for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
            {
                TurretWeapon w = weapons[wIdx];
                if (w == null || w.ammos == null)
                    continue;

                bool refreshedInv = false;
                var ammos = w.ammos;
                for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                {
                    if (!HasTurretWeaponAmmoInSlot(w, aIdx, inv, ref refreshedInv))
                        continue;

                    BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                    if (bd == null)
                        continue;

                    float effPen = Mathf.Max(bd.CalculateMmPenetrationWithFallof(checkDist), bd.explosion_penetration);
                    if (effPen >= penNeed)
                        return true;

                    // Dedicated anti-tank / tank cannons (>= 30mm AP/HEAT) can still track, flank-penetrate, or disable heavy tanks
                    // even when front glacis thickness exceeds straight-on penetration; never blind them against enemy armor!
                    if (bd.caliber >= 30.0f && !IsTrueHeOrAntiInfantryRound(bd) && (effPen >= 24.0f || effPen >= armorMm * 0.40f))
                        return true;

                    // Heavy >= 50mm HE shells can still track/de-crew armor when AP rounds run dry.
                    if (bd.caliber >= 50.0f && IsTrueHeOrAntiInfantryRound(bd))
                        return true;
                }
            }

            return false;
        }

        internal static bool HasTurretWeaponAmmoInSlot(
            TurretWeapon w,
            int aIdx,
            InventoryManager inv,
            ref bool refreshedInv)
        {
            if (w == null)
                return false;
            if (w.loadedAmmo_id == aIdx && w.loadedAmmoCount > 0)
                return true;

            var ammos = w.ammos;
            if (ammos == null || aIdx < 0 || aIdx >= ammos.Length)
                return false;

            TurretWeaponBullet slot = ammos[aIdx];
            if (slot == null)
                return false;

            if (slot.totalStoredAmmo <= 0 && !refreshedInv && inv != null && inv.inventory != null)
            {
                refreshedInv = true;
                w.RefresStoredAmmoCount(inv.inventory);
            }
            return slot.totalStoredAmmo > 0;
        }

        internal static int GetTurretWeaponAmmoCountInSlot(
            TurretWeapon w,
            int aIdx,
            InventoryManager inv,
            ref bool refreshedInv)
        {
            if (w == null)
                return 0;

            int count = (w.loadedAmmo_id == aIdx && w.loadedAmmoCount > 0) ? w.loadedAmmoCount : 0;
            var ammos = w.ammos;
            if (ammos == null || aIdx < 0 || aIdx >= ammos.Length)
                return count;

            TurretWeaponBullet slot = ammos[aIdx];
            if (slot == null)
                return count;

            if (slot.totalStoredAmmo <= 0 && !refreshedInv && inv != null && inv.inventory != null)
            {
                refreshedInv = true;
                w.RefresStoredAmmoCount(inv.inventory);
            }
            return count + Mathf.Max(0, slot.totalStoredAmmo);
        }

        [HarmonyPatch(typeof(TurretGun), nameof(TurretGun.SelectBestAmmo), new Type[] { typeof(Spottable) })]
        [CompatDomain(CompatYieldFlags.SmartVehicleAmmoSelection)]
        public static class TurretGun_SelectBestAmmo_Patch
        {
            public static void Postfix(TurretGun __instance, Spottable __0, ref bool __result)
            {
                if (!VisionConfig.EnableMod.Value ||
                    !ModCompat.IsEnabled(VisionConfig.EnableSmartVehicleAmmoSelection, CompatYieldFlags.SmartVehicleAmmoSelection) ||
                    __instance == null ||
                    __0 == null ||
                    __0.Pointer == IntPtr.Zero)
                {
                    return;
                }

                EvaluateSelectBestAmmoPostfix(__instance, __0.Pointer, __0, ref __result);
            }

            private static void EvaluateSelectBestAmmoPostfix(TurretGun __instance, IntPtr targetPtr, Spottable targetOrNull, ref bool __result)
            {
                try
                {
                    if (__instance == null || targetPtr == IntPtr.Zero)
                        return;

                    var weapons = __instance.weapons;
                    if (weapons == null || weapons.Length == 0)
                        return;

                    int selW = __instance.selectedWeapon_id;
                    int selA = __instance.selectedAmmo_id;
                    float now = AiCore.FastTime;
                    Vehicle rootVeh = __instance.rootVehicle;
                    InventoryManager inv = rootVeh != null ? rootVeh.GetInventory() : null;

                    // 1. Classify target without pool eviction: Aircraft vs. Armored Vehicle (Hull >= 8mm) vs. Soft/Infantry/Emplacement
                    bool isAirTarget;
                    bool isArmoredTarget = false;
                    float targetArmorMm = 0f;
                    Soldier targetSol = null;
                    Vehicle targetVeh = null;

                    AiCore.TryResolveSpottableByPtr(targetPtr, out AiCore.SoldierFastHandles tgtSolH, out AiCore.VehicleFastHandles tgtVehH, out _);
                    if (tgtVehH != null)
                    {
                        isAirTarget = tgtVehH.IsAir;
                        targetVeh = tgtVehH.Ref;
                    }
                    else if (tgtSolH != null)
                    {
                        isAirTarget = false;
                        targetSol = tgtSolH.Ref;
                    }
                    else
                    {
                        targetOrNull ??= AiCore.GetCachedSpottableByPtr(targetPtr);
                        if (ReferenceEquals(targetOrNull, null))
                            return;
                        isAirTarget = targetOrNull.IsAirVehicle();
                        if (!isAirTarget)
                        {
                            targetSol = targetOrNull.TryCast<Soldier>();
                            targetVeh = targetOrNull.TryCast<Vehicle>();
                        }
                    }

                    if (!isAirTarget)
                    {
                        if (targetVeh == null && targetSol != null && AiCore.IsOnVehicleFast(targetSol))
                        {
                            Vehicle seatVeh = targetSol.GetCurrentVehicle();
                            if (seatVeh != null && seatVeh.Pointer != IntPtr.Zero)
                            {
                                if (seatVeh.IsAirVehicle())
                                {
                                    isAirTarget = true;
                                }
                                else
                                {
                                    Seats seat = targetSol.GetCurrentVehicleSeat();
                                    bool exposedSeat = seat != null && seat.showUnitSet;
                                    if (!exposedSeat)
                                        targetVeh = seatVeh;
                                }
                            }
                        }

                        if (targetVeh != null && !isAirTarget)
                        {
                            targetArmorMm = GetVehicleMaxHullArmorMm(targetVeh);
                            if (targetArmorMm >= 8.0f)
                                isArmoredTarget = true;
                        }
                    }

                    int targetW = -1;
                    int targetA = -1;

                    if (isAirTarget)
                    {
                        AiCore.TurretFastTraits tTraits = AiCore.GetCachedTurretTraits(__instance);
                        if (rootVeh != null &&
                            !rootVeh.IsAirVehicle() &&
                            tTraits.VehHandles != null &&
                            tTraits.VehHandles.IsTank &&
                            !tTraits.IsSecondaryTurret &&
                            !tTraits.IsExposedCrewSeat &&
                            !tTraits.IsAA &&
                            tTraits.MaxElevationDeg < 45.0f)
                        {
                            return;
                        }

                        // Aircraft target: prioritize Flak / Time-Fuse Flak, then rapid-fire AA autocannon/MG, then highest plane efficiency
                        float bestAirScore = -1f;
                        for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
                        {
                            TurretWeapon w = weapons[wIdx];
                            if (w == null || w.ammos == null)
                                continue;

                            bool refreshedInv = false;
                            bool isReady = w.nextReloadEnd <= now;
                            bool isRapidFire = !w.IsLowFireRate();
                            var ammos = w.ammos;
                            for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                            {
                                if (!HasTurretWeaponAmmoInSlot(w, aIdx, inv, ref refreshedInv))
                                    continue;

                                BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                                if (bd == null)
                                    continue;

                                float score = bd.GetEfficiencyAgainstPlanes();
                                if (bd.IsFlak())
                                    score += 50f;
                                if (isRapidFire)
                                    score += 20f;
                                if (isReady)
                                    score += 12f;

                                if (score > bestAirScore)
                                {
                                    bestAirScore = score;
                                    targetW = wIdx;
                                    targetA = aIdx;
                                }
                            }
                        }
                    }
                    else if (isArmoredTarget)
                    {
                        // Armored target (Tank, Armored Car, Halftrack with >= 8mm armor):
                        // Evaluate effective penetration at target distance (CalculateMmPenetrationWithFallof),
                        // preferring APHE when penetration suffices to pierce the target's armor, and APCR/HEAT when
                        // maximum penetration is required. Fall back to heavy HE (>= 37mm) before coaxial MGs.
                        float dist = __instance.transform != null
                            ? Vector3.Distance(
                                __instance.transform.position,
                                (tgtVehH != null && AiCore.IsUnityAlive(tgtVehH.Tr))
                                    ? AiCore.FastGetPosition(tgtVehH.Tr)
                                    : (targetVeh != null && targetVeh.transform != null
                                        ? targetVeh.transform.position
                                        : (targetOrNull ??= AiCore.GetCachedSpottableByPtr(targetPtr)).GetPosition()))
                            : 100f;
                        float penThreshold = Mathf.Max(8f, targetArmorMm * 0.85f);
                        float bestArmorScore = -1f;
                        float bestArmorEffPen = 0f;
                        int bestSmokeW = -1;
                        int bestSmokeA = -1;

                        for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
                        {
                            TurretWeapon w = weapons[wIdx];
                            if (w == null || w.ammos == null)
                                continue;

                            bool refreshedInv = false;
                            var ammos = w.ammos;
                            for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                            {
                                if (!HasTurretWeaponAmmoInSlot(w, aIdx, inv, ref refreshedInv))
                                    continue;

                                BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                                if (bd == null)
                                    continue;

                                if (IsSmokeShellRound(bd))
                                {
                                    if (bestSmokeW < 0)
                                    {
                                        bestSmokeW = wIdx;
                                        bestSmokeA = aIdx;
                                    }
                                    continue;
                                }

                                float kinPen = bd.CalculateMmPenetrationWithFallof(dist);
                                float effPen = Mathf.Max(kinPen, bd.explosion_penetration);
                                if (effPen > bestArmorEffPen)
                                    bestArmorEffPen = effPen;
                                float score = VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(
                                    ToArmorShellKind(bd.shellType),
                                    effPen,
                                    bd.caliber,
                                    IsTrueHeOrAntiInfantryRound(bd),
                                    penThreshold);

                                if (score > bestArmorScore)
                                {
                                    bestArmorScore = score;
                                    targetW = wIdx;
                                    targetA = aIdx;
                                }
                            }
                        }

                        // Blinding smoke vs. uncounterable heavy armor: fire 1 smoke shell to blind optics,
                        // then revert to AP/HEAT/flanking for 20s.
                        if (bestSmokeW >= 0 &&
                            rootVeh != null &&
                            !rootVeh.IsAirVehicle() &&
                            !rootVeh.IsStatic() &&
                            targetArmorMm >= 55.0f &&
                            bestArmorEffPen < targetArmorMm * 0.65f &&
                            dist >= 25.0f &&
                            dist <= 320.0f)
                        {
                            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(rootVeh);
                            if (vh != null && (now < vh.ActiveSmokeShellFireUntil || now >= vh.NextDefensiveSmokeShellTime))
                            {
                                if (now >= vh.NextDefensiveSmokeShellTime)
                                {
                                    vh.ActiveSmokeShellFireUntil = now + 2.8f;
                                    vh.NextDefensiveSmokeShellTime = now + 20.0f;
                                }
                                targetW = bestSmokeW;
                                targetA = bestSmokeA;
                            }
                        }
                    }
                    else
                    {
                        // Soft target (Foot Infantry, Exposed Crew, Static Gun Emplacement, or Unarmored Truck/Jeep):
                        // 1) Find best True HE / Frag / Flak / Fire / Shotgun slot (both ready-now and reloading).
                        // 2) Find best rapid-fire Coaxial / Wing MG (< 20mm) for lone exposed infantry, firing while
                        //    a tank's main gun reloads, or when the main gun has no true HE left.
                        int bestReadyHeW = -1, bestReadyHeA = -1;
                        float bestReadyHeScore = -1f;

                        int bestAnyHeW = -1, bestAnyHeA = -1;
                        float bestAnyHeScore = -1f;

                        int bestReadyHeAboveResW = -1, bestReadyHeAboveResA = -1;
                        float bestReadyHeAboveResScore = -1f;

                        int bestAnyHeAboveResW = -1, bestAnyHeAboveResA = -1;
                        float bestAnyHeAboveResScore = -1f;

                        int bestMgW = -1, bestMgA = -1;
                        float bestMgScore = -1f;

                        for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
                        {
                            TurretWeapon w = weapons[wIdx];
                            if (w == null || w.ammos == null)
                                continue;

                            bool refreshedInv = false;
                            bool isReady = w.nextReloadEnd <= now;
                            bool isRapidFire = !w.IsLowFireRate();
                            var ammos = w.ammos;
                            for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                            {
                                int slotCount = GetTurretWeaponAmmoCountInSlot(w, aIdx, inv, ref refreshedInv);
                                if (slotCount <= 0)
                                    continue;

                                BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                                if (bd == null || IsSmokeShellRound(bd))
                                    continue;

                                if (IsTrueHeOrAntiInfantryRound(bd))
                                {
                                    float heScore = bd.GetEfficiencyAgainstInfantry() * 10f + Mathf.Min(bd.caliber, 150f) * 0.2f;
                                    if (heScore > bestAnyHeScore)
                                    {
                                        bestAnyHeScore = heScore;
                                        bestAnyHeW = wIdx;
                                        bestAnyHeA = aIdx;
                                    }
                                    if (slotCount > 1 && heScore > bestAnyHeAboveResScore)
                                    {
                                        bestAnyHeAboveResScore = heScore;
                                        bestAnyHeAboveResW = wIdx;
                                        bestAnyHeAboveResA = aIdx;
                                    }
                                    if (isReady && heScore > bestReadyHeScore)
                                    {
                                        bestReadyHeScore = heScore;
                                        bestReadyHeW = wIdx;
                                        bestReadyHeA = aIdx;
                                    }
                                    if (isReady && slotCount > 1 && heScore > bestReadyHeAboveResScore)
                                    {
                                        bestReadyHeAboveResScore = heScore;
                                        bestReadyHeAboveResW = wIdx;
                                        bestReadyHeAboveResA = aIdx;
                                    }
                                }
                                else if (isRapidFire && bd.caliber < 20.0f)
                                {
                                    float mgScore = bd.GetEfficiencyAgainstInfantry() * 10f + (isReady ? 5f : 0f);
                                    if (mgScore > bestMgScore)
                                    {
                                        bestMgScore = mgScore;
                                        bestMgW = wIdx;
                                        bestMgA = aIdx;
                                    }
                                }
                            }
                        }

                        bool preferCoaxMg = false;
                        float softDist = 80f;
                        if (rootVeh != null &&
                            !rootVeh.IsAirVehicle() &&
                            !rootVeh.IsStatic() &&
                            bestMgW >= 0 &&
                            targetSol != null &&
                            !targetSol.IsOnVehicle())
                        {
                            Vector3 softPos = (tgtSolH != null && AiCore.IsUnityAlive(tgtSolH.Tr))
                                ? AiCore.GetCachedPosition(tgtSolH, AiCore.FastFrameCount)
                                : (targetSol.transform != null
                                    ? targetSol.transform.position
                                    : (targetOrNull ??= AiCore.GetCachedSpottableByPtr(targetPtr)).GetPosition());
                            softDist = __instance.transform != null
                                ? Vector3.Distance(__instance.transform.position, softPos)
                                : 80f;

                            if (softDist <= 155.0f &&
                                !targetSol.IsOnCover() &&
                                !HasUsableAntiTankCapability(targetSol))
                            {
                                string targetFac = AiCore.GetCachedFaction(targetSol);
                                AiCore.EnsureWorldSnapshot();
                                int clusterCount = 0;
                                var soldiers = AiCore.WorldSoldiers;
                                int count = AiCore.WorldSoldierCount;
                                for (int sIdx = 0; sIdx < count; sIdx++)
                                {
                                    ref AiCore.SoldierSnapshot ws = ref soldiers[sIdx];
                                    if (ws.HasSurrendered || string.IsNullOrEmpty(ws.Faction))
                                        continue;
                                    if (!string.IsNullOrEmpty(targetFac) && !AiCore.AreSameSideFactions(targetFac, ws.Faction))
                                        continue;
                                    if ((ws.Pos - softPos).sqrMagnitude <= 72.25f)
                                    {
                                        clusterCount++;
                                        if (clusterCount >= 2)
                                            break;
                                    }
                                }
                                if (clusterCount < 2)
                                    preferCoaxMg = true;
                            }
                        }

                        if (rootVeh != null && rootVeh.IsStatic())
                        {
                            byte atInfMode = VehicleAndTurretPolicy.SelectAtCrewAntiInfantrySlotMode(
                                bestReadyHeAboveResW >= 0,
                                bestMgW >= 0,
                                bestAnyHeAboveResW >= 0);
                            if (atInfMode == 1)
                            {
                                targetW = bestReadyHeAboveResW;
                                targetA = bestReadyHeAboveResA;
                            }
                            else if (atInfMode == 2)
                            {
                                targetW = bestMgW;
                                targetA = bestMgA;
                            }
                            else if (atInfMode == 3)
                            {
                                TurretWeapon heWeap = weapons[bestAnyHeAboveResW];
                                if (heWeap != null && heWeap.loadedAmmo_id != bestAnyHeAboveResA)
                                    heWeap.Reload((short)bestAnyHeAboveResA, inv, null, false, false);
                                targetW = bestAnyHeAboveResW;
                                targetA = bestAnyHeAboveResA;
                            }
                            else if (selW >= 0 && selW < weapons.Length && selA >= 0)
                            {
                                TurretWeapon selWeap = weapons[selW];
                                BulletData selBd = selWeap != null ? (selWeap.GetBulletDataFor(selA) ?? selWeap.BulletData) : null;
                                bool isAtCannon = selBd != null && selBd.caliber >= 25.0f && !IsTrueHeOrAntiInfantryRound(selBd);
                                bool tmpRef = false;
                                int remRounds = GetTurretWeaponAmmoCountInSlot(selWeap, selA, inv, ref tmpRef);
                                if (VehicleAndTurretPolicy.ShouldReserveAtGunApAmmoForArmor(isAtCannon, false, false, remRounds, 3))
                                    __result = false;
                            }
                        }
                        else if (preferCoaxMg)
                        {
                            bool mgReady = weapons[bestMgW].nextReloadEnd <= now;
                            if (mgReady || softDist > 35.0f || bestReadyHeW < 0)
                            {
                                targetW = bestMgW;
                                targetA = bestMgA;
                            }
                            else
                            {
                                targetW = bestReadyHeW;
                                targetA = bestReadyHeA;
                            }
                        }
                        else
                        {
                            // Grouped/entrenched infantry, AT threats, emplacements, or vehicles:
                            // if a cannon has a True HE slot available but currently has AP/APHE/HEAT loaded,
                            // trigger Reload(bestAnyHeA) on that cannon immediately so the breech loads HE for the next shot!
                            if (bestAnyHeW >= 0)
                            {
                                TurretWeapon heWeap = weapons[bestAnyHeW];
                                if (heWeap != null && heWeap.loadedAmmo_id != bestAnyHeA)
                                {
                                    heWeap.Reload((short)bestAnyHeA, inv, null, false, false);
                                }
                            }

                            if (bestReadyHeW >= 0)
                            {
                                targetW = bestReadyHeW;
                                targetA = bestReadyHeA;
                            }
                            else if (bestMgW >= 0)
                            {
                                targetW = bestMgW;
                                targetA = bestMgA;
                            }
                            else if (bestAnyHeW >= 0)
                            {
                                targetW = bestAnyHeW;
                                targetA = bestAnyHeA;
                            }
                        }
                    }

                    if (targetW >= 0 && targetW < weapons.Length && targetA >= 0)
                    {
                        bool changed = (targetW != selW || targetA != selA);
                        __instance.selectedWeapon_id = (short)targetW;
                        __instance.selectedAmmo_id = (short)targetA;
                        __result = true;

                        TurretWeapon chosenWeap = weapons[targetW];
                        if (chosenWeap != null && chosenWeap.loadedAmmo_id != targetA)
                        {
                            chosenWeap.Reload((short)targetA, inv, null, false, false);
                        }

                        if (changed)
                        {
                            SmartAmmoSwitchesCount++;
                            if (VisionConfig.DebugLogging.Value)
                            {
                                BulletData chosenBd = chosenWeap != null ? (chosenWeap.GetBulletDataFor(targetA) ?? chosenWeap.BulletData) : null;
                                AiCore.LogDebug("SmartAmmo", $"Turret '{__instance.name}' selected weapon[{targetW}] ammo[{targetA}] (shell:{chosenBd?.shellType}, cal:{chosenBd?.caliber:F0}mm) vs {(isAirTarget ? "Air" : (isArmoredTarget ? $"Armor({targetArmorMm:F0}mm)" : "Soft/Infantry"))}.");
                            }
                        }
                    }
                }
                catch { }
            }
        }

        internal static bool TrySwitchTurretToCoaxMgForDangerClose(Turret turret, Vehicle rootVeh)
        {
            if (ReferenceEquals(turret, null) || turret == null || turret.Pointer == IntPtr.Zero)
                return false;

            try
            {
                TurretGun tg = AiCore.IsTurretGunPtr(turret.Pointer)
                    ? Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<TurretGun>(turret.Pointer)
                    : turret.TryCast<TurretGun>();
                if (ReferenceEquals(tg, null) || tg == null || tg.Pointer == IntPtr.Zero)
                    return false;

                var weapons = tg.weapons;
                if (weapons == null || weapons.Length == 0)
                    return false;

                InventoryManager inv = rootVeh != null ? rootVeh.GetInventory() : null;
                float now = AiCore.FastTime;
                int bestW = -1;
                int bestA = -1;
                float bestScore = -1f;

                for (int wIdx = 0; wIdx < weapons.Length; wIdx++)
                {
                    TurretWeapon w = weapons[wIdx];
                    if (w == null || w.ammos == null || w.IsLowFireRate())
                        continue;

                    bool refreshedInv = false;
                    bool isReady = w.nextReloadEnd <= now;
                    var ammos = w.ammos;
                    for (int aIdx = 0; aIdx < ammos.Length; aIdx++)
                    {
                        int slotCount = GetTurretWeaponAmmoCountInSlot(w, aIdx, inv, ref refreshedInv);
                        if (slotCount <= 0)
                            continue;

                        BulletData bd = w.GetBulletDataFor(aIdx) ?? w.BulletData;
                        if (bd == null || bd.caliber <= 0f || bd.caliber >= 20.0f || IsSmokeShellRound(bd) || IsTrueHeOrAntiInfantryRound(bd))
                            continue;

                        float score = bd.GetEfficiencyAgainstInfantry() * 10f + (isReady ? 5f : 0f);
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestW = wIdx;
                            bestA = aIdx;
                        }
                    }
                }

                if (bestW < 0 || bestA < 0)
                    return false;

                if (bestW == tg.selectedWeapon_id && bestA == tg.selectedAmmo_id)
                    return false;

                tg.selectedWeapon_id = (short)bestW;
                tg.selectedAmmo_id = (short)bestA;
                TurretWeapon chosenWeap = weapons[bestW];
                if (chosenWeap != null && chosenWeap.loadedAmmo_id != bestA)
                    chosenWeap.Reload((short)bestA, inv, null, false, false);

                SmartAmmoSwitchesCount++;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static ArmorShellKind ToArmorShellKind(ShellType st)
        {
            if (st == ShellType.APHE)
                return ArmorShellKind.APHE;
            if (st == ShellType.HEAT)
                return ArmorShellKind.HEAT;
            if (st == ShellType.AP)
                return ArmorShellKind.AP;
            return ArmorShellKind.Other;
        }

        [HarmonyPatch(typeof(TurretGun), nameof(TurretGun.SetGunTriggerPressed))]
        public static class TurretGun_SetGunTriggerPressed_Patch
        {
            public static void Prefix(TurretGun __instance, ref bool __0, Soldier __1)
            {
                try
                {
                    if (!__0 ||
                        !VisionConfig.EnableMod.Value ||
                        VisionConfig.FriendlyFireConeDegrees.Value <= 0.1f ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    Vehicle rootVeh = AiCore.GetCachedTurretVehicle(__instance);
                    if (rootVeh != null && rootVeh.IsAirVehicle())
                        return;

                    if (__1 != null && AiCore.IsAnyHumanPlayerSoldier(__1))
                        return;

                    if (ShouldBlockTurretFriendlyFire(null, __instance, __1, true))
                    {
                        __0 = false;
                        __instance.triggerPressed = false;
                    }
                }
                catch { }
            }
        }

        public struct TurretFireTelemetryState
        {
            public bool Allowed;
            public bool BlockedByBhFf;
            public IntPtr WeaponPtr;
            public short PrevAmmo;
            public float PrevNextShot;
            public Vehicle RootVeh;
            public Soldier Gunner;
        }

        [HarmonyPatch(typeof(TurretGun), nameof(TurretGun.StartFire))]
        public static class TurretGun_StartFire_Patch
        {
            public static bool Prefix(TurretGun __instance, out TurretFireTelemetryState __state)
            {
                __state = default;
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    bool telOn = BehaviorTelemetry.IsEnabled;
                    Vehicle rootVeh = null;
                    if (telOn)
                    {
                        rootVeh = AiCore.GetCachedTurretVehicle(__instance);
                        __state.RootVeh = rootVeh;
                        __state.Gunner = rootVeh != null ? __instance.GetSittedUnit(rootVeh) : null;
                        TurretWeapon tw = __instance.selectedWeapon;
                        if (tw != null && tw.Pointer != IntPtr.Zero)
                        {
                            __state.WeaponPtr = tw.Pointer;
                            __state.PrevAmmo = tw.loadedAmmoCount;
                            __state.PrevNextShot = tw.nextAvailableShot;
                        }
                    }

                    if (!VisionConfig.EnableMod.Value)
                    {
                        __state.Allowed = telOn;
                        return true;
                    }

                    if (rootVeh == null)
                        rootVeh = AiCore.GetCachedTurretVehicle(__instance);
                    Soldier gunner = telOn ? __state.Gunner : (rootVeh != null ? __instance.GetSittedUnit(rootVeh) : null);

                    if (BattleManager.isBattleEnded &&
                        (gunner == null || !AiCore.IsAnyHumanPlayerSoldier(gunner)))
                    {
                        __instance.triggerPressed = false;
                        return false;
                    }

                    if (rootVeh != null && rootVeh.IsAirVehicle())
                    {
                        __state.Allowed = telOn;
                        return true;
                    }

                    // Final safety gate right before a shell/mortar leaves the barrel (catches delayed FireOnReloadDone coroutines!)
                    if (VisionConfig.FriendlyFireConeDegrees.Value > 0.1f &&
                        (gunner == null || !AiCore.IsAnyHumanPlayerSoldier(gunner)) &&
                        ShouldBlockTurretFriendlyFire(null, __instance, gunner, true))
                    {
                        __instance.triggerPressed = false;
                        __state.BlockedByBhFf = telOn;
                        return false;
                    }

                    __state.Allowed = telOn;
                    // Feed tank cannons, armored cars, and static MG/AT/mortar emplacements (~210m) into the acoustic ring buffer
                    VisionPatches.RecordTurretFired(__instance, rootVeh, gunner);
                }
                catch { }
                return true;
            }

            public static void Postfix(TurretGun __instance, TurretFireTelemetryState __state)
            {
                if (!BehaviorTelemetry.IsEnabled || __instance == null || __instance.Pointer == IntPtr.Zero)
                    return;

                if (__state.BlockedByBhFf)
                {
                    BehaviorTelemetry.RecordTurretFire(__instance, __state.RootVeh, __state.Gunner, blockedByBhFf: true);
                    return;
                }

                if (!__state.Allowed)
                    return;

                TurretWeapon w = __instance.selectedWeapon;
                bool didFire = __instance.lastHoldFireDidShoot ||
                               (w != null && w.Pointer == __state.WeaponPtr &&
                                (w.loadedAmmoCount != __state.PrevAmmo || w.nextAvailableShot > __state.PrevNextShot + 0.001f));
                if (didFire)
                    BehaviorTelemetry.RecordTurretFire(__instance, __state.RootVeh, __state.Gunner, blockedByBhFf: false);
            }
        }

        // =====================================================================
        // PATCH 14C: TurretWeapon.Reload (Empty-Ammo & Out-of-Range Slot Guard)
        // =====================================================================
        // Prevents native TurretWeapon.Reload (0x18083FE50) from throwing IndexOutOfRangeException at 0x18083FFEF
        // when Vehicle.RefillAllTurrets() -> TurretGun.AcquireAmmo(false, 0) reloads an auxiliary/dummy TurretWeapon
        // whose ammos array is empty, or when a caller passes a negative / out-of-range ammo slot index.
        [HarmonyPatch(typeof(TurretWeapon), nameof(TurretWeapon.Reload))]
        public static class TurretWeapon_Reload_Patch
        {
            public static bool Prefix(TurretWeapon __instance, ref short __0, ref bool __result)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    var ammos = __instance.ammos;
                    if (ammos == null || ammos.Length == 0)
                    {
                        __result = false;
                        return false;
                    }

                    if (__0 < 0 || __0 >= ammos.Length)
                    {
                        short fallback = __instance.loadedAmmo_id;
                        __0 = (short)(fallback >= 0 && fallback < ammos.Length ? fallback : 0);
                    }
                }
                catch { }
                return true;
            }
        }
    }
}
