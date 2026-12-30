using System;

namespace EasyRed2HumanAI.Logic
{
    public enum EscortDoctrineKind : byte
    {
        Standard = 0,
        GermanyBlitzkrieg = 1,
        UssrRelentlessSmg = 2,
        JapanLastStandBanzai = 3
    }

    public enum ArmorShellKind : byte
    {
        Other = 0,
        AP = 1,
        APHE = 2,
        HEAT = 3
    }

    public enum AtWeaponSwitchAction : byte
    {
        FallthroughToVanilla = 0,
        HoldSlot0AndFinalize = 1,
        SwitchToSlotAndFinalize = 2
    }

    public struct AtWeaponSelectionDecision
    {
        public AtWeaponSwitchAction Action;
        public int TargetSlot;
        public bool ShouldRefillSlot0;
        public bool EnemyIsInRange;
    }

    public enum PlayerRepairOrderDispatch : byte
    {
        RunVanilla = 0,
        FallbackAssignLocalAiMechanic = 1,
        RelayToCoopHost = 2
    }

    public enum PlayerTankLeaveAction : byte
    {
        NormalLeave = 0,
        AutoRouteMechanicRepairAndShelterCrew = 1,
        AbandonShipShelterWithPlayer = 2
    }

    /// <summary>
    /// Pure anti-tank weapon selection, escort pacing, repair/remount/amphibious hold,
    /// armor standoff slot/band, turret shell scoring, MG sweep, indirect fire-mission,
    /// and emplacement staffing priority policies (zero engine dependencies).
    /// </summary>
    public static class VehicleAndTurretPolicy
    {
        public const float UnreachableEmplacementShoutRadius = 32.0f;

        public static AtWeaponSelectionDecision DecideAtWeaponSelection(
            bool hasTarget,
            bool targetIsArmoredVehicle,
            float dist,
            bool g0IsAt,
            bool g0HasAmmo,
            float g0DamageRange,
            int stowedAtSlot,
            float stowedAtDamageRange,
            int stowedNonAtSlot,
            float stowedNonAtDamageRange,
            bool hasCloseInfantryThreat = false,
            float closeInfantryDist = 999f,
            bool swapCooldownActive = false)
        {
            if (hasTarget && targetIsArmoredVehicle)
            {
                float activeAtRange = (g0IsAt && g0HasAmmo) ? g0DamageRange : stowedAtDamageRange;
                float optimalAtRange = activeAtRange > 0.5f ? LogicMath.Clamp(activeAtRange * 0.72f, 24.0f, 52.0f) : 35.0f;
                if (hasCloseInfantryThreat && closeInfantryDist <= 18.0f && dist > optimalAtRange)
                {
                    if (g0IsAt && stowedNonAtSlot >= 1)
                    {
                        return new AtWeaponSelectionDecision
                        {
                            Action = AtWeaponSwitchAction.SwitchToSlotAndFinalize,
                            TargetSlot = stowedNonAtSlot,
                            ShouldRefillSlot0 = false,
                            EnemyIsInRange = dist <= stowedNonAtDamageRange
                        };
                    }

                    if (!g0IsAt && g0HasAmmo)
                    {
                        return new AtWeaponSelectionDecision
                        {
                            Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                            TargetSlot = 0,
                            ShouldRefillSlot0 = true,
                            EnemyIsInRange = dist <= g0DamageRange
                        };
                    }
                }

                if (dist <= 125.0f)
                {
                    if (g0IsAt && g0HasAmmo)
                    {
                        return new AtWeaponSelectionDecision
                        {
                            Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                            TargetSlot = 0,
                            ShouldRefillSlot0 = true,
                            EnemyIsInRange = dist <= g0DamageRange
                        };
                    }

                    if (stowedAtSlot >= 1 && dist <= LogicMath.Max(65.0f, stowedAtDamageRange + 20.0f))
                    {
                        if (!swapCooldownActive || !g0HasAmmo)
                        {
                            return new AtWeaponSelectionDecision
                            {
                                Action = AtWeaponSwitchAction.SwitchToSlotAndFinalize,
                                TargetSlot = stowedAtSlot,
                                ShouldRefillSlot0 = false,
                                EnemyIsInRange = dist <= stowedAtDamageRange
                            };
                        }

                        return new AtWeaponSelectionDecision
                        {
                            Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                            TargetSlot = 0,
                            ShouldRefillSlot0 = true,
                            EnemyIsInRange = dist <= g0DamageRange
                        };
                    }
                }

                if (!g0IsAt && stowedAtSlot >= 1 && g0HasAmmo)
                {
                    return new AtWeaponSelectionDecision
                    {
                        Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                        TargetSlot = 0,
                        ShouldRefillSlot0 = true,
                        EnemyIsInRange = dist <= g0DamageRange
                    };
                }

                return new AtWeaponSelectionDecision { Action = AtWeaponSwitchAction.FallthroughToVanilla };
            }

            if (g0IsAt)
            {
                if (stowedNonAtSlot >= 1)
                {
                    if (!swapCooldownActive || !g0HasAmmo || (hasCloseInfantryThreat && closeInfantryDist <= 18.0f))
                    {
                        return new AtWeaponSelectionDecision
                        {
                            Action = AtWeaponSwitchAction.SwitchToSlotAndFinalize,
                            TargetSlot = stowedNonAtSlot,
                            ShouldRefillSlot0 = false,
                            EnemyIsInRange = hasTarget && dist <= stowedNonAtDamageRange
                        };
                    }

                    return new AtWeaponSelectionDecision
                    {
                        Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                        TargetSlot = 0,
                        ShouldRefillSlot0 = hasTarget,
                        EnemyIsInRange = hasTarget && dist <= g0DamageRange
                    };
                }

                if (g0HasAmmo)
                {
                    return new AtWeaponSelectionDecision
                    {
                        Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                        TargetSlot = 0,
                        ShouldRefillSlot0 = hasTarget,
                        EnemyIsInRange = hasTarget && dist <= g0DamageRange
                    };
                }
            }
            else if (stowedAtSlot >= 1 && g0HasAmmo)
            {
                return new AtWeaponSelectionDecision
                {
                    Action = AtWeaponSwitchAction.HoldSlot0AndFinalize,
                    TargetSlot = 0,
                    ShouldRefillSlot0 = hasTarget,
                    EnemyIsInRange = hasTarget && dist <= g0DamageRange
                };
            }

            return new AtWeaponSelectionDecision { Action = AtWeaponSwitchAction.FallthroughToVanilla };
        }

        /// <summary>
        /// Locks out repeated <c>SwitchTo</c> calls while vanilla's async <c>SwitchToCR</c> coroutine
        /// is still equipping the target weapon slot.
        /// </summary>
        public static bool ShouldHoldPendingWeaponSwitch(
            float now,
            float pendingUntil,
            bool currentSlot0IsAt,
            bool pendingSwitchToAt)
        {
            return now < pendingUntil && currentSlot0IsAt != pendingSwitchToAt;
        }

        /// <summary>
        /// Prevents rapid AT-to-rifle ping-pong swaps within a short cooldown window unless the held
        /// weapon is out of ammo or an emergency CQB bypass is active.
        /// </summary>
        public static bool ShouldBlockAtSwapLoop(
            float now,
            float atSwapCooldownUntil,
            bool curIsAt,
            bool targetIsAt,
            bool curHasAmmo,
            bool emergencyBypass = false)
        {
            return curIsAt != targetIsAt && curHasAmmo && !emergencyBypass && now < atSwapCooldownUntil;
        }

        /// <summary>
        /// Holds an AT specialist on their committed launcher/target until they fire or abort
        /// strictly for point-blank infantry (<c>&lt;= 18m</c>) or loss/exhaustion of armor/AT ammo.
        /// </summary>
        public static bool ShouldHoldAtCommitWindow(
            float now,
            float atCommitUntil,
            bool holdingAtWithAmmo,
            bool armorStillValidAndInRange,
            bool hasCloseInfantryThreat,
            float closeInfantryDist)
        {
            if (now >= atCommitUntil || !holdingAtWithAmmo || !armorStillValidAndInRange)
                return false;

            return !hasCloseInfantryThreat || closeInfantryDist > 18.0f;
        }

