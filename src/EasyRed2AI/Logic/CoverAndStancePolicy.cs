using System;
using System.Collections.Generic;

namespace EasyRed2HumanAI.Logic
{
    internal struct CoverReservationEntry
    {
        public IntPtr SoldierPtr;
        public IntPtr CoverPtr;
        public float PosX;
        public float PosY;
        public float PosZ;
        public string Faction;
        public float ExpireTime;
        public bool IsStaticCover;
    }

    internal sealed class CoverReservationStore
    {
        private CoverReservationEntry[] _entries = new CoverReservationEntry[128];
        private int _count;
        private readonly Dictionary<IntPtr, int> _slotByCoverPtr = new Dictionary<IntPtr, int>(128);

        public int Count => _count;

        public void Clear()
        {
            _slotByCoverPtr.Clear();
            if (_count > 0)
                Array.Clear(_entries, 0, _count);
            _count = 0;
        }

        public CoverReservationEntry GetEntry(int index)
        {
            return _entries[index];
        }

        public void RefreshExpireTimeAt(int index, float newExpireTime)
        {
            if (index >= 0 && index < _count)
                _entries[index].ExpireTime = newExpireTime;
        }

        public void ReleaseAt(int slot)
        {
            if (slot < 0 || slot >= _count)
                return;

            CoverReservationEntry removed = _entries[slot];
            if (removed.CoverPtr != IntPtr.Zero &&
                _slotByCoverPtr.TryGetValue(removed.CoverPtr, out int mappedSlot) &&
                mappedSlot == slot)
            {
                _slotByCoverPtr.Remove(removed.CoverPtr);
            }

            int last = _count - 1;
            if (slot != last)
            {
                CoverReservationEntry moved = _entries[last];
                _entries[slot] = moved;
                if (moved.CoverPtr != IntPtr.Zero)
                    _slotByCoverPtr[moved.CoverPtr] = slot;
            }

            _entries[last] = default;
            _count = last;
        }

        public void ReleaseForSoldier(IntPtr soldierPtr)
        {
            if (soldierPtr == IntPtr.Zero)
                return;

            for (int i = _count - 1; i >= 0; i--)
            {
                if (_entries[i].SoldierPtr == soldierPtr)
                    ReleaseAt(i);
            }
        }

        public void Register(
            IntPtr soldierPtr,
            IntPtr coverPtr,
            float posX,
            float posY,
            float posZ,
            string faction,
            bool isStaticCover,
            float now)
        {
            if (soldierPtr == IntPtr.Zero)
                return;

            if (coverPtr != IntPtr.Zero &&
                _slotByCoverPtr.TryGetValue(coverPtr, out int prevOwnerSlot))
            {
                if (prevOwnerSlot >= 0 && prevOwnerSlot < _count)
                {
                    if (_entries[prevOwnerSlot].SoldierPtr != soldierPtr)
                    {
                        if (now < _entries[prevOwnerSlot].ExpireTime)
                            return;
                        ReleaseAt(prevOwnerSlot);
                    }
                }
                else
                {
                    _slotByCoverPtr.Remove(coverPtr);
                }
            }

            int slot = -1;
            for (int i = 0; i < _count; i++)
            {
                if (_entries[i].SoldierPtr == soldierPtr)
                {
                    slot = i;
                    break;
                }
            }

            if (slot < 0)
            {
                if (_count >= _entries.Length)
                    Array.Resize(ref _entries, _entries.Length * 2);
                slot = _count++;
            }
            else
            {
                IntPtr oldCoverPtr = _entries[slot].CoverPtr;
                if (oldCoverPtr != IntPtr.Zero &&
                    oldCoverPtr != coverPtr &&
                    _slotByCoverPtr.TryGetValue(oldCoverPtr, out int oldMapped) &&
                    oldMapped == slot)
                {
                    _slotByCoverPtr.Remove(oldCoverPtr);
                }
            }

            _entries[slot] = new CoverReservationEntry
            {
                SoldierPtr = soldierPtr,
                CoverPtr = coverPtr,
                PosX = posX,
                PosY = posY,
                PosZ = posZ,
                Faction = faction,
                ExpireTime = now + (isStaticCover ? CoverAndStancePolicy.StaticCoverReservationTtl : CoverAndStancePolicy.DynamicCoverReservationTtl),
                IsStaticCover = isStaticCover
            };

            if (coverPtr != IntPtr.Zero)
                _slotByCoverPtr[coverPtr] = slot;
        }

        public bool IsReservedByOther(IntPtr coverPtr, IntPtr excludeSoldierPtr, float now)
        {
            if (coverPtr == IntPtr.Zero)
                return false;

            if (!_slotByCoverPtr.TryGetValue(coverPtr, out int slot))
                return false;

            if (slot < 0 || slot >= _count)
                return false;

            ref CoverReservationEntry entry = ref _entries[slot];
            return entry.SoldierPtr != excludeSoldierPtr && now < entry.ExpireTime;
        }

        public bool IsPositionBlocked(
            IntPtr coverPtr,
            float posX,
            float posY,
            float posZ,
            string faction,
            IntPtr excludeSoldierPtr,
            float now,
            Func<string, string, bool> areSameSide,
            float hardRadius = CoverAndStancePolicy.CoverHardOverlapRadius)
        {
            if (IsReservedByOther(coverPtr, excludeSoldierPtr, now))
                return true;

            if (_count <= 0 || string.IsNullOrEmpty(faction))
                return false;

            float hardSq = hardRadius * hardRadius;
            for (int i = 0; i < _count; i++)
            {
                ref CoverReservationEntry e = ref _entries[i];
                if (e.SoldierPtr == excludeSoldierPtr || now >= e.ExpireTime || (coverPtr != IntPtr.Zero && e.CoverPtr == coverPtr))
                    continue;

                float dx = posX - e.PosX;
                if (LogicMath.Abs(dx) >= hardRadius)
                    continue;
                float dz = posZ - e.PosZ;
                if (LogicMath.Abs(dz) >= hardRadius)
                    continue;
                if (LogicMath.Abs(posY - e.PosY) > CoverAndStancePolicy.CoverReservationVerticalTolerance)
                    continue;
                if (dx * dx + dz * dz >= hardSq)
                    continue;

                bool sameSide = areSameSide != null
                    ? areSameSide(faction, e.Faction)
                    : string.Equals(faction, e.Faction, StringComparison.OrdinalIgnoreCase);
                if (sameSide)
                    return true;
            }

            return false;
        }

        public void EvaluateSpot(
            IntPtr coverPtr,
            float posX,
            float posY,
            float posZ,
            string faction,
            IntPtr excludeSoldierPtr,
            float now,
            Func<string, string, bool> areSameSide,
            out bool exactCoverReserved,
            out bool hardOverlap,
            out float nearestFriendlyDistSq,
            float preferredRadius = CoverAndStancePolicy.CoverPreferredSpacingRadius)
        {
            exactCoverReserved = IsReservedByOther(coverPtr, excludeSoldierPtr, now);
            hardOverlap = exactCoverReserved;
            nearestFriendlyDistSq = exactCoverReserved ? 0f : float.MaxValue;

            if (_count <= 0 || string.IsNullOrEmpty(faction))
                return;

            float prefR = preferredRadius > CoverAndStancePolicy.CoverHardOverlapRadius
                ? preferredRadius
                : CoverAndStancePolicy.CoverPreferredSpacingRadius;
            float prefSq = prefR * prefR;
            float hardSq = CoverAndStancePolicy.CoverHardOverlapRadius * CoverAndStancePolicy.CoverHardOverlapRadius;

            for (int i = 0; i < _count; i++)
            {
                ref CoverReservationEntry e = ref _entries[i];
                if (e.SoldierPtr == excludeSoldierPtr || now >= e.ExpireTime || (coverPtr != IntPtr.Zero && e.CoverPtr == coverPtr))
                    continue;

                float dx = posX - e.PosX;
                if (LogicMath.Abs(dx) >= prefR)
                    continue;
                float dz = posZ - e.PosZ;
                if (LogicMath.Abs(dz) >= prefR)
                    continue;
                if (LogicMath.Abs(posY - e.PosY) > CoverAndStancePolicy.CoverReservationVerticalTolerance)
                    continue;

                float dSq = dx * dx + dz * dz;
                if (dSq >= prefSq)
                    continue;

                bool sameSide = areSameSide != null
                    ? areSameSide(faction, e.Faction)
                    : string.Equals(faction, e.Faction, StringComparison.OrdinalIgnoreCase);
                if (!sameSide)
                    continue;

                if (dSq < hardSq)
                    hardOverlap = true;
                if (dSq < nearestFriendlyDistSq)
                    nearestFriendlyDistSq = dSq;
            }
        }

        public void PruneExpired(float now)
        {
            for (int i = _count - 1; i >= 0; i--)
            {
                if (now >= _entries[i].ExpireTime)
                    ReleaseAt(i);
            }
        }
    }

    internal struct RecentSmokeThrowEntry
    {
        public float PosX;
        public float PosY;
        public float PosZ;
        public float ThrownTime;
        public float ExpireTime;
        public int SideIdx;
    }

    internal sealed class SmokeThrowDedupeRing
    {
        private readonly RecentSmokeThrowEntry[] _entries = new RecentSmokeThrowEntry[16];
        private int _cursor;

        public void Clear()
        {
            Array.Clear(_entries, 0, _entries.Length);
            _cursor = 0;
        }

        public void RecordThrow(float landingX, float landingY, float landingZ, int sideIdx, float now)
        {
            int idx = _cursor;
            _cursor = (idx + 1) & 15;
            _entries[idx] = new RecentSmokeThrowEntry
            {
                PosX = landingX,
                PosY = landingY,
                PosZ = landingZ,
                ThrownTime = now,
                ExpireTime = now + 22.0f,
                SideIdx = sideIdx
            };
        }

        public bool HasPendingSmokeNear(float landingX, float landingY, float landingZ, int sideIdx, float now, float radius = 17.5f)
        {
            float radiusSq = radius * radius;
            for (int i = 0; i < _entries.Length; i++)
            {
                ref RecentSmokeThrowEntry e = ref _entries[i];
                if (e.ExpireTime <= now)
                    continue;
                if (e.SideIdx >= 0 && sideIdx >= 0 && e.SideIdx != sideIdx)
                    continue;

                float dx = e.PosX - landingX;
                float dz = e.PosZ - landingZ;
                if (dx * dx + dz * dz <= radiusSq && LogicMath.Abs(e.PosY - landingY) <= 5.0f)
                    return true;
            }
            return false;
        }

        public bool HasRecentSmokeWithinWindow(
            float landingX,
            float landingY,
            float landingZ,
            int sideIdx,
            float now,
            float radius = 32.0f,
            float windowSeconds = 14.0f)
        {
            if (windowSeconds <= 0f)
                return false;

            float radiusSq = radius * radius;
            for (int i = 0; i < _entries.Length; i++)
            {
                ref RecentSmokeThrowEntry e = ref _entries[i];
                if (e.ExpireTime <= now)
                    continue;
                if (now < e.ThrownTime || (now - e.ThrownTime) > windowSeconds)
                    continue;
                if (e.SideIdx >= 0 && sideIdx >= 0 && e.SideIdx != sideIdx)
                    continue;

                float dx = e.PosX - landingX;
                float dz = e.PosZ - landingZ;
                if (dx * dx + dz * dz <= radiusSq && LogicMath.Abs(e.PosY - landingY) <= 6.0f)
                    return true;
            }
            return false;
        }

