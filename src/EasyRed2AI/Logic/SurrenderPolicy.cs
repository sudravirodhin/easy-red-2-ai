using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Historical theater/opponent-pair resistance tier governing dynamic and sector-overrun surrender behavior.
    /// </summary>
    public enum SurrenderMatchupTier : byte
    {
        Standard = 0,
        EasternFront = 1,
        SinoJapanese = 2,
        FanaticHomelandOrHonor = 3
    }

    /// <summary>
    /// Decision returned when a vanilla sector capture sweep asks an uninjured defender to surrender.
    /// </summary>
    public enum SectorOverrunSurrenderDecision : byte
    {
        AllowSurrender = 0,
        LastStandHoldAndFight = 1,
        LastStandCountercharge = 2
    }

    /// <summary>
    /// Pure, engine-free policies for historical faction &amp; opponent-pair surrender resistance,
    /// doctrine-aware sector-overrun last stands, and bounded last-stand expiry to prevent spawn-cap stalls.
    /// </summary>
    public static class SurrenderPolicy
    {
        public const float MaxLastStandEnemyRangeMeters = 75.0f;
        public const float GyokusaiCounterchargeMaxDistMeters = 28.0f;
        public const float DefaultLastStandDurationSeconds = 30.0f;
        public const float LastStandExpirySafeEnemyDistMeters = 45.0f;
        public const float LastStandHardExpiryExtraSeconds = 30.0f;
        public const float PostUnSurrenderShellShockGraceSeconds = 20.0f;

        /// <summary>
        /// Normalizes Easy Red 2 faction/sub-faction IDs (e.g. <c>Japan_IJA</c>, <c>USA_Marine</c>)
        /// to canonical faction keys matching <c>GetFactionCommandProfile</c>.
        /// </summary>
        public static string NormalizeSurrenderFaction(string rawFaction)
        {
            if (string.IsNullOrWhiteSpace(rawFaction))
                return string.Empty;

            string f = rawFaction.Trim();
            if (f.StartsWith("UnitedStates", StringComparison.OrdinalIgnoreCase) || f.StartsWith("USA", StringComparison.OrdinalIgnoreCase))
                return "UnitedStates";
            if (f.StartsWith("Germany", StringComparison.OrdinalIgnoreCase))
                return "Germany";
            if (f.StartsWith("Finland", StringComparison.OrdinalIgnoreCase))
                return "Finland";
            if (f.StartsWith("England", StringComparison.OrdinalIgnoreCase) || f.StartsWith("UK", StringComparison.OrdinalIgnoreCase))
                return "England";
            if (f.StartsWith("Canada", StringComparison.OrdinalIgnoreCase))
                return "Canada";
            if (f.StartsWith("Australia", StringComparison.OrdinalIgnoreCase))
                return "Australia";
            if (f.StartsWith("NewZealand", StringComparison.OrdinalIgnoreCase))
                return "NewZealand";
            if (f.StartsWith("India", StringComparison.OrdinalIgnoreCase))
                return "India";
            if (f.StartsWith("Gurkha", StringComparison.OrdinalIgnoreCase))
                return "Gurkha";
            if (f.StartsWith("France", StringComparison.OrdinalIgnoreCase))
                return "France";
            if (f.StartsWith("Poland", StringComparison.OrdinalIgnoreCase))
                return "Poland";
            if (f.StartsWith("Greece", StringComparison.OrdinalIgnoreCase))
                return "Greece";
            if (f.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase))
                return "Ussr";
            if (f.StartsWith("Mongolia", StringComparison.OrdinalIgnoreCase))
                return "Mongolia";
            if (f.StartsWith("China", StringComparison.OrdinalIgnoreCase))
                return "China";
            if (f.StartsWith("Japan", StringComparison.OrdinalIgnoreCase))
                return "Japan";
            if (f.StartsWith("Manchukuo", StringComparison.OrdinalIgnoreCase))
                return "Manchukuo";
            if (f.StartsWith("Italy", StringComparison.OrdinalIgnoreCase))
                return "Italy";
            if (f.StartsWith("Romania", StringComparison.OrdinalIgnoreCase))
                return "Romania";
            if (f.StartsWith("Hungary", StringComparison.OrdinalIgnoreCase))
                return "Hungary";

            return f;
        }

        /// <summary>
        /// Classifies a defender-vs-opponent pairing into a historical surrender resistance tier.
        /// </summary>
        public static SurrenderMatchupTier ClassifySurrenderMatchup(string defenderFaction, string opponentFaction)
        {
            string def = NormalizeSurrenderFaction(defenderFaction);
            string opp = NormalizeSurrenderFaction(opponentFaction);

            if (def == "Japan" || def == "Gurkha")
                return SurrenderMatchupTier.FanaticHomelandOrHonor;

            if (def == "Finland" && opp == "Ussr")
                return SurrenderMatchupTier.FanaticHomelandOrHonor;

            if ((def == "Germany" || def == "Hungary" || def == "Finland") && opp == "Ussr")
                return SurrenderMatchupTier.EasternFront;

            if (def == "Ussr" && (opp == "Germany" || opp == "Hungary" || opp == "Finland" || opp == "Romania" || opp == "Italy"))
                return SurrenderMatchupTier.EasternFront;

            if (def == "China" && (opp == "Japan" || opp == "Manchukuo"))
                return SurrenderMatchupTier.SinoJapanese;

            return SurrenderMatchupTier.Standard;
        }

        /// <summary>
        /// Computes additive suppression threshold delta for dynamic shell-shock surrender based on
        /// the defender's faction, immediate opponent, wound/ammo state, and Kessel pocket status.
        /// </summary>
        public static float ComputeMatchupSurrenderSuppDelta(
            string defenderFaction,
            string opponentFaction,
            bool isBleeding,
            bool isOutOfAmmo,
            bool isKesselEncircledDefender)
        {
            string def = NormalizeSurrenderFaction(defenderFaction);
            SurrenderMatchupTier tier = ClassifySurrenderMatchup(def, opponentFaction);

            if (tier == SurrenderMatchupTier.FanaticHomelandOrHonor)
                return def == "Japan" ? 26.0f : 18.0f;

            if (tier == SurrenderMatchupTier.EasternFront)
            {
                if (isKesselEncircledDefender && isOutOfAmmo)
                    return 6.0f;
                if (isBleeding || isOutOfAmmo)
                    return 14.0f;
                return 22.0f;
            }

            if (tier == SurrenderMatchupTier.SinoJapanese)
                return (isBleeding || isOutOfAmmo) ? 8.0f : 14.0f;

            return 0.0f;
        }

        /// <summary>
        /// Keeps voluntary dynamic Japanese shell-shock surrender ultra-rare (only when wounded, out of ammo,
        /// and passing a rare deterministic roll), leaving wounded enemy-medic capture as the primary POW path.
        /// </summary>
        public static bool ShouldAllowDynamicJapanSurrender(
            string defenderFaction,
            bool isBleeding,
            bool isOutOfAmmo,
            float deterministicRoll01)
        {
            if (NormalizeSurrenderFaction(defenderFaction) != "Japan")
                return true;

            return isBleeding && isOutOfAmmo && deterministicRoll01 >= 0.0f && deterministicRoll01 < 0.15f;
        }

        /// <summary>
        /// Computes the probability (<c>[0.02..1.0]</c>) that an uninjured defender accepts a vanilla
        /// phase-capture surrender sweep rather than making a last stand.
        /// </summary>
        public static float ComputeSectorOverrunSurrenderProbability(
            string defenderFaction,
            string opponentFaction,
            bool isBleeding,
            bool isOutOfAmmo,
            bool isSquadLeader,
            float vet01,
            bool isKesselEncircledDefender)
        {
            float v = Clamp(vet01, 0.0f, 1.0f);
            string def = NormalizeSurrenderFaction(defenderFaction);
            SurrenderMatchupTier tier = ClassifySurrenderMatchup(def, opponentFaction);

            if (def == "Japan")
            {
                float p = 0.05f;
                if (isSquadLeader || v >= 0.60f)
                    p = 0.02f;
                if (isBleeding && isOutOfAmmo)
                    p = 0.10f;
                return Clamp(p, 0.02f, 0.12f);
            }

            if (tier == SurrenderMatchupTier.FanaticHomelandOrHonor)
            {
                float p = 0.15f;
                if (isBleeding || isOutOfAmmo)
                    p += 0.12f;
                if (isSquadLeader)
                    p -= 0.05f;
                return Clamp(p, 0.05f, 0.40f);
            }

            if (tier == SurrenderMatchupTier.EasternFront)
            {
                float p = 0.28f;
                if (isBleeding)
                    p += 0.18f;
                if (isOutOfAmmo)
                    p += 0.22f;
                if (isKesselEncircledDefender && isOutOfAmmo)
                    p += 0.18f;
                if (isSquadLeader)
                    p -= 0.10f;
                p -= 0.08f * v;
                return Clamp(p, 0.08f, 0.85f);
            }

            if (tier == SurrenderMatchupTier.SinoJapanese)
            {
                float p = 0.35f;
                if (isBleeding)
                    p += 0.18f;
                if (isOutOfAmmo)
                    p += 0.20f;
                if (isSquadLeader)
                    p -= 0.08f;
                p -= 0.06f * v;
                return Clamp(p, 0.12f, 0.85f);
            }

            return 1.0f;
        }

        /// <summary>
        /// Evaluates whether an overrun defender obeys a phase-capture surrender sweep or triggers a
        /// doctrine-aware, distance-gated last stand (<c>HoldAndFight</c> vs. pre-1945 <c>Countercharge</c>).
        /// </summary>
        public static SectorOverrunSurrenderDecision EvaluateSectorOverrunSurrender(
            string defenderFaction,
            string opponentFaction,
            bool isBleeding,
            bool isOutOfAmmo,
            bool hasMeleeOrWeapon,
            bool isSquadLeader,
            float vet01,
            bool allowGyokusaiDesperation,
            bool isKesselEncircledDefender,
            float nearestEnemyDistMeters,
            float deterministicRoll01,
            bool alreadyUsedLastStand,
            bool isBattleEnded = false)
        {
            if (isBattleEnded ||
                alreadyUsedLastStand ||
                !hasMeleeOrWeapon ||
                nearestEnemyDistMeters < 0.0f ||
                nearestEnemyDistMeters > MaxLastStandEnemyRangeMeters)
            {
                return SectorOverrunSurrenderDecision.AllowSurrender;
            }

            float prob = ComputeSectorOverrunSurrenderProbability(
                defenderFaction,
                opponentFaction,
                isBleeding,
                isOutOfAmmo,
                isSquadLeader,
                vet01,
                isKesselEncircledDefender);

            if (prob >= 0.999f || deterministicRoll01 < prob)
                return SectorOverrunSurrenderDecision.AllowSurrender;

            if (NormalizeSurrenderFaction(defenderFaction) == "Japan" &&
                allowGyokusaiDesperation &&
                !isBleeding &&
                nearestEnemyDistMeters <= GyokusaiCounterchargeMaxDistMeters)
            {
                return SectorOverrunSurrenderDecision.LastStandCountercharge;
            }

            return SectorOverrunSurrenderDecision.LastStandHoldAndFight;
        }

        /// <summary>
        /// Allows losing-side ground vehicle and static emplacement crews to surrender at match end
        /// while keeping mid-battle vehicle/transition protection and airborne plane exclusion intact.
        /// </summary>
        public static bool ShouldAllowMatchEndVehicleCrewSurrender(
            bool isMatchEndSurrender,
            bool isDead,
            bool isAirVehicle,
            bool isInVehicleOrTransition)
        {
            if (isDead)
                return false;

            if (!isInVehicleOrTransition)
                return true;

            if (!isMatchEndSurrender)
                return false;

            return !isAirVehicle;
        }

        /// <summary>
        /// Returns true when an AI unit should cease all firing, throwing, bombing, and melee actions
        /// because the battle has already ended.
        /// </summary>
        public static bool ShouldBlockAiCombatAfterBattleEnd(
            bool isBattleEnded,
            bool isAi,
            bool isAnyHumanPlayer)
        {
            return isBattleEnded && isAi && !isAnyHumanPlayer;
        }

        /// <summary>
        /// Returns true once a sector-overrun last stand has elapsed and should cleanly expire so
        /// stranded stragglers do not lock defender spawn slots behind a moved front.
        /// </summary>
        public static bool ShouldExpireSectorLastStand(
            float nowSec,
            float lastStandExpireSec,
            float nearestEnemyDistMeters,
            bool hasVisibleEnemy)
        {
            if (lastStandExpireSec <= 0.0f || nowSec < lastStandExpireSec)
                return false;

            if (!hasVisibleEnemy && (nearestEnemyDistMeters < 0.0f || nearestEnemyDistMeters > LastStandExpirySafeEnemyDistMeters))
                return true;

            if (nowSec >= lastStandExpireSec + LastStandHardExpiryExtraSeconds && !hasVisibleEnemy)
                return true;

            return false;
        }

        /// <summary>
        /// Computes the updated dynamic shell-shock surrender check deadline after a soldier un-surrenders
        /// (via vanilla liberation or third-party ambush mods), preserving any longer existing cooldown.
        /// </summary>
        public static float ComputePostUnSurrenderNextCheckTime(float nowSec, float existingNextCheckSec)
        {
            float graceUntil = nowSec + PostUnSurrenderShellShockGraceSeconds;
            return existingNextCheckSec > graceUntil ? existingNextCheckSec : graceUntil;
        }

        private static float Clamp(float value, float min, float max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