        /// <summary>
        /// Identifies genuinely indirect-fire artillery/mortars without misclassifying low-RPM direct-fire
        /// tank cannons, assault guns, or field guns whose native <c>TurretGun.IsArtillery()</c> returns true.
        /// </summary>
        public static bool IsTrueIndirectFireWeapon(
            bool turretIsUpIndirectFire,
            bool vehicleIsSelfPropelledArtillery,
            bool hasActiveIndirectRadioRequest = false)
        {
            return turretIsUpIndirectFire || vehicleIsSelfPropelledArtillery || hasActiveIndirectRadioRequest;
        }

        /// <summary>
        /// Determines whether a turret gun with configured ammo slots has exhausted all loaded,
        /// stored, and vehicle-inventory ammunition across all bullet types (including MG belts).
        /// </summary>
        public static bool IsTurretGunOutOfAmmoForResupply(
            bool isTurretGun,
            bool hasConfiguredAmmoSlots,
            bool hasLoadedOrStoredAmmo,
            bool hasInventoryAmmo)
        {
            return isTurretGun && hasConfiguredAmmoSlots && !hasLoadedOrStoredAmmo && !hasInventoryAmmo;
        }

        /// <summary>
        /// Computes danger-close blast standoff radius around a turret's target point; exempts smoke
        /// shells completely while tightening AI direct-fire HE envelopes without weakening player safety.
        /// </summary>
        public static float ComputeTurretDangerCloseBlastRadius(
            bool isIndirectOrArtillery,
            bool isExplosive,
            bool isSmoke,
            float caliberMm,
            float explosionRadius,
            bool targetIsPlayer)
        {
            if (isSmoke)
                return 0f;
            if (isIndirectOrArtillery)
                return targetIsPlayer ? 32.0f : 26.0f;
            if (!isExplosive)
                return 0f;

            float aiRadius;
            if (caliberMm >= 70.0f || explosionRadius >= 4.5f)
                aiRadius = explosionRadius > 0.1f ? LogicMath.Clamp(explosionRadius * 1.15f, 6.0f, 9.5f) : 8.5f;
            else if (caliberMm >= 37.0f || explosionRadius >= 2.0f)
                aiRadius = explosionRadius > 0.1f ? LogicMath.Clamp(explosionRadius * 1.15f, 4.0f, 6.0f) : 5.0f;
            else
                aiRadius = explosionRadius > 0.1f ? LogicMath.Clamp(explosionRadius * 1.10f, 2.5f, 4.0f) : 3.2f;

            return targetIsPlayer ? (aiRadius + 5.0f) : aiRadius;
        }

        /// <summary>
        /// Evaluates whether a direct-fire turret trajectory intersects a friendly soldier's safety
        /// corridor while allowing overhead clearance over friendly trenches and tight AP lanes.
        /// </summary>
        public static bool IsTurretDirectFireCorridorBlocked(
            bool isPlayer,
            bool isExplosive,
            bool isPrecisionApCannon,
            float along,
            float maxCheckDist,
            float fireDirY,
            float rayY,
            float friendBaseY,
            float friendHeadY,
            float minPerp3D,
            float flatPerp2D,
            float angleDeg,
            float baseConeDeg)
        {
            float effectiveMaxDist = (!isPlayer && isPrecisionApCannon)
                ? LogicMath.Min(maxCheckDist, 120.0f)
                : maxCheckDist;
            if (along <= 0.4f || along > effectiveMaxDist || (fireDirY >= 0.22f && along > 4.0f))
                return false;

            float aboveHead = rayY - friendHeadY;
            float safeOverhead = isPlayer
                ? (isExplosive ? 2.10f : 1.35f)
                : (isExplosive ? 1.15f : 0.65f);
            if (aboveHead >= safeOverhead)
                return false;

            bool insideBodyBand = rayY >= (friendBaseY - 0.35f) &&
                                  rayY <= (friendHeadY + (isExplosive ? 0.85f : 0.35f));
            float effPerp = insideBodyBand ? LogicMath.Min(minPerp3D, flatPerp2D) : minPerp3D;

            float corridorRadius;
            float maxConePerp;
            float coneDeg;
            if (isPlayer)
            {
                corridorRadius = isExplosive ? 3.4f : 1.15f;
                maxConePerp = isExplosive ? 4.2f : 2.4f;
                coneDeg = LogicMath.Max(baseConeDeg, isExplosive ? 8.0f : 6.0f);
            }
            else if (isExplosive)
            {
                corridorRadius = 2.0f;
                maxConePerp = 2.6f;
                coneDeg = LogicMath.Max(baseConeDeg, 5.0f);
            }
            else if (isPrecisionApCannon)
            {
                corridorRadius = 0.60f;
                maxConePerp = 0.90f;
                coneDeg = 2.2f;
            }
            else
            {
                corridorRadius = 0.75f;
                maxConePerp = 1.40f;
                coneDeg = LogicMath.Max(baseConeDeg, 4.0f);
            }

            return effPerp <= corridorRadius || (effPerp <= maxConePerp && angleDeg <= coneDeg);
        }

        public static float ComputeInfantryEscortTankSpeedCapKmh(
            int trailingFriendlyCount,
            bool hasEnemyNearby,
            EscortDoctrineKind doctrine)
        {
            if (trailingFriendlyCount < 2)
                return 0f;
            if (doctrine == EscortDoctrineKind.JapanLastStandBanzai)
                return 0f;
            if (doctrine == EscortDoctrineKind.GermanyBlitzkrieg)
                return trailingFriendlyCount >= 3 ? (hasEnemyNearby ? 11.0f : 13.5f) : 0f;
            if (doctrine == EscortDoctrineKind.UssrRelentlessSmg)
                return hasEnemyNearby ? 10.0f : 12.5f;
            return hasEnemyNearby ? 7.5f : 9.5f;
        }

        public static float ComputeCombinedArmsCatchupTankSpeedCapKmh(
            int closeTrailingCount,
            int midTrailingCount,
            bool hasEnemyNearby,
            bool approachingUnheldObjective,
            EscortDoctrineKind doctrine)
        {
            float closeCap = ComputeInfantryEscortTankSpeedCapKmh(closeTrailingCount, hasEnemyNearby, doctrine);
            if (closeCap > 0f)
                return closeCap;
            if (doctrine == EscortDoctrineKind.JapanLastStandBanzai || !approachingUnheldObjective)
                return 0f;
            if (closeTrailingCount + midTrailingCount < 2)
                return 0f;
            if (doctrine == EscortDoctrineKind.GermanyBlitzkrieg)
                return hasEnemyNearby ? 12.0f : 14.5f;
            return hasEnemyNearby ? 10.5f : 13.0f;
        }

        public static bool ShouldTriggerWheelOrTrackRepair(
            bool vanillaCanBeRepaired,
            bool vehicleIsActive,
            bool hasFlatWheel,
            bool hasBrokenTrack)
        {
            if (vanillaCanBeRepaired)
                return true;
            if (!vehicleIsActive)
                return false;
            return hasFlatWheel || hasBrokenTrack;
        }

        public static bool ShouldRestoreBrokenTracksAfterPartRepair(
            bool isTrackPart,
            short tracksLifeAfter,
            bool anyTrackPartBroken)
        {
            return isTrackPart && tracksLifeAfter > 0 && anyTrackPartBroken;
        }

        public static bool ShouldInterruptForOpportunisticAtGrenade(
            bool hasDedicatedAtGrenade,
            float vehicleDist,
            float maxThrowRange,
            bool hasPersonalLosToVehicle,
            bool hasCloseEnemyInfantryShootingMe,
            float closestThreatInfantryDist,
            bool hasSafeFriendlyClearance,
            bool hasClearThrowArc,
            float now,
            float nextAllowedCheckTime,
            float minVehicleDist = 5.5f)
        {
            if (!hasDedicatedAtGrenade || now < nextAllowedCheckTime)
                return false;

            if (hasCloseEnemyInfantryShootingMe && closestThreatInfantryDist < 12.0f)
                return false;

            if (vehicleDist < minVehicleDist || vehicleDist > maxThrowRange)
                return false;

            return hasPersonalLosToVehicle &&
                   hasSafeFriendlyClearance &&
                   hasClearThrowArc;
        }

        public static int ComputeVehicleHullDamageTaken(short remainingLife, short maxLife, short prefabLife = 0)
        {
            int effectiveMax = maxLife > 0 ? maxLife : (prefabLife > 0 ? prefabLife : 0);
            if (effectiveMax <= 0)
                return 0;

            int rem = remainingLife < 0 ? 0 : (remainingLife > effectiveMax ? effectiveMax : remainingLife);
            return effectiveMax - rem;
        }