        public int CopyActiveZonesXZ(int sideIdx, float now, PointXZ[] outPos, int maxCount)
        {
            if (outPos == null || maxCount <= 0)
                return 0;

            int limit = LogicMath.MinInt(maxCount, outPos.Length);
            int count = 0;
            for (int i = 0; i < _entries.Length && count < limit; i++)
            {
                ref RecentSmokeThrowEntry e = ref _entries[i];
                if (e.ExpireTime <= now)
                    continue;
                if (e.SideIdx >= 0 && sideIdx >= 0 && e.SideIdx != sideIdx)
                    continue;

                bool dup = false;
                for (int k = 0; k < count; k++)
                {
                    float dx = outPos[k].X - e.PosX;
                    float dz = outPos[k].Z - e.PosZ;
                    if (dx * dx + dz * dz <= 26.0f * 26.0f)
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup)
                    outPos[count++] = new PointXZ(e.PosX, e.PosZ);
            }
            return count;
        }
    }

    /// <summary>
    /// Pure cover reservation store, stance/prone/stealth transitions, reaction delays,
    /// HVT target scoring, turn clamping, and smoke traversal risk policies (zero engine dependencies).
    /// </summary>
    public static class CoverAndStancePolicy
    {
        public const float CoverHardOverlapRadius = 1.15f;
        public const float CoverPreferredSpacingRadius = 2.15f;
        public const float DefenderSpreadPreferredRadius = 2.65f;
        public const float DefenderVerticalFloorSeparation = 2.20f;
        public const float CoverHumanPlayerSpacingRadius = 1.05f;
        public const float CoverReservationVerticalTolerance = 1.65f;
        public const float StaticCoverReservationTtl = 30.0f;
        public const float DynamicCoverReservationTtl = 12.0f;

        internal static readonly CoverReservationStore CoverReservations = new CoverReservationStore();
        internal static IntPtr ActiveCoverQuerySoldierPtr = IntPtr.Zero;
        internal static readonly SmokeThrowDedupeRing SmokeThrows = new SmokeThrowDedupeRing();

        public static void EvaluateDefenderCoverSpread3D(
            float dx,
            float dz,
            float dy,
            bool isDefending,
            bool isIncumbent,
            out bool triggersSpreadPenalty,
            out float scoreMult,
            out float additivePenalty)
        {
            triggersSpreadPenalty = false;
            scoreMult = 1.0f;
            additivePenalty = 0f;
            if (!isDefending || isIncumbent)
                return;
            if (LogicMath.Abs(dy) >= DefenderVerticalFloorSeparation)
                return;

            float xzSq = dx * dx + dz * dz;
            float spreadSq = DefenderSpreadPreferredRadius * DefenderSpreadPreferredRadius;
            if (xzSq >= spreadSq)
                return;

            triggersSpreadPenalty = true;
            float d = LogicMath.Sqrt(LogicMath.Max(0f, xzSq));
            float t = LogicMath.Clamp01((DefenderSpreadPreferredRadius - d) / LogicMath.Max(0.25f, DefenderSpreadPreferredRadius - CoverHardOverlapRadius));
            scoreMult = 1.85f + t * 3.15f;
            additivePenalty = 24.0f + t * 96.0f;
        }

        public static void ComputeCoverCrowdingPenalty(
            bool hardOverlap,
            float nearestFriendlyDistSq,
            out float scoreMult,
            out float additivePenalty)
        {
            float prefSq = CoverPreferredSpacingRadius * CoverPreferredSpacingRadius;
            if (!hardOverlap && nearestFriendlyDistSq >= prefSq)
            {
                scoreMult = 1.0f;
                additivePenalty = 0f;
                return;
            }

            if (hardOverlap)
            {
                scoreMult = 16.0f;
                additivePenalty = 600.0f;
                return;
            }

            float d = LogicMath.Sqrt(LogicMath.Max(0f, nearestFriendlyDistSq));
            float t = LogicMath.Clamp01((CoverPreferredSpacingRadius - d) / (CoverPreferredSpacingRadius - CoverHardOverlapRadius));
            scoreMult = 2.2f + t * 2.8f;
            additivePenalty = 25.0f + t * 60.0f;
        }

        public static float GetBarrelHeightForPose(InfantryPose pose)
        {
            switch (pose)
            {
                case InfantryPose.Prone:
                    return 0.25f;
                case InfantryPose.Crouch:
                    return 0.68f;
                default:
                    return 1.24f;
            }
        }

        public static bool EvaluateBlindSmokeTraversalRisk(
            bool crossesSmokeAhead,
            bool alreadyInsideSmoke,
            bool hasFriendlyEyesBeyondSmoke,
            bool isEscapingHazardOrRetreating,
            bool isDesperateOvertimeOrGyokusai,
            float currentKnownHarm,
            out float effectiveTraversalHarm)
        {
            effectiveTraversalHarm = currentKnownHarm;
            if (!crossesSmokeAhead || alreadyInsideSmoke || isEscapingHazardOrRetreating)
                return false;

            if (hasFriendlyEyesBeyondSmoke)
                return false;

            float blindSmokeFloor = isDesperateOvertimeOrGyokusai ? 0.44f : 0.68f;
            if (effectiveTraversalHarm < blindSmokeFloor)
                effectiveTraversalHarm = blindSmokeFloor;

            return !isDesperateOvertimeOrGyokusai;
        }

        public static float ClampTurnDeltaForMaxRate(float angleDeg, float rawDt, float maxDegPerSec)
        {
            if (rawDt <= 0f || maxDegPerSec <= 0f || angleDeg <= 0.01f)
                return 0f;

            float dt = rawDt > 0.05f ? 0.05f : rawDt;
            float maxStepDeg = maxDegPerSec * dt;
            float maxDtForCap = maxStepDeg / LogicMath.Max(1.0f, angleDeg * 5.0f);
            return dt < maxDtForCap ? dt : maxDtForCap;
        }

        public static float ComputeCombatTurnRateCapDegPerSec(InfantryPose pose, bool usingBipod)
        {
            if (usingBipod) return 170.0f;
            if (pose == InfantryPose.Prone) return 185.0f;
            if (pose == InfantryPose.Crouch) return 260.0f;
            return 300.0f;
        }

        public static float ClampTorsoTwistStep(float prevLeftRight, float newLeftRight, float rawDt, float maxTorsoDegPerSec)
        {
            float dt = LogicMath.Clamp(rawDt, 0.001f, 0.05f);
            float maxStep = LogicMath.Max(0.5f, maxTorsoDegPerSec * dt);
            float delta = newLeftRight - prevLeftRight;
            if (delta > maxStep) return prevLeftRight + maxStep;
            if (delta < -maxStep) return prevLeftRight - maxStep;
            return newLeftRight;
        }

        public static bool ShouldHaltMovingBotForCloseFlank(
            float targetDist,
            float angleDegToTarget,
            bool isCharging,
            bool isInCoverDiveUnderFire,
            bool inHaltHysteresis = false)
        {
            return targetDist > 0.1f &&
                   targetDist <= 12.0f &&
                   (angleDegToTarget > 35.0f || inHaltHysteresis) &&
                   !isCharging &&
                   !isInCoverDiveUnderFire;
        }

        public static float ComputeEffectiveCrouchStandLockUntil(
            float poseLockUntil,
            float combatCrouchLockUntil,
            float postDuckCrouchFloorUntil)
        {
            return LogicMath.Max(poseLockUntil, LogicMath.Max(combatCrouchLockUntil, postDuckCrouchFloorUntil));
        }

        public static bool ShouldHoldCrouchWhileMoving(
            InfantryPose currentPose,
            float remDistSq,
            float suppression,
            bool stealthCrouch,
            bool inCrouchDwellLock)
        {
            if (stealthCrouch)
                return true;

            if (currentPose == InfantryPose.Crouch)
            {
                if (inCrouchDwellLock || remDistSq <= 6.0f * 6.0f)
                    return true;
                return suppression >= 16.0f && (remDistSq <= 16.0f * 16.0f || suppression >= 30.0f);
            }

            return suppression >= 24.0f && (remDistSq <= 14.0f * 14.0f || suppression >= 38.0f);
        }

        public static bool ShouldBypassPoseLockForTransition(
            bool forceImmediate,
            bool isBleeding,
            InfantryPose curPose,
            InfantryPose desiredPose,
            bool wantsToMove,
            float suppression,
            bool inCombatCrouchLock)
        {
            if (forceImmediate)
                return true;

            if (inCombatCrouchLock && curPose == InfantryPose.Crouch && desiredPose == InfantryPose.Standing)
                return false;

            if (isBleeding && desiredPose >= InfantryPose.Crouch)
                return true;

            if (curPose == InfantryPose.Prone && wantsToMove && desiredPose < InfantryPose.Prone)
                return true;

            if (curPose == InfantryPose.Standing && desiredPose >= InfantryPose.Crouch && !wantsToMove && suppression >= 25.0f)
                return true;

            return false;
        }

        public static bool EvaluateVisibleTargetStationaryState(
            bool hasVisibleTarget,
            bool hasEnemyAndCanFire,
            bool isInCommittedFiringHalt,
            bool isMoving,
            bool farFromSquadOrGoal,
            bool hasPathOrRequest,
            float stationarySeconds,
            out bool deferUnstickWithoutAnchorReset)
        {
            deferUnstickWithoutAnchorReset = false;
            if (!hasVisibleTarget)
                return false;

            if (isInCommittedFiringHalt)
                return true;

            if (!hasEnemyAndCanFire)
                return false;

            if (!isMoving && !farFromSquadOrGoal)
                return true;

            if (!isMoving && farFromSquadOrGoal && hasPathOrRequest && stationarySeconds < 5.0f)
            {
                deferUnstickWithoutAnchorReset = true;
                return false;
            }

            return false;
        }

        public static bool IsCommittedCoverRearwardForAttacker(
            bool isAttacker,
            bool isAmphibiousBeachInvader,
            float dotTowardAdvance,
            float distToDestMeters)
        {
            if (!isAttacker || distToDestMeters <= 2.5f)
                return false;

            return isAmphibiousBeachInvader
                ? (dotTowardAdvance < -0.15f)
                : (dotTowardAdvance < -0.35f && distToDestMeters > 4.0f);
        }

        public static bool HasCommittedOrSettledCoverDestination(
            bool isOnCover,
            bool hasNoCoverDest,
            bool hasIntactCombatCover,
            bool isWithinLocalProtectWindow,
            float distToDestSq,
            bool isMovingOrPathing,
            bool isBareGroundOpenBound = false,
            bool underFireOrSuppressed = false,
            bool isRearwardAttackerCover = false)
        {
            if (isOnCover)
                return true;

            if (isRearwardAttackerCover)
                return false;

            if (hasNoCoverDest &&
                !(isBareGroundOpenBound && underFireOrSuppressed) &&
                isWithinLocalProtectWindow &&
                (distToDestSq <= 2.4f * 2.4f || (isMovingOrPathing && distToDestSq <= 18.0f * 18.0f)))
            {
                return true;
            }

            if (hasIntactCombatCover &&
                isWithinLocalProtectWindow &&
                isMovingOrPathing &&
                distToDestSq <= 22.0f * 22.0f)
            {
                return true;
            }

            return false;
        }

        public static bool EvaluateTacticalStealthCrouch(
            bool isStealthFollowingLowLeader,
            bool isCovertHoldFireActive,
            bool isCloseAcousticInvestigating,
            bool isUnspottedCloseOrNightApproach,
            bool isUnspottedUnderEnemyPlane,
            bool isEmergencyOrCharging,
            bool isCompromisedOrLoud,
            bool isPointBlankVisibleCqb)
        {
            if (isEmergencyOrCharging || isPointBlankVisibleCqb || isCompromisedOrLoud)
                return false;

            return isStealthFollowingLowLeader ||
                   isCovertHoldFireActive ||
                   isCloseAcousticInvestigating ||
                   isUnspottedCloseOrNightApproach ||
                   isUnspottedUnderEnemyPlane;
        }

