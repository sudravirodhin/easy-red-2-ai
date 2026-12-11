using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free policies for preventing trench/tree micro-teleport jitter inside anti-clip recovery.
    /// </summary>
    public static class AntiClipPolicy
    {
        public const float MaxSafeLateralPopMeters = 0.12f;
        public const float MaxSafeUpwardPopMeters = 0.30f;
        public const float MaxSafeDownwardPopMeters = -0.45f;
        public const float DefaultRecoveryCooldownSeconds = 1.5f;

        /// <summary>
        /// Returns true when a single-frame vanilla anti-clip translation exceeds safe ground jitter limits
        /// and should be rolled back (<c>&gt; 0.12m</c> horizontal or outside <c>[-0.45m, +0.30m]</c> vertical).
        /// </summary>
        public static bool ShouldRejectAntiClipPop(float dx, float dy, float dz)
        {
            if (dy > MaxSafeUpwardPopMeters || dy < MaxSafeDownwardPopMeters)
                return true;

            return (dx * dx + dz * dz) > (MaxSafeLateralPopMeters * MaxSafeLateralPopMeters);
        }

        /// <summary>
        /// Prevents bots crouched behind trench cover or brushing trees from entering rapid recovery loops.
        /// </summary>
        public static bool ShouldAllowAntiClipRecovery(
            float nowSec,
            float lastRecoverySec,
            bool isOnCover,
            float cooldownSec = DefaultRecoveryCooldownSeconds)
        {
            if (isOnCover)
                return false;

            return lastRecoverySec <= 0f || (nowSec - lastRecoverySec) >= Math.Max(0.25f, cooldownSec);
        }

        /// <summary>
        /// Scores candidate anti-clip escape probes so directions pointing away from the obstacle rank first.
        /// </summary>
        public static float ScoreAntiClipProbeDirection(float dotAwayFromObstacle, float clearanceMeters)
        {
            float clampedDot = dotAwayFromObstacle < -1f ? -1f : (dotAwayFromObstacle > 1f ? 1f : dotAwayFromObstacle);
            float clampedClear = clearanceMeters < 0f ? 0f : (clearanceMeters > 4.0f ? 4.0f : clearanceMeters);
            return clampedDot * 2.0f + clampedClear * 0.5f;
        }
    }
}
