using System;

namespace EasyRed2HumanAI.Logic
{
    public enum SquadCrewClassification : byte
    {
        PendingUndetermined = 0,
        Infantry = 1,
        GroundVehicleCrew = 2,
        AirCrew = 3
    }

    /// <summary>
    /// Pure, engine-free decision policies for vehicle driver identification, crew seat priority,
    /// squad crew classification, and transport passenger-to-crew reshuffling.
    /// </summary>
    public static class VehicleCrewSeatPolicy
    {
        private static readonly string[] AirCrewTokens =
        {
            "pilot_crew",
            "pilotcrew",
            "air_crew",
            "aircrew",
            "airplane_crew",
            "airplanecrew",
            "plane_crew",
            "planecrew",
            "bomber_crew",
            "bombercrew",
            "luftw_crew"
        };

        private static readonly string[] GroundCrewTokens =
        {
            "tank_crew",
            "tankcrew",
            "spg_crew",
            "spgcrew",
            "armor_crew",
            "armorcrew",
            "armour_crew",
            "armourcrew",
            "vehicle_crew",
            "vehiclecrew"
        };

        private static readonly string[] UnambiguousFootInfantryClasses =
        {
            "medic",
            "radioman",
            "marksman",
            "sniper",
            "anti-tank",
            "rifleman",
            "submachine gunner",
            "machine gunner",
            "ammo carrier",
            "flamethrower",
            "grenadier",
            "sapper",
            "engineer",
            "paratrooper",
            "assault"
        };

        private static readonly string[] CrewClassDisqualifiers =
        {
            "tank", "crew", "pilot", "driver", "loader", "commander",
            "turret", "hull", "bow", "tail", "waist", "ball", "coax"
        };