        public static float ComputeVehicleHullDamage01(short remainingLife, short maxLife, short prefabLife = 0)
        {
            int effectiveMax = maxLife > 0 ? maxLife : (prefabLife > 0 ? prefabLife : 0);
            if (effectiveMax <= 0)
                return 0f;

            int rem = remainingLife < 0 ? 0 : (remainingLife > effectiveMax ? effectiveMax : remainingLife);
            return LogicMath.Clamp01((effectiveMax - rem) / (float)effectiveMax);
        }

        public static bool IsVehicleHullDoomed(
            bool isDisabled,
            short remainingLife,
            short maxLife,
            short prefabLife = 0,
            float fuelHealth01 = 1f,
            float doomDamageThreshold01 = 0.90f)
        {
            if (isDisabled || remainingLife <= 0 || fuelHealth01 <= 0.05f)
                return true;

            return ComputeVehicleHullDamage01(remainingLife, maxLife, prefabLife) >= doomDamageThreshold01;
        }

        public static bool ShouldTransportEarlyUnloadForArmor(
            bool isLocalAiTransport,
            bool hasPassengers,
            bool inWaterOrAfloat,
            bool hasRadioOrLocalComms,
            bool hasKnownArmorAhead,
            float armorDistMeters,
            float directDamage)
        {
            if (!isLocalAiTransport || !hasPassengers || inWaterOrAfloat)
                return false;
            if (directDamage > 0f)
                return true;
            if (!hasRadioOrLocalComms)
                return false;
            return hasKnownArmorAhead && armorDistMeters <= 125.0f;
        }

        public const float TransportDefiladeOuterBandMeters = 35.0f;
        public const float TransportDismountScaleMin = 0.50f;
        public const float TransportDismountScaleMax = 1.80f;

        /// <summary>
        /// Clamps user-configured transport dismount distance scaling to [0.50, 1.80] (defaulting NaN/Inf to 1.0).
        /// </summary>
        public static float ClampTransportDismountDistanceScale(float scale)
        {
            if (float.IsNaN(scale) || float.IsInfinity(scale))
                return 1.0f;
            return LogicMath.Clamp(scale, TransportDismountScaleMin, TransportDismountScaleMax);
        }

        /// <summary>
        /// Computes the scaled outer defilade band beyond mandatory standoff where covered transports unload early.
        /// </summary>
        public static float ComputeTransportDefiladeOuterBand(float distanceScale = 1.0f)
        {
            return TransportDefiladeOuterBandMeters * ClampTransportDismountDistanceScale(distanceScale);
        }

        /// <summary>
        /// Computes mandatory objective-approach dismount distance based on vehicle survivability and user preset:
        /// soft-skinned unarmed trucks unload outside small-arms/MG range (85-120m at 1.0x), whereas
        /// armored halftracks/armed APCs push closer (55-80m at 1.0x).
        /// </summary>
        public static float ComputeTransportObjectiveDismountStandoff(
            float objectiveRadiusMeters,
            bool isSoftSkinnedUnarmed,
            float distanceScale = 1.0f)
        {
            float clampedObjR = LogicMath.Clamp(objectiveRadiusMeters, 14.0f, 45.0f);
            float baseStandoff = isSoftSkinnedUnarmed
                ? LogicMath.Clamp(clampedObjR + 65.0f, 85.0f, 120.0f)
                : LogicMath.Clamp(clampedObjR + 35.0f, 55.0f, 80.0f);
            return baseStandoff * ClampTransportDismountDistanceScale(distanceScale);
        }

        /// <summary>
        /// Determines whether an AI transport approaching an enemy, contested, or active-combat objective
        /// should dismount inside its scaled mandatory standoff ring or within the scaled +35m outer defilade band behind cover.
        /// Quiet friendly rear objectives allow full drive-up without premature unloading.
        /// </summary>
        public static bool ShouldTransportDismountForObjectiveApproach(
            bool isLocalAiTransport,
            bool hasPassengers,
            bool inWaterOrAfloat,
            bool hasObjectiveTask,
            bool objectiveIsHostileOrHot,
            float distToObjectiveMeters,
            float objectiveRadiusMeters,
            bool isSoftSkinnedUnarmed,
            bool inDefiladeFromObjective,
            float distanceScale = 1.0f)
        {
            if (!isLocalAiTransport || !hasPassengers || inWaterOrAfloat || !hasObjectiveTask || !objectiveIsHostileOrHot)
                return false;

            float mandatoryStandoff = ComputeTransportObjectiveDismountStandoff(objectiveRadiusMeters, isSoftSkinnedUnarmed, distanceScale);
            if (distToObjectiveMeters <= mandatoryStandoff)
                return true;

            float outerBand = ComputeTransportDefiladeOuterBand(distanceScale);
            return inDefiladeFromObjective && distToObjectiveMeters <= mandatoryStandoff + outerBand;
        }

        /// <summary>
        /// Non-omniscient threat-triggered dismount gate: combines direct sight on unarmored trucks,
        /// audible nearby gunfire, radio-net confirmed enemy clusters ahead, and a tight 45m LOS ambush fallback.
        /// </summary>
        public static bool ShouldTransportDismountForNonOmniscientContact(
            bool isLocalAiTransport,
            bool hasPassengers,
            bool inWaterOrAfloat,
            bool isSoftSkinnedUnarmed,
            bool hasDirectVisualEnemy,
            float directVisualEnemyDistMeters,
            bool hasAudibleEnemyGunfire,
            float audibleEnemyGunfireDistMeters,
            bool hasRadioEnemyClusterAhead,
            float radioEnemyClusterDistMeters,
            bool hasCloseLosEnemyInfantry,
            float closeLosEnemyInfantryDistMeters)
        {
            if (!isLocalAiTransport || !hasPassengers || inWaterOrAfloat)
                return false;

            if (isSoftSkinnedUnarmed && hasDirectVisualEnemy && directVisualEnemyDistMeters <= 115.0f)
                return true;

            float maxGunfireDist = isSoftSkinnedUnarmed ? 95.0f : 60.0f;
            if (hasAudibleEnemyGunfire && audibleEnemyGunfireDistMeters >= 0f && audibleEnemyGunfireDistMeters <= maxGunfireDist)
                return true;

            float maxRadioDist = isSoftSkinnedUnarmed ? 105.0f : 65.0f;
            if (hasRadioEnemyClusterAhead && radioEnemyClusterDistMeters <= maxRadioDist)
                return true;

            return hasCloseLosEnemyInfantry && closeLosEnemyInfantryDistMeters <= 45.0f;
        }

        /// <summary>
        /// Only issue a full-squad OrderLeaveVehicle on unarmed transports or doomed hulls so armed
        /// halftracks/APCs retain their swapped-in driver &amp; MG gunner after DropInfantry(false).
        /// </summary>
        public static bool ShouldIssueSquadOrderLeaveVehicleAfterDismount(
            bool isUnarmedTransport,
            bool hullDoomed)
        {
            return isUnarmedTransport || hullDoomed;
        }

        public static bool ShouldSwapPriorityRoleBeforeTransportUnload(
            bool occupantIsLeaderOrRadioman,
            bool passengerIsEligibleRifleman)
        {
            return occupantIsLeaderOrRadioman && passengerIsEligibleRifleman;
        }

        public static float ScoreMultiVehicleStandoffSlot(
            float angleDeg,
            float preferredSign,
            float travelDist,
            float minLiveVehicleSep,
            float minClaimedSep,
            bool hasLosClear,
            bool requireDirectLos = true,
            bool isShallowWaterFallback = false)
        {
            float losBonus = hasLosClear ? (requireDirectLos ? 120.0f : 12.0f) : 0f;
            float score = losBonus - travelDist * 0.22f + (isShallowWaterFallback ? -35.0f : 0f);

            float effSep = LogicMath.Min(minLiveVehicleSep, minClaimedSep);
            if (effSep < 22.0f)
                score -= 80.0f + (22.0f - effSep) * 3.0f;
            else if (effSep < 34.0f)
                score -= 28.0f * (1.0f - LogicMath.Clamp01((effSep - 22.0f) / 12.0f));
            else if (effSep < 900.0f)
                score += 18.0f;

            if (LogicMath.Abs(angleDeg) > 1.0f)
            {
                if (angleDeg * preferredSign > 0f)
                    score += 6.0f;
                score -= LogicMath.Abs(angleDeg) * 0.08f;
            }

            return score;
        }

