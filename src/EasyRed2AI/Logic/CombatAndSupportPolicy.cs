using System;

namespace EasyRed2HumanAI.Logic
{
    public enum SituationalBayonetAction : byte
    {
        None = 0,
        Mount = 1,
        Stow = 2
    }

    public enum KneeMortarFireSafety : byte
    {
        Safe = 0,
        TooCloseSelf = 1,
        TooCloseFriendly = 2
    }

    public enum GrenadeReevalDecision : byte
    {
        None = 0,
        WaitRetryCooldown = 1,
        RetryThrowNow = 2,
        ExpirePending = 3
    }

    public enum MedicApproachDecision
    {
        AbortStalledOrNoSyringe,
        WaitForReload,
        TriggerSyringe,
        DirectMicroStep,
        PathfindApproach
    }

    public enum ShellingEscapeStatus : byte
    {
        EscapeComplete = 0,
        KeepCommitted = 1,
        PickNewExit = 2
    }

    public enum ZombieRecoveryAction : byte
    {
        None = 0,
        RepathCurrentDest = 1,
        ForceStopAndClearStalePath = 2,
        ClearTargetAndRepathTask = 3
    }

    /// <summary>
    /// Pure close-combat bayonet/mortar/grenade triage, scavenge weapon preference,
    /// medic safety/approach, shelling escape, hold-fire release, stall recovery,
    /// terminal ballistics, and reload/blood queue policies (zero engine dependencies).
    /// </summary>
    public static partial class CombatAndSupportPolicy
    {
        public const float VeteranFireBurstXpSeconds = 2.0f;
        public const float VeteranFireBurstCooldownSeconds = 4.0f;
        public const float VeteranKillXpSeconds = 20.0f;

        /// <summary>
        /// Accumulates combat experience seconds capped at 25% of full maturity so time survived remains primary.
        /// </summary>
        public static float EvaluateVeteranBonusXpCap(float currentBonusSeconds, float addSeconds, float fullMaturitySeconds)
        {
            float safeFull = fullMaturitySeconds < 60.0f ? 60.0f : fullMaturitySeconds;
            float maxBonus = safeFull * 0.25f;
            if (addSeconds <= 0f)
                return currentBonusSeconds > maxBonus ? maxBonus : (currentBonusSeconds < 0f ? 0f : currentBonusSeconds);
            float next = currentBonusSeconds + addSeconds;
            if (next < 0f) return 0f;
            return next > maxBonus ? maxBonus : next;
        }

        public static SituationalBayonetAction EvaluateSituationalBayonetState(
            bool isCharging,
            bool hasTarget,
            float enemyDist,
            bool underCloseFire,
            bool isDryPrimary,
            bool inMelee,
            bool isMountedNow,
            float now,
            float holdUntil,
            bool mountedByMod = true)
        {
            // Fix bayonets on active charge orders, CQB/melee threats, or dry-gun self-defense; stow once calm
            // only if Battle Hardened itself mounted the bayonet (preserving editor/vanilla pre-mounted bayonets).
            bool shouldFixNow =
                isCharging ||
                inMelee ||
                (hasTarget && enemyDist > 0.01f && enemyDist <= 12.0f) ||
                underCloseFire ||
                (isDryPrimary && hasTarget && enemyDist > 0.01f && enemyDist <= 20.0f);

            if (shouldFixNow)
                return SituationalBayonetAction.Mount;

            if (!isMountedNow || !mountedByMod)
                return SituationalBayonetAction.None;

            bool calmEnoughToStow =
                now >= holdUntil &&
                (!hasTarget || enemyDist >= 26.0f) &&
                !underCloseFire;

            return calmEnoughToStow ? SituationalBayonetAction.Stow : SituationalBayonetAction.None;
        }

        public static KneeMortarFireSafety EvaluateKneeMortarFollowUpSafety(
            float impactDistFromShooter,
            float closestFriendlyDistToImpact,
            float minSafeSelfDist = 26.0f,
            float minSafeFriendlyDist = 18.0f)
        {
            if (impactDistFromShooter < minSafeSelfDist)
                return KneeMortarFireSafety.TooCloseSelf;
            if (closestFriendlyDistToImpact >= 0f && closestFriendlyDistToImpact < minSafeFriendlyDist)
                return KneeMortarFireSafety.TooCloseFriendly;
            return KneeMortarFireSafety.Safe;
        }

        public static float ResolveKneeMortarPredictedRange(
            float targetDistance,
            float currentRange,
            float rangeMeters,
            float minRange,
            float maxRange)
        {
            if (targetDistance > 1.0f && targetDistance < 9999.0f)
            {
                if (maxRange > minRange && minRange > 0f)
                    return LogicMath.Clamp(targetDistance, minRange, maxRange);
                return targetDistance;
            }
            if (rangeMeters > 1.0f)
                return rangeMeters;
            if (currentRange > 1.0f)
                return currentRange;
            return minRange > 1.0f ? minRange : 20.0f;
        }

        public static GrenadeReevalDecision EvaluateAbortedGrenadeReeval(
            bool hasPendingAbortedTarget,
            float now,
            float reevalUntil,
            float nextRetryTime,
            float lastCompletedThrowTime,
            bool targetStillValidInRange,
            bool laneAndArcClear)
        {
            if (!hasPendingAbortedTarget)
                return GrenadeReevalDecision.None;

            if ((lastCompletedThrowTime > 0f && now - lastCompletedThrowTime < 1.25f) ||
                now >= reevalUntil ||
                !targetStillValidInRange)
            {
                return GrenadeReevalDecision.ExpirePending;
            }

            if (now < nextRetryTime || !laneAndArcClear)
                return GrenadeReevalDecision.WaitRetryCooldown;

            return GrenadeReevalDecision.RetryThrowNow;
        }

