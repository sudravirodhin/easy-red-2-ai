using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Identifies which unit's bandage stack supplies a field casualty stabilization action.
    /// </summary>
    public enum BandageSourceKind : byte
    {
        None = 0,
        CasualtyInventory = 1,
        HelperInventory = 2
    }

    /// <summary>
    /// Pure, engine-free policies for buddy/player field casualty stabilization:
    /// casualty-own-bandage priority (US/WWII first-aid doctrine) and one-time bleed-out timer extension.
    /// </summary>
    public static class FieldStabilizationPolicy
    {
        public const float DefaultStabilizeDurationSeconds = 3.0f;
        public const float DefaultBleedOutBonusSeconds = 45.0f;
        public const float DefaultMaxInteractDistanceMeters = 3.2f;

        /// <summary>
        /// Returns true when a helper may begin or finish applying an emergency field bandage to a downed friendly.
        /// Enforces one-time stabilization per injury so bleed-out cannot be extended infinitely.
        /// </summary>
        public static bool CanStabilizeCasualty(
            bool casualtyAlive,
            bool casualtyInjured,
            bool alreadyStabilized,
            bool sameSide,
            bool helperAlive,
            bool helperInjured,
            float distMeters,
            float maxDistMeters = DefaultMaxInteractDistanceMeters)
        {
            if (!casualtyAlive || !casualtyInjured || alreadyStabilized || !sameSide)
                return false;

            if (!helperAlive || helperInjured)
                return false;

            return distMeters >= 0f && distMeters <= maxDistMeters;
        }

        /// <summary>
        /// Selects whose bandage is consumed first: the casualty's own first-aid pouch first,
        /// falling back to the helper's pouch if the casualty is out.
        /// </summary>
        public static BandageSourceKind SelectBandageSource(bool casualtyHasBandage, bool helperHasBandage)
        {
            if (casualtyHasBandage)
                return BandageSourceKind.CasualtyInventory;
            if (helperHasBandage)
                return BandageSourceKind.HelperInventory;
            return BandageSourceKind.None;
        }

        /// <summary>
        /// Extends <paramref name="currentDeathTimeSec"/> by <paramref name="bonusSec"/> (default +45s) from at
        /// least <paramref name="nowSec"/> so a near-death casualty receives the full stabilization grace window.
        /// </summary>
        public static float ComputeExtendedBleedOutDeadline(
            float currentDeathTimeSec,
            float nowSec,
            float bonusSec = DefaultBleedOutBonusSeconds)
        {
            float baseTime = currentDeathTimeSec > nowSec ? currentDeathTimeSec : nowSec;
            float safeBonus = bonusSec > 1.0f ? bonusSec : DefaultBleedOutBonusSeconds;
            return baseTime + safeBonus;
        }
    }
}