        public static void ComputeVehicleStandoffBand(
            bool isIndirectArty,
            bool hasFriendlyInfantry,
            bool hasEnemyNearCap,
            bool isAmphibious,
            int nearbyFriendlyCombatVehs,
            float objRadius,
            float missionTankStandoffOverride,
            float missionArtyStandoffOverride,
            out bool shouldHoldStandoff,
            out float minStandoff,
            out float idealBaseStandoff,
            out float maxStandoff,
            out bool requireDirectLos)
        {
            if (isIndirectArty)
            {
                shouldHoldStandoff = true;
                requireDirectLos = false;
                if (missionArtyStandoffOverride > 1.0f)
                {
                    float center = LogicMath.Clamp(missionArtyStandoffOverride, 110.0f, 320.0f);
                    minStandoff = LogicMath.Clamp(center - 25.0f, 95.0f, 290.0f);
                    idealBaseStandoff = center;
                    maxStandoff = LogicMath.Clamp(center + 45.0f, 140.0f, 340.0f);
                }
                else
                {
                    minStandoff = 150.0f;
                    idealBaseStandoff = 185.0f;
                    maxStandoff = 255.0f;
                }
                return;
            }

            shouldHoldStandoff = hasEnemyNearCap;
            requireDirectLos = true;

            if (!hasFriendlyInfantry)
            {
                minStandoff = LogicMath.Clamp(LogicMath.Max(74.0f, objRadius + 36.0f), 74.0f, 102.0f);
                idealBaseStandoff = LogicMath.Clamp(minStandoff + 14.0f, 84.0f, 114.0f);
                maxStandoff = 122.0f;
            }
            else
            {
                minStandoff = LogicMath.Clamp(LogicMath.Max(48.0f, objRadius + 20.0f), 48.0f, 76.0f);
                idealBaseStandoff = LogicMath.Clamp(minStandoff + 10.0f, 56.0f, 84.0f);
                maxStandoff = 92.0f;
            }

            if (missionTankStandoffOverride > 1.0f)
            {
                float center = LogicMath.Clamp(missionTankStandoffOverride, 45.0f, 130.0f) + (hasFriendlyInfantry ? 0f : 18.0f);
                minStandoff = LogicMath.Clamp(center - 12.0f, 40.0f, 125.0f);
                idealBaseStandoff = LogicMath.Clamp(center, 48.0f, 138.0f);
                maxStandoff = LogicMath.Clamp(center + 18.0f, 65.0f, 155.0f);
            }

            if (isAmphibious || nearbyFriendlyCombatVehs >= 4)
            {
                minStandoff = LogicMath.Max(isAmphibious ? 42.0f : 44.0f, minStandoff - 6.0f);
                maxStandoff += 12.0f;
            }
        }

        public static bool ShouldHoldArmorStandoffForApproachingInfantry(
            bool isIndirectArty,
            bool isDefendingObj,
            bool isDespOvertime,
            bool hasEnemyNearCap,
            bool hasFriendlyInfantryScreen,
            bool hasApproachingFriendlyInfantry)
        {
            if (isIndirectArty)
                return true;
            if (isDespOvertime)
                return false;
            if (hasEnemyNearCap)
                return true;
            return !isDefendingObj && !hasFriendlyInfantryScreen && hasApproachingFriendlyInfantry;
        }

        /// <summary>
        /// Releases direct-fire armor from objective standoff when no overwatch slot on the standoff ring
        /// has clear LOS to the objective, or when an attacking tank has held standoff without seeing any
        /// target for >= 16s (preventing tanks from milling around blindly outside the cap).
        /// </summary>
        public static bool ShouldReleaseBlindArmorStandoff(
            bool isIndirectArty,
            bool isDefendingObj,
            bool requireDirectLos,
            bool anyCandidateHasClearLos,
            bool standoffActive,
            float standoffStartedAt,
            float lastEngagedTargetSeenTime,
            float now,
            bool defendingObjectiveContested = false)
        {
            if (isIndirectArty)
                return false;
            if (requireDirectLos && !anyCandidateHasClearLos)
                return true;
            if (standoffActive && standoffStartedAt > 0f)
            {
                float blindStart = lastEngagedTargetSeenTime > standoffStartedAt
                    ? lastEngagedTargetSeenTime
                    : standoffStartedAt;
                if (!isDefendingObj && (now - blindStart) >= 16.0f)
                    return true;
                if (isDefendingObj && defendingObjectiveContested && (now - blindStart) >= 22.0f)
                    return true;
            }
            return false;
        }

        public static float ScoreTurretShellAgainstArmor(
            ArmorShellKind st,
            float effPen,
            float caliberMm,
            bool isTrueHeOrAntiInf,
            float penThreshold)
        {
            if (effPen >= penThreshold)
            {
                float typeBonus = st == ArmorShellKind.APHE
                    ? 220f
                    : (st == ArmorShellKind.HEAT
                        ? 175f
                        : (st == ArmorShellKind.AP ? 140f : 80f));
                return 1000f + typeBonus + LogicMath.Min(effPen, 250f) * 0.25f;
            }
            if (effPen >= 12f)
            {
                return effPen * 5.0f + (st == ArmorShellKind.APHE ? 8f : 0f);
            }
            if (caliberMm >= 37f && isTrueHeOrAntiInf)
            {
                return 25f + caliberMm * 0.15f;
            }
            return effPen;
        }

        public static int SelectNextMgSweepClusterIndex(int eligibleCount, int prevCursor)
        {
            if (eligibleCount <= 1)
                return 0;
            int next = prevCursor + 1;
            if (next < 0 || next >= eligibleCount)
                next = 0;
            return next;
        }

        public static bool CanIndirectArtilleryEngageClusterWithoutRadio(bool isIndirectOrArty, bool canDirectlySee)
        {
            return !isIndirectOrArty || canDirectlySee;
        }

        public static float ComputeTurretTargetPriorityScore(
            float distMeters,
            bool hasHeavyGun,
            bool isVehicle,
            bool targetHasMainTurret,
            bool targetIsAntiTank,
            bool targetIsEmplacedFiringMg,
            bool isPinPoint,
            bool isMarked,
            bool isHalfMarked,
            bool nearRadio,
            bool isEngagingFriendlies,
            float clusterUnitBonus = 0f)
        {
            float distPenalty = distMeters <= 120.0f
                ? (distMeters * 0.14f)
                : (16.8f + (distMeters - 120.0f) * 0.26f);

            float score = clusterUnitBonus - distPenalty;
            if (isVehicle)
            {
                score += hasHeavyGun ? 48.0f : 18.0f;
                if (hasHeavyGun && targetHasMainTurret)
                    score += LogicMath.Lerp(95.0f, 0f, LogicMath.Clamp01((distMeters - 45.0f) / 115.0f));
                else
                    score += LogicMath.Lerp(45.0f, 0f, LogicMath.Clamp01((distMeters - 35.0f) / 85.0f));
            }
            else
            {
                score += 10.0f;
                if (targetIsAntiTank && distMeters <= 75.0f)
                    score += LogicMath.Lerp(78.0f, 18.0f, LogicMath.Clamp01((distMeters - 18.0f) / 57.0f));
                else if (distMeters <= 45.0f)
                    score += LogicMath.Lerp(52.0f, 8.0f, LogicMath.Clamp01((distMeters - 12.0f) / 33.0f));
                if (targetIsEmplacedFiringMg && distMeters <= 180.0f)
                    score += 26.0f;
            }

            float intelScale = distMeters <= 140.0f
                ? 1.0f
                : LogicMath.Lerp(1.0f, 0.45f, LogicMath.Clamp01((distMeters - 140.0f) / 160.0f));

            if (isPinPoint) score += 42.0f * intelScale;
            else if (isMarked) score += 34.0f * intelScale;
            else if (isHalfMarked) score += 20.0f * intelScale;

            if (nearRadio) score += 36.0f * intelScale;
            if (isEngagingFriendlies) score += 18.0f * intelScale;

            return score;
        }

