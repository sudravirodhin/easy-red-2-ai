using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    /// <summary>
    /// Shared battlefield world-snapshot, geometry/terrain probe, crew-retreat, mine,
    /// human aim-lane, and reusable tactical/weapon helper partial for <see cref="AiCore"/>.
    /// </summary>
    public static partial class AiCore
    {
        public struct ThrowablePrefabInfo
        {
            public bool IsValid;
            public FuseType Fuse;
            public GrenadeType Type;
            public float MaxPenetration;
            public float ExplosionRadius;
            public float ExplosionDamage;
            public bool IsPressureMine;
            public bool IsAtMine;
            public bool IsApMine;
            public bool IsSatchelOrHeavyDemo;
        }

        public struct ActiveLandMine
        {
            public IntPtr Ptr;
            public ItemGrenade Ref;
            public Vector3 Pos;
            public bool IsAtMine;
            public float ExpireTime;
        }

        public static ActiveLandMine[] ActiveLandMines = new ActiveLandMine[128];
        public static int ActiveLandMineCount;
        public static int SpecialMunitionsUsedCount { get; internal set; }

        private static readonly Dictionary<string, ThrowablePrefabInfo> _throwablePrefabCache =
            new Dictionary<string, ThrowablePrefabInfo>(64, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<IntPtr> _nonMineSpawnedItemPtrs = new HashSet<IntPtr>(512);
        private static float _nextActiveMineScanTime;
        private static int _activeMineScanCursor;
        private static float _nextActiveMineChunkTime;

        private static readonly HashSet<IntPtr> _confirmedVehicleCrewSquads = new HashSet<IntPtr>(64);
        private static readonly HashSet<IntPtr> _confirmedPlaneCrewSquads = new HashSet<IntPtr>(32);
        private static readonly HashSet<IntPtr> _confirmedInfantrySquads = new HashSet<IntPtr>(128);
        private static readonly Dictionary<IntPtr, int> _confirmedCrewUnitCountByPtr = new Dictionary<IntPtr, int>(64);
        private static readonly List<IntPtr> _pruneCrewCountScratch = new List<IntPtr>(32);

        public static bool IsCoreInfantrySpecialist(Soldier u)
        {
            return u != null &&
                   u.Pointer != IntPtr.Zero &&
                   (u.IsMedic() ||
                    u.hasSyringe ||
                    u.hasMg ||
                    u.isMarksMan ||
                    u.IsRadioman() ||
                    u.IsAmmoBoxCarrier() ||
                    u.isAtUnit);
        }

        private static bool CanSquadBeMarkedAsVehicleCrew(Squad sq, bool isPlane)
        {
            if (ReferenceEquals(sq, null) || sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            IntPtr ptr = sq.Pointer;
            int codeHint = Logic.VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint(sq.squadCode);
            if (codeHint < 0 || sq.isChargeSquad)
            {
                _confirmedVehicleCrewSquads.Remove(ptr);
                _confirmedPlaneCrewSquads.Remove(ptr);
                _confirmedCrewUnitCountByPtr.Remove(ptr);
                _confirmedInfantrySquads.Add(ptr);
                return false;
            }

            try
            {
                var units = sq.units;
                int uCount = units != null ? units.Count : 0;
                if (!isPlane && uCount > (codeHint == 1 ? 6 : 5) && codeHint != 2)
                {
                    _confirmedVehicleCrewSquads.Remove(ptr);
                    _confirmedPlaneCrewSquads.Remove(ptr);
                    _confirmedCrewUnitCountByPtr.Remove(ptr);
                    _confirmedInfantrySquads.Add(ptr);
                    return false;
                }

                for (int i = 0; i < uCount; i++)
                {
                    Soldier u = units[i];
                    if (ReferenceEquals(u, null) || u == null || u.Pointer == IntPtr.Zero)
                        continue;

                    if (codeHint <= 0 && IsCoreInfantrySpecialist(u))
                    {
                        _confirmedVehicleCrewSquads.Remove(ptr);
                        _confirmedPlaneCrewSquads.Remove(ptr);
                        _confirmedCrewUnitCountByPtr.Remove(ptr);
                        _confirmedInfantrySquads.Add(ptr);
                        return false;
                    }

                    Vehicle veh = u.IsOnVehicle() ? u.GetCurrentVehicle() : u.VehicleToOperate();
                    if (veh != null && veh.Pointer != IntPtr.Zero)
                    {
                        VehicleFastHandles vh = GetOrCreateVehicleHandles(veh);
                        if (vh != null && !vh.IsParachute && !vh.IsStaticEmplacement && veh.IsTransportVehicle())
                        {
                            _confirmedVehicleCrewSquads.Remove(ptr);
                            _confirmedPlaneCrewSquads.Remove(ptr);
                            _confirmedCrewUnitCountByPtr.Remove(ptr);
                            _confirmedInfantrySquads.Add(ptr);
                            return false;
                        }
                    }
                }
            }
            catch { }

            return true;
        }

        public static void MarkConfirmedVehicleCrewSquad(Squad sq)
        {
            if (!CanSquadBeMarkedAsVehicleCrew(sq, isPlane: false))
                return;

            IntPtr ptr = sq.Pointer;
            int uCount = sq.units != null ? sq.units.Count : 0;
            _confirmedInfantrySquads.Remove(ptr);
            _confirmedVehicleCrewSquads.Add(ptr);
            _confirmedCrewUnitCountByPtr[ptr] = uCount;
        }

        public static void MarkConfirmedPlaneCrewSquad(Squad sq)
        {
            if (!CanSquadBeMarkedAsVehicleCrew(sq, isPlane: true))
                return;

            IntPtr ptr = sq.Pointer;
            int uCount = sq.units != null ? sq.units.Count : 0;
            _confirmedInfantrySquads.Remove(ptr);
            _confirmedVehicleCrewSquads.Add(ptr);
            _confirmedPlaneCrewSquads.Add(ptr);
            _confirmedCrewUnitCountByPtr[ptr] = uCount;
        }

        public static bool IsConfirmedPlaneCrewSquad(Squad sq)
        {
            return sq != null && sq.Pointer != IntPtr.Zero && _confirmedPlaneCrewSquads.Contains(sq.Pointer);
        }

        public static void PruneSquadClassificationCaches(HashSet<IntPtr> activeSquadPtrs)
        {
            if (activeSquadPtrs == null)
                return;
            PruneSet(_confirmedVehicleCrewSquads, activeSquadPtrs);
            PruneSet(_confirmedPlaneCrewSquads, activeSquadPtrs);
            PruneSet(_confirmedInfantrySquads, activeSquadPtrs);
            if (_confirmedCrewUnitCountByPtr.Count > 0)
            {
                _pruneCrewCountScratch.Clear();
                foreach (IntPtr key in _confirmedCrewUnitCountByPtr.Keys)
                {
                    if (!activeSquadPtrs.Contains(key))
                        _pruneCrewCountScratch.Add(key);
                }
                for (int i = 0; i < _pruneCrewCountScratch.Count; i++)
                    _confirmedCrewUnitCountByPtr.Remove(_pruneCrewCountScratch[i]);
                _pruneCrewCountScratch.Clear();
            }
        }

        /// <summary>
        /// Native Squad.get_IsVehicleCrew (0x18080D0A0) literally compiles to `!this.isOpenForJoiners`,
        /// which returns true for EVERY closed/scripted foot-infantry squad, Volga/beach landing-boat squad,
        /// and Co-op client squad created via SyncSoldier.SyncSquad (0x18069C930).
        /// This helper classifies genuine Tank, Aircraft (including 6-10 seat Heavy Bombers), and Combat-Vehicle crews
        /// (and remembers them after bailout) while evicting false positives whenever infantry specialists or squad size resolve.
        /// </summary>
        public static bool IsTrueVehicleCrewSquad(Squad sq)
        {
            if (ReferenceEquals(sq, null) || sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            IntPtr ptr = sq.Pointer;
            int uCount = 0;
            int codeHint = 0;
            bool isCharge = false;
            try
            {
                var unitsInit = sq.units;
                uCount = unitsInit != null ? unitsInit.Count : 0;
                codeHint = Logic.VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint(sq.squadCode);
                isCharge = sq.isChargeSquad;
            }
            catch { return false; }

            bool wasGroundCrew = _confirmedVehicleCrewSquads.Contains(ptr);
            bool wasPlaneCrew = _confirmedPlaneCrewSquads.Contains(ptr);
            if (wasGroundCrew &&
                codeHint >= 0 &&
                !isCharge &&
                (wasPlaneCrew || uCount <= (codeHint == 1 ? 6 : 5)) &&
                _confirmedCrewUnitCountByPtr.TryGetValue(ptr, out int validatedCnt) &&
                validatedCnt == uCount)
            {
                return true;
            }

            if (_confirmedInfantrySquads.Contains(ptr) && codeHint <= 0)
                return false;

            try
            {
                var units = sq.units;
                uCount = units != null ? units.Count : 0;
                bool hasCoreInfantrySpecialist = false;
                bool anyOnTransportVehicle = false;
                bool anyOnCombatAirVehicle = false;
                bool anyOnCombatGroundVehicle = false;

                for (int i = 0; i < uCount; i++)
                {
                    Soldier u = units[i];
                    if (ReferenceEquals(u, null) || u == null || u.Pointer == IntPtr.Zero)
                        continue;

                    if (codeHint <= 0 && IsCoreInfantrySpecialist(u))
                        hasCoreInfantrySpecialist = true;

                    Vehicle veh = u.IsOnVehicle() ? u.GetCurrentVehicle() : u.VehicleToOperate();
                    if (veh != null && veh.Pointer != IntPtr.Zero)
                    {
                        VehicleFastHandles vh = GetOrCreateVehicleHandles(veh);
                        if (vh != null && !vh.IsParachute && !vh.IsStaticEmplacement)
                        {
                            if (veh.IsTransportVehicle())
                            {
                                anyOnTransportVehicle = true;
                            }
                            else if (vh.IsPlane || vh.IsAir)
                            {
                                anyOnCombatAirVehicle = true;
                            }
                            else if (vh.IsTank)
                            {
                                anyOnCombatGroundVehicle = true;
                            }
                            else
                            {
                                VehicleWithWheels wheeled = veh.TryCast<VehicleWithWheels>();
                                if (wheeled != null)
                                {
                                    if (wheeled.IsTransportVehicle())
                                        anyOnTransportVehicle = true;
                                    else if (wheeled.RetreatCrewOnDestroy())
                                        anyOnCombatGroundVehicle = true;
                                }
                            }
                        }
                    }
                }

                Logic.SquadCrewClassification cls = Logic.VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(
                    squadCodeHint: codeHint,
                    isOpenForJoiners: sq.isOpenForJoiners,
                    isChargeSquad: isCharge,
                    unitCount: uCount,
                    hasCoreInfantrySpecialist: hasCoreInfantrySpecialist,
                    anyOnTransportVehicle: anyOnTransportVehicle,
                    anyOnCombatAirVehicle: anyOnCombatAirVehicle,
                    anyOnCombatGroundVehicle: anyOnCombatGroundVehicle,
                    wasPreviouslyConfirmedGroundCrew: wasGroundCrew,
                    wasPreviouslyConfirmedPlaneCrew: wasPlaneCrew,
                    fullySpawned: sq.fullySpawned);

                switch (cls)
                {
                    case Logic.SquadCrewClassification.AirCrew:
                        _confirmedInfantrySquads.Remove(ptr);
                        _confirmedVehicleCrewSquads.Add(ptr);
                        _confirmedPlaneCrewSquads.Add(ptr);
                        _confirmedCrewUnitCountByPtr[ptr] = uCount;
                        return true;
                    case Logic.SquadCrewClassification.GroundVehicleCrew:
                        _confirmedInfantrySquads.Remove(ptr);
                        _confirmedVehicleCrewSquads.Add(ptr);
                        _confirmedCrewUnitCountByPtr[ptr] = uCount;
                        return true;
                    case Logic.SquadCrewClassification.Infantry:
                        _confirmedVehicleCrewSquads.Remove(ptr);
                        _confirmedPlaneCrewSquads.Remove(ptr);
                        _confirmedCrewUnitCountByPtr.Remove(ptr);
                        _confirmedInfantrySquads.Add(ptr);
                        return false;
                    default:
                        return false;
                }
            }
            catch { }

            return false;
        }


        /// <summary>
        /// Collects currently active classic and scripted <see cref="MissionObjective"/> instances into
        /// <paramref name="activeObjectives"/> (clearing it first and deduplicating by native pointer).
        /// </summary>
        public static void CollectActiveMissionObjectives(BattlePhase phase, List<MissionObjective> activeObjectives)
        {
            activeObjectives.Clear();
            var rawObjectives = phase != null ? phase.objectives : null;
            int rawLen = rawObjectives != null ? rawObjectives.Length : 0;
            for (int i = 0; i < rawLen; i++)
            {
                MissionObjective obj = rawObjectives[i];
                if (obj == null || obj.Pointer == IntPtr.Zero || obj.gameObject == null || !obj.gameObject.activeInHierarchy)
                    continue;
                MissionTask task = obj.missionTask;
                if (task == null || task.Pointer == IntPtr.Zero || !task.IsTaskEnabled())
                    continue;
                activeObjectives.Add(obj);
            }

            var scriptedObjectives = MissionObjectiveScripted.scriptedMissionObjectives;
            if (scriptedObjectives != null)
            {
                int scriptedLen = scriptedObjectives.Count;
                for (int i = 0; i < scriptedLen; i++)
                {
                    MissionObjectiveScripted sObj = scriptedObjectives[i];
                    if (sObj == null || sObj.Pointer == IntPtr.Zero || sObj.gameObject == null || !sObj.gameObject.activeInHierarchy)
                        continue;
                    MissionTask task = sObj.missionTask;
                    if (task == null || task.Pointer == IntPtr.Zero || !task.IsTaskEnabled())
                        continue;
                    bool duplicate = false;
                    for (int j = 0; j < activeObjectives.Count; j++)
                    {
                        if (activeObjectives[j].Pointer == sObj.Pointer)
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (!duplicate)
                        activeObjectives.Add(sObj);
                }
            }
        }

        internal static bool ShouldAllowDefenderRetakeOnSecuredConquerArea(
            MissionObjective obj,
            string defenderFaction,
            BattleData bd)
        {
            BattleTheaterSnapshot theater = GetBattleTheaterSnapshot();
            string defFac = !string.IsNullOrEmpty(theater.DefendersFactionId)
                ? theater.DefendersFactionId
                : (bd != null ? bd.defendersFaction_id : string.Empty);
            bool isJapanDef = !string.IsNullOrEmpty(defenderFaction) &&
                              defenderFaction.StartsWith("Japan", StringComparison.OrdinalIgnoreCase) &&
                              !string.IsNullOrEmpty(defFac) &&
                              AreSameSideFactions(defenderFaction, defFac);
            bool isLateWarPacific = Logic.CommandAndHqPolicy.IsLateWarPacificAttritionBattle(
                theater.LocationLower,
                theater.Year,
                theater.IsJungleOrAtollMap,
                defFac);

            string objKey = string.Empty;
            string objDisp = string.Empty;
            bool isGeoShoreline = false;
            if (obj != null && obj.Pointer != IntPtr.Zero &&
                (theater.Atmosphere == Logic.BattleAtmosphereArchetype.AmphibiousBeachhead || theater.IsAmphibiousBeachMap))
            {
                try { objKey = obj.objectiveName ?? string.Empty; } catch { }
                try { objDisp = obj.GetDisplayName() ?? string.Empty; } catch { }
                if (TryGetActiveWaterLevel(out float wl) && IsUnityAlive(obj.transform))
                {
                    isGeoShoreline = Logic.CommandAndHqPolicy.IsGeometricShorelineObjective(
                        theater.IsAmphibiousBeachMap,
                        theater.Atmosphere,
                        true,
                        wl,
                        FastGetPosition(obj.transform).y);
                }
            }

            return Logic.CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(
                ActiveMissionOverrides.DefenderCounterPush,
                VisionConfig.EnableFactionNetDoctrines == null || VisionConfig.EnableFactionNetDoctrines.Value,
                isJapanDef,
                isLateWarPacific,
                theater.Atmosphere,
                theater.IsAmphibiousBeachMap,
                objKey,
                objDisp,
                isGeoShoreline);
        }

        internal static bool IsDefenderAnchoredOverlookingActiveBeach(
            Squad sq,
            Vector3 myPos,
            bool isActivelyDefending,
            bool isInIntactCover,
            bool isFortifiedOrTrench)
        {
            if (!isActivelyDefending || !isInIntactCover || ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero)
                return false;
            BattleTheaterSnapshot theater = GetBattleTheaterSnapshot();
            if (theater.Atmosphere != Logic.BattleAtmosphereArchetype.AmphibiousBeachhead && !theater.IsAmphibiousBeachMap)
                return false;
            SquadTask task = sq.currentTask;
            if (ReferenceEquals(task, null) || task.Pointer == IntPtr.Zero)
                return false;
            if (!TryGetActiveWaterLevel(out float wl))
                return false;

            Vector3 objPos = task.GetTaskDestination();
            float distToObj = VecDist(in myPos, in objPos);
            return Logic.CoverAndStancePolicy.IsDefenderAnchoredOverlookingActiveBeachhead(
                isActivelyDefending,
                theater.IsAmphibiousBeachMap,
                theater.Atmosphere,
                true,
                wl,
                objPos.y,
                myPos.y,
                distToObj,
                isInIntactCover,
                isFortifiedOrTrench);
        }

        internal static bool IsAmphibiousBeachheadInvader(string faction, Vector3 pos)
        {
            if (string.IsNullOrEmpty(faction))
                return false;

            BattleTheaterSnapshot theater = GetBattleTheaterSnapshot();
            if (string.IsNullOrEmpty(theater.InvadersFactionId) ||
                !AreSameSideFactions(faction, theater.InvadersFactionId))
            {
                return false;
            }

            if (theater.Atmosphere == Logic.BattleAtmosphereArchetype.AmphibiousBeachhead)
                return true;

            if (theater.IsAmphibiousBeachMap &&
                (theater.IsJungleOrAtollMap || theater.Map == Gamemap.Kos) &&
                TryGetActiveWaterLevel(out float wl) &&
                pos.y <= wl + 6.5f)
            {
                return true;
            }

            return false;
        }

        internal static bool IsLateWarPacificDefenseTheater()
        {
            BattleTheaterSnapshot theater = GetBattleTheaterSnapshot();
            return theater.Atmosphere == Logic.BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai ||
                   Logic.CommandAndHqPolicy.IsLateWarPacificAttritionBattle(
                       theater.LocationLower,
                       theater.Year,
                       theater.IsJungleOrAtollMap,
                       theater.DefendersFactionId);
        }

        internal static bool IsDefenderAnchoredInFortifiedPosition(
            Squad sq,
            Vector3 myPos,
            bool isActivelyDefending,
            bool isInIntactCover,
            bool isFortifiedOrTrench)
        {
            if (!isActivelyDefending || !isInIntactCover || ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero)
                return false;
            SquadTask task = sq.currentTask;
            if (ReferenceEquals(task, null) || task.Pointer == IntPtr.Zero)
                return false;

            BattleTheaterSnapshot theater = GetBattleTheaterSnapshot();
            bool isLateWarPacific = Logic.CommandAndHqPolicy.IsLateWarPacificAttritionBattle(
                theater.LocationLower,
                theater.Year,
                theater.IsJungleOrAtollMap,
                theater.DefendersFactionId);
            bool hasWater = TryGetActiveWaterLevel(out float wl);
            Vector3 objPos = task.GetTaskDestination();
            float distToObj = VecDist(in myPos, in objPos);
            return Logic.CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(
                isActivelyDefending,
                theater.IsAmphibiousBeachMap,
                theater.Atmosphere,
                isLateWarPacific,
                hasWater,
                hasWater ? wl : 0f,
                objPos.y,
                myPos.y,
                distToObj,
                isInIntactCover,
                isFortifiedOrTrench);
        }

        /// <summary>
        /// Universal game-mode objective classifier supporting Classic Invasion (<c>MissionTaskConquerArea</c>,
        /// <c>MissionTaskDestroyVehicles</c>, <c>MissionTaskClearArea</c>), <c>MissionTaskRetreat</c>,
        /// <c>MissionTaskPushFrontline</c>, Dynamic Conquest (<c>gamemode_conquest.lua</c>), Wave Defense
        /// (<c>gamemode_defend.lua</c>), Retreat Finales (<c>phase_4.lua</c>), and Multi-Phase Lua Operations.
        /// </summary>
        public static bool ClassifyMissionObjectiveForFaction(
            MissionObjective obj,
            string faction,
            BattleData bd,
            out bool isHeldByFaction,
            out bool canAttractFaction,
            out float contestOrProgress01)
        {
            isHeldByFaction = false;
            canAttractFaction = false;
            contestOrProgress01 = 0f;

            if (obj == null || obj.Pointer == IntPtr.Zero || string.IsNullOrEmpty(faction))
                return false;

            MissionTask task = obj.missionTask;
            if (task == null || task.Pointer == IntPtr.Zero || !task.IsTaskEnabled())
                return false;

            MissionObjectiveScripted sObj = obj.TryCast<MissionObjectiveScripted>();
            if (sObj != null)
            {
                if (!sObj.IsSettedUp() || sObj.IsSecured())
                    return false;

                // Dormant / staged / completed Lua objectives set both attractors false; ignore completely
                if (!sObj.canAttractAllies && !sObj.canAttractAxis)
                    return false;

                bool isInvader = bd != null && bd.IsInvaderFaction(faction);
                bool canAttract = sObj.CanAttractFaction(faction);
                MissionTaskScripted mTask = task.TryCast<MissionTaskScripted>();
                float rawPct = Mathf.Clamp01(task.GetTaskCompletationPercentage());

                // MissionTaskScripted stores icon/icon_defenders as (luaIcon + 1): 1 = Attack (#attack/#chase), 2 = Defend (#defend/#retreat)
                byte effIcon = mTask != null
                    ? ((!isInvader && mTask.icon_defenders > 0) ? mTask.icon_defenders : mTask.icon)
                    : (byte)0;

                // Retreat Finales (SHARED/phase_4.lua): Defenders get icon_defenders = 2 with "#retreat" text and canAttract = true.
                // Treat as an active evacuation rally objective (not a rear garrison) so all Defender squads withdraw into the zone!
                if (!isInvader && canAttract && mTask != null && mTask.customTextDefenders == "#retreat")
                {
                    canAttractFaction = true;
                    return true;
                }

                string sSec = sObj.securedFaction;
                bool ownedByFaction = (effIcon == 2) ||
                                      (!canAttract && !string.IsNullOrEmpty(sSec) && string.Equals(sSec, faction, StringComparison.OrdinalIgnoreCase));

                if (ownedByFaction)
                {
                    isHeldByFaction = true;
                    canAttractFaction = canAttract;
                    // Conquest & Invader-captured Wave Defense flags set canAttract = false for the owner and rest at 0.99f when uncontested,
                    // draining toward 0.0f when enemies capture! Defender-held Wave Defense / Lua Phase flags keep canAttract = true and rest at 0.0f.
                    if (!canAttract)
                        contestOrProgress01 = (rawPct > 0.01f && rawPct < 0.98f) ? Mathf.Clamp01(1.0f - rawPct) : 0f;
                    else
                        contestOrProgress01 = rawPct > 0.05f ? rawPct : 0f;
                    return true;
                }

                if (canAttract)
                {
                    canAttractFaction = true;
                    // On enemy-owned Conquest flags, rawPct starts at 0.99f under enemy ownership before neutralizing through 0.0f;
                    // only report positive friendly capture momentum once neutralized or under friendly securedFaction!
                    if (!string.IsNullOrEmpty(sSec) && !string.Equals(sSec, faction, StringComparison.OrdinalIgnoreCase))
                        contestOrProgress01 = rawPct < 0.65f ? (1.0f - rawPct) * 0.45f : 0f;
                    else if (mTask != null && mTask.icon == 2 && !isInvader && rawPct >= 0.95f)
                        contestOrProgress01 = 0f; // Lost Wave Defense flag resting at 0.99f before counter-capture begins
                    else
                        contestOrProgress01 = rawPct;
                    return true;
                }

                return false;
            }

            float capPct = Mathf.Clamp01(task.GetTaskCompletationPercentage());
            if (task.TryCast<MissionTaskPushFrontline>() != null)
            {
                string secFaction = obj.GetSecuredFaction();
                if (!string.IsNullOrEmpty(secFaction) && secFaction == faction)
                {
                    isHeldByFaction = true;
                    contestOrProgress01 = capPct > 0.05f ? capPct : 0f;
                    return true;
                }
                if (obj.CanAttractFaction(faction))
                {
                    canAttractFaction = true;
                    contestOrProgress01 = capPct;
                    return true;
                }
                return false;
            }

            if (task.TryCast<MissionTaskConquerArea>() != null)
            {
                string invFac = obj.GetSecuredFaction();
                if (string.IsNullOrEmpty(invFac) && bd != null)
                    invFac = bd.GetInvadersFaction();
                bool isInvader = !string.IsNullOrEmpty(invFac) && AreSameSideFactions(faction, invFac);
                bool objSecured = obj.IsSecured();
                bool allowDefRetake = (!isInvader && objSecured)
                    ? ShouldAllowDefenderRetakeOnSecuredConquerArea(obj, faction, bd)
                    : true;
                return CommandAndHqPolicy.ClassifyConquerAreaObjective(
                    objSecured,
                    isInvader,
                    capPct,
                    out isHeldByFaction,
                    out canAttractFaction,
                    out contestOrProgress01,
                    allowDefenderRetakeWhenSecured: allowDefRetake);
            }

            if (obj.IsSecured())
                return false;

            if (task.TryCast<MissionTaskRetreat>() != null)
            {
                if (obj.CanAttractFaction(faction))
                {
                    canAttractFaction = true;
                    return true;
                }
                return false;
            }

            string invFaction = obj.GetSecuredFaction();
            if (!string.IsNullOrEmpty(invFaction) && invFaction != faction)
            {
                isHeldByFaction = true;
                canAttractFaction = obj.CanAttractFaction(faction);
                contestOrProgress01 = capPct > 0.05f ? capPct : 0f;
                return true;
            }

            if (obj.CanAttractFaction(faction))
            {
                canAttractFaction = true;
                contestOrProgress01 = capPct;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Evaluates a squad's active <see cref="SquadTask"/> across all vanilla and scripted/dynamic game modes
        /// so GOAP never misinterprets resting <c>0.99f</c> Conquest/WaveDefense bars as enemy back-caps.
        /// </summary>
        public static void EvaluateSquadTaskForFaction(
            SquadTask curTask,
            string faction,
            BattleData bd,
            bool isGarrisonAssigned,
            out bool isDefending,
            out float progressOrContest01,
            bool recentlyLostToInvaders = false)
        {
            isDefending = isGarrisonAssigned;
            progressOrContest01 = 0f;
            if (curTask == null || curTask.Pointer == IntPtr.Zero || string.IsNullOrEmpty(faction))
                return;

            var scriptedList = MissionObjectiveScripted.scriptedMissionObjectives;
            if (scriptedList != null)
            {
                IntPtr taskPtr = curTask.Pointer;
                int sCount = scriptedList.Count;
                for (int i = 0; i < sCount; i++)
                {
                    MissionObjectiveScripted sObj = scriptedList[i];
                    if (sObj != null && sObj.missionTask != null && sObj.missionTask.Pointer == taskPtr)
                    {
                        if (ClassifyMissionObjectiveForFaction(sObj, faction, bd, out bool held, out _, out float prog))
                        {
                            isDefending = isGarrisonAssigned || held;
                            progressOrContest01 = prog;
                        }
                        return;
                    }
                }
            }

            float rawPct = Mathf.Clamp01(curTask.GetTaskCompletationPercentage());
            if (curTask.TryCast<MissionTaskPushFrontline>() != null)
            {
                isDefending = isGarrisonAssigned;
                progressOrContest01 = rawPct;
                return;
            }

            if (curTask.TryCast<MissionTaskRetreat>() != null)
            {
                isDefending = false;
                progressOrContest01 = 1.0f;
                return;
            }

            bool isInvader = bd != null && bd.IsInvaderFaction(faction);
            if (curTask.TryCast<MissionTaskConquerArea>() != null)
            {
                if (CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(isInvader, isGarrisonAssigned, rawPct, recentlyLostToInvaders))
                {
                    isDefending = false;
                    progressOrContest01 = 1.0f - rawPct;
                    return;
                }
                isDefending = isGarrisonAssigned || !isInvader;
                progressOrContest01 = CommandAndHqPolicy.ComputeConquerAreaSquadTaskProgress(isInvader, isGarrisonAssigned, rawPct);
                return;
            }
            isDefending = isGarrisonAssigned || !isInvader;
            progressOrContest01 = rawPct;
        }

        /// <summary>
        /// Validates that an IL2CPP <see cref="Spottable"/> interface wrapper still points to an
        /// alive, non-destroyed Unity <see cref="Component"/> with a valid native transform.
        /// Prevents native NullReferenceExceptions in <c>Soldier.GetCenterOfUnit</c> / <c>TurretAI.CanSee</c>.
        /// </summary>
        public static bool IsValidAliveSpottable(Spottable s)
        {
            return TryResolveSpottableFast(s, out _, out _);
        }

        public static bool TryGetSpottableCenter(Spottable s, out Vector3 center)
        {
            if (!TryResolveSpottableFast(s, out _, out _))
            {
                center = Vector3.zero;
                return false;
            }

            try
            {
                center = s.GetCenterOfUnit();
                return true;
            }
            catch
            {
                center = Vector3.zero;
                return false;
            }
        }


        /// <summary>
        /// Safely returns the active <see cref="BattlePhase"/> without throwing when
        /// <c>BattleManager.phases</c> is null/empty (e.g., <c>sp_ME_...</c> Mission Editor V2 / reworked streaming battles).
        /// </summary>
        public static BattlePhase TryGetCurrentBattlePhase(BattleManager bm)
        {
            if (bm == null || bm.Pointer == IntPtr.Zero)
                return null;

            var phases = bm.phases;
            if (phases == null)
                return null;

            int idx = bm.currentPhaseNum;
            if ((uint)idx >= (uint)phases.Length)
                return null;

            return phases[idx];
        }

        /// <summary>
        /// Resolves the horizontal direction toward enemy spawn territory on both classic <see cref="BattlePhase"/>
        /// maps and <c>sp_ME_...</c> Mission Editor V2 streaming maps (falling back to <c>SpawnManager.activeSpawns</c>).
        /// </summary>
        public static bool TryGetEnemySpawnDirection(string myFaction, Vector3 fromPos, out Vector3 dir)
        {
            dir = Vector3.zero;
            if (string.IsNullOrEmpty(myFaction))
                return false;

            string canonFaction = InternFaction(myFaction);
            float now = Time.time;

            try
            {
                BattlePhase phase = TryGetCurrentBattlePhase(BattleManager.instance);
                IntPtr phasePtr = phase != null ? phase.Pointer : IntPtr.Zero;
                var cacheKey = (phasePtr, canonFaction);

                if (!_enemySpawnDirCache.TryGetValue(cacheKey, out EnemySpawnDirCacheEntry entry) || now >= entry.ExpireTime)
                {
                    entry = new EnemySpawnDirCacheEntry { ExpireTime = now + 5.0f };

                    if (phase != null && phase.EnemyFactionHasSpawn(canonFaction))
                    {
                        entry.HasCentroid = true;
                        entry.Centroid = phase.GetOppositeFactionTerritoryPosition(canonFaction);
                    }
                    else
                    {
                        var spawns = SpawnManager.activeSpawns;
                        if (spawns != null && spawns.Count > 0)
                        {
                            Vector3 sum = Vector3.zero;
                            int count = 0;
                            for (int i = 0; i < spawns.Count; i++)
                            {
                                SpawnManager sp = spawns[i];
                                if (sp == null || sp.Pointer == IntPtr.Zero || sp.gameObject == null || !sp.gameObject.activeInHierarchy)
                                    continue;

                                string spFact = sp.GetFaction();
                                if (string.IsNullOrEmpty(spFact) || spFact == canonFaction || spFact == "Civilian" || AreSameSideFactions(canonFaction, spFact))
                                    continue;

                                sum += sp.GetSpawnPosition();
                                count++;
                            }

                            if (count > 0)
                            {
                                entry.HasCentroid = true;
                                entry.Centroid = sum / count;
                            }
                        }
                    }

                    if (_enemySpawnDirCache.Count > 32)
                        _enemySpawnDirCache.Clear();
                    _enemySpawnDirCache[cacheKey] = entry;
                }

                if (entry.HasCentroid)
                {
                    Vector3 toEnemy = entry.Centroid - fromPos;
                    toEnemy.y = 0f;
                    if (toEnemy.sqrMagnitude > 1.0f)
                    {
                        dir = toEnemy.normalized;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool TrySampleDryGroundAltitude(Vector3 cand, out float groundY)
        {
            float terrainY = ResourcesManager.GetTerrainAltitude(cand, 0f);
            if (terrainY >= 0.12f)
            {
                groundY = terrainY;
                return true;
            }

            // Outside Unity Terrain bounds (or on mesh islands/custom airfields where GetTerrainAltitude returns 0f),
            // probe solid environment colliders directly so out-of-bounds grounded pilots still resolve dry footing!
            Vector3 probeStart = new Vector3(cand.x, Mathf.Max(cand.y, 0f) + 85.0f, cand.z);
            if (Physics.Raycast(probeStart, Vector3.down, out RaycastHit hit, 180.0f, GetSolidEnvironmentMask(), QueryTriggerInteraction.Ignore) &&
                hit.point.y >= 0.05f &&
                hit.normal.y >= 0.45f)
            {
                groundY = hit.point.y;
                return true;
            }

            groundY = terrainY;
            return false;
        }

        public static bool TryNormalizeFootSpawnPoint(Vector3 rawPos, out Vector3 groundedPos)
        {
            groundedPos = rawPos;
            if (TrySampleDryGroundAltitude(rawPos, out float groundY))
            {
                if (rawPos.y > groundY + 14.0f)
                    return false;

                // Snap Y to ground altitude so 3D distance checks (e.g. MissionTaskRetreat.IsInsideTaskArea) trigger on foot
                groundedPos = new Vector3(rawPos.x, Mathf.Max(groundY, 0.05f), rawPos.z);
                return true;
            }

            return false;
        }

        private static bool TrySampleDryRetreatPoint(Vector3 originPos, Vector3 horizDir, float dist, out Vector3 dryPos)
        {
            dryPos = Vector3.zero;
            horizDir.y = 0f;
            if (horizDir.sqrMagnitude < 0.001f)
                return false;
            horizDir.Normalize();

            for (int attempt = 0; attempt < 5; attempt++)
            {
                float yaw = 0f;
                if (attempt == 1) yaw = 28f;
                else if (attempt == 2) yaw = -28f;
                else if (attempt == 3) yaw = 60f;
                else if (attempt == 4) yaw = -60f;

                Vector3 dir = attempt == 0 ? horizDir : (Quaternion.Euler(0f, yaw, 0f) * horizDir);
                Vector3 cand = originPos + dir * dist;
                if (TrySampleDryGroundAltitude(cand, out float alt))
                {
                    dryPos = new Vector3(cand.x, alt, cand.z);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Resolves the nearest dry, foot-reachable friendly spawn position on both classic <see cref="BattlePhase"/> maps
        /// and <c>sp_ME_...</c> Mission Editor V2 streaming maps (via <c>SpawnManager.activeSpawns</c>).
        /// Filters out sky aircraft spawns and deep-water boat spawns, and snaps Y to terrain altitude.
        /// </summary>
        public static bool TryGetNearestFriendlySpawnPosition(string myFaction, Vector3 fromPos, out Vector3 spawnPos)
        {
            spawnPos = Vector3.zero;
            if (string.IsNullOrEmpty(myFaction))
                return false;

            try
            {
                BattlePhase phase = TryGetCurrentBattlePhase(BattleManager.instance);
                if (phase != null)
                {
                    SpawnManager nearest = phase.GetNearestSpawn(myFaction, fromPos);
                    if (nearest != null &&
                        nearest.Pointer != IntPtr.Zero &&
                        TryNormalizeFootSpawnPoint(nearest.GetSpawnPosition(), out spawnPos))
                    {
                        return true;
                    }
                }

                var spawns = SpawnManager.activeSpawns;
                if (spawns != null && spawns.Count > 0)
                {
                    float bestExactSq = float.MaxValue;
                    Vector3 bestExactPos = Vector3.zero;
                    bool foundExact = false;

                    float bestAlliedSq = float.MaxValue;
                    Vector3 bestAlliedPos = Vector3.zero;
                    bool foundAllied = false;

                    for (int i = 0; i < spawns.Count; i++)
                    {
                        SpawnManager sp = spawns[i];
                        if (sp == null || sp.Pointer == IntPtr.Zero || sp.gameObject == null || !sp.gameObject.activeInHierarchy)
                            continue;

                        string spFaction = sp.GetFaction();
                        if (string.IsNullOrEmpty(spFaction) || spFaction == "Civilian")
                            continue;

                        bool exactMatch = spFaction == myFaction;
                        if (!exactMatch && !AreSameSideFactions(myFaction, spFaction))
                            continue;

                        if (!TryNormalizeFootSpawnPoint(sp.GetSpawnPosition(), out Vector3 cand))
                            continue;

                        float dSq = (cand - fromPos).sqrMagnitude;
                        if (exactMatch)
                        {
                            if (dSq < bestExactSq)
                            {
                                bestExactSq = dSq;
                                bestExactPos = cand;
                                foundExact = true;
                            }
                        }
                        else if (dSq < bestAlliedSq)
                        {
                            bestAlliedSq = dSq;
                            bestAlliedPos = cand;
                            foundAllied = true;
                        }
                    }

                    if (foundExact)
                    {
                        spawnPos = bestExactPos;
                        return true;
                    }
                    if (foundAllied)
                    {
                        spawnPos = bestAlliedPos;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool TryGetAnyFriendlySpawnHorizontalAnchor(string myFaction, Vector3 fromPos, out Vector3 anchorPos)
        {
            anchorPos = Vector3.zero;
            if (string.IsNullOrEmpty(myFaction))
                return false;

            try
            {
                var spawns = SpawnManager.activeSpawns;
                if (spawns != null && spawns.Count > 0)
                {
                    float bestSq = float.MaxValue;
                    bool found = false;
                    for (int i = 0; i < spawns.Count; i++)
                    {
                        SpawnManager sp = spawns[i];
                        if (sp == null || sp.Pointer == IntPtr.Zero || sp.gameObject == null || !sp.gameObject.activeInHierarchy)
                            continue;

                        string spFact = sp.GetFaction();
                        if (string.IsNullOrEmpty(spFact) || spFact == "Civilian")
                            continue;

                        if (spFact != myFaction && !AreSameSideFactions(myFaction, spFact))
                            continue;

                        Vector3 raw = sp.GetSpawnPosition();
                        Vector3 d = raw - fromPos;
                        d.y = 0f;
                        float dSq = d.sqrMagnitude;
                        if (dSq < bestSq)
                        {
                            bestSq = dSq;
                            anchorPos = raw;
                            found = true;
                        }
                    }
                    if (found)
                        return true;
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Computes a rear evacuation point (~85m-125m toward friendly lines) for bailed-out tank crews and grounded aircrews
        /// across classic <see cref="BattlePhase"/> maps, <c>sp_ME_...</c> Mission Editor V2 maps (where <c>currentPhase == null</c>),
        /// out-of-bounds mesh terrain, and open ocean/carrier maps (when <paramref name="allowWaterSurfaceFallback"/> is true).
        /// </summary>
        public static bool TryComputeCrewRetreatDestination(
            string myFaction,
            Vector3 originPos,
            out Vector3 retreatPos,
            bool allowWaterSurfaceFallback = false)
        {
            retreatPos = Vector3.zero;
            if (string.IsNullOrEmpty(myFaction))
                return false;

            try
            {
                bool originIsDry = TrySampleDryGroundAltitude(originPos, out _);

                if (TryGetNearestFriendlySpawnPosition(myFaction, originPos, out Vector3 spawnPos))
                {
                    Vector3 toSpawn = spawnPos - originPos;
                    toSpawn.y = 0f;
                    float dist = toSpawn.magnitude;

                    if (dist >= 75.0f && dist <= 135.0f)
                    {
                        retreatPos = spawnPos;
                        return true;
                    }

                    if (dist > 135.0f)
                    {
                        Vector3 dir = toSpawn / dist;
                        if (TrySampleDryRetreatPoint(originPos, dir, 95.0f, out retreatPos) ||
                            TrySampleDryRetreatPoint(originPos, dir, 125.0f, out retreatPos) ||
                            TrySampleDryRetreatPoint(originPos, dir, 78.0f, out retreatPos) ||
                            TrySampleDryRetreatPoint(originPos, dir, 155.0f, out retreatPos))
                        {
                            return true;
                        }

                        // Pilot ditched or parachuted into open sea/lake far from shore: place a reachable 85m water-surface extraction zone!
                        if ((allowWaterSurfaceFallback || !originIsDry) && dist > 175.0f)
                        {
                            retreatPos = new Vector3(originPos.x + dir.x * 85.0f, 0.0f, originPos.z + dir.z * 85.0f);
                            return true;
                        }

                        retreatPos = spawnPos;
                        return true;
                    }

                    // Tank/vehicle was destroyed within 75m of the nearest friendly spawn: step >= 75m rearward so MissionTaskRetreat's 50m completion sphere doesn't trigger immediately
                    Vector3 spawnDir = dist > 1.0f ? (toSpawn / dist) : Vector3.zero;
                    bool hasEnemyDir = TryGetEnemySpawnDirection(myFaction, originPos, out Vector3 enemyDir);
                    Vector3 rearDir = hasEnemyDir
                        ? ((dist > 1.0f && Vector3.Dot(spawnDir, -enemyDir) > 0.25f) ? spawnDir : -enemyDir)
                        : (dist > 1.0f ? spawnDir : Vector3.back);

                    if (TrySampleDryRetreatPoint(originPos, rearDir, 95.0f, out retreatPos) ||
                        TrySampleDryRetreatPoint(originPos, rearDir, 120.0f, out retreatPos) ||
                        TrySampleDryRetreatPoint(originPos, rearDir, 78.0f, out retreatPos))
                    {
                        return true;
                    }

                    if (dist > 1.0f &&
                        (TrySampleDryRetreatPoint(originPos, spawnDir, 95.0f, out retreatPos) ||
                         TrySampleDryRetreatPoint(originPos, spawnDir, 78.0f, out retreatPos)))
                    {
                        return true;
                    }
                }

                // Carrier / Air-Superiority / Boat-Spawn fallback (where friendly spawns exist only in the sky or on ships):
                if (TryGetAnyFriendlySpawnHorizontalAnchor(myFaction, originPos, out Vector3 anySpawnAnchor))
                {
                    Vector3 toAnchor = anySpawnAnchor - originPos;
                    toAnchor.y = 0f;
                    float aDist = toAnchor.magnitude;
                    Vector3 aDir = aDist > 1.0f
                        ? (toAnchor / aDist)
                        : (TryGetEnemySpawnDirection(myFaction, originPos, out Vector3 eDir) ? -eDir : Vector3.back);

                    if (TrySampleDryRetreatPoint(originPos, aDir, 95.0f, out retreatPos) ||
                        TrySampleDryRetreatPoint(originPos, aDir, 78.0f, out retreatPos) ||
                        TrySampleDryRetreatPoint(originPos, aDir, 130.0f, out retreatPos))
                    {
                        return true;
                    }

                    if (allowWaterSurfaceFallback || !originIsDry)
                    {
                        retreatPos = new Vector3(originPos.x + aDir.x * 85.0f, 0.0f, originPos.z + aDir.z * 85.0f);
                        return true;
                    }
                }

                // Pure Lua / SpawnAISquadGlobal fallback when no SpawnManager exists in scene:
                EnsureWorldSnapshot();
                int sqCount = WorldSquadCount;
                var squads = WorldSquads;

                float bestFriendlySq = 75.0f * 75.0f;
                Vector3 bestFriendlyPos = Vector3.zero;
                bool hasFriendly = false;

                float nearestEnemySq = float.MaxValue;
                Vector3 nearestEnemyPos = Vector3.zero;
                bool hasEnemy = false;

                for (int i = 0; i < sqCount; i++)
                {
                    ref SquadSnapshot snap = ref squads[i];
                    if (snap.UnitCount == 0 || snap.RefOnPlane || string.IsNullOrEmpty(snap.Faction))
                        continue;

                    Vector3 delta = snap.RefPos - originPos;
                    delta.y = 0f;
                    float dSq = delta.sqrMagnitude;
                    if (AreSameSideFactions(myFaction, snap.Faction))
                    {
                        if (!snap.IsVehicleCrew && dSq > bestFriendlySq)
                        {
                            if (TrySampleDryGroundAltitude(snap.RefPos, out float alt))
                            {
                                bestFriendlySq = dSq;
                                bestFriendlyPos = new Vector3(snap.RefPos.x, alt, snap.RefPos.z);
                                hasFriendly = true;
                            }
                        }
                    }
                    else if (AreEnemyFactions(myFaction, snap.Faction) && dSq < nearestEnemySq)
                    {
                        nearestEnemySq = dSq;
                        nearestEnemyPos = snap.RefPos;
                        hasEnemy = true;
                    }
                }

                if (hasEnemy)
                {
                    Vector3 away = originPos - nearestEnemyPos;
                    if (TrySampleDryRetreatPoint(originPos, away, 95.0f, out retreatPos) ||
                        TrySampleDryRetreatPoint(originPos, away, 78.0f, out retreatPos) ||
                        TrySampleDryRetreatPoint(originPos, away, 120.0f, out retreatPos))
                    {
                        return true;
                    }

                    if (allowWaterSurfaceFallback || !originIsDry)
                    {
                        away.y = 0f;
                        Vector3 awayDir = away.sqrMagnitude > 0.01f ? away.normalized : Vector3.back;
                        retreatPos = new Vector3(originPos.x + awayDir.x * 85.0f, 0.0f, originPos.z + awayDir.z * 85.0f);
                        return true;
                    }
                }

                if (hasFriendly)
                {
                    retreatPos = bestFriendlyPos;
                    return true;
                }

                if (allowWaterSurfaceFallback || !originIsDry)
                {
                    retreatPos = new Vector3(originPos.x, 0.0f, originPos.z - 85.0f);
                    return true;
                }
            }
            catch { }

            return false;
        }


        public static int GetSolidEnvironmentMask()
        {
            if (_cachedSolidEnvMask != 0)
                return _cachedSolidEnvMask;

            try
            {
                int gm = ResourcesManager.groundMask.value;
                if (gm != 0)
                {
                    _cachedSolidEnvMask = gm;
                    return gm;
                }
            }
            catch { }

            int terrainLayer = LayerMask.NameToLayer("Terrain");
            _cachedSolidEnvMask = terrainLayer >= 0 ? ((1 << 0) | (1 << terrainLayer)) : (1 << 0);
            return _cachedSolidEnvMask;
        }

        /// <summary>
        /// Returns <c>ResourcesManager.vaultMask | groundMask</c> (<c>Default | Terrain | InvisibleTrepassableWall</c>),
        /// which includes simplified invisible collision walls placed on sandbags, fences, parapets, and window sills.
        /// Use for physical movement, vaulting, and wall-cover geometry probes (keep <see cref="GetSolidEnvironmentMask"/>
        /// for optical sightlines and bullet LOS where <c>InvisibleTrepassableWall</c> is transparent).
        /// </summary>
        public static int GetMovementObstacleMask()
        {
            if (_cachedMovementObstacleMask != 0)
                return _cachedMovementObstacleMask;

            int mask = GetSolidEnvironmentMask();
            try
            {
                int vm = ResourcesManager.vaultMask.value;
                if (vm != 0)
                    mask |= vm;
            }
            catch { }

            int invWallLayer = LayerMask.NameToLayer("InvisibleTrepassableWall");
            if (invWallLayer >= 0)
                mask |= (1 << invWallLayer);

            _cachedMovementObstacleMask = mask;
            return mask;
        }

        public static bool IsMovementBlockedByObstacle(Vector3 origin, Vector3 dir, float dist)
        {
            if (dist <= 0.05f)
                return false;

            float dirSq = VecSqrMag(in dir);
            if (dirSq < 1e-6f)
                return false;

            Vector3 normDir = Abs(dirSq - 1.0f) > 0.01f ? VecScale(in dir, 1f / Sqrt(dirSq)) : dir;
            int mask = GetMovementObstacleMask();

            if (Physics.Raycast(origin, normDir, out RaycastHit rayHit, dist, mask, QueryTriggerInteraction.Ignore) &&
                Abs(rayHit.normal.y) < 0.68f)
            {
                return true;
            }

            // Catch wall corners, thin pillars, and doorframes within body radius without false-blocking walkable slopes/ramps.
            float sphereDist = Max(0.10f, dist - 0.05f);
            if (Physics.SphereCast(VecAddScaled(in origin, in VecUp, 0.34f), 0.20f, normDir, out RaycastHit sphereHit, sphereDist, mask, QueryTriggerInteraction.Ignore) &&
                Abs(sphereHit.normal.y) < 0.68f)
            {
                return true;
            }

            return false;
        }

        private static readonly Collider[] _stepOffCapsuleHits = new Collider[8];

        public static bool IsDirectSegmentBlockedByWall(Vector3 fromFeetPos, Vector3 toFeetPos, out float flatDist, bool ignoreVehicleObstacles = false)
        {
            Vector3 flatDelta = Vec3(toFeetPos.x - fromFeetPos.x, 0f, toFeetPos.z - fromFeetPos.z);
            float flatSq = VecSqrMag(in flatDelta);
            flatDist = flatSq > 1e-8f ? Sqrt(flatSq) : 0f;

            // Reject multi-floor / foundation vertical drops regardless of horizontal distance
            // (closes the <= 0.15m pure-vertical drop loophole).
            if (Abs(toFeetPos.y - fromFeetPos.y) > 0.85f)
                return true;

            int solidMask = GetSolidEnvironmentMask();
            Vector3 startLift = VecAddScaled(in fromFeetPos, in VecUp, 0.34f);
            Vector3 endLift = VecAddScaled(in toFeetPos, in VecUp, 0.34f);
            if ((Physics.Linecast(startLift, endLift, out RaycastHit fwdSlabHit, solidMask, QueryTriggerInteraction.Ignore) &&
                 (!ignoreVehicleObstacles || !IsVehicleCollider(fwdSlabHit.collider)) &&
                 (!IsTerrainCollider(fwdSlabHit.collider) || Abs(fwdSlabHit.normal.y) < 0.62f)) ||
                (Physics.Linecast(endLift, startLift, out RaycastHit revSlabHit, solidMask, QueryTriggerInteraction.Ignore) &&
                 (!ignoreVehicleObstacles || !IsVehicleCollider(revSlabHit.collider)) &&
                 (!IsTerrainCollider(revSlabHit.collider) || Abs(revSlabHit.normal.y) < 0.62f)))
            {
                return true;
            }

            if (flatSq <= 0.15f * 0.15f)
                return false;

            Vector3 dir = VecScale(in flatDelta, 1f / flatDist);
            if (ignoreVehicleObstacles)
            {
                return Physics.Raycast(VecAddScaled(in fromFeetPos, in VecUp, 0.48f), dir, out RaycastHit obsHit, flatDist, GetMovementObstacleMask(), QueryTriggerInteraction.Ignore) &&
                       Abs(obsHit.normal.y) < 0.68f &&
                       !IsVehicleCollider(obsHit.collider);
            }
            return IsMovementBlockedByObstacle(VecAddScaled(in fromFeetPos, in VecUp, 0.48f), dir, flatDist);
        }

        /// <summary>
        /// Validates and surface-snaps a short direct micro-step for grounded AI bots (which run with
        /// <c>CharacterController</c> disabled and translate straight along <c>ai.path</c>'s 3D vector).
        /// Ensures walkable floor continuity at <paramref name="rawTargetPos"/>, snaps <c>.y</c> onto the
        /// real floor surface, and rejects any floor-slab, stair-riser, or wall penetration in either direction.
        /// </summary>
        public static bool TryValidateAndSnapDirectMicroStep(
            Vector3 fromFeetPos,
            Vector3 rawTargetPos,
            out Vector3 snappedTargetPos,
            out float flatDist,
            float maxFlatDist = 2.8f,
            float maxStepDeltaY = 0.75f,
            float maxStepDownDeltaY = -1f,
            bool ignoreVehicleObstacles = false)
        {
            snappedTargetPos = rawTargetPos;
            Vector3 flatDelta = Vec3(rawTargetPos.x - fromFeetPos.x, 0f, rawTargetPos.z - fromFeetPos.z);
            float flatSq = VecSqrMag(in flatDelta);
            flatDist = flatSq > 1e-8f ? Sqrt(flatSq) : 0f;

            bool steppingOffVehicleHull = IsFootBotStandingOnVehicleHull(fromFeetPos);
            bool ignoreVeh = steppingOffVehicleHull || ignoreVehicleObstacles;
            float effectiveMaxUpY = steppingOffVehicleHull ? Max(maxStepDeltaY, 2.85f) : maxStepDeltaY;
            float requestedDownY = maxStepDownDeltaY > maxStepDeltaY ? maxStepDownDeltaY : maxStepDeltaY;
            float effectiveMaxDownY = steppingOffVehicleHull ? Max(requestedDownY, 4.2f) : requestedDownY;
            float maxRawUpY = Max(1.05f, effectiveMaxUpY + 0.35f);
            float maxRawDownY = Max(1.05f, effectiveMaxDownY + 0.35f);

            float rawDeltaY = rawTargetPos.y - fromFeetPos.y;
            if (flatDist > maxFlatDist || rawDeltaY > maxRawUpY || rawDeltaY < -maxRawDownY)
                return false;

            // Sub-12cm in-place nudge: keep current floor Y so micro-jitter never drifts vertically.
            if (!steppingOffVehicleHull && flatSq <= 0.12f * 0.12f)
            {
                snappedTargetPos = Vec3(rawTargetPos.x, fromFeetPos.y, rawTargetPos.z);
                return true;
            }

            int solidMask = GetSolidEnvironmentMask();
            float probeTopY = Max(fromFeetPos.y, rawTargetPos.y) + 0.75f;
            float probeDist = (probeTopY - fromFeetPos.y) + effectiveMaxDownY + 0.15f;
            if (!Physics.Raycast(
                    Vec3(rawTargetPos.x, probeTopY, rawTargetPos.z),
                    VecDown,
                    out RaycastHit floorHit,
                    probeDist,
                    solidMask,
                    QueryTriggerInteraction.Ignore) ||
                floorHit.normal.y < 0.58f ||
                IsVehicleCollider(floorHit.collider))
            {
                return false;
            }

            float snappedDeltaY = floorHit.point.y - fromFeetPos.y;
            if (snappedDeltaY > effectiveMaxUpY || snappedDeltaY < -effectiveMaxDownY)
                return false;

            snappedTargetPos = Vec3(rawTargetPos.x, floorHit.point.y, rawTargetPos.z);

            Vector3 dir = flatDist > 1e-4f ? VecScale(in flatDelta, 1f / flatDist) : VecForward;

            // When intentionally stepping down off a >0.45m elevated ledge/trench rim/rubble/wreck/hull onto lower ground,
            // validate horizontal chest-height exit clearance, vertical drop-shaft clearance (blocking upper-floor slab penetration),
            // dry landing surface, and destination landing capsule instead of casting a diagonal +0.34m chord into the ledge lip.
            if (snappedDeltaY < -0.45f && (steppingOffVehicleHull || effectiveMaxDownY > 0.85f))
            {
                if (floorHit.collider.gameObject.layer == 4 ||
                    (TryGetActiveWaterLevel(out float dropWaterY) &&
                     !CoverAndStancePolicy.ShouldAllowVehicleHullStepOffWaterDepth(steppingOffVehicleHull, floorHit.point.y, dropWaterY)))
                {
                    return false;
                }

                Vector3 chestStart = VecAddScaled(in fromFeetPos, in VecUp, 0.90f);
                Vector3 chestEnd = Vec3(snappedTargetPos.x, chestStart.y, snappedTargetPos.z);
                Vector3 dropShaftBottom = VecAddScaled(in snappedTargetPos, in VecUp, 0.35f);

                if (flatDist > 0.12f)
                {
                    if ((Physics.Linecast(chestStart, chestEnd, out RaycastHit chestFwdHit, solidMask, QueryTriggerInteraction.Ignore) &&
                         (!ignoreVeh || !IsVehicleCollider(chestFwdHit.collider))) ||
                        (Physics.Linecast(chestEnd, chestStart, out RaycastHit chestRevHit, solidMask, QueryTriggerInteraction.Ignore) &&
                         (!ignoreVeh || !IsVehicleCollider(chestRevHit.collider))) ||
                        (!ignoreVeh && IsMovementBlockedByObstacle(chestStart, dir, Min(flatDist, 2.2f))))
                    {
                        return false;
                    }
                }

                // Bidirectional vertical shaft check above the landing spot: guarantees bots on a 2nd-floor building slab
                // never step downward through an intermediate floor/ceiling mesh (regardless of mesh winding order).
                if ((Physics.Linecast(chestEnd, dropShaftBottom, out RaycastHit shaftDownHit, solidMask, QueryTriggerInteraction.Ignore) &&
                     (!ignoreVeh || !IsVehicleCollider(shaftDownHit.collider))) ||
                    (Physics.Linecast(dropShaftBottom, chestEnd, out RaycastHit shaftUpHit, solidMask, QueryTriggerInteraction.Ignore) &&
                     (!ignoreVeh || !IsVehicleCollider(shaftUpHit.collider))))
                {
                    return false;
                }

                if (ignoreVeh)
                {
                    int hitCount = Physics.OverlapCapsuleNonAlloc(
                        VecAddScaled(in snappedTargetPos, in VecUp, 0.54f),
                        VecAddScaled(in snappedTargetPos, in VecUp, 1.45f),
                        0.24f,
                        _stepOffCapsuleHits,
                        GetMovementObstacleMask(),
                        QueryTriggerInteraction.Ignore);
                    for (int hi = 0; hi < hitCount; hi++)
                    {
                        Collider c = _stepOffCapsuleHits[hi];
                        if (IsUnityAlive(c) && !IsVehicleCollider(c))
                            return false;
                    }
                }
                else if (Physics.CheckCapsule(
                        VecAddScaled(in snappedTargetPos, in VecUp, 0.54f),
                        VecAddScaled(in snappedTargetPos, in VecUp, 1.45f),
                        0.24f,
                        GetMovementObstacleMask(),
                        QueryTriggerInteraction.Ignore))
                {
                    return false;
                }

                return true;
            }

            // Bidirectional +0.34m chord check: catches one-sided Unity MeshCollider floor slabs/ceilings
            // both when stepping downward off/through an upper floor and upward under a stair/ceiling slab,
            // without false-blocking gentle convex TerrainCollider ground.
            Vector3 startLift = VecAddScaled(in fromFeetPos, in VecUp, 0.34f);
            Vector3 endLift = VecAddScaled(in snappedTargetPos, in VecUp, 0.34f);
            if ((Physics.Linecast(startLift, endLift, out RaycastHit fwdHit, solidMask, QueryTriggerInteraction.Ignore) &&
                 (!IsTerrainCollider(fwdHit.collider) || Abs(fwdHit.normal.y) < 0.62f) &&
                 (!ignoreVeh || !IsVehicleCollider(fwdHit.collider))) ||
                (Physics.Linecast(endLift, startLift, out RaycastHit revHit, solidMask, QueryTriggerInteraction.Ignore) &&
                 (!IsTerrainCollider(revHit.collider) || Abs(revHit.normal.y) < 0.62f) &&
                 (!ignoreVeh || !IsVehicleCollider(revHit.collider))))
            {
                return false;
            }

            if (flatDist > 0.12f && !ignoreVeh && IsMovementBlockedByObstacle(VecAddScaled(in fromFeetPos, in VecUp, 0.48f), dir, flatDist))
                return false;

            return true;
        }

        public static int GetSmokeOcclusionMask()
        {
            if (_cachedSmokeOcclusionMask != 0)
                return _cachedSmokeOcclusionMask;

            try
            {
                int vm = ResourcesManager.visionMask.value;
                int bm = ResourcesManager.bulletMask.value;
                int diff = vm & ~bm;
                if (diff != 0)
                {
                    _cachedSmokeOcclusionMask = diff;
                    return diff;
                }
            }
            catch { }

            int tfxLayer = LayerMask.NameToLayer("TransparentFX");
            _cachedSmokeOcclusionMask = tfxLayer >= 0 ? (1 << tfxLayer) : (1 << 1);
            return _cachedSmokeOcclusionMask;
        }

        public static bool TryGetActiveCameraPosition(out Vector3 camPos)
        {
            try
            {
                Camera cam = ResourcesManager.mainCamera;
                if (cam == null || cam.Pointer == IntPtr.Zero || !cam.isActiveAndEnabled)
                    cam = Camera.main;

                if (cam != null && cam.Pointer != IntPtr.Zero && cam.transform != null)
                {
                    camPos = cam.transform.position;
                    return true;
                }
            }
            catch { }

            camPos = Vector3.zero;
            return false;
        }

        public static bool TryGetActiveWaterLevel(out float waterLevel)
        {
            try
            {
                FollowingWater water = FollowingWater.instance;
                if (water != null && water.Pointer != IntPtr.Zero && water.isActiveAndEnabled)
                {
                    if (water.Pointer != _cachedWaterInstancePtr)
                    {
                        _cachedWaterInstancePtr = water.Pointer;
                        _cachedWaterRenderer = FollowingWater.GetRenderer();
                    }

                    if (_cachedWaterRenderer != null &&
                        _cachedWaterRenderer.Pointer != IntPtr.Zero &&
                        _cachedWaterRenderer.enabled)
                    {
                        waterLevel = FollowingWater.WaterLevel;
                        return true;
                    }
                }
            }
            catch { }

            waterLevel = -9999f;
            return false;
        }

        public static bool IsVehicleInWater(Vehicle veh)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                return false;
            if (!TryGetActiveWaterLevel(out float waterY))
                return false;
            Vector3 pos = veh.transform.position;
            if (pos.y > waterY + 2.5f)
                return false;
            float terrY = ResourcesManager.GetTerrainAltitude(pos, pos.y);
            return terrY < waterY - 0.25f;
        }

        /// <summary>
        /// Checks whether an impact point is submerged below or across an active <see cref="FollowingWater"/>
        /// or Layer 4 (<c>Water</c>) surface, or occluded from <paramref name="camPos"/> by a tactical smoke volume
        /// (<c>visionMask &amp; ~bulletMask</c>).
        /// </summary>
        public static bool IsPointOccludedByWaterOrSmoke(Vector3 camPos, Vector3 impactPos)
        {
            if (TryGetActiveWaterLevel(out float waterY))
            {
                // Submerged flesh hit or sightline crossing the rendered water plane
                if (impactPos.y < waterY - 0.03f || (camPos.y - waterY) * (impactPos.y - waterY) < 0f)
                    return true;
            }

            int smokeMask = GetSmokeOcclusionMask();
            int lineMask = smokeMask | (1 << 4); // Smoke volumes (TransparentFX) + local Water colliders (Layer 4)
            float distSq = (impactPos - camPos).sqrMagnitude;
            if (distSq > 0.25f)
            {
                if (Physics.Linecast(camPos, impactPos, lineMask, QueryTriggerInteraction.Collide) ||
                    Physics.Linecast(camPos, impactPos + Vector3.up * 0.75f, lineMask, QueryTriggerInteraction.Collide) ||
                    Physics.Linecast(camPos, impactPos + Vector3.up * 1.35f, lineMask, QueryTriggerInteraction.Collide))
                {
                    return true;
                }
            }

            // PhysX Linecast starting inside a SphereCollider skips its own shell; CheckSphere catches inside-smoke hits
            // as well as low-body hits whose 1.5m blood mist cloud blooms into an adjacent smoke volume.
            if (distSq > 2.25f && Physics.CheckSphere(impactPos + Vector3.up * 0.45f, 1.65f, smokeMask, QueryTriggerInteraction.Collide))
                return true;

            if (distSq > 4.0f && Physics.CheckSphere(camPos, 0.35f, smokeMask, QueryTriggerInteraction.Collide))
                return true;

            return false;
        }

        public static bool HasActiveOrPendingSmokeNear(Vector3 myPos, Vector3 landingPos, int sideIdx, float now, float radius = 17.5f)
        {
            if (IsPointInsideSmoke(landingPos) || IsSegmentCrossingSmoke(myPos, landingPos))
                return true;

            return CoverAndStancePolicy.SmokeThrows.HasPendingSmokeNear(landingPos.x, landingPos.y, landingPos.z, sideIdx, now, radius);
        }

        public static bool HasActiveOrRecentSmokeNear(
            Vector3 myPos,
            Vector3 landingPos,
            int sideIdx,
            float now,
            float radius = 32.0f,
            float recentWindowSeconds = 14.0f)
        {
            if (HasActiveOrPendingSmokeNear(myPos, landingPos, sideIdx, now, 17.5f))
                return true;

            return CoverAndStancePolicy.SmokeThrows.HasRecentSmokeWithinWindow(
                landingPos.x, landingPos.y, landingPos.z, sideIdx, now, radius, recentWindowSeconds);
        }

        public static bool IsPointInsideSmoke(Vector3 pos)
        {
            int smokeMask = GetSmokeOcclusionMask();
            return smokeMask != 0 &&
                   Physics.CheckSphere(pos + Vector3.up * 1.0f, 0.55f, smokeMask, QueryTriggerInteraction.Collide);
        }

        public static bool IsSegmentCrossingSmoke(Vector3 fromPos, Vector3 toPos)
        {
            int smokeMask = GetSmokeOcclusionMask();
            if (smokeMask == 0 || (toPos - fromPos).sqrMagnitude < 1.0f)
                return false;
            return Physics.Linecast(
                fromPos + Vector3.up * 1.15f,
                toPos + Vector3.up * 1.15f,
                smokeMask,
                QueryTriggerInteraction.Collide);
        }

        public static bool HasFriendlyEyesBeyondSmoke(Vector3 fromPos, Vector3 toPos, string myFaction, IntPtr selfPtr)
        {
            if (string.IsNullOrEmpty(myFaction))
                return false;

            float dx = toPos.x - fromPos.x;
            float dz = toPos.z - fromPos.z;
            float segFlatSq = dx * dx + dz * dz;
            if (segFlatSq < 1.0f)
                return false;

            float segDist = Mathf.Sqrt(segFlatSq);
            float invLen = 1.0f / segDist;
            float dirX = dx * invLen;
            float dirZ = dz * invLen;
            float minProjDist = Mathf.Max(4.0f, segDist * 0.55f);
            const float maxBeyondTargetSq = 26.0f * 26.0f;
            float now = Time.time;

            EnsureWorldSnapshot();
            var soldiers = WorldSoldiers;
            int count = WorldSoldierCount;
            for (int i = 0; i < count; i++)
            {
                ref SoldierSnapshot sSnap = ref soldiers[i];
                if (sSnap.Ptr == IntPtr.Zero ||
                    sSnap.Ptr == selfPtr ||
                    sSnap.IsInjured ||
                    sSnap.HasSurrendered ||
                    sSnap.IsOnVehicle ||
                    !AreSameSideFactions(myFaction, sSnap.Faction))
                {
                    continue;
                }

                if ((sSnap.Pos - toPos).sqrMagnitude > maxBeyondTargetSq)
                    continue;

                float relX = sSnap.Pos.x - fromPos.x;
                float relZ = sSnap.Pos.z - fromPos.z;
                float proj = relX * dirX + relZ * dirZ;
                if (proj < minProjDist)
                    continue;

                SoldierFastHandles fH = sSnap.Handles;
                if (fH != null && (fH.InSmokeCached || now < fH.Vision.UnderFireUntil))
                    continue;

                Soldier fSol = sSnap.Ref;
                if (!ReferenceEquals(fSol, null) && fSol != null && fSol.GetSuppressionValue() >= 30.0f)
                    continue;

                return true;
            }
            return false;
        }

        public static bool IsBlindSmokePathHighRisk(
            SoldierFastHandles h,
            Vector3 fromPos,
            Vector3 toPos,
            float now,
            bool isEscapingHazardOrRetreating,
            bool isDesperateOvertimeOrGyokusai,
            float currentKnownHarm,
            out float effectiveTraversalHarm)
        {
            effectiveTraversalHarm = currentKnownHarm;
            if (h == null || ReferenceEquals(h.Ref, null))
                return false;

            if (!IsSegmentCrossingSmoke(fromPos, toPos))
                return false;

            bool alreadyInsideSmoke = h.InSmokeCached || IsPointInsideSmoke(fromPos);
            if (alreadyInsideSmoke || isEscapingHazardOrRetreating)
                return false;

            string fac = GetCachedFaction(h, now);
            bool hasFriendlyEyes = !string.IsNullOrEmpty(fac) &&
                                   HasFriendlyEyesBeyondSmoke(fromPos, toPos, fac, h.Ptr);

            return CoverAndStancePolicy.EvaluateBlindSmokeTraversalRisk(
                crossesSmokeAhead: true,
                alreadyInsideSmoke: false,
                hasFriendlyEyesBeyondSmoke: hasFriendlyEyes,
                isEscapingHazardOrRetreating: false,
                isDesperateOvertimeOrGyokusai: isDesperateOvertimeOrGyokusai,
                currentKnownHarm: currentKnownHarm,
                out effectiveTraversalHarm);
        }

        public static bool RaycastEnvironment(
            Vector3 origin,
            Vector3 dir,
            float maxDist,
            Transform ignoreRoot,
            out RaycastHit envHit,
            bool ignoreVehicles = false)
        {
            // ResourcesManager.groundMask (Default | Terrain) hits only solid environment geometry (walls, buildings,
            // sandbags, terrain) and ignores soldier BodyPart colliders, ragdolls, items, foliage, and triggers.
            // Fast path uses a single native Raycast; only allocates from static scratch buffer if the nearest hit
            // belongs to ignoreRoot or (when ignoreVehicles is requested) a Vehicle collider.
            envHit = default;
            if (maxDist <= 0.001f)
                return false;

            int mask = GetSolidEnvironmentMask();
            if (!Physics.Raycast(origin, dir, out envHit, maxDist, mask, QueryTriggerInteraction.Ignore))
                return false;

            IntPtr ignoreRootPtr = (!ReferenceEquals(ignoreRoot, null) && IsUnityNativePtrAlive(ignoreRoot.Pointer))
                ? ignoreRoot.Pointer
                : IntPtr.Zero;
            if (ignoreRootPtr == IntPtr.Zero && !ignoreVehicles)
                return true;

            if (!ShouldIgnoreEnvColliderHit(in envHit, ignoreRootPtr, ignoreVehicles))
                return true;

            if (_envRayScratch == null)
                _envRayScratch = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit>(16);

            int hitCount = Physics.RaycastNonAlloc(origin, dir, _envRayScratch, maxDist, mask, QueryTriggerInteraction.Ignore);
            float bestDistSq = float.MaxValue;
            bool found = false;
            RaycastHit bestHit = default;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit cand = _envRayScratch[i];
                if (ShouldIgnoreEnvColliderHit(in cand, ignoreRootPtr, ignoreVehicles))
                    continue;

                Vector3 candPt = cand.m_Point;
                float dSq = VecDistSq(in candPt, in origin);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestHit = cand;
                    found = true;
                }
            }

            envHit = found ? bestHit : default;
            return found;
        }

        public static bool IsDirectionBlockedByEnvironment(
            Vector3 origin,
            Vector3 dir,
            float dist,
            Transform ignoreRoot,
            bool ignoreVehicles = false)
        {
            return RaycastEnvironment(origin, dir, dist, ignoreRoot, out _, ignoreVehicles);
        }

        public static bool LinecastEnvironment(
            Vector3 start,
            Vector3 end,
            Transform ignoreRoot,
            out RaycastHit envHit,
            bool ignoreVehicles = false)
        {
            Vector3 delta = VecSub(in end, in start);
            float len = VecMag(in delta);
            if (len <= 0.001f)
            {
                envHit = default;
                return false;
            }
            return RaycastEnvironment(start, VecScale(in delta, 1f / len), len, ignoreRoot, out envHit, ignoreVehicles);
        }

        public static Vector3 EvaluateParabolicArcPoint(Vector3 start, Vector3 end, float apexHeight, float t)
        {
            float clampedT = t < 0f ? 0f : (t > 1f ? 1f : t);
            Vector3 p = Vector3.Lerp(start, end, clampedT);
            p.y += 4.0f * clampedT * (1.0f - clampedT) * apexHeight;
            return p;
        }

        public static bool IsThrowableArcClearOfObstacles(
            Vector3 throwerPos,
            Vector3 targetPos,
            Transform ignoreRoot,
            bool isLethal,
            out Vector3 blockedPoint,
            float releaseHeight = 1.45f,
            bool ignoreVehicles = false)
        {
            Vector3 start = Vec3(throwerPos.x, throwerPos.y + releaseHeight, throwerPos.z);
            Vector3 end = Vec3(targetPos.x, targetPos.y + 0.55f, targetPos.z);
            float dx = targetPos.x - throwerPos.x;
            float dz = targetPos.z - throwerPos.z;
            float flatDist = Sqrt(dx * dx + dz * dz);
            if (flatDist < 0.25f)
            {
                blockedPoint = start;
                return false;
            }

            float dy = targetPos.y - start.y;
            float apexHeight = isLethal
                ? Max(dy > 0.5f ? dy * 0.65f + 1.4f : 0f, Clamp(flatDist * 0.24f, 1.50f, 7.0f))
                : Clamp(flatDist * 0.22f, 1.35f, 6.5f);
            Vector3 prev = start;
            for (int seg = 0; seg < 4; seg++)
            {
                float nextT = (seg == 3 && isLethal) ? 0.92f : ((seg + 1) * 0.25f);
                Vector3 next = EvaluateParabolicArcPoint(start, end, apexHeight, nextT);
                if (isLethal || seg < 2 || flatDist * nextT <= 4.5f)
                {
                    if (LinecastEnvironment(prev, next, ignoreRoot, out RaycastHit hit, ignoreVehicles: ignoreVehicles))
                    {
                        blockedPoint = hit.m_Point;
                        return false;
                    }
                }
                prev = next;
            }

            blockedPoint = default;
            return true;
        }

        public static bool HasLowCeilingOverhead(Vector3 feetPos, float maxHeight = 2.6f)
        {
            // Quantize to 2m x 1m x 2m spatial grid cell so indoor ceiling checks are O(1) after first probe
            int gx = RoundToInt(feetPos.x * 0.5f) & 0xFFFF;
            int gy = RoundToInt(feetPos.y) & 0xFFFF;
            int gz = RoundToInt(feetPos.z * 0.5f) & 0xFFFF;
            long cellKey = Logic.CoverAndStancePolicy.ComputeCeilingCacheKey(gx, gy, gz, maxHeight);

            if (_ceilingCache.TryGetValue(cellKey, out bool cachedLowCeiling))
                return cachedLowCeiling;

            Vector3 origin = new Vector3(feetPos.x, feetPos.y + 0.65f, feetPos.z);
            bool hasCeiling = Physics.Raycast(origin, VecUp, maxHeight, GetSolidEnvironmentMask(), QueryTriggerInteraction.Ignore);
            if (_ceilingCache.Count > 4096)
                _ceilingCache.Clear();
            _ceilingCache[cellKey] = hasCeiling;
            return hasCeiling;
        }

        /// <summary>
        /// Distinguishes ground-level tunnels/caves/bunkers (including cavities underneath a
        /// <c>TerrainCollider</c> hillside) from elevated 2nd/3rd floors of bombed buildings.
        /// Zero extra raycasts outdoors.
        /// </summary>
        public static bool IsInsideGroundLevelTunnelOrEnclosed(Vector3 feetPos)
        {
            if (!HasLowCeilingOverhead(feetPos, 8.5f))
                return false;

            int envMask = GetSolidEnvironmentMask();
            if (Physics.Raycast(
                    new Vector3(feetPos.x, feetPos.y + 0.65f, feetPos.z),
                    VecUp,
                    out RaycastHit upHit,
                    12.0f,
                    envMask,
                    QueryTriggerInteraction.Ignore) &&
                IsTerrainCollider(upHit.collider))
            {
                return true;
            }

            if (Physics.Raycast(
                    new Vector3(feetPos.x, feetPos.y - 0.45f, feetPos.z),
                    VecDown,
                    out RaycastHit underHit,
                    5.5f,
                    envMask,
                    QueryTriggerInteraction.Ignore) &&
                underHit.m_Distance >= 1.35f &&
                underHit.m_Normal.y >= 0.58f)
            {
                return false;
            }

            return true;
        }

        private static bool IsBridgeSideOpenDropOff(
            Vector3 feetPos,
            Vector3 horizDir,
            int mask,
            bool requireWater,
            bool hasActiveWater,
            float waterLevel)
        {
            // Check horizontal clearance above stone bridge parapets / steel rails (<= 2.2m) so bridge sides
            // still register as open drop-offs while tall building walls, cliffs, and rising hillsides return false.
            Vector3 horizOrigin = new Vector3(feetPos.x, feetPos.y + 2.25f, feetPos.z);
            for (int k = 0; k < 3; k++)
            {
                float d = k == 0 ? 3.8f : (k == 1 ? 6.5f : 9.2f);
                if (Physics.Raycast(horizOrigin, horizDir, d, mask, QueryTriggerInteraction.Ignore))
                    return false;

                // Cast down 4.35m from +2.50m above feetPos (threshold = -1.85m below feetPos.y)
                Vector3 elevOrigin = new Vector3(feetPos.x + horizDir.x * d, feetPos.y + 2.50f, feetPos.z + horizDir.z * d);
                if (!Physics.Raycast(elevOrigin, VecDown, out RaycastHit downHit, 4.35f, mask, QueryTriggerInteraction.Ignore))
                {
                    if (!requireWater || (hasActiveWater && feetPos.y <= waterLevel + 5.5f))
                        return true;
                }
                else if (hasActiveWater && downHit.m_Point.y <= waterLevel - 0.06f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Safely checks whether <paramref name="col"/> is a Unity <c>TerrainCollider</c> without calling generic
        /// <c>TryCast&lt;TerrainCollider&gt;()</c> or <c>GetComponent&lt;TerrainCollider&gt;()</c>, because
        /// <c>UnityEngine.TerrainPhysicsModule</c> is stripped in ER2's IL2CPP build and generic casts throw
        /// <see cref="ArgumentException"/> ("UnityEngine.TerrainCollider is not an Il2Cpp reference type").
        /// </summary>
        public static bool IsTerrainCollider(Collider col)
        {
            if (ReferenceEquals(col, null) || col == null)
                return false;

            IntPtr ptr = col.Pointer;
            if (ptr == IntPtr.Zero)
                return false;

            if (_terrainColliderCache.TryGetValue(ptr, out bool cached))
                return cached;

            bool isTerrain = false;
            try
            {
                var il2cppType = col.GetIl2CppType();
                if (il2cppType != null)
                    isTerrain = string.Equals(il2cppType.Name, "TerrainCollider", StringComparison.Ordinal);
            }
            catch { }

            if (_terrainColliderCache.Count > 256)
                _terrainColliderCache.Clear();
            _terrainColliderCache[ptr] = isTerrain;
            return isTerrain;
        }

        private static ColliderEnvMeta GetColliderEnvMeta(Collider col)
        {
            if (!IsUnityAlive(col))
                return default;

            IntPtr ptr = col.Pointer;
            if (_vehicleColliderCache.TryGetValue(ptr, out ColliderEnvMeta cached))
                return cached;

            ColliderEnvMeta meta = default;
            try
            {
                Transform tr = col.transform;
                Transform root = IsUnityAlive(tr) ? tr.root : null;
                if (IsUnityAlive(root))
                    meta.RootPtr = root.Pointer;

                Rigidbody rb = col.attachedRigidbody;
                if (IsUnityAlive(rb) && IsUnityAlive(rb.GetComponent<Vehicle>()))
                {
                    meta.IsVehicle = true;
                }
                else if (IsUnityAlive(tr))
                {
                    if (IsUnityAlive(root) && IsUnityAlive(root.GetComponent<Vehicle>()))
                        meta.IsVehicle = true;
                    else if (IsUnityAlive(col.GetComponentInParent<Vehicle>()))
                        meta.IsVehicle = true;
                }

                if (IsTerrainCollider(col))
                {
                    meta.ImpactMaterialClass = CoverAndStancePolicy.MaterialHard;
                }
                else
                {
                    bool isHard = meta.IsVehicle;
                    bool isSoftWood = false;
                    bool isConcealment = false;

                    if (!meta.IsVehicle)
                    {
                        string colName = col.name;
                        if (!string.IsNullOrEmpty(colName) &&
                            CoverAndStancePolicy.IsNaturalRockOrCliffName(colName.ToLowerInvariant()))
                        {
                            meta.IsNaturalRockOrCliff = true;
                        }
                        else if (IsUnityAlive(tr) && IsUnityAlive(tr.parent))
                        {
                            string parentName = tr.parent.name;
                            if (!string.IsNullOrEmpty(parentName) &&
                                CoverAndStancePolicy.IsNaturalRockOrCliffName(parentName.ToLowerInvariant()))
                            {
                                meta.IsNaturalRockOrCliff = true;
                            }
                        }
                    }

                    if (!isHard)
                    {
                        var specType = Il2CppInterop.Runtime.Il2CppType.Of<ImpactSpecifier>();
                        Component specComp = col.GetComponent(specType) ?? col.GetComponentInParent(specType);
                        ImpactSpecifier spec = specComp != null ? specComp.TryCast<ImpactSpecifier>() : null;
                        if (spec != null)
                        {
                            ImpactType it = spec.ImpactType;
                            isHard = (it == ImpactType.cement || it == ImpactType.metal || it == ImpactType.terrain);
                            isSoftWood = (it == ImpactType.wood);
                            isConcealment = (it == ImpactType.generic);
                        }
                        else
                        {
                            string cname = col.name;
                            if (!string.IsNullOrEmpty(cname))
                            {
                                string lower = cname.ToLowerInvariant();
                                if (lower.Contains("bush") || lower.Contains("foliage") || lower.Contains("hedge") ||
                                    lower.Contains("shrub") || lower.Contains("fern") || lower.Contains("grass") ||
                                    lower.Contains("leaf") || lower.Contains("leaves") || lower.Contains("reed") ||
                                    lower.Contains("palm"))
                                {
                                    isConcealment = true;
                                }
                                else if (lower.Contains("concrete") || lower.Contains("stone") || lower.Contains("brick") ||
                                         lower.Contains("rock") || lower.Contains("wall") || lower.Contains("bunker") ||
                                         lower.Contains("steel") || lower.Contains("iron") || lower.Contains("sandbag"))
                                {
                                    isHard = true;
                                }
                                else if (lower.Contains("wood") || lower.Contains("plank") || lower.Contains("fence") || lower.Contains("crate"))
                                {
                                    isSoftWood = true;
                                }
                            }
                        }
                    }

                    meta.ImpactMaterialClass = CoverAndStancePolicy.ClassifyImpactMaterial(isHard, isSoftWood, isConcealment);
                }
            }
            catch { }

            if (_vehicleColliderCache.Count > 1024)
                _vehicleColliderCache.Clear();
            _vehicleColliderCache[ptr] = meta;
            return meta;
        }

        private static ColliderEnvMeta GetColliderEnvMetaFromHit(in RaycastHit hit)
        {
            int colId = hit.m_Collider;
            if (colId != 0 && _vehicleColliderCacheById.TryGetValue(colId, out ColliderEnvMeta cached))
                return cached;

            ColliderEnvMeta meta = GetColliderEnvMeta(hit.collider);
            if (colId != 0)
            {
                if (_vehicleColliderCacheById.Count > 1024)
                    _vehicleColliderCacheById.Clear();
                _vehicleColliderCacheById[colId] = meta;
            }
            return meta;
        }

        private static bool ShouldIgnoreEnvColliderHit(in RaycastHit hit, IntPtr ignoreRootPtr, bool ignoreAllVehicles)
        {
            if (!ignoreAllVehicles && ignoreRootPtr == IntPtr.Zero)
                return false;

            ColliderEnvMeta meta = GetColliderEnvMetaFromHit(in hit);
            return (ignoreAllVehicles && meta.IsVehicle) ||
                   (ignoreRootPtr != IntPtr.Zero && meta.RootPtr == ignoreRootPtr);
        }

        /// <summary>
        /// Non-allocating octree query backed by a cleared reusable IL2CPP list.
        /// Callers must finish reading results before calling this helper again.
        /// </summary>
        public static Il2CppSystem.Collections.Generic.List<AiDestination> GetNearbyCoversNonAlloc(
            PointOctree<AiDestination> octree,
            Vector3 pos,
            float radius)
        {
            if (octree == null)
                return null;

            if (_sharedOctreeCoverResults == null)
                _sharedOctreeCoverResults = new Il2CppSystem.Collections.Generic.List<AiDestination>(64);
            else
                _sharedOctreeCoverResults.Clear();

            octree.GetNearbyNonAlloc(pos, radius, _sharedOctreeCoverResults);
            return _sharedOctreeCoverResults;
        }

        internal static int GetCoverScanParams(int count, int maxScan, IntPtr actorPtr, out int startOffset)
        {
            if (count <= maxScan || maxScan <= 0)
            {
                startOffset = 0;
                return 1;
            }
            int stride = (count + maxScan - 1) / maxScan;
            startOffset = (int)((uint)GetDeterministicHash(actorPtr, FastFrameCount >> 3) % (uint)stride);
            return stride;
        }

        /// <summary>
        /// Pointer-cached check identifying colliders belonging to a <see cref="Vehicle"/> hull, turret,
        /// or chassis so foot bots never vault onto, or snap walkable ground destinations onto, vehicle roofs.
        /// </summary>
        public static bool IsVehicleCollider(Collider col) => GetColliderEnvMeta(col).IsVehicle;

        /// <summary>
        /// Zero-allocation <see cref="RaycastHit.colliderInstanceID"/> overload of <see cref="IsVehicleCollider"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsVehicleColliderHit(in RaycastHit hit) => GetColliderEnvMetaFromHit(in hit).IsVehicle;

        public static bool IsHitOnVehicleRoot(in RaycastHit hit, Transform expectedRoot)
        {
            if (ReferenceEquals(expectedRoot, null) || !IsUnityNativePtrAlive(expectedRoot.Pointer))
                return false;
            ColliderEnvMeta meta = GetColliderEnvMetaFromHit(in hit);
            return meta.IsVehicle && meta.RootPtr == expectedRoot.Pointer;
        }

        /// <summary>
        /// Zero-allocation <see cref="RaycastHit.colliderInstanceID"/> query classifying the hit collider as
        /// hard cover, soft wood, or foliage/generic concealment for smart cover selection.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte GetHitImpactMaterialClass(in RaycastHit hit) => GetColliderEnvMetaFromHit(in hit).ImpactMaterialClass;

        /// <summary>
        /// Returns <c>true</c> if a dismounted foot bot's feet are currently resting on top of a <see cref="Vehicle"/> collider.
        /// </summary>
        public static bool IsFootBotStandingOnVehicleHull(Vector3 feetPos)
        {
            return Physics.Raycast(
                       VecAddScaled(in feetPos, in VecUp, 0.45f),
                       VecDown,
                       out RaycastHit hit,
                       1.15f,
                       GetSolidEnvironmentMask(),
                       QueryTriggerInteraction.Ignore) &&
                   GetColliderEnvMetaFromHit(in hit).IsVehicle;
        }

        private static readonly Vector3 BridgeDiagNE = new Vector3(0.70710678f, 0f, 0.70710678f);
        private static readonly Vector3 BridgeDiagNW = new Vector3(0.70710678f, 0f, -0.70710678f);
        private static readonly Vector3 BridgeRight = new Vector3(1f, 0f, 0f);
        private static readonly Vector3 BridgeLeft = new Vector3(-1f, 0f, 0f);
        private static readonly Vector3 BridgeBack = new Vector3(0f, 0f, -1f);
        private static readonly Vector3 BridgeNegDiagNE = new Vector3(-0.70710678f, 0f, -0.70710678f);
        private static readonly Vector3 BridgeNegDiagNW = new Vector3(-0.70710678f, 0f, 0.70710678f);

        /// <summary>
        /// Safely checks whether <paramref name="pos"/> sits below the terrain heightmap surface
        /// (e.g., inside volcanic caves or underground tunnels).
        /// </summary>
        public static bool IsPositionUnderground(Vector3 pos, float depth = 0.5f)
        {
            try
            {
                return ResourcesManager.IsUnderground(pos, depth);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsWalkableBridgeSpanAxis(Vector3 centerPt, Vector3 spanDir, int mask)
        {
            Vector3 chestOrigin = new Vector3(centerPt.x, centerPt.y + 1.25f, centerPt.z);
            for (int side = 0; side < 2; side++)
            {
                float sign = side == 0 ? 1f : -1f;
                Vector3 dir = new Vector3(spanDir.x * sign, 0f, spanDir.z * sign);
                if (Physics.Raycast(chestOrigin, dir, 3.5f, mask, QueryTriggerInteraction.Ignore))
                    return false;

                Vector3 downOrigin = new Vector3(centerPt.x + dir.x * 3.5f, centerPt.y + 1.50f, centerPt.z + dir.z * 3.5f);
                if (!Physics.Raycast(downOrigin, VecDown, out RaycastHit spanHit, 2.75f, mask, QueryTriggerInteraction.Ignore) ||
                    spanHit.m_Normal.y < 0.78f ||
                    Abs(spanHit.m_Point.y - centerPt.y) > 1.25f)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Validates that moving from <paramref name="fromFeetPos"/> to <paramref name="toGroundPos"/>
        /// does not leap up a sheer cliff or vertical rock wall. Uses 0 raycasts for flat/steep-reject
        /// fast paths and 1 midpoint downward raycast only for climbs above 4.0m.
        /// </summary>
        public static bool IsWalkableHillsideClimb(Vector3 fromFeetPos, Vector3 toGroundPos)
        {
            float deltaY = toGroundPos.y - fromFeetPos.y;
            if (deltaY <= 2.8f)
                return true;

            float dx = toGroundPos.x - fromFeetPos.x;
            float dz = toGroundPos.z - fromFeetPos.z;
            float flatSq = dx * dx + dz * dz;
            if (flatSq < 0.25f)
                return false;

            float flatDist = Sqrt(flatSq);
            if (deltaY > Max(2.8f, flatDist * 0.72f))
                return false;

            if (deltaY <= 4.0f)
                return true;

            Vector3 midOrigin = new Vector3(
                (fromFeetPos.x + toGroundPos.x) * 0.5f,
                Max(fromFeetPos.y, toGroundPos.y) + 2.5f,
                (fromFeetPos.z + toGroundPos.z) * 0.5f);
            bool hasMid = Physics.Raycast(
                midOrigin,
                VecDown,
                out RaycastHit midHit,
                Abs(deltaY) + 5.5f,
                GetSolidEnvironmentMask(),
                QueryTriggerInteraction.Ignore);
            return CoverAndStancePolicy.IsWalkableHillsideBoundChord(
                flatDist,
                deltaY,
                hasMid,
                hasMid ? midHit.m_Normal.y : 0f,
                hasMid ? (midHit.m_Point.y - fromFeetPos.y) : 0f);
        }

        public static bool IsOnBridgeOrNarrowCrossing(Vector3 feetPos)
        {
            // Quantize to 2m x 1m x 2m spatial grid cell so bridge/crossing checks are O(1) after first probe
            int gx = RoundToInt(feetPos.x * 0.5f) & 0xFFFF;
            int gy = RoundToInt(feetPos.y) & 0xFFFF;
            int gz = RoundToInt(feetPos.z * 0.5f) & 0xFFFF;
            long cellKey = ((long)gx << 32) | ((long)gy << 16) | (uint)gz;

            if (_bridgeCellCache.TryGetValue(cellKey, out bool cachedBridge))
                return cachedBridge;

            bool isBridge = false;
            if (!HasLowCeilingOverhead(feetPos, 3.8f) && !IsPositionUnderground(feetPos, 0.5f))
            {
                int mask = GetSolidEnvironmentMask();
                if (Physics.Raycast(new Vector3(feetPos.x, feetPos.y + 0.85f, feetPos.z), VecDown, out RaycastHit centerHit, 2.0f, mask, QueryTriggerInteraction.Ignore) &&
                    !ReferenceEquals(centerHit.collider, null) &&
                    centerHit.m_Normal.y >= 0.85f)
                {
                    bool isTerrain = IsTerrainCollider(centerHit.collider);
                    bool isRockOrCliff = !isTerrain && GetColliderEnvMetaFromHit(in centerHit).IsNaturalRockOrCliff;
                    bool hasActiveWater = TryGetActiveWaterLevel(out float waterLevel);
                    Vector3 centerPt = centerHit.m_Point;

                    // Dry TerrainCollider hillsides (like Kos slopes) and volcanic rock/cliff meshes are NEVER bridges.
                    // Only allow TerrainCollider if near active water so true land-causeways still qualify.
                    if (!isRockOrCliff && (!isTerrain || (hasActiveWater && centerPt.y <= waterLevel + 5.5f)))
                    {
                        bool isBuildingRoof = false;
                        if (!isTerrain &&
                            Physics.Raycast(new Vector3(centerPt.x, centerPt.y - 0.45f, centerPt.z), VecDown, out RaycastHit underHit, 5.5f, mask) &&
                            !ReferenceEquals(underHit.collider, null) &&
                            underHit.m_Distance >= 1.15f &&
                            !IsTerrainCollider(underHit.collider))
                        {
                            isBuildingRoof = true;
                        }

                        if (!isBuildingRoof)
                        {
                            bool dropX = IsBridgeSideOpenDropOff(feetPos, BridgeRight, mask, isTerrain, hasActiveWater, waterLevel) &&
                                         IsBridgeSideOpenDropOff(feetPos, BridgeLeft, mask, isTerrain, hasActiveWater, waterLevel);
                            bool dropZ = IsBridgeSideOpenDropOff(feetPos, VecForward, mask, isTerrain, hasActiveWater, waterLevel) &&
                                         IsBridgeSideOpenDropOff(feetPos, BridgeBack, mask, isTerrain, hasActiveWater, waterLevel);
                            if (dropX ^ dropZ)
                            {
                                Vector3 spanDir = dropX ? VecForward : BridgeRight;
                                isBridge = IsWalkableBridgeSpanAxis(centerPt, spanDir, mask);
                            }
                            else if (!dropX && !dropZ)
                            {
                                bool dropD1 = IsBridgeSideOpenDropOff(feetPos, BridgeDiagNE, mask, isTerrain, hasActiveWater, waterLevel) &&
                                              IsBridgeSideOpenDropOff(feetPos, BridgeNegDiagNE, mask, isTerrain, hasActiveWater, waterLevel);
                                bool dropD2 = IsBridgeSideOpenDropOff(feetPos, BridgeDiagNW, mask, isTerrain, hasActiveWater, waterLevel) &&
                                              IsBridgeSideOpenDropOff(feetPos, BridgeNegDiagNW, mask, isTerrain, hasActiveWater, waterLevel);
                                if (dropD1 ^ dropD2)
                                {
                                    Vector3 spanDir = dropD1 ? BridgeDiagNW : BridgeDiagNE;
                                    isBridge = IsWalkableBridgeSpanAxis(centerPt, spanDir, mask);
                                }
                            }
                        }
                    }
                }
            }

            if (_bridgeCellCache.Count > 2048)
                _bridgeCellCache.Clear();
            _bridgeCellCache[cellKey] = isBridge;
            return isBridge;
        }

        /// <summary>
        /// Checks whether the soldier is currently on, targeting, or approaching within <c>10.5m</c> of a bridge
        /// or narrow crossing along their active path so vanilla's sideways squad-spacing scatter is cancelled
        /// before it can pull bots down embankment ravines adjacent to bridge approaches.
        /// </summary>
        public static bool IsApproachingOrOnBridge(SoldierAI ai, SoldierFastHandles h, Vector3 myPos, Vector3 moveDest)
        {
            if (IsOnBridgeOrNarrowCrossing(myPos) || IsOnBridgeOrNarrowCrossing(moveDest))
                return true;

            Vector3 probeTarget = moveDest;
            if (!ReferenceEquals(ai, null) && h != null)
            {
                IntPtr pathPtr = GetRawAiPathPtr(ai);
                if (pathPtr != IntPtr.Zero && GetPathNodesCountFast(pathPtr) > 0)
                {
                    if (TryGetCurrentPathNodePointFast(pathPtr, out Vector3 nodePt))
                    {
                        if (IsOnBridgeOrNarrowCrossing(nodePt))
                            return true;

                        Vector3 toNode = new Vector3(nodePt.x - myPos.x, 0f, nodePt.z - myPos.z);
                        if (VecSqrMag(in toNode) > 10.5f * 10.5f)
                            probeTarget = nodePt;
                    }
                }
            }

            Vector3 toProbe = new Vector3(probeTarget.x - myPos.x, 0f, probeTarget.z - myPos.z);
            float probeDistSq = VecSqrMag(in toProbe);
            if (probeDistSq > 10.5f * 10.5f)
            {
                Vector3 dir = VecScale(in toProbe, 1f / Sqrt(probeDistSq));
                Vector3 probeXZ = VecAddScaled(in myPos, in dir, 10.5f);
                if (Physics.Raycast(
                        new Vector3(probeXZ.x, myPos.y + 4.0f, probeXZ.z),
                        VecDown,
                        out RaycastHit aheadHit,
                        9.0f,
                        GetSolidEnvironmentMask(),
                        QueryTriggerInteraction.Ignore) &&
                    IsOnBridgeOrNarrowCrossing(aheadHit.m_Point))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Verifies that a candidate cover/bounding position for a soldier currently on a bridge or narrow crossing
        /// lands squarely on walkable deck geometry at roughly the same elevation (not off an edge, into water, or inside a pillar).
        /// </summary>
        public static bool IsSafeBridgeDeckStep(Vector3 currentFeetPos, Vector3 candidatePos, out Vector3 snappedGroundPos)
        {
            snappedGroundPos = candidatePos;
            int mask = GetSolidEnvironmentMask();
            Vector3 probeOrigin = new Vector3(candidatePos.x, currentFeetPos.y + 1.35f, candidatePos.z);
            if (!Physics.Raycast(probeOrigin, Vector3.down, out RaycastHit hit, 2.50f, mask, QueryTriggerInteraction.Ignore))
                return false;

            if (hit.normal.y < 0.65f || Mathf.Abs(hit.point.y - currentFeetPos.y) > 1.15f)
                return false;

            if (hit.collider == null || hit.collider.gameObject.layer == 4)
                return false;

            if (TryGetActiveWaterLevel(out float waterLevel) && hit.point.y <= waterLevel + 0.15f)
                return false;

            if (Physics.CheckSphere(hit.point + Vector3.up * 0.65f, 0.26f, mask, QueryTriggerInteraction.Ignore))
                return false;

            snappedGroundPos = hit.point;
            return true;
        }

        /// <summary>
        /// Casts downward onto solid environment geometry from <c>(probePos.x, currentFeetPos.y + liftY, probePos.z)</c>
        /// and validates slope walkability, active water clearance, non-terrain rooftop/drop rejection
        /// (<c>|Î”y| &gt; maxNonTerrainDeltaY</c> while preserving full <c>TerrainCollider</c> hillside climbs and
        /// probing beneath overhead bridge decks / upper-floor slabs when unobstructed at <c>+0.60m</c>),
        /// and standing capsule clearance against solid + <c>InvisibleTrepassableWall</c> collider interiors.
        /// </summary>
        public static bool TrySnapWalkableGroundProbe(
            Vector3 currentFeetPos,
            Vector3 probePos,
            float liftY,
            float maxRayDist,
            float minNormalY,
            float maxNonTerrainDeltaY,
            bool hasWater,
            float waterLevel,
            out Vector3 snappedGroundPos,
            float maxNonTerrainDownDeltaY = -1f)
        {
            snappedGroundPos = probePos;
            int envMask = GetSolidEnvironmentMask();
            float topY = currentFeetPos.y + liftY;
            Vector3 downDir = new Vector3(0f, -1f, 0f);
            if (!Physics.Raycast(
                    new Vector3(probePos.x, topY, probePos.z),
                    downDir,
                    out RaycastHit gHit,
                    maxRayDist,
                    envMask,
                    QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            Collider gCol = gHit.collider;
            int obsMask = 0;
            bool verifiedTerrain = false;
            Vector3 gPt = gHit.m_Point;

            if (IsVehicleCollider(gCol))
            {
                float vehSubDist = (gPt.y - 0.15f) - (topY - maxRayDist);
                if (vehSubDist <= 0.05f ||
                    !Physics.Raycast(
                        new Vector3(probePos.x, gPt.y - 0.15f, probePos.z),
                        downDir,
                        out RaycastHit vehSubHit,
                        vehSubDist,
                        envMask,
                        QueryTriggerInteraction.Ignore) ||
                    (gPt.y - vehSubHit.m_Point.y) < 1.90f)
                {
                    return false;
                }

                gHit = vehSubHit;
                gPt = vehSubHit.m_Point;
                gCol = vehSubHit.collider;
                if (IsVehicleCollider(gCol))
                    return false;
            }

            // If an elevated ray (lifted high enough for steep >45 deg TerrainCollider climbs) hits an overhead
            // non-terrain roof, 2nd-floor slab, or bridge deck above currentFeetPos.y + maxNonTerrainDeltaY,
            // probe beneath it before checking roof slope so indoor 1st-floor halls and under-bridge/canopy spans
            // still resolve walkable ground while sealed sheds/buildings remain blocked by their exterior walls.
            if (gPt.y - currentFeetPos.y > maxNonTerrainDeltaY)
            {
                bool hitIsTerrain = IsTerrainCollider(gCol);
                bool botUnderOverhead = hitIsTerrain && HasLowCeilingOverhead(currentFeetPos, 8.5f);
                if (hitIsTerrain && !botUnderOverhead)
                {
                    verifiedTerrain = true;
                }
                else
                {
                    float overheadY = gPt.y;
                    float subTopY = currentFeetPos.y + maxNonTerrainDeltaY;
                    float subMaxDist = subTopY - (topY - maxRayDist);
                    RaycastHit subHit = default;
                    bool foundUnderRoof = subMaxDist > 0.05f &&
                        Physics.Raycast(
                            new Vector3(probePos.x, subTopY, probePos.z),
                            downDir,
                            out subHit,
                            subMaxDist,
                            envMask,
                            QueryTriggerInteraction.Ignore);

                    if (foundUnderRoof)
                    {
                        Vector3 subPt = subHit.m_Point;
                        if (overheadY - subPt.y < 1.90f)
                        {
                            foundUnderRoof = false;
                        }
                        else
                        {
                            obsMask = GetMovementObstacleMask();
                            Vector3 fromLift = new Vector3(currentFeetPos.x, currentFeetPos.y + 0.60f, currentFeetPos.z);
                            Vector3 toLift = new Vector3(subPt.x, subPt.y + 0.60f, subPt.z);
                            if ((Physics.Linecast(fromLift, toLift, out RaycastHit fwdWallHit, obsMask, QueryTriggerInteraction.Ignore) &&
                                 (!IsTerrainCollider(fwdWallHit.collider) || MathF.Abs(fwdWallHit.m_Normal.y) < 0.62f)) ||
                                (Physics.Linecast(toLift, fromLift, out RaycastHit revWallHit, obsMask, QueryTriggerInteraction.Ignore) &&
                                 (!IsTerrainCollider(revWallHit.collider) || MathF.Abs(revWallHit.m_Normal.y) < 0.62f)))
                            {
                                foundUnderRoof = false;
                            }
                            else
                            {
                                gHit = subHit;
                                gPt = subPt;
                                gCol = subHit.collider;
                                if (IsVehicleCollider(gCol))
                                    return false;
                            }
                        }
                    }

                    if (!foundUnderRoof)
                    {
                        if (!hitIsTerrain)
                            return false;

                        // Near a tunnel mouth, allow keeping an elevated outdoor terrain ramp ONLY if
                        // <= 3.5m above the bot and unobstructed in both directions against envMask
                        // (so one-sided TerrainCollider tunnel roofs block the reverse ray).
                        if (gPt.y - currentFeetPos.y > 3.5f)
                            return false;

                        Vector3 fromLift = new Vector3(currentFeetPos.x, currentFeetPos.y + 0.60f, currentFeetPos.z);
                        Vector3 rampLift = new Vector3(gPt.x, gPt.y + 0.60f, gPt.z);
                        if (Physics.Linecast(fromLift, rampLift, envMask, QueryTriggerInteraction.Ignore) ||
                            Physics.Linecast(rampLift, fromLift, envMask, QueryTriggerInteraction.Ignore))
                        {
                            return false;
                        }

                        verifiedTerrain = true;
                    }
                }
            }

            if (gHit.m_Normal.y < minNormalY)
                return false;

            if (hasWater && gPt.y <= waterLevel + 0.15f)
                return false;

            // Reject unreachable building/shed/bunker rooftops and deep cellar/canal drops on non-terrain
            // colliders while allowing full TerrainCollider hillside climbs/descents.
            float effectiveDownLimit = maxNonTerrainDownDeltaY > maxNonTerrainDeltaY ? maxNonTerrainDownDeltaY : maxNonTerrainDeltaY;
            float deltaY = gPt.y - currentFeetPos.y;
            if (!verifiedTerrain &&
                (deltaY > maxNonTerrainDeltaY || deltaY < -effectiveDownLimit) &&
                !IsTerrainCollider(gCol))
            {
                return false;
            }

            // Reject collider interiors (solid BoxColliders where an elevated ray started inside the volume,
            // crates, boulders, low overhangs, and InvisibleTrepassableWall sandbag/fence boxes).
            // Lower sphere center is at +0.54m (0.54 * 0.50 = 0.27m > 0.24m radius) so steep 55-60 deg
            // TerrainCollider hillsides (minNormalY >= 0.50) never self-intersect the ground plane.
            if (obsMask == 0)
                obsMask = GetMovementObstacleMask();
            if (Physics.CheckCapsule(
                    new Vector3(gPt.x, gPt.y + 0.54f, gPt.z),
                    new Vector3(gPt.x, gPt.y + 1.45f, gPt.z),
                    0.24f,
                    obsMask,
                    QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            snappedGroundPos = gPt;
            return true;
        }

        // =====================================================================
        // Zero-Allocation Human Player Aim-Lane Cache (SP + Co-op Crosshair Yield)
        // Refreshed at 12.5 Hz (0.08s) so friendly bots avoid claiming cover or
        // squad spacing inside a human player's sights and proactively duck/yield.
        // =====================================================================
        public struct PlayerAimLane
        {
            public IntPtr Ptr;
            public Soldier Ref;
            public Transform RootTr;
            public string Faction;
            public Vector3 FeetPos;
            public Vector3 AimOrigin;
            public Vector3 AimDir3D;
            public Vector3 AimDirFlat;
            public Vector3 RightFlat;
            public float MaxClearForward;
            public float HalfCorridorWidth;
            public bool IsAdsOrFiring;
            public bool IsActivelyFiringOrMounted;
            public bool IsProne;
            public bool IsCrouched;
        }

        public static PlayerAimLane[] ActivePlayerAimLanes = new PlayerAimLane[32];
        public static int ActivePlayerAimLaneCount;
        private static float _nextPlayerAimLaneRefreshTime;

        public struct VehicleDangerCorridor
        {
            public IntPtr VehiclePtr;
            public Vehicle Ref;
            public string Faction;
            public Vector3 HullCenter;
            public Vector3 TravelDirFlat;
            public Vector3 RightFlat;
            public float HalfWidth;
            public float HalfLength;
            public float SpeedMs;
            public float MinFwd;
            public float MaxFwd;
            public float CorridorHalfWidth;
            public bool IsTank;
            public bool IsPlayerDriven;
            public bool IsReversing;
        }

        public static VehicleDangerCorridor[] ActiveVehicleDangerCorridors = new VehicleDangerCorridor[32];
        public static int ActiveVehicleDangerCorridorCount;
        private static float _nextVehicleDangerCorridorRefreshTime;

        public struct AudibleGroundVehicle
        {
            public IntPtr VehiclePtr;
            public string Faction;
            public Vector3 Pos;
            public float MaxSoundDistance;
            public float SpeedMs;
            public bool IsTank;
            public bool IsMoving;
        }

        public static AudibleGroundVehicle[] ActiveAudibleGroundVehicles = new AudibleGroundVehicle[32];
        public static int ActiveAudibleGroundVehicleCount;

        public static void EnsureVehicleDangerCorridorsUpdated(float now)
        {
            if (now < _nextVehicleDangerCorridorRefreshTime && now >= _nextVehicleDangerCorridorRefreshTime - 2.0f)
                return;

            _nextVehicleDangerCorridorRefreshTime = now + 0.10f;
            int prevCount = ActiveVehicleDangerCorridorCount;
            ActiveVehicleDangerCorridorCount = 0;
            int prevAudibleCount = ActiveAudibleGroundVehicleCount;
            ActiveAudibleGroundVehicleCount = 0;

            try
            {
                var allVehicles = Vehicle.allVehicles;
                if (allVehicles != null)
                {
                    int vCount = allVehicles.Count;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vehicle v = allVehicles[i];
                        if (ReferenceEquals(v, null) || v == null || v.Pointer == IntPtr.Zero || !v.CanFight())
                            continue;

                        VehicleFastHandles vh = GetOrCreateVehicleHandles(v);
                        if (vh == null || !vh.IsWheeledOrTank)
                            continue;

                        Transform tr = vh.Tr != null ? vh.Tr : v.transform;
                        if (tr == null)
                            continue;

                        Vector3 vWorldPos = tr.position;
                        if (vh.LastTrackedWorldPosTime > 0f && now > vh.LastTrackedWorldPosTime)
                        {
                            float dt = now - vh.LastTrackedWorldPosTime;
                            if (dt >= 0.04f && dt <= 0.60f)
                            {
                                Vector3 instVel = new Vector3((vWorldPos.x - vh.LastTrackedWorldPos.x) / dt, 0f, (vWorldPos.z - vh.LastTrackedWorldPos.z) / dt);
                                if (instVel.sqrMagnitude > 45.0f * 45.0f)
                                    vh.EstimatedFlatVel = Vector3.zero;
                                else
                                    vh.EstimatedFlatVel = vh.EstimatedFlatVel.sqrMagnitude < 0.04f
                                        ? instVel
                                        : Vector3.Lerp(vh.EstimatedFlatVel, instVel, 0.65f);
                            }
                            else if (dt > 0.60f)
                            {
                                vh.EstimatedFlatVel = Vector3.zero;
                            }
                        }
                        else if (vh.LastTrackedWorldPosTime <= 0f || now < vh.LastTrackedWorldPosTime)
                        {
                            vh.EstimatedFlatVel = Vector3.zero;
                        }
                        vh.LastTrackedWorldPos = vWorldPos;
                        vh.LastTrackedWorldPosTime = now;

                        string vehFaction = VeteranAndTacticsPatches.GetVehicleCrewFaction(v);
                        if (string.IsNullOrEmpty(vehFaction))
                            continue;

                        Vector3 fwd = tr.forward;
                        fwd.y = 0f;
                        fwd = fwd.sqrMagnitude > 0.001f ? fwd.normalized : Vector3.forward;

                        Vector3 right = tr.right;
                        right.y = 0f;
                        right = right.sqrMagnitude > 0.001f ? right.normalized : new Vector3(fwd.z, 0f, -fwd.x);

                        MovableVehicle mv = vh.Movable;
                        float speedMs = mv != null ? Mathf.Abs(mv.GetCurrentSpeed()) : 0f;
                        Rigidbody rb = GetCachedVehicleRb(vh);
                        Vector3 rbVel = rb != null ? rb.velocity : Vector3.zero;
                        float rbFlatSpeed = Mathf.Sqrt(rbVel.x * rbVel.x + rbVel.z * rbVel.z);

                        Vector3 estVel = vh.EstimatedFlatVel;
                        float estFlatSpeed = Mathf.Sqrt(estVel.x * estVel.x + estVel.z * estVel.z);
                        Vector3 bestVel = rbFlatSpeed >= 0.50f ? rbVel : estVel;
                        float bestVelSpeed = rbFlatSpeed >= 0.50f ? rbFlatSpeed : estFlatSpeed;
                        float effSpeed = Mathf.Max(speedMs, bestVelSpeed);

                        bool isPlayerDriven = IsAnyHumanPlayerDriving(v);
                        bool isHumanControlled = isPlayerDriven ||
                            (IsInMultiplayerRoom() && !IsLocallyOwnedVehicle(v) && v.HasDriver() && IsAnyHumanPlayerInsideVehicle(v));
                        AIVehicle aiVeh = vh.AiVeh;
                        bool isReversing = (aiVeh != null && aiVeh.going_in_retro) ||
                                           (bestVelSpeed >= 0.35f && Vector3.Dot(new Vector3(bestVel.x / bestVelSpeed, 0f, bestVel.z / bestVelSpeed), fwd) < -0.35f) ||
                                           (isPlayerDriven && v.movingDir.y < -0.10f);
                        IntPtr vehPathPtr = aiVeh != null && !aiVeh.placingInUnstuck && !isReversing && !aiVeh.stopToShoot
                            ? GetRawAiVehiclePathPtr(aiVeh)
                            : IntPtr.Zero;
                        bool aiMovingIntent = aiVeh != null &&
                                              !aiVeh.placingInUnstuck &&
                                              (isReversing ||
                                               (!aiVeh.stopToShoot &&
                                                vehPathPtr != IntPtr.Zero &&
                                                GetPathNodesCountFast(vehPathPtr) > 0 &&
                                                now >= aiVeh.resumeDriveTime - 0.50f));

                        bool hullPivoting = false;
                        if (vh.IsTank && effSpeed < 0.45f)
                        {
                            VehicleTank tank = vh.Tank;
                            if (tank != null && Mathf.Abs(tank.curRotationSpeed) >= 0.15f)
                                hullPivoting = true;
                        }

                        if (!vh.EngineSoundDistChecked && mv != null)
                        {
                            vh.EngineSoundDistChecked = true;
                            int msd = mv.MaxSoundDistance;
                            vh.CachedEngineMaxSoundDist = msd > 10 ? (float)msd : (vh.IsTank ? 150.0f : 90.0f);
                        }

                        bool isVehMoving = effSpeed >= 0.45f || hullPivoting;
                        bool engineRunning = mv != null && (isVehMoving || (v.HasDriver() && (mv.engineStarted || mv.engineStarting || mv.engine_looping)));
                        if (engineRunning && TryEnsureArrayCapacity(ref ActiveAudibleGroundVehicles, ActiveAudibleGroundVehicleCount + 1, 256))
                        {
                            ActiveAudibleGroundVehicles[ActiveAudibleGroundVehicleCount++] = new AudibleGroundVehicle
                            {
                                VehiclePtr = v.Pointer,
                                Faction = vehFaction,
                                Pos = vWorldPos,
                                MaxSoundDistance = vh.CachedEngineMaxSoundDist > 10f ? vh.CachedEngineMaxSoundDist : (vh.IsTank ? 150f : 90f),
                                SpeedMs = effSpeed,
                                IsTank = vh.IsTank,
                                IsMoving = isVehMoving
                            };
                        }

                        if (effSpeed < 0.45f && !isHumanControlled && !aiMovingIntent && !hullPivoting)
                            continue;

                        Vector3 travelDir = bestVelSpeed >= 0.45f
                            ? new Vector3(bestVel.x / bestVelSpeed, 0f, bestVel.z / bestVelSpeed)
                            : (isReversing ? -fwd : fwd);
                        Vector3 travelRight = new Vector3(travelDir.z, 0f, -travelDir.x);

                        Vector4 obb = VeteranAndTacticsPatches.GetCachedVehicleLocalHullObb(v);
                        float halfWidth = obb.x;
                        float halfLength = obb.y;
                        Vector3 hullCenter = vWorldPos + right * obb.z + fwd * obb.w;

                        bool stationaryHuman = isHumanControlled && effSpeed < 0.35f && Mathf.Abs(v.movingDir.y) < 0.08f && !hullPivoting;
                        bool pivotOnly = !isHumanControlled && effSpeed < 0.45f && !aiMovingIntent && hullPivoting;
                        float minFwd = stationaryHuman ? (-halfLength - 0.8f) : (pivotOnly ? (-halfLength - 1.2f) : (-halfLength * 0.40f));
                        float maxFwd = stationaryHuman
                            ? (halfLength + 4.5f)
                            : (pivotOnly ? (halfLength + 2.6f) : Mathf.Clamp(halfLength + (vh.IsTank ? 6.5f : 5.5f) + effSpeed * 1.15f, 6.5f, 18.5f));
                        float corridorHalfWidth = stationaryHuman
                            ? (halfWidth + 1.15f)
                            : (halfWidth + (vh.IsTank ? 1.85f : 1.45f));

                        if (!TryEnsureArrayCapacity(ref ActiveVehicleDangerCorridors, ActiveVehicleDangerCorridorCount + 1, 256))
                            break;

                        ActiveVehicleDangerCorridors[ActiveVehicleDangerCorridorCount++] = new VehicleDangerCorridor
                        {
                            VehiclePtr = v.Pointer,
                            Ref = v,
                            Faction = vehFaction,
                            HullCenter = hullCenter,
                            TravelDirFlat = travelDir,
                            RightFlat = travelRight,
                            HalfWidth = halfWidth,
                            HalfLength = halfLength,
                            SpeedMs = effSpeed,
                            MinFwd = minFwd,
                            MaxFwd = maxFwd,
                            CorridorHalfWidth = corridorHalfWidth,
                            IsTank = vh.IsTank,
                            IsPlayerDriven = isHumanControlled,
                            IsReversing = isReversing
                        };
                    }
                }
            }
            catch { }

            if (prevCount > ActiveVehicleDangerCorridorCount)
                Array.Clear(ActiveVehicleDangerCorridors, ActiveVehicleDangerCorridorCount, prevCount - ActiveVehicleDangerCorridorCount);
            if (prevAudibleCount > ActiveAudibleGroundVehicleCount)
                Array.Clear(ActiveAudibleGroundVehicles, ActiveAudibleGroundVehicleCount, prevAudibleCount - ActiveAudibleGroundVehicleCount);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsPointInFriendlyVehicleDangerCorridor(Vector3 worldPoint, string faction, float extraWidth = 0f)
        {
            if (string.IsNullOrEmpty(faction))
                return false;

            EnsureVehicleDangerCorridorsUpdated(Time.time);
            int count = ActiveVehicleDangerCorridorCount;
            if (count == 0)
                return false;

            for (int i = 0; i < count; i++)
            {
                ref VehicleDangerCorridor c = ref ActiveVehicleDangerCorridors[i];
                if (!AreSameSideFactions(faction, c.Faction))
                    continue;
                if (Mathf.Abs(worldPoint.y - c.HullCenter.y) > 3.2f)
                    continue;

                float dx = worldPoint.x - c.HullCenter.x;
                float dz = worldPoint.z - c.HullCenter.z;
                float fwd = dx * c.TravelDirFlat.x + dz * c.TravelDirFlat.z;
                if (fwd < c.MinFwd || fwd > c.MaxFwd)
                    continue;

                float lat = Mathf.Abs(dx * c.RightFlat.x + dz * c.RightFlat.z);
                if (lat <= c.CorridorHalfWidth + extraWidth)
                    return true;
            }

            return false;
        }

        public static bool TryGetBlockingFriendlyVehicleDangerCorridor(
            Vector3 worldPoint,
            string faction,
            float extraWidth,
            out VehicleDangerCorridor corridor,
            out float forwardDist,
            out float signedLateral,
            out Vector3 clearStepDir)
        {
            EnsureVehicleDangerCorridorsUpdated(Time.time);
            int count = ActiveVehicleDangerCorridorCount;
            for (int i = 0; i < count; i++)
            {
                ref VehicleDangerCorridor c = ref ActiveVehicleDangerCorridors[i];
                if (!AreSameSideFactions(faction, c.Faction))
                    continue;
                if (Mathf.Abs(worldPoint.y - c.HullCenter.y) > 3.2f)
                    continue;

                float dx = worldPoint.x - c.HullCenter.x;
                float dz = worldPoint.z - c.HullCenter.z;
                float fwd = dx * c.TravelDirFlat.x + dz * c.TravelDirFlat.z;
                if (fwd < c.MinFwd || fwd > c.MaxFwd)
                    continue;

                float latSigned = dx * c.RightFlat.x + dz * c.RightFlat.z;
                if (Mathf.Abs(latSigned) <= c.CorridorHalfWidth + extraWidth)
                {
                    corridor = c;
                    forwardDist = fwd;
                    signedLateral = latSigned;
                    float sideSign = latSigned >= 0f ? 1f : -1f;
                    clearStepDir = c.RightFlat * sideSign;
                    return true;
                }
            }

            corridor = default;
            forwardDist = 0f;
            signedLateral = 0f;
            clearStepDir = Vector3.zero;
            return false;
        }

        public static bool TryGetNearestAudibleEnemyVehicle(
            Vector3 observerPos,
            string observerFaction,
            float maxQueryRadius,
            float now,
            out Vector3 vehiclePos,
            out float vehicleDist,
            out bool isTank,
            out bool isMoving)
        {
            vehiclePos = Vector3.zero;
            vehicleDist = -1f;
            isTank = false;
            isMoving = false;
            if (string.IsNullOrEmpty(observerFaction) || maxQueryRadius <= 0f)
                return false;

            EnsureVehicleDangerCorridorsUpdated(now);
            int count = ActiveAudibleGroundVehicleCount;
            if (count <= 0)
                return false;

            float rain01 = RainIntensity01;
            float ambientDeaf01 = VisionPatches.ComputeAmbientAcousticDeafening01(observerPos, now);
            float bestRankSq = float.MaxValue;
            float bestTrueDistSq = 0f;
            bool found = false;

            for (int i = 0; i < count; i++)
            {
                ref AudibleGroundVehicle av = ref ActiveAudibleGroundVehicles[i];
                if (!AreEnemyFactions(observerFaction, av.Faction))
                    continue;

                float dx = av.Pos.x - observerPos.x;
                float dy = av.Pos.y - observerPos.y;
                float dz = av.Pos.z - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq <= 0.25f)
                    continue;

                float audibleR = VisionPatches.ComputeVehicleEngineAudibleRadius(av.MaxSoundDistance, av.IsTank, av.IsMoving, rain01, ambientDeaf01);
                float effR = Mathf.Min(maxQueryRadius, audibleR);
                if (distSq > effR * effR)
                    continue;

                float rankSq = distSq * (av.IsTank ? (av.IsMoving ? 0.72f : 1.05f) : (av.IsMoving ? 0.95f : 1.25f));
                if (rankSq < bestRankSq)
                {
                    bestRankSq = rankSq;
                    bestTrueDistSq = distSq;
                    vehiclePos = av.Pos;
                    isTank = av.IsTank;
                    isMoving = av.IsMoving;
                    found = true;
                }
            }

            if (!found)
                return false;

            vehicleDist = Mathf.Sqrt(bestTrueDistSq);
            return true;
        }
        private static Camera _cachedMainCamera;
        private static float _nextMainCameraLookupTime;

        private static Camera GetCachedMainCamera(float now)
        {
            if (!ReferenceEquals(_cachedMainCamera, null) && _cachedMainCamera != null && _cachedMainCamera.isActiveAndEnabled)
                return _cachedMainCamera;

            if (now < _nextMainCameraLookupTime)
                return null;

            _nextMainCameraLookupTime = now + 1.0f;
            _cachedMainCamera = Camera.main;
            return (!ReferenceEquals(_cachedMainCamera, null) && _cachedMainCamera != null && _cachedMainCamera.isActiveAndEnabled)
                ? _cachedMainCamera
                : null;
        }

        private static void TryAppendPlayerAimLane(Soldier p, SoldierFastHandles h, bool isLocalPlayer, float now)
        {
            if (h == null ||
                h.Tr == null ||
                p == null ||
                !p.IsAlive ||
                p.HasSurrended())
            {
                return;
            }

            string faction = GetCachedFaction(h, now);
            if (string.IsNullOrEmpty(faction))
                return;

            bool onGroundVeh = false;
            Transform rootTr = h.RootTr;
            if (p.IsOnVehicle())
            {
                VehicleFastHandles vh = GetOrCreateVehicleHandles(p.GetCurrentVehicle());
                if (vh == null || vh.IsAir || vh.IsParachute)
                    return;

                onGroundVeh = true;
                if (vh.RootTr != null)
                    rootTr = vh.RootTr;
            }

            Vector3 feetPos = h.Tr.position;
            Vector3 aimOrigin;
            Vector3 aimDir3D;

            bool activelyFiringOrMounted = onGroundVeh ||
                                           p.UsingBipod() ||
                                           p.pressTriggerRequest ||
                                           VisionPatches.HasFiredRecently(p, 2.2f);
            bool adsOrFiring = activelyFiringOrMounted ||
                               p.IsAiming ||
                               p.IsAutoCoverAimActive;

            if (isLocalPlayer && (onGroundVeh || p.UsingBipod() || p.IsAiming || p.IsAutoCoverAimActive))
            {
                Camera cam = GetCachedMainCamera(now);
                if (cam != null && cam.transform != null)
                {
                    aimOrigin = cam.transform.position;
                    aimDir3D = cam.transform.forward;
                }
                else
                {
                    aimOrigin = GetSafeSoldierGunPosition(p, h);
                    aimDir3D = GetSafeSoldierFireDir(p, h, isLocalPlayer);
                }
            }
            else
            {
                aimOrigin = GetSafeSoldierGunPosition(p, h);
                aimDir3D = GetSafeSoldierFireDir(p, h, isLocalPlayer);
            }

            if (aimDir3D.sqrMagnitude < 0.001f)
                aimDir3D = h.Tr.forward;
            else
                aimDir3D.Normalize();

            Vector3 aimFlat = new Vector3(aimDir3D.x, 0f, aimDir3D.z);
            if (aimFlat.sqrMagnitude < 0.001f)
            {
                Vector3 trFwd = h.Tr.forward;
                aimFlat = new Vector3(trFwd.x, 0f, trFwd.z);
            }
            if (aimFlat.sqrMagnitude < 0.001f)
                return;

            aimFlat.Normalize();
            Vector3 rightFlat = new Vector3(aimFlat.z, 0f, -aimFlat.x);

            SoldierPose pose = onGroundVeh ? SoldierPose.Crouch : p.m_pose;

            if (!TryEnsureArrayCapacity(ref ActivePlayerAimLanes, ActivePlayerAimLaneCount + 1, 256))
                return;

            ActivePlayerAimLanes[ActivePlayerAimLaneCount++] = new PlayerAimLane
            {
                Ptr = h.Ptr,
                Ref = p,
                RootTr = rootTr,
                Faction = faction,
                FeetPos = feetPos,
                AimOrigin = aimOrigin,
                AimDir3D = aimDir3D,
                AimDirFlat = aimFlat,
                RightFlat = rightFlat,
                MaxClearForward = activelyFiringOrMounted ? 20.0f : (adsOrFiring ? 16.5f : 9.5f),
                HalfCorridorWidth = adsOrFiring ? 1.35f : 0.95f,
                IsAdsOrFiring = adsOrFiring,
                IsActivelyFiringOrMounted = activelyFiringOrMounted,
                IsProne = pose == SoldierPose.Prone,
                IsCrouched = pose == SoldierPose.Crouch
            };
        }

        public static void EnsurePlayerAimLanesUpdated()
        {
            float now = Time.time;
            if (now >= _nextPlayerAimLaneRefreshTime || now < _nextPlayerAimLaneRefreshTime - 2.0f)
            {
                _nextPlayerAimLaneRefreshTime = now + 0.08f;
                int prevCount = ActivePlayerAimLaneCount;
                ActivePlayerAimLaneCount = 0;

                try
                {
                    Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
                    IntPtr localPtr = IntPtr.Zero;
                    if (!ReferenceEquals(localPlayer, null) && localPlayer != null && localPlayer.IsAlive)
                    {
                        SoldierFastHandles lpH = GetOrCreateSoldierHandles(localPlayer);
                        if (lpH != null)
                        {
                            localPtr = lpH.Ptr;
                            TryAppendPlayerAimLane(localPlayer, lpH, isLocalPlayer: true, now);
                        }
                    }

                    if (IsInMultiplayerRoom())
                    {
                        EnsureWorldSnapshot();
                        int solCount = WorldSoldierCount;
                        var soldiers = WorldSoldiers;
                        for (int i = 0; i < solCount; i++)
                        {
                            ref SoldierSnapshot snap = ref soldiers[i];
                            if (!snap.IsPlayer || snap.Ptr == localPtr || snap.Ref == null)
                                continue;

                            SoldierFastHandles rpH = GetOrCreateSoldierHandles(snap.Ref);
                            TryAppendPlayerAimLane(snap.Ref, rpH, isLocalPlayer: false, now);
                        }
                    }
                }
                catch { }

                if (prevCount > ActivePlayerAimLaneCount)
                    Array.Clear(ActivePlayerAimLanes, ActivePlayerAimLaneCount, prevCount - ActivePlayerAimLaneCount);
            }
        }

        /// <summary>
        /// Zero-allocation, zero-raycast cover filter (~15ns) used in CombatCover.IsCoverAvailable
        /// and local cover searches so friendly bots never claim cover spots inside a human player's sightline.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsCoverInPlayerAimLane(Vector3 coverPos, Vector3 coverShootDirFlat, string coverFaction = null)
        {
            EnsurePlayerAimLanesUpdated();
            int count = ActivePlayerAimLaneCount;
            if (count == 0)
                return false;

            for (int i = 0; i < count; i++)
            {
                ref PlayerAimLane lane = ref ActivePlayerAimLanes[i];
                if (Mathf.Abs(coverPos.y - lane.FeetPos.y) > 4.5f)
                    continue;

                // Filter friendly cover directly by faction when known so flank cover inside an active MG lane
                // isn't exempted by angle; fall back to shoot-direction dot for legacy 2-arg callers.
                if (!string.IsNullOrEmpty(coverFaction))
                {
                    if (!AreSameSideFactions(lane.Faction, coverFaction))
                        continue;
                }
                else if (coverShootDirFlat.sqrMagnitude > 0.001f &&
                         Vector3.Dot(lane.AimDirFlat, coverShootDirFlat) < (lane.IsActivelyFiringOrMounted ? -0.25f : 0.05f))
                {
                    continue;
                }

                float dx = coverPos.x - lane.AimOrigin.x;
                float dz = coverPos.z - lane.AimOrigin.z;
                float fwd = dx * lane.AimDirFlat.x + dz * lane.AimDirFlat.z;
                if (fwd < 0.35f || fwd > lane.MaxClearForward)
                    continue;

                float rayY = lane.AimOrigin.y + lane.AimDir3D.y * fwd;
                if (rayY > coverPos.y + 2.35f || rayY < coverPos.y - 0.55f)
                    continue;

                float lat = Mathf.Abs(dx * lane.RightFlat.x + dz * lane.RightFlat.z);
                if (lat <= lane.HalfCorridorWidth + 0.20f + fwd * 0.03f)
                    return true;
            }

            return false;
        }

        public static bool TryGetBlockingFriendlyPlayerAimLane(
            IntPtr botPtr,
            string botFaction,
            Vector3 worldPoint,
            float extraWidth,
            out PlayerAimLane blockingLane,
            out float forwardDist,
            out float signedLateral,
            out Vector3 clearStepDir)
        {
            EnsurePlayerAimLanesUpdated();
            int count = ActivePlayerAimLaneCount;
            for (int i = 0; i < count; i++)
            {
                ref PlayerAimLane lane = ref ActivePlayerAimLanes[i];
                if (lane.Ptr == botPtr || !AreSameSideFactions(botFaction, lane.Faction))
                    continue;

                if (Mathf.Abs(worldPoint.y - lane.FeetPos.y) > 4.5f)
                    continue;

                float dx = worldPoint.x - lane.AimOrigin.x;
                float dz = worldPoint.z - lane.AimOrigin.z;
                float fwd = dx * lane.AimDirFlat.x + dz * lane.AimDirFlat.z;
                if (fwd < 0.30f || fwd > lane.MaxClearForward)
                    continue;

                // Ignore when the player is aiming steep overhead (e.g. AA fire at aircraft) or steep below
                float rayY = lane.AimOrigin.y + lane.AimDir3D.y * fwd;
                if (rayY > worldPoint.y + 2.35f || rayY < worldPoint.y - 0.55f)
                    continue;

                float sLat = dx * lane.RightFlat.x + dz * lane.RightFlat.z;
                float halfWidth = lane.HalfCorridorWidth + extraWidth + fwd * 0.035f;
                if (Mathf.Abs(sLat) <= halfWidth)
                {
                    blockingLane = lane;
                    forwardDist = fwd;
                    signedLateral = sLat;
                    if (Mathf.Abs(sLat) > 0.08f)
                        clearStepDir = sLat >= 0f ? lane.RightFlat : -lane.RightFlat;
                    else
                        clearStepDir = ((GetDeterministicHash(botPtr, 97) & 1) == 0) ? lane.RightFlat : -lane.RightFlat;
                    return true;
                }
            }

            blockingLane = default;
            forwardDist = 0f;
            signedLateral = 0f;
            clearStepDir = Vector3.zero;
            return false;
        }

        /// <summary>
        /// Zero-allocation danger-close blast + dispersion safety check for handheld knee mortars and static/on-map
        /// indirect-fire artillery/mortars. Checks the local player, remote human players, and all friendly squads.
        /// </summary>
        public static bool IsIndirectFireImpactDangerClose(
            string myFaction,
            Vector3 impactPos,
            IntPtr shooterPtr = default,
            float friendlySafeRadius = 29.0f,
            float playerSafeRadius = 35.0f)
        {
            if (string.IsNullOrEmpty(myFaction))
                return false;

            float playerSafeSq = playerSafeRadius * playerSafeRadius;
            float friendlySafeSq = friendlySafeRadius * friendlySafeRadius;

            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (localPlayer != null &&
                localPlayer.IsAlive &&
                localPlayer.Pointer != shooterPtr)
            {
                SoldierFastHandles lpHandles = GetOrCreateSoldierHandles(localPlayer);
                string lpFaction = GetCachedFaction(lpHandles, Time.time);
                if (lpHandles != null &&
                    lpHandles.Tr != null &&
                    !string.IsNullOrEmpty(lpFaction) &&
                    AreSameSideFactions(myFaction, lpFaction))
                {
                    Vehicle pVeh = localPlayer.IsOnVehicle() ? localPlayer.GetCurrentVehicle() : null;
                    if (pVeh == null || !pVeh.IsAirVehicle())
                    {
                        Vector3 dP = lpHandles.Tr.position - impactPos;
                        if (dP.x * dP.x + dP.z * dP.z <= playerSafeSq && Mathf.Abs(dP.y) <= 22.0f)
                            return true;
                    }
                }
            }

            EnsureWorldSnapshot();
            int sqCount = WorldSquadCount;
            if (sqCount <= 0)
                return false;

            float maxSquadCheckRadius = Mathf.Max(friendlySafeRadius, playerSafeRadius) + 48.0f;
            float maxSquadCheckSq = maxSquadCheckRadius * maxSquadCheckRadius;
            var squads = WorldSquads;
            var soldiers = WorldSoldiers;

            for (int s = 0; s < sqCount; s++)
            {
                ref SquadSnapshot sqSnap = ref squads[s];
                if (sqSnap.UnitCount == 0 || sqSnap.RefOnPlane || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                if (!AreSameSideFactions(myFaction, sqSnap.Faction))
                    continue;

                Vector3 sqDelta = sqSnap.RefPos - impactPos;
                if (sqDelta.x * sqDelta.x + sqDelta.z * sqDelta.z > maxSquadCheckSq)
                    continue;

                int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                for (int i = sqSnap.UnitStartIndex; i < end; i++)
                {
                    ref SoldierSnapshot solSnap = ref soldiers[i];
                    if (solSnap.Ptr == shooterPtr || solSnap.Ref == null)
                        continue;

                    Vector3 d = solSnap.Pos - impactPos;
                    float rSq = solSnap.IsPlayer ? playerSafeSq : friendlySafeSq;
                    if (d.x * d.x + d.z * d.z <= rSq && Mathf.Abs(d.y) <= 22.0f)
                        return true;
                }
            }

            return false;
        }


        // =====================================================================
        // Zero-GC Flat Battlefield World Snapshot (Eliminates Per-Frame & O(N^2)/O(N^3) Squad.AllSquads Scans)
        // =====================================================================
        public struct SquadSnapshot
        {
            public IntPtr Ptr;
            public Squad Ref;
            public Soldier Leader;
            public Soldier RefSoldier;
            public Vector3 RefPos;
            public string Faction;
            public int UnitStartIndex;
            public int UnitCount;
            public bool LeaderIsAlive;
            public bool IsVehicleCrew;
            public bool IsPlayerInSquad;
            public bool LeaderOnVehicle;
            public bool LeaderOnGroundVehicle;
            public bool RefOnPlane;
            public bool HasIntrinsicRadio;
            public bool HasRadioOrRelay;
            public bool IsSpottedOrAware;
            public byte ActiveVehicleMarkerKind;
        }

        public struct SoldierSnapshot
        {
            public IntPtr Ptr;
            public Soldier Ref;
            public SoldierFastHandles Handles;
            public IntPtr SquadPtr;
            public Vector3 Pos;
            public string Faction;
            public bool IsPlayer;
            public int OwnerActorNr;
            public bool IsOnVehicle;
            public bool IsExposedStaticGunner;
            public bool IsSquadLeader;
            public bool IsRadioman;
            public bool HasSurrendered;
            public bool IsSpotted;
            public bool IsInjured;
            public bool IsMedic;
            public bool IsAmmoCarrier;
            public bool CanBorrowAmmo;
            public bool HasHeadgear;
            public bool IsMachineGunner;
            public bool IsAntiTank;
            public bool IsSniper;
            public bool IsUsingBipod;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsEligibleInfantryCombatTarget(in SoldierSnapshot ws, bool allowExposedStaticGunner = true)
        {
            return ws.Ptr != IntPtr.Zero &&
                   !ws.HasSurrendered &&
                   (!ws.IsOnVehicle || (allowExposedStaticGunner && ws.IsExposedStaticGunner));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool ShouldIgnoreVehiclesForTargetLos(in SoldierSnapshot ws)
        {
            return ws.IsExposedStaticGunner;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool ShouldIgnoreVehiclesForTargetLos(SoldierFastHandles tgtSolH, float now)
        {
            return tgtSolH != null && IsExposedStaticEmplacementGunner(tgtSolH, now);
        }

        public static bool ShouldIgnoreVehiclesForTargetLos(Spottable target, float now)
        {
            if (ReferenceEquals(target, null) || target.Pointer == IntPtr.Zero)
                return false;
            return VisionAcousticsPolicy.ShouldTreatInfantryTargetAsVehicleMountedForLos(
                target.IsWheeledVehicleOrTank(),
                TryGetSoldierHandles(target.Pointer, out SoldierFastHandles tgtSolH) && IsExposedStaticEmplacementGunner(tgtSolH, now));
        }

        private static void RefreshSoldierRoleTagsIfNeeded(Soldier u, SoldierFastHandles h, float now)
        {
            if (u == null || h == null)
                return;

            if (now >= h.Combat.NextRoleTagRefreshTime || now < h.Combat.NextRoleTagRefreshTime - 10.0f)
            {
                h.Combat.NextRoleTagRefreshTime = now + 4.5f;
                h.Combat.CachedIsMachineGunner = GetCachedGunnerAndBipod(h, now, out _);
                bool sniper = u.isMarksMan || u.IsMarksman();
                if (!sniper)
                {
                    GenericGun heldGun = u.GetHeldGun();
                    if (!ReferenceEquals(heldGun, null) && IsUnityAlive(heldGun))
                        sniper = heldGun.IsSniperRifle() || heldGun.HasScopeWithMagnification();
                    if (!sniper && GetCachedOpticZoom(h, now) > 1.05f)
                        sniper = true;
                }
                h.Combat.CachedIsSniper = sniper;
                VeteranAndTacticsPatches.HasUsableAntiTankCapability(u);
            }
        }

        public static SquadSnapshot[] WorldSquads = new SquadSnapshot[96];
        public static int WorldSquadCount;
        public static SoldierSnapshot[] WorldSoldiers = new SoldierSnapshot[384];
        public static int WorldSoldierCount;
        public static SoldierSnapshot[] WorldInjuredSoldiers = new SoldierSnapshot[64];
        public static int WorldInjuredSoldierCount;
        public static readonly int[] WorldAirSquadIndices = new int[32];
        public static int WorldAirSquadCount;
        public static readonly bool[] SideHasLiveRadioAsset = new bool[2];
        public static readonly bool[] SideEverObservedRadioAsset = new bool[2];
        public static string HumanPlayerSingleFaction;
        public static bool HasSingleHumanPlayerSide;

        public static int GetEffectiveTacticalIntensityTier(string unitFaction)
        {
            int preset = VisionConfig.TacticalIntensityPreset != null ? VisionConfig.TacticalIntensityPreset.Value : 0;
            if (preset <= 0)
                return 0;
            bool vanillaPvp = VisionConfig.EnableVanillaPvpMode != null && VisionConfig.EnableVanillaPvpMode.Value;
            bool sameSide = HasSingleHumanPlayerSide &&
                            !string.IsNullOrEmpty(unitFaction) &&
                            AreSameSideFactions(unitFaction, HumanPlayerSingleFaction);
            return CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(preset, vanillaPvp, HasSingleHumanPlayerSide, sameSide);
        }

        public static CommandAndHqPolicy.TacticalIntensityModifiers GetTacticalIntensityModifiersForFaction(string unitFaction)
        {
            return CommandAndHqPolicy.GetTacticalIntensityModifiers(GetEffectiveTacticalIntensityTier(unitFaction));
        }

        public static string GetTacticalIntensityShortLabel()
        {
            int preset = VisionConfig.TacticalIntensityPreset != null ? VisionConfig.TacticalIntensityPreset.Value : 0;
            if (preset <= 0) return "Std";
            if (preset == 1) return "Hrd";
            if (preset == 2) return "Rth";
            if (VisionConfig.EnableVanillaPvpMode != null && VisionConfig.EnableVanillaPvpMode.Value)
                return "Std(PvP)";
            return HasSingleHumanPlayerSide ? "ElEn" : "ElEn->Rth";
        }

        private static readonly Dictionary<IntPtr, int> _worldSquadIndexByPtr = new Dictionary<IntPtr, int>(96);
        private static readonly HashSet<IntPtr> _seenWorldSoldierPtrs = new HashSet<IntPtr>(384);
        private static readonly int[] _proxWakePlayerIndices = new int[16];
        private static float _lastWorldSnapshotTime = -999f;
        private static float _nextAnomalyWatchdogScanTime;
        private static float _nextCrewRoleAnomalyLogTime;

        public static bool TryGetSquadSnapshot(IntPtr sqPtr, out SquadSnapshot snap)
        {
            EnsureWorldSnapshot();
            if (sqPtr != IntPtr.Zero && _worldSquadIndexByPtr.TryGetValue(sqPtr, out int idx) && idx >= 0 && idx < WorldSquadCount)
            {
                snap = WorldSquads[idx];
                return true;
            }
            snap = default;
            return false;
        }

        public static bool IsEnemyAircraftOverhead(
            Vector3 groundPos,
            string myFaction,
            float horizRadius = 130f,
            float minAltitudeDelta = 12f,
            float maxAltitudeDelta = 170f)
        {
            if (WorldAirSquadCount <= 0 || string.IsNullOrEmpty(myFaction))
                return false;

            float rSq = horizRadius * horizRadius;
            for (int i = 0; i < WorldAirSquadCount; i++)
            {
                int sqIdx = WorldAirSquadIndices[i];
                if (sqIdx < 0 || sqIdx >= WorldSquadCount)
                    continue;

                ref SquadSnapshot sqSnap = ref WorldSquads[sqIdx];
                if (!sqSnap.RefOnPlane || sqSnap.UnitCount <= 0 || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                if (!AreEnemyFactions(myFaction, sqSnap.Faction))
                    continue;

                float dy = sqSnap.RefPos.y - groundPos.y;
                if (dy < minAltitudeDelta || dy > maxAltitudeDelta)
                    continue;

                float dx = sqSnap.RefPos.x - groundPos.x;
                float dz = sqSnap.RefPos.z - groundPos.z;
                if (dx * dx + dz * dz <= rSq)
                    return true;
            }
            return false;
        }

        public static void WarmWorldSnapshotIfDue()
        {
            if (!VisionConfig.EnableMod.Value || FastTimeSinceLevelLoad < 2.0f || IsHeavyWorkFrame() || IsFrameSpike(0.026f))
                return;

            float now = FastTime;
            if (_lastWorldSnapshotTime < 0f || (now - _lastWorldSnapshotTime) >= 0.32f)
            {
                EnsureWorldSnapshot(0.32f);
            }
        }

        public static void EnsureWorldSnapshot(float maxAge = 0.35f)
        {
            float now = FastTime;
            int frame = FastFrameCount;
            float effMaxAge = IsFrameSpike(0.025f)
                ? Max(maxAge, 0.55f)
                : (FastUnscaledDeltaTime > 0.0143f ? Max(maxAge, 0.45f) : maxAge);
            if (now >= _lastWorldSnapshotTime && _lastWorldSnapshotTime > 0f)
            {
                float age = now - _lastWorldSnapshotTime;
                if (age < effMaxAge)
                    return;

                // If heavy spatial/octree work already ran on this frame OR the previous frame just hitched (> 35ms),
                // reuse the slightly older snapshot so the O(N) snapshot rebuild lands on a clean frame!
                if ((IsHeavyWorkFrame() && age < effMaxAge + 0.30f) ||
                    (IsFrameSpike(0.035f) && age < effMaxAge + 0.55f))
                {
                    return;
                }
            }

            NotifyDirectorWorkThisFrame();
            long profSnapStart = HitchProfiler.Begin();
            HitchProfiler.RecordWorldSnapshotRebuilt();
            _lastWorldSnapshotTime = now;
            FlushExpiredRetreatDespawningSoldiers(now);
            int prevSqCount = WorldSquadCount;
            int prevSolCount = WorldSoldierCount;
            int prevInjCount = WorldInjuredSoldierCount;
            WorldSquadCount = 0;
            WorldSoldierCount = 0;
            WorldInjuredSoldierCount = 0;
            WorldAirSquadCount = 0;
            SideHasLiveRadioAsset[0] = false;
            SideHasLiveRadioAsset[1] = false;
            HumanPlayerSingleFaction = null;
            HasSingleHumanPlayerSide = false;
            CachedLocalPlayerHandles = null;
            CachedLocalPlayerSquadPtr = IntPtr.Zero;
            _worldSquadIndexByPtr.Clear();
            _seenWorldSoldierPtrs.Clear();
            bool ranDetachedScanThisCall = false;

            try
            {
                var allSquads = Squad.AllSquads;
                if (allSquads != null && allSquads.Count > 0)
                {
                    bool radioNetEnabled = VisionConfig.EnableRadiomanIntelNet != null && VisionConfig.EnableRadiomanIntelNet.Value;

                    foreach (var kvp in allSquads)
                    {
                        Squad sq = kvp.Value;
                        if (sq == null || sq.Pointer == IntPtr.Zero)
                            continue;

                        var units = sq.units;
                        int uCount = units != null ? units.Count : 0;
                        Soldier leader = sq.Leader;
                        SoldierFastHandles leaderHandles = !ReferenceEquals(leader, null) ? GetOrCreateSoldierHandles(leader) : null;
                        bool leaderAlive = leaderHandles != null && IsAliveFast(leader) && IsUnityAlive(leaderHandles.Tr);

                        Soldier refSoldier = leaderAlive ? leader : null;
                        SoldierFastHandles refHandles = leaderAlive ? leaderHandles : null;
                        int unitStart = WorldSoldierCount;
                        int addedUnits = 0;
                        bool isPlayerInSq = sq.IsPlayerInSquad();
                        float bestRadiomanDistSq = float.MaxValue;
                        Vector3 leaderPos = leaderAlive ? GetCachedPosition(leaderHandles, frame) : VecZero;
                        byte activeVehMarkerKind = VehicleMarkerKindNone;

                        for (int i = 0; i < uCount; i++)
                        {
                            Soldier u = units[i];
                            if (ReferenceEquals(u, null) || !IsUnityAlive(u))
                                continue;

                            SoldierFastHandles uHandles = GetOrCreateSoldierHandles(u);
                            if (uHandles == null || !IsUnityAlive(uHandles.Tr))
                                continue;

                            if (!IsAliveFast(u))
                            {
                                // In Easy Red 2, incapacitated casualties waiting for a medic have IsAlive == false (life_total == 0)
                                // and IsInjured == true (!IsDead). Track them in WorldInjuredSoldiers while keeping WorldSoldiers strictly IsAlive!
                                if (IsInjuredFast(u) && !IsDeadFast(u) && _seenWorldSoldierPtrs.Add(uHandles.Ptr))
                                {
                                    if (WorldInjuredSoldierCount >= WorldInjuredSoldiers.Length)
                                        Array.Resize(ref WorldInjuredSoldiers, WorldInjuredSoldiers.Length * 2);

                                    bool injIsHuman = IsAnyHumanPlayerSoldier(uHandles);
                                    if (injIsHuman)
                                        isPlayerInSq = true;

                                    WorldInjuredSoldiers[WorldInjuredSoldierCount++] = new SoldierSnapshot
                                    {
                                        Ptr = uHandles.Ptr,
                                        Ref = u,
                                        Handles = uHandles,
                                        SquadPtr = sq.Pointer,
                                        Pos = GetCachedPosition(uHandles, frame),
                                        Faction = GetCachedFaction(uHandles, now),
                                        IsPlayer = injIsHuman,
                                        IsOnVehicle = IsOnVehicleFast(u),
                                        IsSquadLeader = u.IsSquadLeader(),
                                        IsRadioman = u.IsRadioman(),
                                        IsInjured = true
                                    };
                                }
                                continue;
                            }

                            if (ReferenceEquals(refSoldier, null))
                            {
                                refSoldier = u;
                                refHandles = uHandles;
                            }

                            Vector3 uPos = GetCachedPosition(uHandles, frame);
                            bool isHuman = IsAnyHumanPlayerSoldier(uHandles);
                            int ownerActorNr = 0;
                            if (isHuman)
                            {
                                isPlayerInSq = true;
                                SyncSoldier synForActor = GetCachedSoldierSyncher(uHandles);
                                ownerActorNr = synForActor != null ? synForActor.OwnerActorNr : 0;
                            }
                            bool isOnVeh = IsOnVehicleFast(u);
                            Vehicle uVeh = isOnVeh ? u.GetCurrentVehicle() : null;
                            VehicleFastHandles uVh = IsUnityAlive(uVeh) ? GetOrCreateVehicleHandles(uVeh) : null;
                            if (uVh != null && !uVeh.IsDisabled())
                            {
                                byte vKind = GetVehicleMarkerKind(uVeh, uVh);
                                if (vKind > activeVehMarkerKind)
                                    activeVehMarkerKind = vKind;
                            }
                            if (isHuman)
                            {
                                if (IsLocalPlayerSoldier(u))
                                {
                                    CachedLocalPlayerHandles = uHandles;
                                    CachedLocalPlayerSquadPtr = sq.Pointer;
                                }
                                float curYaw = uHandles.Tr.eulerAngles.y;
                                bool vehActive = isOnVeh && (!IsLocalPlayerSoldier(u) || !u.IsAI());
                                if (uHandles.LastHumanActiveTime <= 0f ||
                                    now < uHandles.LastHumanActiveTime ||
                                    VecDistSq(in uPos, in uHandles.LastHumanActivePos) > 0.75f * 0.75f ||
                                    Abs(Mathf.DeltaAngle(curYaw, uHandles.LastHumanActiveYaw)) > 10.0f ||
                                    IsInHandsAnimationFast(u, now) ||
                                    IsInBodyAnimationFast(u, now))
                                {
                                    uHandles.LastHumanActivePos = uPos;
                                    uHandles.LastHumanActiveYaw = curYaw;
                                    uHandles.LastHumanActiveTime = now;
                                }
                                if (vehActive && uVh != null)
                                {
                                    uVh.LastHumanOccupant = u;
                                    uVh.LastHumanInsideTime = now;
                                }
                            }
                            bool uSurr = IsTrueSurrenderedPrisoner(u, uHandles);
                            bool uIsRadioman = u.IsRadioman();
                            if (radioNetEnabled && uIsRadioman && !uSurr)
                            {
                                float radDistSq = leaderAlive ? VecDistSq(in uPos, in leaderPos) : 0f;
                                if (radDistSq < bestRadiomanDistSq)
                                    bestRadiomanDistSq = radDistSq;
                            }

                            if (WorldSoldierCount >= WorldSoldiers.Length)
                                Array.Resize(ref WorldSoldiers, WorldSoldiers.Length * 2);

                            RefreshSoldierRoleTagsIfNeeded(u, uHandles, now);
                            if (!isHuman && !uHandles.Vision.LearnedUniformRegistered)
                            {
                                VirtualClothing uUni = u.uniform_ref;
                                if (uUni != null && uUni.Pointer != IntPtr.Zero && !string.IsNullOrEmpty(uUni.item_id))
                                {
                                    uHandles.Vision.LearnedUniformRegistered = true;
                                    RecordBotUniformForSide(uUni.item_id, GetCachedFaction(uHandles, now));
                                }
                            }
                            _seenWorldSoldierPtrs.Add(uHandles.Ptr);
                            WorldSoldiers[WorldSoldierCount++] = new SoldierSnapshot
                            {
                                Ptr = uHandles.Ptr,
                                Ref = u,
                                Handles = uHandles,
                                SquadPtr = sq.Pointer,
                                Pos = uPos,
                                Faction = GetCachedFaction(uHandles, now),
                                IsPlayer = isHuman,
                                OwnerActorNr = ownerActorNr,
                                IsOnVehicle = isOnVeh,
                                IsExposedStaticGunner = isOnVeh && uVh != null && uVh.IsStaticEmplacement && !uVh.IsAir && !IsButtonedUpArmoredVehicleCrew(uHandles, uVh),
                                IsSquadLeader = leaderAlive && uHandles.Ptr == leaderHandles.Ptr,
                                IsRadioman = uIsRadioman,
                                HasSurrendered = uSurr,
                                IsSpotted = IsSpottedFast(u, now),
                                IsInjured = IsInjuredFast(u),
                                IsMedic = IsMedicFast(u),
                                IsAmmoCarrier = IsAmmoBoxCarrierFast(u),
                                CanBorrowAmmo = u.CanBorrowAmmo,
                                HasHeadgear = u.hasHeadgear,
                                IsMachineGunner = uHandles.Combat.CachedIsMachineGunner,
                                IsAntiTank = uHandles.Combat.CachedHasUsableAt,
                                IsSniper = uHandles.Combat.CachedIsSniper,
                                IsUsingBipod = !isOnVeh && UsingBipodFast(u)
                            };
                            addedUnits++;
                        }

                        if (ReferenceEquals(refSoldier, null) || refHandles == null)
                            continue;

                        float maxRadDistSq = isPlayerInSq ? (95f * 95f) : (60f * 60f);
                        bool hasAliveRadiomanNear = bestRadiomanDistSq <= maxRadDistSq;

                        Vector3 refPos = leaderAlive ? leaderPos : GetCachedPosition(refHandles, frame);
                        string faction = GetCachedFaction(refHandles, now);
                        bool leaderOnVeh = leaderAlive && IsOnVehicleFast(leader);
                        bool leaderOnGroundVeh = false;
                        bool leaderHasOnboardRadio = false;
                        if (leaderOnVeh)
                        {
                            VehicleFastHandles lvh = GetOrCreateVehicleHandles(leader.GetCurrentVehicle());
                            if (lvh != null && !lvh.IsParachute && !lvh.IsStaticEmplacement && (lvh.IsWheeledOrTank || lvh.IsAir))
                            {
                                leaderHasOnboardRadio = true;
                                if (!lvh.IsAir)
                                    leaderOnGroundVeh = true;
                            }
                        }

                        bool refOnPlane = false;
                        if (IsOnVehicleFast(refSoldier))
                        {
                            VehicleFastHandles rvh = GetOrCreateVehicleHandles(refSoldier.GetCurrentVehicle());
                            if (rvh != null && rvh.IsAir)
                                refOnPlane = true;
                        }

                        bool hasIntrinsicRadio = !radioNetEnabled ||
                                                 leaderHasOnboardRadio ||
                                                 hasAliveRadiomanNear;
                        if (!string.IsNullOrEmpty(faction) &&
                            (leaderHasOnboardRadio || hasAliveRadiomanNear))
                        {
                            int radSide = EmergentRuntimeBridge.ResolveSideIndex(faction);
                            SideHasLiveRadioAsset[radSide] = true;
                            SideEverObservedRadioAsset[radSide] = true;
                        }

                        bool spottedOrAware = sq.IsEnemyAwareOfThisSquad ||
                                              sq.isMarked ||
                                              sq.isHalfMarked ||
                                              sq.isMarkedPinPoint ||
                                              IsSpottedFast(refSoldier, now);

                        if (WorldSquadCount >= WorldSquads.Length)
                            Array.Resize(ref WorldSquads, WorldSquads.Length * 2);

                        int sqIdx = WorldSquadCount++;
                        _worldSquadIndexByPtr[sq.Pointer] = sqIdx;
                        WorldSquads[sqIdx] = new SquadSnapshot
                        {
                            Ptr = sq.Pointer,
                            Ref = sq,
                            Leader = leader,
                            RefSoldier = refSoldier,
                            RefPos = refPos,
                            Faction = faction,
                            UnitStartIndex = unitStart,
                            UnitCount = addedUnits,
                            LeaderIsAlive = leaderAlive,
                            IsVehicleCrew = IsTrueVehicleCrewSquad(sq),
                            IsPlayerInSquad = isPlayerInSq,
                            LeaderOnVehicle = leaderOnVeh,
                            LeaderOnGroundVehicle = leaderOnGroundVeh,
                            RefOnPlane = refOnPlane,
                            HasIntrinsicRadio = hasIntrinsicRadio,
                            HasRadioOrRelay = hasIntrinsicRadio,
                            IsSpottedOrAware = spottedOrAware,
                            ActiveVehicleMarkerKind = activeVehMarkerKind
                        };

                        if (refOnPlane && WorldAirSquadCount < WorldAirSquadIndices.Length)
                            WorldAirSquadIndices[WorldAirSquadCount++] = sqIdx;
                    }

                    // Pass 2: Pure C# L1-cache Radio Relay propagation (< 2 microseconds, zero IL2CPP boundary crossings)
                    if (radioNetEnabled && WorldSquadCount > 1)
                    {
                        for (int i = 0; i < WorldSquadCount; i++)
                        {
                            if (WorldSquads[i].HasRadioOrRelay || !WorldSquads[i].LeaderIsAlive || string.IsNullOrEmpty(WorldSquads[i].Faction))
                                continue;

                            string myFaction = WorldSquads[i].Faction;
                            float relayR = VeteranAndTacticsPatches.GetFactionCommandProfile(myFaction).RadioRelayRadius;
                            float relayRSq = relayR * relayR;
                            Vector3 myPos = WorldSquads[i].RefPos;

                            for (int j = 0; j < WorldSquadCount; j++)
                            {
                                if (i == j || !WorldSquads[j].LeaderIsAlive || !AreSameSideFactions(myFaction, WorldSquads[j].Faction))
                                    continue;

                                if (!WorldSquads[j].HasIntrinsicRadio && !WorldSquads[j].LeaderOnGroundVehicle)
                                    continue;

                                if (VecDistSq(in WorldSquads[j].RefPos, in myPos) <= relayRSq)
                                {
                                    WorldSquads[i].HasRadioOrRelay = true;
                                    break;
                                }
                            }
                        }
                    }
                    // Pass 3: Append any live soldiers detached from Squad.units (e.g. surrendered soldiers whose
                    // joinedSquad was cleared by vanilla Soldier.Surrender(), or lone players/pilots).
                    // Discover detached creatures every 1.05s and reuse cached handles on intermediate 0.35s snapshots
                    // to eliminate 130+ Creature.allCreatures[i] wrapper allocations per snapshot!
                    if (now >= _nextDetachedCreatureScanTime)
                    {
                        ranDetachedScanThisCall = true;
                        _nextDetachedCreatureScanTime = now + 1.05f;
                        _cachedDetachedSoldiers.Clear();
                        var allCreatures = Creature.allCreatures;
                        if (allCreatures != null)
                        {
                            int cCount = allCreatures.Count;
                            for (int cIdx = 0; cIdx < cCount; cIdx++)
                            {
                                Creature c = allCreatures[cIdx];
                                if (ReferenceEquals(c, null) || !IsUnityAlive(c) || _seenWorldSoldierPtrs.Contains(c.Pointer))
                                    continue;

                                if (TryGetSoldierHandlesFromCreature(c, out SoldierFastHandles dh) && IsUnityAlive(dh.Tr))
                                    _cachedDetachedSoldiers.Add(dh);
                            }
                        }
                    }

                    for (int dIdx = 0; dIdx < _cachedDetachedSoldiers.Count; dIdx++)
                    {
                        SoldierFastHandles dh = _cachedDetachedSoldiers[dIdx];
                        if (dh == null || ReferenceEquals(dh.Ref, null) || !IsUnityNativePtrAlive(dh.Ptr) || !IsUnityAlive(dh.Tr) || _seenWorldSoldierPtrs.Contains(dh.Ptr))
                            continue;

                        Soldier u = dh.Ref;
                        if (!IsAliveFast(u))
                        {
                            if (IsInjuredFast(u) && !IsDeadFast(u) && _seenWorldSoldierPtrs.Add(dh.Ptr))
                            {
                                if (WorldInjuredSoldierCount >= WorldInjuredSoldiers.Length)
                                    Array.Resize(ref WorldInjuredSoldiers, WorldInjuredSoldiers.Length * 2);

                                WorldInjuredSoldiers[WorldInjuredSoldierCount++] = new SoldierSnapshot
                                {
                                    Ptr = dh.Ptr,
                                    Ref = u,
                                    Handles = dh,
                                    SquadPtr = u.joinedSquad != null ? u.joinedSquad.Pointer : IntPtr.Zero,
                                    Pos = GetCachedPosition(dh, frame),
                                    Faction = GetCachedFaction(dh, now),
                                    IsPlayer = IsAnyHumanPlayerSoldier(dh),
                                    IsOnVehicle = IsOnVehicleFast(u),
                                    IsInjured = true
                                };
                            }
                            continue;
                        }

                        if (!_seenWorldSoldierPtrs.Add(dh.Ptr))
                            continue;

                        if (WorldSoldierCount >= WorldSoldiers.Length)
                            Array.Resize(ref WorldSoldiers, WorldSoldiers.Length * 2);

                        RefreshSoldierRoleTagsIfNeeded(u, dh, now);
                        if (!IsAnyHumanPlayerSoldier(dh) && !dh.Vision.LearnedUniformRegistered)
                        {
                            VirtualClothing dUni = u.uniform_ref;
                            if (dUni != null && dUni.Pointer != IntPtr.Zero && !string.IsNullOrEmpty(dUni.item_id))
                            {
                                dh.Vision.LearnedUniformRegistered = true;
                                RecordBotUniformForSide(dUni.item_id, GetCachedFaction(dh, now));
                            }
                        }
                        WorldSoldiers[WorldSoldierCount++] = new SoldierSnapshot
                        {
                            Ptr = dh.Ptr,
                            Ref = u,
                            Handles = dh,
                            SquadPtr = u.joinedSquad != null ? u.joinedSquad.Pointer : IntPtr.Zero,
                            Pos = GetCachedPosition(dh, frame),
                            Faction = GetCachedFaction(dh, now),
                            IsPlayer = IsAnyHumanPlayerSoldier(dh),
                            IsOnVehicle = u.IsOnVehicle(),
                            IsExposedStaticGunner = IsExposedStaticEmplacementGunner(dh, now),
                            IsSquadLeader = false,
                            HasSurrendered = IsTrueSurrenderedPrisoner(u, dh),
                            IsSpotted = u.IsSpotted,
                            IsInjured = u.IsInjured,
                            IsMedic = u.IsMedic(),
                            IsAmmoCarrier = u.IsAmmoBoxCarrier(),
                            CanBorrowAmmo = u.CanBorrowAmmo,
                            HasHeadgear = u.hasHeadgear,
                            IsMachineGunner = dh.Combat.CachedIsMachineGunner,
                            IsAntiTank = dh.Combat.CachedHasUsableAt,
                            IsSniper = dh.Combat.CachedIsSniper,
                            IsUsingBipod = !u.IsOnVehicle() && UsingBipodFast(u)
                        };
                    }
                }
            }
            catch
            {
            }

            if (prevSqCount > WorldSquadCount)
                Array.Clear(WorldSquads, WorldSquadCount, prevSqCount - WorldSquadCount);
            if (prevSolCount > WorldSoldierCount)
                Array.Clear(WorldSoldiers, WorldSoldierCount, prevSolCount - WorldSoldierCount);
            if (prevInjCount > WorldInjuredSoldierCount)
                Array.Clear(WorldInjuredSoldiers, WorldInjuredSoldierCount, prevInjCount - WorldInjuredSoldierCount);

            string singleHumanFac = null;
            bool multipleHumanSides = false;
            for (int i = 0; i < WorldSoldierCount; i++)
            {
                if (!WorldSoldiers[i].IsPlayer)
                    continue;
                string hf = WorldSoldiers[i].Faction;
                if (string.IsNullOrEmpty(hf))
                    continue;
                if (singleHumanFac == null)
                    singleHumanFac = hf;
                else if (!AreSameSideFactions(singleHumanFac, hf))
                {
                    multipleHumanSides = true;
                    break;
                }
            }
            if (!multipleHumanSides)
            {
                for (int i = 0; i < WorldInjuredSoldierCount; i++)
                {
                    if (!WorldInjuredSoldiers[i].IsPlayer)
                        continue;
                    string hf = WorldInjuredSoldiers[i].Faction;
                    if (string.IsNullOrEmpty(hf))
                        continue;
                    if (singleHumanFac == null)
                        singleHumanFac = hf;
                    else if (!AreSameSideFactions(singleHumanFac, hf))
                    {
                        multipleHumanSides = true;
                        break;
                    }
                }
            }
            HumanPlayerSingleFaction = multipleHumanSides ? null : singleHumanFac;
            HasSingleHumanPlayerSide = !multipleHumanSides && !string.IsNullOrEmpty(singleHumanFac);

            if (VisionConfig.EnableMod.Value &&
                ModCompat.IsEnabled(VisionConfig.EnableAdaptiveAiTickScaling, CompatYieldFlags.AdaptiveAiTickScaling))
            {
                EnqueueCloseProximityUrgentWakes(now, frame);
            }
            PruneAndRefreshCoverReservations(now);
            RefreshHumanDisguiseStates(now);
            if (!ranDetachedScanThisCall && !IsFrameSpike(0.028f))
                AuditWorldSoldiersForAnomalies(now);
            HitchProfiler.End(HitchBucket.WorldSnapshot, profSnapStart);
        }

        private static void EnqueueCloseProximityUrgentWakes(float now, int frame)
        {
            int count = WorldSoldierCount;
            if (count <= 1)
                return;

            int playerCount = 0;
            for (int i = 0; i < count && playerCount < _proxWakePlayerIndices.Length; i++)
            {
                ref SoldierSnapshot s = ref WorldSoldiers[i];
                if (s.IsPlayer && !s.IsOnVehicle && !s.HasSurrendered && !s.IsInjured && !string.IsNullOrEmpty(s.Faction))
                    _proxWakePlayerIndices[playerCount++] = i;
            }

            int start = _proxWakeScanCursor;
            if (start < 0 || start >= count)
                start = 0;
            _proxWakeScanCursor = (start + 17) % count;

            int playerWoken = 0;
            if (playerCount > 0)
            {
                for (int step = 0; step < count && playerWoken < 8; step++)
                {
                    int i = start + step;
                    if (i >= count)
                        i -= count;

                    ref SoldierSnapshot botSnap = ref WorldSoldiers[i];
                    if (botSnap.IsPlayer || botSnap.IsOnVehicle || botSnap.HasSurrendered || botSnap.IsInjured || string.IsNullOrEmpty(botSnap.Faction))
                        continue;

                    SoldierFastHandles botH = botSnap.Handles;
                    if (botH == null || ReferenceEquals(botH.Ai, null) || !IsUnityNativePtrAlive(botH.AiPtr) || !IsLocallyOwnedBot(botH))
                        continue;

                    if (botH.Vision.UnderFireWakeAt > 0f && botH.Vision.UnderFireWakeAt <= now + 0.25f)
                        continue;

                    if (!(now >= botH.Vision.LastProximityWakeTime + 0.75f || now < botH.Vision.LastProximityWakeTime))
                        continue;

                    bool hasVis = GetRawVisibleTargetPtr(botH.Ai) != IntPtr.Zero;
                    float curTargetDist = hasVis ? botH.Ai.distFromTarget : float.MaxValue;
                    bool hasFwd = false;
                    Vector3 botFwd = VecZero;

                    for (int pi = 0; pi < playerCount; pi++)
                    {
                        ref SoldierSnapshot pSnap = ref WorldSoldiers[_proxWakePlayerIndices[pi]];
                        if (!AreEnemyFactions(botSnap.Faction, pSnap.Faction))
                            continue;
                        if (Abs(pSnap.Pos.y - botSnap.Pos.y) > 6.5f)
                            continue;
                        float dx = pSnap.Pos.x - botSnap.Pos.x;
                        float dz = pSnap.Pos.z - botSnap.Pos.z;
                        float distSq = dx * dx + dz * dz;
                        if (distSq > 625.0f || !VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(hasVis, curTargetDist, distSq))
                            continue;

                        if (!hasFwd)
                        {
                            botFwd = GetCachedForward(botH, frame);
                            hasFwd = true;
                        }
                        SoldierPose pPose = !ReferenceEquals(pSnap.Ref, null) ? pSnap.Ref.m_pose : SoldierPose.Idle;
                        bool pSprint = !ReferenceEquals(pSnap.Ref, null) && pSnap.Ref.isSprinting;
                        if (VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(
                                botSnap.Pos.x, botSnap.Pos.y, botSnap.Pos.z,
                                botFwd.x, botFwd.z,
                                pSnap.Pos.x, pSnap.Pos.y, pSnap.Pos.z,
                                ToInfantryPose(pPose), pSprint))
                        {
                            EnqueueUrgentUnderFireWake(botH, now + 0.04f);
                            botH.Vision.LastProximityWakeTime = now;
                            playerWoken++;
                            if (hasVis)
                                TotalCqbTargetSwitchWakes++;
                            break;
                        }
                    }
                }
            }

            bool slowWakeFrame = IsFrameSpike(0.028f);
            int maxSampledBots = slowWakeFrame ? 24 : 48;
            int maxBotWoken = slowWakeFrame ? 4 : 8;
            int botWoken = 0;
            int sampledBots = 0;
            for (int step = 0; step < count && (sampledBots < maxSampledBots || botWoken < maxBotWoken); step++)
            {
                int i = start + step;
                if (i >= count)
                    i -= count;

                ref SoldierSnapshot botSnap = ref WorldSoldiers[i];
                if (botSnap.IsPlayer || botSnap.IsOnVehicle || botSnap.HasSurrendered || botSnap.IsInjured || string.IsNullOrEmpty(botSnap.Faction))
                    continue;

                SoldierFastHandles botH = botSnap.Handles;
                if (botH == null || ReferenceEquals(botH.Ai, null) || !IsUnityNativePtrAlive(botH.AiPtr) || !IsLocallyOwnedBot(botH))
                    continue;

                bool needSample = sampledBots < maxSampledBots;
                bool canWakeBot = botWoken < maxBotWoken &&
                                  !(botH.Vision.UnderFireWakeAt > 0f && botH.Vision.UnderFireWakeAt <= now + 0.25f) &&
                                  (now >= botH.Vision.LastProximityWakeTime + 1.10f || now < botH.Vision.LastProximityWakeTime);
                if (!needSample && !canWakeBot)
                    continue;

                if (needSample)
                    sampledBots++;

                bool hasVis = GetRawVisibleTargetPtr(botH.Ai) != IntPtr.Zero;
                float curTargetDist = hasVis ? botH.Ai.distFromTarget : float.MaxValue;
                bool hasFwd = false;
                Vector3 botFwd = VecZero;
                bool sampledClosePair = false;
                bool wokeBot = false;

                for (int j = 0; j < count; j++)
                {
                    if (i == j)
                        continue;

                    ref SoldierSnapshot eSnap = ref WorldSoldiers[j];
                    if (eSnap.IsPlayer || eSnap.IsOnVehicle || eSnap.HasSurrendered || eSnap.IsInjured || !AreEnemyFactions(botSnap.Faction, eSnap.Faction))
                        continue;
                    if (Abs(eSnap.Pos.y - botSnap.Pos.y) > 6.5f)
                        continue;
                    float dx = eSnap.Pos.x - botSnap.Pos.x;
                    float dz = eSnap.Pos.z - botSnap.Pos.z;
                    float distSq = dx * dx + dz * dz;
                    if (distSq > 625.0f)
                        continue;

                    bool wantSampleHere = needSample && !sampledClosePair && distSq <= 144.0f;
                    bool wantWakeHere = !wokeBot && canWakeBot && VisionAcousticsPolicy.ShouldWakeBotForCloseEnemy(hasVis, curTargetDist, distSq);
                    if (!wantSampleHere && !wantWakeHere)
                        continue;

                    if (!hasFwd)
                    {
                        botFwd = GetCachedForward(botH, frame);
                        hasFwd = true;
                    }
                    SoldierPose ePose = !ReferenceEquals(eSnap.Ref, null) ? eSnap.Ref.m_pose : SoldierPose.Idle;
                    bool eSprint = !ReferenceEquals(eSnap.Ref, null) && eSnap.Ref.isSprinting;
                    if (!VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(
                            botSnap.Pos.x, botSnap.Pos.y, botSnap.Pos.z,
                            botFwd.x, botFwd.z,
                            eSnap.Pos.x, eSnap.Pos.y, eSnap.Pos.z,
                            ToInfantryPose(ePose), eSprint))
                        continue;

                    if (wantSampleHere)
                    {
                        sampledClosePair = true;
                        TotalCqbClosePairs++;
                        if (!hasVis || curTargetDist > 16.0f)
                            TotalCqbNoTargetPairs++;
                    }

                    if (wantWakeHere)
                    {
                        wokeBot = true;
                        EnqueueUrgentUnderFireWake(botH, now + 0.04f);
                        botH.Vision.LastProximityWakeTime = now;
                        botWoken++;
                        if (hasVis)
                            TotalCqbTargetSwitchWakes++;
                    }

                    if ((!needSample || sampledClosePair) && (wokeBot || !canWakeBot))
                        break;
                }
            }
        }

        private static float _nextVehicleAnomalyScanTime;

        private static void AuditVehiclesForAnomalies(float now)
        {
            if (now < _nextVehicleAnomalyScanTime && (now + 5.0f) >= _nextVehicleAnomalyScanTime)
                return;

            _nextVehicleAnomalyScanTime = now + 2.0f;
            try
            {
                var allVehicles = Vehicle.allVehicles;
                if (allVehicles == null)
                    return;

                int vCount = allVehicles.Count;
                for (int i = 0; i < vCount; i++)
                {
                    Vehicle v = allVehicles[i];
                    if (ReferenceEquals(v, null) || v == null || v.Pointer == IntPtr.Zero ||
                        v.vehicleDisabled || v.IsDisabled() || v.peopleInside <= 0)
                    {
                        continue;
                    }

                    VehicleFastHandles vh = GetOrCreateVehicleHandles(v);
                    if (vh == null || !vh.IsWheeledOrTank || vh.IsStaticEmplacement ||
                        vh.Tr == null || !IsLocallyOwnedVehicle(v))
                    {
                        continue;
                    }

                    AIVehicle aiVeh = GetOrCacheAIVehicle(v, vh);
                    if (aiVeh == null || aiVeh.hasEnemy || aiVeh.wasBeingRepaired ||
                        aiVeh.stopToShoot || !aiVeh.destinationActive || aiVeh.DestinationReached)
                    {
                        vh.WatchdogStationarySince = 0f;
                        continue;
                    }

                    Soldier driverOrOccupant = null;
                    bool hasHuman = false;
                    var seats = v.seats;
                    if (seats != null)
                    {
                        int sc = seats.Length;
                        for (int sIdx = 0; sIdx < sc; sIdx++)
                        {
                            Seats seat = seats[sIdx];
                            if (seat == null)
                                continue;
                            Soldier occ = seat.unitSet;
                            if (occ == null || occ.Pointer == IntPtr.Zero || !occ.IsAlive)
                                continue;
                            if (IsAnyHumanPlayerSoldier(occ))
                            {
                                hasHuman = true;
                                break;
                            }
                            if (driverOrOccupant == null || IsDriverSeatIndex(v, sIdx))
                                driverOrOccupant = occ;
                        }
                    }

                    if (hasHuman || driverOrOccupant == null)
                    {
                        vh.WatchdogStationarySince = 0f;
                        continue;
                    }

                    Vector3 pos = vh.Tr.position;
                    Vector3 dest = aiVeh.setVehicleDestination;
                    if (dest.sqrMagnitude < 1.0f || (dest - pos).sqrMagnitude <= 30.0f * 30.0f)
                    {
                        vh.WatchdogStationarySince = 0f;
                        continue;
                    }

                    bool intentionalHold = vh.ObjectiveStandoffActive ||
                                           now < vh.ObjectiveStandoffHoldUntil ||
                                           (aiVeh.hasEnemy && vh.LastEngagedTargetSeenTime > 0f && (now - vh.LastEngagedTargetSeenTime) <= 6.0f) ||
                                           VehicleMotionArbiter.GetActivePriority(in vh.MotionLease, now) != VehicleMotionPriority.VanillaDrive;
                    if (intentionalHold)
                    {
                        vh.WatchdogAnchorPos = pos;
                        vh.WatchdogStationarySince = now;
                        continue;
                    }

                    if (vh.WatchdogStationarySince <= 0f ||
                        now < vh.WatchdogStationarySince ||
                        (pos - vh.WatchdogAnchorPos).sqrMagnitude > 1.5f * 1.5f)
                    {
                        vh.WatchdogAnchorPos = pos;
                        vh.WatchdogStationarySince = now;
                    }
                    else if (now - vh.WatchdogStationarySince > 25.0f && now >= vh.NextAnomalyAlertTime)
                    {
                        vh.NextAnomalyAlertTime = now + 20.0f;
                        AnomalyVehicleStuckCount++;
                        float remDist = Vector3.Distance(pos, dest);
                        float stuckDur = now - vh.WatchdogStationarySince;
                        BotActionTrace.RecordEvent(driverOrOccupant, BotTraceEventKind.AnomalyAlert, "vehicle_stuck_25s", remDist, stuckDur);
                        LogDebug("VehWatchdog", $"{v.name} stuck {stuckDur:F0}s ({remDist:F0}m from MoveDestination).", 6.0f);
                    }
                }
            }
            catch (Exception ex)
            {
                ReportPatchException("Watchdog.Veh", ex);
            }
        }

        private static void AuditWorldSoldiersForAnomalies(float now)
        {
            if (now < _nextAnomalyWatchdogScanTime && (now + 5.0f) >= _nextAnomalyWatchdogScanTime)
                return;

            _nextAnomalyWatchdogScanTime = now + 1.05f;
            bool traceEnabled = BotActionTrace.IsEnabled;
            AuditVehiclesForAnomalies(now);

            for (int i = 0; i < WorldSoldierCount; i++)
            {
                ref SoldierSnapshot ws = ref WorldSoldiers[i];
                Soldier u = ws.Ref;
                SoldierFastHandles h = ws.Handles;
                if (ReferenceEquals(u, null) || u == null || u.Pointer == IntPtr.Zero || h == null)
                    continue;

                if (now < h.NextAnomalyAlertTime && (now + 60.0f) < h.NextAnomalyAlertTime)
                    h.NextAnomalyAlertTime = 0f;

                // Detector 4: Infantry/non-crew soldier carrying vehicle or aircrew role (+ self-heal)
                if (h.Veterancy.Record.Initialized &&
                    h.Veterancy.Record.RoleCategory >= 8 &&
                    (now - h.Veterancy.Record.SpawnTime) > 2.5f)
                {
                    bool crewMismatch = IsCoreInfantrySpecialist(u) ||
                        (!ws.IsOnVehicle && !IsSoldierInVehicleOrTransition(u) && u.joinedSquad != null && !IsTrueVehicleCrewSquad(u.joinedSquad));
                    if (crewMismatch &&
                        VeteranAndTacticsPatches.ForceHealCrewRoleAnomaly(u, h, now, out byte oldCat, out byte newCat))
                    {
                        AnomalyCrewRoleCount++;
                        if (now >= h.NextAnomalyAlertTime)
                        {
                            h.NextAnomalyAlertTime = now + 10.0f;
                            BotActionTrace.RecordEvent(u, BotTraceEventKind.AnomalyAlert, "crew_role_mismatch", oldCat, newCat);
                        }
                        if (now >= _nextCrewRoleAnomalyLogTime || now + 5.0f < _nextCrewRoleAnomalyLogTime)
                        {
                            _nextCrewRoleAnomalyLogTime = now + 5.0f;
                            string clsLbl = GetSoldierClassLabel(u);
                            string sqCode = (u.joinedSquad != null && !string.IsNullOrEmpty(u.joinedSquad.squadCode)) ? u.joinedSquad.squadCode : "none";
                            EnqueueAsyncLog(true, $"[Watchdog:CrewRole] Healed crew role mismatch on '{h.CachedFullName}' (cls='{clsLbl}', sqCode='{sqCode}', roleCat {oldCat}->{newCat}, total={AnomalyCrewRoleCount}).");
                        }
                    }
                }

                if (ws.HasSurrendered)
                {
                    h.WatchdogStationarySince = 0f;
                    if (h.SurrenderedSinceTime <= 0f || now < h.SurrenderedSinceTime)
                        h.SurrenderedSinceTime = now;

                    // Detector 1: Surrender pose mismatch (+ self-healing pose restoration)
                    if (now - h.SurrenderedSinceTime > 1.5f && !IsSoldierInVehicleOrTransition(u))
                    {
                        Animator anim = u.m_Animator;
                        if (anim != null && (!anim.GetBool("Surrended") || anim.GetLayerWeight(1) < 0.5f))
                        {
                            if (now >= h.NextAnomalyAlertTime)
                            {
                                h.NextAnomalyAlertTime = now + 8.0f;
                                AnomalySurrenderCount++;
                                BotActionTrace.RecordEvent(u, BotTraceEventKind.AnomalyAlert, "surrender_pose_mismatch", now - h.SurrenderedSinceTime);
                            }
                            VeteranAndTacticsPatches.EnsureSurrenderedPrisonerAnimatorAndPose(u);
                        }
                    }

                    // Detector 2: Surrendered prisoner ignored by unengaged nearby friendly foot bots
                    if (h.Goap.FootStuck.SurrenderedFromTrap)
                    {
                        h.UnliberatedWithNearbyAllySince = 0f;
                        continue;
                    }

                    float nearestAllyDistSq = 18.0f * 18.0f;
                    bool hasNearbyUnengagedAlly = false;
                    for (int j = 0; j < WorldSoldierCount; j++)
                    {
                        if (j == i)
                            continue;

                        ref SoldierSnapshot ally = ref WorldSoldiers[j];
                        if (ally.IsPlayer || ally.IsOnVehicle || ally.HasSurrendered || ally.IsInjured ||
                            ReferenceEquals(ally.Ref, null) || !AreSameSideFactions(ws.Faction, ally.Faction))
                        {
                            continue;
                        }

                        float dx = ally.Pos.x - ws.Pos.x;
                        float dz = ally.Pos.z - ws.Pos.z;
                        float horizSq = dx * dx + dz * dz;
                        if (horizSq > 18.0f * 18.0f)
                            continue;

                        float horizDist = Sqrt(horizSq);
                        if (Abs(ally.Pos.y - ws.Pos.y) > 2.6f + horizDist * 0.55f)
                            continue;

                        SoldierAI allyAi = ally.Handles != null && !ReferenceEquals(ally.Handles.Ai, null) ? ally.Handles.Ai : ally.Ref.aiController;
                        if (GetSuppressionFast(ally.Ref) < 18.0f && (ReferenceEquals(allyAi, null) || !HasEnemyAndCanFireAtHimFast(allyAi)))
                        {
                            float dSq = horizSq + (ally.Pos.y - ws.Pos.y) * (ally.Pos.y - ws.Pos.y);
                            if (dSq < nearestAllyDistSq)
                                nearestAllyDistSq = dSq;
                            hasNearbyUnengagedAlly = true;
                        }
                    }

                    if (hasNearbyUnengagedAlly)
                    {
                        if (h.UnliberatedWithNearbyAllySince <= 0f || now < h.UnliberatedWithNearbyAllySince)
                            h.UnliberatedWithNearbyAllySince = now;
                        else if (now - h.UnliberatedWithNearbyAllySince > 12.0f && now >= h.NextAnomalyAlertTime)
                        {
                            h.NextAnomalyAlertTime = now + 10.0f;
                            AnomalyPrisonerCount++;
                            BotActionTrace.RecordEvent(
                                u,
                                BotTraceEventKind.AnomalyAlert,
                                "prisoner_ignored_by_allies",
                                Mathf.Sqrt(nearestAllyDistSq),
                                now - h.UnliberatedWithNearbyAllySince);
                        }
                    }
                    else
                    {
                        h.UnliberatedWithNearbyAllySince = 0f;
                    }
                }
                else
                {
                    h.SurrenderedSinceTime = 0f;
                    h.UnliberatedWithNearbyAllySince = 0f;

                    // Orphaned-carry safety release for any locally owned foot bot still holding a casualty.
                    if (!ws.IsPlayer && !ws.IsOnVehicle && IsCarryingBodyFast(u) && IsLocallyOwnedBot(u))
                    {
                        if (h.WatchdogStationarySince <= 0f ||
                            now < h.WatchdogStationarySince ||
                            (ws.Pos - h.WatchdogAnchorPos).sqrMagnitude > 0.35f * 0.35f)
                        {
                            h.WatchdogAnchorPos = ws.Pos;
                            h.WatchdogStationarySince = now;
                        }

                        bool dragExpired = h.Goap.CasualtyDrag.DragEndTime > 0f && now >= h.Goap.CasualtyDrag.DragEndTime + 3.0f;
                        bool carryStalled = h.WatchdogStationarySince > 0f && (now - h.WatchdogStationarySince) > 12.0f;
                        if (dragExpired || carryStalled)
                        {
                            u.CarryBodySynched(null);
                            h.Goap.CasualtyDrag = new VeteranAndTacticsPatches.CasualtyDragState { NextScanTime = now + 8.0f };
                            ClearBotMoveOverride(h, BotMoveOverrideKind.CasualtyDrag);
                            h.WatchdogStationarySince = now;
                        }
                    }

                    // Detector 3: Idle-in-open zombie bot while actual endpoint is > 20m away
                    bool eligibleZombieAudit = !ws.IsPlayer &&
                                               !ws.IsOnVehicle &&
                                               !ws.IsInjured &&
                                               !ws.IsSquadLeader &&
                                               IsLocallyOwnedBot(u) &&
                                               (u.Params == null || u.Params.canMove);
                    if (eligibleZombieAudit &&
                        TryGetSquadSnapshot(ws.SquadPtr, out SquadSnapshot wdSqSnap) &&
                        wdSqSnap.IsPlayerInSquad)
                    {
                        eligibleZombieAudit = false;
                    }

                    if (eligibleZombieAudit)
                    {
                        if (h.WatchdogStationarySince <= 0f ||
                            now < h.WatchdogStationarySince ||
                            (ws.Pos - h.WatchdogAnchorPos).sqrMagnitude > 0.35f * 0.35f ||
                            IsOnCoverFast(h) ||
                            UsingBipodFast(u) ||
                            IsSoldierInVehicleOrTransition(u) ||
                            u.isBleeding ||
                            u.isInHandsAnimation ||
                            u.isInBodyAnimation)
                        {
                            h.WatchdogAnchorPos = ws.Pos;
                            h.WatchdogStationarySince = now;
                        }
                        else if (now - h.WatchdogStationarySince > 15.0f &&
                                 now >= h.NextAnomalyAlertTime)
                        {
                            SoldierAI ai = h.Ai != null ? h.Ai : u.aiController;
                            if (ai != null)
                            {
                                if (ai.HasEnemyAndCanFireAtHim || ai.IsMoving())
                                {
                                    h.WatchdogStationarySince = now;
                                    h.Stance.ZombieRecoveries = 0;
                                }
                                else
                                {
                                    Vector3 effDest = VeteranAndTacticsPatches.GetCachedMoveEndpoint(h, ai, u, out _);
                                    float destDistSq = (effDest - ws.Pos).sqrMagnitude;
                                    if (destDistSq > 20.0f * 20.0f)
                                    {
                                        h.NextAnomalyAlertTime = now + 15.0f;
                                        AnomalyZombieCount++;
                                        if (traceEnabled)
                                        {
                                            string whyDetail = $"idle_in_open_zombie:p={(ai.HasPath ? 1 : 0)},r={(ai.HasPathRequest ? 1 : 0)},lk={(ai.PathCalculationLocked ? 1 : 0)},td={(u.HasDestinationAssigned ? 1 : 0)}";
                                            BotActionTrace.RecordEvent(
                                                u,
                                                BotTraceEventKind.AnomalyAlert,
                                                whyDetail,
                                                Mathf.Sqrt(destDistSq),
                                                now - h.WatchdogStationarySince);
                                        }

                                        if (IsLocallyOwnedBot(u) &&
                                            !u.IsOnVehicle() &&
                                            !u.isBleeding &&
                                            !u.isInHandsAnimation &&
                                            !u.isInBodyAnimation)
                                        {
                                            ZombieRecoveryAction action = CombatAndSupportPolicy.EvaluateZombieStallRecovery(
                                                ai.HasPath,
                                                ai.HasPathRequest,
                                                ai.PathCalculationLocked,
                                                h.Stance.ZombieRecoveries,
                                                u.HasDestinationAssigned,
                                                now - h.WatchdogStationarySince);

                                            switch (action)
                                            {
                                                case ZombieRecoveryAction.RepathCurrentDest:
                                                    ai.moveDirectlyToward_end = 0f;
                                                    if (effDest.sqrMagnitude > 1f)
                                                    {
                                                        h.Stance.ZombieRecoveries++;
                                                        ai.MoveDestination = effDest;
                                                        ai.UpdatePath();
                                                    }
                                                    break;

                                                case ZombieRecoveryAction.ForceStopAndClearStalePath:
                                                    ai.moveDirectlyToward_end = 0f;
                                                    try { ai.Stop(true); } catch { }
                                                    if (effDest.sqrMagnitude > 1f)
                                                    {
                                                        h.Stance.ZombieRecoveries++;
                                                        ai.MoveDestination = effDest;
                                                        ai.UpdatePath();
                                                    }
                                                    break;

                                                case ZombieRecoveryAction.ClearTargetAndRepathTask:
                                                    ai.moveDirectlyToward_end = 0f;
                                                    try { ai.Stop(true); } catch { }
                                                    u.targetDestination = null;
                                                    InvalidateTargetDestinationCache(u);
                                                    h.Stance.ZombieRecoveries = 0;
                                                    if (u.joinedSquad != null && u.joinedSquad.currentTask != null)
                                                    {
                                                        ai.MoveDestination = u.joinedSquad.currentTask.GetTaskDestination();
                                                        ai.UpdatePath();
                                                    }
                                                    break;
                                            }

                                            if (!u.IsOnCover() && u.m_pose == SoldierPose.Idle && u.GetSuppressionValue() >= 45f)
                                            {
                                                ai.actualPose = (u.GetSuppressionValue() >= 65f && !HasLowCeilingOverhead(ws.Pos, 5.5f))
                                                    ? SoldierPose.Prone
                                                    : SoldierPose.Crouch;
                                            }
                                        }
                                    }
                                    else
                                    {
                                        h.WatchdogStationarySince = now;
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        h.WatchdogStationarySince = 0f;
                    }
                }
            }

            AuditCoverStackingPairs(now);
            try { VeteranAndTacticsPatches.RefreshFriendlyArtilleryZones(now); }
            catch (Exception ex) { ReportPatchException("Watchdog.ArtyRefresh", ex); }
            VeteranAndTacticsPatches.AuditFriendlyArtilleryZonesForWatchdog(now);
        }

        private static readonly int[] _coverAuditSoldierIndices = new int[256];
        private static readonly IntPtr[] _coverAuditCombatCoverPtrs = new IntPtr[256];

        private static void AuditCoverStackingPairs(float now)
        {
            int covCount = 0;
            int wCount = WorldSoldierCount;
            if (wCount > 1)
            {
                if (!_nativeFieldOffsetsResolved)
                    EnsureNativeFieldOffsetsResolved();

                for (int i = 0; i < wCount && covCount < _coverAuditSoldierIndices.Length; i++)
                {
                    ref SoldierSnapshot ws = ref WorldSoldiers[i];
                    if (ws.IsPlayer || ws.IsOnVehicle || ws.HasSurrendered || ws.IsInjured ||
                        ReferenceEquals(ws.Ref, null) || !ws.Ref.IsOnCover())
                    {
                        continue;
                    }

                    IntPtr rawDestPtr = GetRawTargetDestinationPtr(ws.Ref);
                    IntPtr staticCovPtr = (rawDestPtr != IntPtr.Zero && IsNativePtrAssignableTo(rawDestPtr, _classCombatCover))
                        ? rawDestPtr
                        : IntPtr.Zero;
                    _coverAuditSoldierIndices[covCount] = i;
                    _coverAuditCombatCoverPtrs[covCount] = staticCovPtr;
                    covCount++;
                }
            }

            int sameNodePairs = 0;
            int closePairs = 0;
            float firstDist = 0f;
            bool firstIsStatic = false;
            float hardSq = CoverAndStancePolicy.CoverHardOverlapRadius * CoverAndStancePolicy.CoverHardOverlapRadius;

            for (int a = 0; a < covCount; a++)
            {
                int idxA = _coverAuditSoldierIndices[a];
                IntPtr covA = _coverAuditCombatCoverPtrs[a];
                ref SoldierSnapshot wa = ref WorldSoldiers[idxA];

                for (int b = a + 1; b < covCount; b++)
                {
                    int idxB = _coverAuditSoldierIndices[b];
                    ref SoldierSnapshot wb = ref WorldSoldiers[idxB];
                    IntPtr covB = _coverAuditCombatCoverPtrs[b];

                    bool sameNode = covA != IntPtr.Zero && covA == covB;
                    float dx = wa.Pos.x - wb.Pos.x;
                    float dz = wa.Pos.z - wb.Pos.z;
                    bool close = false;
                    float dSq = 0f;
                    if (Abs(dx) < CoverAndStancePolicy.CoverHardOverlapRadius &&
                        Abs(dz) < CoverAndStancePolicy.CoverHardOverlapRadius &&
                        Abs(wa.Pos.y - wb.Pos.y) <= CoverAndStancePolicy.CoverReservationVerticalTolerance)
                    {
                        dSq = dx * dx + dz * dz;
                        close = dSq < hardSq;
                    }

                    if (!sameNode && !close)
                        continue;

                    if (!AreSameSideFactions(wa.Faction, wb.Faction))
                        continue;

                    if (sameNode)
                        sameNodePairs++;
                    if (close)
                        closePairs++;

                    if (sameNodePairs + closePairs == 1)
                    {
                        firstDist = dSq > 0f ? Sqrt(dSq) : Sqrt(VecHorizDistSq(in wa.Pos, in wb.Pos));
                        firstIsStatic = sameNode || covA != IntPtr.Zero || covB != IntPtr.Zero;
                    }
                }
            }

            CoverStackAuditTicks++;
            if (sameNodePairs > CoverStackSameNodePeak)
                CoverStackSameNodePeak = sameNodePairs;
            if (closePairs > CoverStackClosePairsPeak)
                CoverStackClosePairsPeak = closePairs;
            if (closePairs > 0)
                CoverStackCloseSamples++;

            if ((sameNodePairs > 0 || closePairs > 0) && VisionConfig.DebugLogging.Value)
            {
                LogDebug("CoverStack", $"sameNode={sameNodePairs} closePairs={closePairs} dist={firstDist:F2}m static={(firstIsStatic ? 1 : 0)}", 15.0f);
            }
        }

        private static bool ContainsHeavyDemoKeyword(string itemId)
        {
            if (string.IsNullOrEmpty(itemId))
                return false;

            return itemId.IndexOf("satchel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("geballte", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("hafthohl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("panzerwurf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("gammon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("hawkins", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("tnt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("dynamite", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("demolition", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemId.IndexOf("bangalore", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool TryGetThrowablePrefabInfo(VirtualItem vi, out ThrowablePrefabInfo info)
        {
            if (ReferenceEquals(vi, null) || vi == null || vi.Pointer == IntPtr.Zero)
            {
                info = default;
                return false;
            }

            string itemId = vi.item_id ?? string.Empty;
            if (!string.IsNullOrEmpty(itemId) && _throwablePrefabCache.TryGetValue(itemId, out info))
                return info.IsValid || info.IsPressureMine || info.IsSatchelOrHeavyDemo;

            ItemObject prefab = null;
            try { prefab = vi.GetItemPrefab(); } catch { }
            return TryGetThrowablePrefabInfo(itemId, prefab, out info);
        }

        public static bool TryGetThrowablePrefabInfo(string itemId, ItemObject explicitPrefab, out ThrowablePrefabInfo info)
        {
            if (!string.IsNullOrEmpty(itemId) && _throwablePrefabCache.TryGetValue(itemId, out info))
                return info.IsValid || info.IsPressureMine || info.IsSatchelOrHeavyDemo;

            info = default;
            try
            {
                ItemObject prefab = explicitPrefab;
                if ((ReferenceEquals(prefab, null) || prefab == null) && !string.IsNullOrEmpty(itemId))
                    prefab = ItemsDatabase.GetItemObject(itemId);

                ItemGrenade ig = !ReferenceEquals(prefab, null) && prefab != null ? prefab.TryCast<ItemGrenade>() : null;
                if (ig != null)
                {
                    info.IsValid = true;
                    info.Fuse = ig.fuseType;
                    info.Type = ig.grenadeType;
                    info.MaxPenetration = ig.explosionMaxPenetration;
                    info.ExplosionRadius = ig.explosionRadius;
                    info.ExplosionDamage = ig.explosionDamage;
                    info.IsAtMine = info.Fuse == FuseType.VehiclePressionFuse;
                    info.IsApMine = info.Fuse == FuseType.InfantryPressionFuse;
                    info.IsPressureMine = info.IsAtMine || info.IsApMine;
                    info.IsSatchelOrHeavyDemo = !info.IsPressureMine &&
                                                (info.MaxPenetration >= 22.0f ||
                                                 (info.ExplosionRadius >= 6.0f && info.MaxPenetration >= 16.0f) ||
                                                 ContainsHeavyDemoKeyword(itemId));
                }
                else if (ContainsHeavyDemoKeyword(itemId))
                {
                    info.IsSatchelOrHeavyDemo = true;
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(itemId))
            {
                if (_throwablePrefabCache.Count > 256)
                    _throwablePrefabCache.Clear();
                _throwablePrefabCache[itemId] = info;
            }

            return info.IsValid || info.IsPressureMine || info.IsSatchelOrHeavyDemo;
        }

        public static float GetActiveExplosionRadiusMultiplier()
        {
            try
            {
                MatchDifficultySettings diff = MatchData.Difficulty;
                if (diff == null)
                    return 1.0f;

                ProtectedFloat pf = diff.explosionRadiusMultiplier;
                float decoded = BitConverter.Int32BitsToSingle(pf.hiddenValue ^ pf.cryptoKey);
                if (!float.IsNaN(decoded) && !float.IsInfinity(decoded) && Mathf.Approximately(decoded, pf.fakeValue))
                    return Mathf.Clamp(decoded, 0.50f, 2.50f);

                if (!float.IsNaN(pf.fakeValue) && !float.IsInfinity(pf.fakeValue))
                    return Mathf.Clamp(pf.fakeValue, 0.50f, 2.50f);
            }
            catch { }
            return 1.0f;
        }

        private static readonly Dictionary<string, (bool HasVehicles, float ExpireTime)> _enemyGroundVehiclesCache =
            new Dictionary<string, (bool HasVehicles, float ExpireTime)>(16, StringComparer.Ordinal);

        public static bool AnyEnemyGroundVehiclesPresent(string myFaction)
        {
            if (string.IsNullOrEmpty(myFaction))
                return false;

            string facKey = InternFaction(myFaction);
            float now = Time.time;
            if (_enemyGroundVehiclesCache.TryGetValue(facKey, out var cached) && now < cached.ExpireTime && cached.ExpireTime - now <= 10.0f)
                return cached.HasVehicles;

            bool found = false;
            try
            {
                var allVeh = Vehicle.allVehicles;
                if (allVeh != null)
                {
                    int vCount = allVeh.Count;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vehicle v = allVeh[i];
                        if (v == null || v.Pointer == IntPtr.Zero || v.IsDisabled() || v.IsCoverDestroyed() || v.IsAirVehicle())
                            continue;
                        if (v.TryCast<MovableVehicle>() == null || v.TryCast<VehicleParachute>() != null)
                            continue;
                        if (!v.CanReceiveDamage || v.peopleInside <= 0 || (v.IsLocked() && v.TryCast<AutoTransportVehicle>() == null))
                            continue;

                        string vf = v.GetVehicleFaction();
                        if (!IsNeutralFaction(vf) && AreEnemyFactions(facKey, vf))
                        {
                            found = true;
                            break;
                        }
                    }
                }
            }
            catch { }

            if (_enemyGroundVehiclesCache.Count > 32)
                _enemyGroundVehiclesCache.Clear();
            _enemyGroundVehiclesCache[facKey] = (found, now + 2.5f);
            return found;
        }

        public static bool IsPressureMineItem(VirtualItem vi, out bool isAtMine)
        {
            if (TryGetThrowablePrefabInfo(vi, out ThrowablePrefabInfo info) && info.IsPressureMine)
            {
                isAtMine = info.IsAtMine;
                return true;
            }

            isAtMine = false;
            return false;
        }

        public static bool IsSatchelOrHeavyDemoItem(VirtualItem vi)
        {
            return TryGetThrowablePrefabInfo(vi, out ThrowablePrefabInfo info) && info.IsSatchelOrHeavyDemo;
        }

        public static bool IsWhitePhosphorusItem(VirtualItem vi)
        {
            return TryGetThrowablePrefabInfo(vi, out ThrowablePrefabInfo info) &&
                   info.IsValid &&
                   info.Type == GrenadeType.phosporusGrenade;
        }

        public static bool IsNonLethalSmokeItem(VirtualItem vi)
        {
            if (ReferenceEquals(vi, null) || vi == null || vi.Pointer == IntPtr.Zero)
                return false;
            if (vi.TryCast<VirtualSmokeGrenade>() == null)
                return false;
            if (TryGetThrowablePrefabInfo(vi, out ThrowablePrefabInfo info) && info.IsValid)
            {
                if (info.Type == GrenadeType.phosporusGrenade ||
                    info.Type == GrenadeType.ATGrenade ||
                    info.Type == GrenadeType.infantryGrenate ||
                    info.ExplosionDamage > 1.0f)
                {
                    return false;
                }
            }
            return true;
        }

        public static VirtualItem FindNonLethalSmokeInInventory(InventoryManager inv)
        {
            var invInner = inv != null ? inv.inventory : null;
            var items = invInner != null ? invInner.items : null;
            if (items == null)
                return null;

            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                VirtualItem vi = items[i];
                if (IsNonLethalSmokeItem(vi))
                    return vi;
            }
            return null;
        }

        /// <summary>
        /// Safely searches a soldier's inventory for a THROWABLE AT grenade or standard frag grenade
        /// while strictly excluding AT/AP pressure mines (<see cref="FuseType.VehiclePressionFuse"/> /
        /// <see cref="FuseType.InfantryPressionFuse"/>), smoke grenades, and non-lethal consumables.
        /// </summary>
        public static VirtualItem FindThrowableGrenadeInInventory(Soldier s, bool findAtGrenade, bool findFragGrenade)
        {
            if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return null;

            SoldierFastHandles sh = GetOrCreateSoldierHandles(s);
            InventoryManager invMgr = sh != null ? GetCachedInventory(sh) : s.inventory;
            if (invMgr == null || invMgr.inventory == null)
                return null;

            var items = invMgr.inventory.items;
            if (items == null)
                return null;

            int count = items.Count;
            VirtualItem fallbackAt = null;
            for (int i = 0; i < count; i++)
            {
                VirtualItem vi = items[i];
                if (ReferenceEquals(vi, null) || vi == null || vi.Pointer == IntPtr.Zero)
                    continue;

                if (vi.TryCast<VirtualSmokeGrenade>() != null)
                    continue;

                bool isAt = vi.TryCast<VirtualATGrenade>() != null;
                bool isGren = isAt || vi.TryCast<VirtualGrenade>() != null;
                if (!isGren)
                    continue;

                if (IsPressureMineItem(vi, out _))
                    continue;

                if (isAt)
                {
                    if (findAtGrenade)
                        return vi;
                    continue;
                }

                if (findFragGrenade)
                    return vi;
                if (findAtGrenade && fallbackAt == null &&
                    TryGetThrowablePrefabInfo(vi, out ThrowablePrefabInfo info) &&
                    (info.Type == GrenadeType.ATGrenade ||
                     info.Type == GrenadeType.phosporusGrenade ||
                     info.MaxPenetration >= 16.0f ||
                     info.IsSatchelOrHeavyDemo))
                {
                    fallbackAt = vi;
                }
            }

            return fallbackAt;
        }

        public static void RegisterPlacedMine(Vector3 worldPos, ItemGrenade grenadeObj, bool isAtMine)
        {
            float now = Time.time;
            IntPtr ptr = (!ReferenceEquals(grenadeObj, null) && grenadeObj != null) ? grenadeObj.Pointer : IntPtr.Zero;

            for (int i = 0; i < ActiveLandMineCount; i++)
            {
                ref ActiveLandMine m = ref ActiveLandMines[i];
                if ((ptr != IntPtr.Zero && m.Ptr == ptr) || (m.Pos - worldPos).sqrMagnitude <= 0.64f)
                {
                    m.Ptr = ptr;
                    m.Ref = grenadeObj;
                    m.Pos = worldPos;
                    m.IsAtMine = isAtMine;
                    m.ExpireTime = now + 240.0f;
                    return;
                }
            }

            if (TryEnsureArrayCapacity(ref ActiveLandMines, ActiveLandMineCount + 1, 512))
            {
                ActiveLandMines[ActiveLandMineCount++] = new ActiveLandMine
                {
                    Ptr = ptr,
                    Ref = grenadeObj,
                    Pos = worldPos,
                    IsAtMine = isAtMine,
                    ExpireTime = now + 240.0f
                };
            }
        }

        public static void RefreshActiveLandMinesIfDue()
        {
            float now = FastTime;
            bool runTrackedRefresh = now >= _nextActiveMineScanTime || now < _nextActiveMineScanTime - 2.0f;
            bool runSpawnedChunk = now >= _nextActiveMineChunkTime || now < _nextActiveMineChunkTime - 2.5f;
            if (!runTrackedRefresh && !runSpawnedChunk)
                return;

            if (runTrackedRefresh)
            {
                _nextActiveMineScanTime = now + 0.50f;
                int prevCount = ActiveLandMineCount;
                int writeIdx = 0;

                // Keep recently registered or still-live tracked mines up front, culling detonated/expired entries
                for (int i = 0; i < prevCount; i++)
                {
                    ActiveLandMine m = ActiveLandMines[i];
                    if (now > m.ExpireTime)
                        continue;

                    if (!ReferenceEquals(m.Ref, null))
                    {
                        if (!IsUnityAlive(m.Ref) || m.Ref.exploded)
                            continue;

                        Transform mineTr = m.Ref.transform;
                        if (IsUnityAlive(mineTr))
                            m.Pos = FastGetPosition(mineTr);
                    }

                    ActiveLandMines[writeIdx++] = m;
                }
                if (prevCount > writeIdx)
                    Array.Clear(ActiveLandMines, writeIdx, prevCount - writeIdx);
                ActiveLandMineCount = writeIdx;
            }

            if (!runSpawnedChunk)
                return;

            try
            {
                var spawned = ItemObject.spawnedItems;
                if (spawned == null)
                {
                    _activeMineScanCursor = 0;
                    _nextActiveMineChunkTime = now + 1.0f;
                    return;
                }

                if (_nonMineSpawnedItemPtrs.Count > 4096)
                    _nonMineSpawnedItemPtrs.Clear();

                int count = spawned.Count;
                if (count <= 0)
                {
                    _activeMineScanCursor = 0;
                    _nextActiveMineChunkTime = now + 1.0f;
                    return;
                }

                if (_activeMineScanCursor < 0 || _activeMineScanCursor >= count)
                    _activeMineScanCursor = 0;

                const int MaxItemsPerChunk = 64;
                int start = _activeMineScanCursor;
                int end = Math.Min(count, start + MaxItemsPerChunk);
                for (int i = start; i < end; i++)
                {
                    ItemObject io = spawned[i];
                    if (!IsUnityAlive(io))
                        continue;

                    IntPtr ptr = io.Pointer;
                    if (_nonMineSpawnedItemPtrs.Contains(ptr))
                        continue;

                    ItemGrenade ig = io.TryCast<ItemGrenade>();
                    if (!IsUnityAlive(ig) ||
                        (ig.fuseType != FuseType.VehiclePressionFuse && ig.fuseType != FuseType.InfantryPressionFuse))
                    {
                        _nonMineSpawnedItemPtrs.Add(ptr);
                        continue;
                    }

                    if (!ig.activated || ig.exploded)
                        continue;
                    Transform igTr = ig.transform;
                    if (!IsUnityAlive(igTr))
                        continue;

                    RegisterPlacedMine(FastGetPosition(igTr), ig, ig.fuseType == FuseType.VehiclePressionFuse);
                }

                if (end >= count)
                {
                    _activeMineScanCursor = 0;
                    _nextActiveMineChunkTime = now + 1.0f;
                }
                else
                {
                    _activeMineScanCursor = end;
                    _nextActiveMineChunkTime = now + 0.12f;
                }
            }
            catch
            {
                _activeMineScanCursor = 0;
                _nextActiveMineChunkTime = now + 1.0f;
            }
        }

        public static bool TryGetNearbyKnownMine(Vector3 pos, float maxRadius, bool vehiclesOnly, out Vector3 minePos)
        {
            minePos = Vector3.zero;
            if (ActiveLandMineCount <= 0)
                return false;

            float bestSq = maxRadius * maxRadius;
            bool found = false;
            for (int i = 0; i < ActiveLandMineCount; i++)
            {
                ref ActiveLandMine m = ref ActiveLandMines[i];
                if (vehiclesOnly && !m.IsAtMine)
                    continue;

                float dSq = (m.Pos - pos).sqrMagnitude;
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    minePos = m.Pos;
                    found = true;
                }
            }

            return found;
        }

        public static void ClearSpatialCaches()
        {
            _cachedSolidEnvMask = 0;
            _cachedMovementObstacleMask = 0;
            _cachedSmokeOcclusionMask = 0;
            _turretVehicleCache.Clear();
            _turretByAiPtr.Clear();
            _turretAiByPtr.Clear();
            _turretTraitsCache.Clear();
            _ceilingCache.Clear();
            _bridgeCellCache.Clear();
            _terrainColliderCache.Clear();
            _vehicleColliderCache.Clear();
            _vehicleColliderCacheById.Clear();
            ClearDisguiseCaches();
            if (_sharedOctreeCoverResults != null)
                _sharedOctreeCoverResults.Clear();
            CachedLocalPlayerHandles = null;
            CachedLocalPlayerSquadPtr = IntPtr.Zero;
            ClearAliveCreaturesCache();
            _sameSideFactionCache.Clear();
            _enemyFactionCache.Clear();
            _enemySpawnDirCache.Clear();
            _soldierHandlesByPtr.Clear();
            _soldierHandlesByAiPtr.Clear();
            _squadDiagIds.Clear();
            _confirmedVehicleCrewSquads.Clear();
            _confirmedPlaneCrewSquads.Clear();
            _confirmedInfantrySquads.Clear();
            _confirmedCrewUnitCountByPtr.Clear();
            _pruneCrewCountScratch.Clear();
            _formattedFactionDisplayCache.Clear();
            _nextSoldierDiagId = 0;
            _nextSquadDiagId = 0;
            _vehicleHandlesByPtr.Clear();
            _vehicleHandlesByAiVehPtr.Clear();
            _vehicleHandlesByAiPlanePtr.Clear();
            _nonSoldierCreaturePtrs.Clear();
            _nonUnitSpottablePtrs.Clear();
            _il2cppStringCache.Clear();
            _nextSysUiSettingsRefreshUnscaledTime = 0f;
            _nextCrewRoleAnomalyLogTime = 0f;
            _extraSeqTickCredit = 0f;
            _cachedDetachedSoldiers.Clear();
            _nextDetachedCreatureScanTime = 0f;
            SideHasLiveRadioAsset[0] = false;
            SideHasLiveRadioAsset[1] = false;
            SideEverObservedRadioAsset[0] = false;
            SideEverObservedRadioAsset[1] = false;
            _cachedTheaterSnapshot = default;
            ActiveMissionOverrides = MissionAiOverrides.Default;
            _worldSquadIndexByPtr.Clear();
            if (WorldSquadCount > 0)
                Array.Clear(WorldSquads, 0, WorldSquadCount);
            if (WorldSoldierCount > 0)
                Array.Clear(WorldSoldiers, 0, WorldSoldierCount);
            if (WorldInjuredSoldierCount > 0)
                Array.Clear(WorldInjuredSoldiers, 0, WorldInjuredSoldierCount);
            if (ActivePlayerAimLaneCount > 0)
                Array.Clear(ActivePlayerAimLanes, 0, ActivePlayerAimLaneCount);
            ActivePlayerAimLaneCount = 0;
            _nextPlayerAimLaneRefreshTime = 0f;
            if (ActiveVehicleDangerCorridorCount > 0)
                Array.Clear(ActiveVehicleDangerCorridors, 0, ActiveVehicleDangerCorridorCount);
            ActiveVehicleDangerCorridorCount = 0;
            if (ActiveAudibleGroundVehicleCount > 0)
                Array.Clear(ActiveAudibleGroundVehicles, 0, ActiveAudibleGroundVehicleCount);
            ActiveAudibleGroundVehicleCount = 0;
            _nextVehicleDangerCorridorRefreshTime = 0f;
            _cachedMainCamera = null;
            _nextMainCameraLookupTime = 0f;
            _throwablePrefabCache.Clear();
            _nonMineSpawnedItemPtrs.Clear();
            if (ActiveLandMineCount > 0)
                Array.Clear(ActiveLandMines, 0, ActiveLandMineCount);
            ActiveLandMineCount = 0;
            _nextActiveMineScanTime = 0f;
            _activeMineScanCursor = 0;
            _nextActiveMineChunkTime = 0f;
            WorldSquadCount = 0;
            WorldSoldierCount = 0;
            WorldInjuredSoldierCount = 0;
            WorldAirSquadCount = 0;
            SideHasLiveRadioAsset[0] = false;
            SideHasLiveRadioAsset[1] = false;
            HumanPlayerSingleFaction = null;
            HasSingleHumanPlayerSide = false;
            _lastWorldSnapshotTime = -999f;
            ResetCoopRpcNetworkState();
            _nextLocalPlayerRadioHintTime = 0f;
            _richTextEnabledObjectiveGuiPtr = IntPtr.Zero;
            _nextRadioBannerAudioTime = 0f;
            _nextNonUrgentBannerTime = 0f;
            TotalAdaptiveAiExtraTicks = 0;
            TotalUrgentCqbWakes = 0;
            TotalCqbTargetSwitchWakes = 0;
            TotalCqbClosePairs = 0;
            TotalCqbNoTargetPairs = 0;
            _proxWakeScanCursor = 0;
            TotalPingGovernorSkippedCycles = 0;
            TotalHitchesOver28ms = 0;
            _currentWindowMaxFrameMs = 0f;
            _previousWindowMaxFrameMs = 0f;
            try { GC.Collect(1, GCCollectionMode.Optimized, blocking: false); } catch { }
            RestoreForegroundFpsIfCapped();
            _nextFrameWindowRolloverTime = 0f;
            ClearUrgentUnderFireWakeQueue();
            _nextWatchObjectiveSnapshotTime = 0f;
            _watchObjectiveSnapshotCount = 0;
            _nextVehicleAnomalyScanTime = 0f;
            CoverAndStancePolicy.CoverReservations.Clear();
            CoverAndStancePolicy.ActiveCoverQuerySoldierPtr = IntPtr.Zero;
            CoverAndStancePolicy.SmokeThrows.Clear();
            VeteranAndTacticsPatches.ClearActiveLiveGrenades();
            _sharedPruneBuffer.Clear();
            _debugLogCooldowns.Clear();
            _playerModdedCache.Clear();
            _cachedRemotePlayerPositions.Clear();
            _nextTargetedPlayerChatTime.Clear();
            _reusableNotifiedActors.Clear();
            _reusableFallbackObjectives.Clear();
            _seenWorldSoldierPtrs.Clear();
            _enemyGroundVehiclesCache.Clear();
            _reusableWatchObjectivesList.Clear();
            _learnedUniformSideMask.Clear();
            ResetMatchTelemetryAndExceptions();
        }

        public static void PruneSpatialCachesIfOversized()
        {
            if (_turretVehicleCache.Count > 256)
                _turretVehicleCache.Clear();
            if (_turretByAiPtr.Count > 256)
                _turretByAiPtr.Clear();
            if (_turretAiByPtr.Count > 256)
                _turretAiByPtr.Clear();
            if (_turretTraitsCache.Count > 256)
                _turretTraitsCache.Clear();
            if (_ceilingCache.Count > 4096)
                _ceilingCache.Clear();
            if (_bridgeCellCache.Count > 4096)
                _bridgeCellCache.Clear();
            if (_nonMineSpawnedItemPtrs.Count > 4096)
                _nonMineSpawnedItemPtrs.Clear();
            if (_throwablePrefabCache.Count > 256)
                _throwablePrefabCache.Clear();
        }


        // =====================================================================
        // Shared Tactical, Locomotion & Weapon Inspection Helpers (DRY)
        // =====================================================================
        private struct WatchObjectiveSnapshotEntry
        {
            public Vector3 Pos;
            public bool InvaderHeld;
            public bool DefenderHeld;
            public float Contest01;
        }

        private static readonly List<MissionObjective> _reusableWatchObjectivesList = new List<MissionObjective>(16);
        private static WatchObjectiveSnapshotEntry[] _watchObjectiveSnapshot = new WatchObjectiveSnapshotEntry[16];
        private static int _watchObjectiveSnapshotCount;
        private static float _nextWatchObjectiveSnapshotTime;
        private static string _watchObjectiveInvaderFaction;

        public static bool TryGetNearestEnemyOrContestedObjectiveDirection(
            string observerFaction,
            Vector3 observerPos,
            out Vector3 objDir)
        {
            objDir = Vector3.zero;
            if (string.IsNullOrEmpty(observerFaction))
                return false;

            float now = Time.time;
            if (now >= _nextWatchObjectiveSnapshotTime || _nextWatchObjectiveSnapshotTime - now > 10.0f)
            {
                _nextWatchObjectiveSnapshotTime = now + 1.25f;
                _watchObjectiveSnapshotCount = 0;
                _watchObjectiveInvaderFaction = null;
                try
                {
                    BattleManager bm = BattleManager.instance;
                    if (bm != null && bm.Pointer != IntPtr.Zero && !BattleManager.isBattleEnded)
                    {
                        BattleData bd = BattleManager.GetCurrentBattleData();
                        string invFac = bd != null ? bd.GetInvadersFaction() : null;
                        string defFac = bd != null ? bd.GetDefendersFaction() : null;
                        _watchObjectiveInvaderFaction = invFac;
                        BattlePhase phase = TryGetCurrentBattlePhase(bm);
                        CollectActiveMissionObjectives(phase, _reusableWatchObjectivesList);
                        TryEnsureArrayCapacity(ref _watchObjectiveSnapshot, Math.Min(_reusableWatchObjectivesList.Count, 64), 64);
                        int count = Mathf.Min(_reusableWatchObjectivesList.Count, _watchObjectiveSnapshot.Length);
                        int outIdx = 0;
                        for (int i = 0; i < count; i++)
                        {
                            MissionObjective mo = _reusableWatchObjectivesList[i];
                            if (mo == null) continue;
                            bool invHeld = !string.IsNullOrEmpty(invFac) &&
                                           ClassifyMissionObjectiveForFaction(mo, invFac, bd, out bool ih, out _, out float ip) && ih;
                            bool defHeld = !string.IsNullOrEmpty(defFac) &&
                                           ClassifyMissionObjectiveForFaction(mo, defFac, bd, out bool dh, out _, out float dp) && dh;
                            float contest = 0f;
                            if (!string.IsNullOrEmpty(invFac) && ClassifyMissionObjectiveForFaction(mo, invFac, bd, out _, out _, out float c1))
                                contest = Mathf.Max(contest, c1);
                            if (!string.IsNullOrEmpty(defFac) && ClassifyMissionObjectiveForFaction(mo, defFac, bd, out _, out _, out float c2))
                                contest = Mathf.Max(contest, c2);

                            _watchObjectiveSnapshot[outIdx++] = new WatchObjectiveSnapshotEntry
                            {
                                Pos = mo.GetTaskPosition(),
                                InvaderHeld = invHeld,
                                DefenderHeld = defHeld,
                                Contest01 = contest
                            };
                        }
                        _watchObjectiveSnapshotCount = outIdx;
                        _reusableWatchObjectivesList.Clear();
                    }
                }
                catch
                {
                    _watchObjectiveSnapshotCount = 0;
                    _reusableWatchObjectivesList.Clear();
                }
            }

            if (_watchObjectiveSnapshotCount <= 0)
                return false;

            bool observerIsInvader = !string.IsNullOrEmpty(_watchObjectiveInvaderFaction) &&
                                     AreSameSideFactions(observerFaction, _watchObjectiveInvaderFaction);
            float bestWeightedSq = float.MaxValue;
            Vector3 bestDelta = Vector3.zero;

            for (int i = 0; i < _watchObjectiveSnapshotCount; i++)
            {
                ref WatchObjectiveSnapshotEntry e = ref _watchObjectiveSnapshot[i];
                bool heldByMe = observerIsInvader ? e.InvaderHeld : e.DefenderHeld;
                if (heldByMe && e.Contest01 < 0.08f)
                    continue;

                Vector3 delta = e.Pos - observerPos;
                delta.y = 0f;
                float dSq = delta.sqrMagnitude;
                if (dSq < 18.0f * 18.0f)
                    continue;

                float weight = e.Contest01 >= 0.08f ? 0.55f : 1.0f;
                if (dSq * weight < bestWeightedSq)
                {
                    bestWeightedSq = dSq * weight;
                    bestDelta = delta;
                }
            }

            if (bestDelta.sqrMagnitude > 0.25f)
            {
                objDir = bestDelta.normalized;
                return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ResetBotPathLockout(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null) || ai.Pointer == IntPtr.Zero)
                return;

            ai.mustTeleport = false;
            ai.pathCreationFails = 0;
            ai.UnlockPathCalculation();
        }

        public static bool IsCombatCoverIntact(CombatCover cc)
        {
            return !ReferenceEquals(cc, null) && cc != null && cc.Pointer != IntPtr.Zero && !cc.destroyed && cc.isActiveAndEnabled;
        }

        public static bool AssignBotCoverOrDestination(
            SoldierAI ai,
            Soldier soldier,
            AiDestination dest,
            bool requestImmediatePath = true)
        {
            if (ReferenceEquals(soldier, null) || soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            bool wantsNonNullDest = !ReferenceEquals(dest, null) && dest != null && dest.Pointer != IntPtr.Zero;
            if (IsSoldierHoldingOperativeStaticEmplacement(soldier, out Vehicle boundStatic) &&
                (!wantsNonNullDest || dest.Pointer != boundStatic.Pointer))
            {
                return false;
            }

            soldier.CoverPosition(dest);
            InvalidateTargetDestinationCache(soldier);
            if (TryGetSoldierHandles(soldier.Pointer, out SoldierFastHandles assignH))
                assignH.Stance.NoCoverDestIsSheltered = false;

            // Native Soldier.CoverPosition nulls targetDestination if the CombatCover was already
            // occupied by another unit; abort pathing instead of sending this bot onto an occupied spot.
            if (wantsNonNullDest && GetRawTargetDestinationPtr(soldier) == IntPtr.Zero)
            {
                CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(soldier.Pointer);
                CoverReservationsBlockedCount++;
                return false;
            }

            if (ReferenceEquals(ai, null) || ai == null || ai.Pointer == IntPtr.Zero)
                return true;

            if (ai.moveDirectlyToward_end > Time.time)
                ai.moveDirectlyToward_end = 0f;

            ResetBotPathLockout(ai);

            if (wantsNonNullDest)
            {
                Vector3 coverPos = dest.GetCoverPosition();
                if (coverPos.sqrMagnitude > 0.01f)
                    ai.MoveDestination = coverPos;

                if (requestImmediatePath)
                    ai.UpdatePath();
            }

            return true;
        }

        public static bool SetBotMoveDestinationAndRefreshPath(SoldierAI ai, Vector3 dest, float minDeltaSq = 0.49f)
        {
            if (ReferenceEquals(ai, null) || ai == null)
                return false;

            if ((ai.MoveDestination - dest).sqrMagnitude <= minDeltaSq &&
                !ai.mustTeleport &&
                !ai.PathCalculationLocked)
            {
                return false;
            }

            if (ai.moveDirectlyToward_end > Time.time)
                ai.moveDirectlyToward_end = 0f;

            ResetBotPathLockout(ai);
            ai.MoveDestination = dest;
            ai.UpdatePath();
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 HorizontalDirectionOrFallback(Vector3 from, Vector3 to, Vector3 fallback)
        {
            Vector3 delta = to - from;
            delta.y = 0f;
            return delta.sqrMagnitude > 0.001f ? delta.normalized : fallback;
        }

        public static bool HasUsableSmallArmsAmmo(Soldier soldier)
        {
            if (ReferenceEquals(soldier, null) || soldier == null)
                return false;

            GenericGun held = soldier.GetHeldGun();
            if (held != null && !held.IsAtWeapon() && (held.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(held)))
                return true;

            GenericGun g1 = soldier.GetHeldGun(1);
            if (g1 != null && !g1.IsAtWeapon() && (g1.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g1)))
                return true;

            GenericGun g2 = soldier.GetHeldGun(2);
            if (g2 != null && !g2.IsAtWeapon() && (g2.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g2)))
                return true;

            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsHeldGunEmptyOrReloading(Soldier soldier, GenericGun heldGun)
        {
            if (ReferenceEquals(soldier, null) || soldier == null)
                return false;

            return soldier.IsReloading ||
                   soldier.MustReload() ||
                   (heldGun != null && heldGun.GetCurrentAmmoCount() <= 0);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsMedicSoldierOrPersonality(Soldier soldier, VeteranAndTacticsPatches.SoldierPersonality pers)
        {
            if (!ReferenceEquals(soldier, null) && soldier != null && soldier.IsMedic())
                return true;

            return pers == VeteranAndTacticsPatches.SoldierPersonality.Medic_Heroic ||
                   pers == VeteranAndTacticsPatches.SoldierPersonality.Medic_Combat ||
                   pers == VeteranAndTacticsPatches.SoldierPersonality.Medic_Triage;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAtSoldierPersonality(VeteranAndTacticsPatches.SoldierPersonality pers)
        {
            return pers == VeteranAndTacticsPatches.SoldierPersonality.AT_TankHunter ||
                   pers == VeteranAndTacticsPatches.SoldierPersonality.AT_Ambusher ||
                   pers == VeteranAndTacticsPatches.SoldierPersonality.AT_Demolitionist;
        }

        // =====================================================================
        // Cover Reservation & Spatial Anti-Stacking Core (Pure C#, Zero Alloc)
        // =====================================================================
        private static readonly Func<string, string, bool> _areSameSideFactionsFn = AreSameSideFactions;

        // =====================================================================
        // Cover Reservation Unity / IL2CPP Integration Helpers
        // =====================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static IntPtr BeginCoverQueryForSoldier(IntPtr soldierPtr)
        {
            IntPtr prev = CoverAndStancePolicy.ActiveCoverQuerySoldierPtr;
            CoverAndStancePolicy.ActiveCoverQuerySoldierPtr = soldierPtr;
            return prev;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void EndCoverQueryForSoldier(IntPtr prevSoldierPtr)
        {
            CoverAndStancePolicy.ActiveCoverQuerySoldierPtr = prevSoldierPtr;
        }

        internal static void EvaluateCoverSpotCrowding(
            IntPtr coverPtr,
            Vector3 pos,
            string faction,
            IntPtr excludeSoldierPtr,
            float now,
            bool checkLiveSoldiers,
            out bool exactCoverReserved,
            out bool hardOverlap,
            out float nearestFriendlyDistSq,
            float preferredRadius = CoverAndStancePolicy.CoverPreferredSpacingRadius)
        {
            CoverAndStancePolicy.CoverReservations.EvaluateSpot(
                coverPtr,
                pos.x,
                pos.y,
                pos.z,
                faction,
                excludeSoldierPtr,
                now,
                _areSameSideFactionsFn,
                out exactCoverReserved,
                out hardOverlap,
                out nearestFriendlyDistSq,
                preferredRadius);

            if (!checkLiveSoldiers || string.IsNullOrEmpty(faction) || WorldSoldierCount <= 0)
                return;

            float prefR = preferredRadius > CoverAndStancePolicy.CoverHardOverlapRadius
                ? preferredRadius
                : CoverAndStancePolicy.CoverPreferredSpacingRadius;
            float prefSq = prefR * prefR;
            float hardSq = CoverAndStancePolicy.CoverHardOverlapRadius * CoverAndStancePolicy.CoverHardOverlapRadius;
            float humanSq = CoverAndStancePolicy.CoverHumanPlayerSpacingRadius * CoverAndStancePolicy.CoverHumanPlayerSpacingRadius;

            for (int w = 0; w < WorldSoldierCount; w++)
            {
                ref SoldierSnapshot ws = ref WorldSoldiers[w];
                if (ws.Ptr == excludeSoldierPtr || ws.IsOnVehicle || ws.HasSurrendered)
                    continue;

                float dx = pos.x - ws.Pos.x;
                if (Abs(dx) >= prefR)
                    continue;
                float dz = pos.z - ws.Pos.z;
                if (Abs(dz) >= prefR)
                    continue;
                if (Abs(pos.y - ws.Pos.y) > CoverAndStancePolicy.CoverReservationVerticalTolerance)
                    continue;

                float dSq = dx * dx + dz * dz;
                if (dSq >= prefSq)
                    continue;

                if (!AreSameSideFactions(faction, ws.Faction))
                    continue;

                if (dSq < nearestFriendlyDistSq)
                    nearestFriendlyDistSq = dSq;

                if (ws.IsPlayer)
                {
                    if (dSq < humanSq)
                        hardOverlap = true;
                }
                else if (dSq < hardSq && (ws.Handles == null || !ws.Handles.CachedIsMoveTimeResult))
                {
                    hardOverlap = true;
                }
            }
        }

        internal static bool IsCoverPositionBlockedForIsAvailable(
            IntPtr coverPtr,
            Vector3 pos,
            string faction,
            IntPtr excludeSoldierPtr,
            float now)
        {
            if (CoverAndStancePolicy.CoverReservations.IsPositionBlocked(
                    coverPtr, pos.x, pos.y, pos.z, faction, excludeSoldierPtr, now, _areSameSideFactionsFn, CoverAndStancePolicy.CoverHardOverlapRadius))
            {
                return true;
            }

            if (string.IsNullOrEmpty(faction) || WorldSoldierCount <= 0)
                return false;

            float humanR = CoverAndStancePolicy.CoverHumanPlayerSpacingRadius;
            float humanSq = humanR * humanR;
            for (int w = 0; w < WorldSoldierCount; w++)
            {
                ref SoldierSnapshot ws = ref WorldSoldiers[w];
                if (!ws.IsPlayer || ws.Ptr == excludeSoldierPtr || ws.IsOnVehicle || ws.HasSurrendered)
                    continue;

                float dx = pos.x - ws.Pos.x;
                if (Abs(dx) >= humanR)
                    continue;
                float dz = pos.z - ws.Pos.z;
                if (Abs(dz) >= humanR)
                    continue;
                if (Abs(pos.y - ws.Pos.y) > CoverAndStancePolicy.CoverReservationVerticalTolerance)
                    continue;
                if (dx * dx + dz * dz >= humanSq)
                    continue;

                if (AreSameSideFactions(faction, ws.Faction))
                    return true;
            }

            return false;
        }

        internal static void SyncCoverReservationForSoldier(Soldier soldier)
        {
            if (ReferenceEquals(soldier, null) || soldier.Pointer == IntPtr.Zero)
                return;

            IntPtr sPtr = soldier.Pointer;
            InvalidateTargetDestinationCache(soldier);

            if (!IsUnityNativePtrAlive(sPtr) || !IsAliveFast(soldier) || IsOnVehicleFast(soldier))
            {
                CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(sPtr);
                return;
            }

            IntPtr rawDestPtr = GetRawTargetDestinationPtr(soldier);
            if (rawDestPtr == IntPtr.Zero)
            {
                CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(sPtr);
                return;
            }

            SoldierFastHandles h = GetOrCreateSoldierHandles(soldier);
            if (h == null)
            {
                CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(sPtr);
                return;
            }

            CachedDestKind kind = ResolveTargetDestination(h);
            float now = FastTime;
            if (kind == CachedDestKind.CombatCover && !ReferenceEquals(h.CachedCover, null) && IsCombatCoverIntact(h.CachedCover))
            {
                Vector3 cPos = h.CachedCover.GetCoverPosition();
                CoverAndStancePolicy.CoverReservations.Register(
                    sPtr, rawDestPtr, cPos.x, cPos.y, cPos.z, GetCachedFaction(h, now), isStaticCover: true, now);
            }
            else if (kind == CachedDestKind.DestinationWithoutCover && !ReferenceEquals(h.CachedNoCoverDest, null))
            {
                Vector3 cPos = h.CachedNoCoverDest.GetCoverPosition();
                CoverAndStancePolicy.CoverReservations.Register(
                    sPtr, IntPtr.Zero, cPos.x, cPos.y, cPos.z, GetCachedFaction(h, now), isStaticCover: false, now);
            }
            else
            {
                CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(sPtr);
            }
        }

        private static void PruneAndRefreshCoverReservations(float now)
        {
            if (CoverAndStancePolicy.CoverReservations.Count <= 0)
                return;

            int frame = FastFrameCount;
            for (int i = CoverAndStancePolicy.CoverReservations.Count - 1; i >= 0; i--)
            {
                CoverReservationEntry e = CoverAndStancePolicy.CoverReservations.GetEntry(i);
                if (now >= e.ExpireTime || !_seenWorldSoldierPtrs.Contains(e.SoldierPtr))
                {
                    CoverAndStancePolicy.CoverReservations.ReleaseAt(i);
                    continue;
                }

                if (!TryGetSoldierHandles(e.SoldierPtr, out SoldierFastHandles oh) ||
                    ReferenceEquals(oh.Ref, null) ||
                    !IsUnityNativePtrAlive(oh.Ptr) ||
                    !IsAliveFast(oh.Ref) ||
                    IsOnVehicleFast(oh.Ref) ||
                    IsTrueSurrenderedPrisoner(oh.Ref, oh))
                {
                    CoverAndStancePolicy.CoverReservations.ReleaseAt(i);
                    continue;
                }

                IntPtr curDest = GetRawTargetDestinationPtr(oh.Ref);
                if (e.IsStaticCover)
                {
                    if (curDest != e.CoverPtr)
                    {
                        CoverAndStancePolicy.CoverReservations.ReleaseAt(i);
                        continue;
                    }
                    CoverAndStancePolicy.CoverReservations.RefreshExpireTimeAt(i, now + CoverAndStancePolicy.StaticCoverReservationTtl);
                }
                else
                {
                    if (curDest != IntPtr.Zero && ResolveTargetDestination(oh) == CachedDestKind.CombatCover)
                    {
                        CoverAndStancePolicy.CoverReservations.ReleaseAt(i);
                        continue;
                    }

                    if (curDest == IntPtr.Zero)
                    {
                        Vector3 pos = GetCachedPosition(oh, frame);
                        float dx = pos.x - e.PosX;
                        float dz = pos.z - e.PosZ;
                        if (dx * dx + dz * dz > 2.5f * 2.5f)
                        {
                            CoverAndStancePolicy.CoverReservations.ReleaseAt(i);
                            continue;
                        }
                    }
                }
            }
        }
    }
}