        public static void ResolveLethalThrowSafetyThresholds(
            bool targetIsVehicle,
            bool isDedicatedAtOrDemo,
            bool isImpactFuse,
            bool isPhosphorus,
            float explosionRadius,
            out float minSelfDistMeters,
            out float aiFriendlySafeRadius,
            out float playerFriendlySafeRadius)
        {
            if (targetIsVehicle && isDedicatedAtOrDemo && !isPhosphorus)
            {
                if (!isImpactFuse)
                {
                    minSelfDistMeters = 2.5f;
                    aiFriendlySafeRadius = 6.0f;
                    playerFriendlySafeRadius = 9.0f;
                    return;
                }

                minSelfDistMeters = 8.5f;
                aiFriendlySafeRadius = LogicMath.Max(8.5f, explosionRadius + 2.5f);
                playerFriendlySafeRadius = LogicMath.Max(aiFriendlySafeRadius + 3.0f, 13.0f);
                return;
            }

            minSelfDistMeters = 8.5f;
            if (isPhosphorus)
            {
                aiFriendlySafeRadius = LogicMath.Max(14.0f, explosionRadius + 5.0f);
            }
            else if (isDedicatedAtOrDemo)
            {
                aiFriendlySafeRadius = LogicMath.Max(16.0f, explosionRadius + 3.5f);
            }
            else
            {
                aiFriendlySafeRadius = explosionRadius > 0.1f
                    ? LogicMath.Max(11.5f, explosionRadius + 3.5f)
                    : 11.5f;
            }
            playerFriendlySafeRadius = LogicMath.Max(aiFriendlySafeRadius + 3.0f, 15.0f);
        }

        public static float ScoreGrenadeEscapeCandidate(
            bool segmentClear,
            bool shieldedFromBlast,
            float distFromGrenadeSq,
            int dirIndex,
            bool isTwoLegCorner)
        {
            if (!segmentClear)
                return -9999.0f;
            return (shieldedFromBlast ? 35.0f : 0f) +
                   distFromGrenadeSq * 0.15f -
                   dirIndex * 1.2f -
                   (isTwoLegCorner ? 3.5f : 0f);
        }

        public static bool EvaluateGrenadeFriendlyClearance(
            float throwerX,
            float throwerY,
            float throwerZ,
            float targetX,
            float targetY,
            float targetZ,
            float throwDist,
            float friendlyX,
            float friendlyY,
            float friendlyZ,
            bool friendlyIsHumanPlayer,
            bool friendlyMovingTowardTarget,
            float baseAiSafeRadius,
            float basePlayerSafeRadius)
        {
            float effBlastRadius = friendlyIsHumanPlayer
                ? LogicMath.Max(baseAiSafeRadius, basePlayerSafeRadius)
                : baseAiSafeRadius;
            if (friendlyMovingTowardTarget)
                effBlastRadius += 3.0f;

            float tdx = friendlyX - targetX;
            float tdy = friendlyY - targetY;
            float tdz = friendlyZ - targetZ;
            if ((tdx * tdx + tdy * tdy + tdz * tdz) <= effBlastRadius * effBlastRadius)
                return false;

            float safeDist = LogicMath.Max(throwDist, 0.1f);
            float invDist = 1.0f / safeDist;
            float dirX = (targetX - throwerX) * invDist;
            float dirY = (targetY - throwerY) * invDist;
            float dirZ = (targetZ - throwerZ) * invDist;

            float fx = friendlyX - throwerX;
            float fy = friendlyY - throwerY;
            float fz = friendlyZ - throwerZ;
            float fProj = fx * dirX + fy * dirY + fz * dirZ;

            if (friendlyIsHumanPlayer)
            {
                if (fProj > -1.5f && fProj < throwDist + 4.0f)
                {
                    float clampedProj = LogicMath.Clamp(fProj, 0f, throwDist);
                    float dx = fx - dirX * clampedProj;
                    float dy = fy - dirY * clampedProj;
                    float dz = fz - dirZ * clampedProj;
                    if ((dx * dx + dy * dy + dz * dz) <= 5.5f * 5.5f)
                        return false;
                }
                return true;
            }

            // Close-crowd shoulder/back bounce guard (0.15m..2.5m directly in front of thrower)
            if (fProj > 0.15f && fProj <= 2.5f && LogicMath.Abs(fy) <= 2.4f)
            {
                float dx = fx - dirX * fProj;
                float dy = fy - dirY * fProj;
                float dz = fz - dirZ * fProj;
                if ((dx * dx + dy * dy + dz * dz) <= 1.85f * 1.85f)
                    return false;
            }
            else if (fProj > 2.5f && fProj < throwDist + 2.0f)
            {
                float clampedProj = LogicMath.Clamp(fProj, 0f, throwDist);
                float dx = fx - dirX * clampedProj;
                float dy = fy - dirY * clampedProj;
                float dz = fz - dirZ * clampedProj;
                if ((dx * dx + dy * dy + dz * dz) <= 3.5f * 3.5f)
                    return false;
            }

            return true;
        }

        public static float ScoreScavengeWeaponDistanceMult(
            bool isFullAuto,
            bool isManualBoltOnly,
            bool isMg,
            bool sameSideFaction)
        {
            float tierMult = isFullAuto && !isMg
                ? 0.55f
                : (isFullAuto ? 0.68f : (!isManualBoltOnly ? 0.85f : 1.35f));
            float factionMult = sameSideFaction ? 0.72f : 1.45f;
            return tierMult * factionMult;
        }