        public static bool EvaluateProneSafetyVsWin(
            bool currentlyProne,
            bool inCoverOrShelteredWall,
            bool hasClearProneLof,
            bool hasVisibleEnemy,
            float enemyDist,
            float suppression,
            float smoothedHarm,
            float totalHarm,
            bool underFireRecently,
            bool underShelling,
            bool enemyPlaneOverhead,
            bool isOpenGunnerOrMarksman,
            float wSurv,
            float wWin,
            float winUrgency,
            float canHarm,
            bool objectiveTickingAgainst,
            bool wantsToMoveOrWinPush)
        {
            if (wantsToMoveOrWinPush || (hasVisibleEnemy && enemyDist > 0.1f && enemyDist <= 13.0f))
                return false;

            float supp01 = LogicMath.Clamp01(suppression / 85.0f);
            float danger01 = LogicMath.Clamp01(LogicMath.Max(totalHarm, LogicMath.Max(smoothedHarm, supp01 * 0.90f)));

            bool proneIsSafer;
            if (enemyPlaneOverhead)
            {
                proneIsSafer = true;
            }
            else if (inCoverOrShelteredWall)
            {
                proneIsSafer = underShelling ||
                               suppression >= 52.0f ||
                               smoothedHarm >= 0.58f ||
                               (currentlyProne && (suppression >= 34.0f || smoothedHarm >= 0.42f));
            }
            else
            {
                proneIsSafer = underShelling ||
                               underFireRecently ||
                               danger01 >= 0.30f ||
                               (currentlyProne && danger01 >= 0.18f) ||
                               (isOpenGunnerOrMarksman && hasVisibleEnemy && enemyDist >= 28.0f && hasClearProneLof);
            }

            if (!proneIsSafer)
                return false;

            float safetyGain = inCoverOrShelteredWall
                ? (danger01 * 0.52f + (underShelling ? 0.48f : 0f))
                : (danger01 * 0.92f + (underShelling ? 0.48f : 0f) + (underFireRecently ? 0.18f : 0f));
            if (enemyPlaneOverhead)
                safetyGain = LogicMath.Max(safetyGain, 0.80f);
            if (isOpenGunnerOrMarksman && !inCoverOrShelteredWall && hasVisibleEnemy && enemyDist >= 28.0f && hasClearProneLof)
                safetyGain += 0.32f;
            if (currentlyProne)
                safetyGain += 0.14f;

            float survivePronePull = LogicMath.Max(0.50f, wSurv) * safetyGain;

            float winRiseNeed = 0.14f + LogicMath.Clamp01(winUrgency) * 0.50f;
            if (objectiveTickingAgainst)
                winRiseNeed += 0.38f;
            if (hasVisibleEnemy && !hasClearProneLof)
                winRiseNeed += LogicMath.Clamp01(canHarm) * 0.62f + 0.18f;
            else if (!hasVisibleEnemy && inCoverOrShelteredWall)
                winRiseNeed += 0.22f;

            float winRisePull = LogicMath.Max(0.50f, wWin) * winRiseNeed;

            return survivePronePull > winRisePull;
        }

        public static float ComputeCoverSettleDuration(
            bool isVantageOrWindow,
            bool isDefenderOrGarrison,
            bool isOverwatchRole,
            bool inActiveCombat,
            float disciplineScale)
        {
            float scale = LogicMath.Clamp(disciplineScale, 0.50f, 2.00f);
            if (inActiveCombat)
            {
                float activeBase = (isVantageOrWindow || isOverwatchRole) ? 18.0f : (isDefenderOrGarrison ? 15.0f : 10.0f);
                return LogicMath.Clamp(activeBase * scale, 6.0f, 26.0f);
            }

            float effScale = (!isDefenderOrGarrison && !isVantageOrWindow && !isOverwatchRole && scale > 1.0f)
                ? 1.0f + (scale - 1.0f) * 0.20f
                : scale;
            float quietBase = (isVantageOrWindow || isOverwatchRole) ? 40.0f : (isDefenderOrGarrison ? 32.0f : 25.0f);
            return LogicMath.Clamp(quietBase * effScale, 15.0f, 55.0f);
        }

        public static float ComputeAttackerCoverMinDwell(bool inActiveCombat, float disciplineScale)
        {
            float scale = LogicMath.Clamp(disciplineScale, 0.50f, 2.00f);
            float baseDur = inActiveCombat ? 4.5f : 5.8f;
            return LogicMath.Clamp(baseDur * scale, 4.0f, 7.0f);
        }

        /// <summary>
        /// Decides whether an occupied <c>CombatCover</c> should be abandoned due to missing physical shelter.
        /// Destroyed covers always eject; intact (<c>!coverDestroyed</c>) covers only eject when non-fortified,
        /// physically unsheltered for &gt;= 2 consecutive checks, and actively under fire / suppressed / wall-exposed
        /// so intact authored trenches, foxholes, sandbags, bushes, and dunes never false-eject during quiet defense.
        /// </summary>
        public static bool ShouldEjectIntactCoverForMissingShelter(
            bool coverDestroyed,
            bool isFortifiedOrTrench,
            bool isPhysicallySheltered,
            int failStreak,
            bool underFireOrSuppressed,
            bool wallSideExposed,
            bool isActiveDefender = false)
        {
            if (coverDestroyed)
                return true;
            if (isFortifiedOrTrench || isPhysicallySheltered)
                return false;
            if (isActiveDefender)
                return wallSideExposed && failStreak >= 3;
            return failStreak >= 2 && (underFireOrSuppressed || wallSideExposed);
        }

        /// <summary>
        /// Renews a defending/garrison soldier's cover-settle and local-cover-protection windows before they
        /// expire during quiet defense, without shifting deadlines every frame (triggers only inside the
        /// final 6s of <paramref name="coverSettledUntil"/> or 4s of <paramref name="localCoverProtectedUntil"/>).
        /// </summary>
        public static bool ShouldRenewQuietDefenderCoverSettle(
            bool isDefenderOrGarrison,
            bool hasIntactCover,
            bool wallSideExposed,
            bool inMoveOrObjectiveArea,
            bool isRetreating,
            float now,
            float coverSettledUntil,
            float localCoverProtectedUntil)
        {
            if (!isDefenderOrGarrison || !hasIntactCover || wallSideExposed || !inMoveOrObjectiveArea || isRetreating)
                return false;

            return (coverSettledUntil - now) <= 6.0f || (localCoverProtectedUntil - now) <= 4.0f;
        }

        /// <summary>
        /// Gates squad-level B5 <c>SendUnitsToCovers</c> sector reorientation so already-settled defending
        /// squads update <c>formationDirection</c> without reshuffling bots out of intact cover on distant
        /// gunfire shifts. Only issues <c>SendUnitsToCovers</c> when a majority of alive foot units are uncovered.
        /// </summary>
        public static bool ShouldSquadReorientSendUnitsToCovers(
            int aliveFootCount,
            int settledInCoverCount,
            bool hasCloseActiveThreat)
        {
            if (aliveFootCount <= 0)
                return false;

            bool mostlyUncovered = settledInCoverCount * 4 < aliveFootCount;
            if (mostlyUncovered)
                return true;

            // Even under close active threat, never reshuffle a squad that already has >= 25% of its units settled in intact cover
            // (individual bots with directional flank exposure break cover locally via wall-side / flank checks).
            return false;
        }

        public static bool HasLocalDirectionalCoverBreakThreat(
            bool underIncomingFire,
            bool hasVisibleCloseFlanker,
            float closeAcousticDist,
            float acousticDotWithCoverFront,
            float visibleEnemyDist = -1f,
            float visibleEnemyDotWithCoverFront = 1.0f)
        {
            const float Flank95DegCos = -0.08715574f; // cos(95 deg)
            if (underIncomingFire || hasVisibleCloseFlanker)
                return true;

            if (visibleEnemyDist > 0f && visibleEnemyDist <= 55.0f && visibleEnemyDotWithCoverFront < Flank95DegCos)
                return true;

            if (closeAcousticDist > 0f && closeAcousticDist <= 24.0f && acousticDotWithCoverFront < 0.30f)
                return true;

            return false;
        }

        public static bool ShouldUpgradeCoverDuringLull(
            bool onCover,
            bool coverIntact,
            bool hasExposedWallSide,
            float suppression,
            bool underIncomingFire,
            bool hasActiveCombatContact)
        {
            return suppression < 10.0f &&
                   !underIncomingFire &&
                   !hasActiveCombatContact &&
                   (!onCover || !coverIntact || hasExposedWallSide);
        }

        public static float ComputePartialExposureSpreadMultiplier(float distMeters, bool isRapidAutoWeapon)
        {
            if (distMeters <= 12.0f)
                return 1.0f;

            float t = LogicMath.Clamp01((distMeters - 12.0f) / 33.0f);
            return isRapidAutoWeapon
                ? LogicMath.Lerp(1.32f, 1.58f, t)
                : LogicMath.Lerp(1.25f, 1.45f, t);
        }

        public static float EvaluateInfantrySightReactionDelay(
            float dist,
            float turnDeg,
            float vet01,
            bool isMoving,
            bool isWatchingSector,
            bool inActiveFirefight,
            bool isNewTarget,
            bool isGunner,
            bool usingBipod,
            bool rapidCqbSwitch,
            bool acquiringUnderFireShooter,
            float suppression,
            float jitter01,
            bool eliteCqbReflex = false)
        {
            if (dist <= 6.0f)
            {
                if (rapidCqbSwitch)
                    return 0.10f;
                if (acquiringUnderFireShooter)
                    return LogicMath.Lerp(0.16f, 0.10f, vet01);

                float closeBase = isWatchingSector
                    ? LogicMath.Lerp(0.16f, 0.11f, vet01)
                    : (LogicMath.Lerp(0.20f, 0.13f, vet01) + LogicMath.Clamp01(turnDeg / 135.0f) * 0.09f + (isMoving ? 0.03f : 0f));
                float rawCloseDelay = LogicMath.Clamp(closeBase + LogicMath.Clamp01(jitter01) * 0.03f, 0.12f, 0.28f);
                if (eliteCqbReflex)
                    rawCloseDelay = LogicMath.Max(0.12f, rawCloseDelay * 0.88f);
                return rawCloseDelay;
            }

            float baseDelay;
            if (inActiveFirefight && isNewTarget)
            {
                if (turnDeg <= 26.0f)
                    baseDelay = LogicMath.Lerp(0.18f, 0.10f, vet01) + (turnDeg / 26.0f) * 0.06f;
                else
                    baseDelay = LogicMath.Lerp(0.24f, 0.15f, vet01) + LogicMath.Clamp01((turnDeg - 26.0f) / 110.0f) * 0.18f;
            }
            else if (isWatchingSector)
            {
                baseDelay = LogicMath.Lerp(0.20f, 0.12f, vet01) + (dist > 95.0f ? 0.06f : 0f);
            }
            else
            {
                baseDelay = LogicMath.Lerp(0.38f, 0.24f, vet01) +
                            LogicMath.Clamp01(turnDeg / 135.0f) * 0.20f +
                            (isMoving ? 0.08f : 0f) +
                            ((isGunner && !usingBipod) ? 0.08f : 0f) -
                            ((dist <= 12.0f && !isGunner) ? 0.06f : 0f);
            }

            if (!acquiringUnderFireShooter && suppression >= 18.0f)
            {
                baseDelay += LogicMath.Clamp01((suppression - 18.0f) / 60.0f) * 0.10f;
            }

            float minFloor = (inActiveFirefight || acquiringUnderFireShooter || rapidCqbSwitch) ? 0.10f : 0.12f;
            float totalDelay = LogicMath.Clamp(baseDelay + LogicMath.Clamp01(jitter01) * 0.09f, minFloor, 0.65f);

            if (dist <= 14.0f)
            {
                if (rapidCqbSwitch)
                    totalDelay = LogicMath.Min(totalDelay, 0.10f);
                else if (acquiringUnderFireShooter)
                    totalDelay = LogicMath.Min(totalDelay, 0.18f);
                else
                    totalDelay = LogicMath.Min(totalDelay, LogicMath.Lerp(0.35f, 0.22f, vet01));
            }
            else if (acquiringUnderFireShooter)
            {
                totalDelay = LogicMath.Min(totalDelay, dist <= 18.0f ? 0.18f : LogicMath.Lerp(0.28f, 0.14f, vet01));
            }

            if (eliteCqbReflex && dist <= 18.0f)
            {
                float reflexFloor = totalDelay < 0.12f ? totalDelay : 0.12f;
                totalDelay = LogicMath.Max(reflexFloor, totalDelay * 0.88f);
            }

            return totalDelay;
        }

