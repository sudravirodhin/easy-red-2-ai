using System;
using System.Collections.Generic;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    /// <summary>
    /// Live IL2CPP runtime bridge connecting Easy Red 2 entities, combat events, and native executors
    /// to <see cref="EmergentEngine"/> across all 3 tiers (Individual, Squad/Crew, Team Command Net).
    /// </summary>
    public static class EmergentRuntimeBridge
    {
        public struct SquadHeartbeatState
        {
            public float LastHeartbeatTime;
            public Vector3 LastKnownPos;
            public string Faction;
            public bool HadRadioLink;
            public bool MiaStamped;
            public bool BalkActive;
            public EmergentEngine.Tier2SquadDirective Directive;
            public EmergentEngine.Tier2BalkReason BalkReason;
            public float SectorDesperationBias;
            public EmergentEngine.Tier3NetLever LastT3Lever;
            public float DirectiveCommitUntil;
            public float LastThreatSeenTime;
        }

        private static float ComputeWeaponEffectiveRangeWeight(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            GenericGun gun,
            bool isGunner,
            VeteranAndTacticsPatches.SoldierPersonality personality,
            float dist,
            float now)
        {
            if (gun == null || dist <= 1.0f)
                return 1.0f;

            float dmgRange = Mathf.Max(25f, gun.DamageRange());
            AmmoItem ammo = gun.GetAmmoItem() ?? gun.usedAmmoItem;
            BulletData bd = ammo != null ? ammo.GetBulletData() : null;

            float optimal;
            float taper;
            if (gun.isFlamethrower || (bd != null && bd.IsFire()))
            {
                optimal = 22f;
                taper = 42f;
            }
            else if (bd != null && bd.IsShotgun())
            {
                optimal = 24f;
                taper = 65f;
            }
            else if (gun.IsPistol())
            {
                optimal = 22f;
                taper = 65f;
            }
            else if (gun.IsAtWeapon())
            {
                if (dmgRange >= 150f && !gun.IsGrenadeLauncher())
                {
                    optimal = 110f;
                    taper = 210f;
                }
                else
                {
                    optimal = 50f;
                    taper = 105f;
                }
            }
            else if (h != null && AiCore.GetCachedOpticZoom(h, now) >= 2.2f)
            {
                optimal = 260f;
                taper = 420f;
            }
            else if (isGunner)
            {
                optimal = 210f;
                taper = 360f;
            }
            else if (dmgRange <= 135f ||
                     (personality >= VeteranAndTacticsPatches.SoldierPersonality.Assaulter_Shock &&
                      personality <= VeteranAndTacticsPatches.SoldierPersonality.Assaulter_Skirmisher &&
                      dmgRange <= 185f))
            {
                optimal = 55f;
                taper = 130f;
            }
            else
            {
                optimal = Mathf.Clamp(dmgRange * 0.55f, 115f, 185f);
                taper = Mathf.Max(optimal + 90f, dmgRange);
            }

            if (dist <= optimal)
                return 1.0f;
            if (dist <= taper)
                return Mathf.Lerp(1.0f, 0.35f, (dist - optimal) / Mathf.Max(1f, taper - optimal));

            return Mathf.Lerp(0.35f, 0.18f, Mathf.Clamp01((dist - taper) / Mathf.Max(30f, taper * 0.65f)));
        }

        private static float ComputeAtWeaponArmorWeight(
            Soldier soldier,
            GenericGun heldGun,
            float hullArmorMm,
            float dist)
        {
            GenericGun atGun = (heldGun != null && heldGun.IsAtWeapon()) ? heldGun : null;
            if (atGun == null && soldier != null)
            {
                for (int slot = 0; slot <= 2; slot++)
                {
                    GenericGun g = soldier.GetHeldGun(slot);
                    if (g != null && g.IsAtWeapon() && (g.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g)))
                    {
                        atGun = g;
                        break;
                    }
                }
            }
            if (atGun == null)
                return 0.65f;

            float dmgRange = Mathf.Max(25f, atGun.DamageRange());
            float optimal = (dmgRange >= 150f && !atGun.IsGrenadeLauncher()) ? 110f : 50f;
            float taper = (dmgRange >= 150f && !atGun.IsGrenadeLauncher()) ? 210f : 105f;

            float rangeW = dist <= optimal
                ? 1.0f
                : (dist <= taper
                    ? Mathf.Lerp(1.0f, 0.35f, (dist - optimal) / Mathf.Max(1f, taper - optimal))
                    : Mathf.Lerp(0.35f, 0.18f, Mathf.Clamp01((dist - taper) / Mathf.Max(30f, taper * 0.65f))));

            AmmoItem ammo = atGun.GetAmmoItem() ?? atGun.usedAmmoItem;
            BulletData bd = ammo != null ? ammo.GetBulletData() : null;
            if (bd != null && hullArmorMm > 15f)
            {
                float pen = bd.CalculateMmPenetrationWithFallof(dist);
                if (pen > 0.1f && pen < hullArmorMm * 0.80f)
                    rangeW *= 0.45f;
            }

            return rangeW;
        }

        private static readonly EmergentEngine.DangerStampRing _side0Stamps = new EmergentEngine.DangerStampRing();
        private static readonly EmergentEngine.DangerStampRing _side1Stamps = new EmergentEngine.DangerStampRing();
        private static readonly CommandAndHqPolicy.KillzoneClusterRing _side0Killzones = new CommandAndHqPolicy.KillzoneClusterRing();
        private static readonly CommandAndHqPolicy.KillzoneClusterRing _side1Killzones = new CommandAndHqPolicy.KillzoneClusterRing();
        private static readonly EmergentEngine.IntentBoard _side0Intents = new EmergentEngine.IntentBoard();
        private static readonly EmergentEngine.IntentBoard _side1Intents = new EmergentEngine.IntentBoard();
        private static readonly Dictionary<IntPtr, SquadHeartbeatState> _squadHeartbeats = new Dictionary<IntPtr, SquadHeartbeatState>(64);
        private static readonly HashSet<IntPtr> _seenAliveSquadPtrs = new HashSet<IntPtr>(64);
        private static readonly List<IntPtr> _miaCheckKeyBuffer = new List<IntPtr>(64);

        // Telemetry Counters (Zero-Alloc)
        private static readonly int[] _actionCounts = new int[24];
        private static readonly int[] _reflexCounts = new int[8];
        private static int _totalT1Decisions;
        public static int TotalT1DecisionsCount => _totalT1Decisions;
        public static int LoneAdvanceBrakesCount;
        private static int _prereqChainsCount;
        private static int _unsafeChainsRejectedCount;
        private static int _troopInteractionsCount;
        private static int _thrashWatchdogCount;
        private static int _tier2BalksCount;
        private static int _tier3LeversCount;
        private static int _miaTimeoutsCount;
        private static int _dangerStampsEmittedCount;
        private static int _enemyReliefStampsCount;
        private static int _airGroundRunsCount;
        private static int _airInterceptsCount;
        private static float _nextPeriodicTelemetryTime;
        private static float _nextNetTickTime;
        private static EmergentEngine.Tier3NetLever _lastSide0Lever;
        private static EmergentEngine.Tier3NetLever _lastSide1Lever;

        internal static EmergentEngine.Tier3NetLever GetActiveTier3LeverForSide(int sideIdx)
            => sideIdx == 0 ? _lastSide0Lever : (sideIdx == 1 ? _lastSide1Lever : EmergentEngine.Tier3NetLever.None);
        private static float _side0Desperation;
        private static float _side1Desperation;
        private static readonly float[] _sideSmoothedHeat = new float[2];
        private static readonly float[] _sideLeverCommitUntil = new float[2];
        private static float _nextMatchPulseTime;
        private static int _lastPulseS0Act;
        private static int _lastPulseS1Act;
        private static float _lastPulseS0Tkt = 1f;
        private static float _lastPulseS1Tkt = 1f;
        private static int _lastPulseS0Balk;
        private static int _lastPulseS1Balk;
        private static int _lastPulseS0Mia;
        private static int _lastPulseS1Mia;
        private static float _lastPulseS0Heat;
        private static float _lastPulseS1Heat;
        private static readonly List<Squad> _reusableConnectedInfSquads = new List<Squad>(32);
        private static readonly List<Squad> _reusableActiveVehAnvils = new List<Squad>(16);

        public static void ResetOnSceneRestart()
        {
            _side0Stamps.Clear();
            _side1Stamps.Clear();
            _side0Killzones.Clear();
            _side1Killzones.Clear();
            _side0Intents.Clear();
            _side1Intents.Clear();
            _squadHeartbeats.Clear();
            _seenAliveSquadPtrs.Clear();
            _miaCheckKeyBuffer.Clear();
            _reusableConnectedInfSquads.Clear();
            _reusableActiveVehAnvils.Clear();
            Array.Clear(_actionCounts, 0, _actionCounts.Length);
            Array.Clear(_reflexCounts, 0, _reflexCounts.Length);
            _totalT1Decisions = 0;
            LoneAdvanceBrakesCount = 0;
            _prereqChainsCount = 0;
            _unsafeChainsRejectedCount = 0;
            _troopInteractionsCount = 0;
            _thrashWatchdogCount = 0;
            _tier2BalksCount = 0;
            _tier3LeversCount = 0;
            _miaTimeoutsCount = 0;
            _dangerStampsEmittedCount = 0;
            _enemyReliefStampsCount = 0;
            _airGroundRunsCount = 0;
            _airInterceptsCount = 0;
            _nextPeriodicTelemetryTime = 0f;
            _nextNetTickTime = 0f;
            _lastSide0Lever = EmergentEngine.Tier3NetLever.None;
            _lastSide1Lever = EmergentEngine.Tier3NetLever.None;
            _side0Desperation = 0f;
            _side1Desperation = 0f;
            Array.Clear(_sideSmoothedHeat, 0, 2);
            Array.Clear(_sideLeverCommitUntil, 0, 2);
            _nextMatchPulseTime = 0f;
            _lastPulseS0Act = 0;
            _lastPulseS1Act = 0;
            _lastPulseS0Tkt = 1f;
            _lastPulseS1Tkt = 1f;
            _lastPulseS0Balk = 0;
            _lastPulseS1Balk = 0;
            _lastPulseS0Mia = 0;
            _lastPulseS1Mia = 0;
            _lastPulseS0Heat = 0f;
            _lastPulseS1Heat = 0f;
        }

        public static void RecordLastHitContext(Soldier victim, byte hitKind, float hitDist, float now, byte hitCause = 0)
        {
            if (victim == null || victim.Pointer == IntPtr.Zero)
                return;
            if (!BotActionTrace.IsEnabled &&
                (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value))
            {
                return;
            }

            AiCore.SoldierFastHandles vh = AiCore.GetOrCreateSoldierHandles(victim);
            if (vh != null)
            {
                vh.Emergent.LastHitKind = hitKind;
                vh.Emergent.LastHitCause = hitCause;
                vh.Emergent.LastHitDist = hitDist;
                vh.Emergent.LastHitTime = now;
            }
        }

        internal static int ResolveSideIndex(string faction)
        {
            if (string.IsNullOrEmpty(faction))
                return 0;

            AiCore.BattleTheaterSnapshot t = AiCore.GetBattleTheaterSnapshot();
            if (!string.IsNullOrEmpty(t.InvadersFactionId) && AiCore.AreSameSideFactions(faction, t.InvadersFactionId))
                return 0;
            if (!string.IsNullOrEmpty(t.DefendersFactionId) && AiCore.AreSameSideFactions(faction, t.DefendersFactionId))
                return 1;
            return faction.EndsWith("_axis", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        private static EmergentEngine.DangerStampRing GetRing(int sideIdx) => sideIdx == 0 ? _side0Stamps : _side1Stamps;
        private static CommandAndHqPolicy.KillzoneClusterRing GetKillzones(int sideIdx) => sideIdx == 0 ? _side0Killzones : _side1Killzones;
        private static EmergentEngine.IntentBoard GetIntents(int sideIdx) => sideIdx == 0 ? _side0Intents : _side1Intents;

        /// <summary>
        /// Bounds outer-ring defender cover-lock releases during contested caps to at most 2 non-MG/non-Marksman/
        /// non-fortified units per objective (once cap progress &gt;= 0.25), so the rest of the defending squad
        /// holds cover and lays down overwatch fire instead of simultaneously stripping cover in a 4.5s loop.
        /// </summary>
        internal static bool TryAuthorizeDefenderCoverReleaseForContest(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Squad sq,
            SquadTask curTask,
            string faction,
            float capProgress,
            bool isFortifiedCover,
            float now)
        {
            if (isFortifiedCover || capProgress < 0.25f || h == null || h.Ptr == IntPtr.Zero || string.IsNullOrEmpty(faction))
                return false;

            var pers = VeteranAndTacticsPatches.GetPersonality(soldier);
            if (pers == VeteranAndTacticsPatches.SoldierPersonality.Gunner_Anchor ||
                pers == VeteranAndTacticsPatches.SoldierPersonality.Marksman_Spotter)
                return false;

            bool hasTask = !ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero;
            long targetKey = hasTask ? PtrToKey(curTask.Pointer) : (sq != null && sq.Pointer != IntPtr.Zero ? PtrToKey(sq.Pointer) : 0L);
            if (targetKey == 0L)
                return false;

            Vector3 targetPos = hasTask ? curTask.GetTaskDestination() : (h.Tr != null ? AiCore.FastGetPosition(h.Tr) : Vector3.zero);
            return GetIntents(ResolveSideIndex(faction)).TryClaimCapped(
                EmergentEngine.IntentKind.CanAidContestObjective,
                targetKey,
                PtrToKey(h.Ptr),
                targetPos,
                2,
                12.0f,
                now);
        }

        internal static bool TryFindBlockingApproachKillzone(
            string faction,
            Vector3 leaderPos,
            Vector3 objectivePos,
            bool hasRadio,
            float now,
            out CommandAndHqPolicy.KillzoneCluster kz)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
            {
                kz = default;
                return false;
            }

            if (!GetKillzones(ResolveSideIndex(faction)).TryFindBlockingApproachKillzone(
                    leaderPos.x, leaderPos.y, leaderPos.z,
                    objectivePos.x, objectivePos.z,
                    hasRadio,
                    maxLookaheadMeters: 90.0f,
                    now,
                    out kz,
                    out bool needsVisualLosCheck))
            {
                return false;
            }

            if (needsVisualLosCheck)
            {
                Vector3 eye = new Vector3(leaderPos.x, leaderPos.y + 1.5f, leaderPos.z);
                Vector3 bodyPt = new Vector3(kz.CenterX, kz.CenterY + 0.6f, kz.CenterZ);
                if (Physics.Linecast(eye, bodyPt, AiCore.GetSolidEnvironmentMask(), QueryTriggerInteraction.Ignore))
                    return false;
            }

            return true;
        }

        internal static bool IsPointInKnownKillzone(
            string faction,
            Vector3 point,
            Vector3 observerPos,
            bool hasRadio,
            float now,
            out bool hasShooter,
            out Vector3 shooterPos,
            out int deathCount)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
            {
                hasShooter = false;
                shooterPos = AiCore.VecZero;
                deathCount = 0;
                return false;
            }

            if (!GetKillzones(ResolveSideIndex(faction)).IsPointInsideActiveKillzone(
                    point.x, point.y, point.z,
                    observerPos.x, observerPos.y, observerPos.z,
                    hasRadio,
                    now,
                    out hasShooter,
                    out float sx,
                    out float sz,
                    out deathCount))
            {
                shooterPos = AiCore.VecZero;
                return false;
            }

            shooterPos = hasShooter ? new Vector3(sx, point.y, sz) : AiCore.VecZero;
            return true;
        }

        internal static float EvaluateSpotProjectedHarm(
            string faction,
            Vector3 queryPos,
            Vector3 observerPos,
            long observerSquadId,
            bool hasRadio,
            float now)
        {
            if (string.IsNullOrEmpty(faction))
                return 0f;

            return GetRing(ResolveSideIndex(faction)).EvaluateSpotProjectedHarm(
                queryPos,
                observerPos,
                observerSquadId,
                hasRadio,
                isHeavyArmor: false,
                isLightArmor: false,
                EmergentEngine.EmergentTier.Individual,
                now,
                out _,
                out _,
                out _);
        }

        internal static bool HasActiveEmergentCombatNear(string faction, Vector3 pos, float now)
        {
            if (string.IsNullOrEmpty(faction))
                return false;

            int sideIdx = ResolveSideIndex(faction);
            float projHarm = GetRing(sideIdx).EvaluateSpotProjectedHarm(
                pos,
                pos,
                0L,
                true,
                false,
                false,
                EmergentEngine.EmergentTier.Individual,
                now,
                out int activeStamps,
                out _,
                out _);
            return activeStamps > 0 || projHarm >= 0.12f;
        }

        internal static bool TryGetNearestDangerStampDirection(
            string faction,
            Vector3 myPos,
            long squadId,
            bool isConnectedToRadioNet,
            float now,
            out Vector3 toConflict,
            out float distSq)
        {
            toConflict = Vector3.zero;
            distSq = float.MaxValue;
            if (string.IsNullOrEmpty(faction))
                return false;

            int sideIdx = ResolveSideIndex(faction);
            EmergentEngine.DangerStampRing ring = GetRing(sideIdx);
            float bestEffSq = float.MaxValue;
            bool found = false;

            for (int i = 0; i < EmergentEngine.DangerStampRing.Capacity; i++)
            {
                EmergentEngine.DangerStamp s = ring.GetSlotCopy(i);
                if (!s.Active || s.IsEnemyRelief || s.Severity < 0.25f)
                    continue;

                float age = now - s.Time;
                if (age < 0f || age > s.DecaySec)
                    continue;

                Vector3 toPos = s.Pos - myPos;
                toPos.y = 0f;
                float posDistSq = toPos.sqrMagnitude;
                if (posDistSq > 165f * 165f)
                    continue;

                bool canPerceive = posDistSq <= 45f * 45f ||
                                   (squadId != 0L && s.OriginSquadId == squadId) ||
                                   (isConnectedToRadioNet && s.ReportedToNet);
                if (!canPerceive)
                    continue;

                Vector3 targetPos = (s.SourcePos.sqrMagnitude > 0.01f && (s.SourcePos - myPos).sqrMagnitude > 4.0f)
                    ? s.SourcePos
                    : s.Pos;
                Vector3 vec = targetPos - myPos;
                vec.y = 0f;
                float dSq = vec.sqrMagnitude;
                if (dSq < 0.25f)
                    continue;

                float effSq = dSq * (1.0f + Mathf.Clamp01(age / Mathf.Max(1f, s.DecaySec)) * 0.50f);
                if (effSq < bestEffSq)
                {
                    bestEffSq = effSq;
                    toConflict = vec;
                    distSq = dSq;
                    found = true;
                }
            }

            return found;
        }

        internal static int CopyTopActiveDangerZones(int sideIdx, float now, Vector3[] outPos, float[] outRad, int maxCount)
        {
            if (outPos == null || outRad == null || maxCount <= 0)
                return 0;

            int limit = Math.Min(maxCount, Math.Min(outPos.Length, outRad.Length));
            EmergentEngine.DangerStampRing ring = GetRing(sideIdx);
            int count = 0;

            for (int pass = 0; pass < 2 && count < limit; pass++)
            {
                float minSev = pass == 0 ? 0.65f : 0.42f;
                float maxSev = pass == 0 ? 999f : 0.65f;
                for (int i = 0; i < EmergentEngine.DangerStampRing.Capacity && count < limit; i++)
                {
                    EmergentEngine.DangerStamp s = ring.GetSlotCopy(i);
                    if (!s.Active || s.IsEnemyRelief || !s.ReportedToNet)
                        continue;
                    if (s.Severity < minSev || s.Severity >= maxSev)
                        continue;

                    float age = now - s.Time;
                    if (age < 0f || age > s.DecaySec)
                        continue;

                    float rad = Mathf.Clamp(s.Radius, 14f, 42f);
                    bool merged = false;
                    for (int k = 0; k < count; k++)
                    {
                        float dx = outPos[k].x - s.Pos.x;
                        float dz = outPos[k].z - s.Pos.z;
                        if (dx * dx + dz * dz <= 32f * 32f)
                        {
                            outPos[k] = new Vector3((outPos[k].x + s.Pos.x) * 0.5f, 0f, (outPos[k].z + s.Pos.z) * 0.5f);
                            if (rad > outRad[k])
                                outRad[k] = rad;
                            merged = true;
                            break;
                        }
                    }

                    if (!merged)
                    {
                        outPos[count] = new Vector3(s.Pos.x, 0f, s.Pos.z);
                        outRad[count] = rad;
                        count++;
                    }
                }
            }

            return count;
        }

        internal static int CopyKnownEnemyThreatPositions(int sideIdx, float now, Vector3[] outPos, int maxCount)
        {
            if (outPos == null || maxCount <= 0)
                return 0;

            int limit = Math.Min(maxCount, outPos.Length);
            EmergentEngine.DangerStampRing ring = GetRing(sideIdx);
            int count = 0;

            for (int i = 0; i < EmergentEngine.DangerStampRing.Capacity && count < limit; i++)
            {
                EmergentEngine.DangerStamp s = ring.GetSlotCopy(i);
                if (!s.Active || s.IsEnemyRelief || !s.ReportedToNet || s.Severity < 0.30f)
                    continue;

                float age = now - s.Time;
                if (age < 0f || age > s.DecaySec)
                    continue;

                Vector3 pt = (s.SourcePos.x * s.SourcePos.x + s.SourcePos.z * s.SourcePos.z > 1f)
                    ? s.SourcePos
                    : s.Pos;
                if ((pt.x * pt.x + pt.z * pt.z) <= 1f || float.IsNaN(pt.x) || float.IsNaN(pt.z))
                    continue;

                bool dup = false;
                for (int k = 0; k < count; k++)
                {
                    float dx = outPos[k].x - pt.x;
                    float dz = outPos[k].z - pt.z;
                    if (dx * dx + dz * dz <= 28f * 28f)
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup)
                    outPos[count++] = new Vector3(pt.x, 0f, pt.z);
            }

            return count;
        }

        private static long PtrToKey(IntPtr p) => p.ToInt64();

        public static bool GetSquadDirectiveForSpectator(
            Squad sq,
            out EmergentEngine.Tier2SquadDirective dir,
            out EmergentEngine.Tier2BalkReason balkReason,
            out float desperation)
        {
            if (sq != null && sq.Pointer != IntPtr.Zero && _squadHeartbeats.TryGetValue(sq.Pointer, out SquadHeartbeatState hb))
            {
                dir = hb.Directive;
                balkReason = hb.BalkReason;
                desperation = hb.SectorDesperationBias;
                return true;
            }
            dir = EmergentEngine.Tier2SquadDirective.AdvanceBound;
            balkReason = EmergentEngine.Tier2BalkReason.None;
            desperation = 0f;
            return false;
        }

        // =====================================================================
        // Event Feeders -> Asymmetric Projected Harm (H_proj) Danger Stamps
        // =====================================================================
        public static void NotifySoldierKilled(Soldier victim, Vector3 shooterPos, bool hasShooter)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
                return;
            if (victim == null || victim.Pointer == IntPtr.Zero || victim.transform == null)
                return;

            AiCore.SoldierFastHandles vh = AiCore.GetOrCreateSoldierHandles(victim);
            Vector3 vPos = victim.transform.position;
            float now = Time.time;

            if (vh != null)
            {
                if (vh.Emergent.DeathDangerStamped)
                    return;
                vh.Emergent.DeathDangerStamped = true;

                if (BotActionTrace.IsEnabled && !AiCore.IsAnyHumanPlayerSoldier(victim))
                {
                    float holdSec = (vh.Emergent.HasDecision && vh.Emergent.ActionStartedAt > 0f && now >= vh.Emergent.ActionStartedAt)
                        ? (now - vh.Emergent.ActionStartedAt)
                        : -1f;
                    float moved5s = -1f;
                    if (vh.Emergent.RecentAnchorTime > 0f)
                    {
                        float anchorAge = now - vh.Emergent.RecentAnchorTime;
                        moved5s = anchorAge >= 2.0f
                            ? Vector3.Distance(vPos, vh.Emergent.RecentAnchorPos)
                            : (vh.Emergent.LastMoved5s >= 0f ? vh.Emergent.LastMoved5s : Vector3.Distance(vPos, vh.Emergent.RecentAnchorPos));
                    }

                    byte kKind = 0;
                    byte kCause = (byte)Logic.BotDeathCauseKind.Other;
                    float kDist = -1f;
                    if (vh.Emergent.LastHitKind != 0 && vh.Emergent.LastHitTime > 0f && (now - vh.Emergent.LastHitTime) <= 2.5f)
                    {
                        kKind = vh.Emergent.LastHitKind;
                        kDist = vh.Emergent.LastHitDist;
                        kCause = vh.Emergent.LastHitCause != 0
                            ? vh.Emergent.LastHitCause
                            : (kKind == 4 ? (byte)Logic.BotDeathCauseKind.Bleedout
                                : (kKind == 3 ? (byte)Logic.BotDeathCauseKind.Grenade
                                : (kKind == 2 ? (byte)Logic.BotDeathCauseKind.TankCoax
                                : (byte)Logic.BotDeathCauseKind.SmallArms)));
                    }
                    else if (victim.isBleeding && !hasShooter)
                    {
                        kKind = 4;
                        kCause = (byte)Logic.BotDeathCauseKind.Bleedout;
                    }
                    else if (hasShooter)
                    {
                        kKind = 1;
                        kDist = Vector3.Distance(vPos, shooterPos);
                        kCause = (byte)Logic.BotDeathCauseKind.SmallArms;
                    }
                    else if (victim.isBleeding)
                    {
                        kKind = 4;
                        kCause = (byte)Logic.BotDeathCauseKind.Bleedout;
                    }

                    bool mounted = victim.IsOnVehicle();
                    float postDismountSec = (vh.Combat.LastVehicleDismountTime > 0f &&
                                             now >= vh.Combat.LastVehicleDismountTime &&
                                             (now - vh.Combat.LastVehicleDismountTime) <= 30.0f)
                        ? (now - vh.Combat.LastVehicleDismountTime)
                        : -1f;
                    AiCore.GetCachedInventoryFlags(vh, now, victim.GetHeldGun(), out bool hasBandage, out bool hasSmoke, out _, out _);
                    Squad kSq = AiCore.GetCachedSquad(vh, now);
                    SquadTask kTask = (kSq != null && kSq.Pointer != IntPtr.Zero) ? kSq.currentTask : null;
                    float objDist = (kTask != null && kTask.Pointer != IntPtr.Zero)
                        ? Vector3.Distance(vPos, kTask.GetTaskDestination())
                        : -1f;

                    BotActionTrace.RecordBotKilled(
                        victim,
                        vh,
                        VeteranAndTacticsPatches.GetPersonality(victim),
                        kKind,
                        kDist,
                        holdSec,
                        moved5s,
                        vh.Emergent.LastInputFlags,
                        now,
                        kCause,
                        mounted,
                        postDismountSec,
                        hasBandage,
                        hasSmoke,
                        objDist);
                }
            }

            string victimFac = AiCore.GetCachedFaction(victim);
            if (string.IsNullOrEmpty(victimFac))
                return;

            Squad vSq = victim.joinedSquad;
            VeteranAndTacticsPatches.NotifySquadLeaderLost(victim, now);
            long sqKey = (vSq != null && vSq.Pointer != IntPtr.Zero) ? PtrToKey(vSq.Pointer) : 0L;
            bool reported = vSq != null && VeteranAndTacticsPatches.EmergentHasRadioLink(vSq);

            int victimSide = ResolveSideIndex(victimFac);
            GetRing(victimSide).StampFriendlyHarm(
                vPos,
                hasShooter ? shooterPos : vPos,
                sqKey,
                reported,
                EmergentEngine.DangerWeaponClass.SmallArms,
                severity: 0.78f,
                radius: 12.0f,
                decaySec: 20.0f,
                now);
            GetKillzones(victimSide).RecordCasualty(
                vPos.x, vPos.y, vPos.z,
                hasShooter ? shooterPos.x : 0f,
                hasShooter ? shooterPos.y : 0f,
                hasShooter ? shooterPos.z : 0f,
                hasShooter,
                reported,
                now);
            _dangerStampsEmittedCount++;

            // Asymmetric Enemy Relief: opposite side detects reduced threat around victimPos
            int enemySide = 1 - victimSide;
            GetRing(enemySide).StampEnemyHarmRelief(
                vPos,
                reporterSquadId: 0L,
                reportedToNet: true,
                severity: 0.55f,
                now);
            _enemyReliefStampsCount++;
        }

        public static void NotifyFriendlyHit(Soldier victim, Vector3 shooterPos, bool hasShooter, bool isFatalOrDown)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
                return;
            if (victim == null || victim.Pointer == IntPtr.Zero || victim.transform == null)
                return;

            if (isFatalOrDown)
            {
                NotifySoldierKilled(victim, shooterPos, hasShooter);
                return;
            }

            string victimFac = AiCore.GetCachedFaction(victim);
            if (string.IsNullOrEmpty(victimFac))
                return;

            float now = Time.time;
            Squad vSq = victim.joinedSquad;
            long sqKey = (vSq != null && vSq.Pointer != IntPtr.Zero) ? PtrToKey(vSq.Pointer) : 0L;
            bool reported = vSq != null && VeteranAndTacticsPatches.EmergentHasRadioLink(vSq);
            int side = ResolveSideIndex(victimFac);
            GetRing(side).StampFriendlyHarm(
                victim.transform.position,
                hasShooter ? shooterPos : victim.transform.position,
                sqKey,
                reported,
                EmergentEngine.DangerWeaponClass.SmallArms,
                severity: 0.42f,
                radius: 10.5f,
                decaySec: 14.0f,
                now);
            _dangerStampsEmittedCount++;
        }

        public static void NotifyIncomingSuppression(Soldier victim, Vector3 shooterPos, bool hasShooter, float suppressionVal)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
                return;
            if (victim == null || victim.Pointer == IntPtr.Zero || victim.transform == null || suppressionVal < 12f)
                return;

            string fac = AiCore.GetCachedFaction(victim);
            if (string.IsNullOrEmpty(fac))
                return;

            Squad sq = victim.joinedSquad;
            long sqKey = (sq != null && sq.Pointer != IntPtr.Zero) ? PtrToKey(sq.Pointer) : 0L;
            bool reported = sq != null && VeteranAndTacticsPatches.EmergentHasRadioLink(sq);
            int side = ResolveSideIndex(fac);
            float sev = Mathf.Clamp01(suppressionVal / 60.0f);
            GetRing(side).StampIncomingFireLane(
                victim.transform.position,
                hasShooter ? shooterPos : victim.transform.position,
                sqKey,
                reported,
                EmergentEngine.DangerWeaponClass.SmallArms,
                sev,
                Time.time);
            _dangerStampsEmittedCount++;
        }

        public static void NotifyExplosion(Vector3 pos, float radius, string sourceFaction, bool isHeavyOrAt)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
                return;

            float now = Time.time;
            float effRad = Mathf.Clamp(radius * 2.2f, 8.0f, 34.0f);
            float sev = isHeavyOrAt ? 0.88f : 0.65f;

            // Stamp radial hazard onto opposite side (or both sides if neutral/unknown source)
            if (string.IsNullOrEmpty(sourceFaction))
            {
                _side0Stamps.StampExplosionHazard(pos, 0L, true, isHeavyOrAt, effRad, sev, now);
                _side1Stamps.StampExplosionHazard(pos, 0L, true, isHeavyOrAt, effRad, sev, now);
                _dangerStampsEmittedCount += 2;
            }
            else
            {
                int srcSide = ResolveSideIndex(sourceFaction);
                int targetSide = 1 - srcSide;
                GetRing(targetSide).StampExplosionHazard(pos, 0L, true, isHeavyOrAt, effRad, sev, now);
                _dangerStampsEmittedCount++;
            }
        }

        // =====================================================================
        // Tier 1 Infantry Tick (Two-Speed Reflex + Continuous Utility + 2-3 Ply Prereqs)
        // =====================================================================
        public static void ExecuteEmergentSoldierTick(
            SoldierAI ai,
            Soldier soldier,
            VeteranAndTacticsPatches.SoldierPersonality personality,
            float vet01,
            float suppression,
            float dist,
            bool isGunner,
            bool isOnBridge,
            bool inPointBlankMelee,
            bool isEvadingArmor,
            bool isStaffingEmplacement)
        {
            if (!AiCore.IsUnityAlive(ai) ||
                !AiCore.IsUnityAlive(soldier) ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.HasSurrended())
            {
                return;
            }

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            if (h == null || !AiCore.IsUnityAlive(h.Tr) || !AiCore.IsLocallyOwnedBot(h))
                return;

            float now = AiCore.FastTime;
            if (AiCore.IsCarryingBodyFast(soldier))
            {
                VeteranAndTacticsPatches.EmergentHandleCarryTick(ai, soldier, h.Ptr, now);
                return;
            }

            if (soldier.isInBodyAnimation || now < h.Goap.ActiveSyringeHealUntil)
                return;

            if (isStaffingEmplacement)
                return;

            if (AiCore.ShouldBotYieldCoverForVehicleRepairOrReboard(h, soldier, now) ||
                SoldierOrderArbiter.IsBlockedByHigherPriority(in h.OrderLease, SoldierOrderPriority.EmergentTactical, now) ||
                (soldier.HasDestinationAssigned && soldier.targetDestination != null && soldier.targetDestination.TryCast<VehicleRepairTask>() != null))
            {
                return;
            }

            Squad sq = AiCore.GetCachedSquad(h, now);
            bool hasSq = !ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero;
            IntPtr mySqPtr = hasSq ? sq.Pointer : IntPtr.Zero;

            bool canMoveAutonomously = AiCore.CanBotMoveAutonomously(h);
            if (!canMoveAutonomously && !AiCore.CanBotChangePoseAutonomously(h))
                return;

            h.Tr.GetPositionAndRotation(out Vector3 myPos, out Quaternion myRot);
            Vector3 myFwd = AiCore.QuaternionForward(in myRot);
            string fac = AiCore.GetCachedFaction(h, now);
            int sideIdx = ResolveSideIndex(fac);
            EmergentEngine.DangerStampRing ring = GetRing(sideIdx);
            EmergentEngine.IntentBoard intents = GetIntents(sideIdx);

            // Keep unstick recovery working identically on this branch
            VeteranAndTacticsPatches.SquadBlackboard board = VeteranAndTacticsPatches.GetOrUpdateSquadBlackboard(sq, soldier);
            if (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now >= h.MoveOverride.ExpireTime)
                AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.VehicleEvade);

            bool canUnstickMove = canMoveAutonomously && !AiCore.IsOnVehicleFast(soldier) && !AiCore.IsAnyHumanPlayerSoldier(h);
            if (canUnstickMove &&
                !inPointBlankMelee &&
                VeteranAndTacticsPatches.EmergentTryUnstick(ai, soldier, h.Ptr, ref board, myPos, suppression, isOnBridge, dist, now))
            {
                if (mySqPtr != IntPtr.Zero)
                    VeteranAndTacticsPatches._squadBlackboards[mySqPtr] = board;
                return;
            }

            if (ModCompat.IsEnabled(VisionConfig.EnableFriendlyVehicleRightOfWay, CompatYieldFlags.FriendlyVehicleRightOfWay) &&
                !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                AiCore.TryGetBlockingFriendlyVehicleDangerCorridor(myPos, fac, 0f, out AiCore.VehicleDangerCorridor vehCorr, out float vehFwd, out float vehLat, out _) &&
                !VeteranAndTacticsPatches.IsBotActivelyBoardingOrRepairingVehicle(soldier, vehCorr.Ref))
            {
                if (VeteranAndTacticsPatches.TryEvadeFriendlyVehicleCorridor(
                        soldier,
                        ai,
                        h,
                        vehCorr.Ref,
                        vehCorr.HullCenter,
                        vehCorr.TravelDirFlat,
                        vehCorr.RightFlat,
                        vehCorr.HalfWidth,
                        now,
                        ignoreHullCollision: vehFwd <= vehCorr.HalfLength + 3.5f && AiCore.Abs(vehLat) <= vehCorr.HalfWidth + 0.9f))
                {
                    if (mySqPtr != IntPtr.Zero)
                        VeteranAndTacticsPatches._squadBlackboards[mySqPtr] = board;
                    return;
                }
            }

            if (VisionConfig.EnableSpecialMunitionsAndSappers.Value &&
                canMoveAutonomously &&
                !inPointBlankMelee &&
                !soldier.isBleeding &&
                !isEvadingArmor &&
                !VeteranAndTacticsPatches.IsSoldierBailedOutVehicleCrew(soldier, sq) &&
                VeteranAndTacticsPatches.EmergentTrySpecialMunitions(ai, soldier, h.Ptr, sq, ref board, myPos, suppression, dist, isOnBridge, now))
            {
                if (mySqPtr != IntPtr.Zero)
                    VeteranAndTacticsPatches._squadBlackboards[mySqPtr] = board;
                return;
            }

            var ctx = new EmergentSoldierTickContext
            {
                Ai = ai,
                Soldier = soldier,
                Personality = personality,
                Vet01 = vet01,
                Suppression = suppression,
                Dist = dist,
                IsGunner = isGunner,
                IsOnBridge = isOnBridge,
                InPointBlankMelee = inPointBlankMelee,
                IsEvadingArmor = isEvadingArmor,
                H = h,
                Now = now,
                Sq = sq,
                HasSq = hasSq,
                MySqPtr = mySqPtr,
                MyPos = myPos,
                MyFwd = myFwd,
                Fac = fac,
                SideIdx = sideIdx,
                Ring = ring,
                Intents = intents,
                Board = board
            };

            UpdateSoldierWeightsAndHarm(ref ctx);
            if (GatherSoldierInteractablesAndCrewFallback(ref ctx))
                return;

            EvaluateSoldierObjectiveAndGrenadeState(ref ctx);
            EvaluateSoldierCoverAndOverextensionState(ref ctx);

            EmergentEngine.EmergentInput inp = BuildEmergentSoldierInput(ref ctx);

            // Layer 1: Fast Survival Reflex (every tick — bypasses commitment hysteresis!)
            DispatchEmergentSoldierAction(ref ctx, in inp);
        }

        private struct EmergentSoldierTickContext
        {
            public SoldierAI Ai;
            public Soldier Soldier;
            public VeteranAndTacticsPatches.SoldierPersonality Personality;
            public float Vet01;
            public float Suppression;
            public float Dist;
            public bool IsGunner;
            public bool IsOnBridge;
            public bool InPointBlankMelee;
            public bool IsEvadingArmor;
            public AiCore.SoldierFastHandles H;
            public float Now;
            public Squad Sq;
            public bool HasSq;
            public IntPtr MySqPtr;
            public Vector3 MyPos;
            public Vector3 MyFwd;
            public string Fac;
            public int SideIdx;
            public EmergentEngine.DangerStampRing Ring;
            public EmergentEngine.IntentBoard Intents;
            public VeteranAndTacticsPatches.SquadBlackboard Board;

            public float Desp;
            public VeteranAndTacticsPatches.FactionCommandProfile FacProfile;
            public bool SqLeaderAlive;
            public Vector3 SqLeaderPos;
            public bool IsSlSelf;
            public float BleedDurSec;
            public AiCore.SoldierFastHandles VisSolH;
            public AiCore.VehicleFastHandles VisVehH;
            public bool HasVisible;
            public Spottable VisTarget;
            public bool CanFireAtVis;
            public bool HasBandage;
            public bool HasSmoke;
            public bool HasFrag;
            public bool HasUsableArms;
            public bool HasAtCap;
            public bool FireLineBlocked;
            public bool ActiveAtArmorEngagement;
            public float CanHarm;
            public bool VisTargetIsHeavyArmor;
            public float RawHarmNow;
            public long SqId;
            public float ProjHarm;
            public int ActiveStamps;
            public float EnemyRelief;
            public bool DoorwayCas;

            public bool HasLiveGrenade;
            public Vector3 WallThreatDir;
            public Vector3 WallRearPoint;
            public bool ExposedWall;
            public bool IsMedic;
            public bool HasInjuredAlly;
            public bool InjuredInOpen;
            public bool InjuredSameSq;
            public bool HasDownedDrag;
            public bool DownedSameSq;
            public bool IsMedicCoverDrag;
            public long InjuredTargetKey;
            public Vector3 InjuredTargetPos;
            public Soldier InjuredTargetSoldier;
            public float InjuredTargetHarm;
            public Soldier DragTargetSoldier;
            public bool HasPrisoner;
            public bool PrisonerSameSq;
            public Soldier PrisonerTarget;
            public bool HasAmmoCrateOrCarrier;
            public bool IsAmmoCarrier;
            public bool AllyNeedsAmmoNearby;
            public bool FoundUrgentPrimaryUpgrade;
            public bool FoundAtWeaponScavenge;
            public bool IsBailedCrew;
            public bool ArmorThreatPresent;
            public bool VisIsVehFlag;
            public EmergentEngine.Tier2SquadDirective SqDir;
            public bool HasActiveHumanLeader;
            public bool EffHasObjTask;
            public Vector3 EffObjPos;
            public float EffObjDist;
            public bool EffInsideObjZone;
            public bool EffCapTickingAgainst;
            public bool EffIsHomeGroundDef;
            public bool EffIsStagingWaypoint;
            public bool EffHoldingWaypointRally;
            public bool EffStagingCombatStall;
            public float EffObjUrgency;
            public bool EffAllowFlank;
            public float FragDist;
            public bool CapTickingAgainst;
            public int ClusteredEnemies;
            public bool HasMedAid;
            public bool HasRepAid;
            public bool SameSqMedAid;
            public bool SameSqRepAid;
            public float CohesionBonus;
            public bool CloseAcousticReflex;
            public bool SmokeActiveNow;
            public bool CanThrowSmokeNow;
            public bool CanThrowFragNow;
            public bool RadioLinkDrifting;
            public bool BlindSmokeAhead;
            public bool IsVantageOrOverwatchSpot;
            public bool PostKillOrContactHold;
            public bool CoverSettledHold;
            public int OtherFriendlies25m;
            public int Enemies42m;
            public bool OverextendedAheadOfSquad;
            public bool OutnumberedWithoutSupport;
            public bool AnchoredOverlookingBeach;
            public bool AnchoredInFortifiedPosition;
            public bool DefenderCapSweepAuthorized;
            public bool StreetHazardActive;
            public bool HasStreetHazardOrRecentGunfire;
            public bool IsCautiousCoverDiscipline;
            public Vector3 ShelterDir;
            public float UnderFireDist;
            public bool UnderFireCloseAmbush;
            public bool IsOnCoverNow;
            public float NearestCoverDist;
            public bool HasImmediateSidestepCover;
        }

        private static void UpdateSoldierWeightsAndHarm(ref EmergentSoldierTickContext ctx)
        {
            SoldierAI ai = ctx.Ai;
            Soldier soldier = ctx.Soldier;
            AiCore.SoldierFastHandles h = ctx.H;
            float now = ctx.Now;
            Squad sq = ctx.Sq;
            IntPtr mySqPtr = ctx.MySqPtr;
            Vector3 myPos = ctx.MyPos;
            string fac = ctx.Fac;

            // Compute/Cache Weights once per soldier unless promotion, SectorDesperationBias, or SL morale shifts
            int vetTier = VeteranAndTacticsPatches.GetVeteranTier(soldier);
            float desp = (mySqPtr != IntPtr.Zero && _squadHeartbeats.TryGetValue(mySqPtr, out SquadHeartbeatState hb))
                ? hb.SectorDesperationBias
                : 0f;
            var facProfile = VeteranAndTacticsPatches.GetFactionCommandProfile(fac);
            if (VeteranAndTacticsPatches.IsTrueCoordinatedGyokusaiOrBanzaiCondition(in facProfile, sq, in ctx.Board))
                desp = AiCore.Max(desp, 0.48f);

            Soldier sqLeader = ctx.HasSq ? sq.Leader : null;
            AiCore.SoldierFastHandles sqLeaderH = AiCore.IsUnityAlive(sqLeader)
                ? AiCore.GetOrCreateSoldierHandles(sqLeader)
                : null;
            bool sqLeaderAlive = sqLeaderH != null && AiCore.IsAliveFast(sqLeaderH) && AiCore.IsUnityAlive(sqLeaderH.Tr);
            Vector3 sqLeaderPos = sqLeaderAlive ? AiCore.FastGetPosition(sqLeaderH.Tr) : AiCore.VecZero;

            float leaderMoraleDelta = 0f;
            bool isSlSelf = soldier.IsSquadLeader();
            if (!isSlSelf &&
                ctx.Board.LeaderBraveryAura != 0f &&
                sqLeaderAlive)
            {
                float ldrDist = AiCore.VecDist(in myPos, in sqLeaderPos);
                float farFactor = ctx.Board.IsConnectedToRadioNet ? 0.35f : 0f;
                float proxScale = ldrDist <= 18.0f
                    ? 1.0f
                    : (ldrDist >= 32.0f ? farFactor : AiCore.Lerp(1.0f, farFactor, (ldrDist - 18.0f) / 14.0f));
                leaderMoraleDelta += ctx.Board.LeaderBraveryAura * proxScale;
            }
            if (now < ctx.Board.LeaderShockUntil && ctx.Board.LeaderShockPeak > 0.001f)
            {
                float shockFrac = AiCore.Clamp01((ctx.Board.LeaderShockUntil - now) / 20.0f);
                float vetResist = AiCore.Lerp(1.0f, 0.55f, ctx.Vet01);
                float selfMult = isSlSelf ? (VeteranAndTacticsPatches.HasSoldierRisenToOccasion(soldier) ? 0f : 0.50f) : 1.0f;
                leaderMoraleDelta -= ctx.Board.LeaderShockPeak * shockFrac * vetResist * selfMult;
            }
            leaderMoraleDelta = AiCore.Clamp(leaderMoraleDelta, -0.18f, 0.16f);

            float indScale = VisionConfig.AiIndividualismScale != null ? AiCore.Clamp01(VisionConfig.AiIndividualismScale.Value) : 1.0f;
            if (!h.Emergent.WeightsInitialized ||
                h.Emergent.CachedVetTier != vetTier ||
                AiCore.Abs(h.Emergent.CachedDesperation - desp) > 0.04f ||
                AiCore.Abs(h.Emergent.CachedLeaderMorale - leaderMoraleDelta) > 0.025f ||
                AiCore.Abs(h.Emergent.CachedIndividualismScale - indScale) > 0.01f)
            {
                uint eHash = (uint)AiCore.GetDeterministicHash(h.Ptr, 73);
                h.Emergent.Weights = EmergentEngine.ComputeWeights(in facProfile, ctx.Personality, ctx.Vet01, eHash, desp, isSlSelf, soldier.IsRadioman(), leaderMoraleDelta, indScale);
                h.Emergent.WeightsInitialized = true;
                h.Emergent.CachedVetTier = vetTier;
                h.Emergent.CachedDesperation = desp;
                h.Emergent.CachedLeaderMorale = leaderMoraleDelta;
                h.Emergent.CachedIndividualismScale = indScale;
            }

            if (BotActionTrace.IsEnabled &&
                (!h.Emergent.ProfileTraced ||
                 h.Emergent.LastProfileTraceVet != vetTier ||
                 AiCore.Abs(h.Emergent.LastProfileTraceDesp - desp) > 0.08f))
            {
                h.Emergent.ProfileTraced = true;
                h.Emergent.LastProfileTraceVet = vetTier;
                h.Emergent.LastProfileTraceDesp = desp;
                BotActionTrace.RecordBotProfile(soldier, h, ctx.Personality, vetTier, in h.Emergent.Weights, desp, now);
            }

            if (h.Emergent.RecentAnchorTime <= 0f || now < h.Emergent.RecentAnchorTime)
            {
                h.Emergent.RecentAnchorPos = myPos;
                h.Emergent.RecentAnchorTime = now;
                h.Emergent.LastMoved5s = -1f;
            }
            else if (now - h.Emergent.RecentAnchorTime >= 4.0f)
            {
                h.Emergent.LastMoved5s = AiCore.VecDist(in myPos, in h.Emergent.RecentAnchorPos);
                h.Emergent.RecentAnchorPos = myPos;
                h.Emergent.RecentAnchorTime = now;
            }

            // Build EmergentInput purely from cached handles & world snapshots (0 extra raycasts!)
            float dt = h.Emergent.LastSampleTime > 0f ? AiCore.Max(0.01f, now - h.Emergent.LastSampleTime) : 0.25f;
            h.Emergent.LastSampleTime = now;
            if (soldier.isBleeding)
            {
                if (h.Combat.BleedingSince <= 0f || now < h.Combat.BleedingSince)
                    h.Combat.BleedingSince = now;
            }
            else
            {
                h.Combat.BleedingSince = 0f;
            }
            float bleedDurSec = soldier.isBleeding && h.Combat.BleedingSince > 0f
                ? AiCore.Max(0f, now - h.Combat.BleedingSince)
                : 0f;

            IntPtr visPtr = AiCore.GetRawVisibleTargetPtr(ai);
            AiCore.SoldierFastHandles visSolH = null;
            AiCore.VehicleFastHandles visVehH = null;
            bool hasVisible = visPtr != IntPtr.Zero &&
                              AiCore.TryResolveSpottableByPtr(visPtr, out visSolH, out visVehH, out _);
            Spottable visTarget = hasVisible ? AiCore.GetCachedSpottableByPtr(visPtr) : null;
            if (ReferenceEquals(visTarget, null) || visTarget.Pointer == IntPtr.Zero)
                hasVisible = false;
            bool canFireAtVis = ai.HasEnemyAndCanFireAtHim;
            GenericGun heldGun = soldier.GetHeldGun();
            bool gunEmpty = AiCore.IsHeldGunEmptyOrReloading(soldier, heldGun);
            AiCore.GetCachedInventoryFlags(h, now, heldGun, out bool hasBandage, out bool hasSmoke, out bool hasFrag, out bool hasUsableArms);
            bool hasAtCap = VeteranAndTacticsPatches.HasUsableAntiTankCapability(soldier);
            bool recentCloseEnemyArmor = !hasAtCap &&
                                         now < h.Combat.LastSeenEnemyArmorUntil &&
                                         h.Combat.LastSeenEnemyArmorPtr != IntPtr.Zero &&
                                         AiCore.VecDistSq(in myPos, in h.Combat.LastSeenEnemyArmorPos) <= 58.0f * 58.0f;
            ctx.IsEvadingArmor = ctx.IsEvadingArmor || recentCloseEnemyArmor;

            // Platform-relative CanHarm: rifleman targeting heavy tank gets CanHarm = 0!
            float canHarm = 0f;
            bool visTargetIsHeavyArmor = false;
            if (hasVisible)
            {
                bool visIsVeh = visVehH != null ? visVehH.IsWheeledOrTank : (visSolH == null && visTarget.IsWheeledVehicleOrTank());
                if (visIsVeh)
                {
                    Vehicle tv = visVehH != null ? visVehH.Ref : visTarget.TryCast<Vehicle>();
                    float mm = AiCore.IsUnityAlive(tv) ? VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(tv) : 0f;
                    visTargetIsHeavyArmor = mm >= 20f;
                    if (hasAtCap)
                        canHarm = 0.85f * ComputeAtWeaponArmorWeight(soldier, heldGun, mm, ctx.Dist);
                    else if (visTargetIsHeavyArmor)
                        canHarm = 0.0f;
                    else
                        canHarm = 0.35f * ComputeWeaponEffectiveRangeWeight(soldier, h, heldGun, ctx.IsGunner, ctx.Personality, ctx.Dist, now);
                }
                else
                {
                    float baseCanHarm = gunEmpty && !ctx.InPointBlankMelee ? 0.10f : (canFireAtVis ? 0.90f : 0.45f);
                    canHarm = (gunEmpty && !ctx.InPointBlankMelee)
                        ? 0.10f
                        : (baseCanHarm * ComputeWeaponEffectiveRangeWeight(soldier, h, heldGun, ctx.IsGunner, ctx.Personality, ctx.Dist, now));
                }
            }
            else if (ctx.Board.HasActiveThreat)
            {
                if (ctx.Board.ThreatIsArmor && !hasAtCap)
                {
                    canHarm = 0.0f;
                }
                else
                {
                    float threatDist = AiCore.VecDist(in myPos, in ctx.Board.ThreatPosition);
                    canHarm = 0.55f * ComputeWeaponEffectiveRangeWeight(soldier, h, heldGun, ctx.IsGunner, ctx.Personality, threatDist, now);
                }
            }

            float rawHarmNow = AiCore.Clamp01(ctx.Suppression / 68.0f);
            bool fireLineBlocked = (now < h.Stance.WallBlockedUntil && h.Stance.WallBlockedSince > 0f && (now - h.Stance.WallBlockedSince) >= 1.4f) ||
                                   (now < h.Combat.FFBlockedUntil && h.Combat.FFBlockedSince > 0f && (now - h.Combat.FFBlockedSince) >= 1.8f);
            if (fireLineBlocked && !ctx.InPointBlankMelee)
                canHarm = AiCore.Min(canHarm, 0.04f);

            bool activeAtArmorEngagement = false;
            if (hasAtCap)
            {
                bool hasRangedAt = false;
                for (int slot = 0; slot <= 2; slot++)
                {
                    GenericGun atG = soldier.GetHeldGun(slot);
                    if (atG != null && atG.IsAtWeapon() && (atG.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(atG)))
                    {
                        hasRangedAt = true;
                        break;
                    }
                }
                if (hasRangedAt)
                {
                    bool visArmorForAt = false;
                    if (hasVisible)
                    {
                        bool visIsVehAt = visVehH != null ? visVehH.IsWheeledOrTank : (visSolH == null && visTarget.IsWheeledVehicleOrTank());
                        if (visIsVehAt)
                        {
                            Vehicle tvAt = visVehH != null ? visVehH.Ref : visTarget.TryCast<Vehicle>();
                            visArmorForAt = AiCore.IsUnityAlive(tvAt) && VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(tvAt) >= 6.0f;
                        }
                    }
                    bool activeAtCommit = now < h.Combat.AtCommitUntil && h.Combat.AtCommitTargetPtr != IntPtr.Zero;
                    bool closeInfUnder18 = (hasVisible && visVehH == null && !visArmorForAt && ctx.Dist <= 18.0f) ||
                                           (now < h.Vision.UnderFireUntil &&
                                            h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                            AiCore.TryGetSoldierHandles(h.Vision.UnderFireAttackerPtr, out AiCore.SoldierFastHandles ufInfH) &&
                                            ufInfH != null &&
                                            AiCore.IsUnityAlive(ufInfH.Tr) &&
                                            AiCore.VecDistSq(in myPos, ufInfH.Tr.position) <= 18.0f * 18.0f);
                    activeAtArmorEngagement = VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(
                        hasRangedAt,
                        visArmorForAt,
                        ctx.Dist,
                        activeAtCommit,
                        ctx.Suppression,
                        ctx.InPointBlankMelee,
                        soldier.isBleeding,
                        closeInfUnder18);
                }
            }

            if (hasVisible && canHarm <= 0.05f && visTargetIsHeavyArmor && ctx.Dist <= 45f) rawHarmNow = AiCore.Max(rawHarmNow, 0.65f);
            if (ctx.IsEvadingArmor && !hasAtCap)
            {
                rawHarmNow = AiCore.Max(rawHarmNow, (visTargetIsHeavyArmor || !hasVisible) ? 0.65f : 0.42f);
                if (visTargetIsHeavyArmor)
                    canHarm = AiCore.Min(canHarm, 0.10f);
            }
            h.Emergent.SmoothedHarmNow = EmergentEngine.SmoothHarmEnvelope(h.Emergent.SmoothedHarmNow, rawHarmNow, dt);

            long sqId = mySqPtr != IntPtr.Zero ? PtrToKey(mySqPtr) : 0L;
            float projHarm = ctx.Ring.EvaluateSpotProjectedHarm(
                myPos, myPos, sqId,
                ctx.Board.IsConnectedToRadioNet,
                isHeavyArmor: false,
                isLightArmor: false,
                EmergentEngine.EmergentTier.Individual,
                now,
                out int activeStamps,
                out float enemyRelief,
                out bool doorwayCas);

            if (ai.IsMoving())
            {
                Vector3 moveFwd = ctx.MyFwd;
                moveFwd.y = 0f;
                float moveFwdSq = AiCore.VecSqrMag(in moveFwd);
                if (moveFwdSq > 0.01f)
                {
                    Vector3 moveFwdNorm = AiCore.VecScale(in moveFwd, 1f / MathF.Sqrt(moveFwdSq));
                    Vector3 aheadPos = AiCore.VecAddScaled(in myPos, in moveFwdNorm, 5.5f);
                    float aheadHarm = ctx.Ring.EvaluateSpotProjectedHarm(
                        aheadPos, myPos, sqId,
                        ctx.Board.IsConnectedToRadioNet,
                        isHeavyArmor: false,
                        isLightArmor: false,
                        EmergentEngine.EmergentTier.Individual,
                        now,
                        out int aheadStamps,
                        out float aheadRelief,
                        out bool aheadDoorwayCas);
                    if (aheadHarm > projHarm) projHarm = aheadHarm;
                    if (aheadStamps > activeStamps) activeStamps = aheadStamps;
                    if (aheadRelief > enemyRelief) enemyRelief = aheadRelief;
                    if (aheadDoorwayCas) doorwayCas = true;
                }
            }

            ctx.Desp = desp;
            ctx.FacProfile = facProfile;
            ctx.SqLeaderAlive = sqLeaderAlive;
            ctx.SqLeaderPos = sqLeaderPos;
            ctx.IsSlSelf = isSlSelf;
            ctx.BleedDurSec = bleedDurSec;
            ctx.VisSolH = visSolH;
            ctx.VisVehH = visVehH;
            ctx.HasVisible = hasVisible;
            ctx.VisTarget = visTarget;
            ctx.CanFireAtVis = canFireAtVis;
            ctx.HasBandage = hasBandage;
            ctx.HasSmoke = hasSmoke;
            ctx.HasFrag = hasFrag;
            ctx.HasUsableArms = hasUsableArms;
            ctx.HasAtCap = hasAtCap;
            ctx.FireLineBlocked = fireLineBlocked;
            ctx.ActiveAtArmorEngagement = activeAtArmorEngagement;
            ctx.CanHarm = canHarm;
            ctx.VisTargetIsHeavyArmor = visTargetIsHeavyArmor;
            ctx.RawHarmNow = rawHarmNow;
            ctx.SqId = sqId;
            ctx.ProjHarm = projHarm;
            ctx.ActiveStamps = activeStamps;
            ctx.EnemyRelief = enemyRelief;
            ctx.DoorwayCas = doorwayCas;
        }

        private static bool GatherSoldierInteractablesAndCrewFallback(ref EmergentSoldierTickContext ctx)
        {
            SoldierAI ai = ctx.Ai;
            Soldier soldier = ctx.Soldier;
            AiCore.SoldierFastHandles h = ctx.H;
            float now = ctx.Now;
            Squad sq = ctx.Sq;
            IntPtr mySqPtr = ctx.MySqPtr;
            Vector3 myPos = ctx.MyPos;
            string fac = ctx.Fac;
            float suppression = ctx.Suppression;
            float dist = ctx.Dist;
            EmergentEngine.IntentBoard intents = ctx.Intents;

            // Check lightweight world interactables from WorldSnapshots
            bool hasLiveGrenade = VeteranAndTacticsPatches.EmergentHasCloseLiveGrenade(myPos, fac);
            Vector3 wallThreatDir = AiCore.VecZero;
            Vector3 wallRearPoint = AiCore.VecZero;
            bool exposedWall = !ctx.IsOnBridge && VeteranAndTacticsPatches.EmergentIsExposedWall(
                soldier,
                h,
                sq,
                myPos,
                fac,
                ctx.HasVisible ? ctx.VisTarget : null,
                in ctx.Board,
                now,
                out wallThreatDir,
                out wallRearPoint);

            bool isMedic = AiCore.IsMedicSoldierOrPersonality(soldier, ctx.Personality) && AiCore.HasUsableSyringe(soldier);
            bool hasInjuredAlly = false;
            bool injuredInOpen = false;
            bool injuredSameSq = false;
            bool hasDownedDrag = false;
            bool downedSameSq = false;
            bool isMedicCoverDrag = false;
            long injuredTargetKey = 0L;
            Vector3 injuredTargetPos = AiCore.VecZero;
            Soldier injuredTargetSoldier = null;
            float injuredTargetHarm = 0f;
            Soldier dragTargetSoldier = null;
            if (isMedic)
            {
                float bestSameDistSq = float.MaxValue;
                float bestOtherDistSq = float.MaxValue;
                long sameKey = 0L;
                long otherKey = 0L;
                Vector3 samePos = AiCore.VecZero;
                Vector3 otherPos = AiCore.VecZero;
                Soldier sameSol = null;
                Soldier otherSol = null;
                for (int i = 0; i < AiCore.WorldInjuredSoldierCount; i++)
                {
                    ref var inj = ref AiCore.WorldInjuredSoldiers[i];
                    if (inj.Ptr == IntPtr.Zero || inj.Ptr == h.Ptr || inj.Handles == null || !AiCore.AreSameSideFactions(fac, inj.Faction))
                        continue;
                    if (inj.Ref.IsDead || !inj.Ref.IsInjured || inj.Ref.IsCarried() || AiCore.IsOnVehicleFast(inj.Ref) || inj.Ref.HasSurrended())
                        continue;
                    if (h.Goap.MedicUnreachablePatientPtr == inj.Ptr && now < h.Goap.MedicUnreachableUntil)
                        continue;
                    float dSq = AiCore.VecDistSq(in inj.Pos, in myPos);
                    if (dSq > 42f * 42f)
                        continue;
                    long candKey = PtrToKey(inj.Ptr);
                    if (!intents.IsClaimableExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, candKey, PtrToKey(h.Ptr), now))
                        continue;

                    bool isHumanPatient = inj.IsPlayer;
                    bool isVip = inj.IsRadioman || inj.IsSquadLeader;
                    float rankSq = isHumanPatient ? (dSq * 0.25f) : (isVip ? (dSq * 0.40f) : dSq);
                    if (mySqPtr != IntPtr.Zero && inj.SquadPtr == mySqPtr)
                    {
                        if (rankSq < bestSameDistSq) { bestSameDistSq = rankSq; sameKey = candKey; samePos = inj.Pos; sameSol = inj.Ref; }
                    }
                    else if (rankSq < bestOtherDistSq)
                    {
                        bestOtherDistSq = rankSq; otherKey = candKey; otherPos = inj.Pos; otherSol = inj.Ref;
                    }
                }
                if (sameKey != 0L || otherKey != 0L)
                {
                    hasInjuredAlly = true;
                    injuredSameSq = sameKey != 0L;
                    injuredTargetKey = injuredSameSq ? sameKey : otherKey;
                    injuredTargetPos = injuredSameSq ? samePos : otherPos;
                    injuredTargetSoldier = injuredSameSq ? sameSol : otherSol;
                    float pHarm = ctx.Ring.EvaluateSpotProjectedHarm(injuredTargetPos, myPos, ctx.SqId, ctx.Board.IsConnectedToRadioNet, false, false, EmergentEngine.EmergentTier.Individual, now, out _, out _, out _);
                    injuredTargetHarm = pHarm;
                    injuredInOpen = pHarm >= 0.28f;
                }
            }

            bool smokeActiveNow = now < ctx.Board.SmokeActiveUntil;
            bool dragClaimBlocked = now < ctx.Board.DragClaimUntil && ctx.Board.DragRescuerPtr != IntPtr.Zero && ctx.Board.DragRescuerPtr != h.Ptr;
            if (ModCompat.IsEnabled(VisionConfig.EnableBuddyCasualtyDragging, CompatYieldFlags.BuddyCasualtyDragging) && AiCore.IsCarryingBodyFast(soldier))
            {
                hasDownedDrag = true;
                downedSameSq = true;
                isMedicCoverDrag = isMedic;
            }
            else if (isMedic &&
                     hasInjuredAlly &&
                     injuredInOpen &&
                     AiCore.IsUnityAlive(injuredTargetSoldier) &&
                     !dragClaimBlocked &&
                     now >= h.Goap.CasualtyDrag.NextScanTime &&
                     VeteranAndTacticsPatches.IsBuddyDragRescuerEligible(ai, soldier, true, smokeActiveNow, suppression, dist, ctx.RawHarmNow, out float medDragRadius))
            {
                dragTargetSoldier = VeteranAndTacticsPatches.FindBestDragCasualtyCandidate(soldier, sq, myPos, medDragRadius, true, injuredTargetSoldier, out bool medSameSq);
                if (AiCore.IsUnityAlive(dragTargetSoldier))
                {
                    hasDownedDrag = true;
                    downedSameSq = medSameSq;
                    isMedicCoverDrag = true;
                }
            }
            else if (!isMedic &&
                     ctx.Board.HasActiveThreat &&
                     !dragClaimBlocked &&
                     now >= h.Goap.CasualtyDrag.NextScanTime &&
                     VeteranAndTacticsPatches.IsBuddyDragRescuerEligible(ai, soldier, false, smokeActiveNow, suppression, dist, ctx.RawHarmNow, out float buddyDragRadius))
            {
                dragTargetSoldier = VeteranAndTacticsPatches.FindBestDragCasualtyCandidate(soldier, sq, myPos, buddyDragRadius, false, null, out bool buddySameSq);
                if (AiCore.IsUnityAlive(dragTargetSoldier))
                {
                    hasDownedDrag = true;
                    downedSameSq = buddySameSq;
                }
            }

            bool hasPrisoner = false;
            bool prisonerSameSq = false;
            Soldier prisonerTarget = null;
            if (VisionConfig.EnableComradeLiberation.Value &&
                !soldier.IsSquadLeader() &&
                !soldier.IsRadioman() &&
                now >= h.Combat.LiberateMoveCooldownUntil)
            {
                float bestPrisSq = float.MaxValue;
                for (int i = 0; i < AiCore.WorldSoldierCount; i++)
                {
                    ref var sol = ref AiCore.WorldSoldiers[i];
                    if (!sol.HasSurrendered || sol.Ptr == IntPtr.Zero || !AiCore.AreSameSideFactions(fac, sol.Faction))
                        continue;
                    float dSq = AiCore.VecDistSq(in sol.Pos, in myPos);
                    if (dSq > 26f * 26f || !AiCore.IsTrueSurrenderedPrisoner(sol.Ref))
                        continue;
                    if (!intents.IsClaimableExclusive(EmergentEngine.IntentKind.ExclusivePrisoner, PtrToKey(sol.Ptr), PtrToKey(h.Ptr), now))
                        continue;

                    bool sameSq = mySqPtr != IntPtr.Zero && sol.SquadPtr == mySqPtr;
                    float rankSq = sameSq ? (dSq * 0.40f) : dSq;
                    if (rankSq < bestPrisSq)
                    {
                        bestPrisSq = rankSq;
                        hasPrisoner = true;
                        prisonerTarget = sol.Ref;
                        if (sameSq) prisonerSameSq = true;
                    }
                }
            }

            bool hasAmmoCrateOrCarrier = false;
            bool isAmmoCarrier = soldier.IsAmmoBoxCarrier();
            bool allyNeedsAmmoNearby = false;
            bool isBailedCrew = VeteranAndTacticsPatches.IsSoldierBailedOutVehicleCrew(soldier, sq);
            bool urgentBandageWhileBleeding = soldier.isBleeding && !ctx.HasBandage;
            bool armorThreatPresent = ctx.IsEvadingArmor ||
                                      ctx.VisTargetIsHeavyArmor ||
                                      (ctx.Board.HasActiveThreat && (ctx.Board.ThreatIsArmor ||
                                          (!ReferenceEquals(ctx.Board.PrimaryTarget, null) &&
                                           ctx.Board.PrimaryTarget.Pointer != IntPtr.Zero &&
                                           AiCore.TryResolveSpottableByPtr(ctx.Board.PrimaryTarget.Pointer, out _, out AiCore.VehicleFastHandles pVehH, out _) &&
                                           pVehH != null))) ||
                                      (ctx.HasVisible && (ctx.VisVehH != null || (ctx.VisSolH == null && ctx.VisTarget.IsWheeledVehicleOrTank())));
            bool safeLullForGear = !ctx.HasVisible && ctx.RawHarmNow < 0.20f && ctx.ProjHarm < 0.20f && suppression < 5.0f && !exposedWall && !ctx.IsOnBridge;
            Vehicle operableCrewVeh = null;
            bool hasOperableCrewVehToReboard =
                !ctx.InPointBlankMelee &&
                !soldier.isBleeding &&
                !hasLiveGrenade &&
                VeteranAndTacticsPatches.TryFindOperableSquadVehicleToReboard(soldier, sq, h, myPos, 42.0f, now, out operableCrewVeh);
            if (hasOperableCrewVehToReboard &&
                now >= h.Goap.RemountCooldownUntil &&
                VeteranAndTacticsPatches.TryRemountSpecificCrewVehicle(ai, soldier, sq, operableCrewVeh, myPos))
            {
                ref var reboardPlan = ref h.Goap.Plan;
                reboardPlan.PlanExpireTime = now + 2.5f;
                reboardPlan.LockUnitCoverChange = true;
                reboardPlan.HasMoveOverride = false;
                reboardPlan.IsEvacuatingBailedCrew = false;
                AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction);
                if (mySqPtr != IntPtr.Zero)
                    VeteranAndTacticsPatches._squadBlackboards[mySqPtr] = ctx.Board;
                return true;
            }

            bool allowUrgentPrimary = !hasOperableCrewVehToReboard &&
                                      !ctx.InPointBlankMelee &&
                                      !soldier.isBleeding &&
                                      suppression < 22.0f &&
                                      !(ctx.HasVisible && dist <= 16.0f) &&
                                      !VeteranAndTacticsPatches.HasRealPrimaryWithAmmo(soldier);
            bool allowUrgentAt = CombatAndSupportPolicy.ShouldAllowUrgentAtScavenge(
                                     ctx.HasAtCap,
                                     armorThreatPresent,
                                     soldier.IsSquadLeader(),
                                     ctx.Board.AliveMemberCount,
                                     ctx.Board.SquadHasAntiTank,
                                     soldier.IsRadioman(),
                                     isMedic,
                                     soldier.isBleeding,
                                     ctx.InPointBlankMelee,
                                     suppression) &&
                                 !(ctx.HasVisible && !ctx.VisTargetIsHeavyArmor && dist <= 16.0f);
            var repairTools = soldier.GetRepairTools();
            bool allowBailedCrewToolbox = isBailedCrew && !soldier.isBleeding && !ctx.IsEvadingArmor && suppression < 20.0f && (ReferenceEquals(repairTools, null) || repairTools.Pointer == IntPtr.Zero);
            bool foundUrgentPrimaryUpgrade = false;
            bool foundAtWeaponScavenge = false;
            if ((!ctx.HasUsableArms && suppression < 22.0f) || (urgentBandageWhileBleeding && suppression < 22.0f) || (isMedic && !ctx.HasBandage && suppression < 22.0f) || safeLullForGear || allowUrgentPrimary || allowUrgentAt || allowBailedCrewToolbox)
            {
                hasAmmoCrateOrCarrier = VeteranAndTacticsPatches.EmergentHasNearbyResupplySource(
                    ai,
                    soldier,
                    h,
                    sq,
                    ref ctx.Board,
                    myPos,
                    ctx.Personality,
                    suppression,
                    ctx.HasUsableArms,
                    ctx.HasBandage,
                    ctx.HasFrag,
                    ctx.HasSmoke,
                    ctx.HasAtCap,
                    isBailedCrew,
                    ctx.IsEvadingArmor,
                    exposedWall,
                    safeLullForGear,
                    allowUrgentPrimary,
                    allowUrgentAt,
                    now,
                    out foundUrgentPrimaryUpgrade,
                    out foundAtWeaponScavenge);
            }
            if (isBailedCrew &&
                !ctx.InPointBlankMelee &&
                !soldier.isBleeding &&
                !hasLiveGrenade &&
                !VeteranAndTacticsPatches.EmergentIsBailedCrewPrioritizingScavenge(
                    soldier,
                    sq,
                    hasAmmoCrateOrCarrier,
                    (safeLullForGear && !exposedWall && !ctx.IsOnBridge && suppression < 5f) ||
                    ((foundUrgentPrimaryUpgrade || foundAtWeaponScavenge) && !exposedWall && !ctx.IsOnBridge && suppression < 18f),
                    now))
            {
                ref var crewPlan = ref h.Goap.Plan;
                crewPlan.PlanExpireTime = now + 2.5f;
                crewPlan.LockUnitCoverChange = false;
                crewPlan.HasMoveOverride = false;
                crewPlan.IsEvacuatingBailedCrew = false;
                VeteranAndTacticsPatches.EmergentRunBailedCrewOrLoneWolf(ai, soldier, sq, h.Ptr, h, ref ctx.Board, ref crewPlan, ctx.IsOnBridge, suppression, dist, myPos, now);
                if (crewPlan.HasMoveOverride && now < crewPlan.PlanExpireTime)
                    AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction, crewPlan.MoveOverrideDest, crewPlan.PlanExpireTime);
                else
                    AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction);
                if (mySqPtr != IntPtr.Zero)
                    VeteranAndTacticsPatches._squadBlackboards[mySqPtr] = ctx.Board;
                return true;
            }
            if (isAmmoCarrier &&
                now >= h.Goap.NextAmmoDropTime &&
                now >= h.Vision.UnderFireUntil &&
                suppression < 18.0f &&
                ctx.RawHarmNow < 0.25f)
            {
                for (int i = 0; i < AiCore.WorldSoldierCount; i++)
                {
                    ref var s = ref AiCore.WorldSoldiers[i];
                    if (s.Ptr == h.Ptr || s.Ptr == IntPtr.Zero || s.IsOnVehicle || s.HasSurrendered)
                        continue;
                    bool sameSquadNeedy = s.SquadPtr == mySqPtr;
                    bool sameSideHumanNeedy = s.IsPlayer && AiCore.AreSameSideFactions(fac, s.Faction);
                    if ((sameSquadNeedy || sameSideHumanNeedy) &&
                        AiCore.VecDistSq(in s.Pos, in myPos) <= 14f * 14f)
                    {
                        GenericGun allyGun = s.Ref.GetHeldGun();
                        if (AiCore.IsUnityAlive(allyGun) && !allyGun.IsPistol() && s.Ref.IsOutOfAmmosFor(allyGun))
                        {
                            allyNeedsAmmoNearby = true;
                            break;
                        }
                    }
                }
            }

            ctx.HasLiveGrenade = hasLiveGrenade;
            ctx.WallThreatDir = wallThreatDir;
            ctx.WallRearPoint = wallRearPoint;
            ctx.ExposedWall = exposedWall;
            ctx.IsMedic = isMedic;
            ctx.HasInjuredAlly = hasInjuredAlly;
            ctx.InjuredInOpen = injuredInOpen;
            ctx.InjuredSameSq = injuredSameSq;
            ctx.HasDownedDrag = hasDownedDrag;
            ctx.DownedSameSq = downedSameSq;
            ctx.IsMedicCoverDrag = isMedicCoverDrag;
            ctx.InjuredTargetKey = injuredTargetKey;
            ctx.InjuredTargetPos = injuredTargetPos;
            ctx.InjuredTargetSoldier = injuredTargetSoldier;
            ctx.InjuredTargetHarm = injuredTargetHarm;
            ctx.DragTargetSoldier = dragTargetSoldier;
            ctx.HasPrisoner = hasPrisoner;
            ctx.PrisonerSameSq = prisonerSameSq;
            ctx.PrisonerTarget = prisonerTarget;
            ctx.HasAmmoCrateOrCarrier = hasAmmoCrateOrCarrier;
            ctx.IsAmmoCarrier = isAmmoCarrier;
            ctx.AllyNeedsAmmoNearby = allyNeedsAmmoNearby;
            ctx.SmokeActiveNow = smokeActiveNow;
            ctx.FoundUrgentPrimaryUpgrade = foundUrgentPrimaryUpgrade;
            ctx.FoundAtWeaponScavenge = foundAtWeaponScavenge;
            ctx.IsBailedCrew = isBailedCrew;
            ctx.ArmorThreatPresent = armorThreatPresent;
            return false;
        }

        private static void EvaluateSoldierObjectiveAndGrenadeState(ref EmergentSoldierTickContext ctx)
        {
            SoldierAI ai = ctx.Ai;
            Soldier soldier = ctx.Soldier;
            AiCore.SoldierFastHandles h = ctx.H;
            float now = ctx.Now;
            Squad sq = ctx.Sq;
            IntPtr mySqPtr = ctx.MySqPtr;
            Vector3 myPos = ctx.MyPos;
            string fac = ctx.Fac;
            float dist = ctx.Dist;
            EmergentEngine.IntentBoard intents = ctx.Intents;

            EmergentEngine.Tier2SquadDirective sqDir = (mySqPtr != IntPtr.Zero && _squadHeartbeats.TryGetValue(mySqPtr, out SquadHeartbeatState hbDir))
                ? hbDir.Directive
                : EmergentEngine.Tier2SquadDirective.AdvanceBound;

            bool hasActiveHumanLeader =
                !ctx.IsSlSelf &&
                ctx.HasSq &&
                ctx.SqLeaderAlive &&
                AiCore.IsAnyHumanPlayerSoldier(AiCore.GetOrCreateSoldierHandles(sq.Leader)) &&
                !AiCore.IsHumanSoldierAfk(sq.Leader, now, 25.0f);

            bool effHasObjTask = ctx.Board.HasActiveObjectiveTask;
            Vector3 effObjPos = ctx.Board.HasActiveObjectiveTask ? ctx.Board.ObjectivePosition : myPos;
            float effObjDist = ctx.Board.HasActiveObjectiveTask ? AiCore.VecDist(in myPos, in effObjPos) : 0f;
            SquadTask sqTask = ctx.HasSq ? sq.currentTask : null;
            bool hasSqTask = !ReferenceEquals(sqTask, null) && sqTask.Pointer != IntPtr.Zero;
            bool effInsideObjZone = ctx.Board.HasActiveObjectiveTask &&
                (hasSqTask ? sqTask.IsInsideTaskArea(myPos, 0.92f) : effObjDist <= 18f);
            bool effCapTickingAgainst = ctx.Board.HasActiveObjectiveTask && ctx.Board.IsObjectiveTickingAgainstUs(now);
            bool effIsHomeGroundDef = AiCore.IsAsymmetricDefender(fac) && (!ctx.Board.HasActiveObjectiveTask || ctx.Board.IsDefendingObjective);
            float effObjUrgency = ctx.Board.HasActiveObjectiveTask ? AiCore.Clamp01((effCapTickingAgainst ? 0.85f : 0.45f) + ctx.Board.ObjectiveCaptureProgress * 0.55f) : 0f;
            bool effAllowFlank = true;

            if (hasActiveHumanLeader)
            {
                Order humanOrder = sq.order;
                if (humanOrder == Order.follow)
                {
                    effHasObjTask = true;
                    effObjPos = ctx.SqLeaderPos;
                    effObjDist = AiCore.VecDist(in myPos, in effObjPos);
                    effInsideObjZone = effObjDist <= 16.0f;
                    effCapTickingAgainst = false;
                    effObjUrgency = AiCore.Clamp01(0.45f + AiCore.Max(0f, effObjDist - 16.0f) / 45.0f);
                    effAllowFlank = false;
                }
                else
                {
                    Vector3 moveOrderPos = humanOrder == Order.defend || humanOrder == Order.attackFromSide || humanOrder == Order.charge
                        ? sq.moveOrderPosition
                        : AiCore.VecZero;
                    if (humanOrder == Order.defend && AiCore.VecSqrMag(in moveOrderPos) > 0.1f)
                    {
                        effHasObjTask = true;
                        effObjPos = moveOrderPos;
                        effObjDist = AiCore.VecDist(in myPos, in effObjPos);
                        float defRad = AiCore.Max(14.0f, sq.moveOrderRadius);
                        effInsideObjZone = sq.IsInsideMoveOrderArea(myPos) || effObjDist <= defRad;
                        effCapTickingAgainst = false;
                        effIsHomeGroundDef = true;
                        effAllowFlank = false;
                    }
                    else if ((humanOrder == Order.attackFromSide || humanOrder == Order.charge) && AiCore.VecSqrMag(in moveOrderPos) > 0.1f)
                    {
                        effHasObjTask = true;
                        effObjPos = moveOrderPos;
                        effObjDist = AiCore.VecDist(in myPos, in effObjPos);
                        float ordRad = AiCore.Max(14.0f, sq.moveOrderRadius);
                        effInsideObjZone = sq.IsInsideMoveOrderArea(myPos) || effObjDist <= ordRad;
                        effCapTickingAgainst = false;
                        if (humanOrder == Order.attackFromSide)
                        {
                            if (effObjDist <= 10.0f)
                            {
                                if (VeteranAndTacticsPatches.TryResolveNextAttackObjectivePos(fac, myPos, out Vector3 nextObj))
                                    effObjPos = nextObj;
                                else if (hasSqTask)
                                {
                                    Vector3 taskDest = sqTask.GetTaskDestination();
                                    effObjPos = AiCore.VecSqrMag(in taskDest) > 0.1f ? taskDest : moveOrderPos;
                                }
                                effObjDist = AiCore.VecDist(in myPos, in effObjPos);
                                effInsideObjZone = effObjDist <= 14.0f;
                            }
                            sqDir = EmergentEngine.Tier2SquadDirective.HammerFlank;
                        }
                        else
                        {
                            effObjUrgency = 0.95f;
                            sqDir = EmergentEngine.Tier2SquadDirective.DecisiveBreach;
                        }
                    }
                }
            }

            // Route ALL squads (player-led, AI-led with player member, and pure-AI) to active
            // Order.attackFromSide staging waypoints ("move here first") before the final objective.
            bool effIsStagingWaypoint = false;
            bool effHoldingWaypointRally = false;
            bool effStagingCombatStall = false;
            if (AiCore.TrySyncAndGetActiveFlankWaypoint(h, soldier, sq, myPos, now, out Vector3 stageWpPos, out Vector3 stageFinalPos, out bool stageArrived))
            {
                bool hasHumanInSq = AiCore.TryFindHumanPlayerInSquad(sq, out bool humanAlive, out Vector3 humanPos);
                if (stageArrived)
                {
                    float playerDistToWp = (hasHumanInSq && humanAlive) ? AiCore.VecDist(in humanPos, in stageWpPos) : 999f;
                    Vector3 finalObjRef = AiCore.VecSqrMag(in stageFinalPos) > 0.1f
                        ? stageFinalPos
                        : (ctx.Board.HasActiveObjectiveTask ? ctx.Board.ObjectivePosition : stageWpPos);
                    float wpDistToObj = AiCore.VecDist(in stageWpPos, in finalObjRef);
                    float playerDistToObj = (hasHumanInSq && humanAlive) ? AiCore.VecDist(in humanPos, in finalObjRef) : -1f;
                    float rallyElapsed = h.Stance.PendingFlankRallyStartedAt > 0f ? (now - h.Stance.PendingFlankRallyStartedAt) : 0f;

                    if (CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(
                            hasHumanInSq,
                            humanAlive,
                            playerDistToWp,
                            playerDistToObj,
                            wpDistToObj,
                            rallyElapsed,
                            9.0f))
                    {
                        AiDestination nextCov = h.Stance.PendingFlankNextCover;
                        AiCore.ClearPendingFlankWaypoint(h);
                        if (AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.DestinationWaypoint)
                        {
                            soldier.CoverPosition(null);
                            AiCore.InvalidateTargetDestinationCache(soldier);
                            if (!ReferenceEquals(nextCov, null) && nextCov.Pointer != IntPtr.Zero && !nextCov.IsCoverDestroyed())
                                AiCore.AssignBotCoverOrDestination(ai, soldier, nextCov, requestImmediatePath: true);
                        }
                        effHasObjTask = true;
                        effObjPos = finalObjRef;
                        effObjDist = AiCore.VecDist(in myPos, in effObjPos);
                        effInsideObjZone = effObjDist <= 14.0f;
                    }
                    else
                    {
                        effIsStagingWaypoint = true;
                        effHoldingWaypointRally = true;
                        effHasObjTask = true;
                        effObjPos = stageWpPos;
                        effObjDist = AiCore.VecDist(in myPos, in stageWpPos);
                        effInsideObjZone = effObjDist <= 14.0f;
                        effCapTickingAgainst = false;
                        effAllowFlank = false;
                        sqDir = EmergentEngine.Tier2SquadDirective.HammerFlank;
                    }
                }
                else
                {
                    if (soldier.IsOnCover())
                    {
                        if (h.Stance.PendingFlankEnRouteCoverEnteredAt <= 0f)
                            h.Stance.PendingFlankEnRouteCoverEnteredAt = now;
                    }
                    else
                    {
                        h.Stance.PendingFlankEnRouteCoverEnteredAt = 0f;
                    }

                    float enemyDist = ctx.HasVisible
                        ? ctx.Dist
                        : (ctx.Board.HasActiveThreat ? AiCore.VecDist(in myPos, in ctx.Board.ThreatPosition) : 999f);
                    float holdSec = h.Stance.PendingFlankEnRouteCoverEnteredAt > 0f
                        ? (now - h.Stance.PendingFlankEnRouteCoverEnteredAt)
                        : 0f;
                    bool stallCombat = CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(
                        soldier.isBleeding,
                        ctx.Suppression,
                        enemyDist,
                        holdSec);

                    effIsStagingWaypoint = true;
                    effHoldingWaypointRally = false;
                    effStagingCombatStall = stallCombat;
                    effHasObjTask = true;
                    effObjPos = stageWpPos;
                    effObjDist = AiCore.VecDist(in myPos, in stageWpPos);
                    effInsideObjZone = false;
                    effCapTickingAgainst = false;
                    effAllowFlank = false;
                    sqDir = EmergentEngine.Tier2SquadDirective.HammerFlank;
                    if (!stallCombat)
                        effObjUrgency = AiCore.Max(effObjUrgency, 0.85f);
                }
            }

            float fragDist = ctx.Board.HasActiveThreat ? AiCore.VecDist(in myPos, in ctx.Board.ThreatPosition) : 999f;
            bool capTickingAgainst = effCapTickingAgainst;
            int clusteredEnemies = 0;
            if (ctx.HasFrag && (ctx.HasVisible || ctx.Board.HasActiveThreat))
            {
                Vector3 fragRefPos = (ctx.HasVisible && !ctx.VisTargetIsHeavyArmor && AiCore.TryGetVisibleTargetCenterFast(ai, out Vector3 fragVisCenter))
                    ? fragVisCenter
                    : ctx.Board.ThreatPosition;
                float fragRefDistSq = AiCore.VecDistSq(in fragRefPos, in myPos);
                if (fragRefDistSq >= 8.0f * 8.0f && fragRefDistSq <= 32.0f * 32.0f)
                {
                    int wc = AiCore.WorldSoldierCount;
                    for (int i = 0; i < wc; i++)
                    {
                        ref var es = ref AiCore.WorldSoldiers[i];
                        if (es.Ptr == IntPtr.Zero || es.IsOnVehicle || es.HasSurrendered || es.IsInjured || AiCore.AreSameSideFactions(fac, es.Faction))
                            continue;
                        float edx = es.Pos.x - fragRefPos.x;
                        float edz = es.Pos.z - fragRefPos.z;
                        if (edx * edx + edz * edz <= 6.5f * 6.5f && AiCore.Abs(es.Pos.y - fragRefPos.y) <= 3.0f)
                        {
                            clusteredEnemies++;
                            if (clusteredEnemies >= 4)
                                break;
                        }
                    }
                }
            }

            bool hasMedAid = intents.HasOpenCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, myPos, 42f, PtrToKey(h.Ptr), ctx.SqId, now, out bool sameSqMedAid);
            bool hasRepAid = intents.HasOpenCanAid(EmergentEngine.IntentKind.CanAidScreenRepair, myPos, 42f, PtrToKey(h.Ptr), ctx.SqId, now, out bool sameSqRepAid);
            float cohesionBonus = 0f;
            if (ctx.Board.AliveMemberCount >= 2 && ctx.SqLeaderAlive)
            {
                float ldrDist = AiCore.VecDist(in myPos, in ctx.SqLeaderPos);
                cohesionBonus = AiCore.Clamp01(1.0f - AiCore.Max(0f, ldrDist - 24.0f) / 36.0f);
            }

            bool closeAcousticReflex = false;
            if (!ctx.HasVisible && ctx.HasUsableArms && !soldier.isBleeding && !soldier.isInHandsAnimation && !soldier.isInBodyAnimation)
            {
                if (soldier.IsOnCover() && now < h.Vision.UnderFireUntil)
                {
                    closeAcousticReflex = true;
                }
                else if (!string.IsNullOrEmpty(fac))
                {
                    closeAcousticReflex = VisionPatches.TryGetNearestCloseAcousticThreat(myPos, fac, now, out _, out float reflexSoundDist, out _) &&
                                          reflexSoundDist <= 16.0f;
                }
            }

            bool smokeLaneClaimable = intents.IsClaimableExclusive(EmergentEngine.IntentKind.ExclusiveSmokeLane, PtrToKey(mySqPtr != IntPtr.Zero ? mySqPtr : h.Ptr), PtrToKey(h.Ptr), now);
            bool boardPrimaryAir = !ReferenceEquals(ctx.Board.PrimaryTarget, null) && ctx.Board.PrimaryTarget.Pointer != IntPtr.Zero && ctx.Board.PrimaryTarget.IsAirVehicle();
            bool visIsAir = ctx.HasVisible && (ctx.VisVehH != null ? ctx.VisVehH.IsAir : (ctx.VisSolH == null && ctx.VisTarget.IsAirVehicle()));
            float maxSmokeThreatDist = CombatAndSupportPolicy.GetMaxTacticalSmokeThreatDist(
                ctx.Board.IsDefendingObjective,
                soldier.IsOnCover());
            bool canThrowSmokeNow =
                ctx.HasSmoke &&
                !soldier.isInHandsAnimation &&
                !soldier.isInBodyAnimation &&
                smokeLaneClaimable &&
                now > soldier.throw_end_time + 5.0f &&
                (now >= h.Goap.NextSmokeGrenadeTime || h.Goap.NextSmokeGrenadeTime - now > 60.0f) &&
                ((ctx.Board.HasActiveThreat && !boardPrimaryAir && fragDist >= 12f && fragDist <= maxSmokeThreatDist) ||
                 (ctx.HasVisible && !visIsAir && dist >= 12f && dist <= maxSmokeThreatDist));

            bool boardPrimaryVeh = !ReferenceEquals(ctx.Board.PrimaryTarget, null) && ctx.Board.PrimaryTarget.Pointer != IntPtr.Zero && ctx.Board.PrimaryTarget.IsWheeledVehicleOrTank();
            bool visIsVehFlag = ctx.HasVisible && (ctx.VisVehH != null ? ctx.VisVehH.IsWheeledOrTank : (ctx.VisSolH == null && ctx.VisTarget.IsWheeledVehicleOrTank()));
            bool fragTargetIsInfantry =
                (ctx.HasVisible && !visIsVehFlag) ||
                (VisionConfig.EnableLastKnownSuppression.Value && !ctx.CanFireAtVis && ctx.Board.HasActiveThreat && !boardPrimaryVeh) ||
                (h.Vision.LastKnownTarget.LastSeenTime > 0f && (now - h.Vision.LastKnownTarget.LastSeenTime) <= 12.0f);
            bool canThrowFragNow =
                ctx.HasFrag &&
                !soldier.isInHandsAnimation &&
                !soldier.isInBodyAnimation &&
                !soldier.IsReloading &&
                now > soldier.throw_end_time + 6.0f &&
                now >= h.Vision.NextSuppressiveGrenadeTime &&
                fragTargetIsInfantry;

            bool humanHoldFire = hasActiveHumanLeader && sq.HoldFire && !ctx.Board.IsAiCovertHoldFireActive;
            if (humanHoldFire)
            {
                canThrowFragNow = false;
                canThrowSmokeNow = canThrowSmokeNow && (soldier.isBleeding || ctx.InjuredInOpen || ctx.RawHarmNow >= 0.50f);
                if (!ctx.InPointBlankMelee && !(ctx.HasVisible && dist <= 12.0f))
                    ctx.CanHarm = 0f;
            }

            bool radioIntelEnabled = VisionConfig.EnableRadiomanIntelNet != null && VisionConfig.EnableRadiomanIntelNet.Value;
            bool radioLinkDrifting = false;
            if (radioIntelEnabled && soldier.IsRadioman() && ctx.SqLeaderAlive)
            {
                Vector3 leaderPos = ctx.SqLeaderPos;
                if (AiCore.VecDistSq(in myPos, in leaderPos) > 14f * 14f)
                {
                    bool leaderFarBehindObj = !hasActiveHumanLeader &&
                        ctx.Board.HasActiveObjectiveTask &&
                        AiCore.VecDistSq(in leaderPos, in ctx.Board.ObjectivePosition) > AiCore.VecDistSq(in myPos, in ctx.Board.ObjectivePosition) + 25.0f * 25.0f &&
                        AiCore.VecDistSq(in leaderPos, in myPos) > 60.0f * 60.0f;
                    radioLinkDrifting = !leaderFarBehindObj;
                }
            }

            bool hasSmokeProbe = false;
            Vector3 smokeProbeTarget = AiCore.VecZero;
            if (effHasObjTask && !effInsideObjZone && effObjDist > 1.5f)
            {
                Vector3 toObjFlat = AiCore.Vec3(effObjPos.x - myPos.x, 0f, effObjPos.z - myPos.z);
                float toObjMag = AiCore.VecMag(in toObjFlat);
                if (toObjMag > 1.5f)
                {
                    hasSmokeProbe = true;
                    float probeStep = AiCore.Min(14.0f, toObjMag);
                    Vector3 toObjNorm = AiCore.VecScale(in toObjFlat, 1f / toObjMag);
                    smokeProbeTarget = AiCore.Vec3(myPos.x + toObjNorm.x * probeStep, myPos.y, myPos.z + toObjNorm.z * probeStep);
                }
            }
            else if (ai.IsMoving())
            {
                Vector3 fwdProbe = ai.dir;
                fwdProbe.y = 0f;
                if (AiCore.VecSqrMag(in fwdProbe) < 0.01f)
                {
                    fwdProbe = ctx.MyFwd;
                    fwdProbe.y = 0f;
                }
                float fwdProbeSq = AiCore.VecSqrMag(in fwdProbe);
                if (fwdProbeSq >= 0.01f)
                {
                    hasSmokeProbe = true;
                    Vector3 fwdProbeNorm = AiCore.VecScale(in fwdProbe, 1f / MathF.Sqrt(fwdProbeSq));
                    smokeProbeTarget = AiCore.VecAddScaled(in myPos, in fwdProbeNorm, 12.0f);
                }
            }

            bool isEscapingSmokePath = ctx.HasLiveGrenade || ctx.IsEvadingArmor || VeteranAndTacticsPatches.IsInIndividualOrGoapFallback(h.Ptr, now);
            float smokeCheckedHarm = ctx.ProjHarm;
            bool blindSmokeAhead = hasSmokeProbe &&
                AiCore.IsBlindSmokePathHighRisk(
                    h,
                    myPos,
                    smokeProbeTarget,
                    now,
                    isEscapingHazardOrRetreating: isEscapingSmokePath,
                    isDesperateOvertimeOrGyokusai: ctx.Desp >= 0.30f,
                    currentKnownHarm: ctx.ProjHarm,
                    out smokeCheckedHarm);
            if (hasSmokeProbe && smokeCheckedHarm > ctx.ProjHarm)
                ctx.ProjHarm = smokeCheckedHarm;

            ctx.SqDir = sqDir;
            ctx.HasActiveHumanLeader = hasActiveHumanLeader;
            ctx.EffHasObjTask = effHasObjTask;
            ctx.EffObjPos = effObjPos;
            ctx.EffObjDist = effObjDist;
            ctx.EffInsideObjZone = effInsideObjZone;
            ctx.EffCapTickingAgainst = effCapTickingAgainst;
            ctx.EffIsHomeGroundDef = effIsHomeGroundDef;
            ctx.EffIsStagingWaypoint = effIsStagingWaypoint;
            ctx.EffHoldingWaypointRally = effHoldingWaypointRally;
            ctx.EffStagingCombatStall = effStagingCombatStall;
            ctx.EffObjUrgency = effObjUrgency;
            ctx.EffAllowFlank = effAllowFlank;
            ctx.FragDist = fragDist;
            ctx.CapTickingAgainst = capTickingAgainst;
            ctx.ClusteredEnemies = clusteredEnemies;
            ctx.HasMedAid = hasMedAid;
            ctx.HasRepAid = hasRepAid;
            ctx.SameSqMedAid = sameSqMedAid;
            ctx.SameSqRepAid = sameSqRepAid;
            ctx.CohesionBonus = cohesionBonus;
            ctx.CloseAcousticReflex = closeAcousticReflex;
            ctx.CanThrowSmokeNow = canThrowSmokeNow;
            ctx.CanThrowFragNow = canThrowFragNow;
            ctx.RadioLinkDrifting = radioLinkDrifting;
            ctx.BlindSmokeAhead = blindSmokeAhead;
            ctx.VisIsVehFlag = visIsVehFlag;
        }

        private static void EvaluateSoldierCoverAndOverextensionState(ref EmergentSoldierTickContext ctx)
        {
            SoldierAI ai = ctx.Ai;
            Soldier soldier = ctx.Soldier;
            AiCore.SoldierFastHandles h = ctx.H;
            float now = ctx.Now;
            Squad sq = ctx.Sq;
            IntPtr mySqPtr = ctx.MySqPtr;
            Vector3 myPos = ctx.MyPos;
            string fac = ctx.Fac;
            bool exposedWall = ctx.ExposedWall;
            bool effIsHomeGroundDef = ctx.EffIsHomeGroundDef;
            bool effInsideObjZone = ctx.EffInsideObjZone;
            bool isBailedCrew = ctx.IsBailedCrew;
            bool hasActiveHumanLeader = ctx.HasActiveHumanLeader;
            bool effHasObjTask = ctx.EffHasObjTask;
            bool effCapTickingAgainst = ctx.EffCapTickingAgainst;
            Vector3 effObjPos = ctx.EffObjPos;
            float effObjDist = ctx.EffObjDist;
            bool armorThreatPresent = ctx.ArmorThreatPresent;
            bool visIsVehFlag = ctx.VisIsVehFlag;

            bool isOnCover = soldier.IsOnCover();
            if (isOnCover && (ctx.HasVisible || VisionPatches.HasFiredRecently(soldier, 3.0f)))
                h.Stance.LastCoverEngageTime = now;

            bool isVantageOrOverwatchSpot = false;
            if (isOnCover &&
                AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover &&
                AiCore.IsUnityAlive(h.CachedCover))
            {
                isVantageOrOverwatchSpot = VeteranAndTacticsPatches.IsCoverSpotVantageOrWindow(h.CachedCover, myPos);
            }

            float holdScale = VeteranAndTacticsPatches.GetCoverDisciplineHoldScale();
            float postKillWindow = ((isVantageOrOverwatchSpot || ctx.IsGunner || effIsHomeGroundDef) ? 7.5f : 5.5f) * holdScale;
            bool postKillOrContactHold = isOnCover &&
                                         !exposedWall &&
                                         h.Stance.LastCoverEngageTime > 0f &&
                                         (now - h.Stance.LastCoverEngageTime) <= postKillWindow;
            bool inOrderArea = !ctx.HasSq || ((hasActiveHumanLeader && sq.order == Order.follow) ? (effObjDist <= 22.0f) : sq.IsInsideMoveOrderArea(myPos));
            bool coverSettledHold = isOnCover && !exposedWall && inOrderArea && now < h.Stance.CoverSettledUntil;

            int otherFriendlies25m = 0;
            int enemies42m = 0;
            bool overextendedAheadOfSquad = false;
            bool outnumberedWithoutSupport = false;
            if (!effInsideObjZone && !isBailedCrew && !hasActiveHumanLeader && !string.IsNullOrEmpty(fac) && AiCore.WorldSoldierCount > 1)
            {
                Vector3 squadMateSum = AiCore.VecZero;
                int squadMateCount = 0;
                int wsCount = AiCore.WorldSoldierCount;
                var wsArr = AiCore.WorldSoldiers;
                for (int i = 0; i < wsCount; i++)
                {
                    ref var wsItem = ref wsArr[i];
                    if (wsItem.Ptr == IntPtr.Zero || wsItem.Ptr == h.Ptr || wsItem.HasSurrendered || wsItem.IsInjured || string.IsNullOrEmpty(wsItem.Faction))
                        continue;

                    bool sameSide = AiCore.AreSameSideFactions(fac, wsItem.Faction);
                    if (sameSide && mySqPtr != IntPtr.Zero && wsItem.SquadPtr == mySqPtr)
                    {
                        squadMateSum.x += wsItem.Pos.x;
                        squadMateSum.y += wsItem.Pos.y;
                        squadMateSum.z += wsItem.Pos.z;
                        squadMateCount++;
                    }

                    float dx = wsItem.Pos.x - myPos.x;
                    float dy = wsItem.Pos.y - myPos.y;
                    float dz = wsItem.Pos.z - myPos.z;
                    float horizSq = dx * dx + dz * dz;
                    if (sameSide)
                    {
                        if (horizSq <= 25.0f * 25.0f && AiCore.Abs(dy) <= 12.0f)
                            otherFriendlies25m++;
                    }
                    else
                    {
                        if (horizSq <= 42.0f * 42.0f && AiCore.Abs(dy) <= 14.0f)
                            enemies42m++;
                    }
                }

                if (!effIsHomeGroundDef &&
                    effHasObjTask &&
                    !effCapTickingAgainst &&
                    ctx.Desp < 0.25f &&
                    ctx.Board.AliveMemberCount >= 2 &&
                    otherFriendlies25m <= 1)
                {
                    Vector3 anchorPos = (!ctx.IsSlSelf && ctx.SqLeaderAlive)
                        ? ctx.SqLeaderPos
                        : (squadMateCount > 0 ? AiCore.VecScale(in squadMateSum, 1f / squadMateCount) : myPos);
                    if (AiCore.VecDistSq(in anchorPos, in myPos) > 1e-6f)
                    {
                        float anchorObjDist = AiCore.VecDist(in anchorPos, in effObjPos);
                        overextendedAheadOfSquad = (anchorObjDist - effObjDist) >= 24.0f &&
                                                   AiCore.VecDist(in myPos, in anchorPos) >= 24.0f;
                    }
                }

                outnumberedWithoutSupport = !effCapTickingAgainst &&
                                            ctx.Desp < 0.30f &&
                                            otherFriendlies25m <= 1 &&
                                            enemies42m >= 4;

                if ((overextendedAheadOfSquad || outnumberedWithoutSupport) &&
                    (!h.Emergent.HasDecision || now >= h.Emergent.NextPlanTime))
                {
                    LoneAdvanceBrakesCount++;
                }
            }

            bool underFireActive = now < h.Vision.UnderFireUntil;
            float underFireDist = 999f;
            if (underFireActive)
            {
                Vector3 ufPos = AiCore.TryGetSpottableCenter(h.Vision.UnderFireAttacker, out Vector3 liveUfPos)
                    ? liveUfPos
                    : h.Vision.UnderFireFromPos;
                float udx = ufPos.x - myPos.x;
                float udz = ufPos.z - myPos.z;
                float udSq = udx * udx + udz * udz;
                if (udSq > 0.01f && udSq < 90000f)
                    underFireDist = AiCore.Sqrt(udSq);
            }
            bool underFireCloseAmbush = underFireActive &&
                                        underFireDist <= 16.0f &&
                                        ctx.HasUsableArms &&
                                        !armorThreatPresent &&
                                        !ctx.IsEvadingArmor &&
                                        !visIsVehFlag;

            bool isOnCoverNow = isOnCover;
            bool inIntactCombatCover = isOnCoverNow &&
                                       AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover &&
                                       AiCore.IsCombatCoverIntact(h.CachedCover);
            bool isFortifiedCover = inIntactCombatCover &&
                                    h.CachedCover != null &&
                                    h.CachedCover.Pointer != IntPtr.Zero &&
                                    VeteranAndTacticsPatches.GetOrCacheStaticCoverMeta(h.CachedCover, h.CachedCover.Pointer).IsFortifiedOrTrench;
            ctx.AnchoredOverlookingBeach = AiCore.IsDefenderAnchoredOverlookingActiveBeach(
                sq, myPos, effIsHomeGroundDef, inIntactCombatCover, isFortifiedCover);
            ctx.AnchoredInFortifiedPosition = AiCore.IsDefenderAnchoredInFortifiedPosition(
                sq, myPos, effIsHomeGroundDef, inIntactCombatCover, isFortifiedCover);

            bool defCapSweepAuthorized = false;
            if (effIsHomeGroundDef &&
                effCapTickingAgainst &&
                !hasActiveHumanLeader &&
                ctx.Board.ObjectiveCaptureProgress >= 0.25f &&
                !ctx.IsGunner &&
                !ctx.AnchoredInFortifiedPosition &&
                !ctx.AnchoredOverlookingBeach)
            {
                SquadTask capTask = ctx.HasSq ? sq.currentTask : null;
                bool hasCapTask = !ReferenceEquals(capTask, null) && capTask.Pointer != IntPtr.Zero;
                long objIntentKey = hasCapTask ? PtrToKey(capTask.Pointer) : ctx.SqId;
                var sideIntents = GetIntents(ctx.SideIdx);
                if (sideIntents.CanClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, objIntentKey, PtrToKey(h.Ptr), 2, now))
                {
                    if (effInsideObjZone)
                    {
                        defCapSweepAuthorized = true;
                    }
                    else if (hasCapTask && !string.IsNullOrEmpty(fac))
                    {
                        bool anyFriendlyContesting = false;
                        int wsCountCap = AiCore.WorldSoldierCount;
                        var wsArrCap = AiCore.WorldSoldiers;
                        for (int wi = 0; wi < wsCountCap; wi++)
                        {
                            ref var wsCap = ref wsArrCap[wi];
                            if (wsCap.Ptr == IntPtr.Zero || wsCap.Ptr == h.Ptr || wsCap.HasSurrendered || wsCap.IsInjured || string.IsNullOrEmpty(wsCap.Faction))
                                continue;
                            if (!AiCore.AreSameSideFactions(fac, wsCap.Faction))
                                continue;
                            if (capTask.IsInsideTaskArea(wsCap.Pos, 0.95f))
                            {
                                anyFriendlyContesting = true;
                                break;
                            }
                        }
                        defCapSweepAuthorized = !anyFriendlyContesting;
                    }
                }
            }
            ctx.DefenderCapSweepAuthorized = defCapSweepAuthorized;

            float gfDist = -1f;
            Vector3 gfDir = AiCore.VecZero;
            if (!string.IsNullOrEmpty(fac))
            {
                if (!VisionPatches.TryGetDominantEnemyGunfireDirection(myPos, fac, 65.0f, 6.0f, out gfDir, out gfDist, out _))
                {
                    gfDist = -1f;
                    gfDir = AiCore.VecZero;
                }
            }
            ctx.StreetHazardActive = CoverAndStancePolicy.ShouldTriggerStreetHazardCoverDiversion(
                ctx.Board.HasActiveThreat, ctx.RawHarmNow, ctx.ProjHarm, underFireActive, underFireDist, gfDist);
            ctx.HasStreetHazardOrRecentGunfire = ctx.StreetHazardActive || postKillOrContactHold;
            ctx.IsCautiousCoverDiscipline = holdScale > 1.05f;
            Vector3 shelterDir = AiCore.VecZero;
            if (ctx.Board.HasActiveThreat && AiCore.VecSqrMag(in ctx.Board.ThreatDirection) > 0.01f)
            {
                shelterDir = ctx.Board.ThreatDirection;
            }
            else if (gfDist > 0f && AiCore.VecSqrMag(in gfDir) > 0.01f)
            {
                shelterDir = gfDir;
            }
            else if (underFireActive)
            {
                Vector3 ufVec = AiCore.Vec3(h.Vision.UnderFireFromPos.x - myPos.x, 0f, h.Vision.UnderFireFromPos.z - myPos.z);
                float ufSq = AiCore.VecSqrMag(in ufVec);
                if (ufSq > 0.01f)
                    shelterDir = AiCore.VecScale(in ufVec, 1f / MathF.Sqrt(ufSq));
            }
            ctx.ShelterDir = shelterDir;

            float nearestCoverDist = 999f;
            if (isOnCoverNow)
            {
                nearestCoverDist = 0f;
            }
            else
            {
                AiCore.CachedDestKind covDestKind = AiCore.ResolveTargetDestination(h);
                if (covDestKind == AiCore.CachedDestKind.CombatCover)
                {
                    Vector3 covDest = AiCore.GetMoveDestinationFast(ai);
                    float cdx = covDest.x - myPos.x;
                    float cdz = covDest.z - myPos.z;
                    nearestCoverDist = AiCore.Sqrt(cdx * cdx + cdz * cdz);
                }
                else if (ctx.StreetHazardActive && !ctx.HasVisible && now >= h.Stance.NoLocalCoverUntil)
                {
                    if (now >= h.Stance.NextUnderFireCoverProbeTime)
                    {
                        h.Stance.NextUnderFireCoverProbeTime = now + 0.45f;
                        float probed = 999f;
                        var oct = CoverManager.staticCovers;
                        if (oct != null)
                        {
                            float cfgSeekR = VisionConfig.CoverSeekRadiusMeters != null ? VisionConfig.CoverSeekRadiusMeters.Value : 14.0f;
                            CoverAndStancePolicy.ComputeCoverSeekSearchParams(cfgSeekR, out float probeRadius, out _, out _);
                            var nearCovs = AiCore.GetNearbyCoversNonAlloc(oct, myPos, probeRadius);
                            if (nearCovs != null && nearCovs.Count > 0)
                            {
                                var unreach = soldier.nonReachableCovers;
                                int ncCount = nearCovs.Count;
                                int ncStride = AiCore.GetCoverScanParams(ncCount, 28, h.Ptr, out int ncStart);
                                IntPtr coverCls = AiCore.CombatCoverClassPtr;
                                for (int ci = ncStart; ci < ncCount; ci += ncStride)
                                {
                                    AiDestination cd = nearCovs[ci];
                                    if (ReferenceEquals(cd, null) || cd.Pointer == IntPtr.Zero || (unreach != null && unreach.Contains(cd)))
                                        continue;

                                    IntPtr cdPtr = cd.Pointer;
                                    if (VeteranAndTacticsPatches.TryGetCachedStaticCoverMeta(cdPtr, out var ncMeta))
                                    {
                                        if (AiCore.Abs(ncMeta.Pos.y - myPos.y) > 2.4f)
                                            continue;
                                    }
                                    else if (!AiCore.IsNativePtrAssignableTo(cdPtr, coverCls))
                                    {
                                        continue;
                                    }

                                    CombatCover cc = cd.TryCast<CombatCover>();
                                    if (!AiCore.IsCombatCoverIntact(cc))
                                        continue;
                                    Vector3 cp = VeteranAndTacticsPatches.GetOrCacheStaticCoverMeta(cc, cdPtr).Pos;
                                    if (AiCore.Abs(cp.y - myPos.y) > 2.4f)
                                        continue;

                                    float dx = cp.x - myPos.x;
                                    float dz = cp.z - myPos.z;
                                    float d = AiCore.Sqrt(dx * dx + dz * dz);
                                    if (d < probed && !CoverAndStancePolicy.CoverReservations.IsReservedByOther(cdPtr, h.Ptr, now))
                                        probed = d;
                                }
                            }
                        }
                        h.Stance.CachedUnderFireCoverDist = probed;
                    }
                    nearestCoverDist = h.Stance.CachedUnderFireCoverDist;
                }
            }
            bool hasImmediateSidestepCover = isOnCoverNow || (now >= h.Stance.NoLocalCoverUntil && nearestCoverDist <= 2.5f);

            ctx.IsVantageOrOverwatchSpot = isVantageOrOverwatchSpot;
            ctx.PostKillOrContactHold = postKillOrContactHold;
            ctx.CoverSettledHold = coverSettledHold;
            ctx.OtherFriendlies25m = otherFriendlies25m;
            ctx.Enemies42m = enemies42m;
            ctx.OverextendedAheadOfSquad = overextendedAheadOfSquad;
            ctx.OutnumberedWithoutSupport = outnumberedWithoutSupport;
            ctx.UnderFireDist = underFireDist;
            ctx.UnderFireCloseAmbush = underFireCloseAmbush;
            ctx.IsOnCoverNow = isOnCoverNow;
            ctx.NearestCoverDist = nearestCoverDist;
            ctx.HasImmediateSidestepCover = hasImmediateSidestepCover;
            if (!isOnCoverNow && underFireActive && !underFireCloseAmbush)
            {
                ctx.CloseAcousticReflex = false;
            }
            else if (!ctx.HasVisible &&
                     ctx.HasUsableArms &&
                     !soldier.isBleeding &&
                     !soldier.isInHandsAnimation &&
                     !soldier.isInBodyAnimation &&
                     underFireCloseAmbush)
            {
                ctx.CloseAcousticReflex = true;
            }
        }

        private static EmergentEngine.EmergentInput BuildEmergentSoldierInput(ref EmergentSoldierTickContext ctx)
        {
            Soldier soldier = ctx.Soldier;
            AiCore.SoldierFastHandles h = ctx.H;
            bool tacticalRetreatsOn = AiCore.IsHotEnabled(AiCore.HotFlag.TacticalRetreatsAndRegroup);
            bool uncounterableArmorClose = ctx.IsEvadingArmor || (ctx.VisTargetIsHeavyArmor && !ctx.HasAtCap && ctx.Dist <= 45f);
            bool isAmphibBeachInvader = !ctx.EffIsHomeGroundDef && AiCore.IsAmphibiousBeachheadInvader(ctx.Fac, ctx.MyPos);
            var inp = new EmergentEngine.EmergentInput
            {
                Now = ctx.Now,
                MyPos = ctx.MyPos,
                SquadId = ctx.SqId,
                IsLeader = soldier.IsSquadLeader() && ctx.Board.AliveMemberCount >= 2,
                IsVehicle = false,
                HasRadioLink = ctx.Board.IsConnectedToRadioNet,
                IsRadioman = soldier.IsRadioman(),
                RadioLinkDrifting = ctx.RadioLinkDrifting,
                IsMedic = ctx.IsMedic,
                IsAmmoCarrier = ctx.IsAmmoCarrier,
                IsMachineGunnerOrBipod = ctx.IsGunner,
                IsAtCapable = ctx.HasAtCap,
                RawHarmNow = ctx.RawHarmNow,
                SmoothedHarmNow = h.Emergent.SmoothedHarmNow,
                ProjectedHarm = ctx.ProjHarm,
                EnemyRelief = ctx.EnemyRelief,
                Suppression = ctx.Suppression,
                ActiveDangerStamps = ctx.ActiveStamps,
                DoorwayFreshCasualtyAhead = ctx.DoorwayCas,
                LiveGrenadeClose = ctx.HasLiveGrenade,
                CloseAcousticThreat = ctx.CloseAcousticReflex,
                UnderFireCloseAmbush = ctx.UnderFireCloseAmbush,
                UnderFireDist = ctx.UnderFireDist,
                HasImmediateSidestepCover = ctx.HasImmediateSidestepCover,
                NearestCoverDist = ctx.NearestCoverDist,
                InCover = ctx.IsOnCoverNow,
                ExposedSideOfWall = ctx.ExposedWall,
                IsOnBridge = ctx.IsOnBridge,
                IsBleeding = soldier.isBleeding,
                BleedDurationSec = ctx.BleedDurSec,
                HasBandage = ctx.HasBandage,
                HasSmokeGrenade = ctx.CanThrowSmokeNow,
                HasFragGrenade = ctx.CanThrowFragNow,
                AmmoEmpty = !ctx.HasUsableArms,
                HasVisibleEnemy = ctx.HasVisible,
                PointBlankThreat = ctx.InPointBlankMelee,
                VisibleEnemyDist = ctx.Dist,
                CanHarmTarget = ctx.CanHarm,
                FireLineBlocked = ctx.FireLineBlocked,
                ActiveAtArmorEngagement = ctx.ActiveAtArmorEngagement,
                CoverAvailable = ctx.Now >= h.Stance.NoLocalCoverUntil,
                FlankCoverAvailable = ctx.EffAllowFlank && ctx.Now >= h.Goap.NextFlankCoverAssignTime && VeteranAndTacticsPatches.HasClaimableFlankCover(soldier, h.Ptr, in ctx.Board),
                AllyPinningThreat = ctx.Board.IsThreatBeingPinned(ctx.Now),
                SmokeActive = ctx.SmokeActiveNow && !ctx.BlindSmokeAhead,
                HasLastKnownThreat = ctx.Board.HasActiveThreat,
                LastKnownThreatDist = ctx.FragDist,
                TargetBehindCover = ctx.Board.HasActiveThreat && !ctx.CanFireAtVis,
                Overwhelmed = ctx.Board.AliveMemberCount <= 2 && ctx.RawHarmNow >= 0.65f,
                UncounterableArmorClose = uncounterableArmorClose,
                SuppressTacticalRetreats = Logic.CoverAndStancePolicy.ShouldSuppressRearwardFallback(
                    tacticalRetreatsOn,
                    isAmphibBeachInvader,
                    uncounterableArmorClose),
                HasObjectiveTask = ctx.EffHasObjTask,
                InsideObjectiveZone = ctx.EffInsideObjZone,
                IsHomeGroundDefender = ctx.EffIsHomeGroundDef,
                AnchoredOverlookingBeach = ctx.AnchoredOverlookingBeach,
                AnchoredInFortifiedPosition = ctx.AnchoredInFortifiedPosition,
                ObjectiveDist = ctx.EffObjDist,
                ObjectiveUrgency = ctx.EffObjUrgency,
                ClusteredEnemiesAtThreat = ctx.ClusteredEnemies,
                ObjectiveTickingAgainstUs = ctx.CapTickingAgainst,
                DefenderCapSweepAuthorized = ctx.DefenderCapSweepAuthorized,
                NearbyAmmoSource = ctx.HasAmmoCrateOrCarrier,
                NeedsPrimaryWeaponUpgrade = ctx.FoundUrgentPrimaryUpgrade,
                NeedsAtWeaponScavenge = ctx.FoundAtWeaponScavenge,
                AllyNeedsAmmoDropNearby = ctx.AllyNeedsAmmoNearby,
                HasInjuredAlly = ctx.HasInjuredAlly,
                InjuredAllyHarm = ctx.InjuredTargetHarm,
                InjuredAllyInOpen = ctx.InjuredInOpen,
                HasDownedAllyToDrag = ctx.HasDownedDrag,
                HasSurrenderedPrisoner = ctx.HasPrisoner,
                HasAidOverwatchNeed = ctx.HasMedAid || ctx.HasRepAid,
                InjuredAllySameSquad = ctx.InjuredSameSq,
                DownedAllySameSquad = ctx.DownedSameSq,
                PrisonerSameSquad = ctx.PrisonerSameSq,
                AidOverwatchSameSquad = ctx.SameSqMedAid || ctx.SameSqRepAid,
                SquadCohesionBonus = ctx.CohesionBonus,
                CoverDisciplineMult = VisionConfig.CoverDisciplinePreset != null
                    ? (VisionConfig.CoverDisciplinePreset.Value <= 0 ? 0.78f : (VisionConfig.CoverDisciplinePreset.Value >= 2 ? 1.32f : 1.0f))
                    : 1.0f,
                TacticalAggressionMult = AiCore.GetTacticalIntensityModifiersForFaction(ctx.Fac).TacticalAggressionMult,
                DefenderHoldMult = AiCore.GetTacticalIntensityModifiersForFaction(ctx.Fac).DefenderHoldMult,
                IsCautiousCoverDiscipline = ctx.IsCautiousCoverDiscipline,
                HasStreetHazardOrRecentGunfire = ctx.HasStreetHazardOrRecentGunfire,
                CoverSettledHold = ctx.CoverSettledHold,
                PostKillOrContactHold = ctx.PostKillOrContactHold,
                IsVantageOrOverwatchSpot = ctx.IsVantageOrOverwatchSpot,
                OverextendedAheadOfSquad = ctx.OverextendedAheadOfSquad,
                OutnumberedWithoutSupport = ctx.OutnumberedWithoutSupport,
                FriendlyArmorNearby = ctx.FacProfile.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.GermanyBlitzkrieg &&
                                      VeteranAndTacticsPatches.HasFriendlyCombatArmorWithin(ctx.Fac, ctx.MyPos, 55f),
                FriendlyPrepBarrageActive = ctx.FacProfile.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.UsFireSupportPrep &&
                                            GetActiveTier3LeverForSide(ctx.SideIdx) == EmergentEngine.Tier3NetLever.ArtilleryHE,
                NationSpecial = (byte)ctx.FacProfile.NationSpecial,
                PrereqBlockedUntil = h.Emergent.PrereqBlockedUntil,
                PrereqBlockedAction = (byte)h.Emergent.PrereqBlockedAction,
                RejectedActionUntil = h.Emergent.RejectedActionUntil,
                RejectedAction = (byte)h.Emergent.RejectedAction,
                SquadDirective = ctx.SqDir,
                SectorDesperationBias = ctx.Desp,
                CurrentStep0 = h.Emergent.HasDecision ? h.Emergent.CurrentDecision.Step0 : EmergentEngine.EmergentActionId.None,
                LastReflexKind = h.Emergent.LastReflexKind,
                LastReflexTime = h.Emergent.LastReflexTime
            };
            return inp;
        }

        private static void DispatchEmergentSoldierAction(ref EmergentSoldierTickContext ctx, in EmergentEngine.EmergentInput inp)
        {
            SoldierAI ai = ctx.Ai;
            Soldier soldier = ctx.Soldier;
            AiCore.SoldierFastHandles h = ctx.H;
            float now = ctx.Now;
            bool ranReflex = EmergentEngine.EvaluateFastReflex(in inp, in h.Emergent.Weights, now, out EmergentEngine.EmergentDecision dec);
            if (ranReflex)
            {
                h.Emergent.LastReflexKind = dec.Reflex;
                h.Emergent.LastReflexTime = now;
                h.Emergent.NextPlanTime = AiCore.Max(h.Emergent.NextPlanTime, dec.CommitUntil);
                if (dec.Reflex == EmergentEngine.EmergentReflexKind.CloseAcousticAlert)
                {
                    h.Vision.StationaryWatch.NextEvalTime = 0f;
                    h.Vision.ThreatSector.ExpireTime = 0f;
                    soldier.SetAlertedFor(4.0f);
                    if (ai.IsMoving() &&
                        !soldier.IsOnCover() &&
                        ctx.RawHarmNow < 0.25f &&
                        (ctx.UnderFireCloseAmbush || now >= h.Vision.UnderFireUntil))
                    {
                        ai.moveDirectlyToward_end = 0f;
                        ai.Stop(true);
                    }
                }
            }
            else
            {
                // Layer 2: Deliberative Utility + 2-3 Ply Prereq Chaining (staggered ~3.3 Hz, or instant wake on close visible enemy)
                bool closeContactWake = ((ctx.HasVisible &&
                                          ctx.Dist <= 16.0f &&
                                          ctx.HasUsableArms &&
                                          ctx.CanHarm > 0.20f) ||
                                         ctx.UnderFireCloseAmbush ||
                                         (inp.ActiveAtArmorEngagement && !inp.FireLineBlocked)) &&
                                        (!h.Emergent.HasDecision ||
                                         (h.Emergent.CurrentDecision.Step0 != EmergentEngine.EmergentActionId.HoldAndFight &&
                                          h.Emergent.CurrentDecision.Step0 != EmergentEngine.EmergentActionId.CloseBreach &&
                                          h.Emergent.CurrentDecision.Step0 != EmergentEngine.EmergentActionId.EvadeGrenade));
                if (!h.Emergent.HasDecision || closeContactWake || now >= h.Emergent.NextPlanTime)
                {
                    EmergentEngine.EmergentDecision prevForDelib = h.Emergent.CurrentDecision;
                    if (closeContactWake &&
                        (prevForDelib.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective ||
                         prevForDelib.Step0 == EmergentEngine.EmergentActionId.FlankManeuver ||
                         prevForDelib.Step0 == EmergentEngine.EmergentActionId.MaintainRadioLink ||
                         prevForDelib.Step0 == EmergentEngine.EmergentActionId.SuppressPin))
                    {
                        prevForDelib.CommitUntil = 0f;
                    }
                    dec = EmergentEngine.EvaluateDeliberative(in inp, in h.Emergent.Weights, in prevForDelib, now);
                    if (dec.DecideTime == now)
                    {
                        bool isUrgentAct = dec.Step0 == EmergentEngine.EmergentActionId.EvadeGrenade ||
                                           dec.Step0 == EmergentEngine.EmergentActionId.SelfBandage ||
                                           dec.Step0 == EmergentEngine.EmergentActionId.CloseBreach ||
                                           dec.Step0 == EmergentEngine.EmergentActionId.HoldAndFight ||
                                           dec.Step0 == EmergentEngine.EmergentActionId.VehicleBailout ||
                                           dec.Step0 == EmergentEngine.EmergentActionId.VehicleFieldRepair;
                        float commitJ = ((AiCore.GetDeterministicHash(h.Ptr, 199) ^ (int)(now * 0.5f)) & 63) / 63f;
                        dec.CommitUntil += CoverAndStancePolicy.ComputeEmergentCommitStaggerSeconds(commitJ, isUrgentAct);
                    }
                    h.Emergent.NextPlanTime = now + 0.28f + ((AiCore.GetDeterministicHash(h.Ptr, 17) & 31) * 0.015f);
                    if (dec.UnsafePrereqRejected)
                    {
                        _unsafeChainsRejectedCount++;
                        h.Emergent.PrereqBlockedAction = dec.RejectedPrereqAction;
                        h.Emergent.PrereqBlockedUntil = now + 4.5f;
                    }
                }
                else
                {
                    dec = h.Emergent.CurrentDecision;
                }
            }

            // Update Thrash Watchdog & Telemetry (deliberative flips only; reflex preemption isn't thrash)
            if (!ranReflex && dec.Step0 != h.Emergent.LastActionForFlip)
            {
                if (h.Emergent.FlipWindowStart <= 0f || (now - h.Emergent.FlipWindowStart) > 4.0f)
                {
                    h.Emergent.FlipWindowStart = now;
                    h.Emergent.RecentFlipCount = 1;
                }
                else
                {
                    h.Emergent.RecentFlipCount++;
                    if (h.Emergent.RecentFlipCount >= 5)
                        _thrashWatchdogCount++;
                }
                h.Emergent.LastActionForFlip = dec.Step0;
            }

            if (!h.Emergent.HasDecision || dec.DecideTime == now)
            {
                _totalT1Decisions++;
                int aIdx = (int)dec.Step0;
                if (aIdx >= 0 && aIdx < _actionCounts.Length) _actionCounts[aIdx]++;
                if (ranReflex && (int)dec.Reflex < _reflexCounts.Length) _reflexCounts[(int)dec.Reflex]++;
                if (dec.Step1 != EmergentEngine.EmergentActionId.None) _prereqChainsCount++;
            }

            if (!h.Emergent.HasDecision || dec.Step0 != h.Emergent.CurrentDecision.Step0)
                h.Emergent.ActionStartedAt = now;

            h.Emergent.HasDecision = true;
            h.Emergent.CurrentDecision = dec;

            uint inputFlags = EmergentEngine.PackInputFlags(in inp, dec.UnsafePrereqRejected);
            h.Emergent.LastInputFlags = inputFlags;

            // YM #58: Use owned VirtualRecoverLife rations/med tin during calm cover lull
            if (!ctx.InPointBlankMelee &&
                !AiCore.IsOnVehicleFast(soldier) &&
                soldier.inventory != null &&
                CombatAndSupportPolicy.ShouldUseOwnedRecoverLifeInCalmCover(
                    soldier.life_total.Value,
                    soldier.isBleeding,
                    AiCore.IsReloadingWithoutBoltFast(soldier),
                    soldier.isInBodyAnimation || soldier.isInHandsAnimation,
                    ctx.HasVisible,
                    ctx.IsOnCoverNow || (!ctx.ExposedWall && ctx.NearestCoverDist < 2.5f) || AiCore.HasLowCeilingOverhead(ctx.MyPos, 4.2f),
                    ctx.Suppression,
                    now,
                    h.Goap.NextOwnRecoverLifeTime) &&
                (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f)))
            {
                h.Goap.NextOwnRecoverLifeTime = now + 12.0f;
                VirtualRecoverLife ownRecover = soldier.inventory.FindItemOfType<VirtualRecoverLife>()?.TryCast<VirtualRecoverLife>();
                if (!ReferenceEquals(ownRecover, null) && ownRecover.Pointer != IntPtr.Zero)
                    soldier.RecoverLife(ownRecover);
            }

            // Record Lock-Free Transition Telemetry
            BotActionTrace.RecordEmergentDecision(ai, soldier, h, ctx.Personality, ctx.SqDir, in dec, ctx.ActiveStamps, inputFlags, ctx.Suppression, ctx.Dist, now);

            // Execute Chosen Action / Prereq Step0 through Existing Verified Executors
            bool acousticBusy = ctx.IsEvadingArmor || ctx.ExposedWall || ctx.RawHarmNow >= 0.25f || inp.RadioLinkDrifting || ctx.HasVisible;
            bool strandedInvaderRemnant = !ctx.EffIsHomeGroundDef &&
                                          !ctx.HasActiveHumanLeader &&
                                          !ctx.EffInsideObjZone &&
                                          !ctx.EffCapTickingAgainst &&
                                          ctx.Desp < 0.30f &&
                                          !soldier.isBleeding &&
                                          !ctx.InPointBlankMelee &&
                                          ctx.RawHarmNow < 0.45f &&
                                          (ctx.Board.AliveMemberCount <= 1 || (ctx.Board.AliveMemberCount <= 2 && ctx.OtherFriendlies25m == 0 && ctx.Enemies42m >= 3));
            ExecuteEmergentFootAction(
                ai, soldier, h, ctx.Sq, ref ctx.Board, ctx.SideIdx, in dec,
                ctx.InjuredTargetKey, ctx.InjuredTargetPos, ctx.InjuredTargetSoldier, ctx.DragTargetSoldier, ctx.IsMedicCoverDrag, ctx.PrisonerTarget,
                ctx.EffHasObjTask, ctx.EffObjPos, ctx.EffInsideObjZone, ctx.EffIsHomeGroundDef, ctx.DefenderCapSweepAuthorized, ctx.HasActiveHumanLeader, strandedInvaderRemnant,
                ctx.EffIsStagingWaypoint, ctx.EffHoldingWaypointRally, ctx.EffStagingCombatStall,
                ctx.Suppression, ctx.Dist, ctx.MyPos, ctx.IsOnBridge, acousticBusy, ctx.RawHarmNow, ctx.ExposedWall, ctx.WallThreatDir, ctx.WallRearPoint, ctx.StreetHazardActive, ctx.ShelterDir, now);
            if (ctx.MySqPtr != IntPtr.Zero)
                VeteranAndTacticsPatches._squadBlackboards[ctx.MySqPtr] = ctx.Board;
        }

        private static void ExecuteEmergentFootAction(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Squad sq,
            ref VeteranAndTacticsPatches.SquadBlackboard board,
            int sideIdx,
            in EmergentEngine.EmergentDecision dec,
            long injuredTargetKey,
            Vector3 injuredTargetPos,
            Soldier injuredTargetSoldier,
            Soldier dragTargetSoldier,
            bool isMedicCoverDrag,
            Soldier prisonerTarget,
            bool effHasObjTask,
            Vector3 effObjPos,
            bool effInsideObjZone,
            bool effIsHomeGroundDef,
            bool defenderCapSweepAuthorized,
            bool hasActiveHumanLeader,
            bool strandedInvaderRemnant,
            bool effIsStagingWaypoint,
            bool effHoldingWaypointRally,
            bool effStagingCombatStall,
            float suppression,
            float dist,
            Vector3 myPos,
            bool isOnBridge,
            bool acousticBusy,
            float rawHarmNow,
            bool exposedWall,
            Vector3 wallThreatDir,
            Vector3 wallRearPoint,
            bool streetHazardActive,
            Vector3 shelterDir,
            float now)
        {
            var intents = GetIntents(sideIdx);
            ref var plan = ref h.Goap.Plan;
            plan.PlanExpireTime = dec.CommitUntil;
            plan.LockUnitCoverChange = false;
            plan.HasMoveOverride = false;
            plan.IsEvacuatingBailedCrew = false;
            bool actionRejected = false;

            if (injuredTargetKey != 0L &&
                (dec.Step0 == EmergentEngine.EmergentActionId.MedicHeal ||
                 (dec.Step0 == EmergentEngine.EmergentActionId.PopSmoke && dec.Step1 == EmergentEngine.EmergentActionId.MedicHeal)))
            {
                intents.TryClaimExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, injuredTargetKey, PtrToKey(h.Ptr), injuredTargetPos, 4.0f, now);
            }

            long sqId = (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero) ? PtrToKey(sq.Pointer) : 0L;
            if (dec.Step0 == EmergentEngine.EmergentActionId.SuppressPin ||
                dec.Step0 == EmergentEngine.EmergentActionId.HoldAndFight ||
                dec.Step0 == EmergentEngine.EmergentActionId.PopSmoke)
            {
                if (!intents.TryJoinCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, myPos, 42f, PtrToKey(h.Ptr), sqId, now, out _, out _))
                    intents.TryJoinCanAid(EmergentEngine.IntentKind.CanAidScreenRepair, myPos, 42f, PtrToKey(h.Ptr), sqId, now, out _, out _);
            }

            switch (dec.Step0)
            {
                case EmergentEngine.EmergentActionId.EvadeGrenade:
                    if (!VeteranAndTacticsPatches.EmergentRunGrenadeReflex(ai, soldier, h, VeteranAndTacticsPatches.GetPersonality(soldier), VeteranAndTacticsPatches.GetVeterancy01(soldier), isOnBridge, now))
                        actionRejected = true;
                    break;

                case EmergentEngine.EmergentActionId.SeekCover:
                {
                    IntPtr preSeekDestPtr = AiCore.GetRawTargetDestinationPtr(soldier);
                    VeteranAndTacticsPatches.EmergentRunSeekCover(ai, soldier, sq, h, ref board, ref plan, suppression, myPos, isOnBridge, rawHarmNow, dec.Step1 == EmergentEngine.EmergentActionId.FallbackRegroup, now);
                    if (!soldier.isBleeding &&
                        !plan.LockUnitCoverChange &&
                        !plan.HasMoveOverride &&
                        !soldier.IsOnCover() &&
                        !ai.IsMoving() &&
                        AiCore.GetRawTargetDestinationPtr(soldier) == preSeekDestPtr)
                    {
                        actionRejected = true;
                    }
                    break;
                }

                case EmergentEngine.EmergentActionId.RepositionWallSide:
                    VeteranAndTacticsPatches.EmergentRunWallSide(ai, soldier, sq, h, ref board, ref plan, myPos, now, wallThreatDir, exposedWall, wallRearPoint);
                    break;

                case EmergentEngine.EmergentActionId.PopSmoke:
                    if (intents.TryClaimExclusive(EmergentEngine.IntentKind.ExclusiveSmokeLane, sqId != 0L ? sqId : PtrToKey(h.Ptr), PtrToKey(h.Ptr), myPos, 8.0f, now))
                    {
                        bool isEmergencySmoke = dec.Step1 == EmergentEngine.EmergentActionId.SelfBandage ||
                                                dec.Step1 == EmergentEngine.EmergentActionId.MedicHeal ||
                                                (!soldier.IsOnCover() && soldier.isBleeding) ||
                                                (injuredTargetKey != 0L && !ReferenceEquals(injuredTargetSoldier, null) && AiCore.VecDistSq(in myPos, in injuredTargetPos) <= 24f * 24f);
                        VeteranAndTacticsPatches.EmergentRunSmoke(ai, soldier, sq, h.Ptr, h, ref board, ref plan, suppression, dist, myPos, now, isEmergencySmoke);
                    }
                    else
                    {
                        actionRejected = true;
                    }
                    break;

                case EmergentEngine.EmergentActionId.SelfBandage:
                    plan.LockUnitCoverChange = true;
                    if (VeteranAndTacticsPatches.ShouldDeferBandageForShortCoverHop(soldier, h, now))
                    {
                        if (!ai.IsMoving() && !ai.HasPath && !ai.HasPathRequest)
                        {
                            if (ai.moveDirectlyToward_end > now)
                                ai.moveDirectlyToward_end = 0f;
                            AiCore.ResetBotPathLockout(ai);
                            ai.UpdatePath();
                        }
                        break;
                    }
                    VeteranAndTacticsPatches.ApplyBandageLowPose(ai, soldier, h, now);
                    if (soldier.isBleeding && !soldier.isInHandsAnimation && !soldier.isInBodyAnimation)
                    {
                        soldier.SetGunTriggerPressed(false);
                        ai.TryStopBleeding();
                    }
                    break;

                case EmergentEngine.EmergentActionId.SuppressPin:
                    VeteranAndTacticsPatches.EmergentRunSuppress(ai, soldier, sq, h.Ptr, h, ref board, ref plan, dist, myPos, now);
                    break;

                case EmergentEngine.EmergentActionId.FlankManeuver:
                    VeteranAndTacticsPatches.EmergentRunFlank(ai, soldier, sq, h.Ptr, h, ref board, ref plan, suppression, myPos, now);
                    break;

                case EmergentEngine.EmergentActionId.FragFlush:
                    VeteranAndTacticsPatches.EmergentRunFrag(ai, soldier, h.Ptr, h, ref board, ref plan, myPos, now);
                    break;

                case EmergentEngine.EmergentActionId.CloseBreach:
                    plan.LockUnitCoverChange = true;
                    if (!VeteranAndTacticsPatches.EmergentRunCqb(ai, soldier, h, dist, now))
                        actionRejected = true;
                    break;

                case EmergentEngine.EmergentActionId.FallbackRegroup:
                    VeteranAndTacticsPatches.EmergentRunFallback(ai, soldier, sq, h, ref board, ref plan, dist, myPos, now);
                    break;

                case EmergentEngine.EmergentActionId.ResupplyAmmo:
                    _troopInteractionsCount++;
                    VeteranAndTacticsPatches.EmergentRunScavenge(ai, soldier, sq, h, ref plan, suppression, myPos, now);
                    break;

                case EmergentEngine.EmergentActionId.PushAmmoDrop:
                    if (soldier.IsAmmoBoxCarrier() &&
                        now >= h.Goap.NextAmmoDropTime &&
                        now >= h.Vision.UnderFireUntil &&
                        suppression < 18.0f &&
                        rawHarmNow < 0.25f &&
                        (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.40f)))
                    {
                        _troopInteractionsCount++;
                        h.Goap.NextAmmoDropTime = now + 25.0f;
                        soldier.RequestAmmoDrop();
                        BotActionTrace.RecordEvent(soldier, BotTraceEventKind.TroopInteract, "push_ammo_drop", dist);
                    }
                    else
                    {
                        actionRejected = true;
                    }
                    break;

                case EmergentEngine.EmergentActionId.MedicHeal:
                    _troopInteractionsCount++;
                    intents.PostCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, PtrToKey(h.Ptr), PtrToKey(h.Ptr), myPos, 2, 5.0f, now, sqId);
                    bool activelyHealing = VeteranAndTacticsPatches.IsActivelyHealingTeammate(soldier, out MedicHealingDestination healDest);
                    if (activelyHealing)
                    {
                        if (!ReferenceEquals(healDest, null) && healDest.Pointer != IntPtr.Zero)
                            VeteranAndTacticsPatches.DriveMedicHealingApproach(ai, soldier, h, healDest, now);
                    }
                    else if (AiCore.IsUnityAlive(injuredTargetSoldier) &&
                             !injuredTargetSoldier.IsDead &&
                             injuredTargetSoldier.IsInjured &&
                             !injuredTargetSoldier.IsCarried() &&
                             !AiCore.IsOnVehicleFast(injuredTargetSoldier) &&
                             !injuredTargetSoldier.HasSurrended())
                    {
                        MedicHealingDestination newHealDest = new MedicHealingDestination(injuredTargetSoldier, soldier);
                        AiCore.AssignBotCoverOrDestination(ai, soldier, newHealDest.Cast<AiDestination>(), requestImmediatePath: true);
                        VeteranAndTacticsPatches.DriveMedicHealingApproach(ai, soldier, h, newHealDest, now);
                    }
                    else
                    {
                        actionRejected = true;
                    }
                    break;

                case EmergentEngine.EmergentActionId.DragCasualty:
                    _troopInteractionsCount++;
                    if (!VeteranAndTacticsPatches.EmergentRunDrag(ai, soldier, sq, ref board, myPos, now, dragTargetSoldier, isMedicCoverDrag, dist, suppression, rawHarmNow))
                    {
                        actionRejected = true;
                        h.Goap.CasualtyDrag.NextScanTime = now + 2.5f;
                    }
                    break;

                case EmergentEngine.EmergentActionId.LiberatePrisoner:
                {
                    Soldier libTarget = (AiCore.IsUnityAlive(prisonerTarget) && AiCore.IsTrueSurrenderedPrisoner(prisonerTarget))
                        ? prisonerTarget
                        : board.SurrenderedComrade;
                    if (AiCore.IsUnityAlive(libTarget) &&
                        AiCore.IsUnityAlive(libTarget.transform) &&
                        AiCore.IsTrueSurrenderedPrisoner(libTarget) &&
                        intents.TryClaimExclusive(EmergentEngine.IntentKind.ExclusivePrisoner, PtrToKey(libTarget.Pointer), PtrToKey(h.Ptr), AiCore.FastGetPosition(libTarget.transform), 5.0f, now))
                    {
                        _troopInteractionsCount++;
                        if (!VeteranAndTacticsPatches.EmergentRunLiberate(ai, soldier, h, libTarget, myPos, now))
                            actionRejected = true;
                    }
                    else
                    {
                        actionRejected = true;
                    }
                    break;
                }

                case EmergentEngine.EmergentActionId.MaintainRadioLink:
                {
                    Soldier radioLdr = (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero) ? sq.Leader : null;
                    AiCore.SoldierFastHandles radioLdrH = AiCore.IsUnityAlive(radioLdr)
                        ? AiCore.GetOrCreateSoldierHandles(radioLdr)
                        : null;
                    if (radioLdrH != null && AiCore.IsAliveFast(radioLdrH) && AiCore.IsUnityAlive(radioLdrH.Tr))
                    {
                        Vector3 leaderPos = AiCore.FastGetPosition(radioLdrH.Tr);
                        if (board.HasActiveObjectiveTask)
                        {
                            float leaderObjDistSq = AiCore.VecDistSq(in leaderPos, in board.ObjectivePosition);
                            float myObjDistSq = AiCore.VecDistSq(in myPos, in board.ObjectivePosition);
                            if (leaderObjDistSq > myObjDistSq + 25.0f * 25.0f &&
                                AiCore.VecDistSq(in leaderPos, in myPos) > 60.0f * 60.0f)
                            {
                                actionRejected = true;
                                break;
                            }
                        }

                        Vector3 targetPos = AiCore.VecAddScaled(in leaderPos, in board.ThreatDirection, -3.5f);
                        plan.HasMoveOverride = true;
                        plan.MoveOverrideDest = targetPos;
                        AiCore.MoveBotTowardPosition(ai, soldier, targetPos, 0.5f, 2.8f);
                    }
                    else
                    {
                        actionRejected = true;
                    }
                    break;
                }

                case EmergentEngine.EmergentActionId.AdvanceObjective:
                    if (strandedInvaderRemnant)
                    {
                        VeteranAndTacticsPatches.EmergentRunBailedCrewOrLoneWolf(ai, soldier, sq, h.Ptr, h, ref board, ref plan, isOnBridge, suppression, dist, myPos, now);
                        if (plan.HasMoveOverride || soldier.IsOnCover())
                            break;
                    }
                    if (effHasObjTask && !ai.IsMoving())
                    {
                        bool capTickingAgainst = !hasActiveHumanLeader && board.IsObjectiveTickingAgainstUs(now);
                        SquadTask curTask = (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero) ? sq.currentTask : null;
                        bool hasCurTask = !ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero;
                        bool inCapNow = hasActiveHumanLeader
                            ? effInsideObjZone
                            : (hasCurTask && curTask.IsInsideTaskArea(myPos, 0.92f));
                        if (inCapNow && soldier.IsOnCover() && !capTickingAgainst)
                            break;

                        if (effIsHomeGroundDef && soldier.IsOnCover())
                        {
                            if (!capTickingAgainst || !defenderCapSweepAuthorized || !hasCurTask ||
                                !intents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, PtrToKey(curTask.Pointer), PtrToKey(h.Ptr), curTask.GetTaskDestination(), 2, 12.0f, now))
                            {
                                break;
                            }
                        }

                        if (!hasActiveHumanLeader && inCapNow && capTickingAgainst && !ai.HasEnemyAndCanFireAtHim && hasCurTask)
                        {
                            if (effIsHomeGroundDef)
                            {
                                if (!defenderCapSweepAuthorized ||
                                    !intents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, PtrToKey(curTask.Pointer), PtrToKey(h.Ptr), curTask.GetTaskDestination(), 2, 8.0f, now))
                                {
                                    break;
                                }
                            }

                            Vector3 sweepTarget = AiCore.VecZero;
                            bool hasSweepTarget = false;
                            bool hasKnownThreatTarget = false;

                            if (board.HasActiveThreat && curTask.IsInsideTaskArea(board.ThreatPosition, 1.15f))
                            {
                                sweepTarget = board.ThreatPosition;
                                hasSweepTarget = true;
                                hasKnownThreatTarget = true;
                            }
                            else if (h.Vision.LastKnownTarget.LastSeenTime > 0f &&
                                     (now - h.Vision.LastKnownTarget.LastSeenTime) <= 14.0f &&
                                     curTask.IsInsideTaskArea(h.Vision.LastKnownTarget.LastSeenPos, 1.15f))
                            {
                                sweepTarget = h.Vision.LastKnownTarget.LastSeenPos;
                                hasSweepTarget = true;
                                hasKnownThreatTarget = true;
                            }
                            else if (VisionPatches.TryGetDominantEnemyGunfireDirection(
                                         myPos,
                                         AiCore.GetCachedFaction(h, now),
                                         AiCore.Max(42f, curTask.GetTaskAreaRadius() * 1.4f),
                                         6.0f,
                                         out Vector3 gfDir,
                                         out float gfDist,
                                         out _))
                            {
                                Vector3 cand = AiCore.VecAddScaled(in myPos, in gfDir, AiCore.Min(gfDist, 18.0f));
                                if (curTask.IsInsideTaskArea(cand, 1.10f))
                                {
                                    sweepTarget = cand;
                                    hasSweepTarget = true;
                                    hasKnownThreatTarget = true;
                                }
                            }

                            if (!hasSweepTarget && !effIsHomeGroundDef)
                            {
                                Vector3 center = curTask.GetTaskDestination();
                                float taskRadius = AiCore.Max(8.0f, curTask.GetTaskAreaRadius());
                                int sweepSlot = (AiCore.GetDeterministicHash(h.Ptr, 509) + (int)(now / 7.5f)) & 7;
                                bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
                                for (int a = 0; a < 8 && !hasSweepTarget; a++)
                                {
                                    float ang = ((sweepSlot + a) & 7) * (MathF.PI * 0.25f);
                                    Vector3 sweepRadial = AiCore.Vec3(MathF.Cos(ang), 0f, MathF.Sin(ang));
                                    for (int f = 0; f < 2; f++)
                                    {
                                        Vector3 raw = AiCore.VecAddScaled(in center, in sweepRadial, taskRadius * (f == 0 ? 0.58f : 0.38f));
                                        if (AiCore.VecDistSq(in raw, in myPos) < 8.0f * 8.0f && a < 4)
                                            continue;
                                        if (!curTask.IsInsideTaskArea(raw, 0.88f))
                                            continue;
                                        if (!AiCore.TrySnapWalkableGroundProbe(myPos, raw, 14.0f, 28.0f, 0.55f, 2.5f, hasWater, waterY, out Vector3 snapped))
                                            continue;
                                        if (!curTask.IsInsideTaskArea(snapped, 0.90f))
                                            continue;
                                        if (AiCore.IsBlindSmokePathHighRisk(h, myPos, snapped, now, false, h.Emergent.CachedDesperation >= 0.30f, rawHarmNow, out _))
                                            continue;
                                        sweepTarget = snapped;
                                        hasSweepTarget = true;
                                        break;
                                    }
                                }
                            }

                            if (hasSweepTarget)
                            {
                                Vector3 toSweep = AiCore.Vec3(sweepTarget.x - myPos.x, 0f, sweepTarget.z - myPos.z);
                                float toSweepSq = AiCore.VecSqrMag(in toSweep);
                                Vector3 sweepDir = toSweepSq > 0.01f ? AiCore.VecScale(in toSweep, 1f / MathF.Sqrt(toSweepSq)) : board.ThreatDirection;
                                bool canSeekSweepFallback = now >= h.Stance.NextLocalCoverSeekTime;
                                // Defenders prefer cover-to-cover bounds; only detach cover for non-defenders or when moving toward a verified threat.
                                if (!effIsHomeGroundDef)
                                {
                                    VeteranAndTacticsPatches.EmergentDetachCover(soldier);
                                    BehaviorTelemetry.RecordDefenderSweepDetach(soldier);
                                }
                                VeteranAndTacticsPatches.EmergentRunBound(ai, soldier, sq, myPos, sweepTarget, sweepDir, now, ref plan);
                                if (canSeekSweepFallback && !ai.IsMoving() && !ai.HasPath && !ai.HasPathRequest &&
                                    (!effIsHomeGroundDef || (!soldier.IsOnCover() && hasKnownThreatTarget)))
                                {
                                    if (effIsHomeGroundDef)
                                        BehaviorTelemetry.RecordDefenderSweepDetach(soldier);
                                    h.Stance.NextLocalCoverSeekTime = now + 2.5f;
                                    DestinationWithoutCover sweepDest = new DestinationWithoutCover(sweepTarget, SoldierPose.Crouch);
                                    AiCore.AssignBotCoverOrDestination(ai, soldier, sweepDest.Cast<AiDestination>());
                                    plan.LockUnitCoverChange = true;
                                    plan.HasMoveOverride = true;
                                    plan.MoveOverrideDest = sweepTarget;
                                    AiCore.SetBotMoveDestinationAndRefreshPath(ai, sweepTarget);
                                }
                                break;
                            }
                        }

                        if (board.HasActiveThreat || (!inCapNow && streetHazardActive))
                        {
                            Vector3 objTarget = effObjPos;
                            if (!effIsStagingWaypoint &&
                                !hasActiveHumanLeader &&
                                hasCurTask &&
                                VeteranAndTacticsPatches.TryComputeSquadObjectiveSectorAnchor(sq, curTask, myPos, out Vector3 sectorTarget, out _, out _))
                            {
                                objTarget = sectorTarget;
                            }
                            Vector3 toObj = AiCore.Vec3(objTarget.x - myPos.x, 0f, objTarget.z - myPos.z);
                            float toObjSq = AiCore.VecSqrMag(in toObj);
                            Vector3 dir = toObjSq > 0.01f ? AiCore.VecScale(in toObj, 1f / MathF.Sqrt(toObjSq)) : board.ThreatDirection;
                            bool yieldToDetour = false;
                            if (AiCore.VecSqrMag(in dir) > 0.01f)
                            {
                                bool crossesWater = VeteranAndTacticsPatches.DoesStraightLineCrossDeepWater(myPos, objTarget);
                                float pathDivDeg = 0f;
                                if (ai.HasPath)
                                {
                                    Vector3 flatAiDir = ai.dir;
                                    flatAiDir.y = 0f;
                                    if (AiCore.VecSqrMag(in flatAiDir) > 0.01f)
                                        pathDivDeg = AiCore.VecHorizAngle(in flatAiDir, in dir);
                                }
                                yieldToDetour = CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(
                                    crossesWater,
                                    pathDivDeg,
                                    objTarget.y - myPos.y,
                                    ai.HasPath);
                            }
                            if (!yieldToDetour)
                                VeteranAndTacticsPatches.EmergentRunBound(ai, soldier, sq, myPos, objTarget, dir, now, ref plan, shelterDir);
                        }
                        if (now >= h.Stance.NextLocalCoverSeekTime &&
                            !ai.HasPath &&
                            !ai.HasPathRequest &&
                            !ai.PathCalculationLocked)
                        {
                            if (effIsStagingWaypoint && !effHoldingWaypointRally && (!effStagingCombatStall || !soldier.IsOnCover()))
                            {
                                h.Stance.NextLocalCoverSeekTime = now + 2.5f;
                                AiCore.MoveBotTowardPosition(ai, soldier, effObjPos, 1.5f, 2.8f);
                            }
                            else if (!hasActiveHumanLeader && soldier.HasDestinationAssigned && !soldier.IsOnCover())
                            {
                                Vector3 assignedDest = VeteranAndTacticsPatches.GetCachedMoveEndpoint(h, ai, soldier, out _);
                                if (AiCore.VecDistSq(in assignedDest, in myPos) > 3.5f * 3.5f)
                                {
                                    h.Stance.NextLocalCoverSeekTime = now + 4.0f;
                                    ai.moveDirectlyToward_end = 0f;
                                    ai.UpdatePath();
                                }
                                else
                                {
                                    h.Stance.NextLocalCoverSeekTime = now + 2.0f;
                                }
                            }
                            else if (!inCapNow && !board.HasActiveThreat && !streetHazardActive &&
                                     !AiCore.IsBlindSmokePathHighRisk(h, myPos, effObjPos, now, false, h.Emergent.CachedDesperation >= 0.30f, rawHarmNow, out _))
                            {
                                h.Stance.NextLocalCoverSeekTime = now + 2.5f;
                                AiCore.MoveBotTowardPosition(ai, soldier, effObjPos, 1.5f, 3.0f);
                            }
                            else
                            {
                                h.Stance.NextLocalCoverSeekTime = now + 2.0f;
                            }
                        }
                    }
                    else if (effHasObjTask &&
                             ai.IsMoving() &&
                             (streetHazardActive || board.HasActiveThreat || ai.HasEnemyAndCanFireAtHim) &&
                             !soldier.IsOnCover() &&
                             !effInsideObjZone &&
                             now >= h.Stance.NextLocalCoverSeekTime &&
                             !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.UnstickSidestep && now < h.MoveOverride.ExpireTime) &&
                             AiCore.ResolveTargetDestination(h) != AiCore.CachedDestKind.CombatCover)
                    {
                        float interceptCooldown = streetHazardActive ? 2.5f : 3.0f;
                        SquadTask curTask = (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero) ? sq.currentTask : null;
                        bool hasCurTask = !ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero;
                        Vector3 objTarget = effObjPos;
                        if (!effIsStagingWaypoint &&
                            !hasActiveHumanLeader &&
                            hasCurTask &&
                            VeteranAndTacticsPatches.TryComputeSquadObjectiveSectorAnchor(sq, curTask, myPos, out Vector3 sectorTarget, out _, out _))
                        {
                            objTarget = sectorTarget;
                        }
                        Vector3 toObj = AiCore.Vec3(objTarget.x - myPos.x, 0f, objTarget.z - myPos.z);
                        float toObjSq = AiCore.VecSqrMag(in toObj);
                        Vector3 dir = toObjSq > 0.01f ? AiCore.VecScale(in toObj, 1f / MathF.Sqrt(toObjSq)) : board.ThreatDirection;
                        bool yieldToDetour = false;
                        if (AiCore.VecSqrMag(in dir) > 0.01f)
                        {
                            bool crossesWater = VeteranAndTacticsPatches.DoesStraightLineCrossDeepWater(myPos, objTarget);
                            float pathDivDeg = 0f;
                            if (ai.HasPath)
                            {
                                Vector3 flatAiDir = ai.dir;
                                flatAiDir.y = 0f;
                                if (AiCore.VecSqrMag(in flatAiDir) > 0.01f)
                                    pathDivDeg = AiCore.VecHorizAngle(in flatAiDir, in dir);
                            }
                            yieldToDetour = CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(
                                crossesWater,
                                pathDivDeg,
                                objTarget.y - myPos.y,
                                ai.HasPath);
                        }
                        if (!yieldToDetour)
                        {
                            float prevSeek = h.Stance.NextLocalCoverSeekTime;
                            VeteranAndTacticsPatches.EmergentRunBound(ai, soldier, sq, myPos, objTarget, dir, now, ref plan, shelterDir);
                            if (h.Stance.NextLocalCoverSeekTime <= prevSeek)
                                h.Stance.NextLocalCoverSeekTime = now + interceptCooldown;
                        }
                        else
                        {
                            h.Stance.NextLocalCoverSeekTime = now + interceptCooldown;
                        }
                    }
                    else if (!effHasObjTask)
                    {
                        actionRejected = true;
                    }
                    break;

                case EmergentEngine.EmergentActionId.HoldAndFight:
                default:
                    if (soldier.IsOnCover() &&
                        AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover &&
                        AiCore.IsCombatCoverIntact(h.CachedCover))
                    {
                        plan.LockUnitCoverChange = true;
                    }
                    if (effIsStagingWaypoint &&
                        !effHoldingWaypointRally &&
                        !effStagingCombatStall &&
                        soldier.IsOnCover() &&
                        AiCore.VecDistSq(in myPos, in effObjPos) > 9.0f * 9.0f)
                    {
                        plan.LockUnitCoverChange = false;
                        AiCore.MoveBotTowardPosition(ai, soldier, effObjPos, 1.5f, 2.6f);
                    }
                    if (AiCore.TryResolveVisibleTargetFast(ai, out IntPtr hfVisPtr, out _, out AiCore.VehicleFastHandles hfVehH, out _))
                    {
                        if (hfVehH != null &&
                            !hfVehH.IsAir &&
                            (board.SquadHasAntiTank || VeteranAndTacticsPatches.HasUsableAntiTankCapability(soldier)))
                        {
                            VeteranAndTacticsPatches.TryEmitVehicleContactCallout(
                                soldier,
                                sq,
                                hfVehH,
                                hfVehH.CachedPos,
                                now,
                                0.08f);
                        }
                    }

                    if (!soldier.IsOnCover() &&
                        now < h.Vision.UnderFireUntil &&
                        !AiCore.IsOnVehicleFast(soldier) &&
                        soldier.m_pose == SoldierPose.Idle &&
                        !ai.IsMoving() &&
                        AiCore.CanBotChangePoseAutonomously(h))
                    {
                        VeteranAndTacticsPatches.SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                    }

                    if (now >= h.Stance.NextLocalCoverSeekTime &&
                        !soldier.IsOnCover() &&
                        AiCore.GetRawVisibleTargetPtr(ai) == IntPtr.Zero &&
                        !ai.IsMoving() &&
                        !ai.HasPath &&
                        !ai.HasPathRequest &&
                        !ai.PathCalculationLocked &&
                        soldier.HasDestinationAssigned &&
                        !soldier.isBleeding &&
                        !soldier.isInHandsAnimation &&
                        !soldier.isInBodyAnimation)
                    {
                        Vector3 assignedDest = VeteranAndTacticsPatches.GetCachedMoveEndpoint(h, ai, soldier, out _);
                        if ((assignedDest - myPos).sqrMagnitude > 3.5f * 3.5f)
                        {
                            h.Stance.NextLocalCoverSeekTime = now + 4.0f;
                            ai.moveDirectlyToward_end = 0f;
                            ai.MoveDestination = assignedDest;
                            ai.UpdatePath();
                        }
                    }

                    if (!acousticBusy && !soldier.isBleeding && rawHarmNow < 0.20f)
                    {
                        if (board.AliveMemberCount <= 1)
                        {
                            VeteranAndTacticsPatches.EmergentRunBailedCrewOrLoneWolf(ai, soldier, sq, h.Ptr, h, ref board, ref plan, isOnBridge, suppression, dist, myPos, now);
                        }
                        else if (suppression < 15f && !isOnBridge &&
                                 VeteranAndTacticsPatches.EmergentTryCloseAcousticInvestigate(ai, soldier, h, sq, ref board, acousticBusy, suppression, VeteranAndTacticsPatches.GetPersonality(soldier), now))
                        {
                            if (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GoapAction && now < h.MoveOverride.ExpireTime)
                            {
                                plan.HasMoveOverride = true;
                                plan.MoveOverrideDest = h.MoveOverride.Dest;
                                plan.PlanExpireTime = Mathf.Max(plan.PlanExpireTime, h.MoveOverride.ExpireTime);
                            }
                        }
                        else if (suppression < 15f && !isOnBridge &&
                                 AiCore.GetRawVisibleTargetPtr(ai) == IntPtr.Zero)
                        {
                            VeteranAndTacticsPatches.EmergentTryDefenderPerimeterPatrol(ai, soldier, h, sq, myPos, now);
                        }
                    }
                    break;
            }

            if (actionRejected || plan.PlanExpireTime <= 0f)
            {
                h.Emergent.RejectedAction = dec.Step0;
                h.Emergent.RejectedActionUntil = now + 3.0f;
                h.Emergent.CurrentDecision.CommitUntil = 0f;
                h.Emergent.NextPlanTime = now + 0.15f;
                plan.PlanExpireTime = 0f;
            }
            else if (plan.PlanExpireTime < h.Emergent.CurrentDecision.CommitUntil)
            {
                h.Emergent.CurrentDecision.CommitUntil = plan.PlanExpireTime;
            }

            if (plan.HasMoveOverride && now < plan.PlanExpireTime)
                AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction, plan.MoveOverrideDest, plan.PlanExpireTime);
            else
                AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction);
        }

        // =====================================================================
        // Tier 1 Vehicle Crew Decision Helper (Armor-Relative Harm + Safe Repair)
        // =====================================================================
        public static bool TryEvaluateEmergentVehicleCrew(Vehicle veh, out bool allowBailout, out string reason)
        {
            allowBailout = false;
            reason = "stay_buttoned";
            if (veh == null || veh.Pointer == IntPtr.Zero || !AiCore.IsLocallyOwnedVehicle(veh))
                return false;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            Squad crewSq = null;
            Soldier commander = null;
            bool vehHasVisEnemy = false;
            bool vehSeesHeavyArmor = false;
            var seats = veh.seats;
            if (seats != null)
            {
                for (int i = 0; i < seats.Length; i++)
                {
                    Soldier u = seats[i]?.unitSet;
                    if (u != null && u.IsAlive)
                    {
                        if (commander == null) commander = u;
                        if (crewSq == null && u.joinedSquad != null) crewSq = u.joinedSquad;
                        SoldierAI uAi = u.aiController;
                        if (uAi != null &&
                            AiCore.TryResolveVisibleTargetFast(uAi, out IntPtr uVisPtr, out AiCore.SoldierFastHandles uSolH, out AiCore.VehicleFastHandles uVehH, out bool uNonUnit))
                        {
                            vehHasVisEnemy = true;
                            if (!vehSeesHeavyArmor)
                            {
                                Vehicle ev = null;
                                if (uVehH != null && uVehH.IsWheeledOrTank)
                                    ev = uVehH.Ref;
                                else if (uSolH == null && uNonUnit)
                                {
                                    Spottable uSpot = AiCore.GetCachedSpottableByPtr(uVisPtr);
                                    if (!ReferenceEquals(uSpot, null) && uSpot.IsWheeledVehicleOrTank())
                                        ev = uSpot.TryCast<Vehicle>();
                                }
                                if (ev != null && VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(ev) >= 20f)
                                    vehSeesHeavyArmor = true;
                            }
                        }
                    }
                }
            }

            // Single Tier 2 Human Authority Gate
            if (AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(crewSq) || AiCore.IsAnyHumanPlayerInsideVehicle(veh))
                return false;

            float now = Time.time;
            string fac = veh.GetVehicleFaction();
            int sideIdx = ResolveSideIndex(fac);
            float armorMm = VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(veh);
            bool isHeavy = armorMm >= 35f || (vh != null && vh.IsTank);
            bool isLight = !isHeavy && veh.IsWheeledVehicleOrTank();

            float hullDmg01 = AiCore.GetVehicleHullDamage01(veh);
            bool hullDoomed = AiCore.IsVehicleHullDoomed(veh, vh != null ? vh.Movable : null) || !veh.CanFight();
            Turret mainTurret = veh.MainTurretSeat != null ? veh.MainTurretSeat.connectedTurret : veh.GetMainTurret(false);
            bool hasWeaponSystem = mainTurret != null && mainTurret.WeaponsCount() > 0;
            bool vehAmmoEmpty = !veh.CanFight() || (hasWeaponSystem && !VeteranAndTacticsPatches.HasAnyEmplacementTurretAmmo(veh, mainTurret));
            Vector3 vPos = veh.transform != null ? veh.transform.position : Vector3.zero;
            VeteranAndTacticsPatches.SquadBlackboard crewBoard = default;
            bool hasCrewBoard = crewSq != null && crewSq.Pointer != IntPtr.Zero &&
                                VeteranAndTacticsPatches._squadBlackboards.TryGetValue(crewSq.Pointer, out crewBoard);
            bool boardThreatArmorNear = hasCrewBoard && crewBoard.HasActiveThreat && crewBoard.ThreatIsArmor &&
                                        (crewBoard.ThreatPosition - vPos).sqrMagnitude <= 90f * 90f;
            bool boardThreatVisibleRange = hasCrewBoard && crewBoard.HasActiveThreat &&
                                           (crewBoard.ThreatPosition - vPos).sqrMagnitude <= 220f * 220f;
            bool vehUncounterableArmor = (vehSeesHeavyArmor || boardThreatArmorNear) && (!isHeavy || vehAmmoEmpty);

            float projHarm = GetRing(sideIdx).EvaluateSpotProjectedHarm(
                vPos, vPos,
                crewSq != null ? PtrToKey(crewSq.Pointer) : 0L,
                true, isHeavy, isLight,
                EmergentEngine.EmergentTier.Individual,
                now, out _, out _, out _);

            float rawHarm = hullDoomed ? 0.98f : Mathf.Clamp01(hullDmg01 * (isHeavy ? 0.6f : 1.0f));
            bool smartRepairEnabled = ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair);
            bool needRepair = smartRepairEnabled && !hullDoomed && (hullDmg01 >= 0.35f);
            float vdt = (vh != null && vh.Emergent.LastSampleTime > 0f) ? Mathf.Max(0.01f, now - vh.Emergent.LastSampleTime) : 0.25f;
            if (vh != null) vh.Emergent.LastSampleTime = now;

            var inp = new EmergentEngine.EmergentInput
            {
                Now = now,
                MyPos = vPos,
                IsVehicle = true,
                IsHeavyArmor = isHeavy,
                IsLightArmor = isLight,
                HasRadioLink = true,
                HasVisibleEnemy = vehHasVisEnemy || boardThreatVisibleRange,
                AmmoEmpty = vehAmmoEmpty,
                UncounterableArmorClose = vehUncounterableArmor,
                HasObjectiveTask = crewSq != null && crewSq.currentTask != null,
                RawHarmNow = rawHarm,
                SmoothedHarmNow = vh != null ? (vh.Emergent.SmoothedHarmNow = EmergentEngine.SmoothHarmEnvelope(vh.Emergent.SmoothedHarmNow, rawHarm, vdt)) : rawHarm,
                ProjectedHarm = projHarm,
                HullBurningOrDoomed = hullDoomed,
                NeedsTrackOrEngineRepair = needRepair,
                CanHarmTarget = vehAmmoEmpty ? 0f : (vehHasVisEnemy ? 0.85f : 0.45f),
                PrereqBlockedUntil = vh != null ? vh.Emergent.RepairBlockedUntil : 0f,
                PrereqBlockedAction = (byte)EmergentEngine.EmergentActionId.VehicleFieldRepair,
                CurrentStep0 = (vh != null && vh.Emergent.HasDecision) ? vh.Emergent.CurrentDecision.Step0 : EmergentEngine.EmergentActionId.None
            };

            var facProfile = VeteranAndTacticsPatches.GetFactionCommandProfile(fac);
            var pers = commander != null ? VeteranAndTacticsPatches.GetPersonality(commander) : VeteranAndTacticsPatches.SoldierPersonality.None;
            var w = EmergentEngine.ComputeWeights(in facProfile, pers, commander != null ? VeteranAndTacticsPatches.GetVeterancy01(commander) : 0.3f, (uint)AiCore.GetDeterministicHash(veh.Pointer, 51), 0f, true);

            if (!EmergentEngine.EvaluateFastReflex(in inp, in w, now, out EmergentEngine.EmergentDecision dec))
            {
                EmergentEngine.EmergentDecision prev = vh != null ? vh.Emergent.CurrentDecision : default;
                dec = EmergentEngine.EvaluateDeliberative(in inp, in w, in prev, now);
            }

            if (vh != null)
            {
                vh.Emergent.HasDecision = true;
                vh.Emergent.CurrentDecision = dec;
                if (dec.UnsafePrereqRejected)
                {
                    _unsafeChainsRejectedCount++;
                    vh.Emergent.RepairBlockedUntil = now + 8.0f;
                }
            }

            if (dec.Step0 == EmergentEngine.EmergentActionId.VehicleFieldRepair && vh != null)
            {
                long crewSqKey = (crewSq != null && crewSq.Pointer != IntPtr.Zero) ? PtrToKey(crewSq.Pointer) : 0L;
                GetIntents(sideIdx).PostCanAid(EmergentEngine.IntentKind.CanAidScreenRepair, PtrToKey(veh.Pointer), PtrToKey(veh.Pointer), vPos, 2, 10.0f, now, crewSqKey);
            }

            allowBailout = dec.Step0 == EmergentEngine.EmergentActionId.VehicleBailout;
            reason = dec.Reason ?? "veh_eval";
            return true;
        }

        // =====================================================================
        // Tier 1 Air Mission Decision Helper (Emergent Bombing vs Intercept)
        // =====================================================================
        public static bool TryEvaluateEmergentAirDecision(
            AIPlane plane,
            Spottable bestEnemyAir,
            bool enemyAirIsBomber,
            float nearestEnemyAirDist,
            bool hasGroundTarget,
            float groundScore01,
            bool groundIsArmorOrCluster,
            bool hasAntiArmorCannons,
            out EmergentEngine.AirMissionDecision dec)
        {
            dec = default;
            if (plane == null || plane.veh == null || plane.veh.Pointer == IntPtr.Zero)
                return false;

            AiCore.VehicleFastHandles planeVh = AiCore.GetOrCreateVehicleHandles(plane.veh);
            string myFac = VeteranAndTacticsPatches.GetVehicleCrewFaction(plane.veh);
            if (string.IsNullOrEmpty(myFac))
                return false;

            Soldier pilot = null;
            var seats = plane.veh.seats;
            if (seats != null)
            {
                for (int i = 0; i < seats.Length; i++)
                {
                    Soldier u = seats[i]?.unitSet;
                    if (u != null && u.IsAlive)
                    {
                        pilot = u;
                        break;
                    }
                }
            }

            float now = Time.time;
            bool underFireByAir = false;
            bool underFireByGround = false;
            if (planeVh != null && now < planeVh.UnderFireUntil && AiCore.IsValidAliveSpottable(planeVh.UnderFireAttacker))
            {
                if (planeVh.UnderFireAttacker.IsAirVehicle())
                    underFireByAir = true;
                else
                    underFireByGround = true;
            }

            int sideIdx = ResolveSideIndex(myFac);
            bool friendlyUnderThreat = (sideIdx == 0 ? _lastPulseS0Heat : _lastPulseS1Heat) >= 0.35f ||
                                       (sideIdx == 0 ? _lastPulseS0Balk : _lastPulseS1Balk) > 0;

            var airInp = new EmergentEngine.AirMissionInput
            {
                IsBomber = plane.veh.planeType == PlaneType.Bomber,
                HasBombs = plane.HasBombsToDeliver(),
                HasPilotGunAmmo = plane.PilotGunHasAnyAmmo(),
                HasAntiArmorCannons = hasAntiArmorCannons,
                UnderFireByAir = underFireByAir,
                UnderFireByGround = underFireByGround,
                HasEnemyAir = bestEnemyAir != null && bestEnemyAir.Pointer != IntPtr.Zero,
                EnemyAirIsBomber = enemyAirIsBomber,
                HasGroundTarget = hasGroundTarget,
                GroundTargetIsArmorOrCluster = groundIsArmorOrCluster,
                FriendlyGroundUnderThreat = friendlyUnderThreat,
                Damage01 = AiCore.GetVehicleHullDamage01(plane.veh),
                NearestEnemyAirDist = nearestEnemyAirDist,
                BestGroundTargetScore01 = Mathf.Clamp01(groundScore01),
                AltitudeAgl = plane.transform != null ? plane.transform.position.y : 200f
            };

            var facProfile = VeteranAndTacticsPatches.GetFactionCommandProfile(myFac);
            var pers = pilot != null
                ? VeteranAndTacticsPatches.GetPersonality(pilot)
                : VeteranAndTacticsPatches.SoldierPersonality.Pilot_Ace;
            float vet01 = pilot != null ? VeteranAndTacticsPatches.GetVeterancy01(pilot) : 0.35f;
            var w = EmergentEngine.ComputeWeights(in facProfile, pers, vet01, (uint)AiCore.GetDeterministicHash(plane.veh.Pointer, 61), 0f, isLeader: true);

            dec = EmergentEngine.EvaluateAirMission(in airInp, in w);
            if (dec.Action == EmergentEngine.AirActionId.AttackGround)
                _airGroundRunsCount++;
            else if (dec.Action == EmergentEngine.AirActionId.InterceptAir)
                _airInterceptsCount++;
            return true;
        }

        // =====================================================================
        // Tier 2 & Tier 3 Command Net Coordinator (SL Approve/Balk + 13 Net Levers + MIA)
        // =====================================================================
        private static readonly int[] _netSideActive = new int[2];
        private static readonly int[] _netSideBalking = new int[2];
        private static readonly int[] _netSideMia = new int[2];
        private static readonly float[] _netSideHeat = new float[2];
        private static readonly float[] _netSidePeakHeat = new float[2];
        private static readonly float[] _netSideHotHeatSum = new float[2];
        private static readonly int[] _netSideHotSquads = new int[2];
        private static readonly float[] _netSideRelief = new float[2];
        private static readonly float[] _netSideMinTickets = new float[2];
        private static readonly float[] _netSideMaxDefCap = new float[2];
        private static readonly bool[] _netSideCollapsingCap = new bool[2];
        private static readonly bool[] _netSideArmorBlock = new bool[2];
        private static readonly bool[] _netSideHasAt = new bool[2];
        private static readonly bool[] _netSideHasFlankOpen = new bool[2];
        private static readonly bool[] _netSideTankNeedsScreen = new bool[2];
        private static readonly string[] _netSideFaction = new string[2];
        private static readonly Vector3[] _netSideLastMiaPos = new Vector3[2];
        private static readonly bool[] _netSideHasMiaPos = new bool[2];
        private static readonly bool[] _netSideHasArty = new bool[2];
        private static readonly bool[] _netSideHasTank = new bool[2];
        private static readonly bool[] _netSideHasPlane = new bool[2];
        private static readonly float[] _netSideFrontlineHeat = new float[2];

        public static void RunEmergentCommandNetTick(float now)
        {
            if (now < _nextNetTickTime)
                return;
            _nextNetTickTime = now + 0.85f;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount < 1)
                return;

            VeteranAndTacticsPatches.EmergentRefreshArtilleryZones(now);

            int[] sideActive = _netSideActive;
            int[] sideBalking = _netSideBalking;
            int[] sideMia = _netSideMia;
            float[] sideHeat = _netSideHeat;
            float[] sidePeakHeat = _netSidePeakHeat;
            float[] sideHotHeatSum = _netSideHotHeatSum;
            int[] sideHotSquads = _netSideHotSquads;
            float[] sideRelief = _netSideRelief;
            float[] sideMinTickets = _netSideMinTickets;
            float[] sideMaxDefCap = _netSideMaxDefCap;
            bool[] sideCollapsingCap = _netSideCollapsingCap;
            bool[] sideArmorBlock = _netSideArmorBlock;
            bool[] sideHasAt = _netSideHasAt;
            bool[] sideHasFlankOpen = _netSideHasFlankOpen;
            bool[] sideTankNeedsScreen = _netSideTankNeedsScreen;
            string[] sideFaction = _netSideFaction;
            Array.Clear(sideActive, 0, 2);
            Array.Clear(sideBalking, 0, 2);
            Array.Clear(sideMia, 0, 2);
            Array.Clear(sideHeat, 0, 2);
            Array.Clear(sidePeakHeat, 0, 2);
            Array.Clear(sideHotHeatSum, 0, 2);
            Array.Clear(sideHotSquads, 0, 2);
            Array.Clear(sideRelief, 0, 2);
            sideMinTickets[0] = 1f;
            sideMinTickets[1] = 1f;
            Array.Clear(sideMaxDefCap, 0, 2);
            Array.Clear(sideCollapsingCap, 0, 2);
            Array.Clear(sideArmorBlock, 0, 2);
            Array.Clear(sideHasAt, 0, 2);
            Array.Clear(sideHasFlankOpen, 0, 2);
            Array.Clear(sideTankNeedsScreen, 0, 2);
            sideFaction[0] = null;
            sideFaction[1] = null;
            bool issuedSquadCoverOrderThisTick = AiCore.IsFrameSpike(0.032f);

            _reusableConnectedInfSquads.Clear();
            _reusableActiveVehAnvils.Clear();
            int squadBoardRefreshBudget = 6;

            var squads = AiCore.WorldSquads;
            _seenAliveSquadPtrs.Clear();
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref squads[i];
                Squad sq = sqSnap.Ref;
                if (sq == null || sq.Pointer == IntPtr.Zero || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                int sIdx = ResolveSideIndex(sqSnap.Faction);
                sideFaction[sIdx] = sqSnap.Faction;
                EmergentEngine.DangerStampRing ring = GetRing(sIdx);
                long sqId = PtrToKey(sq.Pointer);

                _squadHeartbeats.TryGetValue(sq.Pointer, out SquadHeartbeatState hb);

                if (!sqSnap.LeaderIsAlive)
                {
                    // Check MIA Comms Heartbeat Timeout under Radio Fog-of-War!
                    bool radioIntelEnabled = VisionConfig.EnableRadiomanIntelNet != null && VisionConfig.EnableRadiomanIntelNet.Value;
                    if (radioIntelEnabled && hb.HadRadioLink && !hb.MiaStamped && hb.LastHeartbeatTime > 0f && (now - hb.LastHeartbeatTime) >= 18.0f)
                    {
                        hb.MiaStamped = true;
                        ring.StampMiaCommsTimeout(hb.LastKnownPos, sqId, 0.78f, now);
                        _squadHeartbeats[sq.Pointer] = hb;
                        _miaTimeoutsCount++;
                        sideMia[sIdx]++;
                        if (VisionConfig.EnableEmergentDebugTelemetry.Value)
                        {
                            AiCore.EnqueueAsyncLog(false, $"[HARMMIA] Side={sIdx} squad '{sq.squadName}' silent >18s; stamped MIA Harm @ {hb.LastKnownPos:F0}");
                        }
                    }
                    continue;
                }

                _seenAliveSquadPtrs.Add(sq.Pointer);
                sideActive[sIdx]++;
                Soldier leader = sqSnap.Leader;
                bool isHumanSq = sqSnap.IsPlayerInSquad || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(sq);

                hb.LastHeartbeatTime = now;
                hb.LastKnownPos = sqSnap.RefPos;
                hb.Faction = sqSnap.Faction;
                hb.HadRadioLink = sqSnap.HasRadioOrRelay || hb.HadRadioLink;
                hb.MiaStamped = false;

                float laneHarm = ring.EvaluateSpotProjectedHarm(
                    sqSnap.RefPos, sqSnap.RefPos, sqId,
                    sqSnap.HasRadioOrRelay,
                    sqSnap.IsVehicleCrew, false,
                    EmergentEngine.EmergentTier.SquadCrew,
                    now, out _, out float sqRelief, out _);
                sideHeat[sIdx] += laneHarm;
                if (laneHarm > sidePeakHeat[sIdx])
                    sidePeakHeat[sIdx] = laneHarm;
                if (laneHarm >= 0.22f)
                {
                    sideHotHeatSum[sIdx] += laneHarm;
                    sideHotSquads[sIdx]++;
                }
                sideRelief[sIdx] += sqRelief;

                if (isHumanSq || !AiCore.IsLocallyOwnedBot(leader))
                {
                    if (sqSnap.IsVehicleCrew && !sqSnap.RefOnPlane && sqSnap.HasRadioOrRelay)
                    {
                        VeteranAndTacticsPatches.SquadBlackboard vehBoard = VeteranAndTacticsPatches.GetSquadBlackboardBudgeted(sq, leader, now, ref squadBoardRefreshBudget);
                        if (vehBoard.HasActiveThreat)
                            _reusableActiveVehAnvils.Add(sq);
                    }
                    _squadHeartbeats[sq.Pointer] = hb;
                    continue;
                }

                // Evaluate Tier 2 SL Approve / Balk Pushback
                VeteranAndTacticsPatches.SquadBlackboard board = VeteranAndTacticsPatches.GetSquadBlackboardBudgeted(sq, leader, now, ref squadBoardRefreshBudget);
                if (sqSnap.RefOnPlane || board.NextRefreshTime <= 0f)
                {
                    _squadHeartbeats[sq.Pointer] = hb;
                    continue;
                }
                if (board.SquadHasAntiTank)
                    sideHasAt[sIdx] = true;
                if (AiCore.IsUnityAlive(board.FlankLeftCover) || AiCore.IsUnityAlive(board.FlankRightCover))
                    sideHasFlankOpen[sIdx] = true;
                if (sqSnap.IsVehicleCrew && !sqSnap.RefOnPlane && sqSnap.HasRadioOrRelay && board.HasActiveThreat)
                {
                    _reusableActiveVehAnvils.Add(sq);
                }
                else if (!sqSnap.IsVehicleCrew && !sqSnap.RefOnPlane && sqSnap.HasRadioOrRelay)
                {
                    _reusableConnectedInfSquads.Add(sq);
                }

                if (board.TicketRatio01 < sideMinTickets[sIdx])
                    sideMinTickets[sIdx] = board.TicketRatio01;
                if (board.IsDefendingObjective && board.HasActiveObjectiveTask)
                {
                    if (board.ObjectiveCaptureProgress > sideMaxDefCap[sIdx])
                        sideMaxDefCap[sIdx] = board.ObjectiveCaptureProgress;
                    if (board.ObjectiveCaptureProgress >= 0.60f)
                        sideCollapsingCap[sIdx] = true;
                }
                var prof = VeteranAndTacticsPatches.GetFactionCommandProfile(sqSnap.Faction);
                var pers = VeteranAndTacticsPatches.GetPersonality(leader);

                Vehicle sqVeh = null;
                if (AiCore.IsUnityAlive(leader))
                {
                    sqVeh = AiCore.IsOnVehicleFast(leader) ? leader.GetCurrentVehicle() : leader.VehicleToOperate();
                }
                if (!AiCore.IsUnityAlive(sqVeh) && sq.units != null)
                {
                    var sqUnits = sq.units;
                    for (int ui = 0; ui < sqUnits.Count; ui++)
                    {
                        Soldier u = sqUnits[ui];
                        if (!AiCore.IsUnityAlive(u) || !AiCore.IsAliveFast(u))
                            continue;
                        Vehicle candVeh = AiCore.IsOnVehicleFast(u) ? u.GetCurrentVehicle() : u.VehicleToOperate();
                        if (AiCore.IsUnityAlive(candVeh))
                        {
                            sqVeh = candVeh;
                            break;
                        }
                    }
                }
                bool operatingCombatGroundVeh = AiCore.IsUnityAlive(sqVeh) &&
                                                !sqVeh.IsAirVehicle() &&
                                                !sqVeh.IsStatic() &&
                                                !sqVeh.IsTransportVehicle();
                bool effectiveIsVehicleCrew = sqSnap.IsVehicleCrew || operatingCombatGroundVeh;
                bool vehCanFight = false;
                if (effectiveIsVehicleCrew && AiCore.IsUnityAlive(sqVeh))
                {
                    bool vehIntact = !sqVeh.IsCoverDestroyed() && !sqVeh.IsDisabled();
                    vehCanFight = sqVeh.CanFight() || (vehIntact && (sq.SomeoneIsRepairing() || !sqSnap.LeaderOnVehicle));
                }

                bool tacticalRetreatsOn = ModCompat.IsEnabled(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup);
                float t2ThreatDist = board.HasActiveThreat ? AiCore.VecDist(in sqSnap.RefPos, in board.ThreatPosition) : 999f;
                bool t2AmphibBeachInvader = !board.IsDefendingObjective && AiCore.IsAmphibiousBeachheadInvader(sqSnap.Faction, sqSnap.RefPos);
                bool t2ArmorUrgent = board.ThreatIsArmor && !board.SquadHasAntiTank && board.HasActiveThreat && t2ThreatDist <= 48f;
                var t2Inp = new EmergentEngine.Tier2SquadInput
                {
                    Now = now,
                    AliveMembers = AiCore.MaxInt(board.AliveMemberCount, sqSnap.UnitCount),
                    AvgSquadHarm = laneHarm,
                    ProjectedLaneHarm = laneHarm,
                    DecayedRecentDeaths = board.DecayedRecentDeaths,
                    EnemyRelief = sqRelief,
                    ObjectiveDist = board.HasActiveObjectiveTask ? AiCore.VecDist(in sqSnap.RefPos, in board.ObjectivePosition) : 0f,
                    ObjectiveUrgency = board.HasActiveObjectiveTask ? AiCore.Clamp01(0.45f + board.ObjectiveCaptureProgress * 0.55f) : 0.25f,
                    HasActiveThreat = board.HasActiveThreat,
                    ThreatDist = t2ThreatDist,
                    ThreatIsArmor = board.ThreatIsArmor,
                    SquadHasAT = board.SquadHasAntiTank,
                    SquadHasSmoke = board.SquadHasSmokeAvailable,
                    SquadOutOfAmmo = board.SquadOutOfAmmo,
                    AllySquadPinning = board.IsThreatBeingPinned(now),
                    FlankCoverAvailable = board.FlankLeftCover != null || board.FlankRightCover != null,
                    HasIntactRadio = board.IsConnectedToRadioNet,
                    IsVehicleCrew = effectiveIsVehicleCrew,
                    VehicleCanFight = vehCanFight,
                    IsDefendingObjective = board.IsDefendingObjective,
                    ObjectiveTickingAgainstUs = board.IsObjectiveTickingAgainstUs(now),
                    LeaderIsSpearhead = pers == VeteranAndTacticsPatches.SoldierPersonality.Leader_Spearhead,
                    IsGyokusaiOrFinalStand = VeteranAndTacticsPatches.IsTrueCoordinatedGyokusaiOrBanzaiCondition(in prof, sq, in board),
                    SuppressTacticalRetreats = Logic.CoverAndStancePolicy.ShouldSuppressRearwardFallback(
                        tacticalRetreatsOn,
                        t2AmphibBeachInvader,
                        t2ArmorUrgent),
                    SectorDesperationBias = sIdx == 0 ? _side0Desperation : _side1Desperation
                };

                if (board.HasActiveThreat)
                    hb.LastThreatSeenTime = now;
                bool hadRecentThreat = board.HasActiveThreat || (hb.LastThreatSeenTime > 0f && (now - hb.LastThreatSeenTime) <= 4.0f);
                EmergentEngine.Tier2SquadDirective prevDir = hb.Directive;
                var t2Cand = EmergentEngine.EvaluateTier2Squad(in t2Inp, in prof);
                var t2Dec = EmergentEngine.ApplyTier2DirectiveHysteresis(
                    hb.Directive,
                    hb.DirectiveCommitUntil,
                    hadRecentThreat,
                    in t2Cand,
                    in t2Inp,
                    in prof,
                    now,
                    out float nextDirCommit);
                hb.DirectiveCommitUntil = nextDirCommit;
                hb.Directive = t2Dec.Directive;
                hb.BalkReason = t2Dec.BalkReason;
                hb.SectorDesperationBias = t2Inp.SectorDesperationBias;

                bool prevHoldDir = prevDir == EmergentEngine.Tier2SquadDirective.BalkNeedSupport ||
                                   prevDir == EmergentEngine.Tier2SquadDirective.LocalFallback ||
                                   prevDir == EmergentEngine.Tier2SquadDirective.AnvilPin;
                bool newHoldDir = t2Dec.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport ||
                                  t2Dec.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback ||
                                  t2Dec.Directive == EmergentEngine.Tier2SquadDirective.AnvilPin;
                bool isGarrisonedSq = VeteranAndTacticsPatches._garrisonAssignedObjectiveBySquad.ContainsKey(sq.Pointer);
                if (CombatAndSupportPolicy.ShouldReleaseStaleMidfieldHoldOrder(
                        isAiSquad: !sqSnap.IsPlayerInSquad,
                        isDefendingObjective: board.IsDefendingObjective,
                        isGarrisoned: isGarrisonedSq,
                        isOrderDefend: sq.order == Order.defend,
                        hadRecentThreat: hadRecentThreat,
                        prevDirectiveWasHoldOrFallback: prevHoldDir,
                        newDirectiveIsHoldOrFallback: newHoldDir,
                        hasActiveTask: board.HasActiveObjectiveTask,
                        distToTaskMeters: t2Inp.ObjectiveDist) &&
                    !sq.InChargeTime() &&
                    !VeteranAndTacticsPatches.IsSquadActivelyRetreating(sq.Pointer, now) &&
                    (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.40f)))
                {
                    try
                    {
                        if (sq.timed_order_end > now)
                            sq.timed_order_end = 0f;
                        sq.Leader_OrderAttackCurrentTask(leader);
                    }
                    catch { }
                }

                if (t2Dec.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport ||
                    (t2Dec.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback &&
                     t2Dec.BalkReason == EmergentEngine.Tier2BalkReason.BlockedByArmor))
                {
                    if (!hb.BalkActive)
                    {
                        _tier2BalksCount++;
                        BotActionTrace.RecordEvent(leader, BotTraceEventKind.Tier2Balk, t2Dec.BalkReason.ToString(), t2Inp.ThreatDist);
                    }
                    hb.BalkActive = true;
                    sideBalking[sIdx]++;
                    if (t2Dec.BalkReason == EmergentEngine.Tier2BalkReason.BlockedByArmor)
                        sideArmorBlock[sIdx] = true;
                    if (t2Dec.RequestArmorOrArty && sqSnap.HasRadioOrRelay)
                        VeteranAndTacticsPatches.EmergentTriggerRadioSupport(sq, leader);
                }
                else
                {
                    hb.BalkActive = false;
                }

                // Sync Tier 2 Directive onto SquadBlackboard so spectator overlays & Hammer/Anvil stay unified
                float netOrderUntil = Mathf.Max(hb.DirectiveCommitUntil, now + 10.0f);
                if (t2Dec.Directive == EmergentEngine.Tier2SquadDirective.HammerFlank)
                {
                    board.NetDirective = VeteranAndTacticsPatches.SquadNetDirective.Hammer_WideFlankEnvelopment;
                    board.NetDirectiveExpireTime = netOrderUntil;
                    if (board.HasActiveThreat) board.NetDirectiveTargetPos = board.ThreatPosition;
                    else if (board.HasActiveObjectiveTask) board.NetDirectiveTargetPos = board.ObjectivePosition;
                }
                else if (t2Dec.Directive == EmergentEngine.Tier2SquadDirective.AnvilPin)
                {
                    board.NetDirective = VeteranAndTacticsPatches.SquadNetDirective.Anvil_PinAndCallSupport;
                    board.NetDirectiveExpireTime = netOrderUntil;
                    if (board.HasActiveThreat) board.NetDirectiveTargetPos = board.ThreatPosition;
                }
                else if (t2Dec.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback)
                {
                    board.NetDirective = VeteranAndTacticsPatches.SquadNetDirective.Regroup_SectorWithdrawal;
                    board.NetDirectiveExpireTime = netOrderUntil;
                }
                else if (board.IsConnectedToRadioNet)
                {
                    board.NetDirective = VeteranAndTacticsPatches.SquadNetDirective.Connected_StandardObjective;
                    board.NetDirectiveExpireTime = 0f;
                }

                if (!effectiveIsVehicleCrew && !sqSnap.RefOnPlane && !sqSnap.LeaderOnVehicle)
                {
                    EmergentEngine.Tier3NetLever activeT3Lever = sIdx == 0 ? _lastSide0Lever : _lastSide1Lever;
                    VeteranAndTacticsPatches.ExecuteEmergentSquadLeaderOrders(
                        sq,
                        leader,
                        ref board,
                        t2Dec.Directive,
                        activeT3Lever,
                        now,
                        ref issuedSquadCoverOrderThisTick);
                }
                else
                {
                    VeteranAndTacticsPatches.EmergentCheckChargeAbort(sq, leader, ref board, now);
                }
                VeteranAndTacticsPatches._squadBlackboards[sq.Pointer] = board;
                _squadHeartbeats[sq.Pointer] = hb;
            }

            // Detect whether any engaged ground tank/vehicle anvil lacks close infantry screening (<= 55m)
            for (int v = 0; v < _reusableActiveVehAnvils.Count; v++)
            {
                Squad vehSq = _reusableActiveVehAnvils[v];
                if (vehSq == null || ReferenceEquals(vehSq.Leader, null) || !AiCore.IsUnityAlive(vehSq.Leader) || !AiCore.IsUnityAlive(vehSq.Leader.transform) || string.IsNullOrEmpty(vehSq.Leader.faction))
                    continue;
                int vs = ResolveSideIndex(vehSq.Leader.faction);
                if (sideTankNeedsScreen[vs])
                    continue;

                Vector3 vPos = AiCore.FastGetPosition(vehSq.Leader.transform);
                bool hasCloseInf = false;
                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot infSnap = ref squads[s];
                    if (!infSnap.LeaderIsAlive || infSnap.IsVehicleCrew || infSnap.RefOnPlane || string.IsNullOrEmpty(infSnap.Faction))
                        continue;
                    if (!AiCore.AreSameSideFactions(vehSq.Leader.faction, infSnap.Faction))
                        continue;
                    if (AiCore.VecDistSq(in infSnap.RefPos, in vPos) <= 55.0f * 55.0f)
                    {
                        hasCloseInf = true;
                        break;
                    }
                }
                if (!hasCloseInf)
                    sideTankNeedsScreen[vs] = true;
            }

            // Check wiped squads that dropped out of WorldSquads for MIA comms timeout (>18s silent) & prune old (>120s) entries
            Vector3[] sideLastMiaPos = _netSideLastMiaPos;
            bool[] sideHasMiaPos = _netSideHasMiaPos;
            sideLastMiaPos[0] = AiCore.VecZero;
            sideLastMiaPos[1] = AiCore.VecZero;
            sideHasMiaPos[0] = false;
            sideHasMiaPos[1] = false;
            if (_squadHeartbeats.Count > 0)
            {
                _miaCheckKeyBuffer.Clear();
                foreach (var kv in _squadHeartbeats)
                    _miaCheckKeyBuffer.Add(kv.Key);
                for (int k = 0; k < _miaCheckKeyBuffer.Count; k++)
                {
                    IntPtr sqPtr = _miaCheckKeyBuffer[k];
                    if (_seenAliveSquadPtrs.Contains(sqPtr) || !_squadHeartbeats.TryGetValue(sqPtr, out SquadHeartbeatState hb))
                        continue;
                    if (hb.LastHeartbeatTime > 0f && (now - hb.LastHeartbeatTime) > 120.0f)
                    {
                        _squadHeartbeats.Remove(sqPtr);
                        continue;
                    }
                    bool radioIntelEnabled = VisionConfig.EnableRadiomanIntelNet != null && VisionConfig.EnableRadiomanIntelNet.Value;
                    if (radioIntelEnabled && hb.HadRadioLink && !hb.MiaStamped && hb.LastHeartbeatTime > 0f && (now - hb.LastHeartbeatTime) >= 18.0f && !string.IsNullOrEmpty(hb.Faction))
                    {
                        int sIdx = ResolveSideIndex(hb.Faction);
                        GetRing(sIdx).StampMiaCommsTimeout(hb.LastKnownPos, PtrToKey(sqPtr), 0.78f, now);
                        hb.MiaStamped = true;
                        _squadHeartbeats[sqPtr] = hb;
                        _miaTimeoutsCount++;
                        sideMia[sIdx]++;
                        sideLastMiaPos[sIdx] = hb.LastKnownPos;
                        sideHasMiaPos[sIdx] = true;
                        if (VisionConfig.EnableEmergentDebugTelemetry.Value)
                        {
                            AiCore.EnqueueAsyncLog(false, $"[HARMMIA] Side={sIdx} wiped squad 0x{sqPtr.ToInt64():X} silent >18s; stamped MIA Harm @ {hb.LastKnownPos:F0}");
                        }
                    }
                }
            }

            // Detect live artillery/tanks/aircraft from WorldSoldiers mounted crews (zero-alloc)
            bool[] sideHasArty = _netSideHasArty;
            bool[] sideHasTank = _netSideHasTank;
            bool[] sideHasPlane = _netSideHasPlane;
            Array.Clear(sideHasArty, 0, 2);
            Array.Clear(sideHasTank, 0, 2);
            Array.Clear(sideHasPlane, 0, 2);
            int solCount = AiCore.WorldSoldierCount;
            var worldSoldiers = AiCore.WorldSoldiers;
            for (int si = 0; si < solCount; si++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref worldSoldiers[si];
                if (!sSnap.IsOnVehicle || ReferenceEquals(sSnap.Ref, null) || string.IsNullOrEmpty(sSnap.Faction))
                    continue;
                int vs = ResolveSideIndex(sSnap.Faction);
                Vehicle v = sSnap.Ref.GetCurrentVehicle();
                if (!AiCore.IsUnityAlive(v) || v.IsDisabled() || v.IsCoverDestroyed())
                    continue;
                if (v.IsAirVehicle())
                {
                    sideHasPlane[vs] = true;
                }
                else if (!v.IsStatic())
                {
                    if (!sideHasTank[vs] && VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(v) >= 20f)
                        sideHasTank[vs] = true;
                }
                if (!sideHasArty[vs])
                {
                    Turret mt = v.GetMainTurret(false);
                    if (AiCore.IsUnityAlive(mt) &&
                        (mt.IsUpIndirectFire() ||
                         VeteranAndTacticsPatches.IsIndirectArtilleryVehicle(v, null, mt) ||
                         (v.IsStatic() && mt.GetCaliber() >= 60.0f)))
                    {
                        sideHasArty[vs] = true;
                    }
                }
            }

            // Evaluate Tier 3 Net per side (Frontline Peak/Hot Heat prevents rear-squad dilution!)
            float[] sideFrontlineHeat = _netSideFrontlineHeat;
            sideFrontlineHeat[0] = 0f;
            sideFrontlineHeat[1] = 0f;
            for (int sIdx = 0; sIdx < 2; sIdx++)
            {
                if (sideActive[sIdx] <= 0 || string.IsNullOrEmpty(sideFaction[sIdx]))
                    continue;

                var prof = VeteranAndTacticsPatches.GetFactionCommandProfile(sideFaction[sIdx]);
                float rawFrontlineHeat = sideHotSquads[sIdx] > 0
                    ? AiCore.Clamp01(AiCore.Max(sidePeakHeat[sIdx] * 0.72f, (sideHotHeatSum[sIdx] / sideHotSquads[sIdx]) * 0.85f))
                    : AiCore.Clamp01(sideHeat[sIdx] / AiCore.MaxInt(1, sideActive[sIdx]));
                float frontlineHeat = _sideSmoothedHeat[sIdx] <= 0f
                    ? rawFrontlineHeat
                    : Mathf.Lerp(_sideSmoothedHeat[sIdx], rawFrontlineHeat, 0.25f);
                _sideSmoothedHeat[sIdx] = frontlineHeat;
                sideFrontlineHeat[sIdx] = frontlineHeat;
                float avgRelief = AiCore.Clamp01(sideRelief[sIdx] / AiCore.MaxInt(1, sideActive[sIdx]));

                var t3Inp = new EmergentEngine.Tier3NetInput
                {
                    Now = now,
                    ActiveSquads = sideActive[sIdx],
                    BalkingSquads = sideBalking[sIdx],
                    MiaSilentTimeouts = sideMia[sIdx],
                    LaneHarmHeat = frontlineHeat,
                    EnemyRelief = avgRelief,
                    TicketRatio01 = sideMinTickets[sIdx],
                    CriticalObjectiveThreat01 = AiCore.Max(sideMaxDefCap[sIdx], sideBalking[sIdx] > 0 ? 0.55f : 0.25f),
                    SmokeAvailable = sideBalking[sIdx] > 0 || frontlineHeat >= 0.42f,
                    ArtilleryAvailable = sideHasArty[sIdx],
                    TanksAvailable = sideHasTank[sIdx],
                    CasAvailable = sideHasPlane[sIdx],
                    AtAssetsAvailable = sideHasAt[sIdx],
                    InfantryBlockedByArmor = sideArmorBlock[sIdx],
                    TankNeedsInfantryScreen = sideTankNeedsScreen[sIdx],
                    AlternativeFlankOpen = sideHasFlankOpen[sIdx] || sideActive[sIdx] >= 2,
                    FreshSpawnNeedsStaging = frontlineHeat >= 0.45f,
                    HasCollapsingFriendlyCap = sideCollapsingCap[sIdx],
                    HasShreddedEncircledSquad = sideBalking[sIdx] >= 2
                };

                EmergentEngine.Tier3NetLever prevLev = sIdx == 0 ? _lastSide0Lever : _lastSide1Lever;
                var t3Dec = EmergentEngine.EvaluateTier3NetWithHysteresis(
                    in t3Inp,
                    in prof,
                    prevLev,
                    _sideLeverCommitUntil[sIdx],
                    now,
                    out float nextLeverCommit);
                _sideLeverCommitUntil[sIdx] = nextLeverCommit;
                if (sIdx == 0) _side0Desperation = t3Dec.SectorDesperationBias;
                else _side1Desperation = t3Dec.SectorDesperationBias;

                if (t3Dec.PrimaryLever != prevLev)
                {
                    if (sIdx == 0) _lastSide0Lever = t3Dec.PrimaryLever;
                    else _lastSide1Lever = t3Dec.PrimaryLever;
                    _tier3LeversCount++;
                    BotActionTrace.RecordTier3Lever(
                        sIdx,
                        sideFaction[sIdx],
                        t3Dec.PrimaryLever,
                        t3Dec.Reason,
                        t3Dec.NetHarm,
                        t3Dec.NetWin,
                        sideBalking[sIdx],
                        sideMia[sIdx],
                        t3Dec.SectorDesperationBias,
                        now);
                    if (VisionConfig.EnableEmergentDebugTelemetry.Value)
                    {
                        AiCore.EnqueueAsyncLog(false, $"[HARMT3] Side={sIdx}({sideFaction[sIdx]}) Lever={t3Dec.PrimaryLever} ({t3Dec.Reason}) NetH={t3Dec.NetHarm:F2} NetW={t3Dec.NetWin:F2} Balk={sideBalking[sIdx]} MIA={sideMia[sIdx]} Desp={t3Dec.SectorDesperationBias:F2}");
                    }
                    VeteranAndTacticsPatches.NotifyPlayerSquadLeaderOfTier3Shift(sideFaction[sIdx], t3Dec.PrimaryLever, sideLastMiaPos[sIdx], sideHasMiaPos[sIdx], now);
                }
            }

            VeteranAndTacticsPatches.ExecuteEmergentTeamNetManeuvers(
                _reusableConnectedInfSquads,
                _reusableActiveVehAnvils,
                _lastSide0Lever,
                _lastSide1Lever,
                now,
                ref issuedSquadCoverOrderThisTick);
            _reusableConnectedInfSquads.Clear();
            _reusableActiveVehAnvils.Clear();

            _lastPulseS0Act = sideActive[0];
            _lastPulseS1Act = sideActive[1];
            _lastPulseS0Tkt = sideMinTickets[0];
            _lastPulseS1Tkt = sideMinTickets[1];
            _lastPulseS0Balk = sideBalking[0];
            _lastPulseS1Balk = sideBalking[1];
            _lastPulseS0Mia = sideMia[0];
            _lastPulseS1Mia = sideMia[1];
            _lastPulseS0Heat = sideFrontlineHeat[0];
            _lastPulseS1Heat = sideFrontlineHeat[1];

            if ((sideActive[0] + sideActive[1]) > 0 && now >= _nextMatchPulseTime)
            {
                _nextMatchPulseTime = now + 60.0f;
                BotActionTrace.RecordMatchPulse(
                    "60s",
                    _lastPulseS0Act,
                    _lastPulseS1Act,
                    _lastPulseS0Tkt,
                    _lastPulseS1Tkt,
                    _lastPulseS0Balk,
                    _lastPulseS1Balk,
                    _lastPulseS0Mia,
                    _lastPulseS1Mia,
                    _lastPulseS0Heat,
                    _lastPulseS1Heat,
                    _lastSide0Lever,
                    _lastSide1Lever,
                    _totalT1Decisions,
                    _thrashWatchdogCount,
                    now);
            }
        }

        private static float _nextHumanShadowSampleTime;
        private static Vector3 _lastHumanShadowPos;
        private static float _lastHumanShadowPosTime;
        private static float _humanSmoothedHarm;
        private static EmergentEngine.EmergentDecision _lastHumanHarmDec;

        public static void TickPeriodicTelemetry(float now)
        {
            TickHumanShadowSampler(now);

            if (VisionConfig.EnableEmergentDecisionEngine == null ||
                !VisionConfig.EnableEmergentDecisionEngine.Value ||
                VisionConfig.EnableEmergentDebugTelemetry == null ||
                !VisionConfig.EnableEmergentDebugTelemetry.Value)
            {
                return;
            }

            if (now >= _nextPeriodicTelemetryTime)
            {
                _nextPeriodicTelemetryTime = now + 30.0f;
                if (_totalT1Decisions > 0)
                    EmitTelemetrySummary("30s");
            }
        }

        private static void TickHumanShadowSampler(float now)
        {
            if (VisionConfig.EnableMod == null || !VisionConfig.EnableMod.Value ||
                VisionConfig.EnableBotActionTrace == null || !VisionConfig.EnableBotActionTrace.Value ||
                VisionConfig.EnableEmergentDecisionEngine == null || !VisionConfig.EnableEmergentDecisionEngine.Value)
            {
                return;
            }

            if (now < _nextHumanShadowSampleTime)
                return;
            _nextHumanShadowSampleTime = now + 0.50f;

            PlayerController pc = PlayerController.currentController;
            Soldier p = AiCore.IsUnityAlive(pc) ? pc.ControlledCharacter : null;
            if (!AiCore.IsUnityAlive(p) || p.IsDead || p.IsOnVehicle())
                return;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(p);
            Transform pTr = (h != null && AiCore.IsUnityAlive(h.Tr)) ? h.Tr : p.transform;
            if (!AiCore.IsUnityAlive(pTr))
                return;

            pTr.GetPositionAndRotation(out Vector3 myPos, out Quaternion pRot);
            Vector3 pFwd = AiCore.QuaternionForward(in pRot);
            float dt = AiCore.Clamp(now - _lastHumanShadowPosTime, 0.1f, 2.0f);
            Vector3 flatDelta = AiCore.VecSub(in myPos, in _lastHumanShadowPos);
            flatDelta.y = 0f;
            float flatDeltaSq = AiCore.VecSqrMag(in flatDelta);
            float flatSpeed = _lastHumanShadowPosTime > 0f ? (AiCore.Sqrt(flatDeltaSq) / dt) : 0f;
            Vector3 moveDir = flatDeltaSq > 0.01f ? AiCore.VecNorm(in flatDelta) : pFwd;
            _lastHumanShadowPos = myPos;
            _lastHumanShadowPosTime = now;

            string fac = AiCore.GetCachedFaction(p);
            if (string.IsNullOrEmpty(fac))
                return;

            Vector3 lookFwd = pFwd;
            lookFwd.y = 0f;
            lookFwd = AiCore.VecSqrMag(in lookFwd) < 0.001f ? AiCore.VecForward : AiCore.VecNorm(in lookFwd);

            // Find nearest visible enemy in player's forward 78-deg cone (max 2 raycasts/0.5s; never assume un-raycasted LOS)
            bool hasVisEnemy = false;
            float visEnemyDist = -1f;
            Vector3 visEnemyPos = AiCore.VecAddScaled(in myPos, in lookFwd, 30f);
            float best1Sq = 220f * 220f;
            float best2Sq = 220f * 220f;
            Vector3 best1Pos = AiCore.VecZero;
            Vector3 best2Pos = AiCore.VecZero;
            IntPtr pPtr = p.Pointer;
            int wsCount = AiCore.WorldSoldierCount;
            var ws = AiCore.WorldSoldiers;
            for (int i = 0; i < wsCount; i++)
            {
                if (ws[i].Ptr == IntPtr.Zero || ws[i].Ptr == pPtr || string.IsNullOrEmpty(ws[i].Faction) || !AiCore.AreEnemyFactions(fac, ws[i].Faction))
                    continue;
                Vector3 toEn = AiCore.VecSub(in ws[i].Pos, in myPos);
                float dSq = AiCore.VecSqrMag(in toEn);
                if (dSq >= best2Sq || dSq < 0.25f)
                    continue;
                Vector3 flatToEn = toEn;
                flatToEn.y = 0f;
                if (AiCore.VecSqrMag(in flatToEn) > 0.01f && AiCore.VecAngle(in lookFwd, in flatToEn) > 78f)
                    continue;
                if (dSq < best1Sq)
                {
                    best2Sq = best1Sq;
                    best2Pos = best1Pos;
                    best1Sq = dSq;
                    best1Pos = ws[i].Pos;
                }
                else
                {
                    best2Sq = dSq;
                    best2Pos = ws[i].Pos;
                }
            }

            Transform pRoot = pTr.root;
            Vector3 eyeOrigin = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 1.45f);
            if (best1Sq < 220f * 220f)
            {
                float d1 = AiCore.Sqrt(best1Sq);
                Vector3 dir1 = AiCore.VecNorm(AiCore.VecSub(in best1Pos, in eyeOrigin));
                if (!AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, dir1, d1 - 0.5f, pRoot))
                {
                    hasVisEnemy = true;
                    visEnemyDist = d1;
                    visEnemyPos = best1Pos;
                }
                else if (best2Sq < 220f * 220f)
                {
                    float d2 = AiCore.Sqrt(best2Sq);
                    Vector3 dir2 = AiCore.VecNorm(AiCore.VecSub(in best2Pos, in eyeOrigin));
                    if (!AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, dir2, d2 - 0.5f, pRoot))
                    {
                        hasVisEnemy = true;
                        visEnemyDist = d2;
                        visEnemyPos = best2Pos;
                    }
                }
            }

            GenericGun heldGun = p.GetHeldGun();
            string weaponClass = "Unarmed";
            if (AiCore.IsUnityAlive(heldGun))
            {
                AmmoItem ammo = heldGun.GetAmmoItem();
                if (ReferenceEquals(ammo, null) || ammo.Pointer == IntPtr.Zero)
                    ammo = heldGun.usedAmmoItem;
                BulletData bd = (!ReferenceEquals(ammo, null) && ammo.Pointer != IntPtr.Zero) ? ammo.GetBulletData() : null;
                bool hasBd = !ReferenceEquals(bd, null) && bd.Pointer != IntPtr.Zero;
                float dmgRange = heldGun.DamageRange();
                if (heldGun.isFlamethrower || (hasBd && bd.IsFire())) weaponClass = "Flame";
                else if (hasBd && bd.IsShotgun()) weaponClass = "Shotgun";
                else if (heldGun.IsPistol()) weaponClass = "Pistol";
                else if (heldGun.IsAtWeapon()) weaponClass = "AT";
                else if (h != null && AiCore.GetCachedOpticZoom(h, now) >= 2.2f) weaponClass = "Sniper";
                else if (p.hasMg || p.IsGunner() || AiCore.IsUnityAlive(p.GetHeldFunctionalBipod())) weaponClass = "MG";
                else if (dmgRange <= 135f) weaponClass = "SMG";
                else weaponClass = "Rifle";
            }

            float suppression = p.GetSuppressionValue();
            float rawHarmNow = AiCore.Clamp01(suppression / 68.0f);
            _humanSmoothedHarm = EmergentEngine.SmoothHarmEnvelope(_humanSmoothedHarm, rawHarmNow, dt);
            int side = ResolveSideIndex(fac);
            float projHarm = GetRing(side).EvaluateSpotProjectedHarm(
                myPos, myPos, 0L, true, false, false, EmergentEngine.EmergentTier.Individual, now,
                out int activeStamps, out _, out _);

            bool inCover = p.IsOnCover() || VeteranAndTacticsPatches.IsPositionShelteredByFrontCover(myPos, lookFwd, pRoot);
            var pInv = p.inventory;
            bool hasInv = AiCore.IsUnityAlive(pInv);
            var bndItem = hasInv ? pInv.FindItemOfType<VirtualBandages>() : null;
            bool hasBandage = !ReferenceEquals(bndItem, null) && bndItem.Pointer != IntPtr.Zero;
            var smkItem = hasInv ? AiCore.FindNonLethalSmokeInInventory(pInv) : null;
            bool hasSmoke = !ReferenceEquals(smkItem, null) && smkItem.Pointer != IntPtr.Zero;
            var frgItem = hasInv ? pInv.FindItemOfType<VirtualThrowable>() : null;
            bool hasFrag = !ReferenceEquals(frgItem, null) && frgItem.Pointer != IntPtr.Zero;
            bool ammoEmpty = !AiCore.HasUsableSmallArmsAmmo(p);

            Squad sq = p.joinedSquad;
            SquadTask task = (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero) ? sq.currentTask : null;
            bool hasObj = !ReferenceEquals(task, null) && task.Pointer != IntPtr.Zero;
            Vector3 objPos = hasObj ? task.GetTaskDestination() : myPos;
            float objDist = hasObj ? AiCore.VecDist(in myPos, in objPos) : 0f;
            bool insideObj = hasObj && task.IsInsideTaskArea(myPos, 1.0f);

            float canHarm = 0f;
            if (hasVisEnemy)
            {
                bool isGunner = weaponClass == "MG";
                canHarm = (ammoEmpty ? 0.10f : 0.90f) * ComputeWeaponEffectiveRangeWeight(
                    p, h, heldGun, isGunner, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, visEnemyDist, now);
            }

            var inp = new EmergentEngine.EmergentInput
            {
                Now = now,
                MyPos = myPos,
                IsLeader = p.IsSquadLeader(),
                HasRadioLink = true,
                SmoothedHarmNow = _humanSmoothedHarm,
                ProjectedHarm = projHarm,
                RawHarmNow = rawHarmNow,
                ActiveDangerStamps = activeStamps,
                InCover = inCover,
                IsBleeding = p.isBleeding,
                HasBandage = hasBandage,
                HasSmokeGrenade = hasSmoke,
                HasFragGrenade = hasFrag,
                AmmoEmpty = ammoEmpty,
                HasVisibleEnemy = hasVisEnemy,
                VisibleEnemyDist = visEnemyDist,
                CanHarmTarget = canHarm,
                CoverAvailable = true,
                HasObjectiveTask = hasObj,
                InsideObjectiveZone = insideObj,
                ObjectiveDist = objDist,
                IsHomeGroundDefender = AiCore.IsAsymmetricDefender(fac)
            };

            var neutralW = new EmergentEngine.EmergentWeights
            {
                WSurvive = 1.15f,
                WWin = 1.00f,
                WAid = 1.00f,
                RiskThreshold = 0.50f,
                HarmAccuracy = 0.75f,
                BiasStandoff = 1.0f,
                BiasFlank = 1.0f,
                BiasSmoke = 1.0f,
                BiasBayonet = 1.0f
            };

            EmergentEngine.EmergentDecision harmDec = EmergentEngine.EvaluateDeliberative(in inp, in neutralW, in _lastHumanHarmDec, now);
            _lastHumanHarmDec = harmDec;

            Vector3 toThreat = hasVisEnemy ? AiCore.VecSub(in visEnemyPos, in myPos) : (hasObj ? AiCore.VecSub(in objPos, in myPos) : lookFwd);
            toThreat.y = 0f;
            if (AiCore.VecSqrMag(in toThreat) > 0.01f) toThreat = AiCore.VecNorm(in toThreat);
            float dotToThreat = AiCore.VecDot(in moveDir, in toThreat);
            Vector3 toObj = hasObj ? AiCore.VecSub(in objPos, in myPos) : lookFwd;
            toObj.y = 0f;
            if (AiCore.VecSqrMag(in toObj) > 0.01f) toObj = AiCore.VecNorm(in toObj);
            float dotToObj = AiCore.VecDot(in moveDir, in toObj);

            string humanAction;
            if (p.isBleeding && p.isInHandsAnimation)
                humanAction = "Bandage";
            else if (p.triggerState == Soldier.TriggerState.Firing || (p.IsAiming && hasVisEnemy))
                humanAction = "Engage";
            else if (flatSpeed >= 1.2f)
            {
                if ((suppression >= 30f || p.isBleeding) && dotToThreat < -0.25f)
                    humanAction = "Fallback";
                else if ((suppression >= 25f || p.isBleeding) && inCover)
                    humanAction = "SeekCover";
                else if (hasObj && dotToObj >= 0.45f)
                    humanAction = "Advance";
                else if ((hasObj || hasVisEnemy) && AiCore.Abs(dotToThreat) < 0.55f)
                    humanAction = "Flank";
                else
                    humanAction = "Advance";
            }
            else
            {
                if ((suppression >= 30f || p.isBleeding) && (p.m_pose != SoldierPose.Idle || inCover))
                    humanAction = "SeekCover";
                else
                    humanAction = "Hold";
            }

            bool agree = false;
            switch (humanAction)
            {
                case "Bandage":
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.SelfBandage ||
                            (harmDec.Step0 == EmergentEngine.EmergentActionId.SeekCover && harmDec.Step1 == EmergentEngine.EmergentActionId.SelfBandage);
                    break;
                case "Engage":
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.HoldAndFight ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.SuppressPin ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.CloseBreach ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.FragFlush;
                    break;
                case "SeekCover":
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.RepositionWallSide ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.PopSmoke ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.SelfBandage;
                    break;
                case "Advance":
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.FlankManeuver ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.CloseBreach;
                    break;
                case "Flank":
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.FlankManeuver ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective;
                    break;
                case "Fallback":
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.PopSmoke;
                    break;
                default:
                    agree = harmDec.Step0 == EmergentEngine.EmergentActionId.HoldAndFight ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.SuppressPin ||
                            harmDec.Step0 == EmergentEngine.EmergentActionId.SeekCover;
                    break;
            }

            uint inputFlags = EmergentEngine.PackInputFlags(in inp, harmDec.UnsafePrereqRejected);
            BotActionTrace.RecordHumanShadow(
                p, h, weaponClass, humanAction, agree ? "AGREE" : "DISAGREE",
                in harmDec, activeStamps, inputFlags, suppression, visEnemyDist, inCover, objPos, now);
        }

        public static void EmitTelemetrySummary(string tag)
        {
            if (VisionConfig.EnableEmergentDecisionEngine == null ||
                !VisionConfig.EnableEmergentDecisionEngine.Value)
            {
                return;
            }

            if (tag == "match_end")
            {
                float now = 0f;
                try { now = Time.time; } catch { }
                BotActionTrace.RecordMatchPulse(
                    "match_end",
                    _lastPulseS0Act,
                    _lastPulseS1Act,
                    _lastPulseS0Tkt,
                    _lastPulseS1Tkt,
                    _lastPulseS0Balk,
                    _lastPulseS1Balk,
                    _lastPulseS0Mia,
                    _lastPulseS1Mia,
                    _lastPulseS0Heat,
                    _lastPulseS1Heat,
                    _lastSide0Lever,
                    _lastSide1Lever,
                    _totalT1Decisions,
                    _thrashWatchdogCount,
                    now);
            }

            if (VisionConfig.EnableEmergentDebugTelemetry == null ||
                !VisionConfig.EnableEmergentDebugTelemetry.Value)
            {
                return;
            }

            AiCore.EnqueueAsyncLog(
                false,
                $"[HARMTelemetry:{tag}] T1Decs:{_totalT1Decisions} (Cover:{_actionCounts[(int)EmergentEngine.EmergentActionId.SeekCover]} Engage:{_actionCounts[(int)EmergentEngine.EmergentActionId.HoldAndFight]} Adv:{_actionCounts[(int)EmergentEngine.EmergentActionId.AdvanceObjective]} Flank:{_actionCounts[(int)EmergentEngine.EmergentActionId.FlankManeuver]} Smoke:{_actionCounts[(int)EmergentEngine.EmergentActionId.PopSmoke]} Bnd:{_actionCounts[(int)EmergentEngine.EmergentActionId.SelfBandage]} Med:{_actionCounts[(int)EmergentEngine.EmergentActionId.MedicHeal]} Drag:{_actionCounts[(int)EmergentEngine.EmergentActionId.DragCasualty]} Lib:{_actionCounts[(int)EmergentEngine.EmergentActionId.LiberatePrisoner]} Ammo:{_actionCounts[(int)EmergentEngine.EmergentActionId.ResupplyAmmo] + _actionCounts[(int)EmergentEngine.EmergentActionId.PushAmmoDrop]}) | Reflex[Gren:{_reflexCounts[(int)EmergentEngine.EmergentReflexKind.LiveGrenade]} DoorCas:{_reflexCounts[(int)EmergentEngine.EmergentReflexKind.DoorwayFreshCasualty]} HeavyFire:{_reflexCounts[(int)EmergentEngine.EmergentReflexKind.SuddenPenetratingFire]} CQB:{_reflexCounts[(int)EmergentEngine.EmergentReflexKind.PointBlankAmbush]} Doom:{_reflexCounts[(int)EmergentEngine.EmergentReflexKind.HullCookoffDoom]} Acoust:{_reflexCounts[(int)EmergentEngine.EmergentReflexKind.CloseAcousticAlert]}] | Prereqs:{_prereqChainsCount}(UnsafeRej:{_unsafeChainsRejectedCount}) | TroopInt:{_troopInteractionsCount} | Air[CAS:{_airGroundRunsCount} Int:{_airInterceptsCount}] | Stamps[Danger:{_dangerStampsEmittedCount} Relief:{_enemyReliefStampsCount} MIA:{_miaTimeoutsCount}] | T2Balks:{_tier2BalksCount} T3Levers:{_tier3LeversCount} ({_lastSide0Lever}/{_lastSide1Lever}) | Thrash:{_thrashWatchdogCount}");
        }
    }

    // Internal thin facades over battle-tested executors in VeteranAndTacticsPatches (zero code duplication)
    public static partial class VeteranAndTacticsPatches
    {
        internal static bool EmergentHasRadioLink(Squad sq) => HasLiveRadioOrRelayLink(sq);
        internal static void EmergentRefreshArtilleryZones(float now) => RefreshFriendlyArtilleryZones(now);
        internal static void EmergentTriggerRadioSupport(Squad sq, Soldier leader) => TryTriggerSquadRadioSupport(sq, leader);

        internal static void EmergentHandleCarryTick(SoldierAI ai, Soldier s, IntPtr ptr, float now)
            => HandleActiveCasualtyCarryTick(ai, s, ptr, now);

        internal static bool EmergentTryUnstick(SoldierAI ai, Soldier s, IntPtr ptr, ref SquadBlackboard b, Vector3 pos, float supp, bool onBridge, float dist, float now)
            => TryRecoverChronicallyStuckFootBot(ai, s, ptr, ref b, pos, supp, onBridge, dist, b.HasActiveObjectiveTask ? b.ObjectivePosition : Vector3.zero, b.HasActiveObjectiveTask, now);

        internal static bool EmergentHasCloseLiveGrenade(Vector3 pos, string fac)
        {
            for (int i = 0; i < _activeLiveGrenades.Count; i++)
            {
                var g = _activeLiveGrenades[i];
                if ((g.Pos - pos).sqrMagnitude <= 7.5f * 7.5f)
                    return true;
            }
            return false;
        }

        internal static bool EmergentIsExposedWall(
            Soldier s,
            AiCore.SoldierFastHandles h,
            Squad sq,
            Vector3 pos,
            string faction,
            Spottable visTarget,
            in SquadBlackboard board,
            float now,
            out Vector3 resolvedThreatDir,
            out Vector3 rearWallPoint)
        {
            resolvedThreatDir = Vector3.zero;
            rearWallPoint = Vector3.zero;
            if (!VisionConfig.EnableSmartWallSideCover.Value || s == null || (h != null && now < h.Stance.WallSideReprobeCooldownUntil))
                return false;

            const float WallThreatMaxRange = 140.0f;
            const float WallThreatMaxRangeSq = WallThreatMaxRange * WallThreatMaxRange;
            const float WallSideCacheTtl = 0.75f;
            const float WallSideCacheMoveDistSq = 0.6f * 0.6f;

            static bool TryResolveFlatDir(Vector3 targetPos, Vector3 originPos, bool allowBeyondMaxRange, float maxRangeSq, out Vector3 dir)
            {
                Vector3 delta = targetPos - originPos;
                delta.y = 0f;
                float distSq = delta.sqrMagnitude;
                if (distSq > 0.25f && (allowBeyondMaxRange || distSq <= maxRangeSq))
                {
                    dir = delta / Mathf.Sqrt(distSq);
                    return true;
                }
                dir = Vector3.zero;
                return false;
            }

            bool onIntactCombatCover = s.IsOnCover() &&
                                       h != null &&
                                       AiCore.ResolveTargetDestination(h) == AiCore.CachedDestKind.CombatCover &&
                                       AiCore.IsCombatCoverIntact(h.CachedCover);

            // 1. Direct personal target, fresh LastKnownTarget, or recent under-fire vector (within 140m when board is calm).
            if (visTarget != null && AiCore.TryGetSpottableCenter(visTarget, out Vector3 ownTargetPos))
                TryResolveFlatDir(ownTargetPos, pos, allowBeyondMaxRange: true, WallThreatMaxRangeSq, out resolvedThreatDir);

            if (resolvedThreatDir.sqrMagnitude < 0.001f &&
                h != null &&
                h.Vision.LastKnownTarget.LastSeenTime > 0f &&
                now >= h.Vision.LastKnownTarget.LastSeenTime &&
                (now - h.Vision.LastKnownTarget.LastSeenTime) <= 5.0f)
            {
                TryResolveFlatDir(h.Vision.LastKnownTarget.LastSeenPos, pos, board.HasActiveThreat || onIntactCombatCover, WallThreatMaxRangeSq, out resolvedThreatDir);
            }

            if (resolvedThreatDir.sqrMagnitude < 0.001f &&
                h != null &&
                now < h.Vision.UnderFireUntil)
            {
                TryResolveFlatDir(h.Vision.UnderFireFromPos, pos, board.HasActiveThreat || onIntactCombatCover, WallThreatMaxRangeSq, out resolvedThreatDir);
            }

            // 2. When crouched/anchored behind intact CombatCover, require real local directional evidence (<= 24m acoustic/flanker/fire)
            // instead of reacting to distant map-wide sector heat and hopping over safe sandbags/walls.
            if (!onIntactCombatCover)
            {
                if (resolvedThreatDir.sqrMagnitude < 0.001f && board.HasActiveThreat)
                {
                    Vector3 toBoard = board.ThreatPosition - pos;
                    toBoard.y = 0f;
                    if (board.ThreatPosition.sqrMagnitude > 0.01f && toBoard.sqrMagnitude > 0.25f)
                    {
                        resolvedThreatDir = toBoard.normalized;
                    }
                    else
                    {
                        Vector3 bDir = board.ThreatDirection;
                        bDir.y = 0f;
                        if (bDir.sqrMagnitude > 0.001f)
                            resolvedThreatDir = bDir.normalized;
                    }
                }

                if (resolvedThreatDir.sqrMagnitude < 0.001f)
                {
                    if (string.IsNullOrEmpty(faction) && sq != null && sq.Leader != null)
                        faction = AiCore.GetCachedFaction(sq.Leader);
                    if (VisionPatches.TryGetDominantEnemyGunfireDirection(
                            pos, faction, WallThreatMaxRange, 3.8f, out Vector3 gunfireDir, out _, out _))
                    {
                        gunfireDir.y = 0f;
                        if (gunfireDir.sqrMagnitude > 0.001f)
                            resolvedThreatDir = gunfireDir.normalized;
                    }
                }
            }
            else if (resolvedThreatDir.sqrMagnitude < 0.001f)
            {
                if (string.IsNullOrEmpty(faction) && sq != null && sq.Leader != null)
                    faction = AiCore.GetCachedFaction(sq.Leader);
                if (!string.IsNullOrEmpty(faction))
                {
                    if (VisionPatches.TryGetNearestCloseAcousticThreat(pos, faction, now, out Vector3 closeSoundPos, out float closeSoundDist, out _) &&
                        closeSoundDist <= 24.0f)
                    {
                        TryResolveFlatDir(closeSoundPos, pos, allowBeyondMaxRange: false, 24.0f * 24.0f, out resolvedThreatDir);
                    }
                    else if (VisionPatches.TryGetDominantEnemyGunfireDirection(
                                 pos, faction, 24.0f, 3.0f, out Vector3 closeGunDir, out _, out _))
                    {
                        closeGunDir.y = 0f;
                        if (closeGunDir.sqrMagnitude > 0.001f)
                            resolvedThreatDir = closeGunDir.normalized;
                    }
                }
            }

            if (resolvedThreatDir.sqrMagnitude < 0.001f)
                return false;

            int octant = ComputeDirectionOctant(resolvedThreatDir);
            if (h != null &&
                h.Stance.LastWallSideCheckTime > 0f &&
                now >= h.Stance.LastWallSideCheckTime &&
                (now - h.Stance.LastWallSideCheckTime) < WallSideCacheTtl &&
                h.Stance.LastWallSideCheckOctant == octant &&
                (pos - h.Stance.LastWallSideCheckPos).sqrMagnitude <= WallSideCacheMoveDistSq)
            {
                rearWallPoint = h.Stance.LastWallSideExposed ? h.Stance.LastWallSideRearPoint : Vector3.zero;
                return h.Stance.LastWallSideExposed;
            }

            Transform ignoreRoot = (h != null && h.RootTr != null)
                ? h.RootTr
                : (s.transform != null ? s.transform.root : null);
            bool exposed = IsPositionOnExposedSideOfWall(pos, resolvedThreatDir, ignoreRoot, out RaycastHit rearHit);
            if (exposed && onIntactCombatCover && h != null && h.CachedCover != null)
            {
                if (string.IsNullOrEmpty(faction))
                    faction = AiCore.GetCachedFaction(h, now);
                bool isDefender = VeteranAndTacticsPatches.IsSquadActivelyDefendingHeldObjective(sq, faction);
                if (isDefender && IsPositionInRecessedTrench(pos, ignoreRoot))
                {
                    Vector3 covFwd = GetOrCacheStaticCoverMeta(h.CachedCover, h.CachedCover.Pointer).FwdFlat;
                    bool threatBehindCover = covFwd.sqrMagnitude > 0.001f && Vector3.Dot(covFwd, resolvedThreatDir) < -0.25f;
                    bool closeUnshielded = false;
                    if (!threatBehindCover && !IsPositionShelteredByFrontCover(pos, resolvedThreatDir, ignoreRoot, 2.35f))
                    {
                        if (visTarget != null && AiCore.TryGetSpottableCenter(visTarget, out Vector3 visPos) && (visPos - pos).sqrMagnitude <= 14.0f * 14.0f)
                            closeUnshielded = true;
                        else if (now < h.Vision.UnderFireUntil && (h.Vision.UnderFireFromPos - pos).sqrMagnitude <= 14.0f * 14.0f)
                            closeUnshielded = true;
                        else if (h.Vision.LastKnownTarget.LastSeenTime > 0f && now - h.Vision.LastKnownTarget.LastSeenTime <= 5.0f && (h.Vision.LastKnownTarget.LastSeenPos - pos).sqrMagnitude <= 14.0f * 14.0f)
                            closeUnshielded = true;
                    }
                    if (!threatBehindCover && !closeUnshielded)
                        exposed = false;
                }
            }
            rearWallPoint = exposed ? rearHit.point : Vector3.zero;

            if (h != null)
            {
                h.Stance.LastWallSideCheckPos = pos;
                h.Stance.LastWallSideCheckOctant = octant;
                h.Stance.LastWallSideCheckTime = now;
                h.Stance.LastWallSideExposed = exposed;
                h.Stance.LastWallSideRearPoint = rearWallPoint;
            }

            return exposed;
        }

        internal static bool EmergentHasNearbyResupplySource(
            SoldierAI ai,
            Soldier s,
            AiCore.SoldierFastHandles h,
            Squad sq,
            ref SquadBlackboard board,
            Vector3 pos,
            SoldierPersonality pers,
            float suppression,
            bool hasUsableArms,
            bool hasBandage,
            bool hasFrag,
            bool hasSmoke,
            bool hasAtCap,
            bool isBailedCrew,
            bool isEvadingArmor,
            bool exposedWall,
            bool safeLull,
            bool allowUrgentPrimary,
            bool allowUrgentAt,
            float now,
            out bool foundUrgentPrimaryUpgrade,
            out bool foundAtWeaponScavenge)
        {
            foundUrgentPrimaryUpgrade = false;
            foundAtWeaponScavenge = false;

            bool onRetreatTask = IsSquadOnRetreatTask(sq);
            bool isRetreatingBailedCrew = isBailedCrew && (onRetreatTask || AiCore.IsConfirmedPlaneCrewSquad(sq));
            bool urgentBandageWhileBleeding = s.isBleeding && !hasBandage;
            bool casualScavengeAllowed = !urgentBandageWhileBleeding && !isEvadingArmor && !isRetreatingBailedCrew;
            bool recentFootContact = h != null && h.Vision.LastKnownTarget.LastSeenTime > 0f && (now - h.Vision.LastKnownTarget.LastSeenTime) < 10.0f;
            bool inCoverDwellForCalmLoot = s.IsOnCover() &&
                                           h != null &&
                                           (now < h.Stance.CoverSettledUntil ||
                                            (h.Vision.LastKnownTarget.LastSeenTime > 0f && (now - h.Vision.LastKnownTarget.LastSeenTime) <= 3.0f)) &&
                                           !s.isBleeding &&
                                           !exposedWall &&
                                           !isEvadingArmor &&
                                           (sq == null || sq.IsInsideMoveOrderArea(pos));
            bool nonUrgentScavengeAllowed = casualScavengeAllowed && safeLull && !recentFootContact && !board.HasActiveThreat && !inCoverDwellForCalmLoot;
            bool isMedicRole = AiCore.IsMedicSoldierOrPersonality(s, pers);
            bool isAtRole = AiCore.IsAtSoldierPersonality(pers);
            bool isRad = s.IsRadioman();

            GenericGun gun0 = s.GetHeldGun(0);
            GenericGun gun1 = s.GetHeldGun(1);
            GenericGun gun2 = s.GetHeldGun(2);
            bool needAmmo = !urgentBandageWhileBleeding &&
                            !isRetreatingBailedCrew &&
                            (!hasUsableArms ||
                             (nonUrgentScavengeAllowed &&
                              ((gun0 != null && (!gun0.IsAtWeapon() || gun0.GetCurrentAmmoCount() <= 0) && s.IsOutOfAmmosFor(gun0)) ||
                               (gun1 != null && gun1.IsAtWeapon() && !string.IsNullOrEmpty(gun1.compatibleAmmo) && s.IsOutOfAmmosFor(gun1)) ||
                               (gun2 != null && !gun2.IsPistol() && !gun2.IsAtWeapon() && s.IsOutOfAmmosFor(gun2)))));
            bool needBandage = urgentBandageWhileBleeding ||
                               (!hasBandage && ((isMedicRole && s.hasSyringe) || nonUrgentScavengeAllowed));
            bool needAtWeapon = !urgentBandageWhileBleeding &&
                                !hasAtCap &&
                                !onRetreatTask &&
                                (!s.IsSquadLeader() || (!board.SquadHasAntiTank && board.AliveMemberCount <= 3)) &&
                                !isRad &&
                                !isMedicRole &&
                                (allowUrgentAt || (isAtRole && nonUrgentScavengeAllowed));

            bool needUrgentPrimary = false, wantSquadMg = false, wantRoleUpgrade = false;
            if ((nonUrgentScavengeAllowed || allowUrgentPrimary) && casualScavengeAllowed)
            {
                EvaluateRoleWeaponUpgradeNeed(s, sq, pers, isMedicRole, onRetreatTask, ref board, now, out needUrgentPrimary, out wantSquadMg, out wantRoleUpgrade);
                if (!nonUrgentScavengeAllowed)
                {
                    wantSquadMg = false;
                    wantRoleUpgrade = false;
                }
            }

            bool wantFragGrenade = nonUrgentScavengeAllowed &&
                                   !onRetreatTask &&
                                   !isMedicRole &&
                                   !hasFrag &&
                                   suppression < 16f &&
                                   s.inventory != null;

            float nextSmkScav = h != null ? h.Goap.NextSmokeGrenadeTime : 0f;
            bool wantSmokeGrenade = nonUrgentScavengeAllowed &&
                                    !onRetreatTask &&
                                    !hasSmoke &&
                                    suppression < 16f &&
                                    (now >= nextSmkScav || nextSmkScav - now > 60.0f) &&
                                    (s.IsSquadLeader() ||
                                     isMedicRole ||
                                     pers == SoldierPersonality.Assaulter_Breacher ||
                                     pers == SoldierPersonality.Assaulter_Skirmisher) &&
                                    s.inventory != null;

            bool wantRadio = nonUrgentScavengeAllowed &&
                             VisionConfig.EnableEmergentWearableScavenge.Value &&
                             !onRetreatTask &&
                             sq != null &&
                             !AiCore.IsTrueVehicleCrewSquad(sq) &&
                             !board.PreviouslyHadAliveRadioman &&
                             !sq.HasRadioman() &&
                             (!_nextSquadRadioScavengeTime.TryGetValue(sq.Pointer, out float nextRadT) || now >= nextRadT) &&
                             !IsRadioPackAlreadyClaimedForSquad(s.Pointer, sq.Pointer, now) &&
                             !isRad &&
                             !isMedicRole &&
                             (s.vest_Obj == null || !s.vest_Obj.isFuelTank);

            bool wantMedicSyringe = nonUrgentScavengeAllowed &&
                                    !onRetreatTask &&
                                    sq != null &&
                                    !AiCore.IsTrueVehicleCrewSquad(sq) &&
                                    !board.HasAliveMedic &&
                                    !s.hasSyringe &&
                                    !isRad &&
                                    !s.IsSquadLeader();

            bool wantHelmet = nonUrgentScavengeAllowed &&
                              VisionConfig.EnableEmergentWearableScavenge.Value &&
                              !onRetreatTask &&
                              !s.hasHeadgear &&
                              suppression < 12f;

            bool canFeedNeedyAlly = nonUrgentScavengeAllowed &&
                                    VisionConfig.EnableBuddyResupply.Value &&
                                    !onRetreatTask &&
                                    !needAmmo &&
                                    s.IsAmmoBoxCarrier();

            bool wantToolbox = isBailedCrew &&
                               !isRetreatingBailedCrew &&
                               !urgentBandageWhileBleeding &&
                               !isEvadingArmor &&
                               suppression < 20f &&
                               s.GetRepairTools() == null;

            bool wantAtMine = nonUrgentScavengeAllowed &&
                              VisionConfig.EnableSpecialMunitionsAndSappers.Value &&
                              !onRetreatTask &&
                              !isMedicRole &&
                              !s.IsSquadLeader() &&
                              suppression < 14f &&
                              (isAtRole || board.IsDefendingObjective) &&
                              AiCore.AnyEnemyGroundVehiclesPresent(s.faction) &&
                              !HasPressureAtMineInInventory(s);

            bool wantDeployableTripod = nonUrgentScavengeAllowed &&
                                        VisionConfig.EnableSpecialMunitionsAndSappers.Value &&
                                        !onRetreatTask &&
                                        !isMedicRole &&
                                        !s.IsSquadLeader() &&
                                        !isRad &&
                                        suppression < 12f &&
                                        s.inventory != null &&
                                        s.inventory.FindItemOfType<VirtualDeployableVehicle>() == null;

            bool wantShellAmmo = nonUrgentScavengeAllowed &&
                                 !onRetreatTask &&
                                 suppression < 14f &&
                                 h != null &&
                                 AiCore.HasHeldMortarCached(h, ai, now);

            bool wantRecoverLife = nonUrgentScavengeAllowed &&
                                   !onRetreatTask &&
                                   suppression < 6f &&
                                   s.IsAlive &&
                                   s.life_total.Value > 0 &&
                                   s.life_total.Value < 85;

            if ((needAmmo || needBandage || wantFragGrenade || wantSmokeGrenade || needAtWeapon ||
                 needUrgentPrimary || wantSquadMg || wantRoleUpgrade || wantRadio || wantMedicSyringe ||
                 wantHelmet || canFeedNeedyAlly || wantToolbox || wantAtMine || wantDeployableTripod ||
                 wantShellAmmo || wantRecoverLife) &&
                TryGetNearbyScavengeTarget(
                    s,
                    pos,
                    pers,
                    needAmmo,
                    needBandage,
                    wantFragGrenade,
                    wantSmokeGrenade,
                    needAtWeapon,
                    needUrgentPrimary,
                    wantSquadMg,
                    wantRoleUpgrade,
                    wantRadio,
                    wantMedicSyringe,
                    wantHelmet,
                    canFeedNeedyAlly,
                    wantToolbox,
                    wantAtMine,
                    wantDeployableTripod,
                    wantShellAmmo,
                    wantRecoverLife,
                    now,
                    out BotScavengeCache scavRes))
            {
                AiCore.SoldierFastHandles sh = h ?? AiCore.GetOrCreateSoldierHandles(s);
                foundUrgentPrimaryUpgrade = needUrgentPrimary &&
                                            (scavRes.IsUrgentPrimaryPickup || (sh != null && sh.Goap.Scavenge.IsUrgentPrimaryPickup));
                foundAtWeaponScavenge = needAtWeapon &&
                                        (scavRes.IsAtWeaponPickup || (sh != null && sh.Goap.Scavenge.IsAtWeaponPickup));
                return true;
            }
            if (!needAmmo)
                return false;
            string sFac = AiCore.GetCachedFaction(s);
            if (string.IsNullOrEmpty(sFac))
                return false;
            for (int i = 0; i < AiCore.WorldSoldierCount; i++)
            {
                ref var snap = ref AiCore.WorldSoldiers[i];
                if (snap.Ptr != s.Pointer &&
                    snap.IsAmmoCarrier &&
                    snap.Ref != null &&
                    AiCore.AreSameSideFactions(sFac, snap.Faction) &&
                    (snap.Pos - pos).sqrMagnitude <= 18f * 18f)
                {
                    AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(s);
                    if (sh != null)
                    {
                        sh.Goap.Scavenge = new VeteranAndTacticsPatches.BotScavengeCache
                        {
                            TargetBuddyDonor = snap.Ref,
                            IsBuddyAmmoBorrow = true,
                            NeedAmmo = true,
                            TargetPosition = snap.Pos
                        };
                    }
                    return true;
                }
            }
            return false;
        }

        internal static bool EmergentRunGrenadeReflex(SoldierAI ai, Soldier s, AiCore.SoldierFastHandles h, SoldierPersonality pers, float vet01, bool onBridge, float now)
            => TryHandleLiveGrenadeReflex(ai, s, h, pers, vet01, onBridge, now);

        internal static bool EmergentTrySpecialMunitions(SoldierAI ai, Soldier s, IntPtr ptr, Squad sq, ref SquadBlackboard b, Vector3 pos, float supp, float dist, bool onBridge, float now)
            => TryExecuteSpecialMunitionsAndTripods(ai, s, ptr, sq, ref b, pos, supp, dist, onBridge, now);

        internal static bool EmergentIsBailedCrewPrioritizingScavenge(Soldier s, Squad sq, bool hasScavengeOpportunity, bool safeForScavenge, float now)
            => IsBailedCrewPrioritizingScavenge(s, sq, hasScavengeOpportunity, safeForScavenge, now);

        internal static void EmergentRunBailedCrewOrLoneWolf(SoldierAI ai, Soldier s, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, bool isOnBridge, float supp, float dist, Vector3 pos, float now)
            => ExecuteGoapLoneWolfLinkUpOrAmbush(ai, s, sq, ptr, h, ref b, ref p, isOnBridge, supp, dist, pos, now);

        internal static bool EmergentTryCloseAcousticInvestigate(SoldierAI ai, Soldier s, AiCore.SoldierFastHandles h, Squad sq, ref SquadBlackboard b, bool isBusy, float supp, SoldierPersonality pers, float now)
            => TryExecuteCloseAcousticInvestigate(ai, s, h, sq, ref b, isBusy, supp, pers, now);

        internal static void EmergentCheckChargeAbort(Squad sq, Soldier leader, ref SquadBlackboard b, float now)
            => CheckAndAbortSuicidalAiCharge(sq, leader, ref b, now);

        internal static void EmergentRunSeekCover(SoldierAI ai, Soldier s, Squad sq, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, float supp, Vector3 pos, bool isOnBridge, float rawHarmNow, bool armorThreatClose, float now)
            => ExecuteGoapSeekEmergencyCover(
                ai, s, sq, h, ref b, ref p,
                isOnBridge,
                rawHarmNow >= 0.45f,
                armorThreatClose,
                supp, pos, now);

        internal static void EmergentRunWallSide(
            SoldierAI ai,
            Soldier s,
            Squad sq,
            AiCore.SoldierFastHandles h,
            ref SquadBlackboard b,
            ref BotGoapPlan p,
            Vector3 pos,
            float now,
            Vector3 precomputedThreatDir = default,
            bool hasPrecomputedExposed = false,
            Vector3 precomputedRearPoint = default)
        {
            Vector3 wDir = precomputedThreatDir.sqrMagnitude > 0.001f
                ? precomputedThreatDir
                : GetEffectiveThreatDirection(s, sq, pos, b.ThreatDirection);
            Transform ignoreRoot = (h != null && h.RootTr != null)
                ? h.RootTr
                : (s.transform != null ? s.transform.root : null);
            if (TryFindShelteredSideOfWall(pos, wDir, ignoreRoot, out Vector3 shPos, hasPrecomputedExposed, precomputedRearPoint))
            {
                string wallFac = AiCore.GetCachedFaction(h, now);
                AiCore.EnsureWorldSnapshot();
                AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, shPos, wallFac, s.Pointer, now, checkLiveSoldiers: true, out _, out bool wallHardOverlap, out _);
                if (wallHardOverlap)
                {
                    Vector3 tangent = new Vector3(-wDir.z, 0f, wDir.x);
                    int tSign = ((AiCore.GetDeterministicHash(s.Pointer, 97) & 1) == 0) ? 1 : -1;
                    bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
                    for (int k = 0; k < 2; k++)
                    {
                        float side = (k == 0 ? tSign : -tSign) * 1.70f;
                        if (AiCore.TrySnapWalkableGroundProbe(pos, shPos + tangent * side, 2.5f, 5.0f, 0.55f, 1.5f, hasWater, waterY, out Vector3 latSnapped) &&
                            !IsPositionOnExposedSideOfWall(latSnapped, wDir, ignoreRoot, out _) &&
                            IsPositionShelteredByFrontCover(latSnapped, wDir, ignoreRoot))
                        {
                            AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, latSnapped, wallFac, s.Pointer, now, checkLiveSoldiers: true, out _, out bool latHardOverlap, out _);
                            if (!latHardOverlap)
                            {
                                shPos = latSnapped;
                                break;
                            }
                        }
                    }
                }
                if (AiCore.AssignBotCoverOrDestination(ai, s, new DestinationWithoutCover(shPos, SoldierPose.Crouch).Cast<AiDestination>()))
                {
                    if (AiCore.TryGetSoldierHandles(s.Pointer, out AiCore.SoldierFastHandles shWall))
                        shWall.Stance.NoCoverDestIsSheltered = true;
                    p.LockUnitCoverChange = true;
                    p.HasMoveOverride = (shPos - pos).sqrMagnitude > 3.2f;
                    p.MoveOverrideDest = shPos;
                }
                else
                {
                    TrySeekNearbyCover(ai, s);
                }
            }
            else
            {
                TrySeekNearbyCover(ai, s);
            }

            if (h != null)
            {
                h.Stance.LastWallSideCheckTime = now;
                h.Stance.WallSideReprobeCooldownUntil = now + 5.5f;
                h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 7.5f);
            }
        }

        internal static void EmergentRunSmoke(SoldierAI ai, Soldier s, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, float supp, float dist, Vector3 pos, float now, bool isEmergencyScreen = false)
            => ExecuteGoapThrowSmokeScreen(ai, s, sq, ptr, h, ref b, ref p, supp, dist, pos, now, isEmergencyScreen);

        internal static void EmergentRunSuppress(SoldierAI ai, Soldier s, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, float dist, Vector3 pos, float now)
            => ExecuteGoapHoldOverwatchOrSuppress(ai, s, sq, ptr, h, ref b, ref p, dist, pos, now);

        internal static bool DoesStraightLineCrossDeepWater(Vector3 from, Vector3 to)
        {
            if (!AiCore.TryGetActiveWaterLevel(out float waterY))
                return false;

            float dx = to.x - from.x;
            float dz = to.z - from.z;
            if (dx * dx + dz * dz < 6.0f * 6.0f)
                return false;

            int obsMask = AiCore.GetMovementObstacleMask();
            float probeTopY = Mathf.Max(from.y, waterY) + 3.0f;
            for (int i = 1; i <= 3; i++)
            {
                float t = i * 0.25f;
                Vector3 pt = new Vector3(from.x + dx * t, from.y, from.z + dz * t);
                float terrY = ResourcesManager.GetTerrainAltitude(pt, from.y);
                if (terrY >= waterY - 0.35f)
                    continue;

                bool hasSolidBridgeDeck = Physics.Raycast(
                    new Vector3(pt.x, probeTopY, pt.z),
                    Vector3.down,
                    out RaycastHit bHit,
                    Mathf.Max(5.5f, probeTopY - (waterY - 0.25f)),
                    obsMask,
                    QueryTriggerInteraction.Ignore) &&
                    bHit.normal.y >= 0.60f &&
                    bHit.point.y > waterY - 0.20f;

                if (!hasSolidBridgeDeck)
                    return true;
            }

            return false;
        }

        internal static void EmergentRunFlank(SoldierAI ai, Soldier s, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, float supp, Vector3 pos, float now)
            => ExecuteGoapMoveToFlankCover(ai, s, sq, ptr, h, ref b, ref p, supp, pos, now);

        internal static void EmergentRunFrag(SoldierAI ai, Soldier s, IntPtr ptr, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, Vector3 pos, float now)
            => ExecuteGoapFlushThreatWithFrag(ai, s, ptr, h, ref b, ref p, pos, now);

        internal static bool EmergentRunCqb(SoldierAI ai, Soldier s, AiCore.SoldierFastHandles h, float dist, float now)
            => ExecuteSoldierPointBlankCqbStep(ai, s, h, dist, now);

        internal static void EmergentRunFallback(SoldierAI ai, Soldier s, Squad sq, AiCore.SoldierFastHandles h, ref SquadBlackboard b, ref BotGoapPlan p, float dist, Vector3 pos, float now)
            => ExecuteGoapTacticalFallbackRetreat(ai, s, sq, h, ref b, ref p, dist, pos, now);

        internal static void EmergentRunScavenge(SoldierAI ai, Soldier s, Squad sq, AiCore.SoldierFastHandles h, ref BotGoapPlan p, float supp, Vector3 pos, float now)
            => ExecuteGoapScavengeSupplyFromCorpse(ai, s, sq, h, ref p, supp, pos, now);

        internal static bool EmergentRunDrag(SoldierAI ai, Soldier s, Squad sq, ref SquadBlackboard b, Vector3 pos, float now, Soldier preferredPatient = null, bool isMedicCoverDrag = false, float visDist = 999f, float suppression = 0f, float rawHarmNow = 0f)
            => TryExecuteBuddyCasualtyDrag(ai, s, sq, ref b, pos, now, preferredPatient, isMedicCoverDrag, visDist, suppression, rawHarmNow);

        internal static bool EmergentRunLiberate(SoldierAI ai, Soldier s, AiCore.SoldierFastHandles h, Soldier targetSurr, Vector3 pos, float now)
            => TryExecuteComradeLiberationStep(ai, s, h, targetSurr, (targetSurr.transform.position - pos).sqrMagnitude, 28f * 28f, 8.5f, !s.IsSquadLeader(), now, out _);

        internal static void EmergentRunBound(SoldierAI ai, Soldier s, Squad sq, Vector3 pos, Vector3 targetPos, Vector3 dir, float now, ref BotGoapPlan p, Vector3 shelterDir = default)
            => TryAdvanceBoundTowardThreat(ai, s, sq, pos, targetPos, dir, now, ref p, shelterDir);

        internal static void EmergentDetachCover(Soldier s)
            => DetachStaleFootCoverForEvacuation(s);
    }
}