        public static bool ShouldAllowDryPrimaryFallbackWeaponPickup(
            bool needUrgentPrimary,
            bool hasUsableSmallArmsAmmo,
            bool foundAmmoSource,
            bool sameSideFaction)
        {
            if (foundAmmoSource || !needUrgentPrimary)
                return false;
            return !hasUsableSmallArmsAmmo || sameSideFaction;
        }

        public static bool ShouldBlockOptionalWeaponSwapForAmmoOrEnemyGear(
            bool needAmmo,
            bool hasUsableSmallArmsAmmo,
            bool isDryPrimaryFallback,
            bool sameSideFaction)
        {
            if (isDryPrimaryFallback)
                return false;
            if (needAmmo)
                return true;
            return !sameSideFaction && hasUsableSmallArmsAmmo;
        }

        public static bool ShouldUseOwnedRecoverLifeInCalmCover(
            int lifeTotal,
            bool isBleeding,
            bool isReloadingWithoutBolt,
            bool inAnimation,
            bool hasVisibleEnemy,
            bool inCoverOrSheltered,
            float suppression,
            float now,
            float nextAllowedTime)
        {
            return lifeTotal > 0 &&
                   lifeTotal < 80 &&
                   !isBleeding &&
                   !isReloadingWithoutBolt &&
                   !inAnimation &&
                   !hasVisibleEnemy &&
                   inCoverOrSheltered &&
                   suppression < 6.0f &&
                   now >= nextAllowedTime;
        }

        public static bool ShouldYieldBoundToAStarDetour(bool straightLineCrossesWater, float pathDivAngleDeg)
            => straightLineCrossesWater || pathDivAngleDeg > 48.0f;

        public static bool ShouldYieldBoundToAStarDetour(
            bool straightLineCrossesWater,
            float pathDivAngleDeg,
            float targetClimbDeltaY,
            bool aiHasPath)
        {
            if (straightLineCrossesWater)
                return true;

            if (aiHasPath && targetClimbDeltaY >= 6.0f)
                return pathDivAngleDeg > 28.0f;

            return pathDivAngleDeg > 48.0f;
        }

        public static bool EvaluateMedicConfidentlySafeForEnemyHeal(
            bool medicAliveAndStanding,
            bool medicBleeding,
            bool medicInVehicleOrCarrying,
            float suppression,
            bool underFireRecently,
            bool hasVisibleEnemy,
            bool hasActiveCombatEnemyNearby,
            float medicHarm,
            float patientSpotHarm,
            bool underShellingOrDangerClose,
            bool enemyPlaneOverhead,
            bool hasWoundedFriendlyNearby)
        {
            if (!medicAliveAndStanding || medicBleeding || medicInVehicleOrCarrying)
                return false;

            if (hasWoundedFriendlyNearby)
                return false;

            if (suppression >= 6.0f ||
                underFireRecently ||
                hasVisibleEnemy ||
                hasActiveCombatEnemyNearby ||
                underShellingOrDangerClose ||
                enemyPlaneOverhead)
            {
                return false;
            }

            if (medicHarm >= 0.16f || patientSpotHarm >= 0.20f)
                return false;

            return true;
        }

        public static bool ShouldAbortStalledMedicApproach(
            bool isActivelySyringing,
            float totalElapsed,
            float closeElapsed,
            float flatDistSq)
        {
            if (isActivelySyringing)
                return false;

            if (totalElapsed > 24.0f)
                return true;

            if (flatDistSq > 36.0f)
                return totalElapsed > 18.0f;

            return closeElapsed > 6.0f;
        }

        public static MedicApproachDecision EvaluateMedicApproachDecision(
            bool hasUsableSyringe,
            float flatDistSq,
            float dist3DSq,
            float vertDelta,
            float closeElapsed,
            float totalElapsed,
            bool solidBlocked,
            bool isReloading)
        {
            if (!hasUsableSyringe ||
                ShouldAbortStalledMedicApproach(isActivelySyringing: false, totalElapsed, closeElapsed, flatDistSq))
            {
                return MedicApproachDecision.AbortStalledOrNoSyringe;
            }

            if ((dist3DSq <= 1.80f * 1.80f || (flatDistSq <= 2.45f * 2.45f && closeElapsed >= 0.70f)) &&
                vertDelta <= 2.2f &&
                (!solidBlocked || flatDistSq <= 1.35f * 1.35f))
            {
                return (isReloading && closeElapsed < 3.0f)
                    ? MedicApproachDecision.WaitForReload
                    : MedicApproachDecision.TriggerSyringe;
            }

            if (flatDistSq <= 2.50f * 2.50f && vertDelta <= 1.6f && !solidBlocked)
                return MedicApproachDecision.DirectMicroStep;

            return MedicApproachDecision.PathfindApproach;
        }

        public static ShellingEscapeStatus EvaluateShellingEscapeCommitment(
            bool hasExistingEscape,
            bool stillInsideZone,
            float now,
            float escapeUntil,
            float movedDistSinceCheck,
            float stallDuration)
        {
            if (!stillInsideZone && (!hasExistingEscape || now >= escapeUntil))
                return ShellingEscapeStatus.EscapeComplete;

            if (!hasExistingEscape || now >= escapeUntil)
                return ShellingEscapeStatus.PickNewExit;

            if (stillInsideZone && movedDistSinceCheck < 1.25f && stallDuration >= 2.5f)
                return ShellingEscapeStatus.PickNewExit;

            return ShellingEscapeStatus.KeepCommitted;
        }