        public static bool EvaluateCloseThreatChainSwitch(
            bool isNewTarget,
            float dist,
            float turnDeg,
            float timeSinceLastSeen,
            bool hasPersonalLos,
            bool isGunner)
        {
            return isNewTarget &&
                   hasPersonalLos &&
                   !isGunner &&
                   dist <= 16.0f &&
                   turnDeg <= 26.0f &&
                   timeSinceLastSeen >= 0f &&
                   timeSinceLastSeen <= 1.8f;
        }

        public static void EvaluateFriendlyFireBlockRecovery(
            bool currentlyBlocked,
            bool lineStillBlocked,
            float now,
            float existingBlockedUntil,
            out bool shouldBlockFire,
            out float nextCheckTime,
            out float nextBlockedUntil,
            out bool laneJustCleared)
        {
            if (lineStillBlocked)
            {
                shouldBlockFire = true;
                nextCheckTime = now + 0.10f;
                nextBlockedUntil = now + 0.14f;
                laneJustCleared = false;
                return;
            }

            shouldBlockFire = false;
            nextCheckTime = now + 0.22f;
            nextBlockedUntil = 0f;
            laneJustCleared = currentlyBlocked && now < existingBlockedUntil;
        }

        public static bool ShouldSidestepFriendlyFireBlock(
            bool lineStillBlocked,
            float now,
            float blockedSince,
            float nextSidestepTime,
            bool isMoving,
            bool isProne,
            bool usingBipod,
            bool onBridge,
            bool inPointBlankMelee,
            bool blockingFriendAnchoredOrPlayer)
        {
            if (!lineStillBlocked || isMoving || isProne || usingBipod || onBridge || inPointBlankMelee)
                return false;

            if (now < nextSidestepTime || blockedSince <= 0f || now < blockedSince)
                return false;

            float minWait = blockingFriendAnchoredOrPlayer ? 0.55f : 0.95f;
            return (now - blockedSince) >= minWait;
        }

        public static bool ShouldDropBlockedStandingPoseUnderFire(
            bool ffBlocked,
            bool wallBlocked,
            bool underFireActive,
            float suppression)
        {
            return (ffBlocked || wallBlocked) && (underFireActive || suppression >= 15.0f);
        }

        public static bool EvaluatePostDismountShotTimerClamp(
            bool inPostDismountWindow,
            float now,
            float throwFireHoldUntil,
            float currentNextShotFires,
            out float clampedNextShotFires)
        {
            if (inPostDismountWindow &&
                now >= throwFireHoldUntil &&
                currentNextShotFires > now + 0.15f)
            {
                clampedNextShotFires = now + 0.15f;
                return true;
            }

            clampedNextShotFires = currentNextShotFires;
            return false;
        }

        public static bool ShouldAllowHvtTargetCandidate(
            float curDist,
            float candDist,
            bool shooterIsMarksman,
            bool candIsEmplacedFiringMg = false)
        {
            if (candIsEmplacedFiringMg && curDist > 18.0f)
            {
                float maxBipodWindow = shooterIsMarksman ? 165.0f : 135.0f;
                return candDist <= LogicMath.Min(maxBipodWindow, curDist + (shooterIsMarksman ? 75.0f : 55.0f));
            }
            if (curDist <= 30.0f && candDist > curDist)
                return false;
            float maxExtra = shooterIsMarksman ? 35.0f : 20.0f;
            return candDist <= curDist + maxExtra;
        }

        public static bool ShouldAntiTankBotPrioritizeEnemyArmor(
            bool hasRangedAtWeapon,
            bool hasAtGrenadeOrSatchel,
            float armorDistMeters,
            bool curTargetIsArmor,
            float curTargetDistMeters,
            bool hasCloseEnemyInfantryUnderFire)
        {
            if (!hasRangedAtWeapon && !hasAtGrenadeOrSatchel)
                return false;
            if (curTargetIsArmor)
                return armorDistMeters < curTargetDistMeters - 12.0f;
            if (hasCloseEnemyInfantryUnderFire || curTargetDistMeters <= 14.0f)
                return false;
            float maxAcquireRange = hasRangedAtWeapon ? 95.0f : 38.0f;
            return armorDistMeters <= maxAcquireRange;
        }

        public static bool ShouldKeepCommittedTarget(
            float prevDist,
            float newDist,
            float prevAngle,
            float newAngle,
            bool committed)
        {
            bool newIsCqbEmergency = newDist <= 18.0f && newDist < prevDist - 3.0f;
            if (newIsCqbEmergency)
                return false;

            float requiredAdvantage = committed
                ? LogicMath.Max(11.0f, prevDist * 0.30f) + ((prevAngle <= 18.0f && newAngle > 40.0f) ? 6.0f : 0f)
                : LogicMath.Max(5.0f, prevDist * 0.15f);
            if (newDist <= 30.0f)
                requiredAdvantage = LogicMath.Min(requiredAdvantage, 7.0f);

            return newDist >= prevDist - requiredAdvantage;
        }

        public static bool ShouldAllowUnderFireAttackerSwitch(float curDist, float ufDist)
        {
            if (curDist <= 28.0f && ufDist > curDist + 10.0f)
                return false;
            return true;
        }

        public static bool ShouldDuckCoverForReload(bool isReloadingWithoutBolt, bool mustReload)
        {
            return isReloadingWithoutBolt || mustReload;
        }

        public static bool ShouldAllowSemiAutoFollowUpShot(
            bool isAutomatic,
            bool isManualBolt,
            bool isPistol,
            bool isAtWeapon,
            bool sameTarget,
            bool ffBlocked,
            bool wallBlocked,
            float aimAngleDeg,
            float suppression,
            float distMeters,
            int followUpCount,
            out float followUpDelaySeconds)
        {
            followUpDelaySeconds = 0f;
            if (isAutomatic ||
                isManualBolt ||
                isPistol ||
                isAtWeapon ||
                !sameTarget ||
                ffBlocked ||
                wallBlocked ||
                aimAngleDeg > 10.0f ||
                suppression >= 35.0f ||
                followUpCount >= 1 ||
                distMeters > 160.0f)
            {
                return false;
            }

            followUpDelaySeconds = LogicMath.Clamp(
                0.42f + (suppression / 35.0f) * 0.10f + LogicMath.Clamp01(distMeters / 120.0f) * 0.08f,
                0.42f,
                0.58f);
            return true;
        }

