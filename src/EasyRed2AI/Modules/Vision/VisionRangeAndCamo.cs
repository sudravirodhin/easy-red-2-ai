using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VisionPatches
    {
        private static float _nextCleanupTime;

        // Thread-local optic zoom multiplier passed from Observer (Creature.CanSee / TurretAI.CanSee)
        // into Target (Soldier.CamoDistance / Soldier.CamoDistanceAwareEnemies)
        [ThreadStatic]
        private static float _currentObserverOpticMultiplier;

        [ThreadStatic]
        private static bool _currentObserverFacingFlashWithin35Deg;

        // Thread-local flag set only when an alive Tank Commander / close infantry escort checks optical LOS
        // to hand off an off-bore threat to an enclosed turret gunner over crew intercom.
        [ThreadStatic]
        internal static bool AllowCommanderIntercomFovBypass;

        // Thread-local flag set during AIVehicle.SwitchSeatAi when a lone driver evaluates targets for an
        // uncrewed/frozen main turret so he uses hull-forward driver awareness instead of a narrow bore slit.
        [ThreadStatic]
        internal static bool AllowLoneDriverSeatSwitchFovBypass;

        // Live telemetry counters for HUD / debug feedback
        public static int TotalSightChecks;
        public static int BlockedByFOV;
        public static int BlockedByRange;
        public static int BoostedByScope;
        public static int BlockedPlaneSpot;

        public static float GetObserverOpticMultiplier()
        {
            return _currentObserverOpticMultiplier > 0.01f ? _currentObserverOpticMultiplier : 1.0f;
        }

        private struct FootstepEntry
        {
            public IntPtr SoldierPtr;
            public Vector3 Pos;
            public string Faction;
            public float StepTime;
            public float AudibleRadius;
        }

        private const int FootstepRingSize = 32;
        private const int FootstepRingMask = FootstepRingSize - 1;
        private static readonly FootstepEntry[] _footstepRing = new FootstepEntry[FootstepRingSize];
        private static int _footstepRingHead;

        private const int VoiceCueRingSize = 16;
        private const int VoiceCueRingMask = VoiceCueRingSize - 1;
        private static readonly FootstepEntry[] _voiceCueRing = new FootstepEntry[VoiceCueRingSize];
        private static int _voiceCueRingHead;

        public static void RecordSoldierVoiceCue(AiCore.SoldierFastHandles h, bool isUrgentOrShout)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || h.Tr == null)
                return;

            Soldier s = h.Ref;
            if (!s.IsAlive || AiCore.HasSurrendedFast(s))
                return;

            float now = Time.time;
            IntPtr ptr = h.Ptr;
            Vector3 pos = h.Tr.position;
            string fac = AiCore.GetCachedFaction(h, now);
            if (string.IsNullOrEmpty(fac))
                return;

            float baseRadius = VisionAcousticsPolicy.ComputeVoiceCalloutBaseRadius(isUrgentOrShout);
            for (int i = 0; i < VoiceCueRingSize; i++)
            {
                if (_voiceCueRing[i].SoldierPtr == ptr)
                {
                    _voiceCueRing[i].Pos = pos;
                    _voiceCueRing[i].Faction = fac;
                    _voiceCueRing[i].StepTime = now;
                    _voiceCueRing[i].AudibleRadius = baseRadius;
                    return;
                }
            }

            int slot = _voiceCueRingHead & VoiceCueRingMask;
            _voiceCueRingHead = (slot + 1) & VoiceCueRingMask;
            _voiceCueRing[slot] = new FootstepEntry
            {
                SoldierPtr = ptr,
                Pos = pos,
                Faction = fac,
                StepTime = now,
                AudibleRadius = baseRadius
            };
        }

        private static void RecordSoldierFootstep(AiCore.SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || h.Tr == null)
                return;

            Soldier s = h.Ref;
            // Prone = silent; quiet crouch-walk = 4.5m; crouch-sprint = 7.0m; standing = 11.5m/18.0m.
            if (s.m_pose == SoldierPose.Prone)
                return;

            float now = Time.time;
            IntPtr ptr = h.Ptr;
            Vector3 pos = h.Tr.position;
            string fac = AiCore.GetCachedFaction(h, now);
            if (string.IsNullOrEmpty(fac))
                return;

            float radius = VisionAcousticsPolicy.ComputeFootstepAudibleRadius(AiCore.ToInfantryPose(s.m_pose), s.isSprinting);
            for (int i = 0; i < FootstepRingSize; i++)
            {
                if (_footstepRing[i].SoldierPtr == ptr)
                {
                    _footstepRing[i].Pos = pos;
                    _footstepRing[i].Faction = fac;
                    _footstepRing[i].StepTime = now;
                    _footstepRing[i].AudibleRadius = radius;
                    return;
                }
            }

            int slot = _footstepRingHead & FootstepRingMask;
            _footstepRingHead = (slot + 1) & FootstepRingMask;
            _footstepRing[slot] = new FootstepEntry
            {
                SoldierPtr = ptr,
                Pos = pos,
                Faction = fac,
                StepTime = now,
                AudibleRadius = radius
            };
        }

        public static bool TryGetNearestCloseAcousticThreat(
            Vector3 observerPos,
            string observerFaction,
            float now,
            out Vector3 soundPos,
            out float soundDist,
            out bool isGunfire)
        {
            soundPos = AiCore.VecZero;
            soundDist = -1f;
            isGunfire = false;
            if (string.IsNullOrEmpty(observerFaction))
                return false;

            float rain01 = AiCore.RainIntensity01;
            float deafening01 = ComputeAmbientAcousticDeafening01(observerPos, now);
            float maxGunR = 34.0f * ComputeGunfireMaskMultiplier(rain01, deafening01);
            float maxGunRSq = maxGunR * maxGunR;
            float bestDistSq = 34.0f * 34.0f + 1.0f;
            bool found = false;

            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                if (e.ShooterPtr == IntPtr.Zero || e.IsExplosionImpact)
                    continue;

                float age = now - e.FiredTime;
                if (age < 0f || age > 2.2f)
                    continue;

                float dy = e.PosY - observerPos.y;
                if (AiCore.Abs(dy) > 14.0f)
                    continue;

                float dx = e.PosX - observerPos.x;
                float dz = e.PosZ - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq > maxGunRSq || distSq >= bestDistSq)
                    continue;

                if (!AiCore.AreEnemyFactions(observerFaction, e.Faction))
                    continue;

                bestDistSq = distSq;
                soundPos = new Vector3(e.PosX, e.PosY, e.PosZ);
                isGunfire = true;
                found = true;
            }

            float stepMaskMult = ComputeFootstepMaskMultiplier(rain01, deafening01);
            for (int i = 0; i < FootstepRingSize; i++)
            {
                ref FootstepEntry fe = ref _footstepRing[i];
                if (fe.SoldierPtr == IntPtr.Zero)
                    continue;

                float age = now - fe.StepTime;
                if (age < 0f || age > 1.8f)
                    continue;

                float dy = fe.Pos.y - observerPos.y;
                if (AiCore.Abs(dy) > 4.5f)
                    continue;

                float maxR = AiCore.Min(20.0f, fe.AudibleRadius * stepMaskMult);
                float dx = fe.Pos.x - observerPos.x;
                float dz = fe.Pos.z - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq > maxR * maxR || distSq >= bestDistSq)
                    continue;

                if (!AiCore.AreEnemyFactions(observerFaction, fe.Faction))
                    continue;

                bestDistSq = distSq;
                soundPos = fe.Pos;
                isGunfire = false;
                found = true;
            }

            for (int i = 0; i < VoiceCueRingSize; i++)
            {
                ref FootstepEntry ve = ref _voiceCueRing[i];
                if (ve.SoldierPtr == IntPtr.Zero)
                    continue;

                float age = now - ve.StepTime;
                if (age < 0f || age > 2.4f)
                    continue;

                float dy = ve.Pos.y - observerPos.y;
                if (AiCore.Abs(dy) > 5.0f)
                    continue;

                float maxR = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(ve.AudibleRadius > 17.5f, rain01, deafening01);
                float dx = ve.Pos.x - observerPos.x;
                float dz = ve.Pos.z - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq > maxR * maxR || distSq >= bestDistSq)
                    continue;

                if (!AiCore.AreEnemyFactions(observerFaction, ve.Faction))
                    continue;

                bestDistSq = distSq;
                soundPos = ve.Pos;
                isGunfire = false;
                found = true;
            }

            if (!found)
                return false;

            soundDist = AiCore.Sqrt(bestDistSq);
            return true;
        }

        private struct FriendlyFireCueEntry
        {
            public IntPtr ShooterPtr;
            public IntPtr SquadPtr;
            public Vector3 Pos;
            public Vector3 FlatDir;
            public string Faction;
            public float FiredTime;
            public bool IsHumanPlayer;
            public bool IsDisguised;
        }

        private const int FriendlyCueRingSize = 16;
        private const int FriendlyCueRingMask = FriendlyCueRingSize - 1;
        private static readonly FriendlyFireCueEntry[] _friendlyCueRing = new FriendlyFireCueEntry[FriendlyCueRingSize];
        private static int _friendlyCueRingHead;

        private static void RecordFriendlyGunfireCue(
            IntPtr shooterPtr,
            IntPtr squadPtr,
            Vector3 pos,
            Vector3 flatDir,
            string fac,
            float now,
            bool isHumanPlayer,
            bool isDisguised)
        {
            if (shooterPtr == IntPtr.Zero || string.IsNullOrEmpty(fac))
                return;

            for (int i = 0; i < FriendlyCueRingSize; i++)
            {
                if (_friendlyCueRing[i].ShooterPtr == shooterPtr)
                {
                    _friendlyCueRing[i].SquadPtr = squadPtr;
                    _friendlyCueRing[i].Pos = pos;
                    _friendlyCueRing[i].FlatDir = flatDir;
                    _friendlyCueRing[i].Faction = fac;
                    _friendlyCueRing[i].FiredTime = now;
                    _friendlyCueRing[i].IsHumanPlayer = isHumanPlayer;
                    _friendlyCueRing[i].IsDisguised = isDisguised;
                    return;
                }
            }

            int slot = _friendlyCueRingHead & FriendlyCueRingMask;
            _friendlyCueRingHead = (slot + 1) & FriendlyCueRingMask;
            _friendlyCueRing[slot] = new FriendlyFireCueEntry
            {
                ShooterPtr = shooterPtr,
                SquadPtr = squadPtr,
                Pos = pos,
                FlatDir = flatDir,
                Faction = fac,
                FiredTime = now,
                IsHumanPlayer = isHumanPlayer,
                IsDisguised = isDisguised
            };
        }

        internal static bool TryGetFriendlyGunfireGlanceDirection(
            IntPtr observerPtr,
            Vector3 observerPos,
            string observerFaction,
            IntPtr observerSquadPtr,
            float now,
            out Vector3 glanceDir)
        {
            glanceDir = Vector3.zero;
            if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableLocalContactCallouts) ||
                observerPtr == IntPtr.Zero ||
                string.IsNullOrEmpty(observerFaction))
            {
                return false;
            }

            int botHashMod100 = (AiCore.GetDeterministicHash(observerPtr, 131) & 0x7FFFFFFF) % 100;
            int jitterSeed = ((AiCore.GetDeterministicHash(observerPtr, 173) & 0x7FFFFFFF) % 15) - 7;

            float bestScore = float.MaxValue;
            Vector3 bestFlatDir = Vector3.zero;
            float bestJitterDeg = 0f;
            bool found = false;

            for (int i = 0; i < FriendlyCueRingSize; i++)
            {
                ref FriendlyFireCueEntry e = ref _friendlyCueRing[i];
                if (e.ShooterPtr == IntPtr.Zero ||
                    e.ShooterPtr == observerPtr ||
                    string.IsNullOrEmpty(e.Faction) ||
                    !AiCore.AreSameSideFactions(observerFaction, e.Faction))
                {
                    continue;
                }

                bool sameSquad = observerSquadPtr != IntPtr.Zero && e.SquadPtr == observerSquadPtr;
                float age = now - e.FiredTime;
                float absDy = Mathf.Abs(e.Pos.y - observerPos.y);
                float dx = e.Pos.x - observerPos.x;
                float dz = e.Pos.z - observerPos.z;
                float horizDistSq = dx * dx + dz * dz;

                if (VisionAcousticsPolicy.EvaluateFriendlyGunfireGlanceEligibility(
                        featureEnabled: true,
                        observerHasActiveContact: false,
                        cueIsHumanPlayer: e.IsHumanPlayer,
                        cueIsDisguised: e.IsDisguised,
                        sameSquad: sameSquad,
                        cueAgeSec: age,
                        absDy: absDy,
                        horizDistSq: horizDistSq,
                        botHashMod100: botHashMod100,
                        jitterSeedSigned7: jitterSeed,
                        out float score,
                        out float jDeg) &&
                    score < bestScore)
                {
                    bestScore = score;
                    bestFlatDir = e.FlatDir;
                    bestJitterDeg = jDeg;
                    found = true;
                }
            }

            if (!found)
                return false;

            double rad = bestJitterDeg * (Math.PI / 180.0);
            float c = (float)Math.Cos(rad);
            float sn = (float)Math.Sin(rad);
            Vector3 rotated = new Vector3(
                bestFlatDir.x * c + bestFlatDir.z * sn,
                0f,
                -bestFlatDir.x * sn + bestFlatDir.z * c);
            float sq = rotated.sqrMagnitude;
            if (sq <= 0.0001f)
                return false;

            glanceDir = rotated / Mathf.Sqrt(sq);
            return true;
        }

        public static void RecordSoldierFired(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero) return;
            float now = Time.time;
            IntPtr ptr = s.Pointer;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return;

            h.Vision.LastFiredTime = now;
            if (h.Tr == null)
                return;

            Vector3 pos = h.Tr.position;
            string fac = AiCore.GetCachedFaction(h, now);
            RecordAcousticEventInternal(ptr, pos, fac, now, 200.0f, false);

            if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableLocalContactCallouts))
            {
                Vector3 aimDir = AiCore.GetCachedForward(h, AiCore.FastFrameCount);
                if (AiCore.IsLocalPlayerSoldier(s) &&
                    AiCore.IsUnityAlive(ResourcesManager.mainCamera) &&
                    ResourcesManager.mainCamera.transform != null)
                {
                    aimDir = ResourcesManager.mainCamera.transform.forward;
                }

                aimDir.y = 0f;
                float dirSq = aimDir.sqrMagnitude;
                if (dirSq > 0.0025f)
                {
                    Vector3 flatDir = aimDir / Mathf.Sqrt(dirSq);
                    bool isHuman = AiCore.IsAnyHumanPlayerSoldier(h);
                    bool isDisguised = isHuman && h.Vision.IsDisguisedInEnemyUniform;
                    IntPtr sqPtr = s.joinedSquad != null ? s.joinedSquad.Pointer : IntPtr.Zero;
                    RecordFriendlyGunfireCue(ptr, sqPtr, pos, flatDir, fac, now, isHuman, isDisguised);
                }
            }
        }

        public static void RecordTurretFired(TurretGun gun, Vehicle rootVeh, Soldier gunner)
        {
            if (ReferenceEquals(gun, null) || gun.Pointer == IntPtr.Zero)
                return;

            float now = Time.time;
            string fac = null;
            if (!ReferenceEquals(gunner, null) && gunner != null && gunner.Pointer != IntPtr.Zero)
            {
                AiCore.SoldierFastHandles gh = AiCore.GetOrCreateSoldierHandles(gunner);
                if (gh != null)
                {
                    gh.Vision.LastFiredTime = now;
                    fac = AiCore.GetCachedFaction(gh, now);
                }
            }

            if (!ReferenceEquals(rootVeh, null) && rootVeh != null && rootVeh.Pointer != IntPtr.Zero)
            {
                AiCore.VehicleFastHandles rvh = AiCore.GetOrCreateVehicleHandles(rootVeh);
                if (rvh != null)
                    rvh.LastTurretFiredTime = now;
                if (string.IsNullOrEmpty(fac))
                    fac = AiCore.InternFaction(rootVeh.GetVehicleFaction());
            }

            Transform tr = gun.transform != null
                ? gun.transform
                : (!ReferenceEquals(rootVeh, null) && rootVeh != null ? rootVeh.transform : null);
            if (tr == null)
                return;

            float playerAudDist = 250.0f;
            try
            {
                AudioSource src = gun.audioSource;
                if (src != null && src.Pointer != IntPtr.Zero && src.maxDistance >= 100.0f)
                    playerAudDist = src.maxDistance;
            }
            catch { }
            float audibleRadius = playerAudDist >= 400.0f ? 340.0f : (playerAudDist >= 300.0f ? 260.0f : 200.0f);
            RecordAcousticEventInternal(gun.Pointer, tr.position, fac, now, audibleRadius, false);
        }

        public static void RecordExplosionSound(Vector3 pos, float blastRadius, Soldier attacker, string fallbackFaction = null)
        {
            if (blastRadius < 0.35f)
                return;

            float now = Time.time;
            string fac = (!ReferenceEquals(attacker, null) && attacker != null && attacker.Pointer != IntPtr.Zero)
                ? AiCore.GetCachedFaction(attacker)
                : (!string.IsNullOrEmpty(fallbackFaction) ? AiCore.InternFaction(fallbackFaction) : null);
            float audibleRadius = blastRadius >= 6.0f ? 290.0f : 235.0f;

            // Coalesce multi-rocket/mortar salvos landing within 12m & 0.85s so a barrage doesn't evict live shooters
            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry existing = ref _gunfireRing[i];
                if (!existing.IsExplosionImpact || existing.ShooterPtr == IntPtr.Zero)
                    continue;

                float dx = existing.PosX - pos.x;
                float dy = existing.PosY - pos.y;
                float dz = existing.PosZ - pos.z;
                if (now - existing.FiredTime <= 0.85f &&
                    (dx * dx + dy * dy + dz * dz) <= 12.0f * 12.0f)
                {
                    existing.PosX = pos.x;
                    existing.PosY = pos.y;
                    existing.PosZ = pos.z;
                    if (!string.IsNullOrEmpty(fac))
                        existing.Faction = fac;
                    existing.FiredTime = now;
                    if (audibleRadius > existing.MaxAudibleRadius)
                        existing.MaxAudibleRadius = audibleRadius;
                    return;
                }
            }

            int seq = _explosionSeqCounter++;
            if (_explosionSeqCounter > 1000000)
                _explosionSeqCounter = 1;
            RecordAcousticEventInternal(new IntPtr(-1000 - seq), pos, fac, now, audibleRadius, true);
        }

        private static readonly RecentGunfireEntry[] _gunfireRing = new RecentGunfireEntry[VisionAcousticsPolicy.GunfireRingSize];
        private static int _gunfireRingHead;
        private static float _lastExplosionRecordedTime = -999f;
        private static int _explosionSeqCounter = 1;

        private static void RecordAcousticEventInternal(
            IntPtr sourceKey,
            Vector3 pos,
            string fac,
            float now,
            float maxAudibleRadius,
            bool isExplosionImpact)
        {
            VisionAcousticsPolicy.RecordAcousticRingEntry(
                _gunfireRing,
                ref _gunfireRingHead,
                ref _lastExplosionRecordedTime,
                sourceKey,
                pos.x,
                pos.y,
                pos.z,
                fac,
                now,
                maxAudibleRadius,
                isExplosionImpact);
        }

        public static float ComputeGunfireRainMaskMultiplier(float rain01)
        {
            return rain01 > 0.05f ? AiCore.Lerp(1.0f, 0.78f, AiCore.Clamp01(rain01)) : 1.0f;
        }

        /// <summary>
        /// Zero-allocation scan over recent explosions and local weapons fire computing observer ear-ringing /
        /// ambient acoustic masking in [0..1]: 0.35 = nearby small arms, 0.50 = heavy turret fire,
        /// 0.35..0.85 = nearby grenade/mortar/rocket blasts (up to 45m / 4.5s),
        /// 0.45..1.0 = close heavy artillery / bomb blasts (up to 75m / 7.0s).
        /// </summary>
        public static float ComputeAmbientAcousticDeafening01(Vector3 observerPos, float now, bool explosionsOnly = false)
        {
            if (explosionsOnly && (_lastExplosionRecordedTime < -100f || now < _lastExplosionRecordedTime || now - _lastExplosionRecordedTime > 7.2f))
                return 0f;

            float maxDeaf = 0f;
            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                if (e.ShooterPtr == IntPtr.Zero)
                    continue;

                float age = now - e.FiredTime;
                if (age < 0f || age > 7.0f)
                    continue;

                float dx = e.PosX - observerPos.x;
                float dy = e.PosY - observerPos.y;
                float dz = e.PosZ - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                float contrib = 0f;

                if (e.IsExplosionImpact)
                {
                    if (e.MaxAudibleRadius >= 280.0f)
                    {
                        if (distSq <= 75.0f * 75.0f)
                        {
                            float dist = AiCore.Sqrt(distSq);
                            float distFactor = dist <= 30.0f ? 1.0f : AiCore.Lerp(1.0f, 0.45f, (dist - 30.0f) / 45.0f);
                            float timeFactor = age <= 2.5f ? 1.0f : AiCore.Clamp01(1.0f - (age - 2.5f) / 4.5f);
                            contrib = distFactor * timeFactor;
                        }
                    }
                    else if (age <= 4.5f && distSq <= 45.0f * 45.0f)
                    {
                        float dist = AiCore.Sqrt(distSq);
                        float distFactor = dist <= 18.0f ? 0.85f : AiCore.Lerp(0.85f, 0.35f, (dist - 18.0f) / 27.0f);
                        float timeFactor = age <= 1.5f ? 1.0f : AiCore.Clamp01(1.0f - (age - 1.5f) / 3.0f);
                        contrib = distFactor * timeFactor;
                    }
                }
                else if (!explosionsOnly && age <= 3.0f)
                {
                    if (e.MaxAudibleRadius >= 250.0f)
                    {
                        if (distSq <= 38.0f * 38.0f)
                        {
                            float timeFactor = age <= 1.5f ? 1.0f : AiCore.Clamp01(1.0f - (age - 1.5f) / 1.5f);
                            contrib = 0.50f * timeFactor;
                        }
                    }
                    else if (distSq <= 35.0f * 35.0f)
                    {
                        contrib = 0.35f;
                    }
                }

                if (contrib > maxDeaf)
                {
                    maxDeaf = contrib;
                    if (maxDeaf >= 0.999f)
                        return 1.0f;
                }
            }

            return AiCore.Clamp01(maxDeaf);
        }

        public static float ComputeFootstepMaskMultiplier(float rain01, float deafening01)
        {
            float rainMult = rain01 > 0.05f ? AiCore.Lerp(1.0f, 0.55f, AiCore.Clamp01(rain01)) : 1.0f;
            float d = AiCore.Clamp01(deafening01);
            float combatMult = d <= 0.35f
                ? AiCore.Lerp(1.0f, 0.62f, d / 0.35f)
                : AiCore.Lerp(0.62f, 0.15f, (d - 0.35f) / 0.65f);
            return AiCore.Max(0.12f, rainMult * combatMult);
        }

        public static float ComputeGunfireMaskMultiplier(float rain01, float deafening01)
        {
            float rainMult = ComputeGunfireRainMaskMultiplier(rain01);
            float d = AiCore.Clamp01(deafening01);
            float blastMult = d > 0.35f ? AiCore.Lerp(1.0f, 0.55f, (d - 0.35f) / 0.65f) : 1.0f;
            return AiCore.Max(0.45f, rainMult * blastMult);
        }

        public static float ComputeVehicleEngineAudibleRadius(
            float vehicleMaxSoundDist,
            bool isTank,
            bool isMoving,
            float rain01,
            bool loudCombatNear)
        {
            return ComputeVehicleEngineAudibleRadius(vehicleMaxSoundDist, isTank, isMoving, rain01, loudCombatNear ? 0.35f : 0.0f);
        }

        public static float ComputeVehicleEngineAudibleRadius(
            float vehicleMaxSoundDist,
            bool isTank,
            bool isMoving,
            float rain01,
            float deafening01)
        {
            float playerCap = vehicleMaxSoundDist > 10.0f
                ? Mathf.Clamp(vehicleMaxSoundDist, 25.0f, 300.0f)
                : (isTank ? 150.0f : 90.0f);

            float rawRadius;
            if (isMoving)
            {
                float frac = isTank ? 0.74f : 0.65f;
                rawRadius = Mathf.Min(playerCap * frac, isTank ? 155.0f : 95.0f);
            }
            else
            {
                float frac = isTank ? 0.36f : 0.28f;
                rawRadius = Mathf.Min(playerCap * frac, isTank ? 55.0f : 32.0f);
            }

            // Strictly guarantee bots never hear an engine farther than a human player can
            rawRadius = Mathf.Min(rawRadius, playerCap * 0.85f);

            float rainMult = rain01 > 0.05f ? Mathf.Lerp(1.0f, 0.65f, Mathf.Clamp01(rain01)) : 1.0f;
            float d = Mathf.Clamp01(deafening01);
            float combatMult = d <= 0.35f
                ? Mathf.Lerp(1.0f, 0.62f, d / 0.35f)
                : Mathf.Lerp(0.62f, 0.28f, (d - 0.35f) / 0.65f);
            float maskMult = Mathf.Max(0.22f, rainMult * combatMult);
            return rawRadius * maskMult;
        }

        /// <summary>
        /// Pure L1-cache scan over the 64 most recent weapon shooters (zero IL2CPP calls, zero heap allocations).
        /// Strictly excludes explosion impact points so nearby shell craters never masquerade as close enemy riflemen
        /// during melee or field-bandage safety checks.
        /// </summary>
        public static bool TryGetNearestEnemyGunfire(
            Vector3 observerPos,
            string observerFaction,
            float maxRadius,
            float maxAgeSeconds,
            out float nearestDist)
        {
            if (TryGetNearestEnemyGunfirePosition(observerPos, observerFaction, maxRadius, maxAgeSeconds, out Vector3 gunfirePos))
            {
                nearestDist = AiCore.VecDist(in gunfirePos, in observerPos);
                return true;
            }

            nearestDist = -1f;
            return false;
        }

        /// <summary>
        /// Zero-allocation scan over the live acoustic ring buffer returning the 3D muzzle origin
        /// of the nearest recent unexpired non-explosion enemy weapon report.
        /// </summary>
        public static bool TryGetNearestEnemyGunfirePosition(
            Vector3 observerPos,
            string observerFaction,
            float maxRadius,
            float maxAgeSeconds,
            out Vector3 gunfirePos)
        {
            gunfirePos = AiCore.VecZero;
            if (string.IsNullOrEmpty(observerFaction) || maxRadius <= 0f)
                return false;

            float now = AiCore.FastTime;
            float blastDeaf01 = ComputeAmbientAcousticDeafening01(observerPos, now, explosionsOnly: true);
            float gunMaskMult = ComputeGunfireMaskMultiplier(AiCore.RainIntensity01, blastDeaf01);
            float maxDistSq = maxRadius * maxRadius;
            float bestDistSq = maxDistSq + 1f;
            bool found = false;

            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                if (e.ShooterPtr == IntPtr.Zero || e.IsExplosionImpact)
                    continue;

                float age = now - e.FiredTime;
                if (age < 0f || age > maxAgeSeconds)
                    continue;

                float entryCap = (e.MaxAudibleRadius > 0f ? e.MaxAudibleRadius : 200.0f) * gunMaskMult;
                float allowedSq = AiCore.Min(maxDistSq, entryCap * entryCap);

                float dx = e.PosX - observerPos.x;
                float dy = e.PosY - observerPos.y;
                float dz = e.PosZ - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq >= bestDistSq || distSq > allowedSq)
                    continue;

                if (!AiCore.AreEnemyFactions(observerFaction, e.Faction))
                    continue;

                bestDistSq = distSq;
                gunfirePos = new Vector3(e.PosX, e.PosY, e.PosZ);
                found = true;
            }

            return found;
        }

        /// <summary>
        /// Zero-allocation scan over the 64-entry live acoustic ring buffer to compute the dominant
        /// incoming enemy weapon/shellfire direction weighted by proximity and recency.
        /// Ensures infantry take cover on the leeward side of actual incoming weapons fire even when
        /// their own <c>visibleTarget</c> is null or occluded behind the wall/parapet!
        /// </summary>
        public static bool TryGetDominantEnemyGunfireDirection(
            Vector3 observerPos,
            string observerFaction,
            float maxRadius,
            float maxAgeSeconds,
            out Vector3 fireDir,
            out float nearestDist)
        {
            return TryGetDominantEnemyGunfireDirection(
                observerPos,
                observerFaction,
                maxRadius,
                maxAgeSeconds,
                out fireDir,
                out nearestDist,
                out _);
        }

        /// <summary>
        /// Zero-allocation scan over the 64-entry live acoustic ring buffer to compute the dominant
        /// incoming enemy weapon/shellfire direction weighted by proximity and recency, plus circular
        /// resultant coherence to detect multi-directional crossfire (&gt; 70 deg spread).
        /// When in crossfire, returns the single highest-threat shooter direction rather than an
        /// averaged bisector pointing between shooters!
        /// </summary>
        public static bool TryGetDominantEnemyGunfireDirection(
            Vector3 observerPos,
            string observerFaction,
            float maxRadius,
            float maxAgeSeconds,
            out Vector3 fireDir,
            out float nearestDist,
            out bool isCrossfire)
        {
            fireDir = Vector3.zero;
            nearestDist = -1f;
            isCrossfire = false;
            if (string.IsNullOrEmpty(observerFaction) || maxRadius <= 0f || maxAgeSeconds <= 0f)
                return false;

            float now = Time.time;
            float blastDeaf01 = ComputeAmbientAcousticDeafening01(observerPos, now, explosionsOnly: true);
            float gunMaskMult = ComputeGunfireMaskMultiplier(AiCore.RainIntensity01, blastDeaf01);
            float maxDistSq = maxRadius * maxRadius;
            float bestDistSq = maxDistSq + 1f;
            Vector3 weightedSum = Vector3.zero;
            float totalWeight = 0f;
            float bestSingleWeight = -1f;
            Vector3 bestSingleDir = Vector3.zero;
            int shooterCount = 0;

            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                // Strictly exclude explosion impacts: a shell crater landing behind a wall/trench is an IMPACT point,
                // never the muzzle origin of incoming fire (which would invert leeward wall cover 180 deg into the enemy!).
                if (e.ShooterPtr == IntPtr.Zero || e.IsExplosionImpact)
                    continue;

                float age = now - e.FiredTime;
                if (age < 0f || age > maxAgeSeconds)
                    continue;

                float entryCap = (e.MaxAudibleRadius > 0f ? e.MaxAudibleRadius : 200.0f) * gunMaskMult;
                float allowedSq = Mathf.Min(maxDistSq, entryCap * entryCap);

                float dx = e.PosX - observerPos.x;
                float dy = e.PosY - observerPos.y;
                float dz = e.PosZ - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq < 0.25f || distSq > allowedSq)
                    continue;

                if (!AiCore.AreEnemyFactions(observerFaction, e.Faction))
                    continue;

                if (distSq < bestDistSq)
                    bestDistSq = distSq;

                float horizLen = Mathf.Sqrt(dx * dx + dz * dz);
                if (horizLen < 0.25f)
                    continue;

                float invHoriz = 1.0f / horizLen;
                float ux = dx * invHoriz;
                float uz = dz * invHoriz;

                float freshness = 1.25f - 0.75f * (age / maxAgeSeconds);
                float weight = freshness / (12.0f + distSq);
                weightedSum.x += ux * weight;
                weightedSum.z += uz * weight;
                totalWeight += weight;
                shooterCount++;

                if (weight > bestSingleWeight)
                {
                    bestSingleWeight = weight;
                    bestSingleDir = new Vector3(ux, 0f, uz);
                }
            }

            if (totalWeight > 1e-10f && bestDistSq <= maxDistSq)
            {
                float resultantMag = Mathf.Sqrt(weightedSum.sqrMagnitude);
                float coherence = resultantMag / totalWeight;
                isCrossfire = shooterCount >= 2 && coherence < 0.82f;
                fireDir = (isCrossfire || resultantMag <= 1e-6f) ? bestSingleDir : weightedSum.normalized;
                nearestDist = Mathf.Sqrt(bestDistSq);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Zero-allocation L1-cache scan over the 64-entry acoustic ring buffer for recent explosion impacts
        /// (artillery shells, tank HE, mortars, grenades, satchel charges) near <paramref name="observerPos"/>.
        /// Used so tanks, combat vehicles, and exposed emplacement gunners can evade active shelling/explosions.
        /// </summary>
        public static bool TryGetNearestRecentExplosion(
            Vector3 observerPos,
            float maxRadius,
            float maxAgeSeconds,
            out Vector3 blastPos,
            out float nearestDist)
        {
            blastPos = Vector3.zero;
            nearestDist = -1f;
            if (maxRadius <= 0f || maxAgeSeconds <= 0f)
                return false;

            float now = Time.time;
            float maxDistSq = maxRadius * maxRadius;
            float bestDistSq = maxDistSq + 1f;
            bool found = false;

            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                if (!e.IsExplosionImpact || e.ShooterPtr == IntPtr.Zero)
                    continue;

                float age = now - e.FiredTime;
                if (age < 0f || age > maxAgeSeconds)
                    continue;

                float dx = e.PosX - observerPos.x;
                float dy = e.PosY - observerPos.y;
                float dz = e.PosZ - observerPos.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq >= bestDistSq || distSq > maxDistSq)
                    continue;

                bestDistSq = distSq;
                blastPos = new Vector3(e.PosX, e.PosY, e.PosZ);
                found = true;
            }

            if (found)
            {
                nearestDist = Mathf.Sqrt(bestDistSq);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Pure L1-cache acoustic watch-sector query for stationary/defending troops: hears enemy small-arms (~140m),
        /// tank cannons / static emplacements (~210m), and damaging explosions / artillery (~225-260m).
        /// </summary>
        public static bool TryGetAudibleBattleDirection(
            Vector3 observerPos,
            string observerFaction,
            float maxWeaponAgeSeconds,
            float maxExplosionAgeSeconds,
            out Vector3 toBattleHorizontal,
            out float effectiveDistSq)
        {
            toBattleHorizontal = Vector3.zero;
            effectiveDistSq = float.MaxValue;
            if (string.IsNullOrEmpty(observerFaction))
                return false;

            float now = Time.time;
            float rainMult = ComputeGunfireRainMaskMultiplier(AiCore.RainIntensity01);
            float blastDeaf01 = ComputeAmbientAcousticDeafening01(observerPos, now, explosionsOnly: true);
            float weaponMaskMult = ComputeGunfireMaskMultiplier(AiCore.RainIntensity01, blastDeaf01);
            bool found = false;

            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                if (e.ShooterPtr == IntPtr.Zero)
                    continue;

                float maxAge = e.IsExplosionImpact ? maxExplosionAgeSeconds : maxWeaponAgeSeconds;
                float age = now - e.FiredTime;
                if (age < 0f || age > maxAge)
                    continue;

                float dx = e.PosX - observerPos.x;
                float dz = e.PosZ - observerPos.z;
                float horizSq = dx * dx + dz * dz;
                float rawCap = e.MaxAudibleRadius > 0f ? e.MaxAudibleRadius : 200.0f;
                float cap = rawCap * (e.IsExplosionImpact ? rainMult : weaponMaskMult);
                if (horizSq > cap * cap || horizSq < (e.IsExplosionImpact ? 36.0f * 36.0f : 1.0f))
                    continue;

                float weightMult;
                if (!e.IsExplosionImpact)
                {
                    if (!AiCore.AreEnemyFactions(observerFaction, e.Faction))
                        continue;
                    weightMult = cap >= 190.0f ? 0.85f : 1.05f; // Heavy cannons/MGs carry unmistakable directional authority
                }
                else
                {
                    // Distant explosions (>= 36m) orient sentries toward active shelling/battles without letting
                    // nearby overshot shell craters outrank live enemy shooters or spotted squads in front.
                    bool isEnemyOrUnattributed = string.IsNullOrEmpty(e.Faction) ||
                                                 AiCore.AreEnemyFactions(observerFaction, e.Faction);
                    weightMult = isEnemyOrUnattributed ? 1.75f : 2.15f;
                }

                float agePenalty = 1.0f + 0.45f * (age / Mathf.Max(0.5f, maxAge));
                float candEffSq = horizSq * weightMult * agePenalty;
                if (candEffSq < effectiveDistSq)
                {
                    effectiveDistSq = candEffSq;
                    toBattleHorizontal = new Vector3(dx, 0f, dz);
                    found = true;
                }
            }

            return found;
        }

        public static bool HasFiredRecently(Soldier s, float windowSeconds = 4.5f)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return false;

            float now = AiCore.FastTime;
            if (s.pressTriggerRequest)
            {
                h.Vision.LastFiredTime = now;
                return true;
            }

            float firedAt = h.Vision.LastFiredTime;
            if (firedAt > 0f)
            {
                float elapsed = now - firedAt;
                return elapsed >= 0f && elapsed <= windowSeconds;
            }
            return false;
        }

        internal static int CopyRecentEnemyAcousticContacts(
            int sideIdx,
            float now,
            Vector3[] friendlyPts,
            int friendlyCount,
            Vector3[] outPos,
            int maxCount)
        {
            if (outPos == null || maxCount <= 0 || friendlyPts == null || friendlyCount <= 0)
                return 0;

            int limit = Math.Min(maxCount, outPos.Length);
            int fLimit = Math.Min(friendlyCount, friendlyPts.Length);
            int count = 0;

            for (int i = 0; i < VisionAcousticsPolicy.GunfireRingSize && count < limit; i++)
            {
                ref RecentGunfireEntry e = ref _gunfireRing[i];
                float age = now - e.FiredTime;
                if (age < 0f || age > 9.0f || string.IsNullOrEmpty(e.Faction))
                    continue;
                if (EmergentRuntimeBridge.ResolveSideIndex(e.Faction) == sideIdx)
                    continue;
                if ((e.PosX * e.PosX + e.PosZ * e.PosZ) <= 1f || float.IsNaN(e.PosX) || float.IsNaN(e.PosZ))
                    continue;

                float hearR = Mathf.Min(145f, Mathf.Max(55f, e.MaxAudibleRadius));
                float hearSq = hearR * hearR;
                bool audible = false;
                for (int f = 0; f < fLimit; f++)
                {
                    float dx = friendlyPts[f].x - e.PosX;
                    float dz = friendlyPts[f].z - e.PosZ;
                    if (dx * dx + dz * dz <= hearSq)
                    {
                        audible = true;
                        break;
                    }
                }
                if (!audible)
                    continue;

                bool dup = false;
                for (int k = 0; k < count; k++)
                {
                    float dx = outPos[k].x - e.PosX;
                    float dz = outPos[k].z - e.PosZ;
                    if (dx * dx + dz * dz <= 32f * 32f)
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup)
                    outPos[count++] = new Vector3(e.PosX, 0f, e.PosZ);
            }

            return count;
        }

        public static float GetFiringVisibilityBonus(Soldier s)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null) return 0f;
            float duration = VisionConfig.FiringRevealDuration.Value;
            if (duration <= 0f) return 0f;

            // Stalker Marksmen have a 35% shorter firing reveal window when shooting from crouch/prone cover
            if (s.m_pose >= SoldierPose.Crouch &&
                VeteranAndTacticsPatches.GetPersonality(s) == VeteranAndTacticsPatches.SoldierPersonality.Marksman_Stalker)
            {
                duration *= 0.65f;
            }

            float now = Time.time;
            if (s.pressTriggerRequest)
                h.Vision.LastFiredTime = now;

            float firedAt = h.Vision.LastFiredTime;
            float elapsed = firedAt > 0f ? (now - firedAt) : 999f;

            byte matClass = h.Vision.LastCoverMaterialClass;
            if ((s.pressTriggerRequest || (firedAt > 0f && elapsed <= duration)) &&
                (now >= h.Vision.NextCoverMaterialProbeTime || now < h.Vision.NextCoverMaterialProbeTime - 2.0f))
            {
                h.Vision.NextCoverMaterialProbeTime = now + 0.75f;
                matClass = CoverAndStancePolicy.MaterialUnknown;
                if (AiCore.IsUnityAlive(h.Tr))
                {
                    Vector3 fwd = AiCore.GetCachedForward(h, AiCore.FastFrameCount);
                    Vector3 origin = AiCore.GetCachedPosition(h, AiCore.FastFrameCount) + Vector3.up * 0.95f;
                    if (AiCore.RaycastEnvironment(origin, fwd, 1.65f, h.RootTr, out RaycastHit coverHit, ignoreVehicles: true))
                    {
                        matClass = AiCore.GetHitImpactMaterialClass(in coverHit);
                    }
                    else if (AiCore.IsOnCoverFast(h) ||
                             (s.m_pose >= SoldierPose.Crouch && AiCore.GetCachedCamoMultiplier(h, now) < 0.92f))
                    {
                        matClass = CoverAndStancePolicy.MaterialConcealment;
                    }
                }
                h.Vision.LastCoverMaterialClass = matClass;
            }

            bool shooterSoftOrFoliage = matClass == CoverAndStancePolicy.MaterialConcealment ||
                                       matClass == CoverAndStancePolicy.MaterialSoft;
            bool shooterHardCover = matClass == CoverAndStancePolicy.MaterialHard;

            return VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(
                VisionConfig.FiringSightRangeBonus.Value,
                duration,
                elapsed,
                s.pressTriggerRequest,
                AiCore.UsingBipodFast(s),
                s.hasMg || h.Combat.CachedIsMachineGunner,
                shooterSoftOrFoliage,
                shooterHardCover,
                _currentObserverFacingFlashWithin35Deg);
        }

        public static void ClearVisionCaches()
        {
            Array.Clear(_gunfireRing, 0, VisionAcousticsPolicy.GunfireRingSize);
            _gunfireRingHead = 0;
            _lastExplosionRecordedTime = -999f;
            Array.Clear(_footstepRing, 0, FootstepRingSize);
            _footstepRingHead = 0;
            Array.Clear(_voiceCueRing, 0, VoiceCueRingSize);
            _voiceCueRingHead = 0;
            Array.Clear(_friendlyCueRing, 0, FriendlyCueRingSize);
            _friendlyCueRingHead = 0;
            _nextCleanupTime = 0f;
        }

        public static void CleanupExpiredFiringRecords()
        {
            float now = AiCore.FastTime;
            if (now <= _nextCleanupTime && _nextCleanupTime - now <= 30f)
                return;

            if (AiCore.IsHeavyWorkFrame() && now < _nextCleanupTime + 1.0f)
                return;

            _nextCleanupTime = now + 15f;

            if (AiCore.IsHotEnabled(AiCore.HotFlag.DebugLogging) && TotalSightChecks > 0)
            {
                AiCore.LogDebug(
                    "SightStats",
                    $"SightChecks={TotalSightChecks}, BlockedFOV={BlockedByFOV}, BlockedRange={BlockedByRange}, ScopeBoosts={BoostedByScope}, BlockedPlane={BlockedPlaneSpot}",
                    15.0f);
            }
        }

        // =====================================================================
        // 1. Track Individual Weapon Firing (Muzzle Flash / Gunshot Reveal)
        // =====================================================================
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.StartFire))]
        public static class Soldier_StartFire_Patch
        {
            public static bool Prefix(Soldier __instance, out bool __state)
            {
                __state = true;
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __instance == null)
                        return true;

                    if (SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(
                            BattleManager.isBattleEnded,
                            __instance.IsAI(),
                            AiCore.IsAnyHumanPlayerSoldier(__instance)))
                    {
                        __instance.SetGunTriggerPressed(false);
                        __state = false;
                        return false;
                    }

                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableWallShootingPrevention))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (AiCore.IsAnyHumanPlayerSoldier(h) || AiCore.IsSoldierInVehicleOrTransition(__instance) || !AiCore.IsLocallyOwnedBot(h))
                        return true;

                    IntPtr visPtr = (h != null && h.Ai != null) ? AiCore.GetRawVisibleTargetPtr(h.Ai) : IntPtr.Zero;
                    bool targetIsVehicle = visPtr != IntPtr.Zero &&
                                           AiCore.TryResolveSpottableByPtr(visPtr, out AiCore.SoldierFastHandles visSolH, out AiCore.VehicleFastHandles visVh, out bool visNonUnit) &&
                                           (visVh != null
                                               ? visVh.IsWheeledOrTank
                                               : (visSolH == null && visNonUnit &&
                                                  (AiCore.GetCachedSpottableByPtr(visPtr)?.IsWheeledVehicleOrTank() ?? false)));
                    if (VeteranAndTacticsPatches.IsBotGunClippedThroughWall(__instance, targetIsVehicle, shooterH: h))
                    {
                        __instance.SetGunTriggerPressed(false);
                        VeteranAndTacticsPatches.IncrementWallsBlocked();
                        __state = false;
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Soldier __instance, bool __state)
            {
                try
                {
                    if (BehaviorTelemetry.IsEnabled && __instance != null && (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __state))
                        BehaviorTelemetry.RecordSoldierShot(__instance);
                    if (!__state || !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || __instance == null) return;
                    RecordSoldierFired(__instance);
                    float nowFire = AiCore.FastTime;
                    AiCore.SoldierFastHandles fireH = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (fireH != null && nowFire >= fireH.Veterancy.NextFireXpTime)
                    {
                        fireH.Veterancy.NextFireXpTime = nowFire + CombatAndSupportPolicy.VeteranFireBurstCooldownSeconds;
                        VeteranAndTacticsPatches.AddCombatExperienceBonus(__instance, CombatAndSupportPolicy.VeteranFireBurstXpSeconds);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.TryPlayStepSound))]
        public static class Soldier_TryPlayStepSound_Patch
        {
            public static void Postfix(Soldier __instance, bool __result)
            {
                try
                {
                    if (!__result ||
                        !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                        !AiCore.IsUnityAlive(__instance) ||
                        AiCore.IsSoldierInVehicleOrTransition(__instance) ||
                        AiCore.HasSurrendedFast(__instance))
                    {
                        return;
                    }

                    AiCore.SoldierFastHandles stepH = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (stepH == null || !AiCore.IsUnityAlive(stepH.Tr) || !AiCore.IsAliveFast(stepH))
                        return;

                    RecordSoldierFootstep(stepH);
                }
                catch { }
            }
        }

        // =====================================================================
        // 2. Infantry Stance, Camouflage & Squad Awareness Sight Calculation
        // =====================================================================
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.CamoDistanceAwareEnemies))]
        [NativeDetourTarget(typeof(Soldier), nameof(Soldier.CamoDistanceAwareEnemies), typeof(bool))]
        public static class Soldier_CamoDistanceAwareEnemies_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate float NativeCamoDistanceAwareEnemiesDelegate(IntPtr selfPtr, byte aware, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeCamoDistanceAwareEnemiesDelegate _nativeDetourDelegate;
            private static NativeCamoDistanceAwareEnemiesDelegate _origCamoDistance;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<Soldier, NativeCamoDistanceAwareEnemiesDelegate>(
                    "NativeMethodInfoPtr_CamoDistanceAwareEnemies_Public_Single_Boolean_0",
                    "CamoDistanceAwareEnemies",
                    "System.Single",
                    NativeCamoDistanceDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origCamoDistance,
                    "System.Boolean");
            }

            private static float NativeCamoDistanceDetour(IntPtr selfPtr, byte aware, IntPtr methodInfo)
            {
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero)
                    return _origCamoDistance != null ? _origCamoDistance(selfPtr, aware, methodInfo) : 0f;

                try
                {
                    AiCore.SoldierFastHandles h = AiCore.TryGetSoldierHandles(selfPtr, out AiCore.SoldierFastHandles existing)
                        ? existing
                        : (AiCore.IsUnityNativePtrAlive(selfPtr)
                            ? AiCore.GetOrCreateSoldierHandles(Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Soldier>(selfPtr))
                            : null);
                    if (h != null && !ReferenceEquals(h.Ref, null))
                        return EvaluateCamoDistance(h, h.Ref, aware != 0);
                }
                catch { }
                return _origCamoDistance != null ? _origCamoDistance(selfPtr, aware, methodInfo) : 0f;
            }

            internal static float EvaluateCamoDistance(AiCore.SoldierFastHandles h, Soldier s, bool aware)
            {
                float now = AiCore.FastTime;
                float camoMultiplier = AiCore.GetCachedCamoMultiplier(h, now);
                float night01 = AiCore.IsHotEnabled(AiCore.HotFlag.EnableRealisticNightDarkness)
                    ? AiCore.NightDarkness01
                    : 0f;
                float rawSinceShot = h.Vision.LastFiredTime > 0f ? (now - h.Vision.LastFiredTime) : 999f;
                bool isExposedStaticGunner = AiCore.ShouldIgnoreVehiclesForTargetLos(h, now);
                float sinceShot = ((AiCore.UsingBipodFast(s) || isExposedStaticGunner) && rawSinceShot <= 2.6f)
                    ? rawSinceShot * (1.85f / 2.6f)
                    : rawSinceShot;
                float firingBonus = night01 > 0.05f ? 0f : GetFiringVisibilityBonus(s);

                return VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(
                    isExposedStaticGunner ? InfantryPose.Standing : AiCore.ToInfantryPose(s.m_pose),
                    aware,
                    AiCore.IsHotEnabled(AiCore.HotFlag.PreserveStanceStealthInCombat),
                    VisionConfig.StandingSightRange.Value,
                    VisionConfig.CrouchingSightRange.Value,
                    VisionConfig.ProneSightRange.Value,
                    VisionConfig.CombatAwareStanceMultiplier.Value,
                    night01,
                    AiCore.VanillaNightFactor,
                    sinceShot,
                    firingBonus,
                    camoMultiplier,
                    GetObserverOpticMultiplier(),
                    AiCore.NightSilentSightFloorMult);
            }

            public static bool Prefix(Soldier __instance, bool __0, ref float __result)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsUnityAlive(__instance))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (h == null)
                        return true;

                    __result = EvaluateCamoDistance(h, __instance, __0);
                    return false;
                }
                catch
                {
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.CamoDistance))]
        [NativeDetourTarget(typeof(Soldier), nameof(Soldier.CamoDistance))]
        public static class Soldier_CamoDistance_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate float NativeCamoDistanceDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeCamoDistanceDelegate _nativeDetourDelegate;
            private static NativeCamoDistanceDelegate _origCamoDistance;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<Soldier, NativeCamoDistanceDelegate>(
                    "NativeMethodInfoPtr_CamoDistance_Public_Virtual_Single_0",
                    "CamoDistance",
                    "System.Single",
                    NativeCamoDistanceDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origCamoDistance);
            }

            private static float NativeCamoDistanceDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero)
                    return _origCamoDistance != null ? _origCamoDistance(selfPtr, methodInfo) : 0f;

                try
                {
                    AiCore.SoldierFastHandles h = AiCore.TryGetSoldierHandles(selfPtr, out AiCore.SoldierFastHandles existing)
                        ? existing
                        : (AiCore.IsUnityNativePtrAlive(selfPtr)
                            ? AiCore.GetOrCreateSoldierHandles(Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Soldier>(selfPtr))
                            : null);
                    if (h != null && !ReferenceEquals(h.Ref, null))
                    {
                        Squad sq = h.Ref.joinedSquad;
                        bool aware = sq == null || sq.Pointer == IntPtr.Zero || sq.IsEnemyAwareOfThisSquad;
                        return Soldier_CamoDistanceAwareEnemies_Patch.EvaluateCamoDistance(h, h.Ref, aware);
                    }
                }
                catch { }
                return _origCamoDistance != null ? _origCamoDistance(selfPtr, methodInfo) : 0f;
            }

            public static bool Prefix(Soldier __instance, ref float __result)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsUnityAlive(__instance))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (h == null)
                        return true;

                    Squad sq = __instance.joinedSquad;
                    bool aware = sq == null || sq.Pointer == IntPtr.Zero || sq.IsEnemyAwareOfThisSquad;
                    __result = Soldier_CamoDistanceAwareEnemies_Patch.EvaluateCamoDistance(h, __instance, aware);
                    return false;
                }
                catch
                {
                    return true;
                }
            }
        }

        // =====================================================================
        // 3. Infantry Observer FOV Cones & Scope Magnification (Creature.CanSee)
        // =====================================================================
        internal static bool IsObserverBlockedByCloseThinWall(
            bool observerOnVehicle,
            Vector3 observerPos,
            Vector3 toTarget,
            float dist,
            Transform observerRoot,
            bool targetIsVehicle)
        {
            if (observerOnVehicle || dist <= 0.30f)
                return false;

            float checkDist = AiCore.Min(0.50f, dist - 0.15f);
            if (checkDist <= 0.05f)
                return false;

            return AiCore.IsDirectionBlockedByEnvironment(
                observerPos,
                AiCore.VecScale(in toTarget, 1f / dist),
                checkDist,
                observerRoot,
                ignoreVehicles: targetIsVehicle);
        }

        [HarmonyPatch(typeof(Creature), nameof(Creature.CanSee))]
        [NativeDetourTarget(typeof(Creature), nameof(Creature.CanSee), typeof(Spottable))]
        public static class Creature_CanSee_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte NativeCanSeeDelegate(IntPtr selfPtr, IntPtr targetPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeCanSeeDelegate _nativeDetourDelegate;
            private static NativeCanSeeDelegate _origCanSee;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<Creature, NativeCanSeeDelegate>(
                    "NativeMethodInfoPtr_CanSee_Public_Boolean_Spottable_0",
                    "CanSee",
                    "System.Boolean",
                    NativeCanSeeDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origCanSee,
                    "Spottable");
            }

            public struct CanSeePatchState
            {
                public long TotalStart;
                internal bool CanRescue;
                internal AiCore.SoldierFastHandles ObsH, TgtSolH;
                internal AiCore.VehicleFastHandles StaticVehH;
                internal Vector3 ObserverPos, TargetPos, ToTarget;
                internal float Dist;
                internal Transform ObsRoot;
            }

            private static bool TryRescueExposedStaticGunnerCanSee(in CanSeePatchState ctx)
            {
                if (!ctx.CanRescue || ctx.Dist <= 0.45f || ctx.ObsH == null || ctx.TgtSolH == null || ctx.StaticVehH == null || ReferenceEquals(ctx.StaticVehH.RootTr, null))
                    return false;

                float nv = AiCore.Clamp01(ctx.ObsH.Ref.GetNightVision());
                float maxSight = ctx.TgtSolH.Ref.CamoDistance() * (0.2f + 0.8f * nv);
                float fogLimit = Corvostudio.SuperDayNightCycle.DayNightCycle.FogVisionLimit;
                if (fogLimit > 0.1f && fogLimit < maxSight)
                    maxSight = fogLimit;
                if (ctx.Dist > maxSight)
                    return false;

                Vector3 dir = AiCore.VecScale(in ctx.ToTarget, 1f / ctx.Dist);
                Vector3 rayStart = AiCore.VecAddScaled(in ctx.ObserverPos, in dir, 0.40f);
                return Physics.Raycast(rayStart, dir, out RaycastHit vHit, maxSight, ResourcesManager.visionMask.value, QueryTriggerInteraction.Ignore) &&
                       AiCore.IsHitOnVehicleRoot(in vHit, ctx.StaticVehH.RootTr) &&
                       !AiCore.LinecastEnvironment(ctx.ObserverPos, ctx.TargetPos, ctx.ObsRoot, out _, ignoreVehicles: true);
            }

            private static byte NativeCanSeeDetour(IntPtr selfPtr, IntPtr targetPtr, IntPtr methodInfo)
            {
                long totalStart = HitchProfiler.Begin();
                _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero || targetPtr == IntPtr.Zero)
                        return _origCanSee != null ? _origCanSee(selfPtr, targetPtr, methodInfo) : (byte)0;

                    bool passThrough = EvaluateCanSeePrefix(selfPtr, targetPtr, out bool forcedResult, out bool runVanillaLinecast, out CanSeePatchState staticRescue);

                    byte res;
                    if (!passThrough)
                    {
                        res = forcedResult ? (byte)1 : (byte)0;
                    }
                    else
                    {
                        if (runVanillaLinecast)
                            HitchProfiler.RecordCanSeeLinecastPassThrough();
                        res = _origCanSee != null ? _origCanSee(selfPtr, targetPtr, methodInfo) : (byte)0;
                        if (res == 0 && staticRescue.CanRescue && TryRescueExposedStaticGunnerCanSee(in staticRescue))
                            res = 1;
                    }

                    if (res == 0 && AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod))
                        BlockedByRange++;
                    return res;
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("CanSeeDetour", ex);
                    _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                    try { return _origCanSee != null ? _origCanSee(selfPtr, targetPtr, methodInfo) : (byte)0; } catch { return 0; }
                }
                finally
                {
                    _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                    HitchProfiler.End(HitchBucket.CanSeeTotal, totalStart);
                }
            }

            public static bool Prefix(Creature __instance, Spottable __0, ref bool __result, out CanSeePatchState __state)
            {
                long totalStart = HitchProfiler.Begin();
                __state = new CanSeePatchState { TotalStart = totalStart };
                _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null) || ReferenceEquals(__0, null))
                {
                    HitchProfiler.RecordCanSeeLinecastPassThrough();
                    return true;
                }

                IntPtr selfPtr = __instance.Pointer;
                IntPtr targetPtr = __0.Pointer;
                if (selfPtr == IntPtr.Zero || targetPtr == IntPtr.Zero)
                    return true;

                bool passThrough = EvaluateCanSeePrefix(selfPtr, targetPtr, out bool forcedResult, out bool runVanillaLinecast, out __state);
                __state.TotalStart = totalStart;
                if (!passThrough)
                {
                    __result = forcedResult;
                    return false;
                }
                if (runVanillaLinecast)
                    HitchProfiler.RecordCanSeeLinecastPassThrough();
                return true;
            }

            public static void Postfix(ref bool __result, CanSeePatchState __state)
            {
                if (!__result && AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod))
                {
                    if (__state.CanRescue && TryRescueExposedStaticGunnerCanSee(in __state))
                        __result = true;
                    else
                        BlockedByRange++;
                }
                _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                HitchProfiler.End(HitchBucket.CanSeeTotal, __state.TotalStart);
            }

            private static bool EvaluateCanSeePrefix(
                IntPtr selfPtr,
                IntPtr targetPtr,
                out bool forcedResult,
                out bool runVanillaLinecast,
                out CanSeePatchState staticRescue)
            {
                long pStart = HitchProfiler.BeginModScope();
                forcedResult = false;
                runVanillaLinecast = true;
                staticRescue = default;
                try
                {
                    if (!AiCore.TryResolveSpottableByPtr(
                            targetPtr,
                            out AiCore.SoldierFastHandles targetSolH,
                            out AiCore.VehicleFastHandles targetVehH,
                            out bool isNonUnitAlive))
                    {
                        forcedResult = false;
                        runVanillaLinecast = false;
                        return false;
                    }

                    float now = AiCore.FastTime;
                    int frameCount = AiCore.FastFrameCount;
                    Soldier targetSoldier = targetSolH != null ? targetSolH.Ref : null;
                    AiCore.VehicleFastHandles exposedStaticVehH = null;
                    if (!ReferenceEquals(targetSoldier, null) && AiCore.IsOnVehicleFast(targetSoldier))
                    {
                        AiCore.VehicleFastHandles tvH = AiCore.GetCachedCurrentVehicleHandles(targetSolH, now);
                        if (tvH != null && (tvH.IsAir || AiCore.IsButtonedUpArmoredVehicleCrew(targetSolH, tvH)))
                        {
                            // Never allow ground infantry to X-ray target a pilot inside an aircraft cockpit OR a buttoned-up
                            // crewman (!seat.showUnitSet) inside an armored hull (fixes vanilla Soldier.GetBestVisibleEnemy
                            // Crewman #2+ foot-soldier fallthrough causing riflemen to dump clips into tank hulls!).
                            forcedResult = false;
                            runVanillaLinecast = false;
                            return false;
                        }
                        if (tvH != null && tvH.IsStaticEmplacement && !tvH.IsAir)
                            exposedStaticVehH = tvH;
                    }

                    TotalSightChecks++;

                    if (!AiCore.TryGetSoldierHandlesByPtr(selfPtr, out AiCore.SoldierFastHandles obsH))
                    {
                        if (!AiCore.IsUnityNativePtrAlive(selfPtr))
                            return true;
                        Creature obsCreature = new Creature(selfPtr);
                        if (!AiCore.TryGetSoldierHandlesFromCreature(obsCreature, out obsH))
                            return true;
                    }

                    if (!AiCore.IsUnityAlive(obsH.Tr))
                        return true;

                    float night01 = AiCore.IsHotEnabled(AiCore.HotFlag.EnableRealisticNightDarkness)
                        ? AiCore.NightDarkness01
                        : 0f;
                    bool targetMuzzleFlare = night01 > 0.05f &&
                                             ((targetSolH != null && targetSolH.Vision.LastFiredTime > 0f && (now - targetSolH.Vision.LastFiredTime) <= 1.85f) ||
                                              (targetVehH != null && targetVehH.LastTurretFiredTime > 0f && (now - targetVehH.LastTurretFiredTime) <= 2.20f));

                    Soldier observer = obsH.Ref;
                    if (AiCore.HasAnyDisguisedHuman &&
                        !AiCore.SuppressDisguiseInCanSeeProbe &&
                        AiCore.IsHotEnabled(AiCore.HotFlag.EnableEnemyUniformDisguise) &&
                        !ReferenceEquals(targetSoldier, null) &&
                        AiCore.ShouldEnemyIgnoreDisguisedTarget(observer, obsH, targetSoldier, now))
                    {
                        forcedResult = false;
                        runVanillaLinecast = false;
                        return false;
                    }

                    Vector3 observerPos = AiCore.GetCachedFacePosition(obsH, frameCount);
                    Spottable lazyNonUnitSpot = null;
                    Vector3 targetPos;
                    if (targetSolH != null)
                        targetPos = AiCore.GetCachedSpotPosition(targetSolH, frameCount);
                    else if (targetVehH != null)
                        targetPos = AiCore.GetCachedVehicleSpotPosition(targetVehH, frameCount);
                    else
                    {
                        if (!isNonUnitAlive)
                        {
                            forcedResult = false;
                            runVanillaLinecast = false;
                            return false;
                        }
                        lazyNonUnitSpot = new Spottable(targetPtr);
                        targetPos = lazyNonUnitSpot.SpotPosition();
                    }

                    Vector3 toTarget = AiCore.VecSub(in targetPos, in observerPos);
                    float dist = AiCore.VecMag(in toTarget);

                    if (dist > 4.5f && !targetMuzzleFlare)
                    {
                        if (now >= obsH.NextInSmokeCheckTime)
                        {
                            obsH.NextInSmokeCheckTime = now + 0.25f;
                            int smokeMask = AiCore.GetSmokeOcclusionMask();
                            obsH.InSmokeCached = smokeMask != 0 &&
                                                 Physics.CheckSphere(observerPos, 0.45f, smokeMask, QueryTriggerInteraction.Collide);
                        }
                        if (obsH.InSmokeCached)
                        {
                            forcedResult = false;
                            runVanillaLinecast = false;
                            return false;
                        }
                    }

                    Vector3 bodyFwd = AiCore.GetCachedForward(obsH, frameCount);
                    float angle;
                    if (AiCore.IsAimingFast(observer))
                    {
                        Vector3 gunDir = AiCore.GetCachedFireDir(obsH, frameCount);
                        float gunAngle = AiCore.VecAngle(in toTarget, in gunDir);
                        // At close/near combat range (<= 34m), human peripheral vision includes torso/head orientation
                        // even when shouldering a rifle slightly off to one side.
                        angle = dist <= 34.0f
                            ? AiCore.Min(gunAngle, AiCore.VecAngle(in toTarget, in bodyFwd))
                            : gunAngle;
                    }
                    else
                    {
                        angle = AiCore.VecAngle(in toTarget, in bodyFwd);
                    }

                    bool targetFiredRecently = !ReferenceEquals(targetSoldier, null) &&
                                               HasFiredRecently(targetSoldier, 4.0f);
                    bool isQuietFlanker = !ReferenceEquals(targetSoldier, null) &&
                                          !AiCore.IsSpottedFast(targetSoldier, now) &&
                                          !targetFiredRecently;
                    bool isActiveUnderFireAttacker = now < obsH.Vision.UnderFireUntil &&
                                                     obsH.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                                                     targetPtr == obsH.Vision.UnderFireAttackerPtr;
                    if (obsH.Stance.WallBlockedIgnoreTargetPtr == targetPtr &&
                        now < obsH.Stance.WallBlockedTargetIgnoreUntil &&
                        !isActiveUnderFireAttacker &&
                        dist > 4.0f)
                    {
                        forcedResult = false;
                        runVanillaLinecast = false;
                        return false;
                    }
                    bool overwatchEnabled = AiCore.IsHotEnabled(AiCore.HotFlag.EnableThreatSectorConcentration);
                    bool overwatchEvaluated = false;
                    bool isStationaryOverwatch = false;
                    bool hasActiveThreatSector = false;

                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnforceHumanFOVWhenAlerted))
                    {
                        float closeOmni = VisionConfig.CloseOmnidirectionalRange.Value;
                        if (night01 > 0.05f && !targetMuzzleFlare)
                        {
                            // Shrink 360-degree footstep/breathing sense radius in darkness (12m -> ~4.5m)
                            closeOmni = AiCore.Lerp(closeOmni, AiCore.Min(closeOmni, 4.5f), night01);
                        }

                        float rain01 = AiCore.RainIntensity01;
                        if (rain01 > 0.05f && !targetMuzzleFlare)
                        {
                            closeOmni = AiCore.Max(3.5f, closeOmni * AiCore.Lerp(1.0f, 0.58f, rain01));
                        }

                        if (!targetMuzzleFlare &&
                            _lastExplosionRecordedTime > -100f &&
                            now >= _lastExplosionRecordedTime &&
                            now - _lastExplosionRecordedTime <= 7.2f)
                        {
                            if (now >= obsH.Vision.NextBlastMaskCheckTime || now < obsH.Vision.NextBlastMaskCheckTime - 2.0f)
                            {
                                obsH.Vision.NextBlastMaskCheckTime = now + 0.25f;
                                obsH.Vision.CachedBlastDeafening01 = ComputeAmbientAcousticDeafening01(observerPos, now, explosionsOnly: true);
                            }

                            float blastDeaf01 = obsH.Vision.CachedBlastDeafening01;
                            if (blastDeaf01 > 0.35f)
                            {
                                float blastT = (blastDeaf01 - 0.35f) / 0.65f;
                                closeOmni = AiCore.Max(3.0f, AiCore.Lerp(closeOmni, AiCore.Min(closeOmni, 3.5f), blastT));
                            }
                        }

                        float allowedHalfFOV = VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(
                            dist,
                            closeOmni,
                            VisionConfig.MidRangeMaxDistance.Value,
                            VisionConfig.MidRangeHalfFOV.Value,
                            VisionConfig.LongRangeHalfFOV.Value);
                        bool isQuietCrouchOrProneFlanker = isQuietFlanker &&
                                                           !ReferenceEquals(targetSoldier, null) &&
                                                           !AiCore.IsOnVehicleFast(targetSoldier) &&
                                                           targetSoldier.m_pose != SoldierPose.Idle;
                        allowedHalfFOV = VisionAcousticsPolicy.ApplyQuietFlankerCloseFovCap(
                            allowedHalfFOV,
                            dist,
                            isQuietCrouchOrProneFlanker,
                            isActiveUnderFireAttacker);
                        allowedHalfFOV = VisionAcousticsPolicy.ApplyDefenderAndNightFovAdjustments(
                            allowedHalfFOV,
                            dist,
                            closeOmni,
                            AiCore.IsAsymmetricDefender(AiCore.GetCachedFaction(obsH, now)),
                            night01,
                            targetMuzzleFlare);

                        // Only narrow peripheral awareness for stationary overwatch beyond 34m so close-quarters
                        // flankers (12m-34m) never hit an artificial 60-degree blind-spot wall!
                        if (!isActiveUnderFireAttacker && isQuietFlanker && dist > 34.0f && overwatchEnabled)
                        {
                            SoldierAI obsAi = obsH.Ai;
                            isStationaryOverwatch = !AiCore.IsAnyHumanPlayerSoldier(obsH) &&
                                                    !AiCore.IsSoldierInVehicleOrTransition(observer) &&
                                                    !ReferenceEquals(obsAi, null) &&
                                                    AiCore.IsUnityNativePtrAlive(obsH.AiPtr) &&
                                                    !AiCore.IsMovingFast(obsH, obsAi, now);
                            hasActiveThreatSector = isStationaryOverwatch &&
                                                    VeteranAndTacticsPatches.HasActiveThreatSectorContact(obsH, now);
                            overwatchEvaluated = true;
                            if (hasActiveThreatSector)
                            {
                                float focusCap = AiCore.Lerp(76.0f, 52.0f, AiCore.InverseLerp(34.0f, 95.0f, dist));
                                allowedHalfFOV = AiCore.Min(allowedHalfFOV, focusCap);
                            }
                        }

                        if (isActiveUnderFireAttacker)
                        {
                            // Human glance toward active incoming fire bearing while still obeying vanilla LOS raycasts.
                            allowedHalfFOV = AiCore.Max(allowedHalfFOV, dist <= 85.0f ? 135.0f : 95.0f);
                        }

                        if (angle > allowedHalfFOV)
                        {
                            BlockedByFOV++;
                            forcedResult = false;
                            runVanillaLinecast = false;
                            return false;
                        }
                    }

                    _currentObserverFacingFlashWithin35Deg = angle <= 35.0f;

                    float opticZoom = AiCore.IsHotEnabled(AiCore.HotFlag.EnableScopeVisionScaling)
                        ? AiCore.GetCachedOpticZoom(obsH, now)
                        : 1.0f;

                    float allowedOpticHalfFOV = VisionConfig.OpticLongRangeHalfFOV.Value;
                    VeteranAndTacticsPatches.SoldierPersonality observerPers = obsH.Veterancy.Record.Initialized
                        ? obsH.Veterancy.Record.Personality
                        : VeteranAndTacticsPatches.GetPersonality(observer);
                    if (observerPers == VeteranAndTacticsPatches.SoldierPersonality.Marksman_Spotter)
                    {
                        allowedOpticHalfFOV += 5.0f;
                    }
                    if (observer.isMarksMan || opticZoom >= 1.75f)
                    {
                        allowedOpticHalfFOV += 10.0f;
                    }

                    if (opticZoom > 1.0f && angle <= allowedOpticHalfFOV)
                    {
                        _currentObserverOpticMultiplier = opticZoom;
                        BoostedByScope++;
                    }

                    if (!overwatchEvaluated && overwatchEnabled)
                    {
                        SoldierAI obsAi = obsH.Ai;
                        isStationaryOverwatch = !AiCore.IsAnyHumanPlayerSoldier(obsH) &&
                                                !AiCore.IsSoldierInVehicleOrTransition(observer) &&
                                                !ReferenceEquals(obsAi, null) &&
                                                AiCore.IsUnityNativePtrAlive(obsH.AiPtr) &&
                                                !AiCore.IsMovingFast(obsH, obsAi, now);
                        hasActiveThreatSector = isStationaryOverwatch &&
                                                VeteranAndTacticsPatches.HasActiveThreatSectorContact(obsH, now);
                    }

                    if (isStationaryOverwatch)
                    {
                        if (angle <= 28f)
                        {
                            float focusMult = (observerPers == VeteranAndTacticsPatches.SoldierPersonality.Gunner_Overwatch ||
                                               observerPers == VeteranAndTacticsPatches.SoldierPersonality.Marksman_Spotter)
                                ? 1.28f
                                : 1.20f;
                            _currentObserverOpticMultiplier = AiCore.Max(_currentObserverOpticMultiplier, focusMult);
                        }
                        else if (hasActiveThreatSector && isQuietFlanker && angle > 38f)
                        {
                            _currentObserverOpticMultiplier *= 0.72f;
                        }
                    }

                    bool isWheeledOrTank = targetVehH != null
                        ? targetVehH.IsWheeledOrTank
                        : (targetSolH == null && !ReferenceEquals(lazyNonUnitSpot, null) && lazyNonUnitSpot.IsWheeledVehicleOrTank());
                    if (isWheeledOrTank)
                    {
                        float vehSightCap = VisionConfig.VehicleCamoDistance.Value * GetObserverOpticMultiplier();
                        if (night01 > 0.05f)
                        {
                            vehSightCap = targetMuzzleFlare
                                ? AiCore.Max(vehSightCap, 240.0f)
                                : vehSightCap * AiCore.Lerp(1.0f, 0.34f, night01);
                        }

                        if (dist > vehSightCap)
                        {
                            BlockedByRange++;
                            forcedResult = false;
                            runVanillaLinecast = false;
                            return false;
                        }
                    }

                    // Vanilla Creature.CanSee starts its linecast at observerPos + dir * 0.40f,
                    // skipping thin walls (<= 0.35m) pressed right in front of the observer's eyes.
                    // Skip for vehicle/emplacement crews near shields/frames and ignore vehicle hulls when looking at vehicles.
                    Transform obsRoot = obsH.RootTr;
                    if (ReferenceEquals(obsRoot, null))
                    {
                        obsRoot = obsH.Tr.root;
                        obsH.RootTr = obsRoot;
                    }
                    if (IsObserverBlockedByCloseThinWall(AiCore.IsOnVehicleFast(observer), observerPos, toTarget, dist, obsRoot, isWheeledOrTank))
                    {
                        forcedResult = false;
                        runVanillaLinecast = false;
                        return false;
                    }

                    if (exposedStaticVehH != null)
                    {
                        staticRescue = new CanSeePatchState
                        {
                            CanRescue = true, ObsH = obsH, TgtSolH = targetSolH, StaticVehH = exposedStaticVehH,
                            ObserverPos = observerPos, TargetPos = targetPos, ToTarget = toTarget, Dist = dist, ObsRoot = obsRoot
                        };
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("CanSee", ex);
                    _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                    return true;
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.CanSeeMod, pStart);
                }
            }
        }

        // =====================================================================
        // 4. Vehicle & Tank Turret Vision (TurretAI.CanSee)
        // =====================================================================
        [HarmonyPatch(typeof(TurretAI), nameof(TurretAI.CanSee))]
        [NativeDetourTarget(typeof(TurretAI), nameof(TurretAI.CanSee), typeof(Spottable))]
        public static class TurretAI_CanSee_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte NativeTurretCanSeeDelegate(IntPtr selfPtr, IntPtr targetPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeTurretCanSeeDelegate _nativeDetourDelegate;
            private static NativeTurretCanSeeDelegate _origCanSee;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<TurretAI, NativeTurretCanSeeDelegate>(
                    "NativeMethodInfoPtr_CanSee_Public_Boolean_Spottable_0",
                    "CanSee",
                    "System.Boolean",
                    NativeTurretCanSeeDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origCanSee,
                    "Spottable");
            }

            private static byte NativeTurretCanSeeDetour(IntPtr selfPtr, IntPtr targetPtr, IntPtr methodInfo)
            {
                long totalStart = HitchProfiler.Begin();
                _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero || targetPtr == IntPtr.Zero)
                        return _origCanSee != null ? _origCanSee(selfPtr, targetPtr, methodInfo) : (byte)0;

                    if (!EvaluateTurretCanSeePrefix(selfPtr, targetPtr, out bool forcedResult))
                        return forcedResult ? (byte)1 : (byte)0;

                    return _origCanSee != null ? _origCanSee(selfPtr, targetPtr, methodInfo) : (byte)0;
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("TurretCanSeeDetour", ex);
                    _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                    try { return _origCanSee != null ? _origCanSee(selfPtr, targetPtr, methodInfo) : (byte)0; } catch { return 0; }
                }
                finally
                {
                    _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                    HitchProfiler.End(HitchBucket.TurretPlaneSee, totalStart);
                }
            }

            public static bool Prefix(TurretAI __instance, Spottable __0, ref bool __result, out long __state)
            {
                __state = HitchProfiler.Begin();
                _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null) || ReferenceEquals(__0, null))
                    return true;

                IntPtr selfPtr = __instance.Pointer;
                IntPtr targetPtr = __0.Pointer;
                if (selfPtr == IntPtr.Zero || targetPtr == IntPtr.Zero)
                    return true;

                if (!EvaluateTurretCanSeePrefix(selfPtr, targetPtr, out bool forcedResult))
                {
                    __result = forcedResult;
                    return false;
                }
                return true;
            }

            public static void Postfix(long __state)
            {
                _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                HitchProfiler.End(HitchBucket.TurretPlaneSee, __state);
            }

            private static bool EvaluateTurretCanSeePrefix(
                IntPtr selfPtr,
                IntPtr targetPtr,
                out bool forcedResult)
            {
                forcedResult = false;
                try
                {
                    if (!AiCore.TryGetCachedTurretForAiPtr(selfPtr, out Turret turret) || ReferenceEquals(turret, null))
                    {
                        forcedResult = false;
                        return false;
                    }

                    if (!AiCore.TryResolveSpottableByPtr(
                            targetPtr,
                            out AiCore.SoldierFastHandles targetSolH,
                            out AiCore.VehicleFastHandles targetVehH,
                            out bool isNonUnitAlive))
                    {
                        forcedResult = false;
                        return false;
                    }

                    float now = AiCore.FastTime;
                    int frameCount = AiCore.FastFrameCount;
                    Soldier targetSoldier = targetSolH != null ? targetSolH.Ref : null;
                    if (!ReferenceEquals(targetSoldier, null) && AiCore.IsOnVehicleFast(targetSoldier))
                    {
                        AiCore.VehicleFastHandles tvH = AiCore.GetCachedCurrentVehicleHandles(targetSolH, now);
                        if (tvH != null && (tvH.IsAir || AiCore.IsButtonedUpArmoredVehicleCrew(targetSolH, tvH)))
                        {
                            // Never allow turrets to target the pilot inside an airplane cockpit OR a buttoned-up crewman
                            // inside an armored vehicle hull; turrets must target the Vehicle itself.
                            forcedResult = false;
                            return false;
                        }
                    }

                    TotalSightChecks++;

                    float night01 = AiCore.IsHotEnabled(AiCore.HotFlag.EnableRealisticNightDarkness)
                        ? AiCore.NightDarkness01
                        : 0f;
                    bool targetMuzzleFlare = night01 > 0.05f &&
                                             ((targetSolH != null && targetSolH.Vision.LastFiredTime > 0f && (now - targetSolH.Vision.LastFiredTime) <= 1.85f) ||
                                              (targetVehH != null && targetVehH.LastTurretFiredTime > 0f && (now - targetVehH.LastTurretFiredTime) <= 2.20f));

                    Vector3 firePos = turret.GetFirePos();
                    Spottable lazyNonUnitSpot = null;
                    Vector3 targetPos;
                    if (targetSolH != null)
                        targetPos = AiCore.GetCachedSpotPosition(targetSolH, frameCount);
                    else if (targetVehH != null)
                        targetPos = AiCore.GetCachedVehicleSpotPosition(targetVehH, frameCount);
                    else
                    {
                        if (!isNonUnitAlive)
                        {
                            forcedResult = false;
                            return false;
                        }
                        lazyNonUnitSpot = new Spottable(targetPtr);
                        targetPos = lazyNonUnitSpot.SpotPosition();
                    }

                    Vector3 toTarget = AiCore.VecSub(in targetPos, in firePos);
                    float dist = AiCore.VecMag(in toTarget);
                    Vector3 fireDir = turret.GetFireDir();
                    float angle = AiCore.VecAngle(in toTarget, in fireDir);

                    bool isWheeledOrTank = targetVehH != null
                        ? targetVehH.IsWheeledOrTank
                        : (targetSolH == null && !ReferenceEquals(lazyNonUnitSpot, null) && lazyNonUnitSpot.IsWheeledVehicleOrTank());
                    bool isAir = targetVehH != null
                        ? targetVehH.IsAir
                        : (targetSolH == null && !ReferenceEquals(lazyNonUnitSpot, null) && lazyNonUnitSpot.IsAirVehicle());
                    bool isInfantryTarget = !isWheeledOrTank && !isAir;

                    AiCore.TurretFastTraits traits = AiCore.GetCachedTurretTraits(turret);
                    float turretAimFov = traits.AimFov > 0.1f ? traits.AimFov : turret.GetAimingFOV();
                    Vehicle turretVeh = traits.RootVehicle;
                    AiCore.VehicleFastHandles obsVehH = traits.VehHandles;

                    bool isSecondaryOrLimitedEnclosed = obsVehH != null &&
                                                        obsVehH.IsWheeledOrTank &&
                                                        !traits.IsCommanderTurret &&
                                                        !traits.IsExposedCrewSeat &&
                                                        !traits.IsAA &&
                                                        (!traits.CanShoot360 || traits.IsSecondaryTurret);
                    float visionAngle = angle;
                    Transform tTr;
                    if (isSecondaryOrLimitedEnclosed && !traits.CanShoot360 && AiCore.IsUnityAlive(tTr = turret.transform))
                    {
                        Vector3 tFwd = AiCore.FastGetForward(tTr);
                        float mountAngle = AiCore.VecAngle(in toTarget, in tFwd);
                        if (mountAngle < visionAngle)
                            visionAngle = mountAngle;
                    }

                    bool crewPersChecked = false;
                    VeteranAndTacticsPatches.SoldierPersonality cachedCrewPers = VeteranAndTacticsPatches.SoldierPersonality.None;
                    VeteranAndTacticsPatches.SoldierPersonality GetCrewPers()
                    {
                        if (!crewPersChecked)
                        {
                            crewPersChecked = true;
                            if (!ReferenceEquals(turretVeh, null) && AiCore.IsUnityAlive(turretVeh))
                                cachedCrewPers = VeteranAndTacticsPatches.GetVehicleCrewPersonality(turretVeh);
                        }
                        return cachedCrewPers;
                    }

                    IntPtr curTrackedPtr = AiCore.GetRawTurretVisibleTargetByPtr(selfPtr);
                    bool isAlreadyTrackingThis = curTrackedPtr != IntPtr.Zero && curTrackedPtr == targetPtr;
                    bool isUnderFireAttacker = obsVehH != null &&
                                               now < obsVehH.UnderFireUntil &&
                                               obsVehH.UnderFireAttackerPtr != IntPtr.Zero &&
                                               obsVehH.UnderFireAttackerPtr == targetPtr;

                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnforceHumanFOVWhenAlerted) &&
                        !isAlreadyTrackingThis &&
                        !AllowCommanderIntercomFovBypass &&
                        !isUnderFireAttacker)
                    {
                        if (AllowLoneDriverSeatSwitchFovBypass && obsVehH != null && AiCore.IsUnityAlive(obsVehH.Tr))
                        {
                            Vector3 vehFwd = AiCore.GetCachedVehicleForward(obsVehH, frameCount);
                            float driverAngle = AiCore.VecAngle(in toTarget, in vehFwd);
                            float driverHalfFov = dist <= 28.0f ? 115.0f : (dist <= 110.0f ? 72.0f : 50.0f);
                            if (driverAngle > driverHalfFov)
                            {
                                BlockedByFOV++;
                                forcedResult = false;
                                return false;
                            }
                        }
                        else
                        {
                            float allowedTurretHalfFov = 180.0f;

                            if (traits.IsCommanderTurret)
                            {
                                if (traits.IsExposedCrewSeat && dist <= 7.5f)
                                    allowedTurretHalfFov = 180.0f;
                                else if (dist <= 55.0f)
                                    allowedTurretHalfFov = AiCore.Lerp(78.0f, 62.0f, AiCore.Clamp01((dist - 7.5f) / 47.5f));
                                else
                                    allowedTurretHalfFov = AiCore.Lerp(62.0f, 42.0f, AiCore.Clamp01((dist - 55.0f) / 155.0f));
                            }
                            else if (obsVehH != null && obsVehH.IsAir)
                            {
                                allowedTurretHalfFov = dist <= 120.0f
                                    ? 86.0f
                                    : AiCore.Lerp(86.0f, 54.0f, AiCore.Clamp01((dist - 120.0f) / 280.0f));
                            }
                            else if (obsVehH != null && obsVehH.IsWheeledOrTank && !traits.IsExposedCrewSeat && !traits.IsAA)
                            {
                                // Realistic WWII periscope & vision-block arc: responsive in forward combat sectors
                                // while preserving true flank/rear blind spots for infantry ambushes.
                                float closeSlit = turretAimFov < 42.0f ? 80.0f : 86.0f;
                                float midSlit = turretAimFov < 42.0f ? 62.0f : 70.0f;
                                float farSlit = turretAimFov < 42.0f ? 52.0f : 58.0f;
                                if (!isInfantryTarget)
                                {
                                    closeSlit = AiCore.Min(95.0f, closeSlit + 6.0f);
                                    midSlit = AiCore.Min(90.0f, midSlit + 6.0f);
                                    farSlit = AiCore.Min(82.0f, farSlit + 6.0f);
                                }

                                if (dist <= 14.0f)
                                    allowedTurretHalfFov = AiCore.Min(92.0f, closeSlit + 6.0f);
                                else if (dist <= 60.0f)
                                    allowedTurretHalfFov = AiCore.Lerp(closeSlit, midSlit, (dist - 14.0f) / 46.0f);
                                else
                                    allowedTurretHalfFov = AiCore.Lerp(midSlit, farSlit, AiCore.Clamp01((dist - 60.0f) / 160.0f));

                                if (isSecondaryOrLimitedEnclosed)
                                {
                                    if (!traits.CanShoot360)
                                    {
                                        float mountViewport = AiCore.Min(traits.YawBondDeg + 12.0f, dist <= 60.0f ? 78.0f : 62.0f);
                                        if (mountViewport > allowedTurretHalfFov)
                                            allowedTurretHalfFov = mountViewport;
                                    }
                                    else
                                    {
                                        allowedTurretHalfFov = AiCore.Min(95.0f, allowedTurretHalfFov + (dist <= 60.0f ? 8.0f : 5.0f));
                                    }
                                }
                            }
                            else if (traits.IsAA)
                            {
                                if (dist <= 9.5f)
                                    allowedTurretHalfFov = 180.0f;
                                else if (dist <= 125.0f)
                                    allowedTurretHalfFov = 90.0f + (GetCrewPers() == VeteranAndTacticsPatches.SoldierPersonality.LightCrew_FlakWatch ? 12.0f : 0f);
                                else
                                    allowedTurretHalfFov = AiCore.Lerp(88.0f, 58.0f, AiCore.Clamp01((dist - 125.0f) / 220.0f));
                            }
                            else if (traits.IsExposedCrewSeat)
                            {
                                if (dist <= 10.0f)
                                    allowedTurretHalfFov = 180.0f;
                                else if (dist <= 45.0f)
                                    allowedTurretHalfFov = AiCore.Lerp(82.0f, 68.0f, (dist - 10.0f) / 35.0f);
                                else
                                    allowedTurretHalfFov = AiCore.Lerp(68.0f, 52.0f, AiCore.Clamp01((dist - 45.0f) / 150.0f));

                                if (!traits.CanShoot360 && traits.YawBondDeg > 0.1f)
                                {
                                    float mountFloor = AiCore.Min(traits.YawBondDeg, 75.0f);
                                    if (mountFloor > allowedTurretHalfFov)
                                        allowedTurretHalfFov = mountFloor;
                                }
                            }
                            else
                            {
                                if (dist <= 35.0f)
                                    allowedTurretHalfFov = AiCore.Lerp(52.0f, 48.0f, AiCore.Clamp01((dist - 8.5f) / 26.5f));
                                else
                                    allowedTurretHalfFov = AiCore.Lerp(48.0f, 30.0f, AiCore.Clamp01((dist - 35.0f) / 150.0f));
                            }

                            if (isInfantryTarget &&
                                !ReferenceEquals(targetSoldier, null) &&
                                obsVehH != null &&
                                obsVehH.IsWheeledOrTank &&
                                !traits.IsExposedCrewSeat &&
                                targetSoldier.m_pose >= SoldierPose.Crouch &&
                                !HasFiredRecently(targetSoldier, 3.2f))
                            {
                                float closeDeadZoneAngle = (isSecondaryOrLimitedEnclosed && !traits.CanShoot360)
                                    ? AiCore.Max(42.0f, traits.YawBondDeg)
                                    : 42.0f;
                                if (dist <= 11.5f && visionAngle > closeDeadZoneAngle)
                                {
                                    BlockedByFOV++;
                                    forcedResult = false;
                                    return false;
                                }
                            }

                            if (visionAngle > allowedTurretHalfFov)
                            {
                                BlockedByFOV++;
                                forcedResult = false;
                                return false;
                            }
                        }
                    }

                    float pendingOpticMult = 1.0f;
                    bool didScopeBoost = false;
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableScopeVisionScaling))
                    {
                        if (traits.IsCommanderTurret && angle <= 26.0f)
                        {
                            pendingOpticMult = AiCore.Min(1.45f, VisionConfig.MaxOpticZoomMultiplier.Value);
                            didScopeBoost = true;
                        }
                        else if (turretAimFov > 1f && turretAimFov < 45f)
                        {
                            float baseOpticCone = VisionConfig.OpticLongRangeHalfFOV.Value;
                            if (angle <= baseOpticCone + 5.0f)
                            {
                                float opticCone = baseOpticCone;
                                if (GetCrewPers() == VeteranAndTacticsPatches.SoldierPersonality.TankCrew_Sniper)
                                    opticCone += 5.0f;

                                if (angle <= opticCone)
                                {
                                    pendingOpticMult = AiCore.Clamp(50f / turretAimFov, 1.0f, VisionConfig.MaxOpticZoomMultiplier.Value);
                                    didScopeBoost = true;
                                }
                            }
                        }
                    }

                    if (isWheeledOrTank)
                    {
                        float effectiveMult = pendingOpticMult > 0.01f ? pendingOpticMult : 1.0f;
                        float vehSightCap = VisionConfig.VehicleCamoDistance.Value * effectiveMult;
                        if (night01 > 0.05f)
                        {
                            vehSightCap = targetMuzzleFlare
                                ? AiCore.Max(vehSightCap, 250.0f)
                                : vehSightCap * AiCore.Lerp(1.0f, 0.34f, night01);
                        }

                        if (dist > vehSightCap)
                        {
                            BlockedByRange++;
                            forcedResult = false;
                            return false;
                        }

                        if (!traits.IsCommanderTurret &&
                            targetVehH != null &&
                            !ReferenceEquals(targetVehH.Ref, null) &&
                            AiCore.IsUnityNativePtrAlive(targetVehH.Ptr) &&
                            !VeteranAndTacticsPatches.CanTurretEffectivelyDamageArmoredVehicle(turret, targetVehH.Ref, dist, targetVehH))
                        {
                            forcedResult = false;
                            return false;
                        }
                    }

                    _currentObserverOpticMultiplier = pendingOpticMult;
                    if (didScopeBoost)
                        BoostedByScope++;

                    return true;
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("TurretCanSee", ex);
                    _currentObserverOpticMultiplier = 1.0f; _currentObserverFacingFlashWithin35Deg = false;
                    return true;
                }
            }
        }

        // =====================================================================
        // 5. Aircraft Ground Spotting & CAS Target Priority (AIPlane.GetBestAircraftVisibleEnemy)
        // =====================================================================
        [HarmonyPatch(typeof(AIPlane), nameof(AIPlane.GetBestAircraftVisibleEnemy))]
        [NativeDetourTarget(typeof(AIPlane), nameof(AIPlane.GetBestAircraftVisibleEnemy))]
        [CompatDomain(CompatYieldFlags.CombinedArmsPrioritySupport)]
        public static class AIPlane_GetBestAircraftVisibleEnemy_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate IntPtr NativeGetBestAirEnemyDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeGetBestAirEnemyDelegate _nativeDetourDelegate;
            private static NativeGetBestAirEnemyDelegate _origGetBestAirEnemy;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<AIPlane, NativeGetBestAirEnemyDelegate>(
                    "NativeMethodInfoPtr_GetBestAircraftVisibleEnemy_Public_Spottable_0",
                    "GetBestAircraftVisibleEnemy",
                    "Spottable",
                    NativeGetBestAirEnemyDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origGetBestAirEnemy);
            }

            private static IntPtr NativeGetBestAirEnemyDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.Begin();
                IntPtr resPtr = _origGetBestAirEnemy != null ? _origGetBestAirEnemy(selfPtr, methodInfo) : IntPtr.Zero;
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || selfPtr == IntPtr.Zero || !AiCore.IsUnityNativePtrAlive(selfPtr))
                        return resPtr;

                    AIPlane plane = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<AIPlane>(selfPtr);
                    EvaluateGetBestAircraftVisibleEnemyPostfix(plane, ref resPtr, null);
                    return resPtr;
                }
                catch
                {
                    return resPtr;
                }
                finally
                {
                    HitchProfiler.End(HitchBucket.TurretPlaneSee, profStart);
                }
            }

            public static void Prefix(out long __state)
            {
                __state = HitchProfiler.Begin();
            }

            public static void Postfix(AIPlane __instance, ref Spottable __result, long __state)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || ReferenceEquals(__instance, null) || !AiCore.IsUnityAlive(__instance))
                        return;

                    IntPtr resPtr = (!ReferenceEquals(__result, null) && __result != null) ? __result.Pointer : IntPtr.Zero;
                    IntPtr origPtr = resPtr;
                    EvaluateGetBestAircraftVisibleEnemyPostfix(__instance, ref resPtr, __result);
                    if (resPtr != origPtr)
                    {
                        __result = resPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(resPtr) : null;
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.TurretPlaneSee, __state);
                }
            }

            private static void EvaluateGetBestAircraftVisibleEnemyPostfix(AIPlane __instance, ref IntPtr resPtr, Spottable resOrNull)
            {
                if (ReferenceEquals(__instance, null) || !AiCore.IsUnityAlive(__instance))
                    return;

                float night01 = AiCore.IsHotEnabled(AiCore.HotFlag.EnableRealisticNightDarkness)
                    ? AiCore.NightDarkness01
                    : 0f;

                if (resPtr != IntPtr.Zero)
                {
                    AiCore.TryResolveSpottableByPtr(
                        resPtr,
                        out AiCore.SoldierFastHandles targetSolH,
                        out AiCore.VehicleFastHandles targetVehH,
                        out _);

                    bool isAir = false;
                    bool isWheeledOrTank = false;
                    if (targetVehH != null)
                    {
                        isAir = targetVehH.IsAir;
                        isWheeledOrTank = targetVehH.IsWheeledOrTank;
                    }
                    else if (targetSolH == null)
                    {
                        resOrNull ??= AiCore.GetCachedSpottableByPtr(resPtr);
                        if (!ReferenceEquals(resOrNull, null))
                        {
                            isAir = resOrNull.IsAirVehicle();
                            if (!isAir)
                                isWheeledOrTank = resOrNull.IsWheeledVehicleOrTank();
                        }
                    }

                    if (!isAir)
                    {
                        Vector3 checkPos = AiCore.VecZero;
                        if (targetSolH != null && AiCore.IsUnityAlive(targetSolH.Tr))
                            checkPos = AiCore.GetCachedPosition(targetSolH, AiCore.FastFrameCount);
                        else if (targetVehH != null && AiCore.IsUnityAlive(targetVehH.Tr))
                            checkPos = AiCore.FastGetPosition(targetVehH.Tr);
                        else
                        {
                            resOrNull ??= AiCore.GetCachedSpottableByPtr(resPtr);
                            if (!ReferenceEquals(resOrNull, null))
                                checkPos = resOrNull.GetPosition();
                        }

                        if (VeteranAndTacticsPatches.IsAircraftTargetDangerCloseToFriendlySquad(
                                __instance,
                                checkPos,
                                __instance.HasBombsToDeliver()))
                        {
                            BlockedPlaneSpot++;
                            resPtr = IntPtr.Zero;
                            resOrNull = null;
                        }
                    }

                    if (resPtr != IntPtr.Zero && !isAir)
                    {
                        if (!isWheeledOrTank)
                        {
                            if (AiCore.IsHotEnabled(AiCore.HotFlag.LimitAircraftInfantrySpotting) || night01 >= 0.30f)
                            {
                                Soldier targetSoldier = targetSolH != null ? targetSolH.Ref : (resOrNull ??= AiCore.GetCachedSpottableByPtr(resPtr))?.TryCast<Soldier>();
                                if (!ReferenceEquals(targetSoldier, null) && AiCore.IsUnityAlive(targetSoldier))
                                {
                                    float now = AiCore.FastTime;
                                    Squad sq = targetSolH != null ? AiCore.GetCachedSquad(targetSolH, now) : targetSoldier.joinedSquad;
                                    bool isMarkedSquad = sq != null && (sq.isMarked || sq.isHalfMarked || sq.isMarkedPinPoint);
                                    if (!isMarkedSquad)
                                    {
                                        int frame = AiCore.FastFrameCount;
                                        Vector3 planePos = AiCore.FastGetPosition(__instance.transform);
                                        Vector3 solPos = targetSolH != null ? AiCore.GetCachedPosition(targetSolH, frame) : targetSoldier.GetPosition();
                                        float dx = planePos.x - solPos.x;
                                        float dz = planePos.z - solPos.z;
                                        float horizDist = AiCore.Sqrt(dx * dx + dz * dz);
                                        float altAbove = AiCore.Max(0f, planePos.y - solPos.y);

                                        bool activeMuzzleFlare = targetSolH != null && targetSolH.Vision.LastFiredTime > 0f && (now - targetSolH.Vision.LastFiredTime) <= 2.50f;
                                        bool recentlyFired = activeMuzzleFlare || GetFiringVisibilityBonus(targetSoldier) > 8f;
                                        bool squadEngaged = sq != null && sq.IsEnemyAwareOfThisSquad;

                                        float baseHorizDist = AiCore.Min(720.0f, AiCore.Max(VisionConfig.AircraftUnmarkedInfantryMaxDist.Value * 2.5f, altAbove * 1.35f + 140.0f));
                                        float maxAirInfHorizDist = baseHorizDist;
                                        if (night01 >= 0.30f)
                                        {
                                            maxAirInfHorizDist = activeMuzzleFlare
                                                ? AiCore.Max(baseHorizDist * 0.75f, 320.0f)
                                                : AiCore.Lerp(baseHorizDist, 45.0f, night01);
                                        }

                                        bool concealedProne = AiCore.IsHotEnabled(AiCore.HotFlag.LimitAircraftInfantrySpotting) &&
                                                              targetSoldier.m_pose == SoldierPose.Prone &&
                                                              !recentlyFired &&
                                                              !squadEngaged;

                                        if (horizDist > maxAirInfHorizDist ||
                                            (night01 >= 0.45f && !activeMuzzleFlare) ||
                                            concealedProne)
                                        {
                                            BlockedPlaneSpot++;
                                            resPtr = IntPtr.Zero;
                                            resOrNull = null;
                                        }
                                    }
                                }
                            }
                        }
                        else if (night01 >= 0.35f)
                        {
                            Vehicle targetVeh = targetVehH != null ? targetVehH.Ref : (resOrNull ??= AiCore.GetCachedSpottableByPtr(resPtr))?.TryCast<Vehicle>();
                            if (!ReferenceEquals(targetVeh, null) && AiCore.IsUnityAlive(targetVeh))
                            {
                                AiCore.VehicleFastHandles tvH = targetVehH ?? AiCore.GetOrCreateVehicleHandles(targetVeh);
                                float now = AiCore.FastTime;
                                bool vehFiringFlare = tvH != null && tvH.LastTurretFiredTime > 0f && (now - tvH.LastTurretFiredTime) <= 2.50f;
                                if (!vehFiringFlare)
                                {
                                    Vector3 planePos = AiCore.FastGetPosition(__instance.transform);
                                    Vector3 vehPos = tvH != null ? AiCore.GetCachedVehicleSpotPosition(tvH, AiCore.FastFrameCount) : (resOrNull ??= AiCore.GetCachedSpottableByPtr(resPtr)).GetPosition();
                                    float dist = AiCore.VecDist(in planePos, in vehPos);
                                    if (dist > AiCore.Lerp(450.0f, 115.0f, night01))
                                    {
                                        BlockedPlaneSpot++;
                                        resPtr = IntPtr.Zero;
                                        resOrNull = null;
                                    }
                                }
                            }
                        }
                    }
                }

                if (ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport))
                {
                    Spottable candObj = resPtr != IntPtr.Zero ? (resOrNull ?? AiCore.GetCachedSpottableByPtr(resPtr)) : null;
                    IntPtr preCandPtr = !ReferenceEquals(candObj, null) ? candObj.Pointer : IntPtr.Zero;
                    VeteranAndTacticsPatches.TrySelectKnownAircraftTarget(__instance, ref candObj);
                    IntPtr postCandPtr = (!ReferenceEquals(candObj, null) && candObj != null) ? candObj.Pointer : IntPtr.Zero;
                    if (postCandPtr != preCandPtr)
                        resPtr = postCandPtr;
                }
            }
        }

        // Non-squad friendly AI acquire a human wearing a learned enemy uniform as an active target (blue-on-blue).
        [HarmonyPatch(typeof(Soldier), nameof(Soldier.GetBestVisibleEnemy))]
        public static class Soldier_GetBestVisibleEnemy_Patch
        {
            public static void Postfix(Soldier __instance, ref float __0, ref Spottable __result)
            {
                try
                {
                    if (!AiCore.HasAnyDisguisedHuman ||
                        !AiCore.IsHotEnabled(AiCore.HotFlag.EnableEnemyUniformDisguise) ||
                        !AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                        ReferenceEquals(__instance, null) ||
                        __instance.Pointer == IntPtr.Zero ||
                        !__instance.IsAlive ||
                        !__instance.IsAI())
                    {
                        return;
                    }

                    string obsFac = AiCore.GetCachedFaction(__instance);
                    if (string.IsNullOrEmpty(obsFac) || __instance.transform == null)
                        return;

                    Vector3 obsPos = __instance.transform.position;
                    Squad obsSq = __instance.joinedSquad;
                    IntPtr obsSqPtr = obsSq != null ? obsSq.Pointer : IntPtr.Zero;
                    int count = AiCore.DisguisedHumanCount;
                    for (int i = 0; i < count; i++)
                    {
                        AiCore.SoldierFastHandles dh = AiCore.GetDisguisedHumanHandlesAt(i);
                        if (dh == null || dh.Ref == null || dh.Tr == null || dh.Ptr == __instance.Pointer)
                            continue;

                        Soldier dp = dh.Ref;
                        if (!dp.IsAlive)
                            continue;

                        string dpFac = AiCore.GetCachedFaction(dh, AiCore.FastTime);
                        if (string.IsNullOrEmpty(dpFac) || !AiCore.AreSameSideFactions(obsFac, dpFac))
                            continue;

                        // Own squadmates recognize you and do not engage blue-on-blue.
                        Squad dpSq = dp.joinedSquad;
                        if (obsSqPtr != IntPtr.Zero && dpSq != null && dpSq.Pointer == obsSqPtr)
                            continue;

                        float d = Vector3.Distance(obsPos, dh.Tr.position);
                        if (d > 180.0f)
                            continue;

                        if (__result != null && __result.Pointer != IntPtr.Zero && d >= __0)
                            continue;

                        if (__instance.CanSee(dp.Cast<Spottable>()))
                        {
                            __result = dp.Cast<Spottable>();
                            __0 = d;
                        }
                    }
                }
                catch { }
            }
        }
    }
}