        public static bool ShouldDefendingSquadShiftFromShelling(
            bool isDefendingObjective,
            bool hasLowCeilingOverhead,
            int pocketHitCount,
            bool insidePocket,
            bool objectiveTickingAgainstUs = false)
        {
            if (!isDefendingObjective || hasLowCeilingOverhead || !insidePocket || objectiveTickingAgainstUs)
                return false;
            return pocketHitCount >= 2;
        }

        public static bool ShouldBlockAutoHoldFireCancel(
            bool currentlyHoldFire,
            bool setEnabled,
            bool isHumanSquad,
            bool isAiCovertHoldFireActive,
            bool playOrderAnim,
            bool playOrderVoice,
            bool syncOnline,
            bool isEnemyAwareOfSquad,
            bool anyMemberUnderDirectFireOrBleeding,
            bool hasPointBlankEnemyUnder12m)
        {
            bool isAutoAiCancel = !setEnabled && !playOrderAnim && playOrderVoice && syncOnline;
            return currentlyHoldFire &&
                   isHumanSquad &&
                   !isAiCovertHoldFireActive &&
                   isAutoAiCancel &&
                   !isEnemyAwareOfSquad &&
                   !anyMemberUnderDirectFireOrBleeding &&
                   !hasPointBlankEnemyUnder12m;
        }

        public static bool ShouldReleaseStaleMidfieldHoldOrder(
            bool isAiSquad,
            bool isDefendingObjective,
            bool isGarrisoned,
            bool isOrderDefend,
            bool hadRecentThreat,
            bool prevDirectiveWasHoldOrFallback,
            bool newDirectiveIsHoldOrFallback,
            bool hasActiveTask,
            float distToTaskMeters)
        {
            return isAiSquad &&
                   !isDefendingObjective &&
                   !isGarrisoned &&
                   isOrderDefend &&
                   !hadRecentThreat &&
                   prevDirectiveWasHoldOrFallback &&
                   !newDirectiveIsHoldOrFallback &&
                   hasActiveTask &&
                   distToTaskMeters > 28.0f;
        }

        public static ZombieRecoveryAction EvaluateZombieStallRecovery(
            bool hasPath,
            bool hasPathRequest,
            bool pathCalcLocked,
            byte priorRecoveries,
            bool hasDestinationAssigned,
            float stationarySeconds)
        {
            if (hasPathRequest)
                return ZombieRecoveryAction.None;

            if (!hasPath && !pathCalcLocked)
            {
                return (hasDestinationAssigned && (priorRecoveries >= 1 || stationarySeconds >= 15.0f))
                    ? ZombieRecoveryAction.ClearTargetAndRepathTask
                    : ZombieRecoveryAction.RepathCurrentDest;
            }

            if (stationarySeconds < 16.0f)
                return ZombieRecoveryAction.None;

            return (priorRecoveries >= 1 && hasDestinationAssigned)
                ? ZombieRecoveryAction.ClearTargetAndRepathTask
                : ZombieRecoveryAction.ForceStopAndClearStalePath;
        }

        public static bool TryComputeHumanOverPenetration(
            float impactSpeed,
            int massGrains,
            float caliberMm,
            int mmPenetration,
            bool isHighCaliber,
            bool isLimb,
            bool isHelmet,
            float bodyDepthMeters,
            out float exitSpeed,
            out float deflectionRad)
        {
            exitSpeed = 0f;
            deflectionRad = 0f;

            float impactKE = massGrains > 0
                ? (0.5f * impactSpeed * impactSpeed * (massGrains * 6.48e-5f))
                : 0f;

            bool isHeavyCal = isHighCaliber || caliberMm >= 11.0f || mmPenetration >= 14;
            if (isHelmet)
            {
                if (!isHeavyCal || impactSpeed < 620f || (massGrains > 0 && impactKE < 8000f))
                    return false;
            }
            else if (isLimb)
            {
                if (impactSpeed < 420f || mmPenetration < 2 || (massGrains > 0 && impactKE < 1150f))
                    return false;
            }
            else
            {
                if (impactSpeed < 520f || mmPenetration < 2 || (massGrains > 0 && impactKE < 1800f))
                    return false;
            }

            float maxBodyDepth = isHeavyCal ? 1.05f : (isLimb ? 0.55f : 0.72f);
            if (bodyDepthMeters <= 0.01f || bodyDepthMeters > maxBodyDepth)
                return false;

            float depthRatio = LogicMath.Clamp01(bodyDepthMeters / maxBodyDepth);
            float retention;
            if (isHeavyCal)
            {
                retention = LogicMath.Lerp(0.84f, 0.70f, depthRatio);
                if (isHelmet)
                    retention *= 0.90f;
            }
            else if (isLimb)
            {
                retention = LogicMath.Lerp(0.76f, 0.60f, depthRatio);
            }
            else
            {
                retention = LogicMath.Lerp(0.62f, 0.46f, depthRatio);
            }

            exitSpeed = impactSpeed * retention;
            if (exitSpeed < 180f)
                return false;

            deflectionRad = isHeavyCal ? 0.015f : (isLimb ? 0.030f : 0.048f);
            return true;
        }

