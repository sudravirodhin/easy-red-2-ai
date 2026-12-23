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
        public const float AudibleClinkRadiusMeters = 11.5f;
        public const float AlliedCalloutRadiusMeters = 16.0f;
        public const float CowerCancelRampSeconds = 0.35f;
        public const float LastChanceBraceFuseSeconds = 0.50f;
        public const float MinTrackedBlastRadiusMeters = 2.0f;
        public const float HumanSprintSpeedMetersPerSec = 5.2f;
        public const float HeldGrenadeShortFuseDangerSeconds = 1.2f;
        public const float FallbackRestImpactMinElapsedSec = 0.65f;
        public const float FallbackRestImpactMaxSpeedSq = 2.25f;

        /// <summary>
        /// Filters thrown/placed ordnance for AI evasion: ignores pure smoke canisters, tracks
        /// white phosphorus and incendiary devices (which deal friendly-fire blast damage and ignite soldiers),
        /// and ignores zero-damage non-incendiary devices while tracking live explosive ordnance.
        /// </summary>
        public static bool ShouldTrackLiveGrenade(
            bool isSmokeGrenade,
            bool isPhosphorusSmoke,
            float explosionDamage,
            bool isIncendiaryObject)
        {
            if (isSmokeGrenade)
                return false;

            if (isPhosphorusSmoke || isIncendiaryObject)
                return true;

            return explosionDamage > 0.1f;
        }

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
        /// forward FOV + line of sight, heard a recent ground clink (&lt;= 11.5m), or heard a nearby ally warning (&lt;= 16m).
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
            float effectiveBlastRadius = Math.Max(MinTrackedBlastRadiusMeters, baseExplosionRadiusMeters) * FragmentsRadiusMult;

            // Outside max fragment envelope: safe.
            if (distNowMeters > effectiveBlastRadius + (isPhosphorus ? 2.0f : 1.5f))
                return GrenadeAvoidanceAction.None;

            // Completely shielded behind solid walls/trenches across all 3 ray heights outside point-blank overpressure.
            if (!hasBlastLos && distNowMeters > Math.Max(2.2f, baseExplosionRadiusMeters * 0.40f))
                return GrenadeAvoidanceAction.None;

            if (canKick && !isPhosphorus && distNowMeters <= 2.4f && fuseRemainingSec >= 0.85f)
                return GrenadeAvoidanceAction.Kick;

            // Too little fuse left to relocate outside cover/run away: drop prone immediately.
            if (fuseRemainingSec <= LastChanceBraceFuseSeconds && distNowMeters > 1.8f && !isPhosphorus)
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
            float botDistToDestMeters,
            bool destShieldedFromBlast = false)
        {
            if (!hasActiveGrenadeMoveOverride || !sameGrenade)
                return false;

            float effectiveBlastRadius = Math.Max(MinTrackedBlastRadiusMeters, baseExplosionRadiusMeters) * FragmentsRadiusMult;

            float minSafeDist = destShieldedFromBlast
                ? Math.Max(2.4f, baseExplosionRadiusMeters * 0.45f)
                : effectiveBlastRadius * 0.95f;
            if (destDistFromGrenadeMeters < minSafeDist)
                return false;

            if (!isPhosphorus && fuseRemainingSec <= LastChanceBraceFuseSeconds && botDistToDestMeters > 1.8f)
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

        /// <summary>
        /// Ignores a live grenade still held in the thrower's hand (e.g. player first-person throw windup)
        /// while the thrower remains alive and active and the fuse stays above the short-fuse danger margin.
        /// </summary>
        public static bool ShouldIgnoreHeldGrenade(
            bool isHeldInHand,
            bool throwerAliveAndActive,
            float fuseRemainingSec)
        {
            if (!isHeldInHand)
                return false;

            if (!throwerAliveAndActive)
                return false;

            return fuseRemainingSec > HeldGrenadeShortFuseDangerSeconds;
        }

        /// <summary>
        /// Conservative post-release near-rest fallback for marking impact when a physics collision event was missed
        /// (never fires while held in hand or already impacted).
        /// </summary>
        public static bool ShouldInferGrenadeImpactFallback(
            bool isHeldInHand,
            bool hasImpacted,
            float elapsedSinceReleasedSec,
            float speedSq)
        {
            if (isHeldInHand || hasImpacted)
                return false;

            return elapsedSinceReleasedSec >= FallbackRestImpactMinElapsedSec &&
                   speedSq <= FallbackRestImpactMaxSpeedSq;
        }

        /// <summary>
        /// Ignores same-side throws while un-bounced in mid-air outside final short-fuse danger (&gt; 1.2s),
        /// plus early fast post-impact friendly bounces moving outward outside 85% of base blast radius;
        /// impacted, inbound, or short-fuse friendly grenades near a bot trigger full evasion, while enemy
        /// throws remain detectable in flight.
        /// </summary>
        public static bool ShouldIgnoreFriendlyGrenade(
            bool isSameSideThrower,
            bool alreadyEvadingThisGrenade,
            float distNowMeters,
            float baseExplosionRadiusMeters,
            float elapsedSinceReleasedSec,
            float speedSq,
            bool movingTowardBot,
            bool hasImpacted = true,
            float fuseRemainingSec = 2.0f)
        {
            if (!isSameSideThrower || alreadyEvadingThisGrenade)
                return false;

            if (!hasImpacted && fuseRemainingSec > HeldGrenadeShortFuseDangerSeconds)
                return true;

            bool inEarlyFastFlight = elapsedSinceReleasedSec < 0.45f && speedSq > 9.0f;
            if (!inEarlyFastFlight || movingTowardBot)
                return false;

            return distNowMeters > Math.Max(MinTrackedBlastRadiusMeters, baseExplosionRadiusMeters) * 0.85f;
        }

        /// <summary>
        /// Computes the safe standoff distance from a live grenade's center to clear its lethal fragment envelope.
        /// </summary>
        public static float ComputeTargetSafeDistance(float baseExplosionRadiusMeters, bool isPhosphorus)
        {
            float baseR = Math.Max(MinTrackedBlastRadiusMeters, baseExplosionRadiusMeters);
            return baseR * FragmentsRadiusMult + (isPhosphorus ? 2.0f : 2.5f);
        }

        /// <summary>
        /// Estimates how far a bot can realistically sprint at 1.0x human speed before detonation after reaction overhead.
        /// </summary>
        public static float EstimateHumanSprintReachMeters(float fuseRemainingSec)
        {
            float usableSec = fuseRemainingSec - 0.35f;
            return usableSec > 0f ? usableSec * HumanSprintSpeedMetersPerSec : 0f;
        }

        /// <summary>
        /// Computes how far past the current grenade offset the bot should sprint to clear the lethal fragment envelope.
        /// </summary>
        public static float ComputeGrenadeEscapeDistance(
            float distNowMeters,
            float baseExplosionRadiusMeters,
            bool isPhosphorus)
        {
            float targetSafeDist = ComputeTargetSafeDistance(baseExplosionRadiusMeters, isPhosphorus);
            float needed = targetSafeDist - distNowMeters;
            if (needed < 4.5f)
                return 4.5f;
            if (needed > 18.0f)
                return 18.0f;
            return needed;
        }

        /// <summary>
        /// Solves via law of cosines how far along unit horizontal <paramref name="escDirX"/>/<paramref name="escDirZ"/>
        /// a bot at (<paramref name="offsetX"/>, <paramref name="offsetZ"/>) relative to the grenade must run to reach safe standoff.
        /// </summary>
        public static float ComputeDirectionalEscapeStepDistance(
            float offsetX,
            float offsetZ,
            float escDirX,
            float escDirZ,
            float baseExplosionRadiusMeters,
            bool isPhosphorus)
        {
            float dSq = offsetX * offsetX + offsetZ * offsetZ;
            float dot = offsetX * escDirX + offsetZ * escDirZ;
            float targetR = ComputeTargetSafeDistance(baseExplosionRadiusMeters, isPhosphorus);
            float disc = targetR * targetR - dSq + dot * dot;
            float s = disc > 0f ? (-dot + (float)Math.Sqrt(disc)) : 4.5f;
            if (s < 4.5f)
                return 4.5f;
            if (s > 18.0f)
                return 18.0f;
            return s;
        }

        /// <summary>
        /// Ranks candidate grenade escape positions at honest 1.0x sprint reach, favoring reachable verified
        /// multi-ray blast-shielded cover over unreachable open-field sprints, then full blast clearance.
        /// </summary>
        public static float ScoreGrenadeEscapeCandidateV2(
            bool directLineClear,
            bool shieldedFromBlast,
            float candDistFromGrenMeters,
            float baseExplosionRadiusMeters,
            float effectiveBlastRadiusMeters,
            int dirIndex,
            bool isTwoLegCorner,
            float botStepDistMeters = 0f,
            float reachableSprintMeters = 99.0f)
        {
            bool reachableInTime = botStepDistMeters <= reachableSprintMeters + 0.75f;
            bool outsideBlast = candDistFromGrenMeters >= effectiveBlastRadiusMeters;
            bool validShield = shieldedFromBlast && candDistFromGrenMeters >= Math.Max(2.4f, baseExplosionRadiusMeters * 0.45f);
            float clampedDist = candDistFromGrenMeters > effectiveBlastRadiusMeters + 6.0f
                ? effectiveBlastRadiusMeters + 6.0f
                : candDistFromGrenMeters;
            return (validShield ? (reachableInTime ? 78.0f : 28.0f) : 0f) +
                   (outsideBlast ? (reachableInTime ? 68.0f : 22.0f) : 0f) +
                   (directLineClear ? 14.0f : 0f) +
                   clampedDist * 1.4f -
                   dirIndex * 1.2f -
                   (isTwoLegCorner ? 3.5f : 0f);
        }

        /// <summary>
        /// Returns true when an evading bot should drop flat prone and brace until detonation, either once
        /// the remaining fuse enters the final detonation window or after arriving when unable to flee further.
        /// </summary>
        public static bool ShouldBraceProneAtEscapeDestination(
            float distNowMeters,
            float baseExplosionRadiusMeters,
            float fuseRemainingSec,
            bool hasBlastLos,
            bool isPhosphorus,
            bool isOnBridge,
            bool arrivedAtEscapeDest,
            bool canContinueFleeing = false)
        {
            if (isPhosphorus || isOnBridge)
                return false;

            float effectiveBlastRadius = Math.Max(MinTrackedBlastRadiusMeters, baseExplosionRadiusMeters) * FragmentsRadiusMult;
            if (distNowMeters > effectiveBlastRadius + 1.5f)
                return false;

            if (!hasBlastLos && distNowMeters > Math.Max(2.2f, baseExplosionRadiusMeters * 0.40f))
                return false;

            return fuseRemainingSec <= LastChanceBraceFuseSeconds || (arrivedAtEscapeDest && !canContinueFleeing);
        }

        public const float EscapeBraceEnterHorizMeters = 1.35f;
        public const float EscapeBraceExitHorizMeters = 2.25f;
        public const float EscapeBraceEnterVertMeters = 2.50f;
        public const float EscapeBraceExitVertMeters = 3.20f;

        /// <summary>
        /// Hysteresis gate for staying braced at a grenade escape destination so bots on sloped ground
        /// or ledges do not oscillate between Upright sprint and Crouch/Prone brace across a single radius.
        /// </summary>
        public static bool ShouldStayBracedAtEscapeDest(
            float horizDistSq,
            float absVerticalDelta,
            bool currentlyBracing)
        {
            float maxHoriz = currentlyBracing ? EscapeBraceExitHorizMeters : EscapeBraceEnterHorizMeters;
            float maxVert = currentlyBracing ? EscapeBraceExitVertMeters : EscapeBraceEnterVertMeters;
            return horizDistSq <= maxHoriz * maxHoriz && absVerticalDelta <= maxVert;
        }

        /// <summary>
        /// Returns true only when an AI soldier has both an active 3D path (navmesh or floor-snapped direct micro-step)
        /// and active movement permission. Grounded ER2 AI run with CharacterController disabled (Transform.Translate),
        /// so translating without a valid 3D path marches bots horizontally through walls/floors or off high ground.
        /// </summary>
        public static bool CanIssueMovementRoutineTranslation(bool hasValidPath, bool isMovingNow)
            => hasValidPath && isMovingNow;
    }
}
