using System;
using System.Runtime.CompilerServices;

namespace EasyRed2HumanAI.Logic
{
    public enum InfantryPose : byte
    {
        Standing = 0,
        Crouch = 1,
        Prone = 2
    }

    internal enum VoiceCalloutClass : byte
    {
        Other = 0,
        SpotInfantry = 1,
        SpotArmor = 2,
        SpotArtillery = 3,
        CombatUrgent = 4,
        TacticalNonUrgent = 5
    }

    internal struct VoiceEngagementCluster
    {
        public float X;
        public float Z;
        public float LastCombatTime;
        public float InfantrySpottedTime;
        public float ArmorSpottedTime;
        public float ArtillerySpottedTime;
        public float LastNonUrgentBarkX;
        public float LastNonUrgentBarkZ;
        public float LastNonUrgentBarkTime;
        public bool Active;
        public bool HasInfantrySpotted;
        public bool HasArmorSpotted;
        public bool HasArtillerySpotted;
        public bool HasNonUrgentBark;
    }

    internal struct RecentGunfireEntry
    {
        public IntPtr ShooterPtr;
        public float PosX;
        public float PosY;
        public float PosZ;
        public string Faction;
        public float FiredTime;
        public float MaxAudibleRadius;
        public bool IsExplosionImpact;
    }

    /// <summary>
    /// Pure vision, acoustic ring-buffer, night darkness, disguise, suppression window,
    /// and close-proximity wake decision policies (zero engine dependencies).
    /// </summary>
    public static class VisionAcousticsPolicy
    {
        public const int GunfireRingSize = 64;
        public const int GunfireRingMask = GunfireRingSize - 1;

