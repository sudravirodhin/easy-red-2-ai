using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free decision policies for vehicle driver identification, crew seat priority,
    /// and transport passenger-to-crew reshuffling.
    /// </summary>
    public static class VehicleCrewSeatPolicy
    {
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
    }
}
