using System;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    /// <summary>
    /// Pure, zero-IL2CPP 3-Tier Emergent Tactical Decision Core.
    /// Compiles identically inside <c>EasyRed2HumanAI.dll</c> and headless verification/simulation suites.
    /// Models two terminal drives (<c>Survive</c>, <c>Win</c>), one active lever (<c>Lethality</c> gated by <c>CanHarm &gt; 0</c>),
    /// shared radio-honest <c>DangerStamp</c> projected harm, two-speed survival reflexes, and shallow (2-3 ply) prerequisite chains.
    /// </summary>
    public static partial class EmergentEngine
    {
        public enum EmergentTier : byte
        {
            Individual = 1,
            SquadCrew = 2,
            TeamNet = 3
        }

        public enum DangerWeaponClass : byte
        {
            SmallArms = 0,
            ExplosionHE = 1,
            AntiTank = 2,
            Artillery = 3
        }

        public enum EmergentReflexKind : byte
        {
            None = 0,
            LiveGrenade = 1,
            HullCookoffDoom = 2,
            DoorwayFreshCasualty = 3,
            SuddenPenetratingFire = 4,
            PointBlankAmbush = 5,
            LethalBleedExposed = 6,
            CloseAcousticAlert = 7
        }

        public enum EmergentActionId : byte
        {
            None = 0,
            HoldAndFight = 1,
            SeekCover = 2,
            RepositionWallSide = 3,
            EvadeGrenade = 4,
            PopSmoke = 5,
            SelfBandage = 6,
            SuppressPin = 7,
            FlankManeuver = 8,
            FragFlush = 9,
            AdvanceObjective = 10,
            CloseBreach = 11,
            FallbackRegroup = 12,
            ResupplyAmmo = 13,
            PushAmmoDrop = 14,
            MedicHeal = 15,
            DragCasualty = 16,
            LiberatePrisoner = 17,
            MaintainRadioLink = 18,
            VehicleFaceAndFight = 19,
            VehicleCrewSwap = 20, // Reserved: vanilla handles seat swaps
            VehicleFieldRepair = 21,
            VehicleBailout = 22
        }

        public enum Tier2SquadDirective : byte
        {
            AdvanceBound = 0,
            AnvilPin = 1,
            HammerFlank = 2,
            SquadSmokePush = 3,
            CovertApproach = 4,
            DecisiveBreach = 5,
            LocalFallback = 6,
            BalkNeedSupport = 7
        }

        public enum Tier2BalkReason : byte
        {
            None = 0,
            PinnedByMG = 1,
            BlockedByArmor = 2,
            HeavyCasualties = 3,
            OutOfAmmo = 4
        }

        public enum Tier3NetLever : byte
        {
            None = 0,
            SmokeBarrage = 1,
            ArtilleryHE = 2,
            TankDispatch = 3,
            ArmorInfantryPair = 4,
            CasVector = 5,
            AtCounterRoute = 6,
            MassAssault = 7,
            HoldAndFormUp = 8,
            ShiftAxisFlank = 9,
            AnvilAssign = 10,
            FireBrigade = 11,
            AuthorizeWithdraw = 12,
            SectorDesperationBias = 13
        }

        public struct EmergentWeights
        {
            public float WSurvive;
            public float WWin;
            public float RiskThreshold;
            public float WAid;
            public float Individualism;
            public float HarmAccuracy;

            public float BiasSuppress;
            public float BiasSmoke;
            public float BiasFlank;
            public float BiasFrag;
            public float BiasBayonet;
            public float BiasStandoff;
            public float BiasAid;
            public float BiasScavenge;
        }

        public struct DangerStamp
        {
            public Vector3 Pos;
            public Vector3 SourcePos;
            public float Time;
            public float DecaySec;
            public float Radius;
            public float Severity;
            public DangerWeaponClass WeaponClass;
            public bool IsFriendlyCasualty;
            public bool IsEnemyRelief;
            public long OriginSquadId;
            public bool ReportedToNet;
            public bool IsMiaTimeout;
            public bool Active;
        }

        /// <summary>
        /// Fixed-size thread-safe per-faction Danger Stamp ring buffer shared across Tier 1, Tier 2, and Tier 3
        /// via sensory/radio honesty filters.
        /// </summary>
        public sealed class DangerStampRing
        {
            public const int Capacity = 48;
            private readonly DangerStamp[] _slots = new DangerStamp[Capacity];
            private int _cursor;

            public void Clear()
            {
                Array.Clear(_slots, 0, Capacity);
                _cursor = 0;
            }

            public DangerStamp GetSlotCopy(int index) =>
                (index >= 0 && index < Capacity) ? _slots[index] : default;

            public void StampFriendlyHarm(
                Vector3 pos,
                Vector3 sourcePos,
                long squadId,
                bool reportedToNet,
                DangerWeaponClass weaponClass,
                float severity,
                float radius,
                float decaySec,
                float now)
            {
                AddOrRefreshStamp(new DangerStamp
                {
                    Pos = pos,
                    SourcePos = sourcePos,
                    Time = now,
                    DecaySec = Mathf.Max(2.0f, decaySec),
                    Radius = Mathf.Max(4.0f, radius),
                    Severity = Mathf.Clamp(severity, 0.05f, 1.0f),
                    WeaponClass = weaponClass,
                    IsFriendlyCasualty = true,
                    IsEnemyRelief = false,
                    OriginSquadId = squadId,
                    ReportedToNet = reportedToNet,
                    IsMiaTimeout = false,
                    Active = true
                }, now);
            }

            public void StampIncomingFireLane(
                Vector3 impactPos,
                Vector3 shooterPos,
                long squadId,
                bool reportedToNet,
                DangerWeaponClass weaponClass,
                float severity,
                float now)
            {
                AddOrRefreshStamp(new DangerStamp
                {
                    Pos = impactPos,
                    SourcePos = shooterPos,
                    Time = now,
                    DecaySec = 8.0f,
                    Radius = 11.0f,
                    Severity = Mathf.Clamp(severity, 0.08f, 0.90f),
                    WeaponClass = weaponClass,
                    IsFriendlyCasualty = false,
                    IsEnemyRelief = false,
                    OriginSquadId = squadId,
                    ReportedToNet = reportedToNet,
                    IsMiaTimeout = false,
                    Active = true
                }, now);
            }

            public void StampExplosionHazard(
                Vector3 pos,
                long squadId,
                bool reportedToNet,
                bool isHeavyOrAt,
                float radius,
                float severity,
                float now)
            {
                AddOrRefreshStamp(new DangerStamp
                {
                    Pos = pos,
                    SourcePos = pos,
                    Time = now,
                    DecaySec = isHeavyOrAt ? 16.0f : 12.0f,
                    Radius = Mathf.Max(7.0f, radius),
                    Severity = Mathf.Clamp(severity, 0.15f, 1.0f),
                    WeaponClass = isHeavyOrAt ? DangerWeaponClass.Artillery : DangerWeaponClass.ExplosionHE,
                    IsEnemyRelief = false,
                    OriginSquadId = squadId,
                    ReportedToNet = reportedToNet,
                    IsMiaTimeout = false,
                    Active = true
                }, now);
            }

            public void StampEnemyHarmRelief(
                Vector3 enemyPos,
                long reporterSquadId,
                bool reportedToNet,
                float severity,
                float now)
            {
                AddOrRefreshStamp(new DangerStamp
                {
                    Pos = enemyPos,
                    SourcePos = enemyPos,
                    Time = now,
                    DecaySec = 14.0f,
                    Radius = 22.0f,
                    Severity = Mathf.Clamp(severity, 0.15f, 1.0f),
                    WeaponClass = DangerWeaponClass.SmallArms,
                    IsEnemyRelief = true,
                    OriginSquadId = reporterSquadId,
                    ReportedToNet = reportedToNet,
                    IsMiaTimeout = false,
                    Active = true
                }, now);
            }

            public void StampMiaCommsTimeout(Vector3 lastKnownPos, long silentSquadId, float severity, float now)
            {
                AddOrRefreshStamp(new DangerStamp
                {
                    Pos = lastKnownPos,
                    SourcePos = lastKnownPos,
                    Time = now,
                    DecaySec = 45.0f,
                    Radius = 26.0f,
                    Severity = Mathf.Clamp(severity, 0.30f, 0.95f),
                    WeaponClass = DangerWeaponClass.AntiTank,
                    IsEnemyRelief = false,
                    OriginSquadId = silentSquadId,
                    ReportedToNet = true,
                    IsMiaTimeout = true,
                    Active = true
                }, now);
            }

            private void AddOrRefreshStamp(in DangerStamp incoming, float now)
            {
                for (int i = 0; i < Capacity; i++)
                {
                    ref DangerStamp s = ref _slots[i];
                    if (!s.Active)
                        continue;

                    if ((now - s.Time) > s.DecaySec)
                    {
                        s.Active = false;
                        continue;
                    }

                    if (s.IsEnemyRelief == incoming.IsEnemyRelief &&
                        s.IsFriendlyCasualty == incoming.IsFriendlyCasualty &&
                        s.WeaponClass == incoming.WeaponClass &&
                        s.IsMiaTimeout == incoming.IsMiaTimeout &&
                        (now - s.Time) <= 2.5f &&
                        (s.Pos - incoming.Pos).sqrMagnitude <= 25.0f)
                    {
                        s.Pos = incoming.Pos;
                        s.Time = now;
                        s.Severity = Mathf.Clamp01(Mathf.Max(s.Severity, incoming.Severity) + 0.15f);
                        s.Radius = Mathf.Max(s.Radius, incoming.Radius);
                        s.ReportedToNet = s.ReportedToNet || incoming.ReportedToNet;
                        return;
                    }
                }

                _slots[_cursor] = incoming;
                _cursor = (_cursor + 1) % Capacity;
            }

            public float EvaluateSpotProjectedHarm(
                Vector3 queryPos,
                Vector3 observerPos,
                long observerSquadId,
                bool hasRadio,
                bool isHeavyArmor,
                bool isLightArmor,
                EmergentTier viewTier,
                float now,
                out int activeStamps,
                out float enemyRelief,
                out bool freshDoorwayCasualty)
            {
                activeStamps = 0;
                enemyRelief = 0f;
                freshDoorwayCasualty = false;

                float harmSum = 0f;
                float reliefSum = 0f;

                for (int i = 0; i < Capacity; i++)
                {
                    ref DangerStamp s = ref _slots[i];
                    if (!s.Active)
                        continue;

                    float age = now - s.Time;
                    if (age < 0f || age > s.DecaySec)
                    {
                        if (age > s.DecaySec)
                            s.Active = false;
                        continue;
                    }

                    bool sameSquad = observerSquadId != 0 && s.OriginSquadId == observerSquadId;
                    float obsDistSq = (s.Pos - observerPos).sqrMagnitude;

                    // Strictly enforce Sensory & Radio Fog-of-War Honesty
                    bool visibleToTier = false;
                    if (viewTier == EmergentTier.TeamNet)
                    {
                        visibleToTier = s.ReportedToNet || s.IsMiaTimeout;
                    }
                    else if (viewTier == EmergentTier.SquadCrew)
                    {
                        float hearR = (s.WeaponClass == DangerWeaponClass.ExplosionHE || s.WeaponClass == DangerWeaponClass.Artillery) ? 65f : 36f;
                        visibleToTier = sameSquad || (hasRadio && (s.ReportedToNet || s.IsMiaTimeout)) || obsDistSq <= hearR * hearR;
                    }
                    else
                    {
                        float hearR = (s.WeaponClass == DangerWeaponClass.ExplosionHE || s.WeaponClass == DangerWeaponClass.Artillery) ? 65f : 34f;
                        visibleToTier = (sameSquad && obsDistSq <= 45f * 45f) ||
                                        obsDistSq <= hearR * hearR ||
                                        (hasRadio && (s.ReportedToNet || s.IsMiaTimeout) && obsDistSq <= 115f * 115f);
                    }

                    if (!visibleToTier)
                        continue;

                    float queryDistSq = (s.Pos - queryPos).sqrMagnitude;
                    float radSq = s.Radius * s.Radius;
                    if (queryDistSq > radSq)
                        continue;

                    // Platform-relative CanPenetrate check (e.g. Tiger front hull ignores rifle pings!)
                    float penMult = 1.0f;
                    if (isHeavyArmor)
                    {
                        if (s.WeaponClass == DangerWeaponClass.SmallArms) penMult = 0.0f;
                        else if (s.WeaponClass == DangerWeaponClass.ExplosionHE) penMult = 0.15f;
                        else penMult = 1.0f;
                    }
                    else if (isLightArmor)
                    {
                        if (s.WeaponClass == DangerWeaponClass.SmallArms) penMult = 0.35f;
                        else if (s.WeaponClass == DangerWeaponClass.ExplosionHE) penMult = 0.65f;
                        else penMult = 1.0f;
                    }

                    if (penMult <= 0.001f && !s.IsEnemyRelief)
                        continue;

                    float timeDecay = Mathf.Exp(-1.35f * (age / Mathf.Max(0.5f, s.DecaySec)));
                    float distFrac = Mathf.Sqrt(queryDistSq) / Mathf.Max(0.5f, s.Radius);
                    float spatialFalloff = Mathf.Clamp01(1.0f - 0.65f * distFrac);
                    float classWeight = (!s.IsFriendlyCasualty && !s.IsMiaTimeout && !s.IsEnemyRelief && s.WeaponClass == DangerWeaponClass.SmallArms) ? 0.55f : 1.0f;
                    float contribution = s.Severity * penMult * classWeight * timeDecay * spatialFalloff;

                    activeStamps++;
                    if (s.IsEnemyRelief)
                    {
                        reliefSum += contribution;
                    }
                    else
                    {
                        harmSum += contribution;
                        if (s.IsFriendlyCasualty &&
                            age <= 4.5f &&
                            s.Severity >= 0.65f &&
                            !isHeavyArmor &&
                            obsDistSq <= 8.5f * 8.5f)
                        {
                            freshDoorwayCasualty = true;
                        }
                    }
                }

                enemyRelief = Mathf.Clamp01(reliefSum);
                return Mathf.Clamp01(Mathf.Max(0f, harmSum - enemyRelief * 0.65f));
            }
        }

        public enum IntentKind : byte
        {
            None = 0,
            ExclusivePrisoner = 1,
            ExclusiveMedicPatient = 2,
            ExclusiveCasualtyDrag = 3,
            ExclusiveCorpseLoot = 4,
            ExclusiveSmokeLane = 5,
            CanAidOverwatchMedic = 6,
            CanAidScreenTank = 7,
            CanAidScreenRepair = 8,
            CanAidSuppressAnchor = 9,
            CanAidContestObjective = 10
        }

        public struct IntentSlot
        {
            public long TargetKey;
            public long OwnerEntityId;
            public long OriginSquadId;
            public IntentKind Kind;
            public Vector3 Pos;
            public float ExpireTime;
            public byte HelperCount;
            public byte MaxHelpers;
            public long Helper0;
            public long Helper1;
            public bool Active;
        }

        /// <summary>
        /// Zero-alloc fixed blackboard managing Two-Mode Intent Sharing (<c>AlreadyHandled</c> mutex vs <c>CanAid</c> capped helpers).
        /// </summary>
        public sealed class IntentBoard
        {
            public const int Capacity = 32;
            private readonly IntentSlot[] _slots = new IntentSlot[Capacity];

            public void Clear() => Array.Clear(_slots, 0, Capacity);

            public int ActiveSlotCount
            {
                get
                {
                    int c = 0;
                    for (int i = 0; i < Capacity; i++)
                        if (_slots[i].Active) c++;
                    return c;
                }
            }

            public bool IsClaimableExclusive(IntentKind kind, long targetKey, long ownerId, float now)
            {
                if (targetKey == 0)
                    return true;

                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (!s.Active || now >= s.ExpireTime)
                        continue;
                    if (s.Kind == kind && s.TargetKey == targetKey && s.OwnerEntityId != ownerId)
                        return false;
                }
                return true;
            }

            public bool CanClaimCapped(IntentKind kind, long targetKey, long claimantId, byte maxClaimants, float now)
            {
                if (targetKey == 0)
                    return true;

                int cap = Math.Min(3, Math.Max(1, (int)maxClaimants));
                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (!s.Active || now >= s.ExpireTime)
                        continue;
                    if (s.Kind != kind || s.TargetKey != targetKey)
                        continue;

                    if (s.OwnerEntityId == claimantId ||
                        (s.HelperCount >= 1 && s.Helper0 == claimantId) ||
                        (s.HelperCount >= 2 && s.Helper1 == claimantId))
                    {
                        return true;
                    }

                    int totalClaimants = 1 + (int)s.HelperCount;
                    return totalClaimants < cap;
                }
                return true;
            }

            public bool TryClaimCapped(IntentKind kind, long targetKey, long claimantId, Vector3 pos, byte maxClaimants, float durationSec, float now)
            {
                if (targetKey == 0)
                    return false;

                int cap = Math.Min(3, Math.Max(1, (int)maxClaimants));
                int freeIdx = -1;
                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (s.Active && now >= s.ExpireTime)
                        s.Active = false;

                    if (!s.Active)
                    {
                        if (freeIdx < 0) freeIdx = i;
                        continue;
                    }

                    if (s.Kind != kind || s.TargetKey != targetKey)
                        continue;

                    if (s.OwnerEntityId == claimantId ||
                        (s.HelperCount >= 1 && s.Helper0 == claimantId) ||
                        (s.HelperCount >= 2 && s.Helper1 == claimantId))
                    {
                        s.Pos = pos;
                        s.ExpireTime = Math.Max(s.ExpireTime, now + durationSec);
                        return true;
                    }

                    int totalClaimants = 1 + (int)s.HelperCount;
                    if (totalClaimants >= cap)
                        return false;

                    if (s.HelperCount == 0) s.Helper0 = claimantId;
                    else if (s.HelperCount == 1) s.Helper1 = claimantId;
                    s.HelperCount++;
                    s.ExpireTime = Math.Max(s.ExpireTime, now + durationSec);
                    return true;
                }

                if (freeIdx >= 0)
                {
                    _slots[freeIdx] = new IntentSlot
                    {
                        TargetKey = targetKey,
                        OwnerEntityId = claimantId,
                        Kind = kind,
                        Pos = pos,
                        ExpireTime = now + durationSec,
                        HelperCount = 0,
                        MaxHelpers = (byte)Math.Max(0, cap - 1),
                        Active = true
                    };
                    return true;
                }
                return false;
            }

            public bool HasOpenCanAid(IntentKind aidKind, Vector3 helperPos, float maxDistMeters, long helperId, float now)
                => HasOpenCanAid(aidKind, helperPos, maxDistMeters, helperId, 0L, now, out _);

            public bool HasOpenCanAid(IntentKind aidKind, Vector3 helperPos, float maxDistMeters, long helperId, long helperSquadId, float now, out bool sameSquad)
            {
                sameSquad = false;
                float bestSq = maxDistMeters * maxDistMeters;
                bool anyOpen = false;
                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (!s.Active || now >= s.ExpireTime)
                        continue;
                    if (s.Kind != aidKind || s.OwnerEntityId == helperId)
                        continue;

                    bool alreadyHelper = s.Helper0 == helperId || s.Helper1 == helperId;
                    if (!alreadyHelper && s.HelperCount >= s.MaxHelpers)
                        continue;

                    if ((s.Pos - helperPos).sqrMagnitude < bestSq)
                    {
                        anyOpen = true;
                        if (helperSquadId != 0L && s.OriginSquadId == helperSquadId)
                            sameSquad = true;
                    }
                }
                return anyOpen;
            }

            public bool TryClaimExclusive(IntentKind kind, long targetKey, long ownerId, Vector3 pos, float durationSec, float now)
            {
                if (targetKey == 0)
                    return true;

                int freeIdx = -1;
                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (s.Active && now >= s.ExpireTime)
                        s.Active = false;

                    if (!s.Active)
                    {
                        if (freeIdx < 0) freeIdx = i;
                        continue;
                    }

                    if (s.Kind == kind && s.TargetKey == targetKey)
                    {
                        if (s.OwnerEntityId == ownerId)
                        {
                            s.Pos = pos;
                            s.ExpireTime = now + durationSec;
                            return true;
                        }
                        return false;
                    }
                }

                if (freeIdx >= 0)
                {
                    _slots[freeIdx] = new IntentSlot
                    {
                        TargetKey = targetKey,
                        OwnerEntityId = ownerId,
                        Kind = kind,
                        Pos = pos,
                        ExpireTime = now + durationSec,
                        MaxHelpers = 0,
                        Active = true
                    };
                }
                return true;
            }

            public void ReleaseExclusive(IntentKind kind, long targetKey, long ownerId)
            {
                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (s.Active && s.Kind == kind && s.TargetKey == targetKey && s.OwnerEntityId == ownerId)
                        s.Active = false;
                }
            }

            public void PostCanAid(IntentKind aidKind, long targetKey, long ownerId, Vector3 pos, byte maxHelpers, float durationSec, float now, long originSquadId = 0L)
            {
                if (targetKey == 0)
                    return;

                byte clampedCap = (byte)Math.Min(2, Math.Max(1, (int)maxHelpers));
                int freeIdx = -1;
                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (s.Active && now >= s.ExpireTime)
                        s.Active = false;

                    if (!s.Active)
                    {
                        if (freeIdx < 0) freeIdx = i;
                        continue;
                    }

                    if (s.Kind == aidKind && s.TargetKey == targetKey)
                    {
                        s.OwnerEntityId = ownerId;
                        if (originSquadId != 0L) s.OriginSquadId = originSquadId;
                        s.Pos = pos;
                        s.MaxHelpers = clampedCap;
                        s.ExpireTime = now + durationSec;
                        return;
                    }
                }

                if (freeIdx >= 0)
                {
                    _slots[freeIdx] = new IntentSlot
                    {
                        TargetKey = targetKey,
                        OwnerEntityId = ownerId,
                        OriginSquadId = originSquadId,
                        Kind = aidKind,
                        Pos = pos,
                        ExpireTime = now + durationSec,
                        HelperCount = 0,
                        MaxHelpers = clampedCap,
                        Active = true
                    };
                }
            }

            public bool TryJoinCanAid(IntentKind aidKind, Vector3 helperPos, float maxDistMeters, long helperId, float now, out Vector3 aidPos, out long targetKey)
                => TryJoinCanAid(aidKind, helperPos, maxDistMeters, helperId, 0L, now, out aidPos, out targetKey);

            public bool TryJoinCanAid(IntentKind aidKind, Vector3 helperPos, float maxDistMeters, long helperId, long helperSquadId, float now, out Vector3 aidPos, out long targetKey)
            {
                float maxSq = maxDistMeters * maxDistMeters;
                float bestRankSq = float.MaxValue;
                int bestIdx = -1;
                aidPos = Vector3.zero;
                targetKey = 0;

                for (int i = 0; i < Capacity; i++)
                {
                    ref IntentSlot s = ref _slots[i];
                    if (!s.Active)
                        continue;
                    if (now >= s.ExpireTime)
                    {
                        s.Active = false;
                        continue;
                    }
                    if (s.Kind != aidKind || s.OwnerEntityId == helperId)
                        continue;

                    bool alreadyHelper = s.Helper0 == helperId || s.Helper1 == helperId;
                    if (!alreadyHelper && s.HelperCount >= s.MaxHelpers)
                        continue;

                    float dSq = (s.Pos - helperPos).sqrMagnitude;
                    if (dSq >= maxSq)
                        continue;

                    float rankSq = (helperSquadId != 0L && s.OriginSquadId == helperSquadId) ? (dSq * 0.45f) : dSq;
                    if (rankSq < bestRankSq)
                    {
                        bestRankSq = rankSq;
                        bestIdx = i;
                    }
                }

                if (bestIdx < 0)
                    return false;

                ref IntentSlot chosen = ref _slots[bestIdx];
                if (chosen.Helper0 != helperId && chosen.Helper1 != helperId)
                {
                    if (chosen.Helper0 == 0) chosen.Helper0 = helperId;
                    else chosen.Helper1 = helperId;
                    chosen.HelperCount++;
                }
                aidPos = chosen.Pos;
                targetKey = chosen.TargetKey;
                return true;
            }
        }

        public struct EmergentInput
        {
            public float Now;
            public Vector3 MyPos;
            public long SquadId;
            public bool IsLeader;
            public bool IsVehicle;
            public bool IsHeavyArmor;
            public bool IsLightArmor;
            public bool HasRadioLink;
            public bool IsRadioman;
            public bool RadioLinkDrifting;
            public bool IsMedic;
            public bool IsAmmoCarrier;
            public bool IsMachineGunnerOrBipod;
            public bool IsAtCapable;
            public bool FireLineBlocked;
            public bool ActiveAtArmorEngagement;

            public float RawHarmNow;
            public float SmoothedHarmNow;
            public float ProjectedHarm;
            public float EnemyRelief;
            public float Suppression;
            public int ActiveDangerStamps;
            public bool DoorwayFreshCasualtyAhead;
            public bool LiveGrenadeClose;
            public bool CloseAcousticThreat;
            public bool UnderFireCloseAmbush;
            public float UnderFireDist;
            public bool HasImmediateSidestepCover;
            public float NearestCoverDist;
            public bool HullBurningOrDoomed;

            public bool InCover;
            public bool ExposedSideOfWall;
            public bool IsOnBridge;
            public bool IsBleeding;
            public float BleedDurationSec;
            public bool HasBandage;
            public bool HasSmokeGrenade;
            public bool HasFragGrenade;
            public bool AmmoEmpty;
            public bool HasVisibleEnemy;
            public bool PointBlankThreat;
            public float VisibleEnemyDist;
            public float CanHarmTarget; // [0..1]: 0 for rifle vs heavy tank!

            public bool CoverAvailable;
            public bool FlankCoverAvailable;
            public bool AllyPinningThreat;
            public bool SmokeActive;
            public bool HasLastKnownThreat;
            public float LastKnownThreatDist;
            public bool TargetBehindCover;
            public bool Overwhelmed;
            public bool UncounterableArmorClose;
            public bool SuppressTacticalRetreats;

            public bool HasObjectiveTask;
            public bool InsideObjectiveZone;
            public bool IsHomeGroundDefender;
            public bool AnchoredOverlookingBeach;
            public bool AnchoredInFortifiedPosition;
            public float ObjectiveDist;
            public float ObjectiveUrgency; // [0..1]
            public int ClusteredEnemiesAtThreat;
            public bool ObjectiveTickingAgainstUs;
            public bool DefenderCapSweepAuthorized;

            // Interactables & Prerequisites
            public bool NearbyAmmoSource; // crate / box / ammo carrier / buddy / corpse
            public bool NeedsPrimaryWeaponUpgrade; // unarmed/pistol-only soldier (e.g. bailed crew) near a dropped rifle/SMG
            public bool NeedsAtWeaponScavenge; // dropped AT launcher / AT grenade available nearby
            public bool AllyNeedsAmmoDropNearby;
            public bool HasInjuredAlly;
            public float InjuredAllyHarm;
            public bool InjuredAllyInOpen;
            public bool HasDownedAllyToDrag;
            public bool HasSurrenderedPrisoner;
            public bool HasAidOverwatchNeed;
            public bool InjuredAllySameSquad;
            public bool DownedAllySameSquad;
            public bool PrisonerSameSquad;
            public bool AidOverwatchSameSquad;
            public float SquadCohesionBonus; // [0..1] soft attraction to staying near living squadmates
            public float CoverDisciplineMult;
            public float TacticalAggressionMult;
            public float DefenderHoldMult;
            public bool IsCautiousCoverDiscipline;
            public bool HasStreetHazardOrRecentGunfire;
            public bool CoverSettledHold;
            public bool PostKillOrContactHold;
            public bool IsVantageOrOverwatchSpot;
            public bool OverextendedAheadOfSquad;
            public bool OutnumberedWithoutSupport;
            public bool FriendlyArmorNearby;
            public bool FriendlyPrepBarrageActive;
            public byte NationSpecial;

            // Vehicle-specific
            public bool NeedsTrackOrEngineRepair;
            public float PrereqBlockedUntil;
            public byte PrereqBlockedAction;
            public float RejectedActionUntil;
            public byte RejectedAction;

            public Tier2SquadDirective SquadDirective;
            public float SectorDesperationBias;
            public EmergentActionId CurrentStep0;
            public EmergentReflexKind LastReflexKind;
            public float LastReflexTime;
        }

        public struct EmergentDecision
        {
            public EmergentActionId Step0;
            public EmergentActionId Step1;
            public EmergentReflexKind Reflex;
            public float Score;
            public EmergentActionId RunnerUp;
            public float RunnerUpScore;
            public float HarmNow;
            public float HarmProj;
            public float TotalHarm;
            public float WinUrgency;
            public float CanHarm;
            public float ChainHarm;
            public float DecideTime;
            public float CommitUntil;
            public bool UnsafePrereqRejected;
            public EmergentActionId RejectedPrereqAction;
            public string Reason;
        }

        public struct SoldierEmergentState
        {
            public bool WeightsInitialized;
            public int CachedVetTier;
            public float CachedDesperation;
            public float CachedLeaderMorale;
            public float CachedIndividualismScale;
            public EmergentWeights Weights;

            public bool HasDecision;
            public float SmoothedHarmNow;
            public float LastSampleTime;
            public float NextPlanTime;
            public float PrereqBlockedUntil;
            public EmergentActionId PrereqBlockedAction;
            public float RejectedActionUntil;
            public EmergentActionId RejectedAction;
            public EmergentDecision CurrentDecision;

            // Thrash Watchdog & Trace Dedup
            public EmergentActionId LastActionForFlip;
            public float FlipWindowStart;
            public byte RecentFlipCount;
            public ulong LastTraceSig;
            public float LastTraceTime;
            public bool DeathDangerStamped;
            public EmergentReflexKind LastReflexKind;
            public float LastReflexTime;

            // Qualitative Scorecard & Autopsy Telemetry
            public float ActionStartedAt;
            public Vector3 RecentAnchorPos;
            public float RecentAnchorTime;
            public float LastMoved5s;
            public float LastHitTime;
            public float LastHitDist;
            public byte LastHitKind; // 0=unk, 1=inf, 2=veh, 3=blast, 4=bleed
            public byte LastHitCause; // Logic.BotDeathCauseKind
            public uint LastInputFlags;
            public bool ProfileTraced;
            public int LastProfileTraceVet;
            public float LastProfileTraceDesp;
        }

        public struct VehicleEmergentState
        {
            public bool HasDecision;
            public float SmoothedHarmNow;
            public float LastSampleTime;
            public float RepairBlockedUntil;
            public EmergentDecision CurrentDecision;
            public ulong LastTraceSig;
        }

        public struct Tier2SquadInput
        {
            public float Now;
            public int AliveMembers;
            public float AvgSquadHarm;
            public float ProjectedLaneHarm;
            public float DecayedRecentDeaths;
            public float EnemyRelief;
            public float ObjectiveDist;
            public float ObjectiveUrgency;
            public bool HasActiveThreat;
            public float ThreatDist;
            public bool ThreatIsArmor;
            public bool SquadHasAT;
            public bool SquadHasSmoke;
            public bool SquadOutOfAmmo;
            public bool AllySquadPinning;
            public bool FlankCoverAvailable;
            public bool HasIntactRadio;
            public bool IsVehicleCrew;
            public bool VehicleCanFight;
            public bool IsDefendingObjective;
            public bool ObjectiveTickingAgainstUs;
            public bool LeaderIsSpearhead;
            public bool IsGyokusaiOrFinalStand;
            public bool SuppressTacticalRetreats;
            public float SectorDesperationBias;
        }

        public struct Tier2SquadDecision
        {
            public Tier2SquadDirective Directive;
            public Tier2BalkReason BalkReason;
            public float SurviveUtility;
            public float WinUtility;
            public bool RequestSmoke;
            public bool RequestArmorOrArty;
            public string Reason;
        }

        public struct Tier3NetInput
        {
            public float Now;
            public int ActiveSquads;
            public int BalkingSquads;
            public int MiaSilentTimeouts;
            public float LaneHarmHeat;
            public float EnemyRelief;
            public float TicketRatio01;
            public float CriticalObjectiveThreat01; // [0..1] how close a crucial flag/final cap is to collapsing
            public bool SmokeAvailable;
            public bool ArtilleryAvailable;
            public bool TanksAvailable;
            public bool CasAvailable;
            public bool AtAssetsAvailable;
            public bool InfantryBlockedByArmor;
            public bool TankNeedsInfantryScreen;
            public bool AlternativeFlankOpen;
            public bool FreshSpawnNeedsStaging;
            public bool HasCollapsingFriendlyCap;
            public bool HasShreddedEncircledSquad;
        }

        public struct Tier3NetDecision
        {
            public Tier3NetLever PrimaryLever;
            public Tier3NetLever SecondaryLever;
            public float SectorDesperationBias;
            public float NetHarm;
            public float NetWin;
            public string Reason;
        }

        public enum DefensiveMedicTier : byte
        {
            HoldCoverAbort = 0,
            DragToCoverThenRevive = 1,
            DirectReviveInPlace = 2
        }

        public static DefensiveMedicTier EvaluateDefensiveMedicTier(
            bool injuredInOpen,
            bool smokeActive,
            bool hasVisibleCloseEnemy,
            float medicHarmNow,
            float patientProjectedHarm,
            float medicSuppression,
            bool canDragCandidate,
            bool alreadyCarryingBody)
        {
            if (alreadyCarryingBody)
                return DefensiveMedicTier.DragToCoverThenRevive;

            if (!injuredInOpen ||
                smokeActive ||
                (patientProjectedHarm < 0.28f && medicHarmNow < 0.25f && medicSuppression < 18.0f && !hasVisibleCloseEnemy))
            {
                return DefensiveMedicTier.DirectReviveInPlace;
            }

            if (hasVisibleCloseEnemy || medicSuppression >= 34.0f || medicHarmNow >= 0.58f || patientProjectedHarm >= 0.70f)
                return DefensiveMedicTier.HoldCoverAbort;

            return canDragCandidate
                ? DefensiveMedicTier.DragToCoverThenRevive
                : DefensiveMedicTier.HoldCoverAbort;
        }

        public static float SmoothHarmEnvelope(float prev, float sample, float dt, float attackRate = 12.0f, float decayRate = 0.38f)
        {
            dt = Mathf.Clamp(dt, 0.01f, 2.0f);
            float rate = sample >= prev ? attackRate : decayRate;
            float alpha = 1.0f - Mathf.Exp(-rate * dt);
            return Mathf.Clamp01(prev + (sample - prev) * alpha);
        }

        public static bool IsSafeForDuration(float projectedAndNowHarm, float durationSec, float riskThreshold)
        {
            float cumulativeHarm = projectedAndNowHarm * (0.65f + 0.12f * Mathf.Max(0f, durationSec));
            return cumulativeHarm <= riskThreshold;
        }

        internal static EmergentWeights ComputeWeights(
            in VeteranAndTacticsPatches.FactionCommandProfile faction,
            VeteranAndTacticsPatches.SoldierPersonality pers,
            float vet01,
            uint entityHash,
            float desperationBias = 0f,
            bool isLeader = false,
            bool isRadioman = false,
            float leaderMoraleDelta = 0f,
            float individualismScale = 1.0f)
        {
            // Seeded +/- 12% individual variation so squadmates don't behave identically
            float u1 = ((entityHash & 255u) / 255.0f) * 2.0f - 1.0f;
            float u2 = (((entityHash >> 8) & 255u) / 255.0f) * 2.0f - 1.0f;
            float u3 = (((entityHash >> 16) & 255u) / 255.0f);

            float persSurvive = 1.0f;
            float persWin = 1.0f;
            float persRisk = 1.0f;
            float persAid = 1.0f;
            float persInd = 0.42f;
            float biasSuppress = 1.0f;
            float biasSmoke = 1.0f;
            float biasFlank = 1.0f;
            float biasFrag = 1.0f;
            float biasBayonet = 1.0f;
            float biasStandoff = 1.0f;

            switch (pers)
            {
                case VeteranAndTacticsPatches.SoldierPersonality.Leader_Spearhead:
                case VeteranAndTacticsPatches.SoldierPersonality.Assaulter_Shock:
                case VeteranAndTacticsPatches.SoldierPersonality.TankCrew_Brawler:
                case VeteranAndTacticsPatches.SoldierPersonality.Pilot_Daredevil:
                    persSurvive = 0.86f; persWin = 1.24f; persRisk = 1.22f; persInd = 0.55f;
                    biasFlank = 1.18f; biasBayonet = 1.25f; biasStandoff = 0.80f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Assaulter_Breacher:
                    persSurvive = 0.90f; persWin = 1.18f; persRisk = 1.16f;
                    biasFrag = 1.28f; biasSmoke = 1.15f; biasBayonet = 1.18f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Assaulter_Skirmisher:
                case VeteranAndTacticsPatches.SoldierPersonality.LightCrew_Outrider:
                    persSurvive = 0.96f; persWin = 1.10f; persRisk = 1.06f; persInd = 0.65f;
                    biasFlank = 1.24f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Cautious:
                case VeteranAndTacticsPatches.SoldierPersonality.Leader_OldGuard:
                case VeteranAndTacticsPatches.SoldierPersonality.TankCrew_Sniper:
                case VeteranAndTacticsPatches.SoldierPersonality.Pilot_Disciplined:
                case VeteranAndTacticsPatches.SoldierPersonality.LightCrew_FlakWatch:
                    persSurvive = 1.22f; persWin = 0.92f; persRisk = 0.82f; persInd = 0.30f;
                    biasStandoff = 1.26f; biasSuppress = 1.14f; biasBayonet = 0.72f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Grenadier:
                    biasFrag = 1.32f; biasSmoke = 1.16f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Gunner_Anchor:
                case VeteranAndTacticsPatches.SoldierPersonality.Gunner_Overwatch:
                    persSurvive = 1.10f; persWin = 0.96f; persRisk = 0.90f; persAid = 1.18f; persInd = 0.25f;
                    biasSuppress = 1.35f; biasStandoff = 1.20f; biasFlank = 0.78f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Gunner_AssaultMG:
                    persWin = 1.12f; persRisk = 1.08f; biasSuppress = 1.22f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Marksman_Deadeye:
                case VeteranAndTacticsPatches.SoldierPersonality.Marksman_Stalker:
                    persSurvive = 1.16f; persRisk = 0.84f; persInd = 0.78f;
                    biasStandoff = 1.38f; biasFlank = 1.14f; biasBayonet = 0.65f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Marksman_Spotter:
                    persSurvive = 1.12f; persAid = 1.22f; biasStandoff = 1.24f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.AT_TankHunter:
                case VeteranAndTacticsPatches.SoldierPersonality.AT_Demolitionist:
                    persWin = 1.14f; persRisk = 1.10f; persInd = 0.58f;
                    biasFlank = 1.18f; biasFrag = 1.20f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.AT_Ambusher:
                    persSurvive = 1.14f; persInd = 0.70f; biasStandoff = 1.16f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Medic_Heroic:
                    persRisk = 1.14f; persAid = 1.42f; biasSmoke = 1.26f; persInd = 0.28f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Medic_Combat:
                    persAid = 1.24f; biasSmoke = 1.12f; persInd = 0.34f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Medic_Triage:
                    persSurvive = 1.18f; persRisk = 0.85f; persAid = 1.26f; persInd = 0.24f;
                    break;

                case VeteranAndTacticsPatches.SoldierPersonality.Leader_Tactician:
                case VeteranAndTacticsPatches.SoldierPersonality.TankCrew_Support:
                case VeteranAndTacticsPatches.SoldierPersonality.LightCrew_Escort:
                case VeteranAndTacticsPatches.SoldierPersonality.Pilot_Ace:
                    persWin = 1.08f; persAid = 1.16f; biasSmoke = 1.10f; biasFlank = 1.12f;
                    break;
            }

            if (faction.PreferAmbushWhenAlone) persInd += 0.16f;
            if (faction.AllowDisconnectedLocalFlank) persInd += 0.08f;
            if (isLeader) persInd = Mathf.Max(0.18f, persInd - 0.14f);
            if (isRadioman) persInd = Mathf.Max(0.12f, persInd - 0.18f);
            float indScale = Mathf.Clamp01(individualismScale);
            float individualism = Mathf.Clamp01((persInd + (u3 - 0.5f) * 0.22f) * indScale);

            // Convert legacy CostMults cleanly into utility multipliers (>1 boosts preference)
            float facSuppress = faction.SuppressCostMult > 0.1f ? (1.0f / faction.SuppressCostMult) : 1.0f;
            float facSmoke = faction.SmokeCostMult > 0.1f ? (1.0f / faction.SmokeCostMult) : 1.0f;
            float facFlank = faction.FlankMoveCostMult > 0.1f ? (1.0f / faction.FlankMoveCostMult) : 1.0f;
            float facFrag = faction.FragFlushCostMult > 0.1f ? (1.0f / faction.FragFlushCostMult) : 1.0f;
            float facBayonet = faction.BayonetBreachCostMult > 0.1f ? (1.0f / faction.BayonetBreachCostMult) : 1.0f;
            float facAid = faction.ComradeAidAndDragMult > 0.1f ? (1.0f / faction.ComradeAidAndDragMult) : 1.0f;
            float facScavenge = faction.ScavengeAndResupplyMult > 0.1f ? (1.0f / faction.ScavengeAndResupplyMult) : 1.0f;
            float facStandoff = faction.OverwatchHoldCostMult > 0.1f ? (1.0f / faction.OverwatchHoldCostMult) : 1.0f;

            // Attrition pivot threshold also scales how much institutional risk doctrine tolerates vs cautious maneuvers
            float docRisk = Mathf.Clamp((faction.SuppressionThresholdBase > 1f ? faction.SuppressionThresholdBase / 18.0f : 1.0f), 0.78f, 1.32f);
            float clampedDesp = Mathf.Clamp(desperationBias, 0f, 0.55f);
            float clampedMorale = Mathf.Clamp(leaderMoraleDelta, -0.20f, 0.20f);

            // Tier 1 Invariant: baseline Survive (1.35) > Win (0.95)
            float wSurvive = Mathf.Clamp(1.35f * persSurvive * (1.0f + u1 * 0.10f) - clampedDesp * 0.35f - clampedMorale * 0.90f, 0.70f, 2.25f);
            float wWin = Mathf.Clamp(0.95f * persWin * (1.0f + u2 * 0.12f) + clampedDesp * 0.65f + clampedMorale * 0.65f, 0.60f, 2.05f);
            float riskThreshold = Mathf.Clamp(0.46f * persRisk * docRisk * (0.95f + 0.12f * vet01) + clampedDesp * 0.40f + clampedMorale, 0.22f, 0.96f);
            float wAid = Mathf.Clamp(1.0f * persAid * facAid * (1.18f - 0.36f * individualism), 0.45f, 1.90f);
            if (isRadioman)
            {
                wSurvive = Mathf.Clamp(wSurvive * 1.18f, 0.70f, 2.25f);
                riskThreshold = Mathf.Clamp(riskThreshold * 0.85f, 0.22f, 0.90f);
            }

            return new EmergentWeights
            {
                WSurvive = wSurvive,
                WWin = wWin,
                RiskThreshold = riskThreshold,
                WAid = wAid,
                Individualism = individualism,
                HarmAccuracy = Mathf.Clamp01(0.35f + 0.65f * vet01),
                BiasSuppress = Mathf.Clamp(biasSuppress * facSuppress, 0.65f, 1.65f),
                BiasSmoke = Mathf.Clamp(biasSmoke * facSmoke, 0.65f, 1.65f),
                BiasFlank = Mathf.Clamp(biasFlank * facFlank * (0.90f + 0.25f * individualism), 0.65f, 1.75f),
                BiasFrag = Mathf.Clamp(biasFrag * facFrag, 0.65f, 1.65f),
                BiasBayonet = Mathf.Clamp(biasBayonet * facBayonet, 0.55f, 1.75f),
                BiasStandoff = Mathf.Clamp(biasStandoff * facStandoff, 0.65f, 1.70f),
                BiasAid = wAid,
                BiasScavenge = Mathf.Clamp(facScavenge * (0.92f + 0.20f * individualism), 0.65f, 1.65f)
            };
        }

        public static bool EvaluateFastReflex(
            in EmergentInput inp,
            in EmergentWeights w,
            float now,
            out EmergentDecision decision)
        {
            decision = default;
            float harmTotal = Mathf.Clamp01(inp.SmoothedHarmNow + inp.ProjectedHarm * (1.15f - 0.30f * w.HarmAccuracy));

            if (inp.LiveGrenadeClose &&
                !(inp.CurrentStep0 == EmergentActionId.EvadeGrenade && inp.LastReflexTime > 0f && (now - inp.LastReflexTime) < 0.75f))
            {
                decision = MakeReflexDecision(EmergentActionId.EvadeGrenade, EmergentReflexKind.LiveGrenade, harmTotal, 0.95f, inp, now, 1.0f, "reflex_live_grenade");
                return true;
            }

            if (inp.IsVehicle && inp.HullBurningOrDoomed && inp.CurrentStep0 != EmergentActionId.VehicleBailout)
            {
                decision = MakeReflexDecision(EmergentActionId.VehicleBailout, EmergentReflexKind.HullCookoffDoom, harmTotal, 0.98f, inp, now, 2.0f, "reflex_hull_doom");
                return true;
            }

            if (inp.IsVehicle)
                return false;

            if (inp.PointBlankThreat && inp.CanHarmTarget > 0.10f &&
                inp.CurrentStep0 != EmergentActionId.CloseBreach &&
                (inp.LastReflexTime <= 0f || (now - inp.LastReflexTime) >= 0.85f))
            {
                decision = MakeReflexDecision(EmergentActionId.CloseBreach, EmergentReflexKind.PointBlankAmbush, harmTotal, 0.85f, inp, now, 0.85f, "reflex_cqb_ambush");
                return true;
            }

            bool cqbLoaded = inp.HasVisibleEnemy && !inp.AmmoEmpty && inp.CanHarmTarget > 0.20f && inp.VisibleEnemyDist <= 9.0f;
            bool suppressFleeForCqb = cqbLoaded || (inp.PointBlankThreat && inp.CanHarmTarget > 0.10f);
            bool ambushHold = inp.UnderFireCloseAmbush && !inp.AmmoEmpty && !inp.UncounterableArmorClose && !inp.HasImmediateSidestepCover;

            if (inp.DoorwayFreshCasualtyAhead && !inp.InCover && !suppressFleeForCqb && !ambushHold && harmTotal >= 0.30f &&
                inp.CurrentStep0 != EmergentActionId.SeekCover &&
                inp.CurrentStep0 != EmergentActionId.PopSmoke &&
                inp.CurrentStep0 != EmergentActionId.EvadeGrenade &&
                inp.CurrentStep0 != EmergentActionId.FallbackRegroup &&
                (inp.LastReflexTime <= 0f || (now - inp.LastReflexTime) >= 4.0f))
            {
                EmergentActionId act = (!inp.CoverAvailable && inp.HasSmokeGrenade && !inp.IsHomeGroundDefender) ? EmergentActionId.PopSmoke : EmergentActionId.SeekCover;
                decision = MakeReflexDecision(act, EmergentReflexKind.DoorwayFreshCasualty, harmTotal, 0.82f, inp, now, 1.50f, "reflex_doorway_cas");
                return true;
            }

            if (inp.SmoothedHarmNow >= 0.72f && !inp.InCover && !suppressFleeForCqb && !ambushHold &&
                inp.CurrentStep0 != EmergentActionId.SeekCover &&
                inp.CurrentStep0 != EmergentActionId.PopSmoke &&
                inp.CurrentStep0 != EmergentActionId.FallbackRegroup &&
                (inp.LastReflexTime <= 0f || (now - inp.LastReflexTime) >= 3.0f))
            {
                decision = MakeReflexDecision(EmergentActionId.SeekCover, EmergentReflexKind.SuddenPenetratingFire, harmTotal, 0.84f, inp, now, 2.60f, "reflex_penetrating_fire");
                return true;
            }

            if (inp.IsBleeding && inp.HasBandage && !inp.InCover && inp.CoverAvailable && !suppressFleeForCqb && !ambushHold && inp.SmoothedHarmNow >= 0.45f &&
                inp.CurrentStep0 != EmergentActionId.SeekCover &&
                inp.CurrentStep0 != EmergentActionId.PopSmoke &&
                inp.CurrentStep0 != EmergentActionId.SelfBandage &&
                inp.CurrentStep0 != EmergentActionId.FallbackRegroup &&
                (inp.LastReflexTime <= 0f || (now - inp.LastReflexTime) >= 3.0f))
            {
                decision = MakeReflexDecision(EmergentActionId.SeekCover, EmergentReflexKind.LethalBleedExposed, harmTotal, 0.76f, inp, now, 1.50f, "reflex_bleed_seek_cover");
                return true;
            }

            float acousticCd = (!ambushHold && inp.LastReflexKind == EmergentReflexKind.CloseAcousticAlert) ? 5.5f : 2.5f;
            if ((inp.CloseAcousticThreat || ambushHold) && !inp.HasVisibleEnemy && !inp.AmmoEmpty &&
                !inp.UncounterableArmorClose &&
                (ambushHold || !(harmTotal >= 0.70f && !inp.InCover)) &&
                inp.CurrentStep0 != EmergentActionId.HoldAndFight &&
                inp.CurrentStep0 != EmergentActionId.SeekCover &&
                inp.CurrentStep0 != EmergentActionId.EvadeGrenade &&
                inp.CurrentStep0 != EmergentActionId.PopSmoke &&
                inp.CurrentStep0 != EmergentActionId.SelfBandage &&
                inp.CurrentStep0 != EmergentActionId.MedicHeal &&
                inp.CurrentStep0 != EmergentActionId.DragCasualty &&
                inp.CurrentStep0 != EmergentActionId.FallbackRegroup &&
                (inp.LastReflexTime <= 0f || (now - inp.LastReflexTime) >= acousticCd))
            {
                decision = MakeReflexDecision(
                    EmergentActionId.HoldAndFight,
                    EmergentReflexKind.CloseAcousticAlert,
                    harmTotal,
                    ambushHold ? 0.85f : 0.74f,
                    inp,
                    now,
                    ambushHold ? 1.10f : 1.35f,
                    ambushHold ? "reflex_close_ambush" : "reflex_close_acoustic");
                return true;
            }

            return false;
        }

        private static EmergentDecision MakeReflexDecision(
            EmergentActionId act,
            EmergentReflexKind reflex,
            float harmTotal,
            float score,
            in EmergentInput inp,
            float now,
            float commitSec,
            string reason)
        {
            return new EmergentDecision
            {
                Step0 = act,
                Step1 = EmergentActionId.None,
                Reflex = reflex,
                Score = score,
                RunnerUp = EmergentActionId.None,
                RunnerUpScore = 0f,
                HarmNow = inp.SmoothedHarmNow,
                HarmProj = inp.ProjectedHarm,
                TotalHarm = harmTotal,
                WinUrgency = inp.ObjectiveUrgency,
                CanHarm = inp.CanHarmTarget,
                ChainHarm = harmTotal,
                DecideTime = now,
                CommitUntil = now + commitSec,
                Reason = reason
            };
        }

        public static EmergentDecision EvaluateDeliberative(
            in EmergentInput inp,
            in EmergentWeights w,
            in EmergentDecision prev,
            float now)
        {
            float effProjHarm = inp.ProjectedHarm * (1.18f - 0.32f * w.HarmAccuracy);
            float curHarm = Mathf.Clamp01(inp.SmoothedHarmNow + effProjHarm - inp.EnemyRelief * 0.20f);
            bool hasCommit = prev.Step0 != EmergentActionId.None && now < prev.CommitUntil;
            EmergentActionId prevStep0 = prev.Step0;
            bool hasSoftTail = !hasCommit && prevStep0 != EmergentActionId.None && now < prev.CommitUntil + 3.0f;
            bool safeInCover = inp.InCover && !inp.ExposedSideOfWall;
            bool cqbImmediate = !inp.IsVehicle && inp.HasVisibleEnemy && !inp.AmmoEmpty && inp.CanHarmTarget > 0.20f && inp.VisibleEnemyDist <= 12.0f;
            bool cqbExposedReload = !inp.IsVehicle &&
                                    !safeInCover &&
                                    inp.AmmoEmpty &&
                                    !inp.PointBlankThreat &&
                                    inp.HasVisibleEnemy &&
                                    inp.VisibleEnemyDist > 4.8f &&
                                    inp.VisibleEnemyDist <= 22.0f;
            bool ambushFightBack = !inp.IsVehicle && inp.UnderFireCloseAmbush && !inp.AmmoEmpty && !inp.UncounterableArmorClose && !inp.HasImmediateSidestepCover;

            var s = new DeliberativeEvalState
            {
                EffProjHarm = effProjHarm,
                CurHarm = curHarm,
                HasCommit = hasCommit,
                HasSoftTail = hasSoftTail,
                PrevStep0 = prevStep0,
                WSurv = w.WSurvive,
                WWin = w.WWin,
                WAid = w.WAid,
                CqbImmediate = cqbImmediate,
                CqbExposedReload = cqbExposedReload,
                AmbushFightBack = ambushFightBack,
                RejUntil = inp.RejectedActionUntil,
                RejAct = inp.RejectedAction,
                Now = now,
                SafeInCover = safeInCover,
                SqAff = Mathf.Lerp(1.45f, 1.12f, w.Individualism),
                PrereqResupplyBlocked = now < inp.PrereqBlockedUntil && inp.PrereqBlockedAction == (byte)EmergentActionId.ResupplyAmmo,
                PrereqBandageBlocked = now < inp.PrereqBlockedUntil && inp.PrereqBlockedAction == (byte)EmergentActionId.SelfBandage,
                PrereqMedicBlocked = now < inp.PrereqBlockedUntil && inp.PrereqBlockedAction == (byte)EmergentActionId.MedicHeal,
                BestScore = -999f,
                BestStep0 = EmergentActionId.None,
                BestStep1 = EmergentActionId.None,
                RunnerScore = -999f,
                RunnerAct = EmergentActionId.None,
                BestChainHarm = curHarm,
                UnsafePrereqRejected = false,
                RejectedPrereqAction = EmergentActionId.None,
                BestReason = "idle"
            };

            if (inp.IsVehicle)
            {
                // ---- TANK / VEHICLE CREW ----
                float bailRiskHarm = inp.HullBurningOrDoomed
                    ? 0.98f
                    : (inp.UncounterableArmorClose && inp.AmmoEmpty ? 0.85f : Mathf.Clamp01(curHarm * 0.65f));

                if (inp.NeedsTrackOrEngineRepair && !(now < inp.PrereqBlockedUntil && inp.PrereqBlockedAction == (byte)EmergentActionId.VehicleFieldRepair))
                {
                    float repairChainHarm = Mathf.Max(inp.SmoothedHarmNow, curHarm);
                    bool safeFor10s = IsSafeForDuration(repairChainHarm, 10.0f, w.RiskThreshold);
                    if (safeFor10s)
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.VehicleFieldRepair,
                            EmergentActionId.VehicleFaceAndFight,
                            curHarm * 0.45f,
                            0.38f,
                            0.08f,
                            repairChainHarm,
                            0.14f,
                            "safe_field_repair");
                    }
                    else
                    {
                        s.UnsafePrereqRejected = true;
                        s.RejectedPrereqAction = EmergentActionId.VehicleFieldRepair;
                    }
                }

                if (bailRiskHarm >= 0.82f)
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.VehicleBailout,
                        EmergentActionId.None,
                        0.22f,
                        0.0f,
                        0f,
                        0.22f,
                        0.20f,
                        "hull_doom_bail");
                }

                // Default: keep buttoned up, angle thick frontal armor toward threat, fight!
                float fightAfterHarm = Mathf.Max(0f, curHarm * 0.55f - inp.CanHarmTarget * 0.25f);
                float fightWin = (inp.HasVisibleEnemy ? inp.CanHarmTarget * 0.35f : 0f) + (inp.HasObjectiveTask ? 0.22f : 0.08f);
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.VehicleFaceAndFight,
                    EmergentActionId.None,
                    fightAfterHarm,
                    fightWin,
                    0f,
                    fightAfterHarm,
                    0.06f,
                    inp.CanHarmTarget > 0.05f ? "armor_angle_engage" : "armor_angle_standoff");
            }
            else
            {
                // ---- INFANTRY ----
                s.OpenFieldMidFireHold = !safeInCover &&
                                         !ambushFightBack &&
                                         !inp.AmmoEmpty &&
                                         !inp.UncounterableArmorClose &&
                                         !inp.HasImmediateSidestepCover &&
                                         curHarm < 0.40f &&
                                         inp.UnderFireDist > 16.0f &&
                                         inp.UnderFireDist <= 30.0f &&
                                         inp.NearestCoverDist > 14.0f;
                ScoreSurvivalActions(in inp, in w, ref s);
                ScoreSupportAndSquadActions(in inp, in w, ref s);
                ScoreAttackAndFlankActions(in inp, in w, ref s);
            }

            if (s.BestStep0 == EmergentActionId.None)
            {
                bool unsafeToMove = curHarm >= w.RiskThreshold * 0.65f || inp.InCover || inp.SquadDirective == Tier2SquadDirective.BalkNeedSupport;
                bool hasEngageableVis = inp.HasVisibleEnemy && inp.CanHarmTarget > 0.05f;
                if ((hasCommit || hasSoftTail) && prevStep0 == EmergentActionId.SeekCover && !inp.InCover && inp.CoverAvailable && !hasEngageableVis && !s.IsActionRejected(EmergentActionId.SeekCover))
                {
                    s.BestStep0 = EmergentActionId.SeekCover;
                    s.BestReason = "default_take_cover";
                }
                else if ((hasCommit || hasSoftTail) && prevStep0 == EmergentActionId.HoldAndFight && (inp.InCover || hasEngageableVis || !inp.CoverAvailable))
                {
                    s.BestStep0 = EmergentActionId.HoldAndFight;
                    s.BestReason = "default_hold_cover";
                }
                else if ((hasCommit || hasSoftTail) && prevStep0 == EmergentActionId.AdvanceObjective && inp.HasObjectiveTask && !inp.InsideObjectiveZone && !unsafeToMove && !s.IsActionRejected(EmergentActionId.AdvanceObjective))
                {
                    s.BestStep0 = EmergentActionId.AdvanceObjective;
                    s.BestReason = "default_advance";
                }
                else if (inp.HasObjectiveTask && !inp.InsideObjectiveZone && !unsafeToMove && !s.IsActionRejected(EmergentActionId.AdvanceObjective))
                {
                    s.BestStep0 = EmergentActionId.AdvanceObjective;
                    s.BestReason = "default_advance";
                }
                else if (!inp.InCover && inp.CoverAvailable && !hasEngageableVis &&
                         !inp.UnderFireCloseAmbush &&
                         !s.IsActionRejected(EmergentActionId.SeekCover) &&
                         (inp.InsideObjectiveZone || inp.IsHomeGroundDefender || !inp.HasObjectiveTask))
                {
                    s.BestStep0 = EmergentActionId.SeekCover;
                    s.BestReason = "default_take_cover";
                }
                else
                {
                    s.BestStep0 = EmergentActionId.HoldAndFight;
                    s.BestReason = "default_hold_cover";
                }
                s.BestScore = 0.05f;
            }

            float dwell = (s.BestStep0 == EmergentActionId.SeekCover ||
                           s.BestStep0 == EmergentActionId.FlankManeuver ||
                           s.BestStep0 == EmergentActionId.MedicHeal ||
                           s.BestStep0 == EmergentActionId.DragCasualty ||
                           s.BestStep0 == EmergentActionId.FallbackRegroup)
                ? 3.0f
                : ((s.BestStep0 == EmergentActionId.AdvanceObjective || s.BestStep0 == EmergentActionId.SuppressPin)
                    ? 2.8f
                    : (s.BestStep0 == EmergentActionId.SelfBandage || s.BestStep0 == EmergentActionId.VehicleFieldRepair
                        ? 3.5f
                        : ((s.BestStep0 == EmergentActionId.HoldAndFight && inp.InCover && !inp.ExposedSideOfWall && (inp.PostKillOrContactHold || inp.CoverSettledHold))
                            ? 3.0f
                            : 2.2f)));

            return new EmergentDecision
            {
                Step0 = s.BestStep0,
                Step1 = s.BestStep1,
                Reflex = EmergentReflexKind.None,
                Score = s.BestScore,
                RunnerUp = s.RunnerAct,
                RunnerUpScore = s.RunnerScore > -900f ? s.RunnerScore : 0f,
                HarmNow = inp.SmoothedHarmNow,
                HarmProj = effProjHarm,
                TotalHarm = curHarm,
                WinUrgency = inp.ObjectiveUrgency,
                CanHarm = inp.CanHarmTarget,
                ChainHarm = s.BestChainHarm,
                DecideTime = now,
                CommitUntil = now + dwell,
                UnsafePrereqRejected = s.UnsafePrereqRejected,
                RejectedPrereqAction = s.RejectedPrereqAction,
                Reason = s.BestReason
            };
        }

        private struct DeliberativeEvalState
        {
            public float EffProjHarm;
            public float CurHarm;
            public bool HasCommit;
            public bool HasSoftTail;
            public EmergentActionId PrevStep0;
            public float WSurv;
            public float WWin;
            public float WAid;
            public bool CqbImmediate;
            public bool CqbExposedReload;
            public bool AmbushFightBack;
            public float RejUntil;
            public byte RejAct;
            public float Now;
            public bool SafeInCover;
            public bool OpenFieldMidFireHold;
            public float SqAff;
            public bool PrereqResupplyBlocked;
            public bool PrereqBandageBlocked;
            public bool PrereqMedicBlocked;
            public float BestScore;
            public EmergentActionId BestStep0;
            public EmergentActionId BestStep1;
            public float RunnerScore;
            public EmergentActionId RunnerAct;
            public float BestChainHarm;
            public bool UnsafePrereqRejected;
            public EmergentActionId RejectedPrereqAction;
            public string BestReason;

            public readonly bool IsActionRejected(EmergentActionId a)
                => Now < RejUntil && RejAct == (byte)a;
        }

        private static void ConsiderCandidate(
            ref DeliberativeEvalState s,
            EmergentActionId act0,
            EmergentActionId act1,
            float afterHarm,
            float winDelta,
            float aidDelta,
            float chainHarm,
            float extraBonus,
            string reason)
        {
            if (s.IsActionRejected(act0) && act0 != EmergentActionId.HoldAndFight && act0 != EmergentActionId.EvadeGrenade)
            {
                if (act0 == EmergentActionId.SeekCover ||
                    act0 == EmergentActionId.FlankManeuver ||
                    act0 == EmergentActionId.FragFlush ||
                    act0 == EmergentActionId.PopSmoke ||
                    act0 == EmergentActionId.AdvanceObjective ||
                    act0 == EmergentActionId.MedicHeal ||
                    act0 == EmergentActionId.DragCasualty ||
                    act0 == EmergentActionId.LiberatePrisoner ||
                    act0 == EmergentActionId.MaintainRadioLink ||
                    act0 == EmergentActionId.PushAmmoDrop)
                {
                    return;
                }
                extraBonus -= 0.65f;
            }

            float deltaSurvive = s.CurHarm - afterHarm;
            float swCost = (s.HasCommit && s.PrevStep0 != act0)
                ? 0.30f
                : ((s.HasSoftTail && s.PrevStep0 != act0) ? 0.13f : 0.0f);
            bool movePeerFlip = (s.HasCommit || s.HasSoftTail) &&
                                ((s.PrevStep0 == EmergentActionId.AdvanceObjective && act0 == EmergentActionId.FlankManeuver) ||
                                 (s.PrevStep0 == EmergentActionId.FlankManeuver && act0 == EmergentActionId.AdvanceObjective));
            if (movePeerFlip)
            {
                swCost += 0.07f;
            }
            else if (s.HasCommit || s.HasSoftTail)
            {
                bool tacticalPeerFlip =
                    (s.PrevStep0 == EmergentActionId.SeekCover && act0 == EmergentActionId.AdvanceObjective) ||
                    (s.PrevStep0 == EmergentActionId.AdvanceObjective && act0 == EmergentActionId.SeekCover) ||
                    (s.PrevStep0 == EmergentActionId.SeekCover && act0 == EmergentActionId.HoldAndFight) ||
                    (s.PrevStep0 == EmergentActionId.HoldAndFight && act0 == EmergentActionId.SeekCover) ||
                    (!s.CqbImmediate && !s.AmbushFightBack &&
                     ((s.PrevStep0 == EmergentActionId.AdvanceObjective && act0 == EmergentActionId.HoldAndFight) ||
                      (s.PrevStep0 == EmergentActionId.HoldAndFight && act0 == EmergentActionId.AdvanceObjective)));
                if (tacticalPeerFlip)
                    swCost += 0.06f;
            }
            float score = s.WSurv * deltaSurvive + s.WWin * winDelta + s.WAid * aidDelta + extraBonus - swCost;

            if (score > s.BestScore)
            {
                if (s.BestStep0 != EmergentActionId.None && s.BestStep0 != act0)
                {
                    s.RunnerScore = s.BestScore;
                    s.RunnerAct = s.BestStep0;
                }
                s.BestScore = score;
                s.BestStep0 = act0;
                s.BestStep1 = act1;
                s.BestChainHarm = chainHarm;
                s.BestReason = reason;
            }
            else if (score > s.RunnerScore && act0 != s.BestStep0)
            {
                s.RunnerScore = score;
                s.RunnerAct = act0;
            }
        }

        private static void ScoreSurvivalActions(
            in EmergentInput inp,
            in EmergentWeights w,
            ref DeliberativeEvalState s)
        {
            float curHarm = s.CurHarm;
            bool safeInCover = s.SafeInCover;
            bool cqbImmediate = s.CqbImmediate;
            bool ambushFightBack = s.AmbushFightBack;
            bool openFieldMidFireHold = s.OpenFieldMidFireHold;
            float sqAff = s.SqAff;
            float tactAgg = inp.TacticalAggressionMult > 0.5f ? inp.TacticalAggressionMult : 1.0f;

            // 0. CloseBreach (hold melee/point-blank commitment seamlessly after entry reflex)
            if (inp.PointBlankThreat && inp.CanHarmTarget > 0.10f)
            {
                float ussrCqbBonus = (inp.NationSpecial == 7 && inp.ObjectiveDist <= 35f) ? 0.08f : 0f;
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.CloseBreach,
                    EmergentActionId.None,
                    0f,
                    (0.55f + inp.ObjectiveUrgency * 0.15f) * inp.CanHarmTarget * w.BiasBayonet * tactAgg,
                    0f,
                    0f,
                    1.20f + ussrCqbBonus,
                    "cqb_melee_breach");
            }

            // 1. SeekCover / RepositionWallSide / CQB Exposed Reload Cover-Pullback
            if (inp.ExposedSideOfWall && !inp.IsOnBridge && !cqbImmediate)
            {
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.RepositionWallSide,
                    EmergentActionId.None,
                    curHarm * 0.28f,
                    0.04f,
                    0f,
                    curHarm * 0.30f,
                    curHarm >= 0.22f ? 0.14f : 0.0f,
                    "shelter_wall_side");
            }
            else if (s.CqbExposedReload && !safeInCover)
            {
                if (inp.CoverAvailable)
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.SeekCover,
                        EmergentActionId.None,
                        curHarm * 0.24f,
                        0.08f,
                        0f,
                        curHarm * 0.24f,
                        0.62f,
                        "cqb_reload_cover");
                }
                else
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.FallbackRegroup,
                        EmergentActionId.None,
                        curHarm * 0.42f,
                        0.08f,
                        0f,
                        curHarm * 0.42f,
                        0.56f,
                        "cqb_reload_pullback");
                }
            }
            else if (!cqbImmediate && !ambushFightBack && !safeInCover)
            {
                float disc = inp.CoverDisciplineMult > 0.01f ? inp.CoverDisciplineMult : 1.0f;
                float harmMin = disc > 1.05f ? 0.18f : (disc < 0.90f ? 0.42f : 0.28f);
                if (inp.CoverAvailable && inp.NearestCoverDist <= 14.0f && inp.Suppression >= 24.0f)
                    harmMin = Mathf.Min(harmMin, 0.20f);
                if (curHarm >= harmMin)
                {
                    float coverHarmDrop = curHarm * (inp.CoverAvailable ? 0.26f : 0.48f);
                    float midUrgencyMin = disc > 1.05f ? 0.20f : (disc < 0.90f ? 0.44f : 0.32f);
                    float discUrgency = disc > 1.05f ? 0.16f : (disc < 0.90f ? -0.10f : 0.0f);
                    float midOpenPenalty = openFieldMidFireHold ? -0.22f : 0f;
                    bool nearbyStreetCoverUnderFire = !openFieldMidFireHold &&
                                                      !inp.HasVisibleEnemy &&
                                                      inp.CoverAvailable &&
                                                      inp.NearestCoverDist <= 14.0f &&
                                                      inp.UnderFireDist > 16.0f &&
                                                      inp.UnderFireDist < 250.0f &&
                                                      !inp.SmokeActive &&
                                                      !inp.AllyPinningThreat;
                    float nearCoverBonus = nearbyStreetCoverUnderFire ? 0.14f : 0f;
                    float urgency = (inp.SmoothedHarmNow >= 0.62f
                        ? 0.28f
                        : ((curHarm >= 0.48f && !inp.SmokeActive && !inp.AllyPinningThreat)
                            ? 0.18f
                            : (curHarm >= midUrgencyMin ? 0.10f : -0.05f))) + discUrgency + midOpenPenalty + nearCoverBonus;
                    if (inp.ActiveAtArmorEngagement && !inp.FireLineBlocked && inp.Suppression < 48f)
                        urgency *= 0.35f;
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.SeekCover,
                        EmergentActionId.None,
                        coverHarmDrop,
                        0.02f,
                        0f,
                        coverHarmDrop,
                        urgency,
                        "seek_cover");
                }
            }

            // 2. SelfBandage (+ 2-3 ply SeekCover / Smoke prerequisite chain + open-field urgency)
            if (inp.IsBleeding && inp.HasBandage && (safeInCover || inp.CoverAvailable || inp.BleedDurationSec >= 5.0f || !s.PrereqBandageBlocked))
            {
                float bleedThreat = safeInCover ? curHarm * 0.25f : curHarm;
                float bleedUrgency = Mathf.Clamp01(inp.BleedDurationSec / 8.0f);
                bool safeOpenForBandage = !safeInCover &&
                                          !cqbImmediate &&
                                          inp.RawHarmNow < 0.20f &&
                                          inp.SmoothedHarmNow < 0.24f &&
                                          IsSafeForDuration(bleedThreat, 5.0f, w.RiskThreshold);
                bool canBandageNow = !inp.PointBlankThreat && (safeInCover ? !cqbImmediate : safeOpenForBandage);
                if (canBandageNow)
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.SelfBandage,
                        EmergentActionId.None,
                        Mathf.Max(0f, bleedThreat - 0.12f),
                        0.22f + bleedUrgency * 0.10f,
                        0f,
                        bleedThreat,
                        (safeInCover ? 0.72f : 0.62f) + bleedUrgency * 0.36f,
                        "bandage_safe");
                }
                else if (!safeInCover && !cqbImmediate)
                {
                    float afterCoverHarm = curHarm * (inp.CoverAvailable ? 0.22f : 0.42f);
                    if (inp.CoverAvailable && IsSafeForDuration(afterCoverHarm, 5.0f, w.RiskThreshold + 0.14f))
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.SeekCover,
                            EmergentActionId.SelfBandage,
                            afterCoverHarm,
                            0.20f + bleedUrgency * 0.12f,
                            0f,
                            afterCoverHarm,
                            0.56f + bleedUrgency * 0.36f,
                            "prereq_cover_bandage");
                    }
                    else if (inp.HasSmokeGrenade && !inp.SmokeActive &&
                             IsSafeForDuration(afterCoverHarm * 0.45f, 5.0f, w.RiskThreshold + 0.12f))
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.PopSmoke,
                            EmergentActionId.SelfBandage,
                            afterCoverHarm * 0.45f,
                            0.16f + bleedUrgency * 0.10f,
                            0.05f,
                            afterCoverHarm * 0.45f,
                            0.44f + bleedUrgency * 0.30f,
                            "prereq_smoke_bandage");
                    }
                    else if (!inp.CoverAvailable && !inp.HasSmokeGrenade && !inp.PointBlankThreat &&
                             inp.BleedDurationSec >= 6.5f && inp.RawHarmNow < 0.45f && inp.SmoothedHarmNow < 0.45f)
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.SelfBandage,
                            EmergentActionId.None,
                            curHarm * 0.55f,
                            0.22f + bleedUrgency * 0.10f,
                            0f,
                            curHarm * 0.75f,
                            0.55f + bleedUrgency * 0.30f,
                            "bandage_desperate_open");
                    }
                    else if (inp.CoverAvailable)
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.SeekCover,
                            EmergentActionId.SelfBandage,
                            afterCoverHarm,
                            0.16f + bleedUrgency * 0.10f,
                            0f,
                            afterCoverHarm,
                            0.48f + bleedUrgency * 0.25f,
                            "prereq_cover_bandage");
                    }
                    else
                    {
                        s.UnsafePrereqRejected = true;
                        s.RejectedPrereqAction = EmergentActionId.SelfBandage;
                    }
                }
            }
            else if (inp.IsBleeding && !inp.HasBandage && inp.NearbyAmmoSource && !s.PrereqResupplyBlocked && !inp.PointBlankThreat)
            {
                float bleedScavHarm = safeInCover ? curHarm * 0.45f : curHarm;
                if (inp.RawHarmNow < 0.32f && IsSafeForDuration(bleedScavHarm, 1.5f, w.RiskThreshold))
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.ResupplyAmmo,
                        EmergentActionId.SelfBandage,
                        bleedScavHarm * 0.65f,
                        0.38f,
                        0f,
                        bleedScavHarm,
                        0.34f * w.BiasScavenge,
                        "prereq_bandage_scavenge");
                }
                else
                {
                    s.UnsafePrereqRejected = true;
                    s.RejectedPrereqAction = EmergentActionId.ResupplyAmmo;
                }
            }

            // 6. PopSmoke (Break high lane Harm / Enable Advance & Aid)
            bool isDefenderHolding = inp.IsHomeGroundDefender &&
                                     (inp.InsideObjectiveZone || !inp.HasObjectiveTask || (!inp.ObjectiveTickingAgainstUs && inp.ObjectiveDist <= 32f));
            bool assaultSmoke = !inp.IsHomeGroundDefender && inp.HasObjectiveTask && !inp.InsideObjectiveZone && curHarm >= 0.24f;
            bool exposedHighHarmSmoke = !isDefenderHolding && !safeInCover && curHarm >= 0.36f;
            bool doorwaySmoke = !isDefenderHolding && inp.DoorwayFreshCasualtyAhead;
            bool pushDirectiveSmoke = !isDefenderHolding && inp.SquadDirective == Tier2SquadDirective.SquadSmokePush;
            if (!cqbImmediate && inp.HasSmokeGrenade && !inp.SmokeActive &&
                (exposedHighHarmSmoke || assaultSmoke || inp.UncounterableArmorClose || pushDirectiveSmoke || inp.InjuredAllyInOpen || doorwaySmoke))
            {
                float smokeHarm = curHarm * 0.32f;
                float smokeAid = inp.InjuredAllyInOpen ? (inp.InjuredAllySameSquad ? 0.26f * sqAff : 0.26f) : 0.14f;
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.PopSmoke,
                    EmergentActionId.None,
                    smokeHarm,
                    assaultSmoke ? 0.34f : 0.14f,
                    smokeAid,
                    smokeHarm,
                    (assaultSmoke ? 0.22f : 0.10f) * w.BiasSmoke,
                    "pop_smoke");
            }

            bool defenderOnObjOrTicking = inp.IsHomeGroundDefender &&
                                          (inp.InsideObjectiveZone || inp.AnchoredOverlookingBeach || inp.AnchoredInFortifiedPosition || inp.ObjectiveTickingAgainstUs);
            bool defenderHoldingObjective = defenderOnObjOrTicking ||
                                            (inp.IsHomeGroundDefender && safeInCover && inp.ObjectiveDist <= 30.0f);
            bool allowArmorEvade = inp.UncounterableArmorClose && !inp.IsAtCapable &&
                                   (curHarm >= 0.15f || !safeInCover) &&
                                   !(defenderHoldingObjective && safeInCover);
            bool allowOverwhelmedOrLocalFb = !defenderOnObjOrTicking &&
                                             (inp.Overwhelmed || (inp.SquadDirective == Tier2SquadDirective.LocalFallback && curHarm >= 0.35f));

            // 13. FallbackRegroup (Impossible Harm / Uncounterable Armor)
            if (!inp.SuppressTacticalRetreats &&
                (allowOverwhelmedOrLocalFb ||
                 (inp.OutnumberedWithoutSupport && !inp.InsideObjectiveZone && curHarm >= 0.22f) ||
                 allowArmorEvade))
            {
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.FallbackRegroup,
                    EmergentActionId.None,
                    curHarm * 0.22f,
                    0.0f,
                    0f,
                    curHarm * 0.22f,
                    (inp.UncounterableArmorClose && !inp.IsAtCapable) ? 0.30f : 0.12f,
                    inp.UncounterableArmorClose ? "evade_armor" : "tactical_fallback");
            }
        }

        private static void ScoreSupportAndSquadActions(
            in EmergentInput inp,
            in EmergentWeights w,
            ref DeliberativeEvalState s)
        {
            float curHarm = s.CurHarm;
            bool safeInCover = s.SafeInCover;
            bool cqbImmediate = s.CqbImmediate;
            float sqAff = s.SqAff;

            // 4. PushAmmoDrop (Ammo Bearer Push)
            if (inp.IsAmmoCarrier && inp.AllyNeedsAmmoDropNearby && !inp.PointBlankThreat &&
                IsSafeForDuration(curHarm, 1.5f, w.RiskThreshold))
            {
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.PushAmmoDrop,
                    EmergentActionId.None,
                    curHarm * 0.85f,
                    0.22f,
                    0.32f,
                    curHarm,
                    0.12f,
                    "ammo_carrier_drop");
            }

            // 9. MedicHeal & DragCasualty (+ 3-ply Smoke -> Drag -> MedicHeal chain)
            if (inp.IsMedic && inp.HasInjuredAlly && !s.PrereqMedicBlocked)
            {
                float medExposure = inp.InjuredAllyInOpen ? Mathf.Max(curHarm, inp.InjuredAllyHarm) : curHarm * 0.55f;
                float medSqMult = inp.InjuredAllySameSquad ? sqAff : 1.0f;
                DefensiveMedicTier medTier = EvaluateDefensiveMedicTier(
                    inp.InjuredAllyInOpen,
                    inp.SmokeActive,
                    inp.HasVisibleEnemy && inp.VisibleEnemyDist <= 24.0f,
                    curHarm,
                    inp.InjuredAllyHarm,
                    inp.Suppression,
                    inp.HasDownedAllyToDrag && !inp.IsBleeding && !inp.PointBlankThreat && !cqbImmediate,
                    alreadyCarryingBody: false);

                if (medTier == DefensiveMedicTier.DirectReviveInPlace &&
                    IsSafeForDuration(medExposure, 5.0f, w.RiskThreshold))
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.MedicHeal,
                        EmergentActionId.None,
                        medExposure * 0.85f,
                        0.24f,
                        0.42f * medSqMult,
                        medExposure,
                        0.18f,
                        "medic_heal");
                }
                else if (inp.InjuredAllyInOpen)
                {
                    float smokeExposure = medExposure * 0.38f;
                    if (inp.HasSmokeGrenade && !inp.SmokeActive &&
                        IsSafeForDuration(smokeExposure, 5.0f, w.RiskThreshold))
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.PopSmoke,
                            EmergentActionId.MedicHeal,
                            smokeExposure,
                            0.22f,
                            0.40f * medSqMult,
                            smokeExposure,
                            0.16f,
                            "prereq_smoke_medic");
                    }
                    else if (medTier == DefensiveMedicTier.DragToCoverThenRevive &&
                             IsSafeForDuration(Mathf.Max(curHarm, smokeExposure), 4.0f, w.RiskThreshold + 0.08f))
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.DragCasualty,
                            EmergentActionId.MedicHeal,
                            smokeExposure,
                            0.22f,
                            0.38f * medSqMult,
                            smokeExposure,
                            0.14f,
                            "prereq_drag_medic");
                    }
                    else
                    {
                        s.UnsafePrereqRejected = true;
                        s.RejectedPrereqAction = EmergentActionId.MedicHeal;
                    }
                }
                else if (medTier == DefensiveMedicTier.HoldCoverAbort)
                {
                    s.UnsafePrereqRejected = true;
                    s.RejectedPrereqAction = EmergentActionId.MedicHeal;
                }
            }
            else if (inp.HasDownedAllyToDrag &&
                     !inp.IsLeader &&
                     !inp.IsRadioman &&
                     !inp.IsBleeding &&
                     !inp.PointBlankThreat &&
                     !cqbImmediate &&
                     !(inp.HasVisibleEnemy && inp.VisibleEnemyDist <= (safeInCover ? 14.0f : 24.0f)))
            {
                float dragHarm = curHarm * (inp.SmokeActive ? 0.38f : 0.68f);
                if (IsSafeForDuration(dragHarm, 4.0f, w.RiskThreshold))
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.DragCasualty,
                        EmergentActionId.None,
                        dragHarm * 0.70f,
                        0.18f,
                        inp.DownedAllySameSquad ? 0.36f * sqAff : 0.36f,
                        dragHarm,
                        0.08f,
                        "drag_casualty");
                }
            }

            // 10. LiberatePrisoner (Exclusive claim + Safe window)
            if (inp.HasSurrenderedPrisoner && !inp.IsLeader && !inp.IsRadioman && !inp.PointBlankThreat && !cqbImmediate &&
                IsSafeForDuration(curHarm, 1.5f, w.RiskThreshold))
            {
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.LiberatePrisoner,
                    EmergentActionId.None,
                    curHarm * 0.85f,
                    0.28f,
                    inp.PrisonerSameSquad ? 0.24f * sqAff : 0.24f,
                    curHarm,
                    0.12f,
                    "liberate_comrade");
            }

            // 11. MaintainRadioLink
            if (inp.IsRadioman && inp.RadioLinkDrifting &&
                !(inp.HasVisibleEnemy && !inp.AmmoEmpty && inp.CanHarmTarget > 0.20f && inp.VisibleEnemyDist <= 16.0f))
            {
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.MaintainRadioLink,
                    EmergentActionId.None,
                    curHarm * 0.78f,
                    0.22f,
                    0.28f,
                    curHarm * 0.78f,
                    0.24f,
                    "preserve_radio_link");
            }
        }

        private static void ScoreAttackAndFlankActions(
            in EmergentInput inp,
            in EmergentWeights w,
            ref DeliberativeEvalState s)
        {
            float curHarm = s.CurHarm;
            bool safeInCover = s.SafeInCover;
            bool cqbImmediate = s.CqbImmediate;
            bool ambushFightBack = s.AmbushFightBack;
            bool openFieldMidFireHold = s.OpenFieldMidFireHold;
            float sqAff = s.SqAff;
            float tactAgg = inp.TacticalAggressionMult > 0.5f ? inp.TacticalAggressionMult : 1.0f;
            float defHold = inp.DefenderHoldMult > 0.5f ? inp.DefenderHoldMult : 1.0f;

            // 3. HoldAndFight (Lethality strictly gated on CanHarmTarget > 0) + Reload/Resupply prereq
            if (inp.NeedsPrimaryWeaponUpgrade &&
                inp.NearbyAmmoSource &&
                !s.PrereqResupplyBlocked &&
                !cqbImmediate &&
                !(inp.IsHomeGroundDefender && safeInCover && !inp.AmmoEmpty) &&
                inp.RawHarmNow < 0.32f &&
                !(inp.HasVisibleEnemy && inp.VisibleEnemyDist <= 16.0f))
            {
                float upgHarm = safeInCover ? curHarm * 0.50f : curHarm;
                if (IsSafeForDuration(upgHarm, 1.5f, w.RiskThreshold))
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.ResupplyAmmo,
                        EmergentActionId.None,
                        curHarm * 0.65f,
                        0.62f,
                        0f,
                        upgHarm,
                        0.24f * w.BiasScavenge,
                        "scavenge_primary_weapon");
                }
            }

            bool defenderHoldingGround = inp.IsHomeGroundDefender &&
                                         (inp.AnchoredOverlookingBeach || inp.AnchoredInFortifiedPosition || inp.InsideObjectiveZone || !inp.HasObjectiveTask || (!inp.ObjectiveTickingAgainstUs && inp.ObjectiveDist <= 26.0f));
            bool cautiousHazardHold = inp.IsCautiousCoverDiscipline && inp.HasStreetHazardOrRecentGunfire;
            bool attackerQuietCoverHoldBypass =
                !inp.IsHomeGroundDefender &&
                !defenderHoldingGround &&
                !cautiousHazardHold &&
                !inp.InsideObjectiveZone &&
                !inp.IsVantageOrOverwatchSpot &&
                !inp.IsMachineGunnerOrBipod &&
                !inp.PostKillOrContactHold &&
                !inp.HasVisibleEnemy &&
                curHarm < 0.20f &&
                !inp.OverextendedAheadOfSquad &&
                !inp.OutnumberedWithoutSupport;
            bool effectiveCoverSettledHold = inp.CoverSettledHold && !attackerQuietCoverHoldBypass;
            if (inp.NeedsAtWeaponScavenge &&
                inp.NearbyAmmoSource &&
                !s.PrereqResupplyBlocked &&
                !cqbImmediate &&
                !(inp.IsHomeGroundDefender && safeInCover && !inp.UncounterableArmorClose) &&
                !(inp.HasVisibleEnemy && inp.CanHarmTarget > 0.05f && inp.VisibleEnemyDist <= 16.0f))
            {
                float atRealHarm = CombatAndSupportPolicy.ComputeScavengeExposureHarm(inp.Suppression, inp.RawHarmNow, inp.UncounterableArmorClose);
                float atScavHarm = safeInCover ? atRealHarm * 0.40f : atRealHarm;
                if (atRealHarm < 0.32f && IsSafeForDuration(atScavHarm, 1.5f, w.RiskThreshold))
                {
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.ResupplyAmmo,
                        EmergentActionId.HoldAndFight,
                        inp.UncounterableArmorClose ? curHarm * 0.35f : curHarm * 0.55f,
                        inp.UncounterableArmorClose ? 0.78f : 0.46f,
                        0f,
                        atScavHarm,
                        (inp.UncounterableArmorClose ? 0.34f : 0.20f) * w.BiasScavenge,
                        "scavenge_at_weapon");
                }
                else if (inp.UncounterableArmorClose)
                {
                    s.UnsafePrereqRejected = true;
                    s.RejectedPrereqAction = EmergentActionId.ResupplyAmmo;
                }
            }

            if (inp.HasVisibleEnemy && inp.CanHarmTarget > 0.05f)
            {
                if (inp.AmmoEmpty)
                {
                    float resupHarm = safeInCover ? curHarm * 0.40f : curHarm * 0.65f;
                    if (inp.NearbyAmmoSource && !s.PrereqResupplyBlocked && inp.RawHarmNow < 0.32f && IsSafeForDuration(resupHarm, 1.5f, w.RiskThreshold))
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.ResupplyAmmo,
                            EmergentActionId.HoldAndFight,
                            curHarm * 0.50f,
                            0.48f,
                            0f,
                            resupHarm,
                            0.18f * w.BiasScavenge,
                            "prereq_ammo_fight");
                    }
                    else if (inp.NearbyAmmoSource)
                    {
                        s.UnsafePrereqRejected = true;
                        s.RejectedPrereqAction = EmergentActionId.ResupplyAmmo;
                    }
                }
                else
                {
                    float defReduction = inp.CanHarmTarget * 0.42f;
                    float afterFightHarm = safeInCover
                        ? Mathf.Max(0f, curHarm - defReduction * 0.85f)
                        : Mathf.Max(curHarm * 0.85f, curHarm - defReduction * 0.25f);
                    if (cqbImmediate)
                        afterFightHarm = Mathf.Max(0f, afterFightHarm - 0.22f);
                    bool activeAtShot = inp.ActiveAtArmorEngagement && !inp.FireLineBlocked;
                    if (activeAtShot)
                        afterFightHarm = Mathf.Max(0f, afterFightHarm - 0.25f);
                    bool isStandoffSpecialist = w.BiasStandoff >= 1.25f;
                    float offWin = (0.34f + inp.ObjectiveUrgency * 0.24f) * inp.CanHarmTarget * w.BiasStandoff;
                    if (defenderHoldingGround || (inp.IsHomeGroundDefender && safeInCover))
                        offWin *= defHold;
                    if (!safeInCover && !cqbImmediate && inp.HasObjectiveTask && !inp.InsideObjectiveZone && !activeAtShot)
                    {
                        if (inp.SmokeActive || inp.AllyPinningThreat || inp.EnemyRelief >= 0.15f)
                            offWin *= 0.72f;
                        else if (!isStandoffSpecialist && inp.VisibleEnemyDist > 30f)
                            offWin *= 0.82f;
                    }
                    float standoffBonus = (isStandoffSpecialist && inp.CanHarmTarget >= 0.45f && inp.VisibleEnemyDist >= 35f && !inp.ObjectiveTickingAgainstUs) ? 0.12f : 0f;
                    float atArmorBonus = activeAtShot ? 0.36f : 0f;
                    float cqbBonus = cqbImmediate
                        ? Mathf.Lerp(0.46f, 0.18f, Mathf.Clamp01((inp.VisibleEnemyDist - 2.0f) / 10.0f))
                        : 0f;
                    float aidFight = inp.HasAidOverwatchNeed ? (inp.AidOverwatchSameSquad ? 0.16f * sqAff : 0.16f) : 0f;
                    float cohesionFight = (safeInCover && inp.SquadCohesionBonus > 0f)
                        ? (0.03f * inp.SquadCohesionBonus * (1.15f - w.Individualism) * (inp.NationSpecial == 3 ? 2.0f : 1.0f))
                        : 0f;
                    float franceCoverGrit = (inp.NationSpecial == 6 && safeInCover && inp.IsHomeGroundDefender) ? 0.08f : 0f;
                    float usBarrageHold = (inp.NationSpecial == 2 && inp.FriendlyPrepBarrageActive && inp.ObjectiveDist <= 85f && !inp.InsideObjectiveZone) ? 0.14f : 0f;
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.HoldAndFight,
                        EmergentActionId.None,
                        afterFightHarm,
                        offWin,
                        aidFight,
                        afterFightHarm,
                        (safeInCover ? 0.12f : 0.02f) + standoffBonus + atArmorBonus + cqbBonus + cohesionFight + franceCoverGrit + usBarrageHold,
                        cqbImmediate ? "cqb_snap_engage" : (activeAtShot ? "at_armor_engage" : "direct_engage"));
                }
            }
            else
            {
                if (!inp.HasVisibleEnemy && ambushFightBack)
                {
                    float ambushAfterHarm = Mathf.Max(0f, curHarm * 0.45f);
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.HoldAndFight,
                        EmergentActionId.None,
                        ambushAfterHarm,
                        0.42f * w.BiasStandoff,
                        0f,
                        ambushAfterHarm,
                        0.55f,
                        "close_ambush_fight_back");
                }
                else if (!inp.HasVisibleEnemy && openFieldMidFireHold)
                {
                    float openAfterHarm = Mathf.Max(0f, curHarm * 0.62f);
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.HoldAndFight,
                        EmergentActionId.None,
                        openAfterHarm,
                        0.28f * w.BiasStandoff,
                        0f,
                        openAfterHarm,
                        0.18f,
                        "under_fire_orient_engage");
                }

                bool defenderCoverOverwatchWhileTicking = inp.IsHomeGroundDefender && safeInCover &&
                                                          (inp.InsideObjectiveZone || inp.AnchoredOverlookingBeach || inp.AnchoredInFortifiedPosition || effectiveCoverSettledHold || inp.IsVantageOrOverwatchSpot);
                if (!inp.HasVisibleEnemy && safeInCover && !inp.AmmoEmpty &&
                    (!inp.ObjectiveTickingAgainstUs || defenderCoverOverwatchWhileTicking) &&
                    (inp.InsideObjectiveZone ||
                     effectiveCoverSettledHold ||
                     inp.PostKillOrContactHold ||
                     inp.IsVantageOrOverwatchSpot ||
                     inp.AnchoredOverlookingBeach ||
                     inp.AnchoredInFortifiedPosition ||
                     inp.OverextendedAheadOfSquad ||
                     inp.OutnumberedWithoutSupport ||
                     (inp.HasLastKnownThreat && inp.LastKnownThreatDist <= 65.0f)))
                {
                    float overwatchWin = (inp.InsideObjectiveZone ? 0.42f : (inp.IsVantageOrOverwatchSpot ? 0.38f : 0.24f)) * w.BiasStandoff * (inp.IsMachineGunnerOrBipod ? 1.25f : 1.0f);
                    float overwatchBonus = (inp.HasLastKnownThreat ? 0.14f : 0.06f) + 0.10f * Mathf.Clamp01(1.10f - w.Individualism);
                    if (defenderHoldingGround && (inp.InsideObjectiveZone || inp.CoverSettledHold || inp.IsVantageOrOverwatchSpot || inp.AnchoredOverlookingBeach || inp.AnchoredInFortifiedPosition))
                    {
                        overwatchWin *= 1.18f * defHold;
                        overwatchBonus += 0.08f;
                    }
                    else if (inp.IsHomeGroundDefender && safeInCover && defHold > 1.001f)
                    {
                        overwatchWin *= defHold;
                    }
                    if (inp.PostKillOrContactHold)
                        overwatchBonus += 0.34f;
                    else if (effectiveCoverSettledHold)
                        overwatchBonus += (inp.IsVantageOrOverwatchSpot || inp.IsMachineGunnerOrBipod) ? 0.28f : 0.22f;
                    if (inp.OverextendedAheadOfSquad)
                        overwatchBonus += 0.22f;
                    if (inp.OutnumberedWithoutSupport)
                        overwatchBonus += 0.24f;
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.HoldAndFight,
                        EmergentActionId.None,
                        curHarm * 0.65f,
                        overwatchWin,
                        0f,
                        curHarm * 0.65f,
                        overwatchBonus,
                        "hold_angle_overwatch");
                }

                if ((inp.AmmoEmpty || (!inp.HasVisibleEnemy && !(inp.IsHomeGroundDefender && safeInCover) && inp.RawHarmNow < 0.075f && curHarm < 0.20f && !inp.ObjectiveTickingAgainstUs)) && inp.NearbyAmmoSource && !s.PrereqResupplyBlocked)
                {
                    float resupHarm2 = safeInCover ? curHarm * 0.45f : curHarm;
                    if (IsSafeForDuration(resupHarm2, 1.5f, w.RiskThreshold))
                    {
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.ResupplyAmmo,
                            EmergentActionId.None,
                            curHarm * 0.70f,
                            inp.AmmoEmpty ? 0.54f : 0.46f,
                            0f,
                            resupHarm2,
                            (inp.AmmoEmpty ? 0.20f : 0.18f) * w.BiasScavenge,
                            inp.AmmoEmpty ? "resupply_ammo" : "scavenge_gear");
                    }
                    else if (inp.AmmoEmpty)
                    {
                        s.UnsafePrereqRejected = true;
                        s.RejectedPrereqAction = EmergentActionId.ResupplyAmmo;
                    }
                }
            }

            // 5. SuppressPin (MG & Base of Fire + Overwatch CanAid)
            float suppressRange = inp.HasVisibleEnemy ? inp.VisibleEnemyDist : inp.LastKnownThreatDist;
            float maxSuppressDist = inp.IsMachineGunnerOrBipod ? 185f : 115f;
            if ((inp.IsMachineGunnerOrBipod || inp.SquadDirective == Tier2SquadDirective.AnvilPin || inp.HasAidOverwatchNeed) &&
                !inp.AmmoEmpty && !inp.ExposedSideOfWall &&
                (inp.HasLastKnownThreat || inp.HasVisibleEnemy) &&
                inp.CanHarmTarget > 0.05f &&
                suppressRange > 0f && suppressRange <= maxSuppressDist)
            {
                float supAid = inp.HasAidOverwatchNeed ? (inp.AidOverwatchSameSquad ? 0.34f * sqAff : 0.34f) : 0.22f;
                float supHarmAfter = Mathf.Max(0f, curHarm - (safeInCover ? 0.28f : 0.10f));
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.SuppressPin,
                    EmergentActionId.None,
                    supHarmAfter,
                    0.18f * w.BiasSuppress * tactAgg,
                    supAid,
                    supHarmAfter,
                    inp.IsMachineGunnerOrBipod ? 0.14f : 0.04f,
                    "suppress_pin");
            }

            // 7. FragFlush (Entrenched, doorway killzones, OR clustered enemies blocking advance)
            float fragRangeDist = inp.HasVisibleEnemy ? inp.VisibleEnemyDist : inp.LastKnownThreatDist;
            bool roomOrCluster = inp.ClusteredEnemiesAtThreat >= 2 || inp.DoorwayFreshCasualtyAhead;
            float minFragDist = safeInCover ? 6.5f : 8.5f;
            if (inp.HasFragGrenade &&
                (inp.TargetBehindCover || roomOrCluster) &&
                fragRangeDist >= minFragDist &&
                fragRangeDist <= 31.0f &&
                IsSafeForDuration(curHarm * 0.78f, 1.5f, w.RiskThreshold))
            {
                float clusterWin = inp.ClusteredEnemiesAtThreat >= 2
                    ? (0.26f + 0.08f * Mathf.Min(2, inp.ClusteredEnemiesAtThreat - 2))
                    : (inp.DoorwayFreshCasualtyAhead ? 0.24f : 0f);
                float clusterBonus = roomOrCluster ? 0.18f : 0.08f;
                float fragAgg = 1.0f + (tactAgg - 1.0f) * 0.45f;
                ConsiderCandidate(
                    ref s,
                    EmergentActionId.FragFlush,
                    EmergentActionId.None,
                    Mathf.Max(0f, curHarm - 0.30f),
                    (0.38f + clusterWin) * w.BiasFrag * fragAgg,
                    0.10f,
                    curHarm * 0.78f,
                    clusterBonus,
                    inp.ClusteredEnemiesAtThreat >= 2 ? "frag_cluster" : (inp.DoorwayFreshCasualtyAhead ? "frag_doorway_clear" : "frag_flush"));
            }

            // 8. FlankManeuver (Low Harm approach when enemy pinned/smoked, HammerFlank ordered, or situational High Individualism)
            bool blockFlankConsolidate =
                (inp.OutnumberedWithoutSupport ||
                 inp.OverextendedAheadOfSquad ||
                 (safeInCover && inp.PostKillOrContactHold)) &&
                inp.SectorDesperationBias < 0.30f;
            bool situationalIndFlank = w.Individualism >= 0.55f &&
                                       (inp.EnemyRelief >= 0.15f ||
                                        (inp.HasVisibleEnemy && inp.VisibleEnemyDist <= 42.0f) ||
                                        (inp.HasLastKnownThreat && inp.LastKnownThreatDist <= 38.0f && inp.SquadCohesionBonus <= 0.35f));
            if (!blockFlankConsolidate &&
                !s.CqbExposedReload &&
                !inp.AnchoredOverlookingBeach &&
                !inp.AnchoredInFortifiedPosition &&
                !(inp.IsHomeGroundDefender && safeInCover) &&
                !cqbImmediate && !inp.IsLeader && !inp.IsRadioman && !inp.IsMachineGunnerOrBipod && !inp.IsOnBridge && !inp.InsideObjectiveZone && inp.FlankCoverAvailable &&
                (!inp.UncounterableArmorClose || inp.IsAtCapable) &&
                !(safeInCover && inp.HasVisibleEnemy && inp.CanHarmTarget >= 0.70f) &&
                (inp.AllyPinningThreat || inp.SmokeActive || inp.SquadDirective == Tier2SquadDirective.HammerFlank || situationalIndFlank))
            {
                bool hammerOrdered = inp.SquadDirective == Tier2SquadDirective.HammerFlank;
                bool suppressFlankRelief = safeInCover && (inp.PostKillOrContactHold || defenderHoldingGround || inp.IsMachineGunnerOrBipod || inp.IsVantageOrOverwatchSpot);
                float effFlankRelief = suppressFlankRelief ? 0f : inp.EnemyRelief;
                float flankHarm = safeInCover
                    ? Mathf.Max(curHarm * 0.72f, 0.16f)
                    : curHarm * ((inp.AllyPinningThreat || inp.SmokeActive) ? 0.46f : 0.66f);
                if (flankHarm <= w.RiskThreshold + 0.12f)
                {
                    float flankAgg = (defenderHoldingGround || (inp.IsHomeGroundDefender && safeInCover)) ? 1.0f : tactAgg;
                    float flankWin = hammerOrdered
                        ? (0.40f + inp.ObjectiveUrgency * 0.14f + effFlankRelief * 0.20f) * w.BiasFlank * flankAgg
                        : (0.34f + effFlankRelief * 0.20f) * w.BiasFlank * flankAgg;
                    float gerBlitzFlank = (inp.NationSpecial == 1 && inp.FriendlyArmorNearby) ? 0.08f : 0f;
                    ConsiderCandidate(
                        ref s,
                        EmergentActionId.FlankManeuver,
                        EmergentActionId.None,
                        flankHarm,
                        flankWin,
                        0.08f,
                        flankHarm,
                        (hammerOrdered ? 0.20f : 0.08f) + gerBlitzFlank,
                        "flank_maneuver");
                }
            }

            // 12. AdvanceObjective (Bounded by Safe/Harm, or Sweep Contesters when objective is ticking against us)
            float effObjUrgency = inp.ObjectiveTickingAgainstUs ? Mathf.Max(inp.ObjectiveUrgency, 0.85f) : inp.ObjectiveUrgency;
            bool inCapSweepAllowed = inp.InsideObjectiveZone &&
                                     inp.ObjectiveTickingAgainstUs &&
                                     !inp.HasVisibleEnemy &&
                                     !cqbImmediate &&
                                     (!inp.IsHomeGroundDefender || inp.DefenderCapSweepAuthorized);
            bool blockDefenderCoverBreakAdvance = inp.IsHomeGroundDefender &&
                                                  safeInCover &&
                                                  !inp.InsideObjectiveZone &&
                                                  !inp.DefenderCapSweepAuthorized &&
                                                  (defenderHoldingGround || effectiveCoverSettledHold || inp.IsVantageOrOverwatchSpot || inp.IsMachineGunnerOrBipod);
            if (inp.HasObjectiveTask &&
                !s.CqbExposedReload &&
                !inp.AnchoredOverlookingBeach &&
                !inp.AnchoredInFortifiedPosition &&
                !blockDefenderCoverBreakAdvance &&
                (inCapSweepAllowed || (!inp.InsideObjectiveZone && inp.SquadDirective != Tier2SquadDirective.BalkNeedSupport)))
            {
                float coverFactor = (inp.SmokeActive || inp.AllyPinningThreat) ? 0.45f : 0.92f;
                if (inp.InsideObjectiveZone && inp.ObjectiveTickingAgainstUs)
                {
                    if (!inp.UncounterableArmorClose && inp.SmoothedHarmNow < 0.68f)
                    {
                        bool smokeEffectiveForSweep = inp.SmokeActive && inp.SmoothedHarmNow < 0.45f;
                        float sweepCoverFactor = (smokeEffectiveForSweep || inp.AllyPinningThreat) ? 0.45f : 0.92f;
                        float sweepHarm = Mathf.Clamp01(curHarm * sweepCoverFactor - inp.EnemyRelief * 0.20f);
                        if (sweepHarm <= w.RiskThreshold + 0.22f || smokeEffectiveForSweep || inp.AllyPinningThreat || inp.SectorDesperationBias >= 0.15f)
                        {
                            ConsiderCandidate(
                                ref s,
                                EmergentActionId.AdvanceObjective,
                                EmergentActionId.None,
                                sweepHarm,
                                0.56f + effObjUrgency * 0.36f,
                                0.10f,
                                sweepHarm,
                                0.14f,
                                "sweep_cap_contesters");
                        }
                    }
                }
                else if ((!inp.UncounterableArmorClose || inp.IsAtCapable || inp.SectorDesperationBias >= 0.35f) &&
                         !(inp.OutnumberedWithoutSupport && !inp.ObjectiveTickingAgainstUs && !inp.SmokeActive && !inp.AllyPinningThreat && inp.SectorDesperationBias < 0.30f))
                {
                    bool blockReliefSurge = safeInCover &&
                                            (inp.PostKillOrContactHold ||
                                             defenderHoldingGround ||
                                             inp.IsMachineGunnerOrBipod ||
                                             inp.IsVantageOrOverwatchSpot);
                    float effRelief = blockReliefSurge ? 0f : inp.EnemyRelief;
                    float visPen = cqbImmediate
                        ? 0.36f
                        : ((inp.HasVisibleEnemy && !inp.SmokeActive && !inp.AllyPinningThreat)
                            ? Mathf.Lerp(0.28f, 0.08f, Mathf.Clamp01((inp.VisibleEnemyDist - 12.0f) / 38.0f))
                            : 0f);
                    float openAdvHarmPen = (!safeInCover && curHarm >= 0.52f && !inp.SmokeActive && !inp.AllyPinningThreat && inp.SectorDesperationBias < 0.20f)
                        ? 0.10f
                        : 0f;
                    float postKillHarmPen = (safeInCover && inp.PostKillOrContactHold && !inp.ObjectiveTickingAgainstUs && inp.SectorDesperationBias < 0.25f)
                        ? 0.12f
                        : 0f;
                    float overextHarmPen = (inp.OverextendedAheadOfSquad && !inp.ObjectiveTickingAgainstUs && inp.SectorDesperationBias < 0.25f)
                        ? 0.16f
                        : 0f;
                    float advHarm = Mathf.Clamp01(curHarm * coverFactor + visPen + openAdvHarmPen + postKillHarmPen + overextHarmPen - effRelief * 0.25f);
                    bool underHeavyDirectFire = inp.SmoothedHarmNow >= (safeInCover ? 0.68f : 0.62f);
                    if ((!underHeavyDirectFire && (advHarm <= w.RiskThreshold + 0.14f || inp.SmokeActive || inp.AllyPinningThreat)) ||
                        inp.SectorDesperationBias >= (underHeavyDirectFire ? 0.30f : 0.20f))
                    {
                        float timeFactor = 1.0f / (1.0f + inp.ObjectiveDist * 0.006f);
                        float winGain = (0.42f + effObjUrgency * 0.50f) * timeFactor + effRelief * 0.25f + (inp.ObjectiveTickingAgainstUs ? 0.14f : 0f);
                        if (safeInCover && inp.PostKillOrContactHold && !inp.ObjectiveTickingAgainstUs && inp.SectorDesperationBias < 0.25f)
                            winGain *= 0.52f;
                        else if (safeInCover && effectiveCoverSettledHold && !inp.ObjectiveTickingAgainstUs && !inp.SmokeActive && !inp.AllyPinningThreat && inp.SectorDesperationBias < 0.20f)
                            winGain *= (inp.IsVantageOrOverwatchSpot || inp.IsMachineGunnerOrBipod || defenderHoldingGround) ? 0.50f : 0.64f;
                        if (inp.OverextendedAheadOfSquad && !inp.ObjectiveTickingAgainstUs && inp.SectorDesperationBias < 0.25f)
                            winGain *= 0.42f;
                        if (inp.SquadDirective == Tier2SquadDirective.HammerFlank &&
                            inp.AllyPinningThreat &&
                            inp.FlankCoverAvailable &&
                            !inp.IsLeader && !inp.IsRadioman && !inp.IsMachineGunnerOrBipod && !inp.IsOnBridge)
                        {
                            winGain *= 0.90f;
                        }
                        float advCohesion = inp.SquadCohesionBonus > 0f
                            ? (0.03f * inp.SquadCohesionBonus * (1.15f - w.Individualism) * (inp.NationSpecial == 3 ? 2.0f : 1.0f))
                            : 0f;
                        float nationAdvMod = (inp.NationSpecial == 1 && inp.FriendlyArmorNearby ? 0.08f : 0f)
                                           + (inp.NationSpecial == 2 && inp.FriendlyPrepBarrageActive && inp.ObjectiveDist <= 85f && !inp.InsideObjectiveZone ? -0.12f : 0f)
                                           + (inp.NationSpecial == 7 && inp.ObjectiveDist <= 35f ? 0.08f : 0f);
                        ConsiderCandidate(
                            ref s,
                            EmergentActionId.AdvanceObjective,
                            EmergentActionId.None,
                            advHarm,
                            winGain,
                            0f,
                            advHarm,
                            ((effRelief > 0.20f || inp.SmokeActive || inp.AllyPinningThreat || inp.ObjectiveTickingAgainstUs) ? 0.14f : 0.06f) + advCohesion + nationAdvMod,
                            effRelief > 0.20f ? "surge_enemy_relief" : "advance_objective");
                    }
                }
            }
        }

        private static void ComputeTier2HarmAndTolerance(
            in Tier2SquadInput inp,
            in VeteranAndTacticsPatches.FactionCommandProfile prof,
            out float harmTotal,
            out float tolerance)
        {
            float squadHarm = Mathf.Clamp01(Mathf.Max(inp.AvgSquadHarm, inp.ProjectedLaneHarm * 0.85f) + inp.DecayedRecentDeaths * 0.14f - inp.EnemyRelief * 0.28f);
            float armorBlocker = (inp.ThreatIsArmor && !inp.SquadHasAT) ? 0.45f : 0f;
            harmTotal = Mathf.Clamp01(squadHarm + armorBlocker);

            float pivotTol = Mathf.Clamp(prof.AttritionPivotThreshold / 7.5f, 0.75f, 1.45f);
            tolerance = Mathf.Clamp(0.56f * pivotTol + inp.SectorDesperationBias * 0.38f + (inp.IsGyokusaiOrFinalStand ? 0.35f : 0f), 0.35f, 0.96f);
        }

        private static float GetTier2DirectiveHoldSeconds(Tier2SquadDirective dir)
        {
            switch (dir)
            {
                case Tier2SquadDirective.HammerFlank:
                case Tier2SquadDirective.AnvilPin:
                case Tier2SquadDirective.DecisiveBreach:
                case Tier2SquadDirective.SquadSmokePush:
                    return 12.0f;
                case Tier2SquadDirective.BalkNeedSupport:
                case Tier2SquadDirective.LocalFallback:
                    return 8.0f;
                default:
                    return 6.0f;
            }
        }

        internal static Tier2SquadDecision ApplyTier2DirectiveHysteresis(
            Tier2SquadDirective prevDirective,
            float prevCommitUntil,
            bool hadRecentThreat,
            in Tier2SquadDecision candidate,
            in Tier2SquadInput inp,
            in VeteranAndTacticsPatches.FactionCommandProfile prof,
            float now,
            out float nextCommitUntil)
        {
            if (prevCommitUntil <= 0f)
            {
                nextCommitUntil = now + GetTier2DirectiveHoldSeconds(candidate.Directive);
                return candidate;
            }

            if (prevDirective == candidate.Directive)
            {
                nextCommitUntil = Mathf.Max(prevCommitUntil, now + 4.0f);
                return candidate;
            }

            bool prevIsSurvival = prevDirective == Tier2SquadDirective.BalkNeedSupport ||
                                  prevDirective == Tier2SquadDirective.LocalFallback;
            bool candIsSurvival = candidate.Directive == Tier2SquadDirective.BalkNeedSupport ||
                                  candidate.Directive == Tier2SquadDirective.LocalFallback ||
                                  (candidate.Directive == Tier2SquadDirective.SquadSmokePush && candidate.BalkReason != Tier2BalkReason.None);
            bool prevIsOffensiveManeuver = prevDirective == Tier2SquadDirective.HammerFlank ||
                                           prevDirective == Tier2SquadDirective.AnvilPin ||
                                           prevDirective == Tier2SquadDirective.DecisiveBreach ||
                                           prevDirective == Tier2SquadDirective.SquadSmokePush;

            // Immediate survival preemption when entering danger
            if (!prevIsSurvival && candIsSurvival)
            {
                nextCommitUntil = now + GetTier2DirectiveHoldSeconds(candidate.Directive);
                return candidate;
            }

            // Survival -> survival transitions (allow urgent collapse to escalate immediately to LocalFallback)
            if (prevIsSurvival && candIsSurvival)
            {
                if (prevDirective == Tier2SquadDirective.BalkNeedSupport &&
                    candidate.Directive == Tier2SquadDirective.LocalFallback &&
                    (inp.AliveMembers <= 2 || inp.DecayedRecentDeaths >= 2.8f))
                {
                    nextCommitUntil = now + GetTier2DirectiveHoldSeconds(candidate.Directive);
                    return candidate;
                }
                if (now < prevCommitUntil)
                {
                    nextCommitUntil = prevCommitUntil;
                    return new Tier2SquadDecision
                    {
                        Directive = prevDirective,
                        BalkReason = candidate.BalkReason,
                        SurviveUtility = candidate.SurviveUtility,
                        WinUtility = candidate.WinUtility,
                        RequestSmoke = candidate.RequestSmoke,
                        RequestArmorOrArty = prevDirective == Tier2SquadDirective.BalkNeedSupport || candidate.RequestArmorOrArty,
                        Reason = "sl_hold_survival_hysteresis"
                    };
                }
                nextCommitUntil = now + GetTier2DirectiveHoldSeconds(candidate.Directive);
                return candidate;
            }

            // Schmitt-trigger exit from BalkNeedSupport / LocalFallback
            if (prevIsSurvival && !candIsSurvival)
            {
                ComputeTier2HarmAndTolerance(in inp, in prof, out float harmTotal, out float tolerance);
                bool allowExitNow = (inp.IsVehicleCrew && inp.VehicleCanFight && inp.AliveMembers > 0) ||
                                    (now < prevCommitUntil
                                        ? (!hadRecentThreat && !inp.SquadOutOfAmmo)
                                        : (!inp.HasActiveThreat || harmTotal < tolerance - 0.10f));

                if (!allowExitNow)
                {
                    nextCommitUntil = now < prevCommitUntil ? prevCommitUntil : (now + 4.0f);
                    return new Tier2SquadDecision
                    {
                        Directive = prevDirective,
                        BalkReason = (inp.ThreatIsArmor && !inp.SquadHasAT)
                            ? Tier2BalkReason.BlockedByArmor
                            : (inp.SquadOutOfAmmo ? Tier2BalkReason.OutOfAmmo : Tier2BalkReason.PinnedByMG),
                        SurviveUtility = harmTotal,
                        WinUtility = candidate.WinUtility,
                        RequestArmorOrArty = prevDirective == Tier2SquadDirective.BalkNeedSupport,
                        Reason = "sl_hold_balk_hysteresis"
                    };
                }

                nextCommitUntil = now + GetTier2DirectiveHoldSeconds(candidate.Directive);
                return candidate;
            }

            // Offensive breakout preemption
            if ((prevDirective == Tier2SquadDirective.AnvilPin || prevDirective == Tier2SquadDirective.AdvanceBound) &&
                candidate.Directive == Tier2SquadDirective.DecisiveBreach &&
                (inp.IsGyokusaiOrFinalStand || inp.EnemyRelief >= 0.30f))
            {
                nextCommitUntil = now + 12.0f;
                return candidate;
            }

            // Offensive maneuver stickiness while threat remains recent
            if (prevIsOffensiveManeuver && now < prevCommitUntil && hadRecentThreat)
            {
                nextCommitUntil = prevCommitUntil;
                return new Tier2SquadDecision
                {
                    Directive = prevDirective,
                    SurviveUtility = candidate.SurviveUtility,
                    WinUtility = candidate.WinUtility,
                    Reason = "sl_hold_maneuver_hysteresis"
                };
            }

            // AdvanceBound stickiness against non-crisis HammerFlank / AnvilPin / DecisiveBreach flips
            if (prevDirective == Tier2SquadDirective.AdvanceBound && now < prevCommitUntil)
            {
                nextCommitUntil = prevCommitUntil;
                return new Tier2SquadDecision
                {
                    Directive = Tier2SquadDirective.AdvanceBound,
                    SurviveUtility = candidate.SurviveUtility,
                    WinUtility = candidate.WinUtility,
                    Reason = "sl_hold_advance_hysteresis"
                };
            }

            nextCommitUntil = now + GetTier2DirectiveHoldSeconds(candidate.Directive);
            return candidate;
        }

        internal static Tier2SquadDecision EvaluateTier2Squad(
            in Tier2SquadInput inp,
            in VeteranAndTacticsPatches.FactionCommandProfile prof)
        {
            // Tier 2: Balanced (Win while keeping the squad alive; Approve vs Balk Pushback)
            ComputeTier2HarmAndTolerance(in inp, in prof, out float harmTotal, out float tolerance);
            float armorBlocker = (inp.ThreatIsArmor && !inp.SquadHasAT) ? 0.45f : 0f;

            if (inp.IsVehicleCrew)
            {
                bool bail = VehicleAndTurretPolicy.ShouldVehicleCrewTier2Bail(
                    inp.AliveMembers,
                    inp.VehicleCanFight,
                    harmTotal,
                    tolerance,
                    inp.ThreatIsArmor);
                return new Tier2SquadDecision
                {
                    Directive = bail ? Tier2SquadDirective.LocalFallback : Tier2SquadDirective.AdvanceBound,
                    BalkReason = bail ? Tier2BalkReason.BlockedByArmor : Tier2BalkReason.None,
                    SurviveUtility = 1.0f - harmTotal,
                    WinUtility = inp.ObjectiveUrgency,
                    Reason = bail ? "veh_crew_intercom_bail" : "veh_crew_engage"
                };
            }

            if (inp.SquadOutOfAmmo && inp.HasActiveThreat && inp.ThreatDist <= 65f)
            {
                return new Tier2SquadDecision
                {
                    Directive = Tier2SquadDirective.BalkNeedSupport,
                    BalkReason = Tier2BalkReason.OutOfAmmo,
                    SurviveUtility = harmTotal,
                    WinUtility = 0.05f,
                    RequestSmoke = inp.SquadHasSmoke && !inp.IsDefendingObjective,
                    Reason = "sl_balk_ammo"
                };
            }

            if (armorBlocker > 0.1f &&
                !inp.IsGyokusaiOrFinalStand &&
                (inp.ThreatDist <= 62f || (inp.ThreatDist <= 90f && harmTotal >= 0.35f)))
            {
                bool holdObjDefense = inp.IsDefendingObjective && (inp.ObjectiveDist <= 32f || inp.ObjectiveTickingAgainstUs);
                bool severeCloseArmor = !inp.SuppressTacticalRetreats && !holdObjDefense && inp.ThreatDist <= 48f && harmTotal > tolerance && inp.ObjectiveDist > 26f;
                return new Tier2SquadDecision
                {
                    Directive = severeCloseArmor ? Tier2SquadDirective.LocalFallback : Tier2SquadDirective.BalkNeedSupport,
                    BalkReason = Tier2BalkReason.BlockedByArmor,
                    SurviveUtility = harmTotal,
                    WinUtility = 0.10f,
                    RequestSmoke = inp.SquadHasSmoke && (!inp.IsDefendingObjective || inp.ThreatDist <= 42f) && (harmTotal >= 0.30f || inp.ThreatDist <= 45f),
                    RequestArmorOrArty = true,
                    Reason = "sl_balk_armor"
                };
            }

            if (harmTotal > tolerance && !inp.IsGyokusaiOrFinalStand &&
                inp.EnemyRelief < 0.20f &&
                (inp.DecayedRecentDeaths >= 1.25f || inp.AvgSquadHarm >= 0.62f || inp.AliveMembers <= 2))
            {
                Tier2BalkReason bReason = inp.DecayedRecentDeaths >= 2.0f ? Tier2BalkReason.HeavyCasualties : Tier2BalkReason.PinnedByMG;
                if (inp.SquadHasSmoke && inp.HasActiveThreat && !inp.IsDefendingObjective)
                {
                    return new Tier2SquadDecision
                    {
                        Directive = Tier2SquadDirective.SquadSmokePush,
                        BalkReason = bReason,
                        SurviveUtility = harmTotal * 0.6f,
                        WinUtility = inp.ObjectiveUrgency * 0.7f,
                        RequestSmoke = true,
                        RequestArmorOrArty = true,
                        Reason = "sl_smoke_counter_balk"
                    };
                }
                bool holdObjDefense = inp.IsDefendingObjective && (inp.ObjectiveDist <= 32f || inp.ObjectiveTickingAgainstUs);
                return new Tier2SquadDecision
                {
                    Directive = (!inp.SuppressTacticalRetreats && !holdObjDefense && (inp.AliveMembers <= 2 || inp.DecayedRecentDeaths >= 2.8f)) ? Tier2SquadDirective.LocalFallback : Tier2SquadDirective.BalkNeedSupport,
                    BalkReason = bReason,
                    SurviveUtility = harmTotal,
                    WinUtility = 0.15f,
                    RequestArmorOrArty = true,
                    Reason = bReason == Tier2BalkReason.HeavyCasualties ? "sl_balk_casualties" : "sl_balk_mg_pin"
                };
            }

            if (inp.HasActiveThreat && inp.FlankCoverAvailable && (inp.AllySquadPinning || inp.HasIntactRadio || prof.AllowDisconnectedLocalFlank) && !inp.LeaderIsSpearhead)
            {
                return new Tier2SquadDecision
                {
                    Directive = Tier2SquadDirective.HammerFlank,
                    SurviveUtility = 1.0f - harmTotal * 0.55f,
                    WinUtility = 0.55f + inp.ObjectiveUrgency * 0.3f,
                    Reason = "sl_hammer_flank"
                };
            }

            if (inp.HasActiveThreat && inp.ThreatDist > 45f && !inp.AllySquadPinning && !inp.LeaderIsSpearhead)
            {
                return new Tier2SquadDecision
                {
                    Directive = Tier2SquadDirective.AnvilPin,
                    SurviveUtility = 1.0f - harmTotal * 0.50f,
                    WinUtility = 0.48f,
                    Reason = "sl_anvil_pin"
                };
            }

            if (inp.HasActiveThreat && (inp.EnemyRelief >= 0.25f || inp.IsGyokusaiOrFinalStand || (inp.ObjectiveDist <= 35f && harmTotal <= 0.30f)))
            {
                return new Tier2SquadDecision
                {
                    Directive = Tier2SquadDirective.DecisiveBreach,
                    SurviveUtility = 1.0f - harmTotal,
                    WinUtility = 0.75f + inp.ObjectiveUrgency * 0.25f,
                    Reason = inp.EnemyRelief >= 0.25f ? "sl_breach_relief" : "sl_breach_final"
                };
            }

            return new Tier2SquadDecision
            {
                Directive = Tier2SquadDirective.AdvanceBound,
                SurviveUtility = 1.0f - harmTotal,
                WinUtility = 0.45f + inp.ObjectiveUrgency * 0.35f,
                Reason = "sl_advance_bound"
            };
        }

        private static float GetTier3LeverHoldSeconds(Tier3NetLever lev)
        {
            switch (lev)
            {
                case Tier3NetLever.MassAssault:
                case Tier3NetLever.AnvilAssign:
                case Tier3NetLever.ShiftAxisFlank:
                case Tier3NetLever.HoldAndFormUp:
                case Tier3NetLever.ArmorInfantryPair:
                    return 30.0f;
                case Tier3NetLever.SmokeBarrage:
                case Tier3NetLever.ArtilleryHE:
                case Tier3NetLever.TankDispatch:
                case Tier3NetLever.AtCounterRoute:
                case Tier3NetLever.CasVector:
                    return 24.0f;
                case Tier3NetLever.FireBrigade:
                case Tier3NetLever.SectorDesperationBias:
                case Tier3NetLever.AuthorizeWithdraw:
                    return 18.0f;
                default:
                    return 0f;
            }
        }

        private static void ScoreTier3Levers(
            in Tier3NetInput inp,
            in VeteranAndTacticsPatches.FactionCommandProfile prof,
            Tier3NetLever trackPrevLever,
            out Tier3NetLever bestPrimary,
            out float bestScore,
            out Tier3NetLever bestSecondary,
            out string bestReason,
            out float prevLeverScore,
            out string prevLeverReason,
            out float sectorDesp,
            out float netHarm,
            out float netWinUrgency)
        {
            // Tier 3: Win first, bounded by Force Preservation (Survive) — Never sits idle!
            float attritionScale = prof.AttritionPivotThreshold > 1f ? (7.5f / prof.AttritionPivotThreshold) : 1.0f;
            netHarm = Mathf.Clamp01(
                inp.LaneHarmHeat * 0.65f * attritionScale +
                Mathf.Clamp01(inp.MiaSilentTimeouts * 0.28f) +
                Mathf.Clamp01(inp.BalkingSquads * 0.18f) -
                inp.EnemyRelief * 0.30f);
            netWinUrgency = Mathf.Clamp01(0.45f + (1.0f - inp.TicketRatio01) * 0.35f + inp.CriticalObjectiveThreat01 * 0.45f);

            Tier3NetLever locBestPrimary = Tier3NetLever.MassAssault;
            Tier3NetLever locBestSecondary = Tier3NetLever.None;
            float locBestScore = -999f;
            float secondScore = -999f;
            string locReason = "t3_mass_assault";
            float locPrevScore = -1f;
            string locPrevReason = null;

            void ConsiderLever(Tier3NetLever lev, float score, string r)
            {
                if (lev == trackPrevLever && score > locPrevScore)
                {
                    locPrevScore = score;
                    locPrevReason = r;
                }

                if (score > locBestScore)
                {
                    secondScore = locBestScore;
                    locBestSecondary = locBestPrimary;
                    locBestScore = score;
                    locBestPrimary = lev;
                    locReason = r;
                }
                else if (score > secondScore && lev != locBestPrimary)
                {
                    secondScore = score;
                    locBestSecondary = lev;
                }
            }

            if (inp.HasCollapsingFriendlyCap && inp.CriticalObjectiveThreat01 >= 0.50f)
                ConsiderLever(Tier3NetLever.FireBrigade, 0.85f + netWinUrgency * 0.55f, "t3_fire_brigade");

            if (inp.InfantryBlockedByArmor)
            {
                if (inp.TanksAvailable)
                    ConsiderLever(Tier3NetLever.TankDispatch, 0.88f + netHarm * 0.45f, "t3_tank_dispatch");
                if (inp.AtAssetsAvailable)
                    ConsiderLever(Tier3NetLever.AtCounterRoute, 0.80f + netHarm * 0.40f, "t3_at_counter");
                if (inp.CasAvailable)
                    ConsiderLever(Tier3NetLever.CasVector, 0.78f + netHarm * 0.35f, "t3_cas_armor");
            }

            if (inp.TankNeedsInfantryScreen && inp.ActiveSquads >= 2)
                ConsiderLever(Tier3NetLever.ArmorInfantryPair, 0.76f + netHarm * 0.30f, "t3_armor_inf_pair");

            bool supportActive = netHarm >= 0.38f || inp.BalkingSquads > 0 || inp.MiaSilentTimeouts > 0;
            if (inp.ArtilleryAvailable && (supportActive || (trackPrevLever == Tier3NetLever.ArtilleryHE && netHarm >= 0.28f)))
            {
                float heScore = 0.73f + netHarm * 0.50f
                              + (prof.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.UsFireSupportPrep ? 0.06f : 0f);
                ConsiderLever(Tier3NetLever.ArtilleryHE, heScore, "t3_arty_he");
            }
            if (inp.SmokeAvailable && ((supportActive && (netHarm >= 0.44f || inp.BalkingSquads > 0)) || (trackPrevLever == Tier3NetLever.SmokeBarrage && netHarm >= 0.32f)))
            {
                float smokeLeverScore = 0.66f + netHarm * 0.46f + (prof.SmokeCostMult <= 0.78f ? 0.08f : 0f);
                ConsiderLever(Tier3NetLever.SmokeBarrage, smokeLeverScore, "t3_smoke_barrage");
            }
            if (inp.AlternativeFlankOpen && (supportActive || (trackPrevLever == Tier3NetLever.ShiftAxisFlank && netHarm >= 0.28f)))
            {
                ConsiderLever(Tier3NetLever.ShiftAxisFlank, 0.70f + netHarm * 0.48f + (inp.MiaSilentTimeouts > 0 ? 0.22f : 0f), inp.MiaSilentTimeouts > 0 ? "t3_shift_axis_mia" : "t3_shift_axis");
            }

            if (inp.ActiveSquads >= 2 && inp.HasShreddedEncircledSquad && netHarm >= 0.65f)
                ConsiderLever(Tier3NetLever.AuthorizeWithdraw, 0.66f + netHarm * 0.35f, "t3_authorize_withdraw");

            if (inp.FreshSpawnNeedsStaging && netHarm >= 0.40f && inp.EnemyRelief < 0.20f)
                ConsiderLever(Tier3NetLever.HoldAndFormUp, 0.62f + netHarm * 0.30f, "t3_hold_stage");

            if (inp.ActiveSquads >= 2)
                ConsiderLever(Tier3NetLever.AnvilAssign, 0.56f + netWinUrgency * 0.22f, "t3_anvil_assign");

            ConsiderLever(Tier3NetLever.MassAssault, 0.52f + netWinUrgency * 0.42f + inp.EnemyRelief * 0.35f - netHarm * 0.25f, inp.EnemyRelief >= 0.20f ? "t3_exploit_relief" : "t3_mass_assault");

            bool assetsExhausted = !inp.SmokeAvailable && !inp.ArtilleryAvailable && !inp.TanksAvailable && !inp.CasAvailable;
            sectorDesp = 0f;
            if ((inp.TicketRatio01 <= 0.30f || inp.CriticalObjectiveThreat01 >= 0.65f) && (assetsExhausted || inp.BalkingSquads > 0))
            {
                sectorDesp = Mathf.Clamp((1.0f - inp.TicketRatio01) * 0.35f + inp.CriticalObjectiveThreat01 * 0.25f, 0.15f, 0.52f);
                ConsiderLever(Tier3NetLever.SectorDesperationBias, 0.82f + sectorDesp, "t3_desperation_bias");
            }

            bestPrimary = locBestPrimary;
            bestScore = locBestScore;
            bestSecondary = locBestSecondary;
            bestReason = locReason;
            prevLeverScore = locPrevScore;
            prevLeverReason = locPrevReason;
        }

        internal static Tier3NetDecision EvaluateTier3Net(
            in Tier3NetInput inp,
            in VeteranAndTacticsPatches.FactionCommandProfile prof)
        {
            ScoreTier3Levers(
                in inp,
                in prof,
                Tier3NetLever.None,
                out Tier3NetLever bestPrimary,
                out _,
                out Tier3NetLever bestSecondary,
                out string reason,
                out _,
                out _,
                out float sectorDesp,
                out float netHarm,
                out float netWinUrgency);

            return new Tier3NetDecision
            {
                PrimaryLever = bestPrimary,
                SecondaryLever = bestSecondary,
                SectorDesperationBias = sectorDesp,
                NetHarm = netHarm,
                NetWin = netWinUrgency,
                Reason = reason
            };
        }

        internal static Tier3NetDecision EvaluateTier3NetWithHysteresis(
            in Tier3NetInput inp,
            in VeteranAndTacticsPatches.FactionCommandProfile prof,
            Tier3NetLever prevLever,
            float prevCommitUntil,
            float now,
            out float nextCommitUntil)
        {
            ScoreTier3Levers(
                in inp,
                in prof,
                prevLever,
                out Tier3NetLever bestPrimary,
                out float bestScore,
                out Tier3NetLever bestSecondary,
                out string reason,
                out float prevLeverScore,
                out string prevLeverReason,
                out float sectorDesp,
                out float netHarm,
                out float netWinUrgency);

            bool crisisPreempt =
                (bestPrimary == Tier3NetLever.FireBrigade && inp.HasCollapsingFriendlyCap && inp.CriticalObjectiveThreat01 >= 0.60f) ||
                bestPrimary == Tier3NetLever.SectorDesperationBias ||
                (bestPrimary == Tier3NetLever.AuthorizeWithdraw && inp.HasShreddedEncircledSquad) ||
                ((bestPrimary == Tier3NetLever.TankDispatch || bestPrimary == Tier3NetLever.AtCounterRoute) &&
                 inp.InfantryBlockedByArmor &&
                 prevLever != Tier3NetLever.TankDispatch &&
                 prevLever != Tier3NetLever.AtCounterRoute);

            Tier3NetLever chosenPrimary = bestPrimary;
            Tier3NetLever chosenSecondary = bestSecondary;
            string chosenReason = reason;

            if (prevLever == Tier3NetLever.None || crisisPreempt)
            {
                nextCommitUntil = now + GetTier3LeverHoldSeconds(bestPrimary);
            }
            else if (bestPrimary == prevLever)
            {
                nextCommitUntil = prevCommitUntil > 0f ? prevCommitUntil : (now + GetTier3LeverHoldSeconds(prevLever));
            }
            else
            {
                bool keepPrev;
                if (now < prevCommitUntil)
                {
                    keepPrev = true;
                    nextCommitUntil = prevCommitUntil;
                }
                else
                {
                    if (prevLeverScore >= 0f && bestScore < prevLeverScore + 0.08f)
                    {
                        keepPrev = true;
                        nextCommitUntil = now + 10.0f;
                    }
                    else
                    {
                        keepPrev = false;
                        nextCommitUntil = now + GetTier3LeverHoldSeconds(bestPrimary);
                    }
                }

                if (keepPrev)
                {
                    chosenPrimary = prevLever;
                    chosenReason = prevLeverReason ?? (now < prevCommitUntil ? "t3_hold_commit" : "t3_hold_sticky");
                    if (chosenSecondary == chosenPrimary)
                        chosenSecondary = bestPrimary;
                }
            }

            if (chosenSecondary == chosenPrimary)
                chosenSecondary = Tier3NetLever.None;

            return new Tier3NetDecision
            {
                PrimaryLever = chosenPrimary,
                SecondaryLever = chosenSecondary,
                SectorDesperationBias = sectorDesp,
                NetHarm = netHarm,
                NetWin = netWinUrgency,
                Reason = chosenReason
            };
        }

        public static string GetActionShortName(EmergentActionId a)
        {
            switch (a)
            {
                case EmergentActionId.HoldAndFight: return "Engage";
                case EmergentActionId.SeekCover: return "SeekCover";
                case EmergentActionId.RepositionWallSide: return "WallSide";
                case EmergentActionId.EvadeGrenade: return "EvadeGren";
                case EmergentActionId.PopSmoke: return "PopSmoke";
                case EmergentActionId.SelfBandage: return "Bandage";
                case EmergentActionId.SuppressPin: return "Suppress";
                case EmergentActionId.FlankManeuver: return "Flank";
                case EmergentActionId.FragFlush: return "FragFlush";
                case EmergentActionId.AdvanceObjective: return "Advance";
                case EmergentActionId.CloseBreach: return "CQB";
                case EmergentActionId.FallbackRegroup: return "Fallback";
                case EmergentActionId.ResupplyAmmo: return "Resupply";
                case EmergentActionId.PushAmmoDrop: return "DropAmmo";
                case EmergentActionId.MedicHeal: return "MedicHeal";
                case EmergentActionId.DragCasualty: return "DragAlly";
                case EmergentActionId.LiberatePrisoner: return "Liberate";
                case EmergentActionId.MaintainRadioLink: return "RadioLink";
                case EmergentActionId.VehicleFaceAndFight: return "ArmorFight";
                case EmergentActionId.VehicleCrewSwap: return "SeatSwap";
                case EmergentActionId.VehicleFieldRepair: return "VehRepair";
                case EmergentActionId.VehicleBailout: return "VehBail";
                default: return "None";
            }
        }

        public static string GetReflexShortName(EmergentReflexKind r)
        {
            switch (r)
            {
                case EmergentReflexKind.LiveGrenade: return "Grenade";
                case EmergentReflexKind.HullCookoffDoom: return "HullDoom";
                case EmergentReflexKind.DoorwayFreshCasualty: return "DoorCas";
                case EmergentReflexKind.SuddenPenetratingFire: return "HeavyFire";
                case EmergentReflexKind.PointBlankAmbush: return "CQB";
                case EmergentReflexKind.LethalBleedExposed: return "BleedCov";
                case EmergentReflexKind.CloseAcousticAlert: return "Acoustic";
                default: return "None";
            }
        }

        public static uint PackInputFlags(in EmergentInput inp, bool unsafePrereqRejected)
        {
            uint f = 0u;
            if (inp.HasVisibleEnemy)           f |= 1u << 0;
            if (inp.InCover)                   f |= 1u << 1;
            if (inp.ExposedSideOfWall)         f |= 1u << 2;
            if (inp.IsBleeding)                f |= 1u << 3;
            if (inp.HasBandage)                f |= 1u << 4;
            if (inp.HasSmokeGrenade)           f |= 1u << 5;
            if (inp.HasFragGrenade)            f |= 1u << 6;
            if (inp.AmmoEmpty)                 f |= 1u << 7;
            if (inp.IsAtCapable)               f |= 1u << 8;
            if (inp.IsMedic)                   f |= 1u << 9;
            if (inp.IsLeader)                  f |= 1u << 10;
            if (inp.HasRadioLink)              f |= 1u << 11;
            if (inp.HasObjectiveTask)          f |= 1u << 12;
            if (inp.InsideObjectiveZone)       f |= 1u << 13;
            if (inp.FlankCoverAvailable)       f |= 1u << 14;
            if (inp.AllyPinningThreat)         f |= 1u << 15;
            if (inp.SmokeActive)               f |= 1u << 16;
            if (inp.HasLastKnownThreat)        f |= 1u << 17;
            if (inp.TargetBehindCover)         f |= 1u << 18;
            if (inp.DoorwayFreshCasualtyAhead) f |= 1u << 19;
            if (inp.UncounterableArmorClose)   f |= 1u << 20;
            if (inp.LiveGrenadeClose)          f |= 1u << 21;
            if (inp.Overwhelmed)               f |= 1u << 22;
            if (inp.HasInjuredAlly)            f |= 1u << 23;
            if (inp.NearbyAmmoSource)          f |= 1u << 24;
            if (unsafePrereqRejected)          f |= 1u << 25;
            if (inp.IsOnBridge)                f |= 1u << 26;
            if (inp.PointBlankThreat)          f |= 1u << 27;
            if (inp.FireLineBlocked)           f |= 1u << 28;
            if (inp.ActiveAtArmorEngagement)   f |= 1u << 29;
            return f;
        }

        public enum AirActionId : byte
        {
            PatrolOrbit = 0,
            AttackGround = 1,
            InterceptAir = 2,
            RefillOrEvade = 3
        }

        public struct AirMissionInput
        {
            public bool IsBomber;
            public bool HasBombs;
            public bool HasPilotGunAmmo;
            public bool HasAntiArmorCannons;
            public bool UnderFireByAir;
            public bool UnderFireByGround;
            public bool HasEnemyAir;
            public bool EnemyAirIsBomber;
            public bool HasGroundTarget;
            public bool GroundTargetIsArmorOrCluster;
            public bool FriendlyGroundUnderThreat;
            public float Damage01;
            public float NearestEnemyAirDist;
            public float BestGroundTargetScore01;
            public float AltitudeAgl;
        }

        public struct AirMissionDecision
        {
            public AirActionId Action;
            public float Score;
            public float RunnerUpScore;
            public AirActionId RunnerUp;
            public float AirThreatHarm;
            public string Reason;
        }

        public static AirMissionDecision EvaluateAirMission(in AirMissionInput inp, in EmergentWeights w)
        {
            float airThreatHarm = 0f;
            if (inp.HasEnemyAir)
                airThreatHarm = Mathf.Clamp01(1.0f - Mathf.Clamp01((inp.NearestEnemyAirDist - 350.0f) / 1200.0f));
            if (inp.UnderFireByAir)
                airThreatHarm = Mathf.Max(airThreatHarm, 0.78f);

            AirActionId bestAct = AirActionId.PatrolOrbit;
            AirActionId runnerAct = AirActionId.PatrolOrbit;
            float bestScore = 0.15f;
            float runnerScore = -999f;
            string bestReason = "air_patrol";

            void ConsiderAir(AirActionId act, float score, string reason)
            {
                if (score > bestScore)
                {
                    runnerScore = bestScore;
                    runnerAct = bestAct;
                    bestScore = score;
                    bestAct = act;
                    bestReason = reason;
                }
                else if (score > runnerScore && act != bestAct)
                {
                    runnerScore = score;
                    runnerAct = act;
                }
            }

            if (!inp.HasBombs && !inp.HasPilotGunAmmo)
            {
                ConsiderAir(AirActionId.RefillOrEvade, 1.60f, "air_ammo_empty");
            }
            else if (inp.Damage01 >= 0.78f && (inp.UnderFireByAir || airThreatHarm >= 0.55f))
            {
                ConsiderAir(AirActionId.RefillOrEvade, 1.15f * w.WSurvive, "air_damage_evade");
            }

            if (inp.HasGroundTarget && (inp.HasBombs || inp.HasPilotGunAmmo))
            {
                float groundWin = (inp.IsBomber && inp.HasBombs ? 0.98f : (inp.HasBombs ? 0.84f : (inp.HasAntiArmorCannons ? 0.56f : 0.40f))) +
                                  inp.BestGroundTargetScore01 * 0.25f +
                                  (inp.GroundTargetIsArmorOrCluster ? 0.14f : 0f) +
                                  (inp.FriendlyGroundUnderThreat ? 0.10f : 0f);
                float groundHarm = (inp.IsBomber ? airThreatHarm * 0.42f : (inp.HasBombs && !inp.UnderFireByAir && inp.NearestEnemyAirDist > 550.0f ? airThreatHarm * 0.28f : airThreatHarm * 0.85f)) +
                                   (inp.UnderFireByGround ? 0.18f : 0f);
                bool clearForBombs = inp.HasBombs && (inp.IsBomber || (!inp.UnderFireByAir && (!inp.HasEnemyAir || inp.NearestEnemyAirDist > 550.0f)));
                float groundScore = w.WWin * groundWin - w.WSurvive * groundHarm * 0.65f + (clearForBombs ? 0.20f : 0f);
                ConsiderAir(AirActionId.AttackGround, groundScore, inp.HasBombs ? "air_bomb_run" : "air_cas_strafe");
            }

            if (inp.HasEnemyAir && inp.HasPilotGunAmmo && !inp.IsBomber)
            {
                bool urgentCloseAir = inp.UnderFireByAir || inp.NearestEnemyAirDist <= 550.0f;
                float airWin = (inp.HasBombs ? (urgentCloseAir ? 0.66f : 0.26f) : 0.78f) +
                               (inp.EnemyAirIsBomber ? 0.26f : (urgentCloseAir || !inp.HasBombs ? 0.16f : 0.08f)) +
                               (inp.FriendlyGroundUnderThreat && inp.EnemyAirIsBomber ? 0.14f : 0f);
                float airSurv = inp.UnderFireByAir
                    ? 0.82f
                    : ((!inp.HasBombs || urgentCloseAir) && airThreatHarm >= 0.20f ? airThreatHarm * 0.80f : airThreatHarm * 0.20f);
                float airScore = w.WWin * airWin + w.WSurvive * airSurv -
                                 (inp.HasBombs && !urgentCloseAir ? 0.28f : 0f);
                string airReason = inp.UnderFireByAir
                    ? "air_defend_jumped"
                    : (inp.EnemyAirIsBomber ? "air_intercept_bomber" : "air_screen_fighter");
                ConsiderAir(AirActionId.InterceptAir, airScore, airReason);
            }

            return new AirMissionDecision
            {
                Action = bestAct,
                Score = bestScore,
                RunnerUp = runnerAct,
                RunnerUpScore = runnerScore < -100f ? 0f : runnerScore,
                AirThreatHarm = airThreatHarm,
                Reason = bestReason
            };
        }
    }
}