        public static PlayerRepairOrderDispatch EvaluatePlayerRepairOrderDispatch(
            bool foundLocalAiMechanic,
            bool vanillaMechIsHumanPlayer,
            bool inRoom,
            bool isMasterClient,
            bool hasRemoteOwnedBot)
        {
            if (foundLocalAiMechanic && !vanillaMechIsHumanPlayer)
                return PlayerRepairOrderDispatch.RunVanilla;
            if (foundLocalAiMechanic)
                return PlayerRepairOrderDispatch.FallbackAssignLocalAiMechanic;
            if (inRoom && !isMasterClient && hasRemoteOwnedBot)
                return PlayerRepairOrderDispatch.RelayToCoopHost;
            return PlayerRepairOrderDispatch.RunVanilla;
        }

        public static PlayerTankLeaveAction EvaluatePlayerTankLeaveOrder(
            bool isPlayerTankSquad,
            bool isMovableVehicle,
            bool canBeRepaired,
            bool isDisabledOrBurning,
            bool exitForced,
            bool hasCloseThreatUnder25m,
            bool hasLocalAiMechanic)
        {
            if (!isPlayerTankSquad || !isMovableVehicle)
                return PlayerTankLeaveAction.NormalLeave;
            if (!exitForced && canBeRepaired && !isDisabledOrBurning && !hasCloseThreatUnder25m && hasLocalAiMechanic)
                return PlayerTankLeaveAction.AutoRouteMechanicRepairAndShelterCrew;
            return PlayerTankLeaveAction.AbandonShipShelterWithPlayer;
        }

        public static float ComputeEmplacementRolePriorityMult(
            bool isBailedCrew,
            bool isAntiTankGun,
            bool isMedic,
            bool isRadioman,
            bool isAntiTankSoldier,
            int squadAliveCount,
            int squadAtCount,
            out bool rejectCandidate)
        {
            if (isBailedCrew)
            {
                rejectCandidate = false;
                return 0.45f;
            }

            if (isMedic || isRadioman)
            {
                rejectCandidate = true;
                return 100.0f;
            }

            if (isAntiTankSoldier)
            {
                if (!isAntiTankGun && (squadAtCount <= 1 || squadAliveCount <= 4))
                {
                    rejectCandidate = true;
                    return 100.0f;
                }

                rejectCandidate = false;
                return isAntiTankGun ? 1.15f : 2.25f;
            }

            if (squadAliveCount > 0 && squadAliveCount <= 2)
            {
                rejectCandidate = !isAntiTankGun;
                return rejectCandidate ? 100.0f : 1.50f;
            }

            rejectCandidate = false;
            return 1.0f;
        }

        public static bool ShouldSkipUnreachableEmplacementByLocalShout(
            IntPtr vehPtr,
            float candX,
            float candY,
            float candZ,
            float now,
            IntPtr warnVeh0,
            float warnUntil0,
            float w0X,
            float w0Y,
            float w0Z,
            IntPtr warnVeh1,
            float warnUntil1,
            float w1X,
            float w1Y,
            float w1Z)
        {
            if (vehPtr == IntPtr.Zero)
                return false;

            const float rSq = UnreachableEmplacementShoutRadius * UnreachableEmplacementShoutRadius;
            if (warnVeh0 == vehPtr && now < warnUntil0)
            {
                float dx = candX - w0X;
                float dy = candY - w0Y;
                float dz = candZ - w0Z;
                if (dx * dx + dy * dy + dz * dz <= rSq)
                    return true;
            }

            if (warnVeh1 == vehPtr && now < warnUntil1)
            {
                float dx = candX - w1X;
                float dy = candY - w1Y;
                float dz = candZ - w1Z;
                if (dx * dx + dy * dy + dz * dz <= rSq)
                    return true;
            }

            return false;
        }

        public static bool ShouldFootCrewmanRemountPartialTank(
            bool isVehicleCrewSquad,
            bool isHumanSquad,
            bool squadRetreating,
            bool vehOperational,
            bool vehHasCrewInside,
            bool vehHasSpace,
            bool vehCrewRetreatedFrom,
            bool crewmanAliveOnFoot,
            bool crewmanRepairingOrHealing)
        {
            return isVehicleCrewSquad &&
                   !isHumanSquad &&
                   !squadRetreating &&
                   vehOperational &&
                   vehHasCrewInside &&
                   vehHasSpace &&
                   !vehCrewRetreatedFrom &&
                   crewmanAliveOnFoot &&
                   !crewmanRepairingOrHealing;
        }

        public static bool ShouldHoldAmphibiousDismountInWater(
            bool forceExit,
            bool isHumanSquad,
            bool isVehicleInWater,
            bool isHullBurningOrDoomed)
        {
            return !forceExit && !isHumanSquad && isVehicleInWater && !isHullBurningOrDoomed;
        }

        public static bool ShouldDelayAiArmorFieldRepair(
            bool isHumanSquad,
            bool isHullBurningOrDoomed,
            float secondsSinceArmorCombat,
            bool isUnderFire,
            bool hasHullShelterFromThreats)
        {
            if (isHumanSquad || isHullBurningOrDoomed)
                return false;
            if (isUnderFire)
                return true;
            if (!hasHullShelterFromThreats && secondsSinceArmorCombat >= 0f && secondsSinceArmorCombat < 5.5f)
                return true;
            return false;
        }

        public static bool EvaluateOpenMountGunnerDuckPose(
            bool seatCanCrouch,
            bool isDriverSeat,
            bool isOpenExposedSeat,
            bool isCurrentlyCrouched,
            float suppression,
            bool takingCloseFireWithoutReturnShot,
            float now,
            float crouchDwellUntil,
            float jitter01,
            out bool desiredStanding,
            out float nextDwellDuration)
        {
            desiredStanding = !isCurrentlyCrouched;
            nextDwellDuration = 0f;

            if (!seatCanCrouch || isDriverSeat || !isOpenExposedSeat)
                return false;

            if (!isCurrentlyCrouched)
            {
                if (suppression >= 46.0f || (suppression >= 36.0f && takingCloseFireWithoutReturnShot))
                {
                    desiredStanding = false;
                    nextDwellDuration = LogicMath.Clamp(3.5f + LogicMath.Clamp01(jitter01) * 1.5f, 3.5f, 5.0f);
                    return true;
                }
                return false;
            }

            if (now >= crouchDwellUntil && suppression < 28.0f)
            {
                desiredStanding = true;
                nextDwellDuration = 0f;
                return true;
            }

            return false;
        }

        public static bool ShouldBlockVanillaVehicleStandUp(
            bool canCrouch,
            bool isDriverSeat,
            bool isOpenExposed,
            float suppression,
            float now,
            float crouchDwellUntil)
        {
            if (!canCrouch || isDriverSeat || !isOpenExposed)
                return false;
            if (now < crouchDwellUntil && now >= crouchDwellUntil - 10.0f)
                return true;
            return suppression >= 28.0f;
        }

        public static bool EvaluateExposedVehicleGunnerSuppressionHesitation(
            bool isMobileGroundVehicle,
            bool isOpenExposedSeat,
            bool isEnclosedSeat,
            bool isCurrentlyCrouched,
            float suppression,
            bool underCloseFireRecently,
            float now,
            float holdUntil,
            float nextAllowedTime,
            float jitter01,
            out bool shouldPauseFire,
            out float newHoldUntil,
            out float newNextAllowedTime)
        {
            shouldPauseFire = false;
            newHoldUntil = holdUntil;
            newNextAllowedTime = nextAllowedTime;

            if (!isMobileGroundVehicle || !isOpenExposedSeat || isEnclosedSeat || isCurrentlyCrouched)
                return false;

            if (now < holdUntil && now >= holdUntil - 3.0f)
            {
                shouldPauseFire = true;
                return false;
            }

            if (now < nextAllowedTime && now >= nextAllowedTime - 10.0f)
                return false;

            if (suppression >= 46.0f || (underCloseFireRecently && suppression >= 32.0f))
            {
                float j = LogicMath.Clamp01(jitter01);
                float pauseDur = LogicMath.Clamp(0.40f + j * 0.50f, 0.40f, 0.90f);
                float cooldown = LogicMath.Clamp(3.0f + j * 1.5f, 3.0f, 4.5f);
                shouldPauseFire = true;
                newHoldUntil = now + pauseDur;
                newNextAllowedTime = now + pauseDur + cooldown;
                return true;
            }

            return false;
        }

