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
    public static partial class VeteranAndTacticsPatches
    {
        public enum SoldierPersonality : byte
        {
            None = 0,
            // 1. Squad Leader / Officer
            Leader_Spearhead = 1,
            Leader_Tactician = 2,
            Leader_OldGuard = 3,
            // 2. Assaulter / Pointman (SMG, Assault Rifle, Shotgun, Flamethrower)
            Assaulter_Shock = 4,
            Assaulter_Breacher = 5,
            Assaulter_Skirmisher = 6,
            // 3. Standard Rifleman
            Rifleman_Regular = 7,
            Rifleman_Cautious = 8,
            Rifleman_Grenadier = 9,
            // 4. Machine Gunner
            Gunner_Anchor = 10,
            Gunner_AssaultMG = 11,
            Gunner_Overwatch = 12,
            // 5. Marksman / Sniper
            Marksman_Deadeye = 13,
            Marksman_Stalker = 14,
            Marksman_Spotter = 15,
            // 6. Anti-Tank / Sapper
            AT_TankHunter = 16,
            AT_Ambusher = 17,
            AT_Demolitionist = 18,
            // 7. Field Medic
            Medic_Heroic = 19,
            Medic_Combat = 20,
            Medic_Triage = 21,
            // 8. Tank & Armored Vehicle Crew
            TankCrew_Brawler = 22,
            TankCrew_Sniper = 23,
            TankCrew_Support = 24,
            // 9. Light Vehicle / Transport / Halftrack / AA Crew
            LightCrew_Outrider = 25,
            LightCrew_Escort = 26,
            LightCrew_FlakWatch = 27,
            // 10. Aircraft Pilot
            Pilot_Ace = 28,
            Pilot_Daredevil = 29,
            Pilot_Disciplined = 30
        }

        internal struct SoldierRecord
        {
            public bool Initialized;
            public float SpawnTime;
            public float BonusSeconds;
            public float StartingTourSeconds;
            public float NextRoleCheckTime;
            public int PromotedTier;
            public Rank BaseRank;
            public string BaseName;
            public SoldierPersonality Personality;
            public byte RoleCategory;
            public bool NameInitialized;
            public bool LeaderPromotionEvaluated;
            public bool RoseToTheOccasion;
        }

        // Telemetry counters for debug / toast feedback
        public static int ActiveVeteransCount;
        public static int FieldPromotionsCount;
        public static int RisenLeadersCount;
        public static int SelfPreservationDrops;
        public static int BipodsDeployed;
        public static int WallsBlocked;
        public static int AutoPeeksTriggered;
        public static int FriendlyFirePrevented;
        public static int AntiStackNudges;
        public static int WallsVaulted;
        public static int ComradesLiberated;
        public static int ShelteredRepairsCount;
        public static int ThreatSectorOrientationsCount;
        public static int UselessTankFirePrevented;
        public static int ExposedCrewTargeted;
        public static int MeleeAttacksTriggered;
        public static int IndoorPronePreventedCount;
        public static int LocalCalloutsSharedCount;
        public static int SuppressiveEventsCount;
        public static int BoundingOverwatchHoldsCount;
        public static int MacroGarrisonsAssignedCount;
        public static int MacroObjectivePivotsCount;
        public static int StaticGunsStaffedCount;
        public static int SmartApcDismountsCount;
        public static int FriendlyRoadkillsPreventedCount;
        public static int BridgeCrossingsAssistedCount;
        public static int LandingFanOutsCount;
        public static int LaneReservationsShiftedCount;
        public static int SmoothOrderPivotsCount;
        public static int MidStrideRefreshesCount;
        public static int GrenadesKickedCount;
        public static int GrenadesEvadedCount;
        public static int ShellShockSurrendersCount;
        public static int SectorLastStandsTriggeredCount;

        private static byte DetermineVehicleRoleCategory(Vehicle veh)
        {
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh != null)
            {
                if (vh.IsPlane)
                    return 10; // Aircraft Pilot / Aircrew
                if (vh.IsTank)
                    return 8;  // Armored Tank / Tracked Vehicle Crew
            }
            return 9;          // Light / Wheeled / Halftrack / AA Crew
        }

        private static byte DetermineRoleCategory(Soldier s)
        {
            if (s == null)
                return 0;

            Squad sq = s.joinedSquad;
            bool isCoreInfSpec = AiCore.IsCoreInfantrySpecialist(s);
            if (!isCoreInfSpec)
            {
                if (s.IsOnVehicle())
                {
                    Vehicle curVeh = s.GetCurrentVehicle();
                    AiCore.VehicleFastHandles cvh = (curVeh != null && curVeh.Pointer != IntPtr.Zero)
                        ? AiCore.GetOrCreateVehicleHandles(curVeh)
                        : null;
                    if (curVeh != null &&
                        curVeh.Pointer != IntPtr.Zero &&
                        cvh != null &&
                        !cvh.IsParachute &&
                        !cvh.IsStaticEmplacement &&
                        !curVeh.IsTransportVehicle() &&
                        (sq == null || AiCore.IsTrueVehicleCrewSquad(sq)))
                    {
                        return DetermineVehicleRoleCategory(curVeh);
                    }
                }
                if (sq != null && AiCore.IsTrueVehicleCrewSquad(sq))
                {
                    if (AiCore.IsConfirmedPlaneCrewSquad(sq))
                        return 10; // Bailed Aircraft Pilot / Aircrew

                    Vehicle opVeh = s.VehicleToOperate();
                    if (opVeh != null && opVeh.Pointer != IntPtr.Zero && !opVeh.IsTransportVehicle())
                    {
                        AiCore.VehicleFastHandles ovh = AiCore.GetOrCreateVehicleHandles(opVeh);
                        if (ovh != null && !ovh.IsParachute && !ovh.IsStaticEmplacement)
                            return DetermineVehicleRoleCategory(opVeh);
                    }

                    return 8;  // Bailed Armored Tank / Vehicle Crew
                }
            }

            if (sq != null && sq.Leader != null && sq.Leader.Pointer == s.Pointer)
                return 1; // Squad Leader / Officer

            if (s.hasSyringe)
                return 7; // Field Medic

            if (s.isAtUnit || s.isSapper)
                return 6; // Anti-Tank / Sapper

            if (s.isMarksMan)
                return 5; // Marksman / Sniper

            if (s.hasMg)
                return 4; // Machine Gunner

            GenericGun gun = s.GetHeldGun();
            if (gun != null)
            {
                float dmgRange = gun.DamageRange();
                if (!s.hasMg && dmgRange > 1f && dmgRange < 185f)
                    return 2; // Assaulter / Pointman (SMG, Assault Rifle, Shotgun, Flamethrower)
            }

            return 3; // Standard Rifleman
        }

        private static SoldierPersonality RollPersonalityForRole(Soldier s, byte roleCategory)
        {
            int h = AiCore.GetDeterministicHash(s.Pointer, s._randomSeed_k__BackingField);
            int roll100 = h % 100;

            switch (roleCategory)
            {
                case 1: // Squad Leader
                    if (roll100 < 35) return SoldierPersonality.Leader_Spearhead;
                    if (roll100 < 75) return SoldierPersonality.Leader_Tactician;
                    return SoldierPersonality.Leader_OldGuard;

                case 2: // Assaulter / Pointman
                    if (roll100 < 40) return SoldierPersonality.Assaulter_Shock;
                    if (roll100 < 75) return SoldierPersonality.Assaulter_Breacher;
                    return SoldierPersonality.Assaulter_Skirmisher;

                case 3: // Standard Rifleman
                    if (s.hasGrenadeLauncher && roll100 < 65)
                        return SoldierPersonality.Rifleman_Grenadier;
                    if (roll100 < 40) return SoldierPersonality.Rifleman_Regular;
                    if (roll100 < 75) return SoldierPersonality.Rifleman_Cautious;
                    return SoldierPersonality.Rifleman_Grenadier;

                case 4: // Machine Gunner
                    if (roll100 < 45) return SoldierPersonality.Gunner_Anchor;
                    if (roll100 < 75) return SoldierPersonality.Gunner_AssaultMG;
                    return SoldierPersonality.Gunner_Overwatch;

                case 5: // Marksman / Sniper
                    if (roll100 < 40) return SoldierPersonality.Marksman_Deadeye;
                    if (roll100 < 75) return SoldierPersonality.Marksman_Stalker;
                    return SoldierPersonality.Marksman_Spotter;

                case 6: // Anti-Tank / Sapper
                    if (roll100 < 40) return SoldierPersonality.AT_TankHunter;
                    if (roll100 < 75) return SoldierPersonality.AT_Ambusher;
                    return SoldierPersonality.AT_Demolitionist;

                case 7: // Field Medic
                    if (roll100 < 35) return SoldierPersonality.Medic_Heroic;
                    if (roll100 < 75) return SoldierPersonality.Medic_Combat;
                    return SoldierPersonality.Medic_Triage;

                case 8: // Tank & Armored Vehicle Crew
                    if (roll100 < 35) return SoldierPersonality.TankCrew_Brawler;
                    if (roll100 < 70) return SoldierPersonality.TankCrew_Sniper;
                    return SoldierPersonality.TankCrew_Support;

                case 9: // Light Vehicle / Halftrack / AA Crew
                    if (roll100 < 35) return SoldierPersonality.LightCrew_Outrider;
                    if (roll100 < 75) return SoldierPersonality.LightCrew_Escort;
                    return SoldierPersonality.LightCrew_FlakWatch;

                case 10: // Aircraft Pilot
                    if (roll100 < 35) return SoldierPersonality.Pilot_Ace;
                    if (roll100 < 70) return SoldierPersonality.Pilot_Daredevil;
                    return SoldierPersonality.Pilot_Disciplined;

                default:
                    return SoldierPersonality.Rifleman_Regular;
            }
        }

        private static float RollStartingTourVet01(Soldier s, byte roleCat, bool isSquadLeader)
        {
            if (!VisionConfig.EnableVeteranSystem.Value ||
                !VisionConfig.EnableStartingTourVeterans.Value ||
                s == null ||
                s.Pointer == IntPtr.Zero)
            {
                return 0f;
            }

            int sub = AiCore.GetDeterministicHash(s.Pointer, s._randomSeed_k__BackingField ^ 0x51A7) % 100;
            float sub01 = sub * 0.01f;

            float squadFloor01 = 0f;
            Squad sq = s.joinedSquad;
            if (sq != null && sq.Pointer != IntPtr.Zero)
            {
                int sqRoll = AiCore.GetDeterministicHash(sq.Pointer, 977) % 1000;
                if (sqRoll < 25) // 2.5% Rare "A-Team" / Spearhead Squad
                    squadFloor01 = isSquadLeader ? (0.82f + sub01 * 0.10f) : (0.52f + sub01 * 0.13f);
                else if (sqRoll < 110) // 8.5% Seasoned Squad
                    squadFloor01 = isSquadLeader ? (0.52f + sub01 * 0.10f) : (0.24f + sub01 * 0.14f);
            }

            int roll1000 = AiCore.GetDeterministicHash(s.Pointer, s._randomSeed_k__BackingField ^ 0x3C6EF372) % 1000;
            float indivVet01 = 0f;
            bool isSpecialistOrNco = isSquadLeader || roleCat == 1 || roleCat == 5 || roleCat == 8 || roleCat == 9 || roleCat == 10;
            if (isSpecialistOrNco)
            {
                if (roll1000 < 25) indivVet01 = 0.81f + sub01 * 0.08f;       // 2.5% Vet III â˜…
                else if (roll1000 < 125) indivVet01 = 0.52f + sub01 * 0.12f; // 10.0% Vet II
                else if (roll1000 < 400) indivVet01 = 0.22f + sub01 * 0.16f; // 27.5% Vet I
            }
            else
            {
                if (roll1000 < 40) indivVet01 = 0.52f + sub01 * 0.10f;       // 4.0% Vet II
                else if (roll1000 < 220) indivVet01 = 0.22f + sub01 * 0.15f; // 18.0% Vet I
            }

            return Mathf.Max(squadFloor01, indivVet01);
        }

        private static SoldierRecord GetOrCreateRecord(Soldier s)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return default;

            float now = AiCore.FastTime;
            ref SoldierRecord rec = ref h.Veterancy.Record;
            if (!rec.Initialized)
            {
                string rawName = s.name_surname ?? "";
                int bracketIdx = rawName.IndexOf(" [", StringComparison.Ordinal);
                if (bracketIdx >= 0)
                    rawName = rawName.Substring(0, bracketIdx);

                byte roleCat = DetermineRoleCategory(s);
                SoldierPersonality rolledPers = RollPersonalityForRole(s, roleCat);
                Squad jSq = s.joinedSquad;
                bool spawnedAsLeader = roleCat == 1 ||
                                       s.IsSquadLeader() ||
                                       (!ReferenceEquals(jSq, null) && jSq.Pointer != IntPtr.Zero && AiCore.IsUnityAlive(jSq.Leader) && jSq.Leader.Pointer == s.Pointer);
                float startVet01 = RollStartingTourVet01(s, roleCat, spawnedAsLeader);
                float fullSeconds = AiCore.Max(60f, VisionConfig.VeteranFullMaturitySeconds.Value);
                float startTourSec = startVet01 * fullSeconds;
                int initialTier = startVet01 >= 0.80f ? 3 : (startVet01 >= 0.50f ? 2 : (startVet01 >= 0.20f ? 1 : 0));
                float jitter = (AiCore.GetDeterministicHash(h.Ptr, 43) & 63) * 0.04f;
                rec = new SoldierRecord
                {
                    Initialized = true,
                    SpawnTime = now,
                    BonusSeconds = 0f,
                    StartingTourSeconds = startTourSec,
                    NextRoleCheckTime = now + 4.0f + jitter,
                    PromotedTier = initialTier,
                    BaseRank = s.rank,
                    BaseName = rawName,
                    RoleCategory = roleCat,
                    Personality = rolledPers,
                    LeaderPromotionEvaluated = spawnedAsLeader || IsLeaderPersonality(rolledPers),
                    RoseToTheOccasion = false
                };
            }
            return rec;
        }

        internal static bool IsLeaderPersonality(SoldierPersonality p)
        {
            return p == SoldierPersonality.Leader_Spearhead ||
                   p == SoldierPersonality.Leader_Tactician ||
                   p == SoldierPersonality.Leader_OldGuard;
        }

        internal static bool HasSoldierRisenToOccasion(Soldier s)
        {
            return !ReferenceEquals(s, null) &&
                   s != null &&
                   s.Pointer != IntPtr.Zero &&
                   AiCore.TryGetSoldierHandles(s.Pointer, out AiCore.SoldierFastHandles h) &&
                   h.Veterancy.Record.Initialized &&
                   h.Veterancy.Record.RoseToTheOccasion;
        }

        private static SoldierPersonality ResolveRiseToOccasionPersonality(Soldier s, SoldierPersonality originalPers)
        {
            switch (originalPers)
            {
                case SoldierPersonality.Assaulter_Shock:
                case SoldierPersonality.Assaulter_Breacher:
                case SoldierPersonality.Assaulter_Skirmisher:
                case SoldierPersonality.Gunner_AssaultMG:
                case SoldierPersonality.AT_TankHunter:
                case SoldierPersonality.AT_Demolitionist:
                case SoldierPersonality.Medic_Heroic:
                case SoldierPersonality.TankCrew_Brawler:
                case SoldierPersonality.LightCrew_Outrider:
                case SoldierPersonality.Pilot_Daredevil:
                    return SoldierPersonality.Leader_Spearhead;

                case SoldierPersonality.Rifleman_Regular:
                case SoldierPersonality.Rifleman_Grenadier:
                case SoldierPersonality.Gunner_Overwatch:
                case SoldierPersonality.Marksman_Spotter:
                case SoldierPersonality.Medic_Combat:
                case SoldierPersonality.TankCrew_Support:
                case SoldierPersonality.LightCrew_Escort:
                case SoldierPersonality.Pilot_Ace:
                    return SoldierPersonality.Leader_Tactician;

                default:
                {
                    int surgeRoll = s != null ? (AiCore.GetDeterministicHash(s.Pointer, 947) % 100) : 50;
                    return surgeRoll < 20 ? SoldierPersonality.Leader_Spearhead : SoldierPersonality.Leader_OldGuard;
                }
            }
        }

        internal static float ComputeLeaderBraveryAura(Soldier leader)
        {
            if (ReferenceEquals(leader, null) ||
                leader == null ||
                leader.Pointer == IntPtr.Zero ||
                !leader.IsAlive ||
                leader.IsInjured ||
                leader.HasSurrended() ||
                !VisionConfig.EnableMod.Value ||
                !VisionConfig.EnableRolePersonalities.Value ||
                !VisionConfig.EnableInfantryPersonalities.Value)
            {
                return 0f;
            }

            float vet01 = GetVeterancy01(leader);
            SoldierPersonality pers = GetPersonality(leader);
            float baseAura;
            switch (pers)
            {
                case SoldierPersonality.Leader_Spearhead:
                    baseAura = 0.09f + 0.07f * vet01;
                    break;
                case SoldierPersonality.Leader_Tactician:
                    baseAura = 0.05f + 0.05f * vet01;
                    break;
                case SoldierPersonality.Leader_OldGuard:
                    baseAura = 0.04f + 0.05f * vet01;
                    break;
                case SoldierPersonality.Assaulter_Shock:
                case SoldierPersonality.Assaulter_Breacher:
                case SoldierPersonality.Assaulter_Skirmisher:
                case SoldierPersonality.Gunner_AssaultMG:
                case SoldierPersonality.AT_TankHunter:
                case SoldierPersonality.AT_Demolitionist:
                case SoldierPersonality.Medic_Heroic:
                case SoldierPersonality.TankCrew_Brawler:
                case SoldierPersonality.LightCrew_Outrider:
                case SoldierPersonality.Pilot_Daredevil:
                    baseAura = 0.04f + 0.04f * vet01;
                    break;
                case SoldierPersonality.Rifleman_Regular:
                case SoldierPersonality.Rifleman_Grenadier:
                case SoldierPersonality.Gunner_Overwatch:
                case SoldierPersonality.Marksman_Spotter:
                case SoldierPersonality.Medic_Combat:
                case SoldierPersonality.TankCrew_Support:
                case SoldierPersonality.LightCrew_Escort:
                case SoldierPersonality.Pilot_Ace:
                    baseAura = 0.01f + 0.03f * vet01;
                    break;
                case SoldierPersonality.None:
                    return 0f;
                default:
                    return -0.03f + 0.04f * vet01;
            }

            if (baseAura > 0f)
            {
                float auraMult = GetFactionCommandProfile(AiCore.GetCachedFaction(leader)).LeaderAuraMult;
                if (auraMult > 0.01f)
                    baseAura = Mathf.Min(0.22f, baseAura * auraMult);
            }
            return baseAura;
        }

        internal static bool TryEvaluateRiseToTheOccasion(Soldier s, Squad sq, ref SquadBlackboard board, float now, bool hasBoard)
        {
            if (ReferenceEquals(s, null) ||
                s == null ||
                s.Pointer == IntPtr.Zero ||
                !s.IsAlive ||
                s.IsInjured ||
                s.HasSurrended() ||
                ReferenceEquals(sq, null) ||
                sq == null ||
                sq.Pointer == IntPtr.Zero ||
                sq.CountMembers < 2)
            {
                return false;
            }

            Soldier sqLdr = sq.Leader;
            if (sqLdr == null || sqLdr.Pointer != s.Pointer)
                return false;

            GetOrCreateRecord(s);
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return false;

            ref SoldierRecord rec = ref h.Veterancy.Record;
            if (!rec.Initialized || rec.LeaderPromotionEvaluated)
                return false;

            rec.LeaderPromotionEvaluated = true;

            if (IsLeaderPersonality(rec.Personality) ||
                !VisionConfig.EnableMod.Value ||
                !VisionConfig.EnableRolePersonalities.Value ||
                !VisionConfig.EnableInfantryPersonalities.Value)
            {
                return false;
            }

            int tier = VisionConfig.EnableVeteranSystem.Value ? GetVeteranTier(s) : 0;
            int chancePct = tier >= 3 ? 60 : (tier == 2 ? 45 : (tier == 1 ? 30 : 20));
            int roll100 = AiCore.GetDeterministicHash(s.Pointer, s._randomSeed_k__BackingField ^ 0x5A3C) % 100;
            if (roll100 >= chancePct)
                return false;

            SoldierPersonality promoted = ResolveRiseToOccasionPersonality(s, rec.Personality);
            rec.RoleCategory = 1;
            rec.Personality = promoted;
            rec.RoseToTheOccasion = true;
            rec.NameInitialized = false;
            h.Emergent.WeightsInitialized = false;
            RisenLeadersCount++;

            RefreshSoldierBracketNameAndRoster(s, ref rec);
            RefreshSquadSoldierLabelIfShown(s);

            if (hasBoard && board.LeaderShockUntil > now)
            {
                board.LeaderShockUntil = now + (board.LeaderShockUntil - now) * 0.50f;
                board.LeaderShockPeak *= 0.60f;
            }

            string archLabel = GetPersonalityTag(promoted);
            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (localPlayer != null && localPlayer.Pointer == s.Pointer)
            {
                string msg = $"Command Succession: You stepped up as a {archLabel} leader.";
                try { PlayerController.HintToPlayer(msg, false); } catch { }
            }
            else if (sq.IsPlayerInSquad())
            {
                string cleanName = string.IsNullOrEmpty(rec.BaseName) ? "Your new Squad Leader" : rec.BaseName;
                AiCore.TryShowLocalPlayerRadioHint(
                    sq,
                    $"Command Succession: {cleanName} stepped up to lead ({archLabel})!",
                    requireLeader: false,
                    minInterval: 4.0f);
            }

            if (!AiCore.IsAnyHumanPlayerSoldier(s))
            {
                TrySayTacticalVoice(s, sq, VoiceManager.VoiceClip.followMe, 0.0f);
            }

            return true;
        }

        public static SoldierPersonality GetPersonality(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero || !VisionConfig.EnableMod.Value || !VisionConfig.EnableRolePersonalities.Value)
                return SoldierPersonality.None;

            SoldierRecord rec = GetOrCreateRecord(s);
            if (rec.RoleCategory >= 8)
            {
                float now = AiCore.FastTime;
                if (now >= rec.NextRoleCheckTime && AiCore.TryGetSoldierHandles(s.Pointer, out AiCore.SoldierFastHandles ph))
                {
                    TryRevalidateSoldierRoleCategory(s, ph, now);
                    rec = ph.Veterancy.Record;
                }
            }
            bool isVehOrAir = rec.RoleCategory >= 8;
            if (isVehOrAir && !VisionConfig.EnableVehicleAndPilotPersonalities.Value)
                return SoldierPersonality.None;
            if (!isVehOrAir && !VisionConfig.EnableInfantryPersonalities.Value)
                return SoldierPersonality.None;

            return rec.Personality;
        }

        public static SoldierPersonality GetVehicleCrewPersonality(Vehicle v)
        {
            if (ReferenceEquals(v, null) || v.Pointer == IntPtr.Zero || !VisionConfig.EnableMod.Value || !VisionConfig.EnableRolePersonalities.Value || !VisionConfig.EnableVehicleAndPilotPersonalities.Value)
                return SoldierPersonality.None;

            IntPtr vPtr = v.Pointer;
            float now = Time.time;
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
            if (vh != null && vh.CachedPersonality != 0 && now < vh.CachedPersonalityExpireTime)
                return (SoldierPersonality)vh.CachedPersonality;

            SoldierPersonality resolved = SoldierPersonality.None;
            var seats = v.seats;
            if (seats != null)
            {
                int len = seats.Length;
                for (int i = 0; i < len; i++)
                {
                    Seats seat = seats[i];
                    if (seat != null && seat.unitSet != null)
                    {
                        Soldier crew = seat.unitSet;
                        if (crew != null && crew.IsAlive)
                        {
                            resolved = GetPersonality(crew);
                            break;
                        }
                    }
                }
            }

            if (resolved == SoldierPersonality.None)
            {
                int roll100 = AiCore.GetDeterministicHash(vPtr, 73) % 100;
                if (vh != null && vh.IsPlane)
                {
                    resolved = roll100 < 35 ? SoldierPersonality.Pilot_Ace : (roll100 < 70 ? SoldierPersonality.Pilot_Daredevil : SoldierPersonality.Pilot_Disciplined);
                }
                else if (vh != null && vh.IsTank)
                {
                    resolved = roll100 < 35 ? SoldierPersonality.TankCrew_Brawler : (roll100 < 70 ? SoldierPersonality.TankCrew_Sniper : SoldierPersonality.TankCrew_Support);
                }
                else
                {
                    resolved = roll100 < 35 ? SoldierPersonality.LightCrew_Outrider : (roll100 < 75 ? SoldierPersonality.LightCrew_Escort : SoldierPersonality.LightCrew_FlakWatch);
                }
            }

            if (vh != null)
            {
                vh.CachedPersonality = (byte)resolved;
                vh.CachedPersonalityExpireTime = now + 3.0f;
            }
            return resolved;
        }

        public static string GetPersonalityTag(SoldierPersonality p)
        {
            switch (p)
            {
                case SoldierPersonality.Leader_Spearhead: return "Spearhead";
                case SoldierPersonality.Leader_Tactician: return "Tactician";
                case SoldierPersonality.Leader_OldGuard: return "Old Guard";
                case SoldierPersonality.Assaulter_Shock: return "Shock";
                case SoldierPersonality.Assaulter_Breacher: return "Breacher";
                case SoldierPersonality.Assaulter_Skirmisher: return "Skirmisher";
                case SoldierPersonality.Rifleman_Regular: return "Regular";
                case SoldierPersonality.Rifleman_Cautious: return "Cautious";
                case SoldierPersonality.Rifleman_Grenadier: return "Grenadier";
                case SoldierPersonality.Gunner_Anchor: return "Anchor";
                case SoldierPersonality.Gunner_AssaultMG: return "Assault MG";
                case SoldierPersonality.Gunner_Overwatch: return "Overwatch";
                case SoldierPersonality.Marksman_Deadeye: return "Deadeye";
                case SoldierPersonality.Marksman_Stalker: return "Stalker";
                case SoldierPersonality.Marksman_Spotter: return "Spotter";
                case SoldierPersonality.AT_TankHunter: return "Tank Hunter";
                case SoldierPersonality.AT_Ambusher: return "Ambusher";
                case SoldierPersonality.AT_Demolitionist: return "Demo";
                case SoldierPersonality.Medic_Heroic: return "Heroic";
                case SoldierPersonality.Medic_Combat: return "Combat Medic";
                case SoldierPersonality.Medic_Triage: return "Triage";
                case SoldierPersonality.TankCrew_Brawler: return "Brawler Crew";
                case SoldierPersonality.TankCrew_Sniper: return "Sniper Crew";
                case SoldierPersonality.TankCrew_Support: return "Support Crew";
                case SoldierPersonality.LightCrew_Outrider: return "Outrider";
                case SoldierPersonality.LightCrew_Escort: return "Escort";
                case SoldierPersonality.LightCrew_FlakWatch: return "Flak Watch";
                case SoldierPersonality.Pilot_Ace: return "Ace";
                case SoldierPersonality.Pilot_Daredevil: return "Daredevil";
                case SoldierPersonality.Pilot_Disciplined: return "Disciplined";
                default: return "";
            }
        }

        public static string GetPersonalityShortLabel(SoldierPersonality p)
        {
            string tag = GetPersonalityTag(p);
            return string.IsNullOrEmpty(tag) ? "Infantry" : tag;
        }

        public static string BuildSoldierBracketTag(Soldier s, bool includeVet, bool includePersonality, bool includeStarUnicode)
        {
            if (s == null) return "";
            int vetTier = includeVet ? GetVeteranTier(s) : 0;
            string vetStr = "";
            if (vetTier == 1) vetStr = "Vet I";
            else if (vetTier == 2) vetStr = "Vet II";
            else if (vetTier >= 3) vetStr = includeStarUnicode ? "Vet III \u2605" : "Vet III";

            string persStr = "";
            if (includePersonality && VisionConfig.EnableRolePersonalities.Value)
            {
                SoldierPersonality p = GetPersonality(s);
                if (p == SoldierPersonality.Rifleman_Cautious && VisionConfig.VeterancyCuresSkittishness.Value && vetTier >= 2)
                    persStr = "Composed";
                else
                    persStr = GetPersonalityTag(p);
            }

            if (!string.IsNullOrEmpty(vetStr) && !string.IsNullOrEmpty(persStr))
                return $" [{vetStr} \u2022 {persStr}]";
            if (!string.IsNullOrEmpty(vetStr))
                return $" [{vetStr}]";
            if (!string.IsNullOrEmpty(persStr))
                return $" [{persStr}]";
            return "";
        }

        private static void GetEffectivePeekParameters(Soldier s, float vet01, out float maxPeekSuppression, out float duckBackSuppression, out float peekCooldown)
        {
            maxPeekSuppression = 46f;
            duckBackSuppression = 58f;
            peekCooldown = 2.4f;

            SoldierPersonality p = GetPersonality(s);
            switch (p)
            {
                case SoldierPersonality.Assaulter_Breacher:
                case SoldierPersonality.Assaulter_Shock:
                case SoldierPersonality.Leader_Spearhead:
                    maxPeekSuppression = 62f;
                    duckBackSuppression = 74f;
                    peekCooldown = 1.6f;
                    break;
                case SoldierPersonality.Rifleman_Cautious:
                case SoldierPersonality.Medic_Triage:
                    float cure = VisionConfig.VeterancyCuresSkittishness.Value ? vet01 : 0f;
                    maxPeekSuppression = AiCore.Lerp(30f, 46f, cure);
                    duckBackSuppression = AiCore.Lerp(38f, 58f, cure);
                    peekCooldown = AiCore.Lerp(4.8f, 2.6f, cure);
                    break;
                case SoldierPersonality.Marksman_Stalker:
                    peekCooldown = 3.6f;
                    break;
            }
        }

        public static float GetVeterancy01(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero || !VisionConfig.EnableVeteranSystem.Value)
                return 0f;

            SoldierRecord rec = GetOrCreateRecord(s);
            float fullSeconds = AiCore.Max(60f, VisionConfig.VeteranFullMaturitySeconds.Value);
            float effectiveAlive = AiCore.Max(0f, AiCore.FastTime - rec.SpawnTime) + rec.StartingTourSeconds + rec.BonusSeconds;
            float vet01 = AiCore.Clamp01(effectiveAlive / fullSeconds);
            if (VisionConfig.TacticalIntensityPreset != null &&
                VisionConfig.TacticalIntensityPreset.Value > 0 &&
                AiCore.TryGetSoldierHandles(s.Pointer, out AiCore.SoldierFastHandles vh) &&
                !AiCore.IsAnyHumanPlayerSoldier(vh))
            {
                float floor = AiCore.GetTacticalIntensityModifiersForFaction(AiCore.GetCachedFaction(vh, AiCore.FastTime)).MinVeterancyFloor;
                if (floor > vet01)
                    vet01 = floor;
            }
            return vet01;
        }

        public static int GetVeteranTier(Soldier s)
        {
            float v = GetVeterancy01(s);
            if (v >= 0.80f) return 3; // 12+ mins (Vet III â˜…)
            if (v >= 0.50f) return 2; // 7.5+ mins (Vet II)
            if (v >= 0.20f) return 1; // 3.0+ mins (Vet I)
            return 0;
        }

        public static int GetVeteranTierByPtr(IntPtr ptr)
        {
            if (!VisionConfig.EnableVeteranSystem.Value ||
                !AiCore.TryGetSoldierHandles(ptr, out AiCore.SoldierFastHandles h) ||
                !h.Veterancy.Record.Initialized)
                return 0;

            SoldierRecord rec = h.Veterancy.Record;
            float fullSeconds = Mathf.Max(60f, VisionConfig.VeteranFullMaturitySeconds.Value);
            float effectiveAlive = Mathf.Max(0f, Time.time - rec.SpawnTime) + rec.StartingTourSeconds + rec.BonusSeconds;
            float v = Mathf.Clamp01(effectiveAlive / fullSeconds);
            if (VisionConfig.TacticalIntensityPreset != null &&
                VisionConfig.TacticalIntensityPreset.Value > 0 &&
                !AiCore.IsAnyHumanPlayerSoldier(h))
            {
                float floor = AiCore.GetTacticalIntensityModifiersForFaction(AiCore.GetCachedFaction(h, AiCore.FastTime)).MinVeterancyFloor;
                if (floor > v)
                    v = floor;
            }
            if (v >= 0.80f) return 3;
            if (v >= 0.50f) return 2;
            if (v >= 0.20f) return 1;
            return 0;
        }

        public static void AddCombatExperienceBonus(Soldier s, float bonusSeconds)
        {
            if (!VisionConfig.EnableVeteranSystem.Value)
                return;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h != null && h.Veterancy.Record.Initialized)
            {
                h.Veterancy.Record.BonusSeconds = CombatAndSupportPolicy.EvaluateVeteranBonusXpCap(
                    h.Veterancy.Record.BonusSeconds,
                    bonusSeconds,
                    VisionConfig.VeteranFullMaturitySeconds.Value);
            }
        }

        internal static void TryAwardKillVeterancyBonus(Soldier victim, IntPtr attackerPtr)
        {
            if (!VisionConfig.EnableVeteranSystem.Value ||
                victim == null ||
                victim.Pointer == IntPtr.Zero ||
                attackerPtr == IntPtr.Zero ||
                attackerPtr == new IntPtr(-1) ||
                attackerPtr == victim.Pointer ||
                AiCore.HasSurrendedFast(victim))
            {
                return;
            }

            AiCore.SoldierFastHandles victimH = AiCore.GetOrCreateSoldierHandles(victim);
            if (victimH == null || victimH.Veterancy.KillXpAwarded)
                return;

            float nowXp = AiCore.FastTime;
            if (!AiCore.TryGetSoldierHandles(attackerPtr, out AiCore.SoldierFastHandles atkH) ||
                atkH == null ||
                !AiCore.IsUnityAlive(atkH.Ref) ||
                !AiCore.IsAliveFast(atkH.Ref) ||
                !AiCore.IsLocallyOwnedBot(atkH) ||
                AiCore.AreSameSideFactions(AiCore.GetCachedFaction(atkH, nowXp), AiCore.GetCachedFaction(victimH, nowXp)))
            {
                return;
            }

            victimH.Veterancy.KillXpAwarded = true;
            AddCombatExperienceBonus(atkH.Ref, CombatAndSupportPolicy.VeteranKillXpSeconds);
        }

        private static void RefreshSoldierBracketNameAndRoster(Soldier s, ref SoldierRecord rec)
        {
            if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            rec.NameInitialized = true;

            bool showVetTag = VisionConfig.EnableVeteranSystem.Value && (VisionConfig.ShowVeteranSquadRosterTags.Value || VisionConfig.ShowVeteran3DIcons.Value);
            bool showPersTag = VisionConfig.EnableRolePersonalities.Value && VisionConfig.ShowPersonalityInSquadRoster.Value;
            string baseName = string.IsNullOrEmpty(rec.BaseName) ? (s.name_surname ?? "") : rec.BaseName;
            int bracketIdx = baseName.IndexOf(" [", StringComparison.Ordinal);
            if (bracketIdx >= 0)
                baseName = baseName.Substring(0, bracketIdx);

            string desiredName = baseName + BuildSoldierBracketTag(s, showVetTag, showPersTag, false);
            if (s.name_surname != desiredName)
            {
                s.name_surname = desiredName;
            }
            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(s);
            if (sh != null)
                sh.CachedFullName = desiredName;

            Soldier controlled = Soldier.CurrentControlledSoldierOrNull();
            if (controlled != null &&
                controlled.joinedSquad != null &&
                s.joinedSquad != null &&
                controlled.joinedSquad.Pointer == s.joinedSquad.Pointer)
            {
                RefreshBottomLeftSquadRosterVisuals();
            }
        }

        private static void TryRevalidateSoldierRoleCategory(Soldier s, AiCore.SoldierFastHandles h, float now)
        {
            if (h == null || s == null || s.Pointer == IntPtr.Zero || !h.Veterancy.Record.Initialized)
                return;

            ref SoldierRecord rec = ref h.Veterancy.Record;
            if (now < rec.NextRoleCheckTime)
                return;

            rec.NextRoleCheckTime = now + 4.0f;
            if (rec.RoseToTheOccasion)
                return;

            if (rec.RoleCategory >= 8)
            {
                byte freshCat = DetermineRoleCategory(s);
                if (freshCat < 8)
                {
                    rec.RoleCategory = freshCat;
                    rec.Personality = RollPersonalityForRole(s, freshCat);
                    rec.NameInitialized = false;
                    h.Emergent.WeightsInitialized = false;
                    RefreshSoldierBracketNameAndRoster(s, ref rec);
                }
                return;
            }

            if ((now - rec.SpawnTime) <= 12.0f &&
                !AiCore.IsCoreInfantrySpecialist(s) &&
                s.joinedSquad != null &&
                AiCore.IsTrueVehicleCrewSquad(s.joinedSquad))
            {
                byte freshCat = DetermineRoleCategory(s);
                if (freshCat >= 8)
                {
                    rec.RoleCategory = freshCat;
                    rec.Personality = RollPersonalityForRole(s, freshCat);
                    rec.NameInitialized = false;
                    h.Emergent.WeightsInitialized = false;
                    RefreshSoldierBracketNameAndRoster(s, ref rec);
                }
            }
        }

        internal static bool ForceHealCrewRoleAnomaly(
            Soldier s,
            AiCore.SoldierFastHandles h,
            float now,
            out byte oldRoleCategory,
            out byte newRoleCategory)
        {
            oldRoleCategory = 0;
            newRoleCategory = 0;
            if (h == null || s == null || s.Pointer == IntPtr.Zero || !h.Veterancy.Record.Initialized)
                return false;

            ref SoldierRecord rec = ref h.Veterancy.Record;
            if (rec.RoleCategory < 8)
                return false;

            byte freshCat = DetermineRoleCategory(s);
            if (freshCat >= 8)
                return false;

            oldRoleCategory = rec.RoleCategory;
            newRoleCategory = freshCat;
            rec.RoleCategory = freshCat;
            rec.Personality = RollPersonalityForRole(s, freshCat);
            rec.NameInitialized = false;
            rec.NextRoleCheckTime = now + 4.0f;
            h.Emergent.WeightsInitialized = false;
            RefreshSoldierBracketNameAndRoster(s, ref rec);
            RefreshSquadSoldierLabelIfShown(s);
            return true;
        }

        internal static void RevalidateRoleOnSquadJoin(
            Squad newSquad,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            float now)
        {
            if (newSquad == null || newSquad.Pointer == IntPtr.Zero ||
                soldier == null || soldier.Pointer == IntPtr.Zero ||
                h == null || !h.Veterancy.Record.Initialized)
            {
                return;
            }

            ref SoldierRecord rec = ref h.Veterancy.Record;
            if (rec.RoleCategory < 8 || rec.RoseToTheOccasion)
                return;

            byte freshCat = DetermineRoleCategory(soldier);
            if (freshCat >= 8)
                return;

            rec.RoleCategory = freshCat;
            rec.Personality = RollPersonalityForRole(soldier, freshCat);
            rec.NameInitialized = false;
            rec.NextRoleCheckTime = now + 4.0f;
            h.Emergent.WeightsInitialized = false;
            h.Emergent.ProfileTraced = false;
            RefreshSoldierBracketNameAndRoster(soldier, ref rec);
            RefreshSquadSoldierLabelIfShown(soldier);
        }

        private static void CheckAndApplyFieldPromotion(Soldier s)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return;

            IntPtr ptr = h.Ptr;
            float now = Time.time;
            if (now < h.Veterancy.NextPromotionCheckTime)
                return;

            float jitter = (AiCore.GetDeterministicHash(ptr, 19) % 100) * 0.01f;
            h.Veterancy.NextPromotionCheckTime = now + 4.0f + jitter;

            GetOrCreateRecord(s);
            TryRevalidateSoldierRoleCategory(s, h, now);
            ref SoldierRecord rec = ref h.Veterancy.Record;
            int tier = VisionConfig.EnableVeteranSystem.Value ? GetVeteranTier(s) : 0;
            bool tierPromoted = false;

            if (tier > rec.PromotedTier)
            {
                rec.PromotedTier = tier;
                tierPromoted = true;

                if (VisionConfig.EnableVeteranSystem.Value &&
                    VisionConfig.PromoteVeteranRanks.Value &&
                    AiCore.IsLocallyOwnedBot(s))
                {
                    Rank targetRank = s.rank;
                    if (tier == 1 && targetRank < Rank.corporal)
                        targetRank = Rank.corporal;
                    else if (tier == 2 && targetRank < Rank.seargent)
                        targetRank = Rank.seargent;
                    else if (tier >= 3 && targetRank < Rank.first_seargent)
                        targetRank = Rank.first_seargent;

                    if (targetRank != s.rank)
                    {
                        s.SetRank(targetRank);
                        s.UpdateRanksDecal();
                        FieldPromotionsCount++;
                    }
                }
            }

            if (tierPromoted || !rec.NameInitialized)
            {
                RefreshSoldierBracketNameAndRoster(s, ref rec);
            }
        }

        // =====================================================================
        // Vehicle & Aircraft Role Personalities & Combined Arms Support (TurretAI & AIPlane)
        // =====================================================================
        private static void PopulateTurretRefreshState(TurretAI ai, ref TurretAI_RefreshTargets_Patch.TurretRefreshState state)
        {
            if (!VisionConfig.EnableMod.Value || !AiCore.IsUnityAlive(ai))
                return;
            Turret t = AiCore.GetCachedTurretForAi(ai);
            state.Turret = t;
            state.TurretPtr = AiCore.IsUnityAlive(t) ? t.Pointer : IntPtr.Zero;
            IntPtr prevPtr = AiCore.GetRawTurretVisibleTargetPtr(ai);
            if (prevPtr != IntPtr.Zero)
            {
                Spottable prev = AiCore.GetCachedSpottableByPtr(prevPtr);
                if (!ReferenceEquals(prev, null))
                {
                    state.PrevTarget = prev;
                    state.PrevTargetPtr = prevPtr;
                }
            }
        }

        private static void RunTurretRefreshTargetsPostfix(
            TurretAI ai,
            Soldier gunner,
            bool result,
            ref TurretAI_RefreshTargets_Patch.TurretRefreshState state)
        {
            try
            {
                Turret turretObj = AiCore.IsUnityAlive(state.Turret) ? state.Turret : (AiCore.IsUnityAlive(ai) ? AiCore.GetCachedTurretForAi(ai) : null);
                IntPtr turretPtr = state.TurretPtr != IntPtr.Zero ? state.TurretPtr : (AiCore.IsUnityAlive(turretObj) ? turretObj.Pointer : IntPtr.Zero);
                if (!result ||
                    !VisionConfig.EnableMod.Value ||
                    !AiCore.IsUnityAlive(ai) ||
                    !AiCore.IsUnityAlive(turretObj) ||
                    turretPtr == IntPtr.Zero)
                {
                    return;
                }

                _turretAiByTurretPtr[turretPtr] = ai;

                AiCore.TurretFastTraits traits = AiCore.GetCachedTurretTraits(turretObj);
                Vehicle veh = traits.VehHandles != null ? traits.VehHandles.Ref : AiCore.GetCachedTurretVehicle(turretObj);
                bool ownedByGunner = AiCore.IsUnityAlive(gunner) && AiCore.IsLocallyOwnedBot(gunner);
                if (!ownedByGunner && !AiCore.IsLocallyOwnedVehicle(veh))
                    return;

                // Tank Commander Cupola / Periscope: stamp fresh spotted target onto VehHandles for intra-crew intercom handoff!
                IntPtr curVisPtr = AiCore.GetRawTurretVisibleTargetPtr(ai);
                Spottable newTurretTarget = curVisPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(curVisPtr) : null;
                if (traits.IsCommanderTurret)
                {
                    if (traits.VehHandles != null && AiCore.IsValidAliveSpottable(newTurretTarget))
                    {
                        traits.VehHandles.CommanderSpottedTarget = newTurretTarget;
                        traits.VehHandles.CommanderSpotTime = AiCore.FastTime;
                    }
                    return;
                }

                // Turret Infantry Target Commitment Hysteresis:
                // Prevent vanilla TurretAI.FindBestTarget (0x180831A80) from oscillating between equally distant
                // infantrymen in dense firefights (never blocks upgrading onto vehicles/aircraft or TryPrioritizeKnownTargetForTurret).
                if (state.PrevTargetPtr != IntPtr.Zero &&
                    curVisPtr != IntPtr.Zero &&
                    !ReferenceEquals(newTurretTarget, null) &&
                    curVisPtr != state.PrevTargetPtr &&
                    AiCore.TryResolveSpottableByPtr(state.PrevTargetPtr, out AiCore.SoldierFastHandles prevSolH, out AiCore.VehicleFastHandles prevVehH, out bool prevNonUnit))
                {
                    Spottable prevT = state.PrevTarget;
                    bool prevIsInfantry = prevSolH != null || (prevVehH == null && prevNonUnit && !prevT.IsWheeledVehicleOrTank() && !prevT.IsAirVehicle());
                    bool newIsInfantry = AiCore.TryResolveSpottableByPtr(curVisPtr, out AiCore.SoldierFastHandles newSolH, out AiCore.VehicleFastHandles newVehH, out bool newNonUnit) &&
                                         (newSolH != null || (newVehH == null && newNonUnit && !newTurretTarget.IsWheeledVehicleOrTank() && !newTurretTarget.IsAirVehicle()));
                    if (prevIsInfantry && newIsInfantry)
                    {
                        float nowT = AiCore.FastTime;
                        Vector3 tFirePos = turretObj.GetFirePos();
                        Vector3 prevPos = prevT.GetCenterOfUnit();
                        Vector3 toPrev = AiCore.VecSub(in prevPos, in tFirePos);
                        float prevDist = AiCore.VecMag(in toPrev);
                        Vector3 newPos = newTurretTarget.GetCenterOfUnit();
                        float newDist = AiCore.VecDist(in tFirePos, in newPos);
                        Vector3 fireDir = turretObj.GetFireDir();
                        float prevOffBore = prevDist > 0.5f ? AiCore.VecAngle(in fireDir, in toPrev) : 0f;

                        _turretSightReaction.TryGetValue(turretPtr, out TurretSightReactionState tReact);
                        bool turretCommitted = nowT < tReact.LockedUntil || prevOffBore <= 15.0f;
                        bool newIsCloseEmergency = newDist <= 22.0f && newDist < prevDist - 6.0f;
                        float tMargin = turretCommitted ? AiCore.Max(18.0f, prevDist * 0.30f) : AiCore.Max(8.0f, prevDist * 0.15f);

                        if (!newIsCloseEmergency &&
                            prevDist >= 4.0f &&
                            newDist >= prevDist - tMargin &&
                            turretObj.CanShootInDirection(AiCore.VecScale(in toPrev, 1.0f / prevDist), 1.0f))
                        {
                            float prevAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(
                                prevDist, turretObj.GetBulletSpeed(), turretObj.GetBulletGravity(), out bool prevReach);
                            if (prevReach && ai.CanSee(prevT))
                            {
                                ai.CurrentVisibleTarget = prevT;
                                ai.targetAngleAdjust = prevAngleAdj;
                                ai.targetInWeaponRange = true;
                            }
                        }
                    }
                }

                // Always run danger-close indirect-fire target sanitization & combined-arms / intercom priority
                if (ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport) ||
                    VisionConfig.EnableDynamicHumanReactionTime.Value ||
                    VisionConfig.FriendlyFireConeDegrees.Value > 0.1f)
                {
                    TryPrioritizeKnownTargetForTurret(ai, veh);
                }

                if (!VisionConfig.EnableRolePersonalities.Value ||
                    !VisionConfig.EnableVehicleAndPilotPersonalities.Value)
                {
                    return;
                }

                SoldierPersonality crewPers = GetVehicleCrewPersonality(veh);
                if (crewPers == SoldierPersonality.TankCrew_Brawler || crewPers == SoldierPersonality.LightCrew_Outrider)
                {
                    float nowT = AiCore.FastTime;
                    float remaining = ai.nextRefreshTime - nowT;
                    if (remaining > 0.25f)
                    {
                        ai.nextRefreshTime = nowT + remaining * 0.80f;
                    }
                }
                else if (crewPers == SoldierPersonality.TankCrew_Support && ai.HasRadioSupportRequest)
                {
                    float nowT = AiCore.FastTime;
                    float remaining = ai.nextRefreshTime - nowT;
                    if (remaining > 0.20f)
                    {
                        ai.nextRefreshTime = nowT + remaining * 0.75f;
                    }
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(TurretAI), nameof(TurretAI.RefreshTargets))]
        [NativeDetourTarget(typeof(TurretAI), nameof(TurretAI.RefreshTargets), typeof(Soldier))]
        public static class TurretAI_RefreshTargets_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte NativeRefreshTargetsDelegate(IntPtr selfPtr, IntPtr gunnerPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeRefreshTargetsDelegate _nativeDetourDelegate;
            private static NativeRefreshTargetsDelegate _origRefreshTargets;

            public struct TurretRefreshState
            {
                public long ProfStart;
                public Turret Turret;
                public IntPtr TurretPtr;
                public Spottable PrevTarget;
                public IntPtr PrevTargetPtr;
            }

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<TurretAI, NativeRefreshTargetsDelegate>(
                    "NativeMethodInfoPtr_RefreshTargets_Public_Boolean_Soldier_0",
                    "RefreshTargets",
                    "System.Boolean",
                    NativeRefreshTargetsDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origRefreshTargets,
                    "Soldier");
            }

            private static byte NativeRefreshTargetsDetour(IntPtr selfPtr, IntPtr gunnerPtr, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.Begin();
                byte res = 0;
                try
                {
                    if (!VisionConfig.EnableMod.Value || selfPtr == IntPtr.Zero)
                    {
                        res = _origRefreshTargets != null ? _origRefreshTargets(selfPtr, gunnerPtr, methodInfo) : (byte)0;
                        return res;
                    }

                    TurretAI ai = AiCore.GetCachedTurretAiByPtr(selfPtr);
                    TurretRefreshState state = new TurretRefreshState { ProfStart = profStart };
                    if (!ReferenceEquals(ai, null))
                        PopulateTurretRefreshState(ai, ref state);

                    res = _origRefreshTargets != null ? _origRefreshTargets(selfPtr, gunnerPtr, methodInfo) : (byte)0;
                    if (res != 0 && !ReferenceEquals(ai, null))
                    {
                        Soldier gunner = gunnerPtr != IntPtr.Zero
                            ? (AiCore.TryGetSoldierHandles(gunnerPtr, out AiCore.SoldierFastHandles gH)
                                ? gH.Ref
                                : Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Soldier>(gunnerPtr))
                            : null;
                        RunTurretRefreshTargetsPostfix(ai, gunner, true, ref state);
                    }
                    return res;
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.TurretRefresh, profStart);
                }
                return res;
            }

            public static void Prefix(TurretAI __instance, out TurretRefreshState __state)
            {
                __state = new TurretRefreshState
                {
                    ProfStart = HitchProfiler.Begin()
                };
                try
                {
                    PopulateTurretRefreshState(__instance, ref __state);
                }
                catch { }
            }

            public static void Postfix(TurretAI __instance, Soldier __0, bool __result, TurretRefreshState __state)
            {
                try
                {
                    RunTurretRefreshTargetsPostfix(__instance, __0, __result, ref __state);
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.TurretRefresh, __state.ProfStart);
                }
            }
        }

        private static Turret RunTurretAutoPilotPrefix(TurretAI ai, Soldier gunner)
        {
            if (!VisionConfig.EnableMod.Value || !AiCore.IsUnityAlive(ai))
                return null;

            Turret turret = AiCore.GetCachedTurretForAi(ai);
            if (!AiCore.IsUnityAlive(turret))
                return null;

            IntPtr turretPtr = turret.Pointer;
            _turretAiByTurretPtr[turretPtr] = ai;

            float now = AiCore.FastTime;
            if (BattleManager.isBattleEnded &&
                (!AiCore.IsUnityAlive(gunner) || !AiCore.IsAnyHumanPlayerSoldier(gunner)))
            {
                ai.CurrentVisibleTarget = null;
                ai.targetInWeaponRange = false;
                turret.SetGunTriggerPressed(false, gunner);
                ai.nextFireCheckTime = now + 5.0f;
                return turret;
            }
            IntPtr curTargetPtr = AiCore.GetRawTurretVisibleTargetPtr(ai);
            if (curTargetPtr != IntPtr.Zero &&
                !AiCore.TryResolveSpottableByPtr(curTargetPtr, out _, out _, out _))
            {
                ai.CurrentVisibleTarget = null;
                ai.targetInWeaponRange = false;
                curTargetPtr = IntPtr.Zero;
                turret.SetGunTriggerPressed(false, gunner);
            }

            AiCore.TurretFastTraits traits = AiCore.GetCachedTurretTraits(turret);
            Vehicle veh = traits.VehHandles != null ? traits.VehHandles.Ref : AiCore.GetCachedTurretVehicle(turret);
            bool owned = (AiCore.IsUnityAlive(gunner) && AiCore.IsLocallyOwnedBot(gunner)) || AiCore.IsLocallyOwnedVehicle(veh);

            if (owned &&
                !traits.IsCommanderTurret &&
                traits.VehHandles != null &&
                traits.VehHandles.IsStaticEmplacement &&
                AiCore.IsUnityAlive(veh) &&
                now >= traits.VehHandles.NextStaticSelfPreservationCheckTime)
            {
                traits.VehHandles.NextStaticSelfPreservationCheckTime = now + 0.45f;
                AiCore.EnsureWorldSnapshot();
                Vector3 vehPos = AiCore.IsUnityAlive(traits.VehHandles.Tr) ? AiCore.FastGetPosition(traits.VehHandles.Tr) : AiCore.FastGetPosition(veh.transform);
                bool hasAmmo = HasAnyEmplacementTurretAmmo(veh, turret);
                TryReleaseStaleStaticEmplacementCrew(veh, turret, vehPos, hasAmmo, now, AiCore.WorldSquads, AiCore.WorldSquadCount);
                if (AiCore.IsUnityAlive(gunner) && !AiCore.IsOnVehicleFast(gunner))
                    return turret;
            }

            // Active 360-Degree Tank Commander Periscope / Cupola Horizon Scan & Under-Fire Slewing:
            // Native TurretAI.AutoPilot (0x180830802) returns immediately when CurrentVisibleTarget == null without
            // ever calling TurretCommander.RotateToward or slewing main/coax/AA turrets toward incoming fire!
            // Priority #0: slew toward active incoming attacker bearing when idle; otherwise commander scans gunfire / 360.
            if (owned && traits.IsCommanderTurret && curTargetPtr == IntPtr.Zero)
            {
                string cmdFac = AiCore.IsUnityAlive(gunner) ? AiCore.GetCachedFaction(gunner) : null;
                if (string.IsNullOrEmpty(cmdFac))
                    cmdFac = GetVehicleCrewFaction(veh, turret);
                Vector3 scanDir;
                if (traits.VehHandles != null &&
                    now < traits.VehHandles.UnderFireUntil)
                {
                    Vector3 ufTargetPos = AiCore.TryGetSpottableCenter(traits.VehHandles.UnderFireAttacker, out Vector3 liveUfPos)
                        ? liveUfPos
                        : traits.VehHandles.UnderFireFromPos;
                    Vector3 firePos = turret.GetFirePos();
                    Vector3 toUf = AiCore.VecSub(in ufTargetPos, in firePos);
                    scanDir = AiCore.VecSqrMag(in toUf) > 0.25f ? AiCore.VecNorm(in toUf) : AiCore.VecForward;
                }
                else if (!string.IsNullOrEmpty(cmdFac) &&
                         VisionPatches.TryGetDominantEnemyGunfireDirection(turret.GetFirePos(), cmdFac, 185f, 3.5f, out Vector3 gunDir, out _, out _))
                {
                    scanDir = gunDir;
                }
                else
                {
                    float phaseRad = (now * 55.0f + ((turretPtr.ToInt64() & 15L) * 24.0f)) * AiCore.Deg2Rad;
                    scanDir = AiCore.Vec3(MathF.Sin(phaseRad), 0f, MathF.Cos(phaseRad));
                }
                turret.RotateToward(scanDir, 0f);
            }
            else if (owned &&
                     !traits.IsCommanderTurret &&
                     (!AiCore.IsUnityAlive(gunner) || !AiCore.IsAnyHumanPlayerSoldier(gunner)) &&
                     curTargetPtr == IntPtr.Zero &&
                     !ai.HasRadioSupportRequest &&
                     traits.VehHandles != null &&
                     now < traits.VehHandles.UnderFireUntil)
            {
                Vector3 firePos = turret.GetFirePos();
                Vector3 threatPos = AiCore.TryGetSpottableCenter(traits.VehHandles.UnderFireAttacker, out Vector3 livePos)
                    ? livePos
                    : traits.VehHandles.UnderFireFromPos;
                Vector3 toThreat = AiCore.VecSub(in threatPos, in firePos);
                float d = AiCore.VecMag(in toThreat);
                if (d >= 4.0f)
                {
                    Vector3 threatDir = AiCore.VecScale(in toThreat, 1.0f / d);
                    if (turret.CanShootInDirection(threatDir, 1.0f))
                    {
                        turret.RotateToward(threatDir, 0f);
                    }
                }
            }

            // Dynamic Human Turret / Emplacement Sight-Lay & Trail-Shift Reaction Time:
            // Native TurretAI.AutoPilot rotates toward CurrentVisibleTarget while holding trigger pull until
            // Time.time > nextFireCheckTime (0x180830E26). Pre-sighted lanes react quickly (0.22s-0.38s),
            // whereas flanked static AT/HMG emplacements and off-bore tank turrets require human sight-lay settle!
            IntPtr prevReactionTargetPtr = IntPtr.Zero;
            if (VisionConfig.EnableDynamicHumanReactionTime.Value)
            {
                if (owned && !traits.IsCommanderTurret && curTargetPtr != IntPtr.Zero)
                {
                    _turretSightReaction.TryGetValue(turretPtr, out TurretSightReactionState rState);
                    prevReactionTargetPtr = rState.LastTargetPtr;
                    if (curTargetPtr != rState.LastTargetPtr || (now - rState.LastSeenTime) > 2.4f)
                    {
                        Spottable curTarget = AiCore.GetCachedSpottableByPtr(curTargetPtr);
                        if (!ReferenceEquals(curTarget, null) && curTarget != null)
                        {
                            Vector3 fDir = turret.GetFireDir();
                            Vector3 tCenter = curTarget.GetCenterOfUnit();
                            Vector3 fPos = turret.GetFirePos();
                            Vector3 toT = AiCore.VecSub(in tCenter, in fPos);
                            float offBoreDeg = AiCore.VecAngle(in fDir, in toT);
                            float vet01 = AiCore.IsUnityAlive(gunner) ? GetVeterancy01(gunner) : 0f;
                            float jitter = (AiCore.GetDeterministicHash(turretPtr, curTargetPtr.GetHashCode()) & 31) * 0.0055f;

                            float delay;
                            if (offBoreDeg <= 12.0f)
                            {
                                // Pre-sighted lane: sights already laid on approach sector
                                delay = 0.22f + jitter;
                            }
                            else if (traits.VehHandles != null && traits.VehHandles.IsStaticEmplacement && !traits.IsAA && offBoreDeg > 28.0f)
                            {
                                // Flanked static AT gun / tripod HMG: heavy manual trail / traverse shift
                                delay = AiCore.Lerp(0.78f, 1.25f, AiCore.Clamp01((offBoreDeg - 28.0f) / 90.0f)) + jitter;
                            }
                            else if (traits.IsAA || (traits.VehHandles != null && traits.VehHandles.IsPlane))
                            {
                                // AA mount or defensive air gunner tracking fast lead-ring target
                                delay = 0.28f + AiCore.Clamp01(offBoreDeg / 160.0f) * 0.22f + jitter * 0.8f;
                            }
                            else
                            {
                                // Tank / armored turret traverse + optical reticle settle
                                delay = 0.34f + AiCore.Clamp01(offBoreDeg / 120.0f) * 0.34f + jitter;
                            }

                            if (rState.LastSeenTime > 0f && (now - rState.LastSeenTime) <= 2.0f && offBoreDeg <= 16.0f)
                            {
                                delay = AiCore.Min(delay, 0.18f);
                            }

                            delay *= AiCore.Lerp(1.0f, 0.78f, vet01);
                            ai.nextFireCheckTime = AiCore.Max(ai.nextFireCheckTime, now + delay);
                            ai.nextFireStopTime = 0f;
                            rState.LockedUntil = now + 3.2f;
                        }
                    }

                    rState.LastTargetPtr = curTargetPtr;
                    rState.LastSeenTime = now;
                    _turretSightReaction[turretPtr] = rState;

                    if (now < ai.nextFireCheckTime)
                    {
                        turret.SetGunTriggerPressed(false, gunner);
                    }
                }
            }

            // Suppression hesitation for exposed AI gunners on mobile ground vehicles (never enclosed tanks,
            // aircraft, or static defending MG/AT emplacements).
            if (owned &&
                !traits.IsCommanderTurret &&
                AiCore.IsUnityAlive(gunner) &&
                !AiCore.IsAnyHumanPlayerSoldier(gunner) &&
                AiCore.IsUnityAlive(veh))
            {
                bool isAirVeh = traits.VehHandles != null ? traits.VehHandles.IsAir : veh.IsAirVehicle();
                bool isStaticEmp = (traits.VehHandles != null && traits.VehHandles.IsStaticEmplacement) || veh.IsStatic();
                bool isMobileGround = !isAirVeh && !isStaticEmp;
                if (isMobileGround)
                {
                    Seats gSeat = gunner.currentVehicleSeat;
                    bool isOpenExposed = gSeat != null && gSeat.showUnitSet;
                    bool isEnclosed = IsSoldierInEnclosedVehicleSeat(veh, gunner);
                    AiCore.SoldierFastHandles gh = AiCore.GetOrCreateSoldierHandles(gunner);
                    float jitter01 = (AiCore.GetDeterministicHash(gh.Ptr, 107) & 63) / 63.0f;
                    if (VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                            true,
                            isOpenExposed,
                            isEnclosed,
                            gunner.m_pose == SoldierPose.Crouch,
                            AiCore.GetSuppressionFast(gunner),
                            now < gh.Vision.UnderFireUntil,
                            now,
                            gh.ExposedGunnerSuppressHoldUntil,
                            gh.NextExposedGunnerSuppressTime,
                            jitter01,
                            out bool pauseExposedFire,
                            out float newExpHold,
                            out float newExpNext))
                    {
                        gh.ExposedGunnerSuppressHoldUntil = newExpHold;
                        gh.NextExposedGunnerSuppressTime = newExpNext;
                    }
                    if (pauseExposedFire)
                    {
                        turret.SetGunTriggerPressed(false, gunner);
                        ai.nextFireCheckTime = AiCore.Max(ai.nextFireCheckTime, gh.ExposedGunnerSuppressHoldUntil);
                    }
                }
            }

            // Pre-empt friendly-fire BEFORE AutoPilot calls SetGunTriggerPressed(true) (which otherwise queues
            // TurretGun.FireOnReloadDone even if Postfix sets triggerPressed = false!).
            bool isAirTurret = traits.VehHandles != null ? traits.VehHandles.IsAir : (AiCore.IsUnityAlive(veh) && veh.IsAirVehicle());
            bool hasFireTarget = (curTargetPtr != IntPtr.Zero || ai.HasRadioSupportRequest) && ai.targetInWeaponRange;
            bool wantsToFire = turret.IsFiring() || now >= ai.nextFireCheckTime - 0.08f;
            if (!isAirTurret &&
                hasFireTarget &&
                wantsToFire &&
                VisionConfig.FriendlyFireConeDegrees.Value > 0.1f &&
                ShouldBlockTurretFriendlyFire(ai, turret, gunner))
            {
                bool switchedToCoax = false;
                if (!traits.IsIndirectOrArty &&
                    curTargetPtr != IntPtr.Zero &&
                    !AiCore.TryGetVehicleHandles(curTargetPtr, out _) &&
                    AiCore.TryGetSelectedTurretAmmoTraits(turret, out _, out bool selExp, out _, out bool selSmoke) &&
                    selExp &&
                    !selSmoke &&
                    TrySwitchTurretToCoaxMgForDangerClose(turret, veh) &&
                    !ShouldBlockTurretFriendlyFire(ai, turret, gunner, forceFreshCheck: true))
                {
                    switchedToCoax = true;
                }

                if (!switchedToCoax)
                {
                    if (BehaviorTelemetry.IsEnabled)
                        BehaviorTelemetry.RecordTurretPreemptFfBlock(turret, gunner);
                    turret.SetGunTriggerPressed(false, gunner);
                    ai.nextFireCheckTime = now + 0.30f;
                }
            }

            if (!ModCompat.IsEnabled(VisionConfig.EnableSmartVehicleAmmoSelection, CompatYieldFlags.SmartVehicleAmmoSelection))
                return turret;

            if (curTargetPtr != IntPtr.Zero)
            {
                bool hasPrevAmmo = _lastTurretTargetWasVehicle.TryGetValue(turretPtr, out bool prevWasVeh);
                if (curTargetPtr != prevReactionTargetPtr || !hasPrevAmmo)
                {
                    bool isVehOrAir;
                    if (AiCore.TryGetVehicleHandles(curTargetPtr, out AiCore.VehicleFastHandles tgtVh))
                    {
                        isVehOrAir = tgtVh.IsWheeledOrTank || tgtVh.IsAir;
                    }
                    else if (AiCore.TryGetSoldierHandles(curTargetPtr, out _))
                    {
                        isVehOrAir = false;
                    }
                    else
                    {
                        Spottable curTarget = AiCore.GetCachedSpottableByPtr(curTargetPtr);
                        isVehOrAir = curTarget != null && (curTarget.IsWheeledVehicleOrTank() || curTarget.IsAirVehicle());
                    }
                    if (!hasPrevAmmo || prevWasVeh != isVehOrAir)
                    {
                        Spottable curTarget = AiCore.GetCachedSpottableByPtr(curTargetPtr);
                        if (curTarget != null)
                        {
                            _lastTurretTargetWasVehicle[turretPtr] = isVehOrAir;
                            ai.nextSwitchAmmoCheck = 0f;
                            turret.SelectBestAmmo(curTarget);
                        }
                    }
                }
            }

            return turret;
        }

        private static void RunTurretAutoPilotPostfix(TurretAI ai, Soldier gunner, Turret resolvedTurret)
        {
            if (!VisionConfig.EnableMod.Value ||
                !AiCore.IsUnityAlive(ai))
            {
                return;
            }

            Turret turret = AiCore.IsUnityAlive(resolvedTurret) ? resolvedTurret : AiCore.GetCachedTurretForAi(ai);
            if (!AiCore.IsUnityAlive(turret) || !turret.IsFiring())
                return;

            float now = AiCore.FastTime;
            if (AiCore.IsUnityAlive(gunner) &&
                !AiCore.IsAnyHumanPlayerSoldier(gunner) &&
                AiCore.TryGetSoldierHandles(gunner.Pointer, out var postGh) &&
                now < postGh.ExposedGunnerSuppressHoldUntil &&
                now >= postGh.ExposedGunnerSuppressHoldUntil - 3.0f)
            {
                turret.SetGunTriggerPressed(false, gunner);
                return;
            }

            if (VisionConfig.FriendlyFireConeDegrees.Value <= 0.1f)
                return;

            if (ShouldBlockTurretFriendlyFire(ai, turret, gunner))
            {
                turret.SetGunTriggerPressed(false, gunner);
            }
        }

        [HarmonyPatch(typeof(TurretAI), nameof(TurretAI.AutoPilot))]
        [NativeDetourTarget(typeof(TurretAI), nameof(TurretAI.AutoPilot), typeof(Soldier))]
        public static class TurretAI_AutoPilot_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeAutoPilotDelegate(IntPtr selfPtr, IntPtr gunnerPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeAutoPilotDelegate _nativeDetourDelegate;
            private static NativeAutoPilotDelegate _origAutoPilot;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<TurretAI, NativeAutoPilotDelegate>(
                    "NativeMethodInfoPtr_AutoPilot_Public_Void_Soldier_0",
                    "AutoPilot",
                    "System.Void",
                    NativeAutoPilotDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origAutoPilot,
                    "Soldier");
            }

            private static void NativeAutoPilotDetour(IntPtr selfPtr, IntPtr gunnerPtr, IntPtr methodInfo)
            {
                if (!VisionConfig.EnableMod.Value || selfPtr == IntPtr.Zero)
                {
                    _origAutoPilot?.Invoke(selfPtr, gunnerPtr, methodInfo);
                    return;
                }

                TurretAI ai = null;
                Soldier gunner = null;
                Turret resolvedTurret = null;
                try
                {
                    ai = AiCore.GetCachedTurretAiByPtr(selfPtr);
                    if (!ReferenceEquals(ai, null))
                    {
                        gunner = gunnerPtr != IntPtr.Zero
                            ? (AiCore.TryGetSoldierHandles(gunnerPtr, out AiCore.SoldierFastHandles gH)
                                ? gH.Ref
                                : Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Soldier>(gunnerPtr))
                            : null;
                        resolvedTurret = RunTurretAutoPilotPrefix(ai, gunner);
                    }
                }
                catch { }

                _origAutoPilot?.Invoke(selfPtr, gunnerPtr, methodInfo);

                try
                {
                    if (!ReferenceEquals(ai, null))
                        RunTurretAutoPilotPostfix(ai, gunner, resolvedTurret);
                }
                catch { }
            }

            public static void Prefix(TurretAI __instance, Soldier __0, out Turret __state)
            {
                __state = null;
                try
                {
                    __state = RunTurretAutoPilotPrefix(__instance, __0);
                }
                catch { }
            }

            public static void Postfix(TurretAI __instance, Soldier __0, Turret __state)
            {
                try
                {
                    RunTurretAutoPilotPostfix(__instance, __0, __state);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.Throw))]
        public static class Soldier_Throw_Patch
        {
            [ThreadStatic]
            internal static bool BypassPreTurnGate;

            internal static bool ExecuteQueuedThrowNow(Soldier soldier, AiCore.SoldierFastHandles h)
            {
                if (soldier == null || soldier.Pointer == IntPtr.Zero || h == null || !h.HasQueuedThrow)
                    return false;

                VirtualItem qItem = h.QueuedThrowItem;
                h.HasQueuedThrow = false;
                h.QueuedThrowItem = null;
                h.QueuedThrowDeadline = 0f;

                if (qItem == null || !soldier.IsAlive || soldier.IsInjured || soldier.HasSurrended() || soldier.IsOnVehicle())
                    return false;

                SoldierAI ai = h.Ai ?? soldier.aiController;
                Spottable tgt = ai != null ? ai.visibleTarget : null;
                if (tgt == null || tgt.Pointer == IntPtr.Zero)
                    return false;

                if (!AiCore.TryConsumeBotRpcBudget(0.35f))
                    return false;

                BypassPreTurnGate = true;
                try
                {
                    soldier.Throw(qItem, tgt);
                    return true;
                }
                finally
                {
                    BypassPreTurnGate = false;
                }
            }

            public static bool Prefix(Soldier __instance, VirtualItem __0, ref Spottable __1, out float __state)
            {
                __state = (!ReferenceEquals(__instance, null) && __instance.Pointer != IntPtr.Zero)
                    ? __instance.stopHandsAnim_end
                    : -1f;
                try
                {
                    TryCancelLocalPlayerReloadOnThrow(__instance, __0);

                    if (!VisionConfig.EnableMod.Value ||
                        ReferenceEquals(__instance, null) ||
                        __instance.Pointer == IntPtr.Zero ||
                        !__instance.IsAI() ||
                        AiCore.IsAnyHumanPlayerSoldier(__instance))
                    {
                        return true;
                    }

                    if (BattleManager.isBattleEnded)
                        return false;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (h == null || h.Tr == null)
                        return true;

                    // Allow non-lethal smoke grenades to be thrown near friendlies and for screening armor
                    if (__0 == null)
                        return true;

                    if (AiCore.IsNonLethalSmokeItem(__0))
                    {
                        bool allowSmoke = TryHandleBotSmokeThrowAim(__instance, __0, ref __1);
                        if (allowSmoke)
                        {
                            Vector3 smokeTarget = Time.time <= h.Combat.PendingSmokeAimUntil
                                ? h.Combat.PendingSmokeAimPoint
                                : ((__1 != null && __1.Pointer != IntPtr.Zero) ? __1.GetCenterOfUnit() : Vector3.zero);
                            if (smokeTarget.sqrMagnitude > 0.01f)
                            {
                                Vector3 throwDir = smokeTarget - h.Tr.position;
                                throwDir.y = 0f;
                                if (throwDir.sqrMagnitude > 0.04f)
                                {
                                    throwDir.Normalize();
                                    h.Combat.PendingThrowFaceDir = throwDir;
                                    h.Combat.PendingThrowFaceUntil = Time.time + 1.85f;
                                    AiCore.RotateBodyWithoutRaisingGun(__instance, throwDir, Mathf.Min(Time.deltaTime * 2.5f, 0.06f));
                                }
                            }
                        }
                        return allowSmoke;
                    }

                    if (Time.time < h.Combat.NextGrenadeRetryAfterAbortTime)
                        return false;

                    // AT/AP pressure mines are planted onto the ground (target == null), never thrown as hand grenades at targets
                    if (AiCore.IsPressureMineItem(__0, out bool isAtMine))
                    {
                        if (__1 == null || __1.Pointer == IntPtr.Zero)
                        {
                            if (__instance.transform != null)
                            {
                                AiCore.RegisterPlacedMine(
                                    __instance.transform.position + __instance.transform.forward * 1.15f,
                                    null,
                                    isAtMine);
                            }
                            return true;
                        }

                        h.Combat.NextGrenadeRetryAfterAbortTime = Time.time + 1.0f;
                        return false;
                    }

                    if (__1 == null || __1.Pointer == IntPtr.Zero)
                    {
                        h.Combat.NextGrenadeRetryAfterAbortTime = Time.time + 1.0f;
                        return false;
                    }

                    // Prevent AI soldiers from wasting standard frag grenades on buttoned-up tanks/armored vehicles
                    if (VisionConfig.PreventSmallArmsFireAtTanks.Value && __1.IsWheeledVehicleOrTank())
                    {
                        Vehicle targetVeh = __1.TryCast<Vehicle>();
                        if (targetVeh != null && !CanThrowableDamageOrFlushVehicle(__instance, __0, targetVeh))
                        {
                            h.Combat.NextGrenadeRetryAfterAbortTime = Time.time + 1.0f;
                            UselessTankFragsBlockedCount++;
                            if (VisionConfig.DebugLogging.Value)
                            {
                                AiCore.LogDebug(
                                    "TankFragBlocked",
                                    $"Blocked ineffective frag throw ({__0.item_id}) by {AiCore.GetCachedFaction(h, Time.time)} soldier at buttoned-up {targetVeh.name}.",
                                    3.0f);
                            }
                            return false;
                        }
                    }

                    float nowThrow = Time.time;
                    bool keepFixedBlindPoint = h.Combat.PendingLethalFixedBlindPoint && nowThrow <= h.Combat.PendingLethalAimUntil;
                    Vector3 lethalTargetPos = keepFixedBlindPoint ? h.Combat.PendingLethalAimPoint : __1.GetCenterOfUnit();
                    float dist = Vector3.Distance(h.Tr.position, lethalTargetPos);
                    bool lethalIsVeh = __1.IsWheeledVehicleOrTank();
                    AiCore.TryGetThrowablePrefabInfo(__0, out AiCore.ThrowablePrefabInfo tInfo);
                    bool isDedicatedAtOrDemo = (__0.TryCast<VirtualATGrenade>() != null) ||
                                               (tInfo.IsValid && (tInfo.Type == GrenadeType.ATGrenade || tInfo.IsSatchelOrHeavyDemo)) ||
                                               tInfo.IsSatchelOrHeavyDemo;
                    bool isImpactFuse = tInfo.IsValid && tInfo.Fuse == FuseType.ExplodeOnImpact;
                    bool isPhosphorus = tInfo.IsValid && tInfo.Type == GrenadeType.phosporusGrenade;
                    CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(
                        lethalIsVeh,
                        isDedicatedAtOrDemo,
                        isImpactFuse,
                        isPhosphorus,
                        tInfo.IsValid ? tInfo.ExplosionRadius : 0f,
                        out float minSelfDist,
                        out float reqSafeRadius,
                        out float reqPlayerSafeRadius);
                    bool throwBlocked = false;
                    if (VisionConfig.FriendlyFireConeDegrees.Value > 0.1f)
                    {
                        if (!IsSafeToThrowGrenadeAt(__instance, lethalTargetPos, dist, reqSafeRadius, minSelfDist, reqPlayerSafeRadius, ignoreVehicles: lethalIsVeh) ||
                            !HasClearBallisticThrowArc(__instance, __0, lethalTargetPos, lethalIsVeh))
                        {
                            throwBlocked = true;
                        }
                    }
                    else if (AiCore.HasLowCeilingOverhead(h.Tr.position, 5.2f) ||
                             !HasClearBallisticThrowArc(__instance, __0, lethalTargetPos, lethalIsVeh))
                    {
                        throwBlocked = true;
                    }
                    if (throwBlocked)
                    {
                        float abortNow = Time.time;
                        h.Combat.NextGrenadeRetryAfterAbortTime = abortNow + 0.85f;
                        h.Combat.AbortedThrowTargetPtr = __1.Pointer;
                        h.Combat.AbortedThrowReevalUntil = abortNow + 4.5f;
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug(
                                "GrenadeFFBlocked",
                                $"Blocked unsafe/blocked lethal grenade throw by {AiCore.GetCachedFaction(h, Time.time)} soldier ({dist:F0}m).");
                        }
                        return false;
                    }

                    h.Combat.PendingLethalAimPoint = lethalTargetPos;
                    h.Combat.PendingLethalAimUntil = nowThrow + 2.35f;
                    ItemObject lethalPrefab = __0.GetItemPrefab();
                    h.Combat.PendingLethalPrefabPtr = (lethalPrefab != null && lethalPrefab.gameObject != null)
                        ? lethalPrefab.gameObject.Pointer
                        : IntPtr.Zero;
                    h.Combat.PendingLethalIsVehicle = __1.IsWheeledVehicleOrTank();
                    h.Combat.PendingLethalVetScale = Mathf.Lerp(1.0f, 0.62f, GetVeterancy01(__instance));

                    Vector3 fragDir = lethalTargetPos - h.Tr.position;
                    fragDir.y = 0f;
                    if (fragDir.sqrMagnitude > 0.04f)
                    {
                        fragDir.Normalize();
                        h.Combat.PendingThrowFaceDir = fragDir;

                        // WS 14: Pre-turn gate so AI squares its feet toward the throw direction instead of throwing backward/sideways
                        float yawErrDeg = AiCore.HorizontalAngleToDirection(__instance, fragDir);
                        bool bodyAnimBusy = __instance.stopBodyAnim_end > nowThrow;
                        if (!BypassPreTurnGate &&
                            (yawErrDeg > 40.0f || bodyAnimBusy) &&
                            SoldierOrderArbiter.GetActivePriority(in h.OrderLease, nowThrow) < SoldierOrderPriority.GrenadeEvade)
                        {
                            h.QueuedThrowItem = __0;
                            h.QueuedThrowTarget = lethalTargetPos;
                            h.QueuedThrowDeadline = nowThrow + 0.65f;
                            h.HasQueuedThrow = true;
                            h.Combat.PendingThrowFaceUntil = nowThrow + 0.85f;
                            if (AiCore.IsUnityAlive(h.Ai) && h.Ai.IsMoving())
                                h.Ai.Stop(false);
                            __instance.StopMove(__instance.m_pose, Time.deltaTime > 0f ? Time.deltaTime : 0.02f);
                            AiCore.RotateBodyWithoutRaisingGun(__instance, fragDir, Time.deltaTime > 0f ? Time.deltaTime : 0.02f, 420f, unwindTorsoTwist: true);
                            return false;
                        }

                        h.HasQueuedThrow = false;
                        h.QueuedThrowItem = null;
                        h.Combat.PendingThrowFaceUntil = nowThrow + 1.85f;
                        if (AiCore.IsUnityAlive(h.Ai) && h.Ai.IsMoving())
                            h.Ai.Stop(false);
                        __instance.StopMove(__instance.m_pose, Time.deltaTime > 0f ? Time.deltaTime : 0.02f);
                        AiCore.RotateBodyWithoutRaisingGun(__instance, fragDir, Mathf.Min(Time.deltaTime * 2.5f, 0.06f), 420f, unwindTorsoTwist: true);
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Soldier __instance, VirtualItem __0, Spottable __1, float __state)
            {
                try
                {
                    if (ReferenceEquals(__instance, null) ||
                        __instance.Pointer == IntPtr.Zero ||
                        __state < 0f)
                    {
                        return;
                    }

                    // Only act if vanilla Soldier.Throw actually succeeded (consumed item and set stopHandsAnim_end = now + 3.0f).
                    // Blocked throws (Prefix returning false, CanPlaySpecialAnim false, vehicle seat, or failed item removal) leave stopHandsAnim_end unchanged.
                    float now = Time.time;
                    if (__instance.stopHandsAnim_end <= __state + 0.5f || __instance.stopHandsAnim_end < now + 1.5f)
                        return;

                    if (BehaviorTelemetry.IsEnabled)
                        BehaviorTelemetry.RecordGrenadeThrow(__instance, __0, __1);

                    if (!VisionConfig.EnableMod.Value)
                        return;

                    if (!AiCore.IsLocallyOwnedSoldier(__instance))
                        return;

                    // Immediately cut any active full-auto burst on Frame 0 and push SyncStopFire to Co-op clients.
                    __instance.SetGunTriggerPressed(false);
                    if (__instance.triggerState == Soldier.TriggerState.Firing)
                        __instance.StopFire();

                    // Hold AI bot fire through the full throw animation. In Co-op MP, vanilla delays SynchItemThrow
                    // by 1.5s (sent at release), so remote clients play ThrowItem from t=1.5s to t=4.5s; holding bot
                    // gunfire until 4.55s keeps vanilla clients from seeing full-auto gunfire mid-throw without delaying human players.
                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (AiCore.IsLocallyOwnedBot(h))
                    {
                        float holdUntil = now + (AiCore.IsInMultiplayerRoom() ? 4.55f : 3.15f);
                        if (holdUntil > h.Combat.ThrowFireHoldUntil)
                            h.Combat.ThrowFireHoldUntil = holdUntil;
                        h.Combat.LastCompletedGrenadeThrowTime = now;
                        h.Combat.AbortedThrowTargetPtr = IntPtr.Zero;
                        h.Combat.AbortedThrowReevalUntil = 0f;
                        h.Combat.NextGrenadeRetryAfterAbortTime = 0f;
                        h.Combat.RotateFireFrame.Frame = -1;
                        if (h.Ai != null)
                        {
                            h.Ai.shotFiresEnd = 0f;
                            if (h.Ai.nextAvailableShotFires < holdUntil)
                                h.Ai.nextAvailableShotFires = holdUntil;
                        }

                        // Step back cleanly after a close-range timed/sticky AT charge or TNT toss at a vehicle
                        if (h.Combat.PendingLethalIsVehicle &&
                            __0 != null &&
                            !AiCore.IsSoldierInVehicleOrTransition(__instance) &&
                            AiCore.IsUnityAlive(h.Tr))
                        {
                            AiCore.TryGetThrowablePrefabInfo(__0, out AiCore.ThrowablePrefabInfo postInfo);
                            bool isPostAtOrDemo = (__0.TryCast<VirtualATGrenade>() != null) ||
                                                  (postInfo.IsValid && (postInfo.Type == GrenadeType.ATGrenade || postInfo.IsSatchelOrHeavyDemo)) ||
                                                  postInfo.IsSatchelOrHeavyDemo;
                            bool isPostImpact = postInfo.IsValid && postInfo.Fuse == FuseType.ExplodeOnImpact;
                            Vector3 myPos = h.Tr.position;
                            float throwDistSq = (h.Combat.PendingLethalAimPoint - myPos).sqrMagnitude;
                            if (isPostAtOrDemo && !isPostImpact && throwDistSq <= 9.5f * 9.5f)
                            {
                                Vector3 away = myPos - h.Combat.PendingLethalAimPoint;
                                away.y = 0f;
                                Vector3 awayDir = away.sqrMagnitude > 0.04f ? away.normalized : -h.Tr.forward;
                                Vector3 sapDest = myPos + awayDir * 8.5f;
                                AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.SapperStepBack, sapDest, now + 3.0f);
                                if (AiCore.IsUnityAlive(h.Ai))
                                    AiCore.MoveBotTowardPosition(h.Ai, __instance, sapDest, 1.0f, 3.0f);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static AiCore.VehicleFastHandles RunAiPlaneUpdatePrefix(AIPlane plane, AiCore.VehicleFastHandles vh)
        {
            if (!VisionConfig.EnableMod.Value || !AiCore.IsUnityAlive(plane))
                return vh;

            if (vh == null)
                vh = AiCore.GetCachedVehicleHandlesForAiPlane(plane);
            VehiclePlane vp = vh != null ? vh.Plane : null;
            if (!AiCore.IsUnityAlive(vp) || !AiCore.IsLocallyOwnedVehicle(vp))
                return vh;

            if (BattleManager.isBattleEnded && !AiCore.IsAnyHumanPlayerInsideVehicle(vp))
            {
                try
                {
                    vp.DisableAllTurrets();
                    plane.CancelAttackingTarget();
                    plane.targetToAttack = null;
                    vh.IsActiveKamikaze = false;
                }
                catch { }
                return vh;
            }

            // Easter Egg: Imperial Japanese Tokkōtai (Kamikaze) terminal dive when crippled
            if (vh.IsActiveKamikaze || !vh.KamikazeFactionChecked || !vh.CannotBeKamikaze)
            {
                TryExecuteJapaneseKamikazeDive(plane, false, vh);
                if (IsJapaneseKamikazeActive(plane, vh))
                    return vh;
            }

            if (ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport))
            {
                TrySteerAircraftOrbitTowardKnownThreat(plane, vh);
            }

            UpdateAircraftDiveTerrainSafetyAndPersonality(plane, vh);
            return vh;
        }

        private static void RunAiPlaneUpdatePostfix(AIPlane plane, AiCore.VehicleFastHandles vh)
        {
            if (vh == null && AiCore.IsUnityAlive(plane))
                vh = AiCore.GetCachedVehicleHandlesForAiPlane(plane);

            if (vh != null && (vh.IsActiveKamikaze || !vh.KamikazeFactionChecked || !vh.CannotBeKamikaze) &&
                IsJapaneseKamikazeActive(plane, vh))
            {
                TryExecuteJapaneseKamikazeDive(plane, true, vh);
                return;
            }

            // Pilot Attack-Run / Dogfight Sight Alignment Reaction:
            // Prevent frame-zero laser bursts the instant targetToAttack switches; hold pilot gun trigger
            // for 0.42s-0.78s while the pilot aligns the reflector gunsight onto the new target!
            VehiclePlane vp = vh != null ? vh.Plane : null;
            if (VisionConfig.EnableMod.Value &&
                VisionConfig.EnableDynamicHumanReactionTime.Value &&
                AiCore.IsUnityAlive(plane) &&
                AiCore.IsUnityAlive(vp) &&
                AiCore.IsLocallyOwnedVehicle(vp))
            {
                IntPtr planePtr = plane.Pointer;
                IntPtr tgtPtr = AiCore.GetRawPlaneTargetToAttackPtr(plane);
                _planeAttackReaction.TryGetValue(planePtr, out PlaneAttackReactionState pState);

                if (tgtPtr != IntPtr.Zero)
                {
                    float now = AiCore.FastTime;
                    if (tgtPtr != pState.LastTargetPtr)
                    {
                        SoldierPersonality pilotPers = GetVehicleCrewPersonality(vp);
                        float jitter = (AiCore.GetDeterministicHash(planePtr, tgtPtr.GetHashCode()) & 31) * 0.009f;
                        float delay = 0.48f + jitter;
                        if (pilotPers == SoldierPersonality.Pilot_Ace)
                            delay *= 0.74f;
                        else if (pilotPers == SoldierPersonality.Pilot_Disciplined)
                            delay *= 0.90f;

                        pState.LastTargetPtr = tgtPtr;
                        pState.HoldFireUntil = now + delay;
                        _planeAttackReaction[planePtr] = pState;
                    }

                    if (now < pState.HoldFireUntil)
                    {
                        Turret pilotGun = plane.GetPilotGun();
                        if (AiCore.IsUnityAlive(pilotGun))
                            pilotGun.SetGunTriggerPressed(false, null);
                    }
                }
                else if (pState.LastTargetPtr != IntPtr.Zero)
                {
                    pState.LastTargetPtr = IntPtr.Zero;
                    pState.HoldFireUntil = 0f;
                    _planeAttackReaction[planePtr] = pState;
                }
            }
        }

        [HarmonyPatch(typeof(AIPlane), nameof(AIPlane.Update))]
        [NativeDetourTarget(typeof(AIPlane), nameof(AIPlane.Update))]
        public static class AIPlane_Update_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativePlaneUpdateDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativePlaneUpdateDelegate _nativeDetourDelegate;
            private static NativePlaneUpdateDelegate _origPlaneUpdate;

            public struct PlaneUpdateState
            {
                public long ProfStart;
                public AiCore.VehicleFastHandles Vh;
            }

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<AIPlane, NativePlaneUpdateDelegate>(
                    "NativeMethodInfoPtr_Update_Private_Void_0",
                    "Update",
                    "System.Void",
                    NativePlaneUpdateDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origPlaneUpdate);
            }

            private static void NativePlaneUpdateDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.BeginTopLevel();
                AiCore.VehicleFastHandles vh = null;
                bool modOn = false;
                try
                {
                    modOn = VisionConfig.EnableMod.Value && selfPtr != IntPtr.Zero && AiCore.IsUnityNativePtrAlive(selfPtr);
                    if (modOn)
                    {
                        vh = AiCore.GetOrCreateVehicleHandlesByAiPlanePtr(selfPtr);
                        if (vh != null && !ReferenceEquals(vh.AiPlane, null))
                            vh = RunAiPlaneUpdatePrefix(vh.AiPlane, vh);
                    }
                }
                catch { }

                _origPlaneUpdate?.Invoke(selfPtr, methodInfo);

                try
                {
                    if (modOn)
                    {
                        if (vh == null)
                            vh = AiCore.GetOrCreateVehicleHandlesByAiPlanePtr(selfPtr);
                        if (vh != null && !ReferenceEquals(vh.AiPlane, null))
                            RunAiPlaneUpdatePostfix(vh.AiPlane, vh);
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.Aircraft, profStart);
                }
            }

            public static void Prefix(AIPlane __instance, out PlaneUpdateState __state)
            {
                __state = new PlaneUpdateState
                {
                    ProfStart = HitchProfiler.BeginTopLevel()
                };
                try
                {
                    __state.Vh = RunAiPlaneUpdatePrefix(__instance, null);
                }
                catch { }
            }

            public static void Postfix(AIPlane __instance, PlaneUpdateState __state)
            {
                try
                {
                    RunAiPlaneUpdatePostfix(__instance, __state.Vh);
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.Aircraft, __state.ProfStart);
                }
            }
        }

        [HarmonyPatch(typeof(AIPlane), nameof(AIPlane.ExitDive))]
        public static class AIPlane_ExitDive_Patch
        {
            public static bool Prefix(AIPlane __instance)
            {
                try
                {
                    if (IsJapaneseKamikazeActive(__instance) &&
                        IsSpottableTargetValid(__instance.targetToAttack))
                    {
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(AIPlane), nameof(AIPlane.NeedRefill))]
        public static class AIPlane_NeedRefill_Patch
        {
            public static void Postfix(AIPlane __instance, ref bool __result)
            {
                try
                {
                    if (__instance == null || !VisionConfig.EnableMod.Value)
                        return;

                    if (IsJapaneseKamikazeActive(__instance))
                    {
                        __result = false;
                        return;
                    }

                    VehiclePlane vp = __instance.veh;
                    if (vp == null || vp.Pointer == IntPtr.Zero || vp.planeType != PlaneType.Fighter || AiCore.IsAnyHumanPlayerInsideVehicle(vp))
                        return;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(vp);
                    float now = Time.time;

                    // Check whether a friendly AircraftRepairStation actually exists via vanilla's exact lookup.
                    // In vanilla AIPlane.Update (0x18057644C), if NeedRefill() is true when GetNearestRepairStation()
                    // is null, SetGoToRefill() forces SetFlyAroundObjectiveArea() (planeState = 7) and skips
                    // GetBestAircraftVisibleEnemy() forever — locking the plane into a permanent 200m vulture circle!
                    bool hasFriendlyStation = __instance.GetNearestRepairStation() != null;
                    if (!hasFriendlyStation)
                    {
                        __result = false;
                        if (vh != null && AiCore.IsLocallyOwnedVehicle(vp))
                        {
                            bool hasAnyOrdnance = __instance.PilotGunHasAnyAmmo() || __instance.HasBombsToDeliver();
                            if (hasAnyOrdnance)
                            {
                                vh.OffMapRearmReadyTime = 0f;
                            }
                            else if (vh.OffMapRearmReadyTime <= 0f)
                            {
                                vh.OffMapRearmReadyTime = now + 60.0f;
                            }
                            else if (now >= vh.OffMapRearmReadyTime)
                            {
                                vh.OffMapRearmReadyTime = 0f;
                                vh.BombsDepletedAt = 0f;
                                // Never conjure bombs mid-air off-map; replenish forward gun belts only
                                if (vp.CanRefillAmmmo())
                                    vp.RefillAllTurrets();
                            }
                        }
                        return;
                    }

                    if (vh != null && now < vh.RefillCooldownUntil && __instance.PilotGunHasAnyAmmo())
                    {
                        __result = false;
                        return;
                    }

                    if (__result)
                        return;

                    // Dive-bomber / fighter-bomber ("Winchester" — all bombs/rockets expended):
                    // Vanilla AIPlane.NeedRefill (0x180572D95) skips CountBombs() whenever GetPilotTurret() != null.
                    // Keep fighters in air combat / ground strafing for >= 95s before rearming bombs, and never break off a dogfight!
                    var bays = vp.bombBay;
                    if (bays != null && bays.Length > 0)
                    {
                        if (vp.CountBombs() > 0)
                        {
                            if (vh != null)
                                vh.BombsDepletedAt = 0f;
                        }
                        else if (__instance.planeState != AIPlane.PlaneAIState.targetingPlane &&
                                 (__instance.targetToAttack == null || !__instance.targetToAttack.IsAirVehicle()) &&
                                 (vh == null || now >= vh.UnderFireUntil || !AiCore.IsValidAliveSpottable(vh.UnderFireAttacker) || !vh.UnderFireAttacker.IsAirVehicle()))
                        {
                            if (!__instance.PilotGunHasAnyAmmo())
                            {
                                __result = true;
                            }
                            else if (vh != null)
                            {
                                if (vh.BombsDepletedAt <= 0f)
                                {
                                    vh.BombsDepletedAt = now;
                                }
                                else if (now - vh.BombsDepletedAt >= 95.0f)
                                {
                                    string myFac = GetVehicleCrewFaction(vp);
                                    Vector3 pPos = __instance.transform != null ? __instance.transform.position : AiCore.VecZero;
                                    bool enemyAirClose = false;
                                    if (!string.IsNullOrEmpty(myFac))
                                    {
                                        RefreshCombinedArmsIntelIfNeeded();
                                        FindBestAirborneEnemyAircraft(__instance, myFac, pPos, out bool anyAir, out float nearestAirDist, out _);
                                        enemyAirClose = anyAir && nearestAirDist <= 1800.0f;
                                    }
                                    if (!enemyAirClose)
                                        __result = true;
                                }
                            }
                        }
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(AIPlane), nameof(AIPlane.RetreatCrew))]
        public static class AIPlane_RetreatCrew_Patch
        {
            public static bool Prefix(AIPlane __instance)
            {
                try
                {
                    // Prevent Japanese Kamikaze pilots from bailing out with a parachute mid-air when their plane catches fire
                    if (IsJapaneseKamikazeActive(__instance))
                    {
                        return false;
                    }

                    if (VisionConfig.EnableMod.Value)
                    {
                        return HandlePlaneRetreatCrew(__instance);
                    }
                }
                catch { }
                return true;
            }
        }
    }
}