        public static void EvaluateArmorImpactModifiers(
            bool targetIsAir,
            bool coverDestroyedOrDisabled,
            bool isHeOrFlak,
            float caliberMm,
            int mmPenetration,
            float basePlateArmor,
            bool isAirOrTopAttack,
            bool nearAirCrew,
            float obliquityDeg,
            out float effectiveArmorMm,
            out float effectiveObliquityDeg,
            out bool modifiedArmor,
            out bool modifiedCrewSpall,
            out float crewSpallMult,
            out float crewSpallMaxDamage,
            out bool blockedAirMgHit)
        {
            effectiveArmorMm = basePlateArmor;
            effectiveObliquityDeg = obliquityDeg;
            modifiedArmor = false;
            modifiedCrewSpall = false;
            crewSpallMult = 1.0f;
            crewSpallMaxDamage = 9999f;
            blockedAirMgHit = false;

            // Case 1: Intact airplane fuselage hit by small-arms or heavy machine gun (< 18mm, non-HE, non-Flak).
            if (targetIsAir)
            {
                if (!coverDestroyedOrDisabled && !isHeOrFlak && caliberMm < 18f)
                {
                    if (caliberMm >= 12.5f && nearAirCrew)
                    {
                        modifiedCrewSpall = true;
                        crewSpallMult = 0.28f;
                        crewSpallMaxDamage = 34.0f;
                    }
                    else
                    {
                        modifiedCrewSpall = true;
                        crewSpallMult = 0.0f;
                        crewSpallMaxDamage = 0.0f;
                        blockedAirMgHit = true;
                    }
                }
                return;
            }

            // Case 2: Ground vehicle / tank hit by an aircraft AP weapon or steep top-down dive attack.
            if (mmPenetration >= 12 && basePlateArmor > 8f && isAirOrTopAttack)
            {
                modifiedArmor = true;
                if (effectiveObliquityDeg > 15.0f)
                    effectiveObliquityDeg = 15.0f;
                effectiveArmorMm = LogicMath.Max(8.0f, basePlateArmor * 0.45f);
            }

            // Case 3: Solid kinetic AP spall scaling inside armored ground vehicles (>= 8mm hull/turret armor).
            if (!coverDestroyedOrDisabled && !isHeOrFlak && basePlateArmor >= 8.0f)
            {
                if (caliberMm < 25.0f)
                {
                    modifiedCrewSpall = true;
                    crewSpallMult = 0.40f;
                    crewSpallMaxDamage = 45.0f;
                }
                else if (caliberMm < 58.0f)
                {
                    modifiedCrewSpall = true;
                    crewSpallMult = 0.72f;
                    crewSpallMaxDamage = 95.0f;
                }
            }
        }

        public static int ClampOverrideReloadAmmo(int overrideLoadedAmmo, int chamberCapacity, int currentChamberAmmo)
        {
            if (overrideLoadedAmmo <= 0 || chamberCapacity <= 0)
                return overrideLoadedAmmo;

            int cur = currentChamberAmmo > 0 ? currentChamberAmmo : 0;
            int maxFree = chamberCapacity - cur;
            if (maxFree < 0)
                maxFree = 0;
            return overrideLoadedAmmo > maxFree ? maxFree : overrideLoadedAmmo;
        }