        public static float ComputeEmplacementThreatScoreMultiplier(
            bool isAntiTankGun,
            bool atGunHasApOrHeatAmmo,
            bool enemyArmorReportedNearby,
            bool isMgOrAntiInfantryGun,
            bool enemyInfantryApproaching)
        {
            if (isAntiTankGun)
            {
                if (enemyArmorReportedNearby && atGunHasApOrHeatAmmo)
                    return 0.55f;
                if (!atGunHasApOrHeatAmmo)
                    return 1.85f;
                if (!enemyArmorReportedNearby && enemyInfantryApproaching)
                    return 1.35f;
                return 1.0f;
            }

            if (isMgOrAntiInfantryGun && !enemyArmorReportedNearby && enemyInfantryApproaching)
                return 0.72f;

            return 1.0f;
        }

        public static bool ShouldReserveAtGunApAmmoForArmor(
            bool isAtCannonSlot,
            bool isTrueHeOrAntiInf,
            bool isRapidMg,
            int totalRoundsRemaining,
            int minApReserve = 3)
        {
            return isAtCannonSlot && !isTrueHeOrAntiInf && !isRapidMg && totalRoundsRemaining <= minApReserve;
        }

        public static byte SelectAtCrewAntiInfantrySlotMode(
            bool hasReadyHeAboveReserve,
            bool hasRapidCoaxOrPintleMg,
            bool hasAnyHeAboveReserve)
        {
            if (hasReadyHeAboveReserve)
                return 1;
            if (hasRapidCoaxOrPintleMg)
                return 2;
            if (hasAnyHeAboveReserve)
                return 3;
            return 0;
        }

        public static bool ShouldResumePendingEmplacement(
            bool hasPendingEmplacement,
            float now,
            float pendingUntil,
            bool gunAliveAndEmpty,
            bool gunReachableAndSafe,
            bool botAliveOnFootAndCalm,
            float distMeters)
        {
            return hasPendingEmplacement &&
                   pendingUntil > 0f &&
                   now <= pendingUntil &&
                   gunAliveAndEmpty &&
                   gunReachableAndSafe &&
                   botAliveOnFootAndCalm &&
                   distMeters >= 0f &&
                   distMeters <= 42.0f;
        }

        public static bool ShouldHoldStandoffForDuckingTarget(
            bool objectiveStandoffActive,
            float now,
            float lastTargetSeenTime,
            float maxDuckHoldSeconds = 3.5f)
        {
            return objectiveStandoffActive &&
                   lastTargetSeenTime > 0f &&
                   now >= lastTargetSeenTime &&
                   (now - lastTargetSeenTime) <= maxDuckHoldSeconds;
        }

        public static bool ShouldAbortStalledStandoffReverse(
            bool isReversing,
            bool isUnstucking,
            float now,
            float reverseStartTime,
            float movedMetersSinceReverseStart,
            float minMoveMeters = 0.6f,
            float stallDurationSeconds = 2.5f)
        {
            return isReversing &&
                   !isUnstucking &&
                   reverseStartTime > 0f &&
                   (now - reverseStartTime) >= stallDurationSeconds &&
                   movedMetersSinceReverseStart < minMoveMeters;
        }

        public static TankUnstickAction EvaluateTankUnstickDirection(
            bool forwardBlocked,
            bool reverseBlocked,
            float highCenteredDurationSec,
            bool throttleForward)
        {
            if (highCenteredDurationSec < 1.40f)
                return TankUnstickAction.None;

            if (!forwardBlocked)
                return TankUnstickAction.ForwardAssist;

            if (throttleForward && !reverseBlocked && highCenteredDurationSec >= 3.0f)
                return TankUnstickAction.ReverseNudgeAndRepath;

            return TankUnstickAction.None;
        }

        /// <summary>
        /// Holds a vehicle repairman's chosen sheltered hull side across multi-angle fire until
        /// the commit window expires, the path/side becomes physically blocked, or the threat
        /// shifts sharply while the crewman is still far from the hull.
        /// </summary>
        public static bool ShouldRetainShelteredRepairSide(
            bool hasCommittedSide,
            bool committedSideBlocked,
            float now,
            float commitUntil,
            float mechDistToCommittedSq,
            float dotWithNewIdealDir)
        {
            if (!hasCommittedSide || committedSideBlocked)
                return false;

            if (now < commitUntil)
                return true;

            if (mechDistToCommittedSq <= 2.8f * 2.8f)
                return true;

            return dotWithNewIdealDir >= 0.45f;
        }

        /// <summary>
        /// Prevents emergent or emergency cover-seeking from interrupting a non-bleeding crewman
        /// who is actively repairing or reboarding an operational friendly vehicle with space.
        /// </summary>
        public static bool ShouldYieldCoverSeekForVehicleReboard(
            bool isBleeding,
            bool hasRepairOrReboardLease,
            bool isTargetingOperationalFriendlyVehicleWithSpace,
            bool vehicleIsDisabledOrRetreated)
        {
            if (isBleeding || vehicleIsDisabledOrRetreated)
                return false;

            return hasRepairOrReboardLease || isTargetingOperationalFriendlyVehicleWithSpace;
        }

        /// <summary>
        /// Decides whether a static gun/mortar occupant stays, steps off temporarily (preserving
        /// <c>dontLeaveVehicle</c> and <c>targetDestination</c>), or releases the weapon permanently.
        /// Mission-bound static crews never bail on suppression, shell blasts, or distant squad moves;
        /// volunteer infantry retain existing self-preservation and front-moved-on dismount logic.
        /// </summary>
        public static StaticEmplacementDismountAction EvaluateStaticEmplacementDismount(
            bool isMissionBoundCrew,
            bool hasNeverLeaveParam,
            bool canMoveParam,
            bool weaponDisabledOrDestroyed,
            bool outOfAmmo,
            bool isBleeding,
            bool nearBlast,
            bool inConcreteBunker,
            bool exposedSeat,
            float suppression,
            bool hasLiveTarget,
            bool flankedBlindSpot,
            bool closeOverrunOutOfReach,
            bool enemyInFiringSector,
            bool anyFriendlySquadNear,
            bool soldierSquadMovedOn)
        {
            if (!canMoveParam || hasNeverLeaveParam)
                return StaticEmplacementDismountAction.Stay;

            if (isMissionBoundCrew)
            {
                if (weaponDisabledOrDestroyed || outOfAmmo)
                    return StaticEmplacementDismountAction.PermanentRelease;

                if (closeOverrunOutOfReach || flankedBlindSpot || isBleeding)
                    return StaticEmplacementDismountAction.TemporaryStepOff;

                return StaticEmplacementDismountAction.Stay;
            }

            bool selfPreservationBail =
                isBleeding ||
                (!inConcreteBunker && nearBlast) ||
                (!inConcreteBunker && exposedSeat && (suppression >= 62f || (suppression >= 45f && !hasLiveTarget)));

            if (selfPreservationBail || flankedBlindSpot || closeOverrunOutOfReach || outOfAmmo || weaponDisabledOrDestroyed)
                return StaticEmplacementDismountAction.PermanentRelease;

            if (hasLiveTarget || enemyInFiringSector || (anyFriendlySquadNear && !soldierSquadMovedOn))
                return StaticEmplacementDismountAction.Stay;

            return StaticEmplacementDismountAction.PermanentRelease;
        }

        /// <summary>
        /// Decides whether a mission-bound static gun/mortar crewman returning to their own weapon
        /// boards immediately, waits beside the pit while keeping their crew binding, or permanently releases.
        /// </summary>
        public static StaticEmplacementReboardAction EvaluateMissionStaticEmplacementReboard(
            bool weaponDestroyedOrDisabled,
            bool weaponLocked,
            bool hasHostileOccupant,
            bool weaponOutOfAmmo,
            bool canReturnToEmplacement,
            bool isBleeding,
            bool hasOpenSeat,
            bool humanGraceActive)
        {
            if (weaponDestroyedOrDisabled || weaponLocked || weaponOutOfAmmo)
                return StaticEmplacementReboardAction.PermanentRelease;

            if (hasHostileOccupant || !canReturnToEmplacement || isBleeding || !hasOpenSeat || humanGraceActive)
                return StaticEmplacementReboardAction.WaitKeepingBinding;

            return StaticEmplacementReboardAction.BoardNow;
        }

