using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free policies for AI aircraft dive alignment scaling (especially slower biplanes),
    /// stuck dive-prep commit/abort recovery, and bomb vs. shallow-strafe pull-up altitude floors.
    /// </summary>
    public static class AircraftAttackPolicy
    {
        public const float DefaultVanillaDiveAlignDistance = 1200.0f;
        public const float DefaultCommitDivePrepSeconds = 14.0f;
        public const float DefaultAbortDivePrepSeconds = 22.0f;

        /// <summary>
        /// Scales vanilla's 1200m dive alignment distance by aircraft <paramref name="maxKmhSpeed"/>
        /// so 240-320 km/h biplanes (Curtiss Hawk, Nakajima A4N) initiate dives cleanly around 540-840m
        /// instead of orbiting forever outside alignment threshold.
        /// </summary>
        public static float ComputeScaledDiveAlignDistance(float maxKmhSpeed, bool hasLiveBombs)
        {
            float safeSpeed = maxKmhSpeed > 120.0f ? maxKmhSpeed : 320.0f;
            float speedRatio = safeSpeed / 460.0f;
            if (speedRatio < 0.45f)
                speedRatio = 0.45f;
            else if (speedRatio > 1.0f)
                speedRatio = 1.0f;

            float scaled = DefaultVanillaDiveAlignDistance * speedRatio;
            if (!hasLiveBombs)
                scaled *= 0.90f;

            return scaled < 480.0f ? 480.0f : (scaled > DefaultVanillaDiveAlignDistance ? DefaultVanillaDiveAlignDistance : scaled);
        }

        /// <summary>
        /// Computes a proportionate dive preparation altitude ceiling above local terrain so slow biplanes
        /// do not continuously climb out of engagement range.
        /// </summary>
        public static float ComputeScaledDiveCeiling(float maxKmhSpeed, float terrainY, bool hasLiveBombs)
        {
            float safeSpeed = maxKmhSpeed > 120.0f ? maxKmhSpeed : 320.0f;
            float speedRatio = safeSpeed / 460.0f;
            if (speedRatio < 0.50f)
                speedRatio = 0.50f;
            else if (speedRatio > 1.0f)
                speedRatio = 1.0f;

            float baseAgL = hasLiveBombs ? 440.0f : 330.0f;
            float maxAgL = baseAgL * speedRatio;
            if (maxAgL < 165.0f)
                maxAgL = 165.0f;

            return terrainY + maxAgL;
        }

        /// <summary>
        /// Evaluates whether a stalled <c>preparingDive</c> approach should force-commit its dive (14s+)
        /// or abort cleanly back into patrol orbit (22s+).
        /// </summary>
        public static bool ShouldAbortStuckDivePrep(float prepDurationSec, bool alignedInWideCone, out bool forceCommitDive)
        {
            forceCommitDive = false;
            if (prepDurationSec >= DefaultAbortDivePrepSeconds)
                return true;

            if (prepDurationSec >= DefaultCommitDivePrepSeconds && alignedInWideCone)
            {
                forceCommitDive = true;
                return false;
            }

            return false;
        }

        /// <summary>
        /// Computes the pull-up terrain clearance floor and forward collision ray envelope, distinguishing
        /// steep bomb drops from shallow 12-deg biplane/fighter MG strafes.
        /// </summary>
        public static float ComputePullUpSafetyFloor(
            float sinkRateMetersPerSec,
            float nativeLimitHeight,
            bool hasLiveBombs,
            out float rayDistMin,
            out float rayDistMax)
        {
            float safeSink = sinkRateMetersPerSec > 0f ? sinkRateMetersPerSec : 0f;
            float modFloor;
            if (hasLiveBombs)
            {
                modFloor = 52.0f + safeSink * 1.15f;
                rayDistMin = 65.0f;
                rayDistMax = 135.0f;
            }
            else
            {
                modFloor = 34.0f + safeSink * 1.05f;
                rayDistMin = 45.0f;
                rayDistMax = 115.0f;
            }

            return nativeLimitHeight > modFloor ? nativeLimitHeight : modFloor;
        }
    }
}