        public static int SelectBloodMaterialTargetQueue(
            string materialOrRendererName,
            string shaderName,
            bool isGroundDecalOrPool)
        {
            if (isGroundDecalOrPool)
                return 2910;

            if (!string.IsNullOrEmpty(shaderName) &&
                (shaderName.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 shaderName.IndexOf("BloodSprayPatch", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return 2910;
            }

            if (!string.IsNullOrEmpty(materialOrRendererName) &&
                (materialOrRendererName.IndexOf("BloodLeftover", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 materialOrRendererName.IndexOf("bloodpool", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 materialOrRendererName.IndexOf("blood_puddle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 materialOrRendererName.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return 2910;
            }

            return 2950;
        }

        public static bool ShouldAllowDefenderTacticalSmoke(
            bool isDefendingPosition,
            bool isRetreatingOrFallback,
            bool isBleedingExposedNoCover,
            bool isScreeningCasualtyOrMedic,
            bool isUncounterableCloseArmor,
            bool isCoveringOpenCrossingToObjective)
        {
            if (!isDefendingPosition)
                return true;

            return isRetreatingOrFallback ||
                   isBleedingExposedNoCover ||
                   isScreeningCasualtyOrMedic ||
                   isUncounterableCloseArmor ||
                   isCoveringOpenCrossingToObjective;
        }

        public static bool IsSoldierDefendingPositionForSmoke(
            bool isAsymmetricDefender,
            bool isOrderDefend,
            bool isHumanPlayerInSquad,
            bool isGarrisonAssigned,
            bool hasBoard,
            bool hasActiveObjectiveTask,
            bool isDefendingObjective,
            float distSqToObjective,
            float defendedRadiusMeters = 48.0f)
        {
            float radSq = defendedRadiusMeters * defendedRadiusMeters;
            bool nearObjective = !hasActiveObjectiveTask || distSqToObjective <= radSq;

            if (isGarrisonAssigned)
                return nearObjective;

            if (hasBoard && hasActiveObjectiveTask)
                return isDefendingObjective && nearObjective;

            if (isOrderDefend && isHumanPlayerInSquad)
                return true;

            return isAsymmetricDefender && nearObjective;
        }

        public static float GetMaxTacticalSmokeThreatDist(bool isDefendingObjective, bool isInCover)
        {
            return (!isDefendingObjective && !isInCover) ? 220.0f : 95.0f;
        }

        public static bool WouldSmokePointBlindFriendlyPosition(
            float posX, float posY, float posZ,
            float fwdX, float fwdZ,
            bool hasDirectionalCone,
            float landX, float landY, float landZ,
            float threatX, float threatZ,
            float directBlanketRadius,
            float forwardLaneMaxDist,
            float forwardLaneHalfWidth,
            float maxHeightDelta = 6.5f)
        {
            if (LogicMath.Abs(landY - posY) > maxHeightDelta)
                return false;

            float dx = landX - posX;
            float dz = landZ - posZ;
            float distSq = dx * dx + dz * dz;
            if (directBlanketRadius > 0f && distSq <= directBlanketRadius * directBlanketRadius)
                return true;

            if (forwardLaneMaxDist > 0f && forwardLaneHalfWidth > 0f)
            {
                float halfW2 = forwardLaneHalfWidth * forwardLaneHalfWidth;
                if (hasDirectionalCone)
                {
                    float fwdSq = fwdX * fwdX + fwdZ * fwdZ;
                    if (fwdSq > 0.0001f)
                    {
                        float invFwd = 1.0f / LogicMath.Sqrt(fwdSq);
                        float fnx = fwdX * invFwd;
                        float fnz = fwdZ * invFwd;
                        float along = dx * fnx + dz * fnz;
                        if (along >= 0f && along <= forwardLaneMaxDist)
                        {
                            float perpSq = distSq - along * along;
                            if (perpSq <= halfW2)
                                return true;
                        }
                    }
                }

                float tDx = threatX - posX;
                float tDz = threatZ - posZ;
                float tSq = tDx * tDx + tDz * tDz;
                if (tSq >= 9.0f)
                {
                    float tDist = LogicMath.Sqrt(tSq);
                    float invT = 1.0f / tDist;
                    float tnx = tDx * invT;
                    float tnz = tDz * invT;
                    float tAlong = dx * tnx + dz * tnz;
                    float maxCheck = LogicMath.Min(forwardLaneMaxDist, tDist * 0.60f);
                    if (tAlong >= 0f && tAlong <= maxCheck)
                    {
                        float tPerpSq = distSq - tAlong * tAlong;
                        if (tPerpSq <= halfW2)
                            return true;
                    }
                }
            }

            return false;
        }

        public static bool ComputeCrossingSmokeIntercept(
            float myX, float myY, float myZ,
            float crossingMidX, float crossingMidY, float crossingMidZ,
            float threatX, float threatY, float threatZ,
            float maxThrowRange,
            bool isDefensive,
            bool friendlyMgFireLaneClear,
            out float landX, out float landY, out float landZ)
        {
            landX = 0f;
            landY = 0f;
            landZ = 0f;

            if (friendlyMgFireLaneClear || maxThrowRange < 4.0f)
                return false;

            float tDx = threatX - myX;
            float tDz = threatZ - myZ;
            float tFlatSq = tDx * tDx + tDz * tDz;
            if (tFlatSq < 4.0f || tFlatSq > 95.0f * 95.0f)
                return false;

            float cDx = crossingMidX - myX;
            float cDz = crossingMidZ - myZ;
            bool hasCrossingAnchor = (cDx * cDx + cDz * cDz) > 2.5f * 2.5f;

            float aimX;
            float aimY;
            float aimZ;
            if (hasCrossingAnchor)
            {
                float fracTowardThreat = isDefensive ? 0.30f : 0.42f;
                aimX = LogicMath.Lerp(crossingMidX, threatX, fracTowardThreat);
                aimY = LogicMath.Lerp(crossingMidY, threatY, fracTowardThreat);
                aimZ = LogicMath.Lerp(crossingMidZ, threatZ, fracTowardThreat);
            }
            else
            {
                float distToThreat = LogicMath.Sqrt(tFlatSq);
                float minD = isDefensive ? 5.0f : (distToThreat >= 22.0f ? 10.0f : 8.0f);
                float maxD = isDefensive ? LogicMath.Min(maxThrowRange * 0.72f, 14.0f) : maxThrowRange * 0.88f;
                if (maxD < minD)
                    maxD = minD;
                float fracDist = distToThreat * (isDefensive ? 0.45f : 0.65f);
                float clampedD = LogicMath.Clamp(fracDist, minD, maxD);
                float inv = 1.0f / distToThreat;
                aimX = myX + tDx * inv * clampedD;
                aimY = myY + LogicMath.Clamp((threatY - myY) * (clampedD * inv), -2.5f, 1.2f);
                aimZ = myZ + tDz * inv * clampedD;
            }

            float dirX = aimX - myX;
            float dirZ = aimZ - myZ;
            float aimFlatSq = dirX * dirX + dirZ * dirZ;
            if (aimFlatSq < 1.0f)
            {
                dirX = tDx;
                dirZ = tDz;
                aimFlatSq = tFlatSq;
                aimY = threatY;
            }

            float aimFlat = LogicMath.Sqrt(aimFlatSq);
            float throwMin = 5.0f;
            float throwMax = isDefensive ? LogicMath.Min(maxThrowRange * 0.72f, 14.0f) : maxThrowRange * 0.88f;
            if (throwMax < throwMin)
                throwMax = throwMin;
            float finalDist = LogicMath.Clamp(aimFlat, throwMin, throwMax);
            float scale = finalDist / aimFlat;

            landX = myX + dirX * scale;
            landZ = myZ + dirZ * scale;
            landY = myY + LogicMath.Clamp((aimY - myY) * LogicMath.Min(1.0f, scale), -2.5f, 1.2f);
            return true;
        }

        public static bool EvaluateBlindRoomFragEligibility(
            float elapsedSinceSeenSec,
            float distToOpeningMeters,
            bool targetWasInfantry,
            bool hasIndoorRoomOpening,
            float now,
            float squadNextBlindFragTime,
            int deterministicHashMod100)
        {
            if (!targetWasInfantry || !hasIndoorRoomOpening)
                return false;
            if (elapsedSinceSeenSec < 0.6f || elapsedSinceSeenSec > 6.0f)
                return false;
            if (distToOpeningMeters < 6.5f || distToOpeningMeters > 18.0f)
                return false;
            if (squadNextBlindFragTime > 0f && now < squadNextBlindFragTime)
                return false;
            return deterministicHashMod100 >= 0 && deterministicHashMod100 < 18;
        }

        public static void ComputeBlindFragDispersionOffset(int seed, out float offsetX, out float offsetZ)
        {
            int bx = seed & 255;
            int bz = (seed >> 8) & 255;
            offsetX = ((bx / 255.0f) * 1.2f) - 0.6f;
            offsetZ = ((bz / 255.0f) * 1.2f) - 0.6f;
        }

        public static float ComputeLethalGrenadeScatterRadius(float flatDist, float vetScale, float suppression)
        {
            float clampedDist = flatDist > 8.5f ? (flatDist - 8.5f) : 0f;
            float baseRad = 1.35f + clampedDist * 0.10f;
            float vetMult = LogicMath.Clamp(vetScale, 0.65f, 1.0f);
            float suppMult = 1.0f + LogicMath.Clamp01(suppression / 80.0f) * 0.25f;
            return LogicMath.Clamp(baseRad * vetMult * suppMult, 0.90f, 4.20f);
        }

        public static bool ShouldTrackLiveGrenadeTargetAtRelease(bool isFixedBlindPoint, bool isVehicle, bool throwerStillSeesTarget)
        {
            return !isFixedBlindPoint && !isVehicle && throwerStillSeesTarget;
        }

        public static bool ShouldCancelAttackOnSurrenderingEnemy(
            bool targetHasSurrendered,
            float now,
            float surrenderedSinceTime,
            float reactionDelaySec = 0.35f)
        {
            if (!targetHasSurrendered)
                return false;
            if (surrenderedSinceTime <= 0f || now < surrenderedSinceTime)
                return true;
            return (now - surrenderedSinceTime) >= reactionDelaySec;
        }

        /// <summary>
        /// Determines whether <c>Soldier.&lt;MeleeDamageCR&gt;.MoveNext</c> is entering the melee damage
        /// impact tick on both Steam Public (<c>d__492</c>, state 1) and 12/31 publicbeta (<c>d__523</c>,
        /// state 2 for unlocked swings, or state 1 once the lock-on windup finishes at <c>now &gt;= hitTime</c>).
        /// </summary>
        public static bool ShouldRunMeleeDamageImpactHook(
            int curState,
            bool hasBetaLockOnStateMachine,
            bool hasLockedOnCollider,
            float now,
            float hitTime)
        {
            if (!hasBetaLockOnStateMachine)
                return curState == 1;
            if (curState == 2)
                return true;
            if (curState == 1)
                return !hasLockedOnCollider || now >= hitTime;
            return false;
        }

        public static byte ClassifyBotDeathCause(
            bool hasExplosionContext,
            bool explosionIsArtillery,
            string explosionWeaponName,
            bool attackerOnVehicle,
            bool isFireWeaponOrBullet,
            bool isHeOrFlakBullet,
            float caliberMm,
            bool attackerIsMg)
        {
            if (hasExplosionContext)
            {
                if (isFireWeaponOrBullet)
                    return (byte)BotDeathCauseKind.FireWp;
                if (explosionIsArtillery)
                    return (byte)BotDeathCauseKind.Artillery;
                if (!string.IsNullOrEmpty(explosionWeaponName))
                {
                    if (explosionWeaponName.IndexOf("Artillery", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Mortar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Barrage", StringComparison.OrdinalIgnoreCase) >= 0)
                        return (byte)BotDeathCauseKind.Artillery;
                    if (explosionWeaponName.IndexOf("Grenade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Satchel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Mine", StringComparison.OrdinalIgnoreCase) >= 0)
                        return (byte)BotDeathCauseKind.Grenade;
                    if (explosionWeaponName.IndexOf("Fire", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Flame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Incendiary", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("WP", StringComparison.OrdinalIgnoreCase) >= 0)
                        return (byte)BotDeathCauseKind.FireWp;
                    if (explosionWeaponName.IndexOf("HE Shell", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Vehicle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        explosionWeaponName.IndexOf("Tank", StringComparison.OrdinalIgnoreCase) >= 0)
                        return (byte)BotDeathCauseKind.TankHe;
                }
                return attackerOnVehicle ? (byte)BotDeathCauseKind.TankHe : (byte)BotDeathCauseKind.Grenade;
            }

            if (isFireWeaponOrBullet)
                return (byte)BotDeathCauseKind.FireWp;

            if (attackerOnVehicle)
            {
                if (isHeOrFlakBullet || caliberMm >= 20f)
                    return (byte)BotDeathCauseKind.TankHe;
                return (byte)BotDeathCauseKind.TankCoax;
            }

            if (isHeOrFlakBullet || caliberMm >= 20f)
                return (byte)BotDeathCauseKind.Grenade;

            if (attackerIsMg)
                return (byte)BotDeathCauseKind.Mg;

            return (byte)BotDeathCauseKind.SmallArms;
        }

        public static string GetBotDeathCauseName(byte code)
        {
            switch ((BotDeathCauseKind)code)
            {
                case BotDeathCauseKind.SmallArms: return "small_arms";
                case BotDeathCauseKind.Mg: return "mg";
                case BotDeathCauseKind.Grenade: return "grenade";
                case BotDeathCauseKind.Artillery: return "artillery";
                case BotDeathCauseKind.TankHe: return "tank_he";
                case BotDeathCauseKind.TankCoax: return "tank_coax";
                case BotDeathCauseKind.FireWp: return "fire_wp";
                case BotDeathCauseKind.Bleedout: return "bleedout";
                case BotDeathCauseKind.Roadkill: return "roadkill";
                default: return "other";
            }
        }
    }

    public enum BotDeathCauseKind : byte
    {
        Other = 0,
        SmallArms = 1,
        Mg = 2,
        Grenade = 3,
        Artillery = 4,
        TankHe = 5,
        TankCoax = 6,
        FireWp = 7,
        Bleedout = 8,
        Roadkill = 9
    }

    public static partial class CombatAndSupportPolicy
    {
        /// <summary>
        /// Verifies a direct chest impact landed on the rear hemisphere of a soldier's torso
        /// (horizontal dot product &lt; -0.10 against victim facing forward).
        /// </summary>
        public static bool IsRearChestFlamethrowerHit(
            bool isChestBodyPart,
            float hitMinusChestX,
            float hitMinusChestZ,
            float victimFwdX,
            float victimFwdZ)
        {
            if (!isChestBodyPart)
                return false;

            float hitLenSq = hitMinusChestX * hitMinusChestX + hitMinusChestZ * hitMinusChestZ;
            float fwdLenSq = victimFwdX * victimFwdX + victimFwdZ * victimFwdZ;
            if (hitLenSq < 1e-4f || fwdLenSq < 1e-4f)
                return false;

            float dot = (hitMinusChestX * victimFwdX + hitMinusChestZ * victimFwdZ) /
                        (float)Math.Sqrt(hitLenSq * fwdLenSq);
            return dot < -0.10f;
        }

        /// <summary>
        /// Grounded WWII flamethrower backpack ignition odds weighted by projectile type.
        /// Standard rifle/SMG ball rarely sparks thickened fuel; tracers, heavy MG (>=12.7mm),
        /// fire/incendiary, and HE/explosives ignite reliably.
        /// </summary>
        public static float ComputeFlamethrowerTankIgnitionChance(
            bool isFireOrIncendiary,
            bool isHeOrExplosive,
            bool isTracer,
            float caliberMm)
        {
            if (isFireOrIncendiary || isHeOrExplosive)
                return 0.90f;

            bool isHeavy = caliberMm >= 12.7f;
            if (isTracer && isHeavy)
                return 0.75f;
            if (isTracer || isHeavy)
                return 0.65f;

            return 0.12f;
        }

        public static bool ShouldIgniteFlamethrowerTank(
            bool featureEnabled,
            bool vanillaPvpMode,
            bool isFlamethrowerCarrier,
            bool alreadyRuptured,
            bool isRearChestHit,
            bool isFireOrIncendiary,
            bool isHeOrExplosive,
            bool isTracer,
            float caliberMm,
            float roll01)
        {
            if (!featureEnabled || vanillaPvpMode || !isFlamethrowerCarrier || alreadyRuptured || !isRearChestHit)
                return false;

            float chance = ComputeFlamethrowerTankIgnitionChance(isFireOrIncendiary, isHeOrExplosive, isTracer, caliberMm);
            return roll01 < chance;
        }

        /// <summary>
        /// Breaks point-blank melee deadlocks when a height-gate or animation stall prevents swinging
        /// for 1.8s while the bot still holds a loaded firearm.
        /// </summary>
        public static bool ShouldAbortStalledMeleeEngagement(
            float meleeEnteredAt,
            float lastMeleeSwingTime,
            float now,
            bool hasLoadedFirearm)
        {
            return hasLoadedFirearm &&
                   meleeEnteredAt > 0f &&
                   now >= meleeEnteredAt &&
                   (now - meleeEnteredAt) >= 1.8f &&
                   (lastMeleeSwingTime < meleeEnteredAt || (now - lastMeleeSwingTime) >= 1.8f);
        }

        /// <summary>
        /// Permits urgent AT weapon scavenging against an active armor threat, allowing Squad Leaders
        /// to grab AT strictly in small (<=3 alive) squads that have no usable AT capability.
        /// </summary>
        public static bool ShouldAllowUrgentAtScavenge(
            bool hasAtCap,
            bool armorThreatPresent,
            bool isSquadLeader,
            int squadAliveCount,
            bool squadHasAt,
            bool isRadioman,
            bool isMedic,
            bool isBleeding,
            bool inPointBlankMelee,
            float suppression)
        {
            return !hasAtCap &&
                   armorThreatPresent &&
                   !isBleeding &&
                   !inPointBlankMelee &&
                   !isRadioman &&
                   !isMedic &&
                   suppression < 22.0f &&
                   (!isSquadLeader || (!squadHasAt && squadAliveCount <= 3));
        }

        /// <summary>
        /// Uses actual gunfire suppression harm instead of the synthetic 0.65 IsEvadingArmor floor
        /// when deciding whether a bot behind cover can safely step out to pick up an AT weapon.
        /// </summary>
        public static float ComputeScavengeExposureHarm(
            float suppression,
            float rawHarmNow,
            bool uncounterableArmorClose)
        {
            return uncounterableArmorClose
                ? LogicMath.Clamp01(suppression / 68.0f)
                : rawHarmNow;
        }
    }
}
