using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free policies for tracked tank and casemate tank-destroyer hull orientation,
    /// pivot timeout watchdogs, and immobilized vehicle pillbox/bailout doctrine.
    /// </summary>
    public static class ArmorFacingAndBailoutPolicy
    {
        public const float DefaultPivotTimeoutSeconds = 7.0f;
        public const float DefaultPivotCooldownSeconds = 4.0f;
        public const float DefaultThreatBearingHoldSeconds = 5.0f;
        public const float DefaultAdvanceResumeCooldownSeconds = 4.0f;
        public const float CasemateDeadbandDegrees = 4.0f;
        public const float ExposedFlankPauseAngleDegrees = 35.0f;

        /// <summary>
        /// Determines whether a tracked tank or assault gun should align its frontal hull armor toward a threat bearing
        /// and computes the angular tolerance <paramref name="desiredMaxYAngle"/>.
        /// </summary>
        public static bool EvaluateTrackedTankHullFacing(
            bool isTrackedTank,
            bool isIndirectArty,
            bool isReversing,
            bool isUnstucking,
            bool isSeekingRepair,
            bool isStoppedOrEngaging,
            bool hasThreatDir,
            out int desiredMaxYAngle)
        {
            if (isTrackedTank &&
                !isIndirectArty &&
                !isReversing &&
                !isUnstucking &&
                !isSeekingRepair &&
                isStoppedOrEngaging &&
                hasThreatDir)
            {
                desiredMaxYAngle = 24;
                return true;
            }

            desiredMaxYAngle = 90;
            return false;
        }

        /// <summary>
        /// Computes the tight frontal yaw tolerance for limited-traverse turretless casemate tank destroyers
        /// (StuG III, Jagdpanther, Hetzer), preventing hull spinning and side-armor exposure.
        /// </summary>
        public static int EvaluateCasemateYawLimit(float turretYAxisBondDeg)
        {
            float clamped = turretYAxisBondDeg > 0.5f ? turretYAxisBondDeg : 14.0f;
            if (clamped > 14.0f)
                clamped = 14.0f;
            if (clamped < 4.0f)
                clamped = 4.0f;
            return (int)Math.Round(clamped);
        }

        /// <summary>
        /// Returns true when a limited-traverse casemate hull is already within its <c>±4°</c> deadband
        /// of the threat bearing and should hold still instead of micro-oscillating back and forth.
        /// </summary>
        public static bool ShouldHoldCasemateHeadingInDeadband(float yawErrorDeg, float deadbandDeg = CasemateDeadbandDegrees)
        {
            return Math.Abs(yawErrorDeg) <= Math.Max(1.0f, deadbandDeg);
        }

        /// <summary>
        /// Returns true when a turreted tank should pause forward advance to square its frontal glacis toward a
        /// heavy anti-armor threat before pushing across open ground.
        /// </summary>
        public static bool ShouldPauseAdvanceToFaceArmorThreat(
            bool isTurretedTank,
            bool isCasemate,
            bool hasHeavyArmorThreat,
            float hullYawErrorDeg,
            float nowSec,
            float advanceCooldownUntilSec)
        {
            if (isCasemate)
                return hasHeavyArmorThreat && Math.Abs(hullYawErrorDeg) > 16.0f;

            if (!isTurretedTank || !hasHeavyArmorThreat)
                return false;

            if (nowSec < advanceCooldownUntilSec)
                return true;

            return Math.Abs(hullYawErrorDeg) > ExposedFlankPauseAngleDegrees;
        }

        /// <summary>
        /// Returns true when a hull armor pivot has stalled longer than <paramref name="maxPivotSec"/>
        /// (e.g. obstacle or slope lock) and should temporarily yield back to vanilla driving.
        /// </summary>
        public static bool ShouldTimeoutHullPivot(float pivotStartSec, float nowSec, float maxPivotSec = DefaultPivotTimeoutSeconds)
        {
            return pivotStartSec > 0f && (nowSec - pivotStartSec) >= Math.Max(1.0f, maxPivotSec);
        }

        /// <summary>
        /// Baseline empty-toolbox abandon check preserved for compatibility.
        /// </summary>
        public static bool ShouldAllowEmptyToolboxVehicleAbandon(
            bool hullBurningOrDoomed,
            bool crewHasRepairTool,
            bool hasWeaponSystem,
            bool hasUsableWeapon,
            bool canDrive)
        {
            if (hullBurningOrDoomed)
                return true;

            if (!crewHasRepairTool)
                return !(canDrive && (!hasWeaponSystem || hasUsableWeapon));

            return true;
        }

        /// <summary>
        /// WWII pillbox/repair doctrine: immobilized crews stay to repair if they hold a toolbox, or fight as a
        /// stationary pillbox if a working gun + usable ammo remain and the hull is not doomed.
        /// </summary>
        public static bool ShouldAbandonImmobilizedVehicle(
            bool hullBurningOrDoomed,
            bool crewHasRepairTool,
            bool hasWeaponSystem,
            bool hasUsableAmmo,
            bool canDrive,
            bool weaponOperational = true)
        {
            if (hullBurningOrDoomed)
                return true;

            // Keep fighting with operational weaponry or repair with live toolbox!
            if (weaponOperational && hasWeaponSystem && hasUsableAmmo)
                return false;

            if (crewHasRepairTool)
                return false;

            // Only abandon a helpless/out-of-ammo/weaponless vehicle if it also cannot move.
            return !canDrive || (hasWeaponSystem && !hasUsableAmmo);
        }

        /// <summary>
        /// Selects left or right broadside perpendicular to threat direction, choosing whichever side lies closer
        /// to current hull forward so rear/side-mounted autocannons clear front cab dead zones without spinning.
        /// </summary>
        public static bool ComputeBroadsideFlankHeading(
            float threatDirX,
            float threatDirZ,
            float hullFwdX,
            float hullFwdZ,
            out float flankDirX,
            out float flankDirZ)
        {
            float sq = threatDirX * threatDirX + threatDirZ * threatDirZ;
            if (sq <= 1e-4f)
            {
                flankDirX = 0f;
                flankDirZ = 0f;
                return false;
            }

            float invLen = 1f / (float)Math.Sqrt(sq);
            float tx = threatDirX * invLen;
            float tz = threatDirZ * invLen;

            float leftX = -tz;
            float leftZ = tx;
            float rightX = tz;
            float rightZ = -tx;
            float dotLeft = leftX * hullFwdX + leftZ * hullFwdZ;
            float dotRight = rightX * hullFwdX + rightZ * hullFwdZ;

            if (dotLeft >= dotRight)
            {
                flankDirX = leftX;
                flankDirZ = leftZ;
            }
            else
            {
                flankDirX = rightX;
                flankDirZ = rightZ;
            }

            return true;
        }

        /// <summary>
        /// Determines whether a vehicle with a forward turret dead zone should hold a broadside flank angle
        /// (<c>28°</c> yaw limit) instead of pointing directly into the threat.
        /// </summary>
        public static bool EvaluateBroadsideFlankHullFacing(
            bool hasForwardDeadZone,
            bool isIndirectArty,
            bool isReversing,
            bool isUnstucking,
            bool isSeekingRepair,
            bool isStoppedOrEngaging,
            bool hasGroundThreatDir,
            out int desiredMaxYAngle)
        {
            if (hasForwardDeadZone &&
                !isIndirectArty &&
                !isReversing &&
                !isUnstucking &&
                !isSeekingRepair &&
                isStoppedOrEngaging &&
                hasGroundThreatDir)
            {
                desiredMaxYAngle = 28;
                return true;
            }

            desiredMaxYAngle = 90;
            return false;
        }
    }
}
