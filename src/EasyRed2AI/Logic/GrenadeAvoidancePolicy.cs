using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Tactically resolved reaction for a bot perceiving a live grenade.
    /// </summary>
    public enum GrenadeAvoidanceAction : byte
    {
        None = 0,
        DiveProne = 1,
        TakeCover = 2,
        Flee = 3,
        Kick = 4
    }

    /// <summary>
    /// Pure, engine-free policies for non-omniscient grenade awareness, blast-LOS triage,
    /// cowering cancellation speed ramp, and reaction delays.
    /// </summary>
    public static class GrenadeAvoidancePolicy
    {
        public const float FragmentsRadiusMult = 2.0f;
        public const float AudibleClinkRadiusMeters = 9.5f;
        public const float AlliedCalloutRadiusMeters = 13.0f;
        public const float CowerCancelRampSeconds = 0.35f;

        /// <summary>
        /// Computes reaction delay (0.16s..0.38s scaled by veterancy, halved within 2.5m).
        /// </summary>
        public static float EvaluateGrenadeReflexReactionDelay(float vet01, float distMeters)
        {
            float clampedVet = vet01 < 0f ? 0f : (vet01 > 1f ? 1f : vet01);
            float delay = 0.38f + (0.16f - 0.38f) * clampedVet;
            if (distMeters <= 2.5f)
                delay *= 0.5f;
            return delay;
        }

        /// <summary>
        /// Non-omniscient grenade perception gate: a soldier only detects a live grenade if they have
        /// forward FOV + line of sight, heard a recent ground clink (&lt;= 9.5m), or heard a nearby ally warning (&lt;= 13m).
        /// </summary>
        public static bool EvaluateGrenadePerceivedAlert(
            bool inFovWithLos,
            float distNowMeters,
            bool landedRecently,
            float nearestWarnedAllyDistMeters)
        {
            if (inFovWithLos)
                return true;

            if (landedRecently && distNowMeters <= AudibleClinkRadiusMeters)
                return true;

            return nearestWarnedAllyDistMeters >= 0f && nearestWarnedAllyDistMeters <= AlliedCalloutRadiusMeters;
        }

        /// <summary>
        /// Chooses whether a perceiving bot ignores a shielded blast, kicks back a close frag,
        /// hits the deck on a short fuse, dives to nearby cover, or flees outward.
        /// </summary>
        public static GrenadeAvoidanceAction EvaluateGrenadeAvoidanceAction(
            float distNowMeters,
            float baseExplosionRadiusMeters,
            float fuseRemainingSec,
            bool hasBlastLos,
            bool canKick,
            bool hasCoverWithinRange,
            bool canFleeSafe,
            bool isPhosphorus = false)
        {
            float effectiveBlastRadius = Math.Max(3.5f, baseExplosionRadiusMeters) * FragmentsRadiusMult;
            if (isPhosphorus && effectiveBlastRadius < 12.0f)
                effectiveBlastRadius = 12.0f;

            // Outside max fragment envelope: safe.
            if (distNowMeters > effectiveBlastRadius + (isPhosphorus ? 3.0f : 1.5f))
                return GrenadeAvoidanceAction.None;

            // Completely shielded behind solid walls/trenches across all 3 ray heights outside point-blank overpressure.
            if (!hasBlastLos && distNowMeters > Math.Max(2.2f, baseExplosionRadiusMeters * 0.40f))
                return GrenadeAvoidanceAction.None;

            if (canKick && !isPhosphorus && distNowMeters <= 2.4f && fuseRemainingSec >= 0.85f)
                return GrenadeAvoidanceAction.Kick;

            // Too little fuse left to relocate outside cover/run away: drop prone immediately.
            if (fuseRemainingSec <= 0.65f && distNowMeters > 1.8f && !isPhosphorus)
                return GrenadeAvoidanceAction.DiveProne;

            if (hasCoverWithinRange && !isPhosphorus)
                return GrenadeAvoidanceAction.TakeCover;

            if (canFleeSafe)
                return GrenadeAvoidanceAction.Flee;

            return GrenadeAvoidanceAction.DiveProne;
        }

        /// <summary>
        /// Smoothly ramps movement speed over <paramref name="rampDurationSec"/> (~0.35s) after canceling
        /// a crouched/cowering Suppress animation, capped cleanly at 1.0x so bots never skate or speed-hack.
        /// </summary>
        public static float EvaluateCowerCancelSpeedScale(float elapsedSinceCowerCancelSec, float rampDurationSec = CowerCancelRampSeconds)
        {
            if (rampDurationSec <= 0.01f || elapsedSinceCowerCancelSec >= rampDurationSec)
                return 1.0f;

            if (elapsedSinceCowerCancelSec <= 0f)
                return 0.55f;

            float t = elapsedSinceCowerCancelSec / rampDurationSec;
            if (t > 1.0f)
                t = 1.0f;
            return 0.55f + 0.45f * t;
        }

        /// <summary>
        /// Keeps the bot committed to its chosen escape spot for the same live grenade instead of re-probing every 250ms,
        /// unless the grenade rolls into that destination's blast zone or the fuse expires into the dive-prone window.
        /// </summary>
        public static bool ShouldRetainCommittedEscapeDestination(
            bool hasActiveGrenadeMoveOverride,
            bool sameGrenade,
            float destDistFromGrenadeMeters,
            float baseExplosionRadiusMeters,
            bool isPhosphorus,
            float fuseRemainingSec,
            float botDistToDestMeters)
        {
            if (!hasActiveGrenadeMoveOverride || !sameGrenade)
                return false;

            float effectiveBlastRadius = Math.Max(3.5f, baseExplosionRadiusMeters) * FragmentsRadiusMult;
            if (isPhosphorus && effectiveBlastRadius < 12.0f)
                effectiveBlastRadius = 12.0f;

            if (destDistFromGrenadeMeters < effectiveBlastRadius * 0.72f)
                return false;

            if (!isPhosphorus && fuseRemainingSec <= 0.65f && botDistToDestMeters > 1.8f)
                return false;

            return true;
        }

        /// <summary>
        /// Drops sprint during sharp turnarounds (&gt; 55 deg) so bots pivot cleanly away from the grenade
        /// instead of carving wide circular arcs, and stops sprinting once inside the arrival tolerance.
        /// </summary>
        public static bool ShouldSprintDuringGrenadeEscape(float turnAngleDeg, float distToDestMeters)
        {
            return distToDestMeters > 1.25f && turnAngleDeg <= 55.0f;
        }
    }
}