        public static bool DoesFactionTargetUnarmedMedics(string faction, BattleAtmosphereArchetype atmosphere)
        {
            if (!string.IsNullOrEmpty(faction))
            {
                if (faction.IndexOf("Japan", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Ussr", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Soviet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("China", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Manchukuo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    faction.IndexOf("Finland", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return atmosphere == BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai ||
                   atmosphere == BattleAtmosphereArchetype.Order227NotOneStepBack ||
                   atmosphere == BattleAtmosphereArchetype.KesselEncircledPocket;
        }

        public static float ComputeInfantryHvtScore(
            float distMeters,
            bool isMachineGunner,
            bool isAntiTank,
            bool friendlyArmorNear,
            bool isSquadLeader,
            bool isRadioman,
            bool isSniper,
            bool isMedic,
            bool firedRecently,
            bool inCover,
            bool shooterIsMarksman,
            float shooterVet01,
            bool shooterTargetsUnarmedMedics,
            bool bonusVsCrewOrMg = false,
            bool isUsingBipod = false)
        {
            float hvtSkill = shooterIsMarksman ? 1.55f : LogicMath.Lerp(0.85f, 1.30f, LogicMath.Clamp01(shooterVet01));
            float score = 100.0f - distMeters * 0.60f;
            float roleBonus = 0f;

            if (isMachineGunner)
                roleBonus = LogicMath.Max(roleBonus, (firedRecently ? 38.0f : 24.0f) * hvtSkill);
            if (isUsingBipod && firedRecently)
                roleBonus += 28.0f * hvtSkill;
            if (isAntiTank)
                roleBonus = LogicMath.Max(roleBonus, (friendlyArmorNear ? 36.0f : 14.0f) * hvtSkill);
            if (isSquadLeader)
                roleBonus = LogicMath.Max(roleBonus, (shooterIsMarksman ? 38.0f : 24.0f) * hvtSkill);
            if (isRadioman)
                roleBonus = LogicMath.Max(roleBonus, (shooterIsMarksman ? 36.0f : 22.0f) * hvtSkill);
            if (isSniper)
                roleBonus = LogicMath.Max(roleBonus, (shooterIsMarksman ? 34.0f : 22.0f) * hvtSkill);

            score += roleBonus;

            if (bonusVsCrewOrMg && (isMachineGunner || isAntiTank))
                score += 14.0f;

            if (firedRecently)
                score += 14.0f;
            if (!inCover || (isUsingBipod && firedRecently))
                score += 8.0f;

            if (isMedic)
            {
                if (firedRecently)
                    score += 10.0f;
                else if (shooterTargetsUnarmedMedics)
                    score += 16.0f;
                else
                    score -= 45.0f;
            }

            return score;
        }

        public static bool ShouldPreserveFlankWaypointDestination(
            bool isAttackFromSideOrder,
            bool hasWaypointDest,
            bool waypointCoverReached,
            float distToWaypointMeters,
            bool isExpired)
        {
            return isAttackFromSideOrder &&
                   hasWaypointDest &&
                   !waypointCoverReached &&
                   !isExpired &&
                   distToWaypointMeters > 9.0f;
        }

        public static bool IsDistinctFlankWaypointPosition(
            float ax,
            float az,
            float bx,
            float bz,
            float minDeltaMeters = 8.0f)
        {
            float dx = ax - bx;
            float dz = az - bz;
            return (dx * dx + dz * dz) >= (minDeltaMeters * minDeltaMeters);
        }

        public static bool ShouldReleasePlayerFlankWaypointRallyHold(
            bool isPlayerSquad,
            bool playerAlive,
            float playerDistToWaypointMeters,
            float playerDistToObjectiveMeters,
            float waypointDistToObjectiveMeters,
            float rallyElapsedSeconds,
            float rallyCapSeconds = 9.0f)
        {
            if (!isPlayerSquad || !playerAlive)
                return true;
            if (playerDistToWaypointMeters <= 18.0f || playerDistToWaypointMeters > 60.0f)
                return true;
            if (rallyElapsedSeconds >= rallyCapSeconds)
                return true;
            if (waypointDistToObjectiveMeters > 10.0f &&
                playerDistToObjectiveMeters >= 0f &&
                playerDistToObjectiveMeters < waypointDistToObjectiveMeters - 4.0f)
            {
                return true;
            }
            return false;
        }

        public static bool ShouldBypassOrDropFlankWaypoint(
            float unitX,
            float unitZ,
            float wpX,
            float wpZ,
            float finalX,
            float finalZ,
            bool hasFinalTarget,
            bool isHumanPlayer)
        {
            float dWpX = wpX - unitX;
            float dWpZ = wpZ - unitZ;
            float dWp = (float)Math.Sqrt(dWpX * dWpX + dWpZ * dWpZ);
            float arriveRadius = isHumanPlayer ? 16.0f : 7.5f;
            if (dWp <= arriveRadius)
                return true;

            if (!hasFinalTarget)
                return false;

            float dFinalX = finalX - unitX;
            float dFinalZ = finalZ - unitZ;
            float dFinal = (float)Math.Sqrt(dFinalX * dFinalX + dFinalZ * dFinalZ);
            float wpToFinalX = finalX - wpX;
            float wpToFinalZ = finalZ - wpZ;
            float dWpToFinal = (float)Math.Sqrt(wpToFinalX * wpToFinalX + wpToFinalZ * wpToFinalZ);

            if (dFinal <= 14.0f)
                return true;
            if (dWpToFinal > 10.0f && dFinal < dWpToFinal - 4.0f)
                return true;
            if (dWp > 10.0f && dFinal > 10.0f)
            {
                float dot = dWpX * dFinalX + dWpZ * dFinalZ;
                if (dot < -0.15f * dWp * dFinal)
                    return true;
            }
            if (isHumanPlayer && dWp > 60.0f && dFinal <= dWpToFinal + 25.0f)
                return true;

            return false;
        }

        public static bool ShouldStallFlankWaypointEnRouteForCombat(
            bool isBleeding,
            float suppression,
            float nearestEnemyDistMeters,
            float coverHoldElapsedSeconds)
        {
            return isBleeding ||
                   suppression >= 25.0f ||
                   (nearestEnemyDistMeters > 0f && nearestEnemyDistMeters < 35.0f) ||
                   coverHoldElapsedSeconds < 4.5f;
        }

        public const byte MaterialUnknown = 0;
        public const byte MaterialHard = 1;
        public const byte MaterialSoft = 2;
        public const byte MaterialConcealment = 3;

        public static byte ClassifyImpactMaterial(bool isHard, bool isSoftWood, bool isConcealment)
        {
            if (isHard) return MaterialHard;
            if (isSoftWood) return MaterialSoft;
            if (isConcealment) return MaterialConcealment;
            return MaterialUnknown;
        }

        public static float ComputeCoverMaterialScoreMultiplier(
            byte impactMaterialClass,
            float suppression,
            bool underIncomingFire,
            bool hasDirectEnemyTarget)
        {
            if (suppression >= 15.0f || underIncomingFire)
            {
                switch (impactMaterialClass)
                {
                    case MaterialHard: return 0.78f;
                    case MaterialSoft: return 0.95f;
                    case MaterialConcealment: return 1.38f;
                    default: return 1.0f;
                }
            }

            switch (impactMaterialClass)
            {
                case MaterialHard: return 0.94f;
                case MaterialSoft: return 0.98f;
                case MaterialConcealment: return !hasDirectEnemyTarget ? 0.90f : 1.0f;
                default: return 1.0f;
            }
        }

        public static bool EvaluateTerrainMicroDepression(
            float myPosY,
            float candidateGroundY,
            float ridgeGroundY,
            float groundNormalY,
            float moveDistMeters,
            bool isTerrainCollider,
            out float depressionScore)
        {
            depressionScore = -999f;
            if (!isTerrainCollider ||
                groundNormalY < 0.68f ||
                moveDistMeters < 1.5f ||
                moveDistMeters > 12.0f ||
                LogicMath.Abs(candidateGroundY - myPosY) > 2.4f)
            {
                return false;
            }

            float ridgeShieldHeight = ridgeGroundY - candidateGroundY;
            if (ridgeShieldHeight < 0.42f)
                return false;

            depressionScore = 16.0f + LogicMath.Clamp(ridgeShieldHeight, 0.42f, 2.0f) * 6.0f - moveDistMeters * 1.15f;
            return true;
        }

        public static bool ShouldProbeSideEntranceDoorway(
            bool currentlyIndoors,
            bool targetIsIndoorCover,
            float distToCoverMeters,
            bool directWallBlocked)
        {
            return !currentlyIndoors &&
                   targetIsIndoorCover &&
                   directWallBlocked &&
                   distToCoverMeters >= 2.2f &&
                   distToCoverMeters <= 16.0f;
        }

        public static bool ShouldDeferFiringHaltToFinishCoverStep(
            bool hasCoverDestination,
            bool alreadyOnCover,
            float distToCoverDestMeters,
            float visibleEnemyDistMeters,
            float deferElapsedSec)
        {
            return hasCoverDestination &&
                   !alreadyOnCover &&
                   distToCoverDestMeters > 0.35f &&
                   distToCoverDestMeters <= 2.5f &&
                   visibleEnemyDistMeters > 12.0f &&
                   deferElapsedSec >= 0f &&
                   deferElapsedSec <= 0.90f;
        }

        public static float ComputePostDuckCrouchDwellSeconds(float suppression, float jitter01)
        {
            return LogicMath.Clamp(
                2.2f + LogicMath.Clamp01(jitter01) * 0.65f + LogicMath.Clamp01(suppression / 50.0f) * 0.35f,
                2.2f,
                3.2f);
        }

        public static bool CanResumeWindowPeekAfterDuck(
            float now,
            float postDuckCrouchFloorUntil,
            float nextPeekAllowedTime,
            float suppression,
            float maxPeekSupp)
        {
            return now >= postDuckCrouchFloorUntil &&
                   now >= nextPeekAllowedTime &&
                   suppression < maxPeekSupp;
        }

        public static bool ShouldFinishShortCoverHopBeforeBandageOrReload(
            bool inCover,
            bool hasCoverDest,
            float distToCoverDestMeters,
            bool isCriticallyBleeding)
        {
            if (inCover)
                return false;
            if (isCriticallyBleeding && (!hasCoverDest || distToCoverDestMeters > 6.0f))
                return false;
            return hasCoverDest && distToCoverDestMeters > 0.35f && distToCoverDestMeters <= 2.5f;
        }

        public static CloseAmbushSuppressionResponse EvaluateCloseAmbushSuppressionExemption(
            float enemyDistMeters,
            bool isSmgOrRapidAuto,
            bool isUsingBipod,
            bool isReloadingOrEmpty)
        {
            if (enemyDistMeters <= 0f || enemyDistMeters > 8.0f || isReloadingOrEmpty)
                return CloseAmbushSuppressionResponse.None;

            return (isSmgOrRapidAuto && !isUsingBipod)
                ? CloseAmbushSuppressionResponse.SmgReturnFireMoving
                : CloseAmbushSuppressionResponse.RiflePauseSnapshot;
        }

        public static bool ShouldCancelSpacingScatterForWaterOrDrop(
            bool hasWaterLevel,
            float waterY,
            float myPosY,
            float moveDestY,
            float scatterY)
        {
            // Steep ravine or cliff drop below current ground when destination stays high.
            if (scatterY < myPosY - 2.6f && moveDestY >= myPosY - 1.5f)
                return true;

            // Only guard water drop-offs from elevated dry ground (bridges, seawalls, embankments),
            // never while units are already wading onto a shoreline or crossing shallow surf.
            if (hasWaterLevel && myPosY > waterY + 0.45f && moveDestY > waterY + 0.45f)
            {
                if (scatterY <= waterY - 0.35f)
                    return true;
                if (myPosY > waterY + 1.20f && scatterY <= waterY + 0.10f)
                    return true;
            }

            return false;
        }

        public static void ComputeLandingCraftFanOutSlot(
            int exitIndex,
            out float forwardExtraMeters,
            out float lateralOffsetMeters)
        {
            int idx = exitIndex < 0 ? 0 : exitIndex;
            int slot = idx % 8;
            int wave = idx / 8;

            switch (slot)
            {
                case 0:  forwardExtraMeters = 14.0f; lateralOffsetMeters = 2.5f;   break;
                case 1:  forwardExtraMeters = 13.0f; lateralOffsetMeters = -2.5f;  break;
                case 2:  forwardExtraMeters = 15.5f; lateralOffsetMeters = 5.5f;   break;
                case 3:  forwardExtraMeters = 14.5f; lateralOffsetMeters = -5.5f;  break;
                case 4:  forwardExtraMeters = 12.0f; lateralOffsetMeters = 8.5f;   break;
                case 5:  forwardExtraMeters = 11.0f; lateralOffsetMeters = -8.5f;  break;
                case 6:  forwardExtraMeters = 16.0f; lateralOffsetMeters = 11.5f;  break;
                default: forwardExtraMeters = 15.0f; lateralOffsetMeters = -11.5f; break;
            }

            if (wave > 0)
            {
                forwardExtraMeters = LogicMath.Min(18.0f, forwardExtraMeters + wave * 2.0f);
                lateralOffsetMeters = LogicMath.Clamp(
                    lateralOffsetMeters + ((slot & 1) == 0 ? 1.0f : -1.0f),
                    -12.5f,
                    12.5f);
            }
        }

        public static float ComputeLaneReservationLateralOffset(
            int attemptIndex,
            int preferredSign,
            float baseSpacingMeters)
        {
            int sign = preferredSign < 0 ? -1 : 1;
            int idx = attemptIndex < 0 ? 0 : attemptIndex;
            int band = (idx / 2) + 1;
            int dir = (idx & 1) == 0 ? sign : -sign;
            float spacing = baseSpacingMeters > 0.5f ? baseSpacingMeters : 4.5f;
            return dir * band * spacing;
        }

        public static float ComputeSquadOrderReactionDelaySeconds(
            bool isSquadLeader,
            float veterancy01,
            float jitter01,
            bool isEmergency)
        {
            if (isEmergency)
                return 0.0f;

            float j = LogicMath.Clamp01(jitter01);
            float vet = LogicMath.Clamp01(veterancy01);
            if (isSquadLeader)
                return 0.05f + j * 0.15f;

            float minD = LogicMath.Lerp(0.35f, 0.12f, vet);
            float maxD = LogicMath.Lerp(0.95f, 0.35f, vet);
            return minD + j * (maxD - minD);
        }

        public static float ComputeLandingCraftDashDurationSeconds(
            float flatDistMeters,
            float jitter01)
        {
            float d = LogicMath.Clamp(flatDistMeters, 6.0f, 24.0f);
            float baseDur = LogicMath.Clamp((d / 3.8f) + 0.25f, 1.80f, 3.60f);
            return LogicMath.Clamp(baseDur + LogicMath.Clamp01(jitter01) * 0.65f, 1.80f, 4.10f);
        }

        public static bool ShouldBypassDirectMoveGuardForLandingDash(
            bool insideLandingCraftGetOff,
            bool hasLandingDashActive,
            float now,
            float landingDashExemptUntil)
        {
            return insideLandingCraftGetOff || (hasLandingDashActive && now < landingDashExemptUntil);
        }

        public static bool EvaluateLandingCraftFanOutCandidate(
            float botY,
            float hitY,
            float hitNormalY,
            bool hasWater,
            float waterY,
            float flatDistSq,
            bool isElevatedOrEnclosedCraft)
        {
            float minY = botY - (isElevatedOrEnclosedCraft ? 2.85f : 0.75f);
            return hitNormalY >= 0.58f &&
                   flatDistSq >= 9.0f &&
                   hitY >= minY &&
                   (!hasWater || hitY > waterY - 0.55f);
        }

        public static bool ShouldAllowVehicleHullStepOffWaterDepth(
            bool steppingOffVehicleHull,
            float groundY,
            float waterY)
        {
            return steppingOffVehicleHull ? (groundY >= waterY - 0.65f) : (groundY > waterY + 0.15f);
        }

        public static bool ShouldForceRecoverStrandedLandingCraftBot(
            bool craftWaitingDisload,
            float waitingDisloadElapsedSec,
            bool botStillSeated,
            bool botOnCraftHull,
            float flatDistToCraftMeters,
            bool botAlreadyDashingAway)
        {
            return craftWaitingDisload &&
                   waitingDisloadElapsedSec >= 5.0f &&
                   (botStillSeated || (botOnCraftHull && flatDistToCraftMeters <= 8.5f && !botAlreadyDashingAway));
        }

        public static float ComputeEmergentCommitStaggerSeconds(
            float jitter01,
            bool isUrgentAction)
        {
            if (isUrgentAction)
                return 0.0f;

            return LogicMath.Clamp01(jitter01) * 1.35f;
        }

        /// <summary>
        /// Softly biases cover selection back toward the squad leader's footprint when a candidate cover
        /// lies past 16m from the leader and pulls the soldier farther away, scaled by individualism.
        /// </summary>
        public static void ComputeSquadTetherCoverPenalty(
            float candidateDistToAnchorSq,
            float currentDistToAnchorSq,
            float individualism01,
            out float scoreMult,
            out float scoreAdd)
        {
            scoreMult = 1.0f;
            scoreAdd = 0f;
            const float tetherStart = 16.0f;
            if (candidateDistToAnchorSq <= tetherStart * tetherStart ||
                candidateDistToAnchorSq <= currentDistToAnchorSq + 4.0f)
            {
                return;
            }

            float ind = LogicMath.Clamp01(individualism01);
            float candDist = LogicMath.Sqrt(candidateDistToAnchorSq);
            float excess = candDist - tetherStart;
            float disciplineWeight = 1.25f - 0.65f * ind;
            scoreMult = 1.0f + LogicMath.Min(excess / 14.0f, 2.2f) * disciplineWeight;
            scoreAdd = excess * 1.4f * disciplineWeight;
        }

        /// <summary>
        /// Ends a long-range (18-24m) Pass 1b A* detour only once the bot reaches the detour waypoint
        /// or stalls without an active movement/path request after the initial grace window.
        /// </summary>
        public static bool ShouldEndUnstickPathDetour(
            float distSqToDest,
            float elapsedSinceStartSec,
            bool isMoving,
            bool hasPathRequest)
        {
            if (distSqToDest <= 2.2f * 2.2f)
                return true;

            return elapsedSinceStartSec >= 1.4f && !isMoving && !hasPathRequest;
        }

        /// <summary>
        /// Allows trench rim step-off evaluation either while actively moving or when vanilla A*
        /// has failed to generate a path (`pathCreationFails &gt; 0`) for an unanchored foot soldier.
        /// </summary>
        public static bool ShouldAllowTrenchStepOffCheck(
            bool isMoving,
            int pathCreationFails,
            bool isOnCover,
            bool usingBipod)
        {
            return isMoving || (pathCreationFails > 0 && !isOnCover && !usingBipod);
        }

        /// <summary>
        /// Builds a spatial + half-meter height-bucketed cache key for ceiling raycasts so
        /// 2.0m, 3.0m, 4.2m, 5.5m, 6.5m, and 8.5m queries at the same cell never poison each other.
        /// </summary>
        public static long ComputeCeilingCacheKey(int gx, int gy, int gz, float maxHeight)
        {
            float clampedH = maxHeight < 0.5f ? 0.5f : maxHeight;
            int hBucket = (int)LogicMath.Clamp((int)(clampedH * 2.0f + 0.5f), 1, 255);
            return ((long)hBucket << 48) | ((long)(gx & 0xFFFF) << 32) | ((long)(gy & 0xFFFF) << 16) | (uint)(gz & 0xFFFF);
        }

        /// <summary>
        /// Cancels vanilla sideways squad spacing scatter inside enclosed tunnels/bunkers/rooms only
        /// when the scattered destination jumps vertically onto a roof/hill or crosses a solid wall,
        /// preserving natural spread inside wide unobstructed halls.
        /// </summary>
        public static bool ShouldCancelEnclosedSpacingScatter(
            bool botOrDestUnderCeiling,
            float moveDestY,
            float scatterY,
            bool scatterBlockedBySolidWall)
        {
            if (!botOrDestUnderCeiling)
                return false;

            return LogicMath.Abs(scatterY - moveDestY) > 2.5f || scatterBlockedBySolidWall;
        }

        /// <summary>
        /// Suppresses 6.2m upper-floor cliff-drop escapes on ground-level tunnels/bunkers/caves
        /// while keeping them enabled on elevated bombed floors and vehicle hulls.
        /// </summary>
        public static bool ShouldSuppressUpperFloorCliffEscape(
            bool isGroundLevelTunnelOrEnclosed,
            bool onVehicleHull)
        {
            return isGroundLevelTunnelOrEnclosed && !onVehicleHull;
        }

        /// <summary>
        /// Evaluates Pass 3 last-resort stuck-trapped surrender: preserves 45s/4 outdoors or on
        /// ruined upper floors, while relaxing ground-level tunnel bottlenecks to 90s/6 with no
        /// active friendly nearby.
        /// </summary>
        public static bool ShouldTriggerStuckTrappedSurrender(
            float roomTrapAgeSec,
            int consecutiveUnsticks,
            float toEndFlatSq,
            bool isGroundLevelTunnelOrEnclosed,
            bool hasNearbyActiveFriendly)
        {
            if (toEndFlatSq <= 25.0f * 25.0f)
                return false;

            if (isGroundLevelTunnelOrEnclosed)
                return roomTrapAgeSec >= 90.0f && consecutiveUnsticks >= 6 && !hasNearbyActiveFriendly;

            return roomTrapAgeSec >= 45.0f && consecutiveUnsticks >= 4;
        }

        /// <summary>
        /// Returns how long a non-cover foot bot must remain stationary before unstick recovery triggers:
        /// 0s on a vehicle hull, 3.5s for AI squad leaders (preserving brief command/radio pauses),
        /// and 1.8s for regular soldiers.
        /// </summary>
        public static float ComputeFootUnstickDelaySeconds(bool isSquadLeader, bool onVehicleHull)
        {
            if (onVehicleHull)
                return 0f;
            return isSquadLeader ? 3.5f : 1.8f;
        }

        /// <summary>
        /// Constrains close-range moving fire (MoveFPSOptimized) to a forward assault cone and disables
        /// sideways strafing while a bot is actively seeking cover, repositioning, or falling back.
        /// </summary>
        public static bool ShouldUseCqbMovingFireStrafe(
            float angleDeg,
            float distSq,
            bool isCloseAssaultWeapon,
            bool isCharging,
            bool isSeekingCoverOrFallback)
        {
            if (distSq <= 0.01f || (isSeekingCoverOrFallback && !isCharging))
                return false;

            float maxDist = isCharging ? 16.0f : 14.0f;
            if (distSq > maxDist * maxDist)
                return false;

            float maxAngle = (isCharging || isCloseAssaultWeapon) ? 52.0f : 40.0f;
            return angleDeg <= maxAngle;
        }

        /// <summary>
        /// Keeps covered defenders anchored on shelter: forbids stepping &gt; +0.45m up out of a trench,
        /// restricts indoor covered sidesteps indoors, and requires solid front cover for outdoor steps.
        /// </summary>
        public static bool ShouldAllowCoveredBotSidestep(
            bool isOnCover,
            bool isInRecessedTrench,
            bool startIndoors,
            bool stepStaysIndoors,
            bool stepHasFrontCover,
            float stepDeltaY)
        {
            if ((isOnCover || isInRecessedTrench) && stepDeltaY > 0.45f)
                return false;

            if (!isOnCover)
                return true;

            if (startIndoors)
                return stepStaysIndoors;

            return stepHasFrontCover;
        }

        /// <summary>
        /// Prevents bots on CombatCover from abandoning shelter to investigate nearby sounds while
        /// defending an objective or during active squad combat.
        /// </summary>
        public static bool ShouldAllowCloseAcousticInvestigateFromCover(
            bool isOnCover,
            bool isDefenderRole,
            bool isSquadEnemyAware,
            bool hasActiveBoardThreat)
        {
            if (!isOnCover)
                return true;

            return !isDefenderRole && !isSquadEnemyAware && !hasActiveBoardThreat;
        }

        /// <summary>
        /// Holds a crossing friendly bot short of an actively firing or mounted player's line of fire
        /// when detouring behind the player fails, bounded by a 2.5s deadlock timeout.
        /// </summary>
        public static bool ShouldHoldShortForPlayerFireLane(
            bool laneIsActivelyFiringOrMounted,
            float crossFwd,
            float maxHoldDist,
            bool passBehindSucceeded,
            float now,
            float holdStartedAt,
            float holdCooldownUntil)
        {
            if (!laneIsActivelyFiringOrMounted || passBehindSucceeded || crossFwd < 0.35f || crossFwd > maxHoldDist)
                return false;

            if (now < holdCooldownUntil)
                return false;

            if (holdStartedAt > 0f && now >= holdStartedAt && (now - holdStartedAt) >= 2.5f)
                return false;

            return true;
        }

        /// <summary>
        /// Allows crouched bots to stand up immediately on bounds longer than the 6.2m deadband
        /// whenever not actively committed to a non-charging moving-fire strafe.
        /// </summary>
        public static bool ShouldRiseFromCrouchOnMoveStart(
            float remDistSq,
            bool isMovingFireActive,
            bool isCharging)
        {
            return remDistSq > 6.2f * 6.2f && (!isMovingFireActive || isCharging);
        }

        /// <summary>
        /// Distinguishes defenders actively holding a friendly objective from defenders counterattacking
        /// an unheld/lost objective so counterattackers behave as offensive assault squads.
        /// </summary>
        public static bool IsActivelyDefendingHeldPosition(
            bool isAsymmetricDefender,
            bool isOrderDefend,
            bool isGarrisonAssigned,
            bool hasActiveObjectiveTask,
            bool isDefendingObjective)
        {
            if (isGarrisonAssigned)
                return true;

            if (hasActiveObjectiveTask && !isDefendingObjective)
                return false;

            return isAsymmetricDefender || isOrderDefend;
        }

        /// <summary>
        /// Case-insensitive matcher for fortified defensive cover prefab/object names (bunkers, trenches, caves, dugouts, etc.).
        /// </summary>
        public static bool IsFortifiedCoverName(string goName)
        {
            if (string.IsNullOrEmpty(goName))
                return false;

            return goName.IndexOf("trench", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("bunker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("pillbox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("sandbag", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("seawall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("fortif", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("foxhole", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("casemate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("emplac", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("cave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("tunnel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("dugout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("blockhouse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("spiderhole", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   goName.IndexOf("revetment", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Anchors elevated bluff/bunker defenders and fortified seawall/trench defenders overlooking
        /// an active Phase 1 shoreline objective so they fire down on the beach instead of charging onto sand.
        /// </summary>
        public static bool IsDefenderAnchoredOverlookingActiveBeachhead(
            bool isActivelyDefendingPosition,
            bool isAmphibiousBeachMap,
            BattleAtmosphereArchetype atmosphere,
            bool hasActiveWater,
            float waterY,
            float objPosY,
            float myPosY,
            float distToObj,
            bool isInIntactCover,
            bool isFortifiedOrTrenchCover)
        {
            if (!isActivelyDefendingPosition || !isInIntactCover)
                return false;
            if (!CommandAndHqPolicy.IsGeometricShorelineObjective(isAmphibiousBeachMap, atmosphere, hasActiveWater, waterY, objPosY))
                return false;

            if (myPosY >= objPosY + 3.0f && distToObj <= 135.0f)
                return true;

            if (isFortifiedOrTrenchCover && myPosY >= waterY + 1.0f && distToObj <= 70.0f)
                return true;

            return false;
        }

        /// <summary>
        /// Generalized fortified-position anchor covering beachhead overlooks, Pacific caves/bunkers/trenches
        /// (Kuribayashi defense-in-depth up to 125m), inland fortified cover (up to 85m on any map),
        /// and elevated ridge/bluff overlooks (up to 110m when +4.5m above the defended objective).
        /// </summary>
        public static bool IsDefenderAnchoredInFortifiedPosition(
            bool isActivelyDefendingPosition,
            bool isAmphibiousBeachMap,
            BattleAtmosphereArchetype atmosphere,
            bool isLateWarPacificAttrition,
            bool hasActiveWater,
            float waterY,
            float objPosY,
            float myPosY,
            float distToObj,
            bool isInIntactCover,
            bool isFortifiedOrTrenchCover)
        {
            if (!isActivelyDefendingPosition || !isInIntactCover)
                return false;

            if (IsDefenderAnchoredOverlookingActiveBeachhead(
                    isActivelyDefendingPosition,
                    isAmphibiousBeachMap,
                    atmosphere,
                    hasActiveWater,
                    waterY,
                    objPosY,
                    myPosY,
                    distToObj,
                    isInIntactCover,
                    isFortifiedOrTrenchCover))
            {
                return true;
            }

            if (isFortifiedOrTrenchCover)
            {
                if (distToObj <= 125.0f &&
                    (isLateWarPacificAttrition ||
                     atmosphere == BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai ||
                     myPosY >= objPosY + 3.0f))
                {
                    return true;
                }

                if (distToObj <= 85.0f)
                    return true;
            }

            if (myPosY >= objPosY + 4.5f && distToObj <= 110.0f)
                return true;

            return false;
        }

        /// <summary>
        /// Releases mid-field cover locks for attackers, counterattacking defenders, en-route reinforcements,
        /// and outer-ring defenders when a held objective is actively ticking against their side.
        /// Fortified defenders only leave perimeter bunkers/trenches during a critical unengaged contest.
        /// </summary>
        public static bool ShouldReleaseDefenderCoverLockToContest(
            bool isActivelyDefendingPosition,
            bool isInsideMoveOrderArea,
            bool isInsideObjectiveZone,
            bool objectiveTickingAgainst,
            bool engagedOrUnderFire,
            bool holdingMinDwell,
            bool keepSpecialTask,
            bool anchoredOverlookingBeach = false,
            bool isFortifiedDefenderPosition = false,
            bool isCriticalContest = false)
        {
            if (keepSpecialTask || holdingMinDwell)
                return false;

            if (!isActivelyDefendingPosition)
                return !isInsideMoveOrderArea && !engagedOrUnderFire;

            if (anchoredOverlookingBeach)
                return false;

            if (isFortifiedDefenderPosition)
            {
                if (objectiveTickingAgainst && !isInsideObjectiveZone)
                    return isCriticalContest;

                return false;
            }

            if (objectiveTickingAgainst && !isInsideObjectiveZone)
                return true;

            return !isInsideMoveOrderArea && !isInsideObjectiveZone && !engagedOrUnderFire;
        }

        public static bool ShouldReleaseCoverForHumanFollowLeader(
            bool hasActiveHumanFollowLeader,
            bool isHumanLeaderAfk,
            float distToHumanLeaderSq,
            bool isBleeding,
            bool isReloading,
            float suppression,
            float pullRadiusMeters = 22.0f)
        {
            if (!hasActiveHumanFollowLeader || isHumanLeaderAfk)
                return false;
            if (isBleeding || isReloading || suppression >= 42.0f)
                return false;
            float pull = LogicMath.Clamp(pullRadiusMeters, 10.0f, 40.0f);
            return distToHumanLeaderSq > pull * pull;
        }

        public static void ComputeCoverSeekSearchParams(
            float coverSeekRadiusMeters,
            out float probeRadius,
            out float boundSearchRadius,
            out float maxBoundDist)
        {
            float r = LogicMath.Clamp(coverSeekRadiusMeters, 14.0f, 26.0f);
            probeRadius = r;
            boundSearchRadius = LogicMath.Clamp(r * 0.90f, 14.0f, 23.0f);
            maxBoundDist = LogicMath.Clamp(r + 8.0f, 22.0f, 34.0f);
        }

        public static bool ShouldTriggerStreetHazardCoverDiversion(
            bool hasActiveSquadThreat,
            float rawHarmNow,
            float projHarm,
            bool underFireActive,
            float underFireDist,
            float gunfireDist)
        {
            if (hasActiveSquadThreat)
                return true;
            if (rawHarmNow >= 0.16f || projHarm >= 0.16f)
                return true;
            if (underFireActive && underFireDist <= 75.0f)
                return true;
            if (gunfireDist > 0f && gunfireDist <= 65.0f)
                return true;
            return false;
        }

        public const float WitnessedKillerWindowSeconds = 18.0f;

        /// <summary>
        /// True when a bot should stay crouched rather than forcing an immediate upright sprint stand
        /// (player fire-lane yield, close AT tank blind-zone/turret sweep, or short bleeding step).
        /// </summary>
        public static bool ShouldSuppressImmediateSprintStand(
            bool inPlayerFireLaneHold,
            bool inArmorBlindCrouch,
            bool isBleeding,
            bool isCharging,
            float remDistSq)
        {
            return inPlayerFireLaneHold ||
                   inArmorBlindCrouch ||
                   (isBleeding && !isCharging && remDistSq <= 8.0f * 8.0f);
        }

        /// <summary>
        /// Blocks rapid back-and-forth Idle&lt;-&gt;Crouch reversals triggered with forceImmediate within 0.95s
        /// while permitting immediate Prone lifts and genuine emergency bypasses (grenade reflex, melee,
        /// stationary bleeding drop).
        /// </summary>
        public static bool ShouldBlockRapidImmediatePoseReversal(
            bool forceImmediate,
            InfantryPose curPose,
            InfantryPose desiredPose,
            InfantryPose lastTrackedPose,
            float secondsSinceLastTransition,
            bool isEmergencyBypass)
        {
            if (!forceImmediate || isEmergencyBypass)
                return false;

            if (curPose == InfantryPose.Prone || desiredPose == InfantryPose.Prone || curPose == desiredPose)
                return false;

            return desiredPose == lastTrackedPose &&
                   secondsSinceLastTransition >= 0f &&
                   secondsSinceLastTransition < 0.95f;
        }

        /// <summary>
        /// Unified rapid Idle&lt;-&gt;Crouch reversal guard applied symmetrically to both forceImmediate
        /// and standard SetBotPose calls inside SoldierStanceArbiter. Enforces a 2.10s dwell floor before
        /// bouncing back to <paramref name="lastTrackedPose"/>, while still allowing immediate emergency/prone
        /// transitions and fast stationary ducks under heavy fire (&gt;= 60 suppression after 0.85s).
        /// </summary>
        public static bool ShouldBlockRapidPoseReversal(
            InfantryPose curPose,
            InfantryPose desiredPose,
            InfantryPose lastTrackedPose,
            float secondsSinceLastTransition,
            bool isEmergencyBypass,
            float suppression,
            bool wantsToMove,
            float minDwellSeconds = 2.10f)
        {
            if (isEmergencyBypass)
                return false;

            if (curPose == InfantryPose.Prone || desiredPose == InfantryPose.Prone || curPose == desiredPose)
                return false;

            if (desiredPose != lastTrackedPose || secondsSinceLastTransition < 0f)
                return false;

            if (curPose == InfantryPose.Standing &&
                desiredPose == InfantryPose.Crouch &&
                !wantsToMove &&
                suppression >= 60.0f)
            {
                return secondsSinceLastTransition < 0.85f;
            }

            return secondsSinceLastTransition < minDwellSeconds;
        }

        /// <summary>
        /// Non-omniscient gate determining whether an ally witnessed a fatal/downing casualty close enough
        /// to attribute priority against the killer (symmetric for AI and human killers).
        /// </summary>
        public static bool ShouldRecordWitnessedKiller(
            bool featureEnabled,
            bool isFatalOrDown,
            bool sameSquad,
            float witnessDistMeters,
            bool hasVisualLosToCasualty,
            bool hasKillerOriginOrCue)
        {
            if (!featureEnabled || !isFatalOrDown || !hasKillerOriginOrCue)
                return false;

            if (sameSquad)
                return (hasVisualLosToCasualty && witnessDistMeters <= 25.0f) || witnessDistMeters <= 14.0f;

            return hasVisualLosToCasualty && witnessDistMeters <= 14.0f;
        }

        /// <summary>
        /// Smoothly decaying HVT score bonus for targeting a witnessed killer (1 kill = +24 peak, 2+ = +40 peak,
        /// decaying down to 40% across <paramref name="maxWindowSeconds"/>).
        /// </summary>
        public static float ComputeWitnessedKillerPriorityBonus(
            bool featureEnabled,
            bool isMatchingKiller,
            int witnessedKillCount,
            float remainingSeconds,
            float maxWindowSeconds = WitnessedKillerWindowSeconds)
        {
            if (!featureEnabled || !isMatchingKiller || witnessedKillCount <= 0 || remainingSeconds <= 0f || maxWindowSeconds <= 0f)
                return 0f;

            float baseBonus = witnessedKillCount >= 2 ? 40.0f : 24.0f;
            float t01 = LogicMath.Clamp(remainingSeconds / maxWindowSeconds, 0f, 1f);
            return baseBonus * (0.40f + 0.60f * t01);
        }

        /// <summary>
        /// Pure stance-lease arbitration rule matching <c>SoldierStanceArbiter</c>: permits a pose request
        /// when its priority meets or exceeds the active unexpired lease, or when an emergency reflex forces immediate override.
        /// </summary>
        public static bool EvaluateStanceLeaseDecision(
            byte activePriority,
            float activeExpireTime,
            byte requestedPriority,
            float now,
            bool forceImmediate)
        {
            byte effectiveActive = (activePriority != 0 && now < activeExpireTime) ? activePriority : (byte)0;
            if (requestedPriority >= effectiveActive)
                return true;

            return forceImmediate && requestedPriority >= 6;
        }

        /// <summary>
        /// Computes the minimum-safe stance lease expiration timestamp (<c>max(currentExpire, now + max(0.05, leaseSec))</c>).
        /// </summary>
        public static float ComputeMergedStanceLeaseExpire(float currentExpire, float now, float leaseSec)
        {
            float candidate = now + (leaseSec > 0.05f ? leaseSec : 0.05f);
            return candidate > currentExpire ? candidate : currentExpire;
        }

        /// <summary>
        /// Computes adaptive muzzle wall-check cadence in RotateAndFireToward. Keeps CQB (&lt;= 14m) snappy
        /// while spacing mid/long-range wall checks and easing raycast pressure on &lt; 71 FPS main threads.
        /// </summary>
        public static float ComputeWallCheckInterval(float distMeters, float frameDt)
        {
            bool busyFrame = frameDt > 0.014f;
            if (distMeters <= 14.0f)
                return busyFrame ? 0.20f : 0.16f;
            return busyFrame ? 0.26f : 0.22f;
        }

        public static bool ShouldOpenGroundGunnerUseProne(bool isGunner, bool onCover, float targetDistMeters)
        {
            return isGunner && !onCover && targetDistMeters >= 12.0f;
        }

        public static void EvaluateProneBipodRetryCooldown(
            bool canStartDeployNow,
            byte consecutiveFails,
            out float nextCheckDelaySec,
            out float noProneCooldownSec,
            out byte nextFailCount)
        {
            if (!canStartDeployNow)
            {
                nextCheckDelaySec = 0.55f;
                noProneCooldownSec = 0f;
                nextFailCount = consecutiveFails;
                return;
            }

            if (consecutiveFails < 1)
            {
                nextCheckDelaySec = 0.85f;
                noProneCooldownSec = 0f;
                nextFailCount = (byte)(consecutiveFails + 1);
                return;
            }

            nextCheckDelaySec = 2.0f;
            noProneCooldownSec = 6.0f;
            nextFailCount = 0;
        }

        public static float ComputePinnedProneHoldSeconds(float suppression, float nearestCoverDist)
        {
            if (suppression < 42.0f || nearestCoverDist <= 5.0f)
                return 0f;

            return LogicMath.Clamp(3.5f + (suppression - 42.0f) / 28.0f, 3.5f, 5.5f);
        }

        public static bool ShouldHoldPinnedProneSuppression(
            bool currentlyProne,
            bool isInCover,
            bool onBridge,
            bool isBleeding,
            bool isEmergencyEvade,
            float suppression,
            float nearestCoverDist,
            float now,
            float pinnedProneUntil)
        {
            return currentlyProne &&
                   !isInCover &&
                   !onBridge &&
                   !isBleeding &&
                   !isEmergencyEvade &&
                   now < pinnedProneUntil &&
                   suppression >= 28.0f &&
                   nearestCoverDist > 5.0f;
        }

        public static float ComputeCoverDashNoProneSeconds(float destDistMeters, bool hasIntactCombatCover)
        {
            if (!hasIntactCombatCover || destDistMeters <= 1.8f || destDistMeters > 16.0f)
                return 0f;

            return LogicMath.Clamp((destDistMeters / 4.2f) + 0.6f, 1.8f, 3.4f);
        }

        public static float ComputeMuzzleSpineObstructionCheckDist(
            InfantryPose pose,
            float cfgMuzzleCheckDist,
            float distToTarget,
            bool actualGunRayClear)
        {
            float maxAllowed = distToTarget - 0.35f;
            if (maxAllowed <= 0.25f)
                return 0f;

            float baseNear = LogicMath.Max(0.5f, cfgMuzzleCheckDist) + 0.65f;
            if (pose == InfantryPose.Prone || actualGunRayClear)
                return LogicMath.Min(baseNear, maxAllowed);

            float midWall = distToTarget > 3.5f ? LogicMath.Min(7.5f, distToTarget * 0.38f) : maxAllowed;
            return LogicMath.Min(LogicMath.Max(baseNear, midWall), maxAllowed);
        }

        /// <summary>
        /// Returns false when a close visible threat or incoming side-fire attacker should interrupt
        /// Committed Forward Bound sprint suppression instead of running blindly past the shooter.
        /// </summary>
        public static bool ShouldCommittedBoundSuppressCombat(
            bool hasVisibleEnemy,
            float targetDist,
            bool isSeekingCoverOrFallback,
            bool isUnderFireFromTarget)
        {
            if (!hasVisibleEnemy)
                return true;
            if (isUnderFireFromTarget && targetDist <= 28.0f)
                return false;
            if (!isSeekingCoverOrFallback && targetDist <= 18.0f)
                return false;
            if (isSeekingCoverOrFallback && targetDist <= 8.5f)
                return false;
            return true;
        }

        /// <summary>
        /// Escalates persistent unresolvable wall/muzzle blocks from Emergent harm degradation
        /// to breaking the deadlocked target lock so bots stop staring at each other with lowered rifles.
        /// </summary>
        public static PersistentWallBlockAction EvaluatePersistentWallBlockEscape(
            bool isWallBlockedNow,
            float wallBlockedSince,
            float now,
            bool isFullyOccluded)
        {
            if (!isWallBlockedNow || wallBlockedSince <= 0f || now < wallBlockedSince)
                return PersistentWallBlockAction.None;

            float elapsed = now - wallBlockedSince;
            if ((isFullyOccluded && elapsed >= 1.6f) || elapsed >= 2.8f)
                return PersistentWallBlockAction.BreakTargetLock;
            if (elapsed >= 1.4f)
                return PersistentWallBlockAction.DegradeEmergentHarm;
            return PersistentWallBlockAction.None;
        }

        /// <summary>
        /// Suppresses rearward tactical retreats and open-field rearward scatter when the user disables
        /// 3-Tier Tactical Retreats &amp; Regroup, or for amphibious beachhead invaders under non-armor fire
        /// so landing waves hold/shift laterally along the seawall rather than retreating back onto open sand.
        /// </summary>
        public static bool ShouldSuppressRearwardFallback(
            bool tacticalRetreatsEnabled,
            bool isAmphibiousBeachInvader,
            bool uncounterableArmorClose)
        {
            if (!tacticalRetreatsEnabled)
                return true;
            if (isAmphibiousBeachInvader && !uncounterableArmorClose)
                return true;
            return false;
        }

        /// <summary>
        /// Scores cover candidates relative to an attacking soldier's horizontal advance axis.
        /// Rewards forward and lateral cover, penalizes backtracking behind an advancing attacker,
        /// and rejects rearward beach backtracking on amphibious beachhead landings.
        /// Defenders and micro-steps (&lt;= 1.6m, e.g. snapping onto an adjacent seawall lip) are never penalized.
        /// </summary>
        public static void ComputeAttackerCoverDirectionPenalty(
            bool isAttacker,
            bool isAmphibiousBeachInvader,
            bool urgentSelfPreservation,
            float dotTowardAdvance,
            float stepDistMeters,
            out bool rejectCandidate,
            out float scoreMult,
            out float scoreAdd)
        {
            rejectCandidate = false;
            scoreMult = 1.0f;
            scoreAdd = 0f;

            if (!isAttacker || stepDistMeters <= 1.6f)
                return;

            // Forward hemisphere (advancing toward objective / threat)
            if (dotTowardAdvance >= 0.25f)
            {
                scoreMult = isAmphibiousBeachInvader ? 0.52f : 0.68f;
                return;
            }

            // Lateral arc (spreading along a seawall / hedgerow / street line)
            if (dotTowardAdvance >= -0.15f)
            {
                scoreMult = isAmphibiousBeachInvader ? 0.85f : 0.95f;
                return;
            }

            // Obliquely rearward (-0.45 .. -0.15)
            if (dotTowardAdvance >= -0.45f)
            {
                if (isAmphibiousBeachInvader && !urgentSelfPreservation && stepDistMeters > 4.0f)
                {
                    rejectCandidate = true;
                    scoreMult = 6.0f;
                    scoreAdd = 180.0f;
                    return;
                }

                if (isAmphibiousBeachInvader)
                {
                    scoreMult = 4.0f;
                    scoreAdd = 64.0f;
                }
                else
                {
                    scoreMult = urgentSelfPreservation ? 1.65f : 2.60f;
                    scoreAdd = urgentSelfPreservation ? 9.0f : 25.0f;
                }
                return;
            }

            // Directly rearward (< -0.45): turning back on enemy to backtrack behind assault line
            if (isAmphibiousBeachInvader &&
                stepDistMeters > 2.5f &&
                (!urgentSelfPreservation || stepDistMeters > 4.5f))
            {
                rejectCandidate = true;
                scoreMult = 12.0f;
                scoreAdd = 400.0f;
                return;
            }

            if (!isAmphibiousBeachInvader && !urgentSelfPreservation && stepDistMeters > 6.5f)
            {
                rejectCandidate = true;
                scoreMult = 8.0f;
                scoreAdd = 196.0f;
                return;
            }

            scoreMult = urgentSelfPreservation ? 2.40f : 4.50f;
            scoreAdd = urgentSelfPreservation ? 25.0f : 81.0f;
        }

        /// <summary>
        /// Evaluates whether a session's cumulative defender cover telemetry breaches
        /// the permanent defender cover-churn RED FLAG threshold.
        /// </summary>
        public static bool EvaluateDefenderCoverChurnRedFlag(
            int pulseCount,
            int defInfSamples,
            int defInfInCoverSamples,
            int defInfMovingOutSamples,
            int defCoverBreaks,
            float elapsedSec,
            out float coverPct,
            out float movingOutPct,
            out float breaksPerDefMin)
        {
            coverPct = defInfSamples > 0 ? (100f * defInfInCoverSamples / defInfSamples) : 0f;
            movingOutPct = defInfSamples > 0 ? (100f * defInfMovingOutSamples / defInfSamples) : 0f;
            float avgDefInf = pulseCount > 0 ? ((float)defInfSamples / pulseCount) : 0f;
            float durMin = elapsedSec > 0f ? (elapsedSec / 60f) : 0f;
            float defMin = avgDefInf * durMin;
            breaksPerDefMin = defMin > 0.01f ? (defCoverBreaks / defMin) : 0f;

            if (elapsedSec < 45f || defInfSamples < 30 || pulseCount < 6)
                return false;

            if (breaksPerDefMin >= 2.0f)
                return true;

            if (coverPct < 25f && movingOutPct >= 25f && breaksPerDefMin >= 0.15f)
                return true;

            return false;
        }

        public static bool EvaluateSpacingScatterTerrainHazard(
            bool hasWaterLevel,
            float waterY,
            float myPosY,
            float moveDestY,
            float scatterY,
            float flatDistFromMyPosToScatter,
            bool isBotUnderground,
            out bool isWaterDrop,
            out bool isSheerCliffUpJump)
        {
            isWaterDrop = false;
            isSheerCliffUpJump = false;

            if (hasWaterLevel && myPosY > waterY + 0.45f && moveDestY > waterY + 0.45f)
            {
                if (scatterY <= waterY - 0.35f ||
                    (myPosY > waterY + 1.20f && scatterY <= waterY + 0.10f))
                {
                    isWaterDrop = true;
                    return true;
                }
            }

            if (scatterY < myPosY - 2.6f && moveDestY >= myPosY - 1.5f)
            {
                float dropY = myPosY - scatterY;
                float safeFlat = LogicMath.Max(flatDistFromMyPosToScatter, 1.0f);
                if (dropY >= 5.5f || (dropY / safeFlat) >= 0.42f)
                    return true;
            }

            if (isBotUnderground && scatterY > myPosY + 3.0f)
            {
                isSheerCliffUpJump = true;
                return true;
            }

            float upY = scatterY - myPosY;
            if (upY > 6.0f && flatDistFromMyPosToScatter < upY * 1.15f)
            {
                isSheerCliffUpJump = true;
                return true;
            }

            return false;
        }

        public static bool IsNaturalRockOrCliffName(string lowerName)
        {
            if (string.IsNullOrEmpty(lowerName))
                return false;

            if (lowerName.Contains("rock") ||
                lowerName.Contains("cliff") ||
                lowerName.Contains("boulder") ||
                lowerName.Contains("cave") ||
                lowerName.Contains("crater") ||
                lowerName.Contains("volcan") ||
                lowerName.Contains("hill") ||
                lowerName.Contains("mountain"))
            {
                return true;
            }

            // Match standalone "ridge" token without matching "bridge" / "footbridge" / "drawbridge".
            int idx = lowerName.IndexOf("ridge", System.StringComparison.Ordinal);
            while (idx >= 0)
            {
                bool leftBoundary = idx == 0 || !(lowerName[idx - 1] >= 'a' && lowerName[idx - 1] <= 'z');
                if (leftBoundary)
                    return true;
                idx = lowerName.IndexOf("ridge", idx + 5, System.StringComparison.Ordinal);
            }

            return false;
        }

        public static bool IsWalkableHillsideBoundChord(
            float flatDistMeters,
            float deltaY,
            bool hasMidpointHit,
            float midNormalY,
            float midDeltaFromStartY)
        {
            if (flatDistMeters < 0.5f)
                return false;

            if (deltaY > 0f && deltaY > LogicMath.Max(2.8f, flatDistMeters * 0.72f))
                return false;

            if (deltaY > 4.0f)
            {
                if (!hasMidpointHit || midNormalY < 0.55f)
                    return false;

                float halfMaxStep = LogicMath.Max(2.5f, flatDistMeters * 0.45f);
                if (midDeltaFromStartY > halfMaxStep || (deltaY - midDeltaFromStartY) > halfMaxStep)
                    return false;
            }

            return true;
        }

        public static bool ShouldTriggerHillsideClimbStall(
            float targetDeltaY,
            float elapsedSec,
            float startY,
            float currentY,
            float startFlatDistSq,
            float currentFlatDistSq)
        {
            if (targetDeltaY < 8.0f || elapsedSec < 13.5f)
                return false;

            if ((currentY - startY) >= 3.0f)
                return false;

            float startFlat = startFlatDistSq > 0f ? LogicMath.Sqrt(startFlatDistSq) : 0f;
            float curFlat = currentFlatDistSq > 0f ? LogicMath.Sqrt(currentFlatDistSq) : 0f;
            return (startFlat - curFlat) < 7.0f;
        }
    }

    public enum PersistentWallBlockAction : byte
    {
        None = 0,
        DegradeEmergentHarm = 1,
        BreakTargetLock = 2
    }

    public enum CloseAmbushSuppressionResponse : byte
    {
        None = 0,
        SmgReturnFireMoving = 1,
        RiflePauseSnapshot = 2
    }
}