        /// <summary>
        /// Gives ranged AT launcher holders strong commit priority against visible/committed armor
        /// within 100m instead of fleeing into cover without firing.
        /// </summary>
        public static bool ShouldPrioritizeAtLauncherEngagement(
            bool hasRangedAtAmmo,
            bool hasVisibleArmorTarget,
            float armorDist,
            bool hasActiveAtCommit,
            float suppression,
            bool inPointBlankMelee,
            bool isBleeding,
            bool hasCloseInfantryUnder18m)
        {
            return hasRangedAtAmmo &&
                   (hasVisibleArmorTarget || hasActiveAtCommit) &&
                   armorDist <= 100.0f &&
                   !inPointBlankMelee &&
                   !isBleeding &&
                   !hasCloseInfantryUnder18m &&
                   suppression < 52.0f;
        }

        /// <summary>
        /// Prevents low-elevation tank main turrets from locking onto aircraft and firing coax MGs at planes
        /// while preserving engagement for aircraft gunners, flak shells, and high-angle AA mounts.
        /// </summary>
        public static bool ShouldTurretEngageAirTarget(
            bool rootVehIsAir,
            bool turretIsAA,
            bool hasTimeFuseFlak,
            bool isMainTankTurret,
            float maxElevationDeg,
            float targetElevationDeg,
            bool canShootInDirection)
        {
            if (rootVehIsAir)
                return true;
            if (hasTimeFuseFlak)
                return canShootInDirection;
            if (!turretIsAA)
                return false;
            if (isMainTankTurret && maxElevationDeg < 45.0f)
                return false;
            return canShootInDirection && targetElevationDeg <= (maxElevationDeg + 6.0f);
        }

        /// <summary>
        /// Prevents intact fighting vehicle crews from falsely triggering infantry !SquadHasAT LocalFallback (WDRW).
        /// </summary>
        public static bool ShouldVehicleCrewTier2Bail(
            int aliveMembers,
            bool vehicleCanFight,
            float harmTotal,
            float tolerance,
            bool threatIsArmor)
        {
            return aliveMembers <= 0 || (!vehicleCanFight && harmTotal > tolerance && threatIsArmor);
        }

        public static float ComputeEmplacementHazardCooldownSeconds(
            bool flankedOrOverrun,
            bool nearBlast,
            bool inConcreteBunker)
        {
            if (flankedOrOverrun)
                return 20.0f;
            if (nearBlast)
                return inConcreteBunker ? 6.0f : 10.0f;
            return inConcreteBunker ? 0.0f : 8.0f;
        }

        public static float ComputeEmplacementBoardSuppressionCeiling(
            bool inConcreteBunker,
            bool isDefenderSquad,
            bool isAtGunReach)
        {
            if (inConcreteBunker)
                return 65.0f;
            if (isAtGunReach)
                return 45.0f;
            return isDefenderSquad ? 42.0f : 30.0f;
        }

        public static bool ShouldAcceptLimitedArcStaticEmplacement(
            bool isDefendingBunkerMg,
            float dotForwardThreat,
            bool canShootVanillaArc,
            bool inBroad80DegArc)
        {
            if (isDefendingBunkerMg)
                return dotForwardThreat >= -0.25f;
            return canShootVanillaArc || inBroad80DegArc;
        }

        public static PostRepairReboardAction EvaluatePostRepairReboardAction(
            bool vehicleValidAndHasSpace,
            bool vehicleCrewRetreated,
            bool isNearHullObb)
        {
            if (!vehicleValidAndHasSpace || vehicleCrewRetreated)
                return PostRepairReboardAction.Release;

            return isNearHullObb
                ? PostRepairReboardAction.BoardImmediately
                : PostRepairReboardAction.MoveToReboard;
        }

        public static bool ShouldBlockVehicleBoardOnHazardCooldown(
            bool isExplicitBoardOrder,
            bool isVehicleCrew,
            bool isMovableVehicle,
            bool hazardCooldownActive,
            bool crewRetreatedFrom)
        {
            return hazardCooldownActive &&
                   !isExplicitBoardOrder &&
                   (!(isVehicleCrew && isMovableVehicle) || crewRetreatedFrom);
        }

        public static bool ShouldCrewRemountDamagedVehicle(
            bool canBeRepaired,
            bool squadHasLiveMechanicWithTools,
            bool isHullDoomed,
            bool isMobilityDead,
            bool hasUsableTurretWeapon)
        {
            if (isHullDoomed)
                return false;

            if (!canBeRepaired || squadHasLiveMechanicWithTools)
                return true;

            return !isMobilityDead || hasUsableTurretWeapon;
        }

        /// <summary>
        /// Gates vanilla <c>VAI_Movable.UpdateMoveDestination</c> and <c>VAI_MovableArtillery.UpdateMoveDestination</c>
        /// so vanilla's ~2s order refresh cannot slam <c>StopAndClearPath()</c> / <c>HoldArea(obj, 0f)</c>
        /// while Battle Hardened is actively routing a locally owned AI vehicle to a repair station,
        /// tank support point, or active objective standoff anchor on an enabled task.
        /// </summary>
        public static bool ShouldSkipVanillaVehicleMoveDestinationUpdate(
            bool isLocallyOwnedAi,
            bool hasHumanInSquad,
            bool hasActiveTask,
            bool taskEnabled,
            bool seekingRepairStation,
            bool answeringTankSupport,
            bool objectiveStandoffActive,
            bool standoffMatchesCurrentTask,
            bool standoffHoldActiveOrParked)
        {
            if (!isLocallyOwnedAi || hasHumanInSquad || !hasActiveTask || !taskEnabled)
                return false;

            return seekingRepairStation ||
                   answeringTankSupport ||
                   (objectiveStandoffActive && standoffMatchesCurrentTask && standoffHoldActiveOrParked);
        }

        /// <summary>
        /// Hybrid standoff transition policy for armor:
        /// preserves indirect artillery and defender standoff, lets deep-spawn attacking tanks
        /// (<c>&gt; maxApproachEngageDist</c>) drive directly toward the objective, pauses unsupported
        /// attacking tanks outside the cap until infantry arrive, grants a 6s active-firing grace window,
        /// and releases attacking tanks into a one-way close-support latch when infantry push the cap,
        /// LOS is blocked, or the blind timeout expires.
        /// </summary>
        public static AttackingArmorStandoffDecision EvaluateAttackingArmorStandoffTransition(
            bool isIndirectArty,
            bool isDefendingObj,
            bool isDespOvertime,
            bool hasEnemyNearCap,
            bool hasApproachingFriendlyInfantry,
            int friendlyInfantryNearObj,
            int friendlyInfantryNearTank,
            float attackerCapProgress,
            float vehDistToObj,
            float minStandoff,
            bool standoffActive,
            bool closeSupportCommittedSameTask,
            bool closeSupportCommitWindowActive,
            bool anyCandidateHasClearLos,
            bool blindTimeoutReached,
            float now,
            float lastEngagedTargetSeenTime,
            float activeFiringGraceSec = 6.0f,
            float maxApproachEngageDist = 185.0f)
        {
            if (isIndirectArty)
                return AttackingArmorStandoffDecision.HoldStandoff;

            if (isDefendingObj)
            {
                if (isDespOvertime || blindTimeoutReached || !anyCandidateHasClearLos)
                    return AttackingArmorStandoffDecision.ReleaseToCloseSupport;
                return hasEnemyNearCap
                    ? AttackingArmorStandoffDecision.HoldStandoff
                    : AttackingArmorStandoffDecision.StayReleased;
            }

            if (isDespOvertime)
                return AttackingArmorStandoffDecision.ReleaseToCloseSupport;

            if (closeSupportCommittedSameTask && (closeSupportCommitWindowActive || vehDistToObj <= minStandoff))
                return AttackingArmorStandoffDecision.StayReleased;

            bool recentlyEngagedTarget = lastEngagedTargetSeenTime > 0f && (now - lastEngagedTargetSeenTime) < activeFiringGraceSec;
            bool infantryPushingCap = friendlyInfantryNearObj >= 4 || attackerCapProgress >= 0.05f;

            if (standoffActive)
            {
                if (!anyCandidateHasClearLos || blindTimeoutReached || (infantryPushingCap && !recentlyEngagedTarget))
                    return AttackingArmorStandoffDecision.ReleaseToCloseSupport;
                if (!hasEnemyNearCap && !hasApproachingFriendlyInfantry)
                    return AttackingArmorStandoffDecision.ReleaseToCloseSupport;
                return AttackingArmorStandoffDecision.HoldStandoff;
            }

            if (infantryPushingCap && !recentlyEngagedTarget)
                return AttackingArmorStandoffDecision.StayReleased;

            if (vehDistToObj <= maxApproachEngageDist &&
                friendlyInfantryNearObj <= 1 &&
                friendlyInfantryNearTank <= 1 &&
                (hasEnemyNearCap || hasApproachingFriendlyInfantry) &&
                vehDistToObj >= minStandoff - 10.0f)
            {
                return AttackingArmorStandoffDecision.HoldStandoff;
            }

            return AttackingArmorStandoffDecision.StayReleased;
        }