        /// <summary>
        /// Determines whether a soldier with a vehicle/aircrew personality tag represents a genuine role mismatch
        /// given their class label and squad metadata (vanilla assigns <c>"Squad Leader"</c> to tank commanders
        /// and flight leaders, so that label requires <c>squadCode</c> or <c>isTrueVehicleCrewSquad</c> context).
        /// </summary>
        public static bool IsCrewPersonalityClassMismatch(
            bool isCrewPersonalityRole,
            string classLabel,
            string squadCode,
            bool hasCrewSquadFlag,
            bool isTrueVehicleCrewSquad)
        {
            if (!isCrewPersonalityRole)
                return false;

            int codeHint = ClassifySquadCodeCrewHint(squadCode);
            if (codeHint < 0)
                return true;

            string lower = string.IsNullOrWhiteSpace(classLabel) ? string.Empty : classLabel.Trim().ToLowerInvariant();
            if (lower == "squad leader")
            {
                if (codeHint > 0)
                    return false;
                if (hasCrewSquadFlag && isTrueVehicleCrewSquad)
                    return false;
                return true;
            }

            for (int i = 0; i < CrewClassDisqualifiers.Length; i++)
            {
                if (lower.IndexOf(CrewClassDisqualifiers[i], StringComparison.Ordinal) >= 0)
                    return false;
            }

            for (int i = 0; i < UnambiguousFootInfantryClasses.Length; i++)
            {
                if (string.Equals(lower, UnambiguousFootInfantryClasses[i], StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private static readonly string[] InfantrySquadCodeTokens =
        {
            "fireteam",
            "infantry",
            "marine",
            "ranger",
            "paratroop",
            "airborne",
            "smg_",
            "assault",
            "sniper",
            "pioneer",
            "engineer",
            "enineer",
            "grenadier",
            "flamethrower",
            "mechanized",
            "partisan",
            "reservist",
            "conscript",
            "mountain",
            "elite",
            "recon",
            "cav_",
            "border_",
            "ss_",
            "snlf_",
            "volksgrenadier",
            "luftw_",
            "maneuver",
            "military_police",
            "labor_",
            "training_",
            "civilian",
            "at_section",
            "at_grupa",
            "at_gruppe",
            "at_raj",
            "mg_",
            "mgcrew",
            "mortar_crew",
            "mortarcrew",
            "artillery_crew",
            "artillerycrew",
            "mkr_at",
            "mkr_mg",
            "mkr_recon",
            "mkr_elite",
            "mkr_pioneer",
            "mkr_engineer",
            "mkr_airborne",
            "mkr_light",
            "mkr_mortar",
            "mkr_artillery",
            "mkr_aa_arty"
        };

        /// <summary>
        /// Classifies a <c>Squad.squadCode</c> into a crew hint: <c>+2</c> aircrew, <c>+1</c> ground combat crew,
        /// <c>-1</c> explicit infantry/foot/mechanized/emplacement/mortar, or <c>0</c> neutral/default.
        /// </summary>
        public static int ClassifySquadCodeCrewHint(string squadCode)
        {
            if (string.IsNullOrWhiteSpace(squadCode))
                return 0;

            string trimmed = squadCode.Trim();
            if (string.Equals(trimmed, "mkr_infantry", StringComparison.OrdinalIgnoreCase))
                return 0;

            if (string.Equals(trimmed, "pilot_crew", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "mkr_plane", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }
            for (int i = 0; i < AirCrewTokens.Length; i++)
            {
                if (trimmed.IndexOf(AirCrewTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return 2;
            }

            if (string.Equals(trimmed, "tank_crew", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "mkr_tank", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            for (int i = 0; i < GroundCrewTokens.Length; i++)
            {
                if (trimmed.IndexOf(GroundCrewTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return 1;
            }

            for (int i = 0; i < InfantrySquadCodeTokens.Length; i++)
            {
                if (trimmed.IndexOf(InfantrySquadCodeTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return -1;
            }

            return 0;
        }

        /// <summary>
        /// Pure classification policy distinguishing genuine tank/combat-vehicle and aircraft crews (including
        /// 6-10 seat heavy bombers) from closed infantry squads, Co-op client squads missing <c>isOpenForJoiners</c>,
        /// combat engineers with repair wrenches, and paratrooper/amphibious transport squads.
        /// </summary>
        public static SquadCrewClassification EvaluateSquadVehicleCrewClassification(
            int squadCodeHint,
            bool isOpenForJoiners,
            bool isChargeSquad,
            int unitCount,
            bool hasCoreInfantrySpecialist,
            bool anyOnTransportVehicle,
            bool anyOnCombatAirVehicle,
            bool anyOnCombatGroundVehicle,
            bool wasPreviouslyConfirmedGroundCrew,
            bool wasPreviouslyConfirmedPlaneCrew,
            bool fullySpawned)
        {
            if (squadCodeHint < 0 || isChargeSquad || anyOnTransportVehicle)
                return SquadCrewClassification.Infantry;

            if (squadCodeHint == 2)
                return SquadCrewClassification.AirCrew;

            if (squadCodeHint == 1 && unitCount <= 6)
                return SquadCrewClassification.GroundVehicleCrew;

            if (hasCoreInfantrySpecialist)
                return SquadCrewClassification.Infantry;

            int maxGroundCrewCount = 5;
            if (unitCount > maxGroundCrewCount && !anyOnCombatAirVehicle && !wasPreviouslyConfirmedPlaneCrew)
                return SquadCrewClassification.Infantry;

            if (anyOnCombatAirVehicle || wasPreviouslyConfirmedPlaneCrew)
                return SquadCrewClassification.AirCrew;

            if (!isOpenForJoiners && unitCount <= 5 && (anyOnCombatGroundVehicle || wasPreviouslyConfirmedGroundCrew))
                return SquadCrewClassification.GroundVehicleCrew;

            if (isOpenForJoiners || fullySpawned)
                return SquadCrewClassification.Infantry;

            return SquadCrewClassification.PendingUndetermined;
        }

        /// <summary>
        /// Resolves whether a vehicle seat is a driver seat, compensating for prefabs that leave
        /// <c>Seats.isDriver</c> unset on <c>seats[0]</c> for movable non-auto vehicles.
        /// </summary>
        public static bool EvaluateDriverSeatContract(bool seatIsDriverFlag, int seatIndex, bool isMovableNonAutoTransport)
        {
            if (seatIsDriverFlag)
                return true;

            return seatIndex == 0 && isMovableNonAutoTransport;
        }

        /// <summary>
        /// Maps a vehicle seat's functional role to a combat promotion priority rank (lower is higher priority).
        /// </summary>
        public static int EvaluateVehicleSeatPriorityRank(
            bool isDriver,
            bool isMainTurret,
            bool isArmedSecondaryTurret,
            bool hasPeriscope)
        {
            if (isDriver)
                return 0;
            if (isMainTurret)
                return 1;
            if (isArmedSecondaryTurret)
                return 2;
            if (hasPeriscope)
                return 3;
            return 4;
        }

        /// <summary>
        /// Scores an infantryman's tactical value on foot after dismounting a transport, so higher-value
        /// leaders and specialists are swapped out of stay-aboard driver/gunner seats in favor of junior riflemen.
        /// </summary>
        public static int EvaluateTransportDismountPriorityScore(
            bool isSquadLeader,
            bool isRadioman,
            bool isMedic,
            bool isAtUnit,
            bool isFlamethrower,
            bool isMachineGunner,
            bool isSapper,
            bool isMarksman,
            bool isAmmoCarrier,
            int rank)
        {
            int roleScore = 0;
            if (isSquadLeader)
                roleScore = 100;
            else if (isRadioman)
                roleScore = 85;
            else if (isMedic)
                roleScore = 75;
            else if (isAtUnit)
                roleScore = 60;
            else if (isFlamethrower)
                roleScore = 55;
            else if (isMachineGunner)
                roleScore = 50;
            else if (isSapper)
                roleScore = 45;
            else if (isMarksman)
                roleScore = 40;
            else if (isAmmoCarrier)
                roleScore = 35;

            int clampedRank = rank < 0 ? 0 : (rank > 20 ? 20 : rank);
            return roleScore + clampedRank;
        }

        /// <summary>
        /// Determines whether a stay-aboard transport seat occupant should swap seats with a dismounting passenger.
        /// </summary>
        public static bool ShouldSwapTransportCrewSeat(
            int crewOccupantPriority,
            int candidatePassengerPriority,
            bool crewIsHumanOrLocked,
            bool passengerIsHumanOrLocked,
            bool passengerCanLeaveVehicle)
        {
            return !crewIsHumanOrLocked &&
                   !passengerIsHumanOrLocked &&
                   passengerCanLeaveVehicle &&
                   candidatePassengerPriority < crewOccupantPriority;
        }

        /// <summary>
        /// Determines whether a lone dismounted survivor (AI or solo-spawned human player) should merge
        /// across foot-to-transport or transport-to-transport squads, leaving open-to-open foot merges
        /// to vanilla <c>Squad.UpdateSquadData</c> and blocking merges into fighting-vehicle crews.
        /// </summary>
        public static bool ShouldAllowCrossOriginInfantrySquadMerge(
            bool sourceIsTrueVehicleCrew,
            bool targetIsTrueVehicleCrew,
            bool sourceOpenForJoiners,
            bool targetOpenForJoiners,
            int sourceLivingCount,
            int targetUnitCount,
            bool joinerIsHumanPlayer,
            bool targetHasHumanPlayer,
            bool hasDismountedTargetMemberInRange,
            bool targetHasMemberOnCombatVehicle)
        {
            if (sourceIsTrueVehicleCrew || targetIsTrueVehicleCrew)
                return false;

            if (sourceLivingCount != 1)
                return false;

            if (sourceOpenForJoiners && targetOpenForJoiners)
                return false;

            if (!hasDismountedTargetMemberInRange || targetHasMemberOnCombatVehicle)
                return false;

            if (targetUnitCount <= 0 || targetUnitCount >= 10)
                return false;

            if (!joinerIsHumanPlayer && targetHasHumanPlayer && targetUnitCount >= 8)
                return false;

            return true;
        }

        /// <summary>
        /// Returns true when a newly revived crewman should walk back to remount the combat vehicle
        /// they were knocked out of (never teleporting) rather than drifting off on foot.
        /// </summary>
        public static bool ShouldRevivedCrewReturnToVehicle(
            bool vehicleAliveAndOperable,
            bool vehicleIsCombatNonTransport,
            bool vehicleCrewRetreatedFrom,
            bool hasFreeCombatSeat,
            float distanceMeters,
            bool sameOrEmptySquadInside,
            bool friendlyOrEmptyFaction,
            bool vehicleOccupiedByOtherHuman,
            bool mySquadHasHumanPlayer,
            bool isPilotSquad,
            float maxReturnDistanceMeters = 85.0f)
        {
            if (!vehicleAliveAndOperable || !vehicleIsCombatNonTransport || vehicleCrewRetreatedFrom)
                return false;

            if (!hasFreeCombatSeat || !sameOrEmptySquadInside || !friendlyOrEmptyFaction)
                return false;

            if (isPilotSquad)
                return false;

            if (vehicleOccupiedByOtherHuman && !mySquadHasHumanPlayer)
                return false;

            if (float.IsNaN(distanceMeters) || distanceMeters < 0f || distanceMeters > maxReturnDistanceMeters)
                return false;

            return true;
        }

        /// <summary>
        /// Returns true when a grounded AI ground-vehicle crewman should stay on foot to scavenge
        /// and fight instead of retreating (always false for aircrew or retreating squads).
        /// </summary>
        public static bool ShouldGroundedTankCrewStayAndFight(
            bool optInScavengeAndFight,
            bool isAirCrew,
            bool isOnRetreatTask,
            bool hasNearbyOpenFriendlyInfantrySquad,
            bool hasRealPrimaryWithAmmo,
            bool isAggressiveCrewPersonality)
        {
            if (isAirCrew || isOnRetreatTask)
                return false;

            if (optInScavengeAndFight)
                return true;

            if (!hasNearbyOpenFriendlyInfantrySquad)
                return false;

            return hasRealPrimaryWithAmmo || isAggressiveCrewPersonality;
        }

        public static bool ShouldSuppressCrewPrimaryScavengeForOperableVehicle(
            bool hasNearbyOperableSquadVehicle,
            bool isSquadOnRetreatTask)
        {
            return hasNearbyOperableSquadVehicle && !isSquadOnRetreatTask;
        }
    }
}