        internal static void RecordAcousticRingEntry(
            RecentGunfireEntry[] ring,
            ref int head,
            ref float lastExplosionTime,
            IntPtr sourceKey,
            float posX,
            float posY,
            float posZ,
            string fac,
            float now,
            float maxAudibleRadius,
            bool isExplosionImpact)
        {
            if (ring == null || ring.Length < GunfireRingSize)
                return;

            if (isExplosionImpact && now > lastExplosionTime)
                lastExplosionTime = now;

            if (!isExplosionImpact)
            {
                // Coalesce rapid-fire bursts from the same shooter/turret so one MG42 doesn't evict 63 other shooters
                for (int i = 0; i < GunfireRingSize; i++)
                {
                    if (!ring[i].IsExplosionImpact && ring[i].ShooterPtr == sourceKey)
                    {
                        ring[i].PosX = posX;
                        ring[i].PosY = posY;
                        ring[i].PosZ = posZ;
                        ring[i].Faction = fac;
                        ring[i].FiredTime = now;
                        ring[i].MaxAudibleRadius = maxAudibleRadius;
                        return;
                    }
                }
            }

            int slot = head & GunfireRingMask;
            head = (slot + 1) & GunfireRingMask;
            ring[slot] = new RecentGunfireEntry
            {
                ShooterPtr = sourceKey,
                PosX = posX,
                PosY = posY,
                PosZ = posZ,
                Faction = fac,
                FiredTime = now,
                MaxAudibleRadius = maxAudibleRadius,
                IsExplosionImpact = isExplosionImpact
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateHumanSquintHalfFov(float dist, float closeOmniRange, float midMaxDist, float midHalfFov, float longHalfFov)
        {
            float omniRadius = LogicMath.Clamp(closeOmniRange, 6.0f, 14.0f);
            if (dist <= omniRadius)
                return 180.0f;

            float nearBandEnd = LogicMath.Max(omniRadius + 14.0f, 34.0f);
            if (dist <= nearBandEnd)
            {
                float tNear = (dist - omniRadius) / (nearBandEnd - omniRadius);
                return LogicMath.Lerp(136.0f, LogicMath.Max(midHalfFov, 90.0f), tNear);
            }

            float midEnd = LogicMath.Max(nearBandEnd + 25.0f, midMaxDist);
            if (dist <= midEnd)
            {
                float tMid = (dist - nearBandEnd) / (midEnd - nearBandEnd);
                return LogicMath.Lerp(LogicMath.Max(midHalfFov, 90.0f), LogicMath.Min(midHalfFov, 64.0f), tMid);
            }

            float farEnd = LogicMath.Max(midEnd + 95.0f, 210.0f);
            float tFar = LogicMath.Clamp01((dist - midEnd) / (farEnd - midEnd));
            return LogicMath.Lerp(LogicMath.Min(midHalfFov, 64.0f), LogicMath.Clamp(longHalfFov, 26.0f, 52.0f), tFar);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ApplyQuietFlankerCloseFovCap(
            float baseHalfFov,
            float dist,
            bool isQuietCrouchOrProneFlanker,
            bool isActiveUnderFireAttacker)
        {
            if (!isQuietCrouchOrProneFlanker || isActiveUnderFireAttacker || dist <= 2.5f)
                return baseHalfFov;
            return baseHalfFov > 105.0f ? 105.0f : baseHalfFov;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ApplyDefenderAndNightFovAdjustments(
            float baseHalfFov,
            float dist,
            float closeOmni,
            bool isAsymmetricDefender,
            float night01,
            bool targetMuzzleFlare)
        {
            float halfFov = baseHalfFov;
            if (isAsymmetricDefender && halfFov < 110.0f)
                halfFov = LogicMath.Min(110.0f, halfFov + 8.0f);

            if (night01 > 0.05f)
            {
                if (targetMuzzleFlare)
                {
                    if (halfFov < 102.0f)
                        halfFov = LogicMath.Min(102.0f, halfFov + 8.0f * night01);
                }
                else if (dist > closeOmni)
                {
                    halfFov *= LogicMath.Lerp(1.0f, 0.74f, night01);
                }
            }

            return halfFov;
        }

        internal static void ComputeNightDarknessAndSightFloor(
            float dayMult,
            float nvMult,
            float clouds,
            float lightning,
            float nightSliderMult,
            out float darkness01,
            out float silentFloorMult)
        {
            float clampedSlider = LogicMath.Clamp(nightSliderMult > 0.01f ? nightSliderMult : 1.0f, 0.35f, 2.0f);
            float clampedDay = LogicMath.Clamp01(dayMult);
            float clampedNv = LogicMath.Clamp(nvMult, 0.10f, 1.0f);

            // Scale silent-stealth night sight floor directly from vanilla's Night Light difficulty slider:
            // 0.5x (Realistic pitch dark) -> ~0.18x (floor 0.17x), 1.0x (Normal) -> 0.30x, 1.3x+ (Bright/Easy) -> up to 0.42x.
            if (clampedSlider < 1.0f)
                silentFloorMult = LogicMath.Clamp(LogicMath.Lerp(0.17f, 0.30f, LogicMath.InverseLerp(0.35f, 1.0f, clampedSlider)), 0.17f, 0.30f);
            else
                silentFloorMult = LogicMath.Clamp(LogicMath.Lerp(0.30f, 0.42f, LogicMath.InverseLerp(1.0f, 1.50f, clampedSlider)), 0.30f, 0.42f);

            if (clampedDay >= 0.78f && clampedNv >= 0.92f)
            {
                darkness01 = 0f;
                return;
            }

            float darkFromDay = 1.0f - LogicMath.InverseLerp(0.05f, 0.78f, clampedDay);
            float darkFromNv = 1.0f - LogicMath.InverseLerp(0.16f, 0.92f, clampedNv);
            float darkness = LogicMath.Clamp01(darkFromDay * 0.68f + darkFromNv * 0.32f);
            darkness = LogicMath.Clamp01(darkness * (1.0f + 0.18f * LogicMath.Clamp01(clouds)));

            if (clampedSlider < 1.0f)
            {
                // Darker night slider boosts effective darkness slightly without washing out bright clearings.
                float deepen = 1.0f + 0.25f * LogicMath.InverseLerp(1.0f, 0.35f, clampedSlider);
                darkness = LogicMath.Clamp01(darkness * deepen);
            }
            else if (clampedSlider > 1.0f)
            {
                float ease = 1.0f - 0.28f * LogicMath.InverseLerp(1.0f, 1.60f, clampedSlider);
                darkness = LogicMath.Clamp01(darkness * ease);
            }

            float clampedLightning = LogicMath.Clamp01(lightning);
            if (clampedLightning > 0.12f)
                darkness *= LogicMath.Clamp01(1.0f - 0.75f * clampedLightning);

            darkness01 = darkness;
        }

        public static bool EvaluateDisguiseStateStep(
            bool wearingEnemyUniform,
            bool harmedEnemyThisTick,
            bool anyEnemyWithin35m,
            bool anyEnemyHasLos,
            float now,
            float clearSince,
            bool prevBlown,
            out bool newBlown,
            out float newClearSince,
            out float clearProgressSec)
        {
            if (!wearingEnemyUniform)
            {
                newBlown = false;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return false;
            }

            if (harmedEnemyThisTick)
            {
                newBlown = true;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            if (!prevBlown)
            {
                newBlown = false;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            if (anyEnemyWithin35m || anyEnemyHasLos)
            {
                newBlown = true;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            float start = clearSince > 0f ? clearSince : now;
            float elapsed = now >= start ? (now - start) : 0f;
            if (elapsed >= 20.0f)
            {
                newBlown = false;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            newBlown = true;
            newClearSince = start;
            clearProgressSec = elapsed;
            return true;
        }

        internal static float ComputeFootstepAudibleRadius(InfantryPose pose, bool isSprinting)
        {
            if (pose == InfantryPose.Prone)
                return 0f;
            if (pose == InfantryPose.Crouch)
                return isSprinting ? 7.0f : 4.5f;
            return isSprinting ? 18.0f : 11.5f;
        }

        public static float ComputeVoiceCalloutBaseRadius(bool isUrgentOrShout)
        {
            return isUrgentOrShout ? 19.0f : 16.0f;
        }

        public static float ComputeVoiceAudibleRadius(bool isUrgentOrShout, float rain01, float deafening01)
        {
            float baseR = ComputeVoiceCalloutBaseRadius(isUrgentOrShout);
            float rainMult = LogicMath.Lerp(1.0f, 0.55f, LogicMath.Clamp01(rain01));
            float deafMult = LogicMath.Lerp(1.0f, 0.25f, LogicMath.Clamp01(deafening01));
            return LogicMath.Clamp(baseR * rainMult * deafMult, 0.0f, 20.0f);
        }

        internal static bool EvaluateFriendlyGunfireGlanceEligibility(
            bool featureEnabled,
            bool observerHasActiveContact,
            bool cueIsHumanPlayer,
            bool cueIsDisguised,
            bool sameSquad,
            float cueAgeSec,
            float absDy,
            float horizDistSq,
            int botHashMod100,
            int jitterSeedSigned7,
            out float priorityScore,
            out float jitterDeg)
        {
            priorityScore = float.MaxValue;
            jitterDeg = 0f;
            if (!featureEnabled || observerHasActiveContact)
                return false;
            if (cueAgeSec < 0f || cueAgeSec > 3.0f || absDy > 4.5f)
                return false;
            if (cueIsDisguised && !sameSquad)
                return false;
            if (horizDistSq < 0.01f)
                return false;

            float maxR = (cueIsHumanPlayer && sameSquad) ? 18.0f : 14.0f;
            if (horizDistSq > maxR * maxR)
                return false;

            int acceptPct = (cueIsHumanPlayer && sameSquad) ? 75 : 50;
            if (botHashMod100 < 0 || botHashMod100 >= acceptPct)
                return false;

            float weight = (cueIsHumanPlayer && sameSquad)
                ? 0.25f
                : ((cueIsHumanPlayer || sameSquad) ? 0.60f : 1.0f);
            priorityScore = horizDistSq * weight;
            int clampedSeed = jitterSeedSigned7 < -7 ? -7 : (jitterSeedSigned7 > 7 ? 7 : jitterSeedSigned7);
            jitterDeg = clampedSeed;
            return true;
        }

        internal static float ComputeEffectiveSoldierSightRange(
            InfantryPose pose,
            bool aware,
            bool preserveStanceInCombat,
            float standingRange,
            float crouchRange,
            float proneRange,
            float combatAwareMult,
            float night01,
            float vanillaNightDenom,
            float sinceShot,
            float firingBonus,
            float camoMultiplier,
            float opticMultiplier,
            float silentFloorMult = 0.30f)
        {
            float baseDist;
            if (!aware || preserveStanceInCombat)
            {
                switch (pose)
                {
                    case InfantryPose.Standing:
                        baseDist = standingRange;
                        break;
                    case InfantryPose.Crouch:
                        baseDist = crouchRange;
                        break;
                    case InfantryPose.Prone:
                        baseDist = proneRange;
                        break;
                    default:
                        baseDist = standingRange;
                        break;
                }

                if (aware)
                    baseDist *= combatAwareMult;
            }
            else
            {
                baseDist = 300.0f;
            }

            if (night01 > 0.05f)
            {
                float denom = LogicMath.Max(0.25f, vanillaNightDenom);
                float floorMult = LogicMath.Clamp(silentFloorMult, 0.15f, 0.55f);
                float silentNightDist = baseDist * LogicMath.Lerp(1.0f, floorMult, night01);
                if (sinceShot >= 0f && sinceShot <= 1.85f)
                {
                    // Active muzzle flare in darkness: pops starkly against night sky/ground (155m-215m in FOV cone),
                    // decaying rapidly over 1.85s so night shoot-and-scoot stealth works once firing stops!
                    float flare01 = 1.0f - (sinceShot / 1.85f);
                    float flarePeakDist = baseDist * LogicMath.Lerp(1.0f, 0.72f, night01) + LogicMath.Lerp(85f, 130f, night01);
                    float worldTargetDist = LogicMath.Lerp(silentNightDist, flarePeakDist, flare01);
                    return (worldTargetDist * camoMultiplier * opticMultiplier) / denom;
                }
                return (silentNightDist * camoMultiplier * opticMultiplier) / denom;
            }

            return (baseDist + firingBonus) * camoMultiplier * opticMultiplier;
        }

        internal static float ComputeFiringRevealVisibilityBonus(
            float baseBonus,
            float duration,
            float elapsed,
            bool triggerPressed,
            bool isUsingBipod,
            bool isMachineGunner,
            bool shooterInSoftOrFoliageCover = false,
            bool shooterBehindHardCover = false,
            bool observerFacingFlashWithin35Deg = false)
        {
            if (duration <= 0f)
                return 0f;

            float effDuration = isUsingBipod ? duration * 1.65f : duration;
            float effBonus = isUsingBipod ? (baseBonus + (isMachineGunner ? 45.0f : 25.0f)) : baseBonus;
            float decay;
            if (triggerPressed)
            {
                decay = 1.0f;
            }
            else if (elapsed >= 0f && elapsed < effDuration)
            {
                decay = 1.0f - (elapsed / effDuration);
            }
            else
            {
                return 0f;
            }

            float foliageAssist = (!shooterBehindHardCover && shooterInSoftOrFoliageCover && observerFacingFlashWithin35Deg)
                ? 14.0f
                : 0f;
            return (effBonus + foliageAssist) * decay;
        }

        internal static int ComputeBlastSuppressionAmount(
            int baseAmount,
            float distMeters,
            float blastRadius,
            bool blockedBySolidCover)
        {
            float fireballRadius = LogicMath.Max(2.2f, blastRadius * 0.40f);
            if (distMeters >= 0f && distMeters <= fireballRadius)
                return baseAmount;
            if (blockedBySolidCover)
                return LogicMath.MaxInt(4, LogicMath.RoundToInt(baseAmount * 0.35f));
            return baseAmount;
        }

        internal static float ComputeLastKnownSuppressionWindowSeconds(
            bool isDedicatedGunner,
            bool isManualBoltOperated,
            int ammoLeft,
            bool isLowHpOrSuppressed)
        {
            if (ammoLeft <= 3 || isLowHpOrSuppressed)
                return 0f;
            if (isDedicatedGunner)
                return ammoLeft >= 12 ? 4.8f : 3.5f;
            return isManualBoltOperated ? 1.6f : 2.25f;
        }

        internal static bool ShouldShareLastSeenDoorwayCallout(
            bool isDefendingSquad,
            bool isAlive,
            bool hasSurrendered,
            float now,
            float nextCalloutTime,
            float lastSeenAge,
            bool wasInfantry,
            float targetDistSq)
        {
            if (!isDefendingSquad || !isAlive || hasSurrendered || !wasInfantry)
                return false;
            if (now < nextCalloutTime || lastSeenAge < 0.25f || lastSeenAge > 1.80f)
                return false;
            return targetDistSq >= 4.0f * 4.0f && targetDistSq <= 85.0f * 85.0f;
        }

        internal static bool ShouldUseUnseenIncomingBearingOnly(
            float now,
            float underFireStartedAt,
            float underFireUntil,
            bool attackerCurrentlyVisible,
            out bool windowExpired)
        {
            windowExpired = false;
            if (attackerCurrentlyVisible)
                return false;
            if (now >= underFireUntil || underFireStartedAt <= 0f)
            {
                windowExpired = true;
                return false;
            }
            if ((now - underFireStartedAt) > 5.5f)
            {
                windowExpired = true;
                return false;
            }
            return true;
        }

        internal static bool EvaluateStationaryWatchDirectionSwitch(
            float now,
            float holdUntil,
            bool hasExistingDir,
            float angleDeltaDeg,
            bool isUrgentThreat)
        {
            if (!hasExistingDir || isUrgentThreat)
                return true;

            return now >= holdUntil && angleDeltaDeg >= 32.0f;
        }

        internal static bool ShouldTriggerCloseProximityWake(
            float botPosX,
            float botPosY,
            float botPosZ,
            float botFwdX,
            float botFwdZ,
            float enemyPosX,
            float enemyPosY,
            float enemyPosZ,
            InfantryPose enemyPose,
            bool enemyIsSprinting,
            float maxFrontalDist = 25.0f,
            float maxPointBlankDist = 6.0f,
            float frontalHalfAngleDeg = 85.0f)
        {
            if (LogicMath.Abs(enemyPosY - botPosY) > 6.5f)
                return false;

            float dx = enemyPosX - botPosX;
            float dz = enemyPosZ - botPosZ;
            float distSq = dx * dx + dz * dz;
            if (distSq > maxFrontalDist * maxFrontalDist)
                return false;

            if (distSq < 0.04f)
                return true;

            if (LogicMath.HorizAngleDeg(botFwdX, botFwdZ, dx, dz) <= frontalHalfAngleDeg)
                return true;

            if (distSq <= maxPointBlankDist * maxPointBlankDist)
                return enemyPose != InfantryPose.Prone && !(enemyPose == InfantryPose.Crouch && !enemyIsSprinting);

            return false;
        }

        internal static bool ShouldWakeBotForCloseEnemy(
            bool hasVisibleTarget,
            float currentTargetDist,
            float candidateDistSq)
        {
            if (!hasVisibleTarget)
                return true;

            if (candidateDistSq > 18.0f * 18.0f)
                return false;

            float candDist = LogicMath.Sqrt(candidateDistSq);
            if (candDist <= 12.0f)
            {
                if (currentTargetDist <= 0.1f || currentTargetDist > 16.0f)
                    return true;
                return currentTargetDist > candDist + 5.5f;
            }

            return currentTargetDist > candDist + 10.0f;
        }

        internal static bool ShouldProcessUrgentWakeFrame(int wakeCount, int connectedPlayers, float dt)
        {
            return wakeCount > 0 && ((connectedPlayers < 4 && dt < 0.042f) || (connectedPlayers >= 4 && dt < 0.025f));
        }

        internal static int ComputeMaxUrgentWakesThisFrame(int wakeCount, int connectedPlayers, float dt)
        {
            if (!ShouldProcessUrgentWakeFrame(wakeCount, connectedPlayers, dt))
                return 0;

            if (connectedPlayers < 4 && dt < 0.014f && wakeCount >= 4)
                return 2;

            return 1;
        }

        public static bool ShouldEnqueueUnderFireWake(
            bool hasVisibleTarget,
            bool alreadyTargetingAttacker,
            bool isFireBlocked,
            bool directHit,
            float incomingDistMeters,
            float curTargetDistMeters,
            float now,
            float lastWakeTime)
        {
            if (!hasVisibleTarget)
                return true;

            if (alreadyTargetingAttacker)
                return false;

            if (lastWakeTime > 0f && now >= lastWakeTime && (now - lastWakeTime) < 0.45f)
                return false;

            if (isFireBlocked || directHit)
                return true;

            return incomingDistMeters > 0f &&
                   incomingDistMeters <= 32.0f &&
                   (curTargetDistMeters > incomingDistMeters + 4.0f || curTargetDistMeters > 22.0f);
        }

        public static bool ShouldAllowUnderFireTurnWhileFireBlocked(
            bool hasFireableEnemy,
            bool underFireActive,
            bool ffBlocked,
            bool wallBlocked,
            bool alreadyTargetingAttacker)
        {
            return hasFireableEnemy &&
                   underFireActive &&
                   (ffBlocked || wallBlocked) &&
                   !alreadyTargetingAttacker;
        }

        public static bool ShouldEnqueuePostTurnUnderFireWake(
            bool underFireActive,
            bool hasVisibleTarget,
            bool blockedUnderFireOverride,
            float angleToWatchDirDeg,
            bool wasTurningToWatch,
            float now,
            float underFireStartedAt,
            float lastWakeStamp,
            float lastPostTurnWakeTime)
        {
            if (!underFireActive || angleToWatchDirDeg > 26.0f)
                return false;

            if (hasVisibleTarget && !blockedUnderFireOverride)
                return false;

            bool initialWindowElapsed = underFireStartedAt > 0f &&
                                        now >= underFireStartedAt &&
                                        (now - underFireStartedAt) >= 0.38f;
            if (!wasTurningToWatch && !initialWindowElapsed)
                return false;

            if (lastPostTurnWakeTime > 0f && now >= lastPostTurnWakeTime && (now - lastPostTurnWakeTime) < 0.75f)
                return false;

            bool newBurst = underFireStartedAt > 0f && Math.Abs(underFireStartedAt - lastWakeStamp) > 0.05f;
            bool refreshWindow = lastPostTurnWakeTime <= 0f ||
                                 now < lastPostTurnWakeTime ||
                                 (now - lastPostTurnWakeTime) >= 1.25f;
            return newBurst || refreshWindow;
        }

        // ============================================================================
        // VOICE INDIVIDUALISM ("FULL VOCAL PERSONA")
        // Pure deterministic pitch bell-curve, personal timbre/volume, stress/armor
        // filtering, and coherent per-soldier take selection.
        // ============================================================================
        internal enum VoiceTimbreClass : byte
        {
            Neutral = 0,
            Warm = 1,
            Crisp = 2,
        }

        internal readonly struct VoicePersonaProfile
        {
            public readonly float BasePitch;
            public readonly VoiceTimbreClass TimbreClass;
            public readonly float LowPassCutoffHz;
            public readonly float HighPassCutoffHz;
            public readonly float BaseVolumeMult;
            public readonly int PreferredTakeSlot;

            public VoicePersonaProfile(
                float basePitch,
                VoiceTimbreClass timbreClass,
                float lowPassCutoffHz,
                float highPassCutoffHz,
                float baseVolumeMult,
                int preferredTakeSlot)
            {
                BasePitch = basePitch;
                TimbreClass = timbreClass;
                LowPassCutoffHz = lowPassCutoffHz;
                HighPassCutoffHz = highPassCutoffHz;
                BaseVolumeMult = baseVolumeMult;
                PreferredTakeSlot = preferredTakeSlot;
            }
        }

        internal static float ClampVoicePitchSpread(float rawSpread)
        {
            return LogicMath.Clamp(rawSpread, 0.0f, 0.50f);
        }

        internal static VoicePersonaProfile ComputeVoicePersonaProfile(uint identityHash, int bornYear, float rawPitchSpread)
        {
            float spread = ClampVoicePitchSpread(rawPitchSpread);
            float basePitch = 1.0f;
            if (spread > 0.0005f)
            {
                float u1 = (identityHash & 0xFFFFu) / 65535.0f;
                float u2 = ((identityHash >> 16) & 0xFFFFu) / 65535.0f;
                float tri = u1 + u2 - 1.0f;
                float ageBias = (bornYear >= 1895 && bornYear <= 1928)
                    ? LogicMath.Clamp((bornYear - 1915) / 12.0f, -1.0f, 1.0f) * (spread * 0.14f)
                    : 0.0f;
                basePitch = LogicMath.Clamp(1.0f + tri * spread + ageBias, 1.0f - spread, 1.0f + spread);
            }

            uint tHash = identityHash ^ 0x9E3779B9u;
            tHash ^= tHash >> 16;
            tHash *= 0x85ebca6bu;
            tHash ^= tHash >> 13;
            tHash *= 0xc2b2ae35u;
            tHash ^= tHash >> 16;

            uint bucket = tHash % 10u;
            float timbreUnit = ((tHash >> 8) & 0xFFu) / 255.0f;
            VoiceTimbreClass timbreClass;
            float lpfHz;
            float hpfHz;
            if (bucket <= 3u)
            {
                timbreClass = VoiceTimbreClass.Warm;
                lpfHz = 22000.0f;
                hpfHz = 10.0f;
            }
            else if (bucket <= 6u)
            {
                timbreClass = VoiceTimbreClass.Neutral;
                lpfHz = 22000.0f;
                hpfHz = 10.0f;
            }
            else
            {
                timbreClass = VoiceTimbreClass.Crisp;
                lpfHz = 22000.0f;
                hpfHz = 135.0f + timbreUnit * 55.0f;
            }

            float volUnit = ((tHash >> 16) & 0xFFu) / 255.0f;
            float baseVol = 0.93f + volUnit * 0.14f;
            int takeSlot = (int)((tHash >> 24) & 0xFFu);

            return new VoicePersonaProfile(basePitch, timbreClass, lpfHz, hpfHz, baseVol, takeSlot);
        }

        internal static void ComputeEffectiveVoiceCalloutParams(
            in VoicePersonaProfile persona,
            float rawPitchSpread,
            float lineInflectionSigned1,
            bool isInjured,
            float suppression,
            bool inEnclosedArmor,
            bool isFpsPlayer,
            bool isStealthCrouch,
            out float finalPitch,
            out float lowPassHz,
            out float highPassHz,
            out float distortionLevel,
            out float volumeMult)
        {
            float spread = ClampVoicePitchSpread(rawPitchSpread);
            if (spread <= 0.0005f)
            {
                finalPitch = 1.0f;
            }
            else
            {
                float infl = LogicMath.Clamp(lineInflectionSigned1, -1.0f, 1.0f) * LogicMath.Min(0.005f, spread * 0.16f);
                float stressLift = (isInjured || suppression >= 60.0f) ? LogicMath.Min(0.008f, spread * 0.23f) : 0.0f;
                float maxDev = LogicMath.Min(0.55f, spread + 0.008f);
                finalPitch = LogicMath.Clamp(
                    persona.BasePitch + infl + stressLift,
                    LogicMath.Max(0.45f, 1.0f - maxDev),
                    LogicMath.Min(1.55f, 1.0f + maxDev));
            }

            lowPassHz = 22000.0f;
            highPassHz = persona.HighPassCutoffHz;
            distortionLevel = 0.0f;
            volumeMult = persona.BaseVolumeMult;

            if (isFpsPlayer && !inEnclosedArmor)
            {
                highPassHz = 10.0f;
                distortionLevel = 0.0f;
                volumeMult = 1.0f;
            }

            if (inEnclosedArmor)
            {
                lowPassHz = persona.LowPassCutoffHz;
                if (isFpsPlayer)
                {
                    lowPassHz = LogicMath.Min(lowPassHz, 5800.0f);
                    highPassHz = LogicMath.Max(highPassHz, 215.0f);
                    distortionLevel = LogicMath.Max(distortionLevel, 0.055f);
                }
                else
                {
                    lowPassHz = LogicMath.Min(lowPassHz, 4800.0f);
                    highPassHz = LogicMath.Max(highPassHz, 290.0f);
                    distortionLevel = LogicMath.Max(distortionLevel, 0.085f);
                }
            }

            if (isInjured || suppression >= 60.0f)
            {
                float stressDist = isInjured ? 0.09f : (suppression >= 85.0f ? 0.08f : 0.055f);
                if (isFpsPlayer && !inEnclosedArmor)
                    stressDist = LogicMath.Min(stressDist, 0.045f);
                distortionLevel = LogicMath.Max(distortionLevel, stressDist);
                highPassHz = LogicMath.Max(highPassHz, isFpsPlayer ? 150.0f : 195.0f);
                if (!isFpsPlayer && suppression >= 60.0f)
                    volumeMult *= 1.05f;
            }

            if (isStealthCrouch && !isInjured && suppression < 25.0f)
                volumeMult *= 0.88f;

            volumeMult = LogicMath.Clamp(volumeMult, 0.82f, 1.12f);
        }

        internal static int SelectConsistentVoiceTakeIndex(int clipCount, int preferredTakeSlot, uint takeSeq)
        {
            if (clipCount <= 1)
                return 0;

            int baseIdx = ((preferredTakeSlot % clipCount) + clipCount) % clipCount;
            if (clipCount == 2)
                return baseIdx;

            return (baseIdx + (int)(takeSeq & 1u)) % clipCount;
        }

        private static int FindNearestActiveVoiceCluster(
            VoiceEngagementCluster[] clusters,
            float now,
            float posX,
            float posZ,
            float radiusMeters,
            float lullExpireSec,
            out int allocIdx)
        {
            allocIdx = -1;
            int bestIdx = -1;
            float bestDistSq = radiusMeters * radiusMeters;
            float oldestTime = float.MaxValue;
            int oldestIdx = 0;

            for (int i = 0; i < clusters.Length; i++)
            {
                ref VoiceEngagementCluster c = ref clusters[i];
                if (c.Active && (now < c.LastCombatTime || (now - c.LastCombatTime) > lullExpireSec))
                    c.Active = false;

                if (!c.Active)
                {
                    if (allocIdx < 0)
                        allocIdx = i;
                    continue;
                }

                if (c.LastCombatTime < oldestTime)
                {
                    oldestTime = c.LastCombatTime;
                    oldestIdx = i;
                }

                float dx = c.X - posX;
                float dz = c.Z - posZ;
                float dSq = dx * dx + dz * dz;
                if (dSq <= bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }

            if (allocIdx < 0)
                allocIdx = oldestIdx;
            return bestIdx;
        }

        /// <summary>
        /// Evaluates whether an AI spotting callout should play for a same-side engagement cluster
        /// using independent per-class cooldowns (~15s infantry / ~18s active combat, ~20s armor/artillery)
        /// so ongoing firefights do not permanently silence "enemy spotted" barks.
        /// </summary>
        internal static bool EvaluateAndRecordSpottingCallout(
            VoiceEngagementCluster[] clusters,
            float now,
            float posX,
            float posZ,
            VoiceCalloutClass spotClass,
            bool activeEmergentCombatNearby,
            float clusterRadiusMeters = 45.0f,
            float lullExpireSec = 22.0f,
            float infantrySpotCooldownSec = 15.0f,
            float heavySpotCooldownSec = 20.0f)
        {
            if (clusters == null || clusters.Length == 0 || now < 0f)
                return true;

            int idx = FindNearestActiveVoiceCluster(
                clusters,
                now,
                posX,
                posZ,
                clusterRadiusMeters,
                lullExpireSec,
                out int allocIdx);

            if (idx < 0)
            {
                idx = allocIdx;
                clusters[idx] = new VoiceEngagementCluster
                {
                    X = posX,
                    Z = posZ,
                    LastCombatTime = now,
                    Active = true
                };
            }

            ref VoiceEngagementCluster cl = ref clusters[idx];
            cl.LastCombatTime = now;

            if (spotClass == VoiceCalloutClass.SpotArmor)
            {
                if (cl.HasArmorSpotted && now >= cl.ArmorSpottedTime && (now - cl.ArmorSpottedTime) < heavySpotCooldownSec)
                    return false;
                cl.HasArmorSpotted = true;
                cl.ArmorSpottedTime = now;
                return true;
            }

            if (spotClass == VoiceCalloutClass.SpotArtillery)
            {
                if (cl.HasArtillerySpotted && now >= cl.ArtillerySpottedTime && (now - cl.ArtillerySpottedTime) < heavySpotCooldownSec)
                    return false;
                cl.HasArtillerySpotted = true;
                cl.ArtillerySpottedTime = now;
                return true;
            }

            float effInfCooldown = activeEmergentCombatNearby ? (infantrySpotCooldownSec + 3.0f) : infantrySpotCooldownSec;
            if (cl.HasInfantrySpotted && now >= cl.InfantrySpottedTime && (now - cl.InfantrySpottedTime) < effInfCooldown)
                return false;

            cl.HasInfantrySpotted = true;
            cl.InfantrySpottedTime = now;
            return true;
        }

        /// <summary>
        /// Refreshes the combat activity timestamp of the enclosing engagement cluster when gunfire/damage/urgent barks occur.
        /// </summary>
        internal static void TouchEngagementClusterCombat(
            VoiceEngagementCluster[] clusters,
            float now,
            float posX,
            float posZ,
            float clusterRadiusMeters = 50.0f,
            float lullExpireSec = 22.0f)
        {
            if (clusters == null || clusters.Length == 0 || now < 0f)
                return;

            int idx = FindNearestActiveVoiceCluster(
                clusters,
                now,
                posX,
                posZ,
                clusterRadiusMeters,
                lullExpireSec,
                out int allocIdx);

            if (idx >= 0)
            {
                clusters[idx].LastCombatTime = now;
                return;
            }

            clusters[allocIdx] = new VoiceEngagementCluster
            {
                X = posX,
                Z = posZ,
                LastCombatTime = now,
                Active = true
            };
        }

        /// <summary>
        /// Spaces out non-urgent same-side AI tactical barks across adjacent squads within <paramref name="spacingRadiusMeters"/>
        /// while leaving urgent combat/grenade/medic lines unaffected.
        /// </summary>
        internal static bool TryConsumeSpatialNonUrgentBark(
            VoiceEngagementCluster[] clusters,
            float now,
            float posX,
            float posZ,
            float spacingRadiusMeters = 32.0f,
            float spacingCooldownSec = 2.75f,
            float lullExpireSec = 22.0f)
        {
            if (clusters == null || clusters.Length == 0 || now < 0f)
                return true;

            float spacingSq = spacingRadiusMeters * spacingRadiusMeters;
            for (int i = 0; i < clusters.Length; i++)
            {
                ref VoiceEngagementCluster c = ref clusters[i];
                if (!c.Active || now < c.LastCombatTime || (now - c.LastCombatTime) > lullExpireSec)
                    continue;
                if (!c.HasNonUrgentBark || now < c.LastNonUrgentBarkTime || (now - c.LastNonUrgentBarkTime) >= spacingCooldownSec)
                    continue;

                float dx = c.LastNonUrgentBarkX - posX;
                float dz = c.LastNonUrgentBarkZ - posZ;
                if ((dx * dx + dz * dz) <= spacingSq)
                    return false;
            }

            int idx = FindNearestActiveVoiceCluster(
                clusters,
                now,
                posX,
                posZ,
                50.0f,
                lullExpireSec,
                out int allocIdx);
            if (idx < 0)
            {
                idx = allocIdx;
                clusters[idx] = new VoiceEngagementCluster
                {
                    X = posX,
                    Z = posZ,
                    Active = true
                };
            }

            ref VoiceEngagementCluster cl = ref clusters[idx];
            cl.LastCombatTime = now;
            cl.LastNonUrgentBarkX = posX;
            cl.LastNonUrgentBarkZ = posZ;
            cl.LastNonUrgentBarkTime = now;
            cl.HasNonUrgentBark = true;
            return true;
        }

        /// <summary>
        /// Identifies repeatable tactical/squad order barks (<c>VoiceManager.VoiceClip</c> integer IDs)
        /// that should respect a per-soldier repeat cooldown.
        /// </summary>
        public static bool IsRepeatableOrderVoiceClip(int voiceClipId)
        {
            switch (voiceClipId)
            {
                case 17: // imCharging
                case 20: // moveThere
                case 21: // attackThere
                case 22: // charge
                case 23: // attackThatTank
                case 24: // attackThatVehicle
                case 25: // followMe
                case 26: // letsSpreadOut
                case 29: // timeToRetreat
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Enforces a per-soldier cooldown on repeatable AI squad/unit order barks (12.0s for the same clip,
        /// 3.5s between distinct order clips) while never throttling human players or non-order clips.
        /// </summary>
        public static bool ShouldThrottleRepeatedSoldierOrderBark(
            bool isOrderClip,
            int clipId,
            int lastOrderClipId,
            float lastOrderTime,
            float now,
            bool isHumanPlayer)
        {
            if (!isOrderClip || isHumanPlayer || lastOrderTime <= 0f || now < lastOrderTime)
                return false;

            float elapsed = now - lastOrderTime;
            if (clipId == lastOrderClipId && elapsed < 12.0f)
                return true;

            return elapsed < 3.5f;
        }

        /// <summary>
        /// Returns true when an LOS/muzzle environment check must ignore vehicle colliders because
        /// the target is either a wheeled/tracked vehicle or an exposed static emplacement gunner seated on one.
        /// </summary>
        public static bool ShouldTreatInfantryTargetAsVehicleMountedForLos(
            bool targetIsWheeledOrTank,
            bool targetIsExposedStaticGunner)
        {
            return targetIsWheeledOrTank || targetIsExposedStaticGunner;
        }

        /// <summary>
        /// Computes squared distance from point P to line segment A-B, outputting clamped segment parameter t in [0..1].
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputePointToSegmentDistanceSq(
            float px,
            float py,
            float pz,
            float ax,
            float ay,
            float az,
            float bx,
            float by,
            float bz,
            out float t)
        {
            float abx = bx - ax;
            float aby = by - ay;
            float abz = bz - az;
            float lenSq = abx * abx + aby * aby + abz * abz;
            if (lenSq <= 1e-4f)
            {
                t = 1.0f;
                float dxb = px - bx;
                float dyb = py - by;
                float dzb = pz - bz;
                return dxb * dxb + dyb * dyb + dzb * dzb;
            }

            float proj = ((px - ax) * abx + (py - ay) * aby + (pz - az) * abz) / lenSq;
            t = LogicMath.Clamp01(proj);
            float cx = ax + abx * t;
            float cy = ay + aby * t;
            float cz = az + abz * t;
            float dx = px - cx;
            float dy = py - cy;
            float dz = pz - cz;
            return dx * dx + dy * dy + dz * dz;
        }

        /// <summary>
        /// Returns true when a projectile should trigger a near-miss / whiz-by alert either because its
        /// impact point landed within impactRadius or its flight path passed within whizRadiusMeters.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool ShouldTriggerBulletNearMissOrWhizBy(
            float impactDistSq,
            float impactRadiusSq,
            float segDistSq,
            float segT,
            float whizRadiusMeters,
            float bulletTravelDistSq)
        {
            if (impactDistSq <= impactRadiusSq)
                return true;

            return bulletTravelDistSq >= 16.0f &&
                   segT >= 0.04f &&
                   segDistSq <= whizRadiusMeters * whizRadiusMeters;
        }
    }
}