        /// <summary>
        /// Objective-first steering policy for armor tank-support / counter-armor intercepts.
        /// Prevents passive counter-armor chasing from breaking active objective standoff or
        /// committed close-support pushes, respects higher-priority vehicle motion leases,
        /// and applies hold-window, deadband, and target-switch hysteresis against flip-flopping.
        /// </summary>
        public static TankSupportSteerDecision EvaluateTankSupportIntercept(
            bool isIndirectArty,
            bool isExplicitTankSupportRadio,
            bool hasValidFocusTarget,
            float focusDistFromObjective,
            float objectiveInterceptThreshold,
            bool objectiveStandoffActive,
            bool closeSupportCommittedSameTask,
            bool higherPriorityMotionLeaseActive,
            bool alreadyAnswering,
            bool sameTargetAsLocked,
            float candidateScore,
            float lockedTargetScore,
            float anchorDeltaMeters,
            float now,
            float tankSupportHoldUntil,
            float anchorDeadbandMeters = 45.0f,
            float targetSwitchMargin = 22.0f)
        {
            if (isIndirectArty || !hasValidFocusTarget)
                return TankSupportSteerDecision.YieldToObjective;

            if (higherPriorityMotionLeaseActive)
                return alreadyAnswering
                    ? TankSupportSteerDecision.KeepCurrentIntercept
                    : TankSupportSteerDecision.YieldToObjective;

            if (!isExplicitTankSupportRadio && (objectiveStandoffActive || closeSupportCommittedSameTask))
                return TankSupportSteerDecision.YieldToObjective;

            if (focusDistFromObjective <= objectiveInterceptThreshold)
                return (alreadyAnswering && now < tankSupportHoldUntil)
                    ? TankSupportSteerDecision.KeepCurrentIntercept
                    : TankSupportSteerDecision.YieldToObjective;

            if (alreadyAnswering)
            {
                if (now < tankSupportHoldUntil)
                {
                    if (sameTargetAsLocked)
                        return anchorDeltaMeters > (anchorDeadbandMeters * 1.5f)
                            ? TankSupportSteerDecision.SetNewInterceptAnchor
                            : TankSupportSteerDecision.KeepCurrentIntercept;

                    return (candidateScore >= lockedTargetScore + targetSwitchMargin &&
                            anchorDeltaMeters > anchorDeadbandMeters)
                        ? TankSupportSteerDecision.SetNewInterceptAnchor
                        : TankSupportSteerDecision.KeepCurrentIntercept;
                }

                return anchorDeltaMeters > anchorDeadbandMeters
                    ? TankSupportSteerDecision.SetNewInterceptAnchor
                    : TankSupportSteerDecision.KeepCurrentIntercept;
            }

            return TankSupportSteerDecision.SetNewInterceptAnchor;
        }

        /// <summary>
        /// Splits friendly-vehicle brake corridors between human players (full early yield)
        /// and AI infantry (bumper-only brake since roadkill immunity and 17.5m sidestep already run).
        /// </summary>
        public static void ComputeFriendlyVehicleBrakeCorridor(
            float halfWidth,
            float halfLength,
            float speedMs,
            out float playerMaxBrakeFwd,
            out float aiMaxBrakeFwd,
            out float playerBrakeHalfWidth,
            out float aiBrakeHalfWidth,
            out float maxAiContinuousYieldSec)
        {
            float pRaw = halfLength + 4.2f + speedMs * 0.75f;
            playerMaxBrakeFwd = pRaw < 4.8f ? 4.8f : (pRaw > 14.0f ? 14.0f : pRaw);

            float aRaw = halfLength + 1.4f + speedMs * 0.25f;
            aiMaxBrakeFwd = aRaw < 3.0f ? 3.0f : (aRaw > 6.2f ? 6.2f : aRaw);

            playerBrakeHalfWidth = halfWidth + 0.85f;
            aiBrakeHalfWidth = halfWidth + 0.45f;
            maxAiContinuousYieldSec = 1.8f;
        }

        /// <summary>
        /// Keeps an already-approved active standoff anchor alive while it stays inside the
        /// allowed standoff band so the vehicle does not clear and re-pick its own anchor every 8s.
        /// </summary>
        public static bool ShouldKeepActiveStandoffAnchor(
            bool standoffActive,
            float anchorDistToObj,
            float minStandoff,
            float maxStandoff)
        {
            return standoffActive &&
                   anchorDistToObj >= (minStandoff - 10.0f) &&
                   anchorDistToObj <= (maxStandoff + 15.0f);
        }

        /// <summary>
        /// Guards against vanilla ResourcesManager.IsEnemyFaction asymmetry where "Civilian"
        /// is only checked on the first argument, causing combat factions to treat neutral props as enemies.
        /// </summary>
        public static bool ShouldTreatFactionsAsEnemies(
            bool factionAIsNeutral,
            bool factionBIsNeutral,
            bool sameFaction,
            bool nativeAreEnemies)
        {
            return !factionAIsNeutral && !factionBIsNeutral && !sameFaction && nativeAreEnemies;
        }

        /// <summary>
        /// Ensures infantry only spend AT grenades, normal grenades, or satchels on live,
        /// damageable, hostile-crewed vehicles/emplacements rather than empty neutral prop hulls.
        /// </summary>
        public static bool ShouldInfantryAttackVehicleWithThrowable(
            bool vehicleAlive,
            bool vehicleDisabled,
            bool vehicleCoverDestroyed,
            bool vehicleCanReceiveDamage,
            bool vehicleFactionIsNeutral,
            bool vehicleIsEnemyFaction,
            bool hasLivingHostileOccupant)
        {
            return vehicleAlive &&
                   !vehicleDisabled &&
                   !vehicleCoverDestroyed &&
                   vehicleCanReceiveDamage &&
                   !vehicleFactionIsNeutral &&
                   vehicleIsEnemyFaction &&
                   hasLivingHostileOccupant;
        }

        /// <summary>
        /// Blocks AI bots from taking cover on or boarding disabled, destroyed, or locked vehicles/emplacements,
        /// while exempting AutoTransportVehicle / LandingCraft (which set locked=true in Awake to block players).
        /// </summary>
        public static bool ShouldBlockAiVehicleCoverOrBoarding(
            bool isAiSoldier,
            bool vehicleLocked,
            bool vehicleDisabled,
            bool vehicleCoverDestroyed,
            bool isAutoTransportOrLandingCraft)
        {
            return isAiSoldier &&
                   (vehicleDisabled || vehicleCoverDestroyed || (vehicleLocked && !isAutoTransportOrLandingCraft));
        }
    }

    public enum TankSupportSteerDecision : byte
    {
        YieldToObjective = 0,
        KeepCurrentIntercept = 1,
        SetNewInterceptAnchor = 2
    }

    public enum AttackingArmorStandoffDecision : byte
    {
        HoldStandoff = 0,
        ReleaseToCloseSupport = 1,
        StayReleased = 2
    }

    public enum PostRepairReboardAction : byte
    {
        Release = 0,
        BoardImmediately = 1,
        MoveToReboard = 2
    }

    public enum StaticEmplacementDismountAction : byte
    {
        Stay = 0,
        TemporaryStepOff = 1,
        PermanentRelease = 2
    }

    public enum StaticEmplacementReboardAction : byte
    {
        BoardNow = 0,
        WaitKeepingBinding = 1,
        PermanentRelease = 2
    }

    public enum TankUnstickAction : byte
    {
        None = 0,
        ForwardAssist = 1,
        ReverseNudgeAndRepath = 2
    }
}
