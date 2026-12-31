using System;
using System.Globalization;
using System.Text;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Engine-free math helpers shared by pure policy classes in <see cref="EasyRed2HumanAI.Logic"/>.
    /// </summary>
    internal static class LogicMath
    {
        public static float Abs(float v) => v < 0f ? -v : v;
        public static float Min(float a, float b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int MinInt(int a, int b) => a < b ? a : b;
        public static int MaxInt(int a, int b) => a > b ? a : b;
        public static float Sqrt(float v) => v <= 0f ? 0f : (float)Math.Sqrt(v);
        public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
        public static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float InverseLerp(float a, float b, float v) => Math.Abs(b - a) < 1e-6f ? 0f : Clamp01((v - a) / (b - a));
        public static int RoundToInt(float v) => (int)Math.Round(v);

        public static float HorizAngleDeg(float ax, float az, float bx, float bz)
        {
            float lenSq = (ax * ax + az * az) * (bx * bx + bz * bz);
            if (lenSq < 1e-8f)
                return 0f;
            float cos = Clamp((ax * bx + az * bz) / Sqrt(lenSq), -1f, 1f);
            return (float)(Math.Acos(cos) * (180.0 / Math.PI));
        }
    }

    [Flags]
    public enum CompatYieldFlags : uint
    {
        None = 0u,
        NativeDetours = 1u << 0,
        BuddyCasualtyDragging = 1u << 1,
        AntiDogpileMedicTriage = 1u << 2,
        RealisticVehicleArmor = 1u << 3,
        FriendlyVehicleRightOfWay = 1u << 4,
        SmartTankCrewRepair = 1u << 5,
        LiveGrenadeReflexes = 1u << 6,
        TacticalReloadAndBipodCancel = 1u << 7,
        QuickTapSpot = 1u << 8,
        VehicleRoadAndClearPathing = 1u << 9,
        UrgentVehicleCruiseSpeed = 1u << 10,
        CombinedArmsPrioritySupport = 1u << 11,
        SmartVehicleAmmoSelection = 1u << 12,
        ProactiveEmplacementStaffing = 1u << 13,
        AdaptiveAiTickScaling = 1u << 14,
        MacroObjectiveDirector = 1u << 15,
        AntiStacking = 1u << 16,
        TacticalRetreatsAndRegroup = 1u << 17,
        PlaneAudioSmoothing = 1u << 18,
        AiArtilleryFactionCooldown = 1u << 19,
        BoundingOverwatch = 1u << 20,
        ThinCoverPenetration = 1u << 21,
        SmartApcDismount = 1u << 22,
        ParachuteWindDrift = 1u << 23,
        SpectatorHudRetention = 1u << 24,
        ProceduralMicroCover = 1u << 25,
        AutoPeekOverCover = 1u << 26,
        FlamethrowerTankRupture = 1u << 27
    }

    public enum CompatModTier
    {
        CleanCompanion,
        GameplayCompanion,
        HeavyOverhaul,
        UnknownThirdParty
    }

    public enum BattleAtmosphereArchetype : byte
    {
        None = 0,
        Order227NotOneStepBack = 1,
        KesselEncircledPocket = 2,
        UrbanFortress = 3,
        AmphibiousBeachhead = 4,
        SiegeOfBastogne = 5,
        PacificBunkerAndNightGyokusai = 6,
        MountainRidgeGrind = 7,
        BlitzkriegSchwerpunkt = 8,
        NightAirborneCoupDeMain = 9
    }

    public struct MissionAiOverrides
    {
        public bool HasOverride;
        public string SourcePath;
        public bool HasAtmosphereOverride;
        public BattleAtmosphereArchetype AtmosphereOverride;
        public bool NoRadiomanHqFallback;
        public bool AllowRadioCommandNet;
        public float DefenderFrontlineBias;
        public bool DefenderCounterPush;
        public float InvaderObjectiveGuardRatio;
        public bool InvaderCounterFlank;
        public float FlankRatio;
        public float Aggression;
        public float CoverDiscipline;
        public float TankStandoffMeters;
        public float ArtilleryStandoffMeters;

        public static MissionAiOverrides Default => new MissionAiOverrides
        {
            HasOverride = false,
            SourcePath = string.Empty,
            HasAtmosphereOverride = false,
            AtmosphereOverride = BattleAtmosphereArchetype.None,
            NoRadiomanHqFallback = true,
            AllowRadioCommandNet = true,
            DefenderFrontlineBias = 1.0f,
            DefenderCounterPush = true,
            InvaderObjectiveGuardRatio = -1.0f,
            InvaderCounterFlank = true,
            FlankRatio = 1.0f,
            Aggression = 1.0f,
            CoverDiscipline = 1.0f,
            TankStandoffMeters = 0f,
            ArtilleryStandoffMeters = 0f
        };
    }

    public struct PointXZ
    {
        public float X;
        public float Z;

        public PointXZ(float x, float z)
        {
            X = x;
            Z = z;
        }
    }

    public enum HqMapNetRoleCode : byte
    {
        Advance = 0,
        Anvil = 1,
        Flank = 2,
        Garrison = 3,
        Building = 4,
        Withdraw = 5
    }

    public enum HqMapTargetSource : byte
    {
        CurrentTask = 0,
        FlankWaypointFinal = 1,
        NetDirectiveTarget = 2,
        FlankCorridorTarget = 3,
        BuildingAnchor = 4
    }

    public enum HqMapZoneKind : byte
    {
        DangerHotspot = 0,
        ArtilleryBarrage = 1,
        SmokeScreen = 2
    }

    public struct HqMapZoneEntry
    {
        public HqMapZoneKind Kind;
        public float X;
        public float Z;
        public float Radius;
    }

    public struct HqMapContactEntry
    {
        public float X;
        public float Z;
    }

    // External compat: fields reflected by ER2.ReduxMinimap >= 0.6.9 (do not rename).
    public struct HqMapNetSquadEntry
    {
        public string Callsign;
        public HqMapNetRoleCode Role;
        public float X;
        public float Z;
        public float TargetX;
        public float TargetZ;
        public bool IsPinned;
        public bool HasWaypoint;
        public float WaypointX;
        public float WaypointZ;
    }

    public struct HqMapNetSnapshot
    {
        public bool HasData;
        public int SideIdx;
        public byte ActiveLeverCode;
        public float UpdatedAt;
        public int SquadCount;
        public HqMapNetSquadEntry[] Squads;
        public bool HasFrontLine;
        public float FrontX0;
        public float FrontZ0;
        public float FrontX1;
        public float FrontZ1;
        public float FrontDirX;
        public float FrontDirZ;
        public bool HasDefLine;
        public float DefX0;
        public float DefZ0;
        public float DefX1;
        public float DefZ1;
        public float DefDirX;
        public float DefDirZ;
        public bool DefBreached;
        public int ZoneCount;
        public HqMapZoneEntry[] Zones;
        public int ContactCount;
        public HqMapContactEntry[] Contacts;
    }

    public struct HqMacroCluster
    {
        public HqMapNetRoleCode Role;
        public int MemberCount;
        public string Callsign;
        public float AvgX;
        public float AvgZ;
        public float AvgTargetX;
        public float AvgTargetZ;
        public bool HasPinned;
        public bool HasWaypoint;
        public float AvgWaypointX;
        public float AvgWaypointZ;
    }

    public enum PlayerHqMapLinkMode : byte
    {
        NoSignal = 0,
        Linked = 1,
        Relayed = 2,
        RunnerNet = 3,
        Spectator = 4
    }

    public enum CoordinatedCounterattackAction : byte
    {
        DirectPush = 0,
        StageForReinforcements = 1,
        ReleaseLaunch = 2
    }

    public enum PendingHqOrderKind
    {
        None = 0,
        ObjectiveTask = 1,
        TacticalFlank = 2
    }

    public enum PlayerHqOrderPostDecision
    {
        AllowNew = 0,
        RefreshSameTarget = 1,
        SuppressCooldown = 2,
        SuppressActiveOrder = 3,
        SuppressCommitted = 4
    }

    public enum StrongpointLeapfrogRole : byte
    {
        None = 0,
        HoldStrongpointOverwatch = 1,
        BoundToNextCrossing = 2
    }

    public enum WitnessedCasualtyReaction : byte
    {
        HoldOrders = 0,
        FlinchAndReplan = 1,
        HesitateAndSeekAlternateRoute = 2
    }

    /// <summary>
    /// Pure, engine-free policies for mission overrides, battle atmosphere classification,
    /// macro HQ directives, artillery safety gates, HQ map serialization/geometry, and instant-action selection.
    /// </summary>
    public static class CommandAndHqPolicy
    {
        public const int HqMapNetMaxSquads = 12;
        public const int HqMapNetMaxZones = 4;
        public const int HqMapNetMaxContacts = 3;
        public const byte HqMapMaxValidLeverCode = 10;

        public static float ComputeRelativeSpikeThreshold(float baselineDt, float minFloor, float spikeScale)
        {
            float safeBase = baselineDt > 0.004f ? baselineDt : 0.0167f;
            float scaled = safeBase * spikeScale;
            return scaled > minFloor ? scaled : minFloor;
        }

        public static float ComputeDesiredSeqUpdateHz(
            int aliveCount,
            int playerCount,
            float dt,
            float baselineDt,
            int targetFrameRate)
        {
            if (playerCount >= 4 || aliveCount <= 75)
                return 0f;

            if (playerCount > 1)
            {
                if (dt < 0.0115f)
                    return LogicMath.Min(115f, aliveCount * 1.10f);
                if (dt < 0.0185f)
                    return LogicMath.Min(85f, aliveCount * 0.78f);
                if (dt < 0.024f && (baselineDt <= 0.004f || dt <= baselineDt * 1.15f))
                    return LogicMath.Min(60f, aliveCount * 0.56f);
                if (targetFrameRate > 0 && targetFrameRate <= 45 &&
                    baselineDt > 0.020f && dt <= 0.0365f && dt <= baselineDt * 1.12f)
                    return LogicMath.Min(50f, aliveCount * 0.50f);
                return 0f;
            }

            if (dt < 0.0115f)
                return LogicMath.Min(135f, aliveCount * 1.25f);
            if (dt < 0.0185f)
                return LogicMath.Min(95f, aliveCount * 0.85f);
            if (dt < 0.024f && (baselineDt <= 0.004f || dt <= baselineDt * 1.15f))
                return LogicMath.Min(68f, aliveCount * 0.62f);
            if (targetFrameRate > 0 && targetFrameRate <= 45 &&
                baselineDt > 0.020f && dt <= 0.0365f && dt <= baselineDt * 1.12f)
                return LogicMath.Min(55f, aliveCount * 0.55f);
            return 0f;
        }

        /// <summary>
        /// Detects a single-core CPU-bound system running below ~80 FPS where each extra SequentialUpdate
        /// tick measurably eats frame budget (unlike a fast CPU idle-capped at 60 FPS VSync where per-tick
        /// cost remains ~0.08-0.14ms), and pauses extra background ticks to prevent a frame-rate spiral.
        /// Urgent close-range CQB wakes remain separately budgeted.
        /// </summary>
        public static bool ShouldPauseBackgroundExtraSeqTicks(
            float dt,
            float rollingTickMs,
            int targetFrameRate)
        {
            if (targetFrameRate > 0 && targetFrameRate <= 45)
                return rollingTickMs >= 0.45f;
            if (dt > 0.0145f && rollingTickMs >= 0.22f)
                return true;
            if (dt > 0.0125f && rollingTickMs >= 0.30f)
                return true;
            return false;
        }

        /// <summary>
        /// Updates the EWMA per-tick cost for extra SequentialUpdate passes while clamping single-frame
        /// GC/spawn outlier spikes so a fast 60 FPS VSync CPU does not falsely trip the slow-CPU pause.
        /// </summary>
        public static float UpdateRollingSeqTickMs(float prevMs, float sampleMs)
        {
            float clamped = sampleMs < 0f ? 0f : (sampleMs > 1.0f ? 1.0f : sampleMs);
            return prevMs <= 0f ? clamped : (prevMs * 0.88f + clamped * 0.12f);
        }

        /// <summary>
        /// Gently decays the rolling SequentialUpdate tick EWMA while background extra ticks are paused
        /// so a transient spike cannot permanently latch extra AI ticks OFF until scene reload.
        /// </summary>
        public static float DecayRollingSeqTickMsWhilePaused(float rollingMs, float dt)
        {
            if (rollingMs <= 0f)
                return 0f;
            if (dt <= 0f)
                return rollingMs;
            float clampedDt = dt > 0.10f ? 0.10f : dt;
            float decayed = rollingMs - (0.04f * clampedDt);
            return decayed > 0f ? decayed : 0f;
        }

        private static string StripJsonComments(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;
            var sb = new StringBuilder(raw.Length);
            bool inStr = false;
            bool esc = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"')
                {
                    inStr = true;
                    sb.Append(c);
                    continue;
                }
                if (c == '/' && i + 1 < raw.Length)
                {
                    char next = raw[i + 1];
                    if (next == '/')
                    {
                        i += 2;
                        while (i < raw.Length && raw[i] != '\n' && raw[i] != '\r')
                            i++;
                        i--;
                        continue;
                    }
                    if (next == '*')
                    {
                        i += 2;
                        while (i + 1 < raw.Length && !(raw[i] == '*' && raw[i + 1] == '/'))
                            i++;
                        i++;
                        continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string NormalizeJsonKey(string rawKey)
        {
            if (string.IsNullOrEmpty(rawKey))
                return string.Empty;
            var sb = new StringBuilder(rawKey.Length);
            for (int i = 0; i < rawKey.Length; i++)
            {
                char c = rawKey[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static bool TryParseJsonAtmosphere(string val, out BattleAtmosphereArchetype atmo)
        {
            atmo = BattleAtmosphereArchetype.None;
            if (string.IsNullOrWhiteSpace(val))
                return false;
            string s = val.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) &&
                num >= 0 && num <= (int)BattleAtmosphereArchetype.NightAirborneCoupDeMain)
            {
                atmo = (BattleAtmosphereArchetype)num;
                return true;
            }
            switch (NormalizeJsonKey(s))
            {
                case "none":
                case "default":
                    atmo = BattleAtmosphereArchetype.None;
                    return true;
                case "order227":
                case "order227notonestepback":
                    atmo = BattleAtmosphereArchetype.Order227NotOneStepBack;
                    return true;
                case "kessel":
                case "kesselencircledpocket":
                case "encircledpocket":
                    atmo = BattleAtmosphereArchetype.KesselEncircledPocket;
                    return true;
                case "urban":
                case "urbanfortress":
                    atmo = BattleAtmosphereArchetype.UrbanFortress;
                    return true;
                case "amphibious":
                case "amphibiousbeachhead":
                case "beachhead":
                    atmo = BattleAtmosphereArchetype.AmphibiousBeachhead;
                    return true;
                case "bastogne":
                case "siegeofbastogne":
                    atmo = BattleAtmosphereArchetype.SiegeOfBastogne;
                    return true;
                case "pacific":
                case "pacificbunker":
                case "pacificbunkerandnightgyokusai":
                    atmo = BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai;
                    return true;
                case "mountain":
                case "mountainridgegrind":
                case "ridge":
                    atmo = BattleAtmosphereArchetype.MountainRidgeGrind;
                    return true;
                case "blitzkrieg":
                case "blitzkriegschwerpunkt":
                case "schwerpunkt":
                    atmo = BattleAtmosphereArchetype.BlitzkriegSchwerpunkt;
                    return true;
                case "nightairborne":
                case "nightairbornecoupdemain":
                    atmo = BattleAtmosphereArchetype.NightAirborneCoupDeMain;
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryParseJsonBool(string rawVal, out bool bVal)
        {
            bVal = false;
            if (string.IsNullOrWhiteSpace(rawVal))
                return false;
            string t = rawVal.Trim();
            if (bool.TryParse(t, out bVal))
                return true;
            if (t == "1") { bVal = true; return true; }
            if (t == "0") { bVal = false; return true; }
            return false;
        }

        private static bool TryParseJsonFloat(string rawVal, out float fVal)
        {
            fVal = 0f;
            if (string.IsNullOrWhiteSpace(rawVal))
                return false;
            return float.TryParse(rawVal.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out fVal) &&
                   !float.IsNaN(fVal) && !float.IsInfinity(fVal);
        }

        public static MissionAiOverrides ParseMissionOverridesJson(string json, MissionAiOverrides? baseOverrides = null)
        {
            MissionAiOverrides ov = baseOverrides ?? MissionAiOverrides.Default;
            if (string.IsNullOrWhiteSpace(json))
                return ov;

            string clean = StripJsonComments(json);
            int idx = 0;
            int len = clean.Length;
            while (idx < len && char.IsWhiteSpace(clean[idx]))
                idx++;
            if (idx >= len || clean[idx] != '{')
                return ov;
            idx++;

            bool parsedAnyValidField = false;
            while (idx < len)
            {
                while (idx < len && (char.IsWhiteSpace(clean[idx]) || clean[idx] == ','))
                    idx++;
                if (idx >= len || clean[idx] == '}')
                    break;

                if (clean[idx] != '"')
                    return baseOverrides ?? MissionAiOverrides.Default;

                idx++;
                var keySb = new StringBuilder(32);
                while (idx < len)
                {
                    char kc = clean[idx++];
                    if (kc == '\\' && idx < len)
                    {
                        keySb.Append(clean[idx++]);
                        continue;
                    }
                    if (kc == '"')
                        break;
                    keySb.Append(kc);
                }

                while (idx < len && char.IsWhiteSpace(clean[idx]))
                    idx++;
                if (idx >= len || clean[idx] != ':')
                    return baseOverrides ?? MissionAiOverrides.Default;
                idx++;

                while (idx < len && char.IsWhiteSpace(clean[idx]))
                    idx++;
                if (idx >= len)
                    break;

                string rawVal;
                if (clean[idx] == '"')
                {
                    idx++;
                    var valSb = new StringBuilder(32);
                    while (idx < len)
                    {
                        char vc = clean[idx++];
                        if (vc == '\\' && idx < len)
                        {
                            valSb.Append(clean[idx++]);
                            continue;
                        }
                        if (vc == '"')
                            break;
                        valSb.Append(vc);
                    }
                    rawVal = valSb.ToString();
                }
                else
                {
                    int vStart = idx;
                    int depth = 0;
                    while (idx < len)
                    {
                        char vc = clean[idx];
                        if (vc == '{' || vc == '[') depth++;
                        else if ((vc == '}' || vc == ']') && depth > 0) depth--;
                        else if (depth == 0 && (vc == ',' || vc == '}')) break;
                        idx++;
                    }
                    rawVal = clean.Substring(vStart, idx - vStart).Trim();
                }

                switch (NormalizeJsonKey(keySb.ToString()))
                {
                    case "atmosphere":
                    case "atmosphereoverride":
                        parsedAnyValidField = true;
                        if (TryParseJsonAtmosphere(rawVal, out BattleAtmosphereArchetype atmo))
                        {
                            ov.HasAtmosphereOverride = true;
                            ov.AtmosphereOverride = atmo;
                        }
                        break;
                    case "noradiomanhqfallback":
                    case "noradiomanfallback":
                        if (TryParseJsonBool(rawVal, out bool nr))
                        {
                            ov.NoRadiomanHqFallback = nr;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "allowradiocommandnet":
                    case "radionet":
                        if (TryParseJsonBool(rawVal, out bool ar))
                        {
                            ov.AllowRadioCommandNet = ar;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "defenderfrontlinebias":
                    case "frontlinebias":
                        if (TryParseJsonFloat(rawVal, out float dfb))
                        {
                            ov.DefenderFrontlineBias = Math.Min(2.0f, Math.Max(0.5f, dfb));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "defendercounterpush":
                    case "counterpush":
                        if (TryParseJsonBool(rawVal, out bool dcp))
                        {
                            ov.DefenderCounterPush = dcp;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "invaderobjectiveguardratio":
                    case "objectiveguardratio":
                        if (TryParseJsonFloat(rawVal, out float iog))
                        {
                            ov.InvaderObjectiveGuardRatio = iog < 0f ? -1.0f : Math.Min(0.65f, Math.Max(0f, iog));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "invadercounterflank":
                    case "counterflank":
                        if (TryParseJsonBool(rawVal, out bool icf))
                        {
                            ov.InvaderCounterFlank = icf;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "flankratio":
                    case "flanking":
                        if (TryParseJsonFloat(rawVal, out float fr))
                        {
                            ov.FlankRatio = Math.Min(1.8f, Math.Max(0.4f, fr));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "aggression":
                        if (TryParseJsonFloat(rawVal, out float ag))
                        {
                            ov.Aggression = Math.Min(1.6f, Math.Max(0.5f, ag));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "coverdiscipline":
                    case "coverhold":
                        if (TryParseJsonFloat(rawVal, out float cd))
                        {
                            ov.CoverDiscipline = Math.Min(1.6f, Math.Max(0.5f, cd));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "tankstandoffmeters":
                    case "tankstandoff":
                        if (TryParseJsonFloat(rawVal, out float ts))
                        {
                            ov.TankStandoffMeters = ts <= 0f ? 0f : Math.Min(130.0f, Math.Max(45.0f, ts));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "artillerystandoffmeters":
                    case "artillerystandoff":
                    case "spastandoffmeters":
                        if (TryParseJsonFloat(rawVal, out float ars))
                        {
                            ov.ArtilleryStandoffMeters = ars <= 0f ? 0f : Math.Min(320.0f, Math.Max(110.0f, ars));
                            parsedAnyValidField = true;
                        }
                        break;
                }
            }

            if (parsedAnyValidField)
                ov.HasOverride = true;
            return ov;
        }

        public static BattleAtmosphereArchetype ResolveBattleAtmosphere(
            string mapLower,
            string locationLower,
            string invFac,
            string defFac,
            string invBatLower,
            string defBatLower,
            int year,
            bool isNightStart,
            bool isBeach,
            bool isUrban,
            bool isJungleAtoll,
            bool isSteepRidge)
        {
            mapLower ??= string.Empty;
            locationLower ??= string.Empty;
            invFac ??= string.Empty;
            defFac ??= string.Empty;
            invBatLower ??= string.Empty;
            defBatLower ??= string.Empty;

            if (locationLower.Contains("gumrak") ||
                locationLower.Contains("pocket") ||
                locationLower.Contains("noose") ||
                locationLower.Contains("kessel") ||
                locationLower.Contains("budapest has fallen") ||
                locationLower.Contains("encircl") ||
                locationLower.Contains("trapped") ||
                (mapLower.Contains("stalingrad") && year >= 1943 && defFac.StartsWith("Germany", StringComparison.OrdinalIgnoreCase)))
            {
                return BattleAtmosphereArchetype.KesselEncircledPocket;
            }

            if ((mapLower.Contains("stalingrad") ||
                 locationLower.Contains("volga") ||
                 locationLower.Contains("mamayev") ||
                 locationLower.Contains("red october") ||
                 locationLower.Contains("pavlov") ||
                 locationLower.Contains("univermag") ||
                 locationLower.Contains("barrikady") ||
                 locationLower.Contains("tractor") ||
                 locationLower.Contains("grain elevator")) &&
                (defFac.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase) ||
                 invFac.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase)))
            {
                return BattleAtmosphereArchetype.Order227NotOneStepBack;
            }

            if (locationLower.Contains("bastogne") ||
                locationLower.Contains("foy") ||
                locationLower.Contains("noville") ||
                locationLower.Contains("marvie") ||
                locationLower.Contains("nuts") ||
                ((mapLower.Contains("bulge") || mapLower.Contains("ardennes")) &&
                 (defBatLower.Contains("101") || defBatLower.Contains("airborne") || locationLower.Contains("siege"))))
            {
                return BattleAtmosphereArchetype.SiegeOfBastogne;
            }

            if (locationLower.Contains("pegasus") ||
                locationLower.Contains("sainte-m") ||
                locationLower.Contains("sainte m") ||
                locationLower.Contains("st mere") ||
                locationLower.Contains("advance by darkness") ||
                locationLower.Contains("airfield drop") ||
                locationLower.Contains("paradrop") ||
                locationLower.Contains("drop zone") ||
                (isNightStart && !isJungleAtoll &&
                 (invBatLower.Contains("airborne") ||
                  invBatLower.Contains("parachut") ||
                  invBatLower.Contains("fallschirm") ||
                  invBatLower.Contains("glider"))))
            {
                return BattleAtmosphereArchetype.NightAirborneCoupDeMain;
            }

            bool hasJapan = defFac.StartsWith("Japan", StringComparison.OrdinalIgnoreCase) ||
                            invFac.StartsWith("Japan", StringComparison.OrdinalIgnoreCase);
            bool pacificIsland = isJungleAtoll ||
                                 mapLower.Contains("kwajalein") ||
                                 mapLower.Contains("makin") ||
                                 mapLower.Contains("roinamur") ||
                                 mapLower.Contains("iwo") ||
                                 locationLower.Contains("iwo") ||
                                 locationLower.Contains("suribachi") ||
                                 locationLower.Contains("motoyama") ||
                                 locationLower.Contains("blackest sands") ||
                                 locationLower.Contains("hill 362");
            if (pacificIsland && hasJapan &&
                (isNightStart ||
                 locationLower.Contains("midnight") ||
                 locationLower.Contains("last of") ||
                 locationLower.Contains("bunker") ||
                 locationLower.Contains("pillbox")))
            {
                return BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai;
            }

            if (locationLower.Contains("omaha") ||
                locationLower.Contains("utah") ||
                locationLower.Contains("gold") ||
                locationLower.Contains("juno") ||
                locationLower.Contains("sword") ||
                (locationLower.Contains("pointe du hoc") && !locationLower.Contains("counterattack")) ||
                locationLower.Contains("beach") ||
                locationLower.Contains("landing") ||
                locationLower.Contains("amphib") ||
                locationLower.Contains("shore") ||
                locationLower.Contains("anzio") ||
                locationLower.Contains("d-day") ||
                locationLower.Contains("blackest sands") ||
                (isBeach &&
                 (locationLower.Contains("red 1") ||
                  (locationLower.Contains("red 2") && !locationLower.Contains("easy red 2")) ||
                  locationLower.Contains("blue 1") ||
                  locationLower.Contains("invasion") ||
                  locationLower.Contains("harbor") ||
                  locationLower.Contains("harbour"))))
            {
                return BattleAtmosphereArchetype.AmphibiousBeachhead;
            }

            if (pacificIsland && hasJapan)
            {
                return BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai;
            }

            if ((locationLower.Contains("cassino") && !locationLower.Contains("streets") && !locationLower.Contains("town")) ||
                locationLower.Contains("snakeshead") ||
                locationLower.Contains("castle hill") ||
                locationLower.Contains("takrouna") ||
                locationLower.Contains("longstop") ||
                locationLower.Contains("monte") ||
                locationLower.Contains("ridge") ||
                locationLower.Contains("summit") ||
                locationLower.Contains("monastery") ||
                locationLower.Contains("abbey") ||
                (isSteepRidge && !isUrban))
            {
                return BattleAtmosphereArchetype.MountainRidgeGrind;
            }

            bool isGermanInvader = invFac.StartsWith("Germany", StringComparison.OrdinalIgnoreCase);
            if (mapLower.Contains("stonne") ||
                (mapLower.Contains("balaton") && isGermanInvader) ||
                locationLower.Contains("sedan") ||
                locationLower.Contains("stonne") ||
                locationLower.Contains("kasserine") ||
                locationLower.Contains("sidi-bou-zid") ||
                locationLower.Contains("sidi bou zid") ||
                locationLower.Contains("frühlingswind") ||
                locationLower.Contains("fruhlingswind") ||
                locationLower.Contains("wiking") ||
                locationLower.Contains("blitz") ||
                locationLower.Contains("spearhead") ||
                locationLower.Contains("breakthrough"))
            {
                return BattleAtmosphereArchetype.BlitzkriegSchwerpunkt;
            }

            if (isUrban ||
                locationLower.Contains("sihang") ||
                locationLower.Contains("warehouse") ||
                locationLower.Contains("guanghua") ||
                locationLower.Contains("house to house") ||
                locationLower.Contains("house-to-house") ||
                locationLower.Contains("streets") ||
                locationLower.Contains("block by block") ||
                locationLower.Contains("factory") ||
                locationLower.Contains("citadel") ||
                locationLower.Contains("fortress"))
            {
                return BattleAtmosphereArchetype.UrbanFortress;
            }

            return BattleAtmosphereArchetype.None;
        }

        public static string GetBattleAtmosphereDispatchText(BattleAtmosphereArchetype arch)
        {
            switch (arch)
            {
                case BattleAtmosphereArchetype.Order227NotOneStepBack:
                    return "[HQ Dispatch] ORDER NO. 227: 'Not one step back!' - Soviet squads hold firm around officers; storm-group CQB active.";
                case BattleAtmosphereArchetype.KesselEncircledPocket:
                    return "[HQ Dispatch] ENCIRCLED POCKET: Supply lines severed - defenders scavenge aggressively and hold fortified strongpoints.";
                case BattleAtmosphereArchetype.UrbanFortress:
                    return "[HQ Dispatch] URBAN FORTRESS: House-to-house doctrine - heavy grenade clearing and dogged strongpoint defense.";
                case BattleAtmosphereArchetype.AmphibiousBeachhead:
                    return "[HQ Dispatch] AMPHIBIOUS ASSAULT: Push off the beach under smoke - coastal strongpoints heavily manned.";
                case BattleAtmosphereArchetype.SiegeOfBastogne:
                    return "[HQ Dispatch] SIEGE OF BASTOGNE ('NUTS!'): Perimeter hold - defenders dig in tight with heightened squad cohesion.";
                case BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai:
                    return "[HQ Dispatch] ISLAND GARRISON: Defenders dug deep into bunkers - stay alert for close-quarters night counterattacks.";
                case BattleAtmosphereArchetype.MountainRidgeGrind:
                    return "[HQ Dispatch] RIDGE ASSAULT: Uphill fire lanes covered - smoke screens and fire-base suppression emphasized.";
                case BattleAtmosphereArchetype.BlitzkriegSchwerpunkt:
                    return "[HQ Dispatch] SCHWERPUNKT: Rapid armored spearhead - attackers press aggressive breakthroughs; AT strongpoints on alert.";
                case BattleAtmosphereArchetype.NightAirborneCoupDeMain:
                    return "[HQ Dispatch] NIGHT AIRBORNE OP: Low visibility - autonomous small-unit flanking and close-quarters shock active.";
                default:
                    return string.Empty;
            }
        }

        public static string GetBattleAtmosphereTheaterLabel(BattleAtmosphereArchetype atmo)
        {
            switch (atmo)
            {
                case BattleAtmosphereArchetype.Order227NotOneStepBack: return "Order No. 227";
                case BattleAtmosphereArchetype.KesselEncircledPocket: return "Kessel Pocket";
                case BattleAtmosphereArchetype.UrbanFortress: return "Urban Fortress";
                case BattleAtmosphereArchetype.AmphibiousBeachhead: return "Beachhead";
                case BattleAtmosphereArchetype.SiegeOfBastogne: return "Bastogne";
                case BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai: return "Island Garrison";
                case BattleAtmosphereArchetype.MountainRidgeGrind: return "Mountain Ridge";
                case BattleAtmosphereArchetype.BlitzkriegSchwerpunkt: return "Armored Spearhead";
                case BattleAtmosphereArchetype.NightAirborneCoupDeMain: return "Night Airborne";
                default: return "Standard";
            }
        }

        public static string GetFactionDoctrineShortLabel(string factionId, bool isLateWarPacificJapanDef = false)
        {
            if (string.IsNullOrWhiteSpace(factionId))
                return string.Empty;

            string f = factionId.Trim();
            if (f.StartsWith("UnitedStates", StringComparison.OrdinalIgnoreCase) || f.StartsWith("USA", StringComparison.OrdinalIgnoreCase))
                return "US Firepower";
            if (f.StartsWith("Germany", StringComparison.OrdinalIgnoreCase))
                return "Wehrmacht Schwerpunkt";
            if (f.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase) || f.StartsWith("Soviet", StringComparison.OrdinalIgnoreCase))
                return "Red Army Deep Battle";
            if (f.StartsWith("England", StringComparison.OrdinalIgnoreCase) || f.StartsWith("UnitedKingdom", StringComparison.OrdinalIgnoreCase) || f.StartsWith("Britain", StringComparison.OrdinalIgnoreCase) || f.StartsWith("UK", StringComparison.OrdinalIgnoreCase))
                return "British Combined Push";
            if (f.StartsWith("Japan", StringComparison.OrdinalIgnoreCase))
                return isLateWarPacificJapanDef ? "IJA Defense-in-Depth" : "IJA Infiltration";
            if (f.StartsWith("France", StringComparison.OrdinalIgnoreCase))
                return "French Methodical";
            if (f.StartsWith("Italy", StringComparison.OrdinalIgnoreCase))
                return "Italian Emplacement";
            if (f.StartsWith("Canada", StringComparison.OrdinalIgnoreCase))
                return "Canadian Assault";
            if (f.StartsWith("Australia", StringComparison.OrdinalIgnoreCase))
                return "Australian Flanking";
            if (f.StartsWith("NewZealand", StringComparison.OrdinalIgnoreCase))
                return "NZ Shock";
            if (f.StartsWith("India", StringComparison.OrdinalIgnoreCase))
                return "Indian Fire-Base";
            if (f.StartsWith("Gurkha", StringComparison.OrdinalIgnoreCase))
                return "Gurkha CQB";
            if (f.StartsWith("Poland", StringComparison.OrdinalIgnoreCase))
                return "Polish Mobile Defense";
            if (f.StartsWith("Finland", StringComparison.OrdinalIgnoreCase))
                return "Finnish Motti";
            if (f.StartsWith("China", StringComparison.OrdinalIgnoreCase))
                return "NRA Ambush";
            if (f.StartsWith("Greece", StringComparison.OrdinalIgnoreCase))
                return "Greek Mountain Hold";
            if (f.StartsWith("Romania", StringComparison.OrdinalIgnoreCase))
                return "Romanian Defense";
            if (f.StartsWith("Hungary", StringComparison.OrdinalIgnoreCase))
                return "Hungarian Defense";
            if (f.StartsWith("Mongolia", StringComparison.OrdinalIgnoreCase))
                return "Mongolian Steppe";
            if (f.StartsWith("Manchukuo", StringComparison.OrdinalIgnoreCase))
                return "Manchukuo Guard";
            return "Combined Arms";
        }

        public static string FormatHqCardHeaderLine(string signalTag, string factionDoctrineLabel, BattleAtmosphereArchetype atmo)
        {
            bool hasDoc = !string.IsNullOrEmpty(factionDoctrineLabel);
            if (atmo != BattleAtmosphereArchetype.None)
            {
                string theaterLabel = GetBattleAtmosphereTheaterLabel(atmo);
                return hasDoc
                    ? $"HQ RADIO NET  \u2022  {signalTag}  \u2022  {factionDoctrineLabel} | Theater: {theaterLabel}"
                    : $"HQ RADIO NET  \u2022  {signalTag}  \u2022  Theater: {theaterLabel}";
            }
            return hasDoc
                ? $"HQ RADIO NET  \u2022  {signalTag}  \u2022  {factionDoctrineLabel}"
                : $"HQ RADIO NET  \u2022  {signalTag}  \u2022  Theater: Standard";
        }

        public static float ComputeDefenderFrontlineExposureScore(
            float distToEnemyFrontSq,
            float closestEnemySq,
            float captureUrgency,
            float defenderFrontlineBias)
        {
            float frontBias = LogicMath.Clamp(defenderFrontlineBias, 0.5f, 2.0f);
            float weightedFrontSq = distToEnemyFrontSq / frontBias;
            float score = LogicMath.Min(weightedFrontSq, closestEnemySq * 1.15f);
            if (captureUrgency > 0.05f)
            {
                float clampU = LogicMath.Clamp01(captureUrgency);
                float capVirtualDistSq = LogicMath.Lerp(45.0f * 45.0f, 6.0f * 6.0f, clampU);
                score = LogicMath.Min(score * LogicMath.Lerp(0.30f, 0.05f, clampU), capVirtualDistSq);
            }
            return score;
        }

        public static bool EvaluateDefensiveLineBreach(
            float lineMidX,
            float lineMidZ,
            float faceDirX,
            float faceDirZ,
            float halfWidth,
            float enemyX,
            float enemyZ,
            bool anchorObjectiveLost,
            float maxAnchorCapDrain)
        {
            if (anchorObjectiveLost || maxAnchorCapDrain >= 0.55f)
                return true;

            float faceLenSq = faceDirX * faceDirX + faceDirZ * faceDirZ;
            if (faceLenSq < 0.01f)
                return false;

            float inv = 1.0f / LogicMath.Sqrt(faceLenSq);
            float fx = faceDirX * inv;
            float fz = faceDirZ * inv;
            float dx = enemyX - lineMidX;
            float dz = enemyZ - lineMidZ;
            float signedFwd = dx * fx + dz * fz;
            if (signedFwd > -18.0f)
                return false;

            float latAbs = LogicMath.Abs(dx * (-fz) + dz * fx);
            return latAbs <= LogicMath.Max(45.0f, halfWidth) + 25.0f;
        }

        public static bool IsPointNearOrPastFrontLine(
            float lineX0,
            float lineZ0,
            float lineX1,
            float lineZ1,
            float towardEnemyDirX,
            float towardEnemyDirZ,
            float px,
            float pz,
            float alertBandMeters)
        {
            float sx = lineX1 - lineX0;
            float sz = lineZ1 - lineZ0;
            float segLenSq = sx * sx + sz * sz;
            float dirLenSq = towardEnemyDirX * towardEnemyDirX + towardEnemyDirZ * towardEnemyDirZ;
            if (segLenSq < 25.0f || dirLenSq < 0.01f)
                return false;

            float dirInv = 1.0f / LogicMath.Sqrt(dirLenSq);
            float nx = towardEnemyDirX * dirInv;
            float nz = towardEnemyDirZ * dirInv;
            float midX = (lineX0 + lineX1) * 0.5f;
            float midZ = (lineZ0 + lineZ1) * 0.5f;
            float dx = px - midX;
            float dz = pz - midZ;
            float signedTowardEnemy = dx * nx + dz * nz;
            if (signedTowardEnemy < -LogicMath.Max(5.0f, alertBandMeters))
                return false;

            float segInv = 1.0f / LogicMath.Sqrt(segLenSq);
            float tx = sx * segInv;
            float tz = sz * segInv;
            float latDist = LogicMath.Abs(dx * tx + dz * tz);
            return latDist <= (LogicMath.Sqrt(segLenSq) * 0.5f + 45.0f);
        }

        public static CoordinatedCounterattackAction EvaluateCoordinatedCounterattackStaging(
            bool objectiveKnownDefended,
            bool hasInboundReinforcementEnRoute,
            float distToObjective,
            float reinforcementGapMeters,
            bool isAlreadyStaging,
            float now,
            float stageUntil,
            bool urgentOrOvertime,
            bool freshlyLostObjective = false)
        {
            if (urgentOrOvertime || freshlyLostObjective)
                return isAlreadyStaging ? CoordinatedCounterattackAction.ReleaseLaunch : CoordinatedCounterattackAction.DirectPush;

            if (isAlreadyStaging)
            {
                if (!objectiveKnownDefended ||
                    now >= stageUntil ||
                    !hasInboundReinforcementEnRoute ||
                    reinforcementGapMeters <= 50.0f ||
                    distToObjective <= 62.0f)
                {
                    return CoordinatedCounterattackAction.ReleaseLaunch;
                }
                return CoordinatedCounterattackAction.StageForReinforcements;
            }

            if (!objectiveKnownDefended)
                return CoordinatedCounterattackAction.DirectPush;

            if (hasInboundReinforcementEnRoute &&
                distToObjective >= 68.0f &&
                distToObjective <= 135.0f &&
                reinforcementGapMeters > 50.0f &&
                reinforcementGapMeters <= 170.0f)
            {
                return CoordinatedCounterattackAction.StageForReinforcements;
            }

            return CoordinatedCounterattackAction.DirectPush;
        }

        public static float ComputeCounterattackStageDurationSeconds(bool freshlyLostObjective)
        {
            return freshlyLostObjective ? 0f : 8.0f;
        }

        public static bool ShouldReleaseStaleSectorCoverLocks(
            bool taskChanged,
            bool hasHumanPlayerInSquad,
            bool explicitReleaseRequested)
        {
            return !hasHumanPlayerInSquad && (taskChanged || explicitReleaseRequested);
        }

        public static bool EvaluateStagedCounterattackReassessment(
            bool isConnectedToRadioNet,
            bool supportStillAssignedToTarget,
            int supportAliveCount,
            int supportInitialAlive,
            bool supportRecalledToGarrison,
            float now,
            float stageUntil)
        {
            if (now >= stageUntil)
                return true;
            if (!isConnectedToRadioNet)
                return false;
            if (!supportStillAssignedToTarget || supportRecalledToGarrison)
                return true;
            if (supportAliveCount <= 2)
                return true;
            if (supportInitialAlive >= 4 && supportAliveCount * 2 <= supportInitialAlive)
                return true;
            return false;
        }

        public static bool ShouldKeepLastTwoSquadsRoleSticky(
            int eligibleSquadCount,
            bool candAlreadyGarrisoningTarget,
            float currentGarrisonDistSq,
            float challengerDistSq)
        {
            if (eligibleSquadCount > 2 || !candAlreadyGarrisoningTarget)
                return false;
            return !(challengerDistSq < 18.0f * 18.0f && currentGarrisonDistSq > 110.0f * 110.0f);
        }

        public static bool IsTaskPtrRetiredFromPhase(
            IntPtr taskPtr,
            IntPtr[] activeTaskPtrs,
            int activeCount)
        {
            if (taskPtr == IntPtr.Zero || activeTaskPtrs == null || activeCount <= 0)
                return true;
            for (int i = 0; i < activeCount; i++)
            {
                if (activeTaskPtrs[i] == taskPtr)
                    return false;
            }
            return true;
        }

        public static bool IsSquadUnavailableForHqReinforcement(
            bool fullySpawned,
            bool anyMemberInTransportOrTransition,
            bool leaderCannotGiveOrdersOrMove,
            bool hasScriptedHoldFire,
            bool isPlayerSquad,
            bool isVehicleCrew)
        {
            return !fullySpawned ||
                   anyMemberInTransportOrTransition ||
                   leaderCannotGiveOrdersOrMove ||
                   hasScriptedHoldFire ||
                   isPlayerSquad ||
                   isVehicleCrew;
        }

        public static bool ShouldUseAllLostRallyFocus(
            int heldObjectivesCount,
            int unheldObjectivesCount,
            int eligibleAiSquadCount,
            bool enabled,
            bool isDefenderFaction = true,
            bool hasAnyScriptedObjective = true,
            bool allUnheldScriptedNeutral = false)
        {
            if (!enabled ||
                heldObjectivesCount != 0 ||
                unheldObjectivesCount < 2 ||
                eligibleAiSquadCount < 2)
            {
                return false;
            }

            if (isDefenderFaction)
                return true;

            // Classic Operation invaders (MissionTaskConquerArea) naturally start every phase with 0 held flags:
            // spread across all open objectives instead of funneling every squad onto Point A.
            if (!hasAnyScriptedObjective)
                return false;

            // Dynamic Conquest / Push the Frontline (MissionObjectiveScripted): only rally when
            // enemies hold/contest the flags (not during the neutral opening rush).
            return !allUnheldScriptedNeutral;
        }

        public static bool ShouldAllowMacroTaskAssignment(bool isSquadRetreating)
        {
            return !isSquadRetreating;
        }

        public static PlayerHqOrderPostDecision EvaluatePlayerHqOrderPostGate(
            float now,
            bool hasActivePending,
            PendingHqOrderKind activeKind,
            bool activeIsUrgentDefend,
            bool sameTarget,
            PendingHqOrderKind incomingKind,
            bool isUrgentDefend,
            float nextNormalAllowedTime,
            float nextUrgentAllowedTime,
            float taskCommittedUntil)
        {
            if (hasActivePending && activeKind == incomingKind && sameTarget)
                return PlayerHqOrderPostDecision.RefreshSameTarget;

            if (hasActivePending)
            {
                if (isUrgentDefend &&
                    incomingKind == PendingHqOrderKind.ObjectiveTask &&
                    !activeIsUrgentDefend &&
                    now >= nextUrgentAllowedTime)
                {
                    return PlayerHqOrderPostDecision.AllowNew;
                }
                return PlayerHqOrderPostDecision.SuppressActiveOrder;
            }

            if (isUrgentDefend)
            {
                return now < nextUrgentAllowedTime
                    ? PlayerHqOrderPostDecision.SuppressCooldown
                    : PlayerHqOrderPostDecision.AllowNew;
            }

            if (now < nextNormalAllowedTime)
                return PlayerHqOrderPostDecision.SuppressCooldown;

            if (now < taskCommittedUntil)
                return PlayerHqOrderPostDecision.SuppressCommitted;

            return PlayerHqOrderPostDecision.AllowNew;
        }

        public static void ComputeProjectedArtilleryTarget(
            float callerX,
            float callerY,
            float callerZ,
            float enemyX,
            float enemyY,
            float enemyZ,
            out float outX,
            out float outY,
            out float outZ)
        {
            float dx = enemyX - callerX;
            float dy = enemyY - callerY;
            float dz = enemyZ - callerZ;
            float d = LogicMath.Sqrt(dx * dx + dy * dy + dz * dz);
            if (d > 30.0f && d < 70.0f)
            {
                outX = enemyX + dx * 1.8f;
                outY = enemyY + dy * 1.8f;
                outZ = enemyZ + dz * 1.8f;
                return;
            }
            outX = enemyX;
            outY = enemyY;
            outZ = enemyZ;
        }

        public static bool EvaluateAiExplosiveArtilleryGate(
            bool isHumanSquad,
            bool isExplosiveArtillery,
            float now,
            float lastSideArtyTime,
            float factionCooldownSec,
            bool isDangerClose,
            bool meetsTargetValueGate)
        {
            if (isHumanSquad || !isExplosiveArtillery)
                return true;
            if (factionCooldownSec > 0f && lastSideArtyTime > 0f && (now - lastSideArtyTime) < factionCooldownSec)
                return false;
            if (isDangerClose || !meetsTargetValueGate)
                return false;
            return true;
        }

        public static bool EvaluateAiSmokeArtilleryGate(
            bool isHumanSquad,
            bool isSmokeArtillery,
            float now,
            float lastSideSmokeTime,
            float smokeCooldownSec,
            bool tier3WantsExplosiveHe,
            bool heReadyForHighValueTarget,
            bool smokeAlreadyActiveNearTarget)
        {
            if (isHumanSquad || !isSmokeArtillery)
                return true;
            if (smokeAlreadyActiveNearTarget)
                return false;
            if (smokeCooldownSec > 0f && lastSideSmokeTime > 0f && (now - lastSideSmokeTime) < smokeCooldownSec)
                return false;
            if (tier3WantsExplosiveHe && heReadyForHighValueTarget)
                return false;
            return true;
        }

        public enum DefenderTankSupportDecision : byte
        {
            AllowUnchanged = 0,
            ClampToDefensiveLine = 1,
            RejectTooFar = 2
        }

        /// <summary>
        /// Prevents asymmetric defender AI squad leaders from dropping RadioRequest.tankSupport
        /// deep inside invader lines (which vanilla AnswerRadioRequest turns into MissionTaskClearArea
        /// for friendly armor). Medium-range threats (&lt;= maxThreatDistMeters) are pulled back onto
        /// the defended perimeter so tanks still mobilize safely; distant threats (&gt; maxThreatDistMeters)
        /// are rejected so artillery handles distant scouts instead.
        /// </summary>
        public static DefenderTankSupportDecision EvaluateDefenderTankSupportPlacement(
            bool isHumanSquad,
            bool isAsymmetricDefender,
            bool hasObjectiveTask,
            bool isDefendingHeldObjective,
            float anchorX,
            float anchorZ,
            float anchorRadius,
            float reqX,
            float reqZ,
            out float outX,
            out float outZ,
            float allowMarginMeters = 20.0f,
            float clampMarginMeters = 10.0f,
            float maxThreatDistMeters = 150.0f)
        {
            outX = reqX;
            outZ = reqZ;

            if (isHumanSquad || !isAsymmetricDefender)
                return DefenderTankSupportDecision.AllowUnchanged;

            // Exempt defender counterattacks retaking a lost/enemy-held objective.
            if (hasObjectiveTask && !isDefendingHeldObjective)
                return DefenderTankSupportDecision.AllowUnchanged;

            float effRadius = LogicMath.Clamp(anchorRadius, 14.0f, 45.0f);
            float allowDist = effRadius + LogicMath.Max(0f, allowMarginMeters);
            float clampDist = effRadius + LogicMath.Max(0f, clampMarginMeters);
            if (clampDist > allowDist)
                clampDist = allowDist;
            float maxDist = LogicMath.Max(allowDist, maxThreatDistMeters);

            float dx = reqX - anchorX;
            float dz = reqZ - anchorZ;
            float distSq = dx * dx + dz * dz;
            if (distSq <= allowDist * allowDist)
                return DefenderTankSupportDecision.AllowUnchanged;

            if (distSq > maxDist * maxDist)
                return DefenderTankSupportDecision.RejectTooFar;

            float dist = LogicMath.Sqrt(distSq);
            if (dist <= 1e-4f)
                return DefenderTankSupportDecision.AllowUnchanged;

            float scale = clampDist / dist;
            outX = anchorX + dx * scale;
            outZ = anchorZ + dz * scale;
            return DefenderTankSupportDecision.ClampToDefensiveLine;
        }

        public static bool ShouldRetainFriendlyBarrageZone(
            float now,
            float radioRequestEnd,
            bool isActiveOrWaiting,
            float graceTailSec = 8.0f)
        {
            return isActiveOrWaiting || (radioRequestEnd > 0f && now < radioRequestEnd + graceTailSec);
        }

        public static bool ShouldRetainFriendlyBarrageGraceTail(
            float now,
            bool wasConfirmed,
            bool hadLiveBattery,
            float graceExpiresAt)
        {
            return wasConfirmed && hadLiveBattery && graceExpiresAt > 0f && now < graceExpiresAt;
        }

        public static bool ShouldWarnPlayerOfFriendlyArtillery(
            bool warningsEnabled,
            bool isConfirmed,
            bool hasLiveBattery,
            bool isWithinHorizontalRadius,
            float verticalDeltaMeters,
            bool radioNetEnabled,
            bool playerHasRadioOrRelayLink,
            bool isOwnSquadStrike,
            float maxVerticalDeltaMeters = 35.0f)
        {
            if (!warningsEnabled || !isConfirmed || !hasLiveBattery || !isWithinHorizontalRadius)
                return false;
            if (LogicMath.Abs(verticalDeltaMeters) > maxVerticalDeltaMeters)
                return false;
            if (radioNetEnabled && !playerHasRadioOrRelayLink && !isOwnSquadStrike)
                return false;
            return true;
        }

        public static bool DoesAdvanceSegmentIntersectBarrage(
            float startX,
            float startY,
            float startZ,
            float destX,
            float destZ,
            float barrageX,
            float barrageY,
            float barrageZ,
            float barrageRadius,
            float maxLookaheadMeters = 65.0f)
        {
            if (LogicMath.Abs(startY - barrageY) > 35.0f)
                return false;

            float radSq = barrageRadius * barrageRadius;
            float sdx = startX - barrageX;
            float sdz = startZ - barrageZ;
            if (sdx * sdx + sdz * sdz <= radSq)
                return true;

            float vx = destX - startX;
            float vz = destZ - startZ;
            float lenSq = vx * vx + vz * vz;
            if (lenSq < 0.25f)
                return false;

            float len = LogicMath.Sqrt(lenSq);
            float dx = vx / len;
            float dz = vz / len;
            float lookahead = LogicMath.Min(len, maxLookaheadMeters);
            float toCx = barrageX - startX;
            float toCz = barrageZ - startZ;
            float proj = toCx * dx + toCz * dz;
            if (proj <= 0f)
                return false;

            float t = LogicMath.Clamp(proj, 0f, lookahead);
            float cx = startX + dx * t - barrageX;
            float cz = startZ + dz * t - barrageZ;
            return (cx * cx + cz * cz) <= radSq;
        }

        // External compat: reflected by ER2.ReduxMinimap >= 0.6.9 (do not rename or alter signature).
        public static string CleanHqCallsign(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "SQ";

            string s = raw.Trim();
            string[] suffixes = { " Squad", " Platoon", " Section", " Team" };
            for (int i = 0; i < suffixes.Length; i++)
            {
                if (s.Length > suffixes[i].Length && s.EndsWith(suffixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - suffixes[i].Length).TrimEnd();
                    break;
                }
            }

            if (s.Length == 0)
                return "SQ";
            return s.Length > 10 ? s.Substring(0, 10) : s;
        }

        public static string SerializeHqSnapshotPayload(in HqMapNetSnapshot snap, StringBuilder reusableSb = null)
        {
            StringBuilder sb = reusableSb ?? new StringBuilder(512);
            sb.Length = 0;
            int count = snap.Squads != null ? Math.Min(snap.SquadCount, Math.Min(snap.Squads.Length, HqMapNetMaxSquads)) : 0;
            sb.Append("v1|")
              .Append(snap.SideIdx)
              .Append('|')
              .Append((int)snap.ActiveLeverCode)
              .Append('|')
              .Append(count)
              .Append('|');

            for (int i = 0; i < count; i++)
            {
                ref readonly HqMapNetSquadEntry e = ref snap.Squads[i];
                if (i > 0)
                    sb.Append(';');

                string cs = string.IsNullOrEmpty(e.Callsign) ? "?" : e.Callsign;
                for (int c = 0; c < cs.Length; c++)
                {
                    char ch = cs[c];
                    sb.Append((ch == '|' || ch == ',' || ch == ';') ? ' ' : ch);
                }

                sb.Append(',')
                  .Append((int)e.Role)
                  .Append(',')
                  .Append(LogicMath.RoundToInt(e.X).ToString(CultureInfo.InvariantCulture))
                  .Append(',')
                  .Append(LogicMath.RoundToInt(e.Z).ToString(CultureInfo.InvariantCulture))
                  .Append(',')
                  .Append(LogicMath.RoundToInt(e.TargetX).ToString(CultureInfo.InvariantCulture))
                  .Append(',')
                  .Append(LogicMath.RoundToInt(e.TargetZ).ToString(CultureInfo.InvariantCulture));
                if (e.IsPinned)
                    sb.Append(",1");
            }

            int zCount = snap.Zones != null ? Math.Min(snap.ZoneCount, Math.Min(snap.Zones.Length, HqMapNetMaxZones)) : 0;
            int cCount = snap.Contacts != null ? Math.Min(snap.ContactCount, Math.Min(snap.Contacts.Length, HqMapNetMaxContacts)) : 0;
            if (snap.HasFrontLine || zCount > 0 || cCount > 0 || snap.HasDefLine)
            {
                sb.Append('|');
                if (snap.HasFrontLine)
                {
                    sb.Append(LogicMath.RoundToInt(snap.FrontX0).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.FrontZ0).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.FrontX1).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.FrontZ1).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.FrontDirX * 100f).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.FrontDirZ * 100f).ToString(CultureInfo.InvariantCulture));
                }

                sb.Append('|');
                for (int i = 0; i < zCount; i++)
                {
                    ref readonly HqMapZoneEntry z = ref snap.Zones[i];
                    if (i > 0)
                        sb.Append(';');
                    sb.Append((int)z.Kind).Append(',')
                      .Append(LogicMath.RoundToInt(z.X).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(z.Z).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(z.Radius).ToString(CultureInfo.InvariantCulture));
                }

                sb.Append('|');
                for (int i = 0; i < cCount; i++)
                {
                    ref readonly HqMapContactEntry ct = ref snap.Contacts[i];
                    if (i > 0)
                        sb.Append(';');
                    sb.Append(LogicMath.RoundToInt(ct.X).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(ct.Z).ToString(CultureInfo.InvariantCulture));
                }

                if (snap.HasDefLine)
                {
                    sb.Append('|')
                      .Append(LogicMath.RoundToInt(snap.DefX0).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.DefZ0).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.DefX1).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.DefZ1).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.DefDirX * 100f).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(LogicMath.RoundToInt(snap.DefDirZ * 100f).ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(snap.DefBreached ? '1' : '0');
                }
            }
            return sb.ToString();
        }

        public static bool TryParseHqSnapshotPayload(string raw, out HqMapNetSnapshot snap)
        {
            snap = default;
            if (string.IsNullOrEmpty(raw) || !raw.StartsWith("v1|", StringComparison.Ordinal))
                return false;

            string[] header = raw.Split('|');
            if (header.Length < 5)
                return false;

            if (!int.TryParse(header[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sideIdx) ||
                !int.TryParse(header[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int leverInt) ||
                !int.TryParse(header[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int declaredCount))
            {
                return false;
            }

            snap.SideIdx = sideIdx;
            snap.ActiveLeverCode = (leverInt >= 0 && leverInt <= HqMapMaxValidLeverCode)
                ? (byte)leverInt
                : (byte)0;
            snap.Squads = new HqMapNetSquadEntry[HqMapNetMaxSquads];
            snap.Zones = new HqMapZoneEntry[HqMapNetMaxZones];
            snap.Contacts = new HqMapContactEntry[HqMapNetMaxContacts];

            int parsedCount = 0;
            string body = header[4];
            if (!string.IsNullOrEmpty(body) && declaredCount > 0)
            {
                string[] rows = body.Split(';');
                int limit = Math.Min(rows.Length, Math.Min(declaredCount, HqMapNetMaxSquads));
                for (int i = 0; i < limit; i++)
                {
                    string[] cols = rows[i].Split(',');
                    if (cols.Length < 6)
                        continue;
                    if (!int.TryParse(cols[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int roleInt) ||
                        !float.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                        !float.TryParse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
                        !float.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float tx) ||
                        !float.TryParse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float tz))
                    {
                        continue;
                    }

                    snap.Squads[parsedCount++] = new HqMapNetSquadEntry
                    {
                        Callsign = CleanHqCallsign(cols[0]),
                        Role = (roleInt >= 0 && roleInt <= (int)HqMapNetRoleCode.Withdraw)
                            ? (HqMapNetRoleCode)(byte)roleInt
                            : HqMapNetRoleCode.Advance,
                        X = x,
                        Z = z,
                        TargetX = tx,
                        TargetZ = tz,
                        IsPinned = cols.Length >= 7 && cols[6] == "1"
                    };
                }
            }

            if (header.Length > 5 && !string.IsNullOrEmpty(header[5]))
            {
                string[] fc = header[5].Split(',');
                if (fc.Length >= 6 &&
                    float.TryParse(fc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float fx0) &&
                    float.TryParse(fc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float fz0) &&
                    float.TryParse(fc[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float fx1) &&
                    float.TryParse(fc[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float fz1) &&
                    float.TryParse(fc[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx100) &&
                    float.TryParse(fc[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz100))
                {
                    snap.HasFrontLine = true;
                    snap.FrontX0 = fx0;
                    snap.FrontZ0 = fz0;
                    snap.FrontX1 = fx1;
                    snap.FrontZ1 = fz1;
                    snap.FrontDirX = dx100 * 0.01f;
                    snap.FrontDirZ = dz100 * 0.01f;
                }
            }

            if (header.Length > 6 && !string.IsNullOrEmpty(header[6]))
            {
                string[] zRows = header[6].Split(';');
                int zLim = Math.Min(zRows.Length, HqMapNetMaxZones);
                for (int i = 0; i < zLim; i++)
                {
                    string[] zc = zRows[i].Split(',');
                    if (zc.Length < 4 ||
                        !int.TryParse(zc[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kInt) ||
                        !float.TryParse(zc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float zx) ||
                        !float.TryParse(zc[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float zz) ||
                        !float.TryParse(zc[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float zrad))
                    {
                        continue;
                    }

                    snap.Zones[snap.ZoneCount++] = new HqMapZoneEntry
                    {
                        Kind = (kInt >= 0 && kInt <= (int)HqMapZoneKind.SmokeScreen) ? (HqMapZoneKind)(byte)kInt : HqMapZoneKind.DangerHotspot,
                        X = zx,
                        Z = zz,
                        Radius = LogicMath.Clamp(zrad, 10f, 65f)
                    };
                }
            }

            if (header.Length > 7 && !string.IsNullOrEmpty(header[7]))
            {
                string[] cRows = header[7].Split(';');
                int cLim = Math.Min(cRows.Length, HqMapNetMaxContacts);
                for (int i = 0; i < cLim; i++)
                {
                    string[] cc = cRows[i].Split(',');
                    if (cc.Length < 2 ||
                        !float.TryParse(cc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float cx) ||
                        !float.TryParse(cc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float cz))
                    {
                        continue;
                    }

                    snap.Contacts[snap.ContactCount++] = new HqMapContactEntry { X = cx, Z = cz };
                }
            }

            if (header.Length > 8 && !string.IsNullOrEmpty(header[8]))
            {
                string[] dc = header[8].Split(',');
                if (dc.Length >= 6 &&
                    float.TryParse(dc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx0) &&
                    float.TryParse(dc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz0) &&
                    float.TryParse(dc[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx1) &&
                    float.TryParse(dc[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz1) &&
                    float.TryParse(dc[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float ddx100) &&
                    float.TryParse(dc[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float ddz100))
                {
                    snap.HasDefLine = true;
                    snap.DefX0 = dx0;
                    snap.DefZ0 = dz0;
                    snap.DefX1 = dx1;
                    snap.DefZ1 = dz1;
                    snap.DefDirX = ddx100 * 0.01f;
                    snap.DefDirZ = ddz100 * 0.01f;
                    snap.DefBreached = dc.Length >= 7 && dc[6] == "1";
                }
            }

            snap.SquadCount = parsedCount;
            snap.HasData = true;
            return true;
        }

        public static bool ComputeImmersiveHudContentLocalPos(
            float worldX,
            float worldZ,
            float originX,
            float originZ,
            float sizeX,
            float sizeZ,
            float contentW,
            float contentH,
            out float localX,
            out float localY)
        {
            localX = 0f;
            localY = 0f;
            if (sizeX <= 0.001f || sizeZ <= 0.001f || contentW <= 1f || contentH <= 1f)
                return false;

            localX = (((worldX - originX) / sizeX) - 0.5f) * contentW;
            localY = (((worldZ - originZ) / sizeZ) - 0.5f) * contentH;
            return !float.IsNaN(localX) && !float.IsNaN(localY);
        }

        public static bool IsOffensiveMapRole(HqMapNetRoleCode role)
            => role == HqMapNetRoleCode.Advance || role == HqMapNetRoleCode.Flank;

        public static bool EvaluateSquadPinnedAlert(
            float avgSuppression,
            float decayedRecentDeaths,
            bool leaderShocked,
            bool holdingForBarrage)
        {
            return avgSuppression >= 42.0f ||
                   decayedRecentDeaths >= 1.4f ||
                   leaderShocked ||
                   holdingForBarrage;
        }

        public static bool TryComputeFrontLineSeam(
            PointXZ[] friendlyPts,
            int friendlyCount,
            PointXZ[] enemyPts,
            int enemyCount,
            out float x0,
            out float z0,
            out float x1,
            out float z1,
            out float dirX,
            out float dirZ)
        {
            x0 = 0f;
            z0 = 0f;
            x1 = 0f;
            z1 = 0f;
            dirX = 0f;
            dirZ = 1f;
            if (friendlyPts == null || enemyPts == null || friendlyCount <= 0 || enemyCount <= 0)
                return false;

            int fN = Math.Min(friendlyCount, friendlyPts.Length);
            int eN = Math.Min(enemyCount, enemyPts.Length);
            const float maxContactRangeSq = 320f * 320f;
            float fWx = 0f, fWz = 0f, eWx = 0f, eWz = 0f, wSum = 0f;

            for (int i = 0; i < fN; i++)
            {
                float fx = friendlyPts[i].X;
                float fz = friendlyPts[i].Z;
                for (int j = 0; j < eN; j++)
                {
                    float ex = enemyPts[j].X;
                    float ez = enemyPts[j].Z;
                    float dx = ex - fx;
                    float dz = ez - fz;
                    float dSq = dx * dx + dz * dz;
                    if (dSq > maxContactRangeSq)
                        continue;

                    float dist = LogicMath.Sqrt(dSq);
                    float w = 1f / (30f + dist);
                    fWx += fx * w;
                    fWz += fz * w;
                    eWx += ex * w;
                    eWz += ez * w;
                    wSum += w;
                }
            }

            if (wSum <= 1e-5f)
                return false;

            float fcX = fWx / wSum;
            float fcZ = fWz / wSum;
            float ecX = eWx / wSum;
            float ecZ = eWz / wSum;
            float ax = ecX - fcX;
            float az = ecZ - fcZ;
            float axisLen = LogicMath.Sqrt(ax * ax + az * az);
            if (axisLen < 1f)
                return false;

            dirX = ax / axisLen;
            dirZ = az / axisLen;
            float tanX = -dirZ;
            float tanZ = dirX;
            float midX = (fcX + ecX) * 0.5f;
            float midZ = (fcZ + ecZ) * 0.5f;

            float minProj = 0f;
            float maxProj = 0f;
            const float lateralRangeSq = 220f * 220f;
            for (int i = 0; i < fN; i++)
            {
                float rx = friendlyPts[i].X - midX;
                float rz = friendlyPts[i].Z - midZ;
                if (rx * rx + rz * rz <= lateralRangeSq)
                {
                    float p = rx * tanX + rz * tanZ;
                    if (p < minProj) minProj = p;
                    if (p > maxProj) maxProj = p;
                }
            }
            for (int j = 0; j < eN; j++)
            {
                float rx = enemyPts[j].X - midX;
                float rz = enemyPts[j].Z - midZ;
                if (rx * rx + rz * rz <= lateralRangeSq)
                {
                    float p = rx * tanX + rz * tanZ;
                    if (p < minProj) minProj = p;
                    if (p > maxProj) maxProj = p;
                }
            }

            float halfL = LogicMath.Clamp(-minProj + 24f, 38f, 140f);
            float halfR = LogicMath.Clamp(maxProj + 24f, 38f, 140f);
            x0 = midX - tanX * halfL;
            z0 = midZ - tanZ * halfL;
            x1 = midX + tanX * halfR;
            z1 = midZ + tanZ * halfR;
            return true;
        }

        public static int BuildMacroCommanderClusters(
            HqMapNetSquadEntry[] squads,
            int squadCount,
            HqMacroCluster[] outClusters,
            float targetRadius = 55f,
            float originRadius = 120f)
        {
            if (squads == null || outClusters == null || squadCount <= 0)
                return 0;

            int maxOut = outClusters.Length;
            int count = Math.Min(squadCount, squads.Length);
            int outCount = 0;
            float tgtRadSq = targetRadius * targetRadius;
            float orgRadSq = originRadius * originRadius;

            for (int i = 0; i < count; i++)
            {
                ref readonly HqMapNetSquadEntry e = ref squads[i];
                bool offRole = IsOffensiveMapRole(e.Role);
                int bestCluster = -1;
                float bestScore = float.MaxValue;

                for (int c = 0; c < outCount; c++)
                {
                    ref readonly HqMacroCluster mc = ref outClusters[c];
                    if (mc.Role != e.Role || mc.HasWaypoint != e.HasWaypoint)
                        continue;

                    float odx = e.X - mc.AvgX;
                    float odz = e.Z - mc.AvgZ;
                    float origDistSq = odx * odx + odz * odz;
                    if (origDistSq > orgRadSq)
                        continue;

                    if (offRole)
                    {
                        float tdx = e.TargetX - mc.AvgTargetX;
                        float tdz = e.TargetZ - mc.AvgTargetZ;
                        float tgtDistSq = tdx * tdx + tdz * tdz;
                        if (tgtDistSq > tgtRadSq)
                            continue;
                        if (e.HasWaypoint)
                        {
                            float wdx = e.WaypointX - mc.AvgWaypointX;
                            float wdz = e.WaypointZ - mc.AvgWaypointZ;
                            if (wdx * wdx + wdz * wdz > tgtRadSq)
                                continue;
                        }
                        if (tgtDistSq + origDistSq * 0.25f < bestScore)
                        {
                            bestScore = tgtDistSq + origDistSq * 0.25f;
                            bestCluster = c;
                        }
                    }
                    else
                    {
                        if (origDistSq <= tgtRadSq && origDistSq < bestScore)
                        {
                            bestScore = origDistSq;
                            bestCluster = c;
                        }
                    }
                }

                if (bestCluster >= 0)
                {
                    ref HqMacroCluster mc = ref outClusters[bestCluster];
                    int prevN = mc.MemberCount;
                    int nextN = prevN + 1;
                    float invN = 1f / nextN;
                    mc.AvgX = (mc.AvgX * prevN + e.X) * invN;
                    mc.AvgZ = (mc.AvgZ * prevN + e.Z) * invN;
                    mc.AvgTargetX = (mc.AvgTargetX * prevN + e.TargetX) * invN;
                    mc.AvgTargetZ = (mc.AvgTargetZ * prevN + e.TargetZ) * invN;
                    if (mc.HasWaypoint)
                    {
                        mc.AvgWaypointX = (mc.AvgWaypointX * prevN + e.WaypointX) * invN;
                        mc.AvgWaypointZ = (mc.AvgWaypointZ * prevN + e.WaypointZ) * invN;
                    }
                    mc.MemberCount = nextN;
                    mc.HasPinned |= e.IsPinned;
                }
                else if (outCount < maxOut)
                {
                    outClusters[outCount++] = new HqMacroCluster
                    {
                        Role = e.Role,
                        MemberCount = 1,
                        Callsign = e.Callsign,
                        AvgX = e.X,
                        AvgZ = e.Z,
                        AvgTargetX = e.TargetX,
                        AvgTargetZ = e.TargetZ,
                        HasPinned = e.IsPinned,
                        HasWaypoint = e.HasWaypoint,
                        AvgWaypointX = e.WaypointX,
                        AvgWaypointZ = e.WaypointZ
                    };
                }
            }

            return outCount;
        }

        public static bool ClipSegmentToRect(
            ref float ax,
            ref float ay,
            ref float bx,
            ref float by,
            float xmin,
            float ymin,
            float xmax,
            float ymax)
        {
            const int INSIDE = 0;
            const int LEFT = 1;
            const int RIGHT = 2;
            const int BOTTOM = 4;
            const int TOP = 8;

            int OutCode(float px, float py)
            {
                int code = INSIDE;
                if (px < xmin) code |= LEFT;
                else if (px > xmax) code |= RIGHT;
                if (py < ymin) code |= BOTTOM;
                else if (py > ymax) code |= TOP;
                return code;
            }

            int c0 = OutCode(ax, ay);
            int c1 = OutCode(bx, by);

            for (int iter = 0; iter < 8; iter++)
            {
                if ((c0 | c1) == 0)
                    return true;
                if ((c0 & c1) != 0)
                    return false;

                int cOut = c0 != 0 ? c0 : c1;
                float x = 0f;
                float y = 0f;
                float dx = bx - ax;
                float dy = by - ay;

                if ((cOut & TOP) != 0)
                {
                    if (LogicMath.Abs(dy) < 1e-5f) return false;
                    x = ax + dx * (ymax - ay) / dy;
                    y = ymax;
                }
                else if ((cOut & BOTTOM) != 0)
                {
                    if (LogicMath.Abs(dy) < 1e-5f) return false;
                    x = ax + dx * (ymin - ay) / dy;
                    y = ymin;
                }
                else if ((cOut & RIGHT) != 0)
                {
                    if (LogicMath.Abs(dx) < 1e-5f) return false;
                    y = ay + dy * (xmax - ax) / dx;
                    x = xmax;
                }
                else
                {
                    if (LogicMath.Abs(dx) < 1e-5f) return false;
                    y = ay + dy * (xmin - ax) / dx;
                    x = xmin;
                }

                if (cOut == c0)
                {
                    ax = x;
                    ay = y;
                    c0 = OutCode(ax, ay);
                }
                else
                {
                    bx = x;
                    by = y;
                    c1 = OutCode(bx, by);
                }
            }

            return false;
        }

        public static string FormatArtilleryStatusLine(
            int readyGuns,
            int totalArtilleryGuns,
            bool anyBusy,
            bool hasHe,
            bool hasSmoke,
            out float colorR,
            out float colorG,
            out float colorB,
            out float colorA)
        {
            if (readyGuns <= 0)
            {
                colorR = 1.0f;
                colorG = 0.45f;
                colorB = 0.40f;
                colorA = 1.0f;
                return totalArtilleryGuns <= 0
                    ? "Artillery: UNAVAILABLE (no friendly artillery in sector)"
                    : "Artillery: UNAVAILABLE (no crewed gun near a live radio)";
            }

            string ammoTag;
            if (hasHe && hasSmoke)
                ammoTag = " | HE + Smoke";
            else if (hasHe)
                ammoTag = " | HE";
            else if (hasSmoke)
                ammoTag = " | Smoke";
            else
                ammoTag = string.Empty;

            if (anyBusy)
            {
                colorR = 1.0f;
                colorG = 0.78f;
                colorB = 0.30f;
                colorA = 1.0f;
                return $"Artillery: BUSY (fire mission active | {readyGuns} crewed{ammoTag})";
            }

            colorR = 0.45f;
            colorG = 0.96f;
            colorB = 0.56f;
            colorA = 1.0f;
            string unitWord = readyGuns == 1 ? "battery" : "batteries";
            return $"Artillery: READY ({readyGuns} {unitWord} on radio{ammoTag})";
        }

        public static void ComputeScaledGuiRotationParams(
            float uiScale,
            float prevTx,
            float prevTy,
            float unclippedPivotX,
            float unclippedPivotY,
            float angleDeg,
            out float outTx,
            out float outTy)
        {
            double rad = angleDeg * (Math.PI / 180.0);
            float c = (float)Math.Cos(rad);
            float sn = (float)Math.Sin(rad);
            float s = uiScale > 0.001f ? uiScale : 1.0f;
            outTx = prevTx + s * (unclippedPivotX - c * unclippedPivotX + sn * unclippedPivotY);
            outTy = prevTy + s * (unclippedPivotY - sn * unclippedPivotX - c * unclippedPivotY);
        }

        public static PlayerHqMapLinkMode EvaluatePlayerHqMapLinkMode(
            bool radioNetEnabled,
            bool playerAlive,
            bool runnerNetFallback,
            bool playerIsRadiomanOrInRadioVehicle,
            bool ownSquadHasAliveRadiomanWithin60m,
            bool nearbyLinkedRelayWithin22m)
        {
            if (!playerAlive)
                return PlayerHqMapLinkMode.Spectator;
            if (!radioNetEnabled)
                return PlayerHqMapLinkMode.Linked;
            if (runnerNetFallback)
                return PlayerHqMapLinkMode.RunnerNet;
            if (playerIsRadiomanOrInRadioVehicle || ownSquadHasAliveRadiomanWithin60m)
                return PlayerHqMapLinkMode.Linked;
            if (nearbyLinkedRelayWithin22m)
                return PlayerHqMapLinkMode.Relayed;
            return PlayerHqMapLinkMode.NoSignal;
        }

        public static bool ShouldIncludeSquadInHqMapSnapshot(
            bool radioNetEnabled,
            bool runnerNetFallback,
            bool isPlayerSquad,
            bool squadHasRadioOrRelay)
        {
            if (!radioNetEnabled || runnerNetFallback || isPlayerSquad)
                return true;
            return squadHasRadioOrRelay;
        }

        /// <summary>
        /// Resolves which side's HQ Command Net snapshot may be shown on the map without leaking the enemy side.
        /// </summary>
        public static int ResolveHqOverlaySideIndex(int knownPlayerSide, bool hasSide0Data, bool hasSide1Data)
        {
            if (knownPlayerSide == 0)
                return hasSide0Data ? 0 : -1;
            if (knownPlayerSide == 1)
                return hasSide1Data ? 1 : -1;
            if (knownPlayerSide < 0)
                return hasSide0Data ? 0 : (hasSide1Data ? 1 : -1);
            return -1;
        }

        public static float ComputeSquadHeaderAnchoredY(
            int activeRowCount,
            float rowHeight,
            float labelStartY,
            bool hasMeasuredTopRow,
            float measuredTopRowY)
        {
            float safeRowH = rowHeight > 1f ? rowHeight : 25.0f;
            float formulaY = (activeRowCount + 1) * safeRowH + labelStartY;
            if (!hasMeasuredTopRow)
                return formulaY;
            return LogicMath.Max(formulaY, measuredTopRowY + safeRowH);
        }

        public static bool IsEligibleInstantActionCampaign(bool isVanilla, bool isOwned, string campaignId, string campaignName)
        {
            if (!isVanilla || !isOwned)
                return false;

            if (!string.IsNullOrEmpty(campaignId) &&
                (string.Equals(campaignId, "conquest_gamemodes", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(campaignId, "aberdeen_training", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(campaignName) &&
                (campaignName.IndexOf("Dynamic Operation", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 campaignName.IndexOf("Training", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 campaignName.IndexOf("Shooting Range", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return false;
            }

            return true;
        }

        public static bool IsEligibleInstantActionBattle(string uniqueId, bool allowFullCampaignMode)
        {
            if (!allowFullCampaignMode || string.IsNullOrWhiteSpace(uniqueId))
                return false;

            if (uniqueId.StartsWith("VirtualTraining_", StringComparison.OrdinalIgnoreCase) ||
                uniqueId.StartsWith("VirtualShootingRange_", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        public static int SelectInstantActionCandidate(int candidateCount, int currentActiveIndex, int randomRoll)
        {
            if (candidateCount <= 0)
                return -1;
            if (candidateCount == 1)
                return 0;

            if (currentActiveIndex >= 0 && currentActiveIndex < candidateCount)
            {
                int span = candidateCount - 1;
                int pick = ((randomRoll % span) + span) % span;
                return pick >= currentActiveIndex ? pick + 1 : pick;
            }

            return ((randomRoll % candidateCount) + candidateCount) % candidateCount;
        }

        public static StrongpointLeapfrogRole EvaluateStrongpointLeapfrogRole(
            bool hasBuildingStrongpoint,
            bool isDefendingObjective,
            bool isBunkerDown,
            bool isChargeOrdered,
            bool isRetreating,
            int aliveSquadCount,
            float distToObjectiveMeters,
            bool memberIsEvenElement,
            bool overwatchIsEvenElement,
            bool isDedicatedSupportOrMg)
        {
            if (!hasBuildingStrongpoint ||
                isDefendingObjective ||
                isBunkerDown ||
                isChargeOrdered ||
                isRetreating ||
                aliveSquadCount < 4 ||
                distToObjectiveMeters <= 18.0f)
            {
                return StrongpointLeapfrogRole.None;
            }

            if (isDedicatedSupportOrMg)
                return StrongpointLeapfrogRole.HoldStrongpointOverwatch;

            return memberIsEvenElement == overwatchIsEvenElement
                ? StrongpointLeapfrogRole.HoldStrongpointOverwatch
                : StrongpointLeapfrogRole.BoundToNextCrossing;
        }

        public static WitnessedCasualtyReaction EvaluateWitnessedCasualtyReaction(
            bool sameSquad,
            float distMeters,
            bool hasVisualLos,
            bool isMovingOrExposed,
            bool isShelteredInCover)
        {
            float maxDist = sameSquad ? 25.0f : 14.0f;
            if (distMeters < 0f || distMeters > maxDist)
                return WitnessedCasualtyReaction.HoldOrders;

            if (!hasVisualLos && isShelteredInCover && distMeters > 12.0f)
                return WitnessedCasualtyReaction.HoldOrders;

            if (isMovingOrExposed && (hasVisualLos || (sameSquad && distMeters <= 14.0f)))
                return WitnessedCasualtyReaction.HesitateAndSeekAlternateRoute;

            if (hasVisualLos || distMeters <= (sameSquad ? 14.0f : 12.0f))
                return WitnessedCasualtyReaction.FlinchAndReplan;

            return WitnessedCasualtyReaction.HoldOrders;
        }

        public static bool ShouldEmitVehicleContactCallout(
            float now,
            float lastReportedTime,
            float movedDistSqSinceReport,
            float relocateThresholdMeters = 25.0f,
            float reannounceCooldownSec = 30.0f)
        {
            if (lastReportedTime <= 0f || now < lastReportedTime)
                return true;

            if ((now - lastReportedTime) >= reannounceCooldownSec)
                return true;

            return movedDistSqSinceReport >= relocateThresholdMeters * relocateThresholdMeters;
        }

        /// <summary>
        /// Classifies a Classic Operation (<c>MissionTaskConquerArea</c>) objective so already-secured
        /// points remain visible as invader-held garrison posts while uncaptured or defender-retakable points stay active.
        /// </summary>
        public static bool ClassifyConquerAreaObjective(
            bool isSecured,
            bool isInvaderFaction,
            float rawCapPct01,
            out bool isHeldByFaction,
            out bool canAttractFaction,
            out float contestOrProgress01,
            bool allowDefenderRetakeWhenSecured = true)
        {
            float pct = rawCapPct01 < 0f ? 0f : (rawCapPct01 > 1f ? 1f : rawCapPct01);
            if (isSecured)
            {
                if (isInvaderFaction)
                {
                    isHeldByFaction = true;
                    canAttractFaction = false;
                    contestOrProgress01 = 0f;
                    return true;
                }

                isHeldByFaction = false;
                canAttractFaction = allowDefenderRetakeWhenSecured;
                contestOrProgress01 = 0f;
                return allowDefenderRetakeWhenSecured;
            }

            if (!isInvaderFaction)
            {
                isHeldByFaction = true;
                canAttractFaction = true;
                contestOrProgress01 = pct > 0.05f ? pct : 0f;
                return true;
            }

            isHeldByFaction = false;
            canAttractFaction = true;
            contestOrProgress01 = pct;
            return true;
        }

        /// <summary>
        /// Computes how many garrison slots a faction should allocate across held objectives when at least
        /// one held point and one unheld/lost point coexist, balancing Defender anchor vs retake splits
        /// and honoring the Invader F6 garrison setting.
        /// </summary>
        public static int ComputeTargetGarrisonCount(
            bool isDefenderFaction,
            int eligibleSquadCount,
            int heldObjectivesCount,
            int contestedHeldCount,
            int enRouteUnheldCount,
            bool coordEnabled,
            float doctrineGarrisonRatio,
            float missionOverrideInvaderGuardRatio,
            int invaderF6GarrisonMode)
        {
            if (heldObjectivesCount <= 0 || eligibleSquadCount < 2)
                return 0;

            if (isDefenderFaction)
            {
                if (heldObjectivesCount == 1 && contestedHeldCount > 0)
                    return eligibleSquadCount;

                int holdFloor = LogicMath.MaxInt(heldObjectivesCount, LogicMath.RoundToInt(eligibleSquadCount * 0.60f));
                if (heldObjectivesCount == 1 && eligibleSquadCount >= 3)
                    holdFloor = LogicMath.MaxInt(holdFloor, eligibleSquadCount >= 4 ? 3 : 2);
                else if (contestedHeldCount > 0 && eligibleSquadCount >= 4)
                    holdFloor = LogicMath.MaxInt(holdFloor, heldObjectivesCount + contestedHeldCount);

                int maxCounterReserve = (contestedHeldCount > 0 || eligibleSquadCount <= 4) ? 1 : 2;
                int minHoldFromCap = eligibleSquadCount - maxCounterReserve;
                int defDesired = LogicMath.MaxInt(holdFloor, minHoldFromCap);
                int minAllowed = heldObjectivesCount < eligibleSquadCount ? heldObjectivesCount : (eligibleSquadCount - 1);
                return LogicMath.ClampInt(defDesired, LogicMath.MaxInt(1, minAllowed), eligibleSquadCount);
            }

            if (invaderF6GarrisonMode == 0)
                return 0;
            if (invaderF6GarrisonMode == 1)
                return LogicMath.ClampInt(heldObjectivesCount, 1, eligibleSquadCount - 1);
            if (invaderF6GarrisonMode == 2)
                return LogicMath.ClampInt(heldObjectivesCount * 2, 1, eligibleSquadCount - 1);

            if (missionOverrideInvaderGuardRatio == 0f)
                return 0;

            int desired = LogicMath.MaxInt(LogicMath.RoundToInt(eligibleSquadCount * doctrineGarrisonRatio), contestedHeldCount);
            if (coordEnabled && contestedHeldCount > 0 && enRouteUnheldCount >= 1 && eligibleSquadCount >= 4)
                desired = LogicMath.MaxInt(desired, LogicMath.MinInt(2, contestedHeldCount + 1));
            if (missionOverrideInvaderGuardRatio != 0f && eligibleSquadCount >= 3 && desired < 1)
                desired = 1;

            int maxSlots = (contestedHeldCount > 0 && eligibleSquadCount >= 5)
                ? LogicMath.MinInt(heldObjectivesCount * 2, eligibleSquadCount - 1)
                : LogicMath.MinInt(heldObjectivesCount, eligibleSquadCount - 1);
            return LogicMath.ClampInt(desired, 1, LogicMath.MaxInt(1, maxSlots));
        }

        /// <summary>
        /// Normalizes <c>MissionTaskConquerArea</c> completion percentage into a threat/contest progress value
        /// so invader garrisons treat <c>1.0f</c> (fully held) as <c>0.0f</c> threat instead of a full back-cap.
        /// </summary>
        public static float ComputeConquerAreaSquadTaskProgress(
            bool isInvaderFaction,
            bool isGarrisonAssigned,
            float rawCapPct01)
        {
            float pct = rawCapPct01 < 0f ? 0f : (rawCapPct01 > 1f ? 1f : rawCapPct01);
            if (isInvaderFaction && (isGarrisonAssigned || pct >= 0.999f))
                return 1.0f - pct;

            return pct;
        }

        /// <summary>
        /// Determines whether a defender squad on a <c>MissionTaskConquerArea</c> objective is actively
        /// counterattacking an invader-held or recently lost flag rather than defending a held point.
        /// </summary>
        public static bool ShouldTreatConquerAreaAsDefenderRetake(
            bool isInvaderFaction,
            bool isGarrisonAssigned,
            float rawCapPct01,
            bool recentlyLostToInvaders)
        {
            if (isInvaderFaction || isGarrisonAssigned)
                return false;

            float pct = rawCapPct01 < 0f ? 0f : (rawCapPct01 > 1f ? 1f : rawCapPct01);
            return pct >= 0.999f || (recentlyLostToInvaders && pct >= 0.35f);
        }

        /// <summary>
        /// Determines whether a defender-held objective is actively pressed enough to warrant extra garrison priority.
        /// </summary>
        public static bool IsHeldObjectiveActivelyPressedForGarrison(
            float closestEnemyDistSq,
            float captureUrgency)
        {
            return captureUrgency >= 0.08f || closestEnemyDistSq <= 75.0f * 75.0f;
        }

        /// <summary>
        /// Determines whether a candidate squad is eligible to hold a garrison slot during the strict or fallback pass.
        /// </summary>
        public static bool CanCandidateBeSelectedForGarrison(
            bool alreadyOnThisGarrison,
            bool isPhysicallyAtHeldObjective,
            bool isCommittedToUnheld,
            bool isLockedInCloseFirefight,
            bool allowFallbackPass,
            bool isCloseToUnheldObjective)
        {
            if (alreadyOnThisGarrison || isPhysicallyAtHeldObjective)
                return true;

            if (!allowFallbackPass)
                return !isCommittedToUnheld && !isLockedInCloseFirefight;

            return !isCloseToUnheldObjective && !isLockedInCloseFirefight;
        }

        /// <summary>
        /// Prevents pulling Kuribayashi / late-war Pacific defenders out of bunkers and caves onto open
        /// surplus flank screens while allowing European/mobile defenders to deploy screens normally.
        /// </summary>
        public static bool ShouldDeploySurplusDefenseScreen(
            bool isDefenderFaction,
            bool isLateWarPacificAttrition,
            BattleAtmosphereArchetype atmosphere)
        {
            if (isDefenderFaction &&
                (isLateWarPacificAttrition || atmosphere == BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Identifies late-war Pacific defense-in-depth theaters (Iwo Jima, Peleliu, Okinawa, 1945+ Japan Defense)
        /// where Kuribayashi doctrine forbids wasteful banzai charges and counter-assaults onto lost ground.
        /// </summary>
        public static bool IsLateWarPacificAttritionBattle(
            string locationLower,
            int year,
            bool isJungleOrAtollMap,
            string defendersFactionId)
        {
            if (!string.IsNullOrEmpty(locationLower) &&
                (locationLower.IndexOf("iwo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("suribachi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("motoyama", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("blackest sands", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("hill 362", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("peleliu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("okinawa", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("shuri", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("hacksaw", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("maeda", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("angaur", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("corregidor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("manila", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 locationLower.IndexOf("kuribayashi", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            return year >= 1945 &&
                   (isJungleOrAtollMap ||
                    (!string.IsNullOrEmpty(defendersFactionId) &&
                     defendersFactionId.StartsWith("Japan", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Returns true if an objective's localization key or display label identifies an exposed
        /// amphibious landing/staging/killzone sector where defenders should not counterattack once lost.
        /// </summary>
        public static bool IsBeachheadStagingObjectiveName(string rawNameOrKey)
        {
            if (string.IsNullOrEmpty(rawNameOrKey))
                return false;

            return rawNameOrKey.IndexOf("killzone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("staging", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("beach", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("landing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("shore", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("seawall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("buffer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   rawNameOrKey.IndexOf("sand", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Geometrically classifies low-elevation shoreline objectives on amphibious beachhead maps
        /// (including Normandy Overlord maps whose legacy <c>.mer2</c> files omit <c>objectiveName</c>).
        /// </summary>
        public static bool IsGeometricShorelineObjective(
            bool isAmphibiousBeachMap,
            BattleAtmosphereArchetype atmosphere,
            bool hasActiveWater,
            float waterY,
            float objPosY)
        {
            if (!hasActiveWater)
                return false;
            if (atmosphere != BattleAtmosphereArchetype.AmphibiousBeachhead && !isAmphibiousBeachMap)
                return false;
            return objPosY <= waterY + 4.5f;
        }

        /// <summary>
        /// Determines whether defenders may counterattack an already-secured Classic Operation
        /// (<c>MissionTaskConquerArea</c>) flag while other phase objectives remain open.
        /// Blocks retakes under General Kuribayashi's late-war Pacific defense-in-depth and excludes
        /// exposed shoreline staging/killzone objectives on amphibious beachheads.
        /// </summary>
        public static bool ShouldAllowDefenderRetakeOnSecuredConquerArea(
            bool defenderCounterPushOverride,
            bool enableFactionDoctrines,
            bool isJapanDefender,
            bool isLateWarPacificAttrition,
            BattleAtmosphereArchetype atmosphere,
            bool isAmphibiousBeachMap,
            string objectiveKeyName,
            string objectiveDisplayName,
            bool isGeometricShorelineObjective = false)
        {
            if (!defenderCounterPushOverride)
                return false;

            if (enableFactionDoctrines && isJapanDefender && isLateWarPacificAttrition)
                return false;

            if ((atmosphere == BattleAtmosphereArchetype.AmphibiousBeachhead || isAmphibiousBeachMap) &&
                (isGeometricShorelineObjective ||
                 IsBeachheadStagingObjectiveName(objectiveKeyName) ||
                 IsBeachheadStagingObjectiveName(objectiveDisplayName)))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Requires a defending squad to retain at least 3 living soldiers before launching or sustaining
        /// a counterattack onto a lost objective while friendly held objectives remain, unless the
        /// remnant is already physically inside the contested objective.
        /// </summary>
        public static bool ShouldDefenderSquadCommitToRetake(
            int aliveMembers,
            bool isAlreadyInsideUnheldObjective)
        {
            return isAlreadyInsideUnheldObjective || aliveMembers >= 3;
        }

        /// <summary>
        /// Keeps Classic Operation <c>MissionTaskConquerArea</c> tasks alive inside
        /// <c>Squad.SquadLeaderRoutine</c> even when completion percentage reads <c>1.0f</c>
        /// (freshly captured or defender counterattack target), provided <c>TaskCanStillAttract</c>
        /// still approves the task for an AI-led squad.
        /// </summary>
        public static bool ShouldKeepClassicOpConquerTaskInLeaderRoutine(
            bool isCharging,
            bool hasCurrentTask,
            bool isConquerAreaTask,
            float completionPct,
            bool taskCanStillAttract,
            bool leaderIsHumanPlayer,
            bool isTaskEnabled = true,
            bool isTaskInActivePhase = true)
        {
            return !isCharging &&
                   hasCurrentTask &&
                   isConquerAreaTask &&
                   completionPct >= 0.9999f &&
                   taskCanStillAttract &&
                   !leaderIsHumanPlayer &&
                   isTaskEnabled &&
                   isTaskInActivePhase;
        }

        /// <summary>
        /// Rejects stale Classic Operation <c>MissionTask</c> assignments inside
        /// <c>Squad.TaskCanStillAttract</c> and <c>Squad.SquadLeaderRoutine</c> when vanilla
        /// falls through returning <c>true</c> for disabled or retired-phase objectives.
        /// </summary>
        public static bool ShouldRejectRetiredMissionTaskInCanStillAttract(
            bool isMissionTask,
            bool isTaskEnabled,
            bool isPhaseBackedObjectiveTask,
            bool hasActivePhaseObjectives,
            bool foundInActivePhaseObjectives)
        {
            if (!isMissionTask)
                return false;
            if (!isTaskEnabled)
                return true;
            if (isPhaseBackedObjectiveTask && hasActivePhaseObjectives && !foundInActivePhaseObjectives)
                return true;
            return false;
        }

        /// <summary>
        /// Guards MacroObjectiveDirector against stale WorldSnapshot squad entries whose live squad
        /// or leader died/despawned within the 0.35-0.90s snapshot reuse window.
        /// </summary>
        public static bool CanIncludeSquadInMacroDirector(
            bool squadAlive,
            bool liveLeaderAlive,
            bool liveLeaderHasTransform)
        {
            return squadAlive && liveLeaderAlive && liveLeaderHasTransform;
        }

        public static int NormalizeBugReportDurationSeconds(int seconds)
        {
            if (seconds < 45) return 30;
            if (seconds < 75) return 60;
            if (seconds < 150) return 90;
            return 300;
        }

        public static int NextBugReportDurationSeconds(int currentSeconds)
        {
            int cur = NormalizeBugReportDurationSeconds(currentSeconds);
            if (cur == 30) return 60;
            if (cur == 60) return 90;
            if (cur == 90) return 300;
            return 30;
        }

        public static string FormatBugReportDurationLabel(int seconds)
        {
            int norm = NormalizeBugReportDurationSeconds(seconds);
            if (norm == 300) return "5m";
            return norm.ToString() + "s";
        }

        public static string SanitizeFileSlug(string raw, int maxLen = 36)
        {
            if (string.IsNullOrEmpty(raw))
                return "unknown";
            int limit = maxLen > 4 ? maxLen : 36;
            var sb = new StringBuilder(Math.Min(raw.Length, limit));
            bool lastUnderscore = false;
            for (int i = 0; i < raw.Length && sb.Length < limit; i++)
            {
                char c = raw[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-')
                {
                    sb.Append(c);
                    lastUnderscore = false;
                }
                else if (!lastUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    lastUnderscore = true;
                }
            }
            while (sb.Length > 0 && sb[sb.Length - 1] == '_')
                sb.Length--;
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        /// <summary>
        /// Formats the concise runtime diagnostics line for F6 bug snapshots.
        /// </summary>
        public static string FormatBugReportRuntimeLine(
            string gameVersion,
            string unityVersion,
            string loaderName,
            string loaderVersion,
            bool isLegacyLoader,
            int patchesApplied,
            int patchesFailed,
            int nativeDetoursInstalled)
        {
            string er2 = string.IsNullOrWhiteSpace(gameVersion) ? "unknown" : gameVersion.Trim();
            string unity = string.IsNullOrWhiteSpace(unityVersion) ? "unknown" : unityVersion.Trim();
            string loader = string.IsNullOrWhiteSpace(loaderName) ? "Loader" : loaderName.Trim();
            string lver = string.IsNullOrWhiteSpace(loaderVersion) ? "unknown" : loaderVersion.Trim();
            int applied = patchesApplied > 0 ? patchesApplied : 0;
            int failed = patchesFailed > 0 ? patchesFailed : 0;
            int total = applied + failed;
            int detours = nativeDetoursInstalled > 0 ? nativeDetoursInstalled : 0;
            return $"Runtime: ER2={er2} | Unity={unity} | {loader}={lver} | Legacy{loader}={isLegacyLoader} | Patches={applied}/{total} ({failed} fail) | NativeDetours={detours}";
        }

        /// <summary>
        /// Formats the optional unaudited-mod callout line for F6 bug snapshots.
        /// Returns empty when no UnknownThirdParty plugins are loaded.
        /// </summary>
        public static string FormatUnauditedModsLine(string unauditedModsCsv)
        {
            if (string.IsNullOrWhiteSpace(unauditedModsCsv))
                return string.Empty;
            return $"UnauditedMods: {unauditedModsCsv.Trim()}";
        }

        /// <summary>
        /// Scrubs Windows/Unix user home paths (C:\Users\&lt;name&gt;, /Users/&lt;name&gt;, /home/&lt;name&gt;)
        /// and dotted IPv4 addresses without relying on System.Text.RegularExpressions.
        /// </summary>
        public static string SanitizeBugReportText(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;

            string text = ScrubPathPrefix(raw, "\\Users\\", true);
            text = ScrubPathPrefix(text, "/Users/", false);
            text = ScrubPathPrefix(text, "/home/", false);
            return ScrubIpv4Addresses(text);
        }

        private static string ScrubPathPrefix(string input, string marker, bool checkDrivePrefix)
        {
            int idx = input.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            int cursor = 0;
            while (idx >= 0)
            {
                int start = idx;
                if (checkDrivePrefix && idx >= 2 &&
                    ((input[idx - 2] >= 'A' && input[idx - 2] <= 'Z') || (input[idx - 2] >= 'a' && input[idx - 2] <= 'z')) &&
                    input[idx - 1] == ':')
                {
                    start = idx - 2;
                }

                int nameStart = idx + marker.Length;
                int nameEnd = nameStart;
                while (nameEnd < input.Length)
                {
                    char c = input[nameEnd];
                    if (c == '\\' || c == '/' || c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '"' || c == '\'' || c == ')' || c == ']')
                        break;
                    nameEnd++;
                }

                if (nameEnd > nameStart)
                {
                    sb.Append(input, cursor, start - cursor);
                    sb.Append("<USER_DIR>");
                    cursor = nameEnd;
                }
                else
                {
                    sb.Append(input, cursor, nameEnd - cursor);
                    cursor = nameEnd;
                }

                idx = input.IndexOf(marker, cursor, StringComparison.OrdinalIgnoreCase);
            }

            sb.Append(input, cursor, input.Length - cursor);
            return sb.ToString();
        }

        private static string ScrubIpv4Addresses(string input)
        {
            int len = input.Length;
            StringBuilder sb = null;
            int cursor = 0;
            int i = 0;
            while (i < len)
            {
                char c = input[i];
                if (c < '0' || c > '9' || (i > 0 && IsIdentOrDotDigit(input[i - 1])))
                {
                    i++;
                    continue;
                }

                if (TryMatchIpv4(input, i, out int endIdx))
                {
                    if (sb == null) sb = new StringBuilder(len);
                    sb.Append(input, cursor, i - cursor);
                    sb.Append("<IP>");
                    cursor = endIdx;
                    i = endIdx;
                }
                else
                {
                    i++;
                }
            }

            if (sb == null)
                return input;
            sb.Append(input, cursor, len - cursor);
            return sb.ToString();
        }

        private static bool IsIdentOrDotDigit(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '.' || c == '_';
        }

        private static bool TryMatchIpv4(string s, int start, out int endIdx)
        {
            endIdx = start;
            int pos = start;
            for (int oct = 0; oct < 4; oct++)
            {
                int digits = 0;
                int val = 0;
                while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9')
                {
                    val = val * 10 + (s[pos] - '0');
                    pos++;
                    digits++;
                    if (digits > 3) return false;
                }
                if (digits == 0 || val > 255) return false;
                if (oct < 3)
                {
                    if (pos >= s.Length || s[pos] != '.') return false;
                    pos++;
                }
            }

            if (pos < s.Length && IsIdentOrDotDigit(s[pos]))
                return false;

            endIdx = pos;
            return true;
        }

        public struct TacticalIntensityModifiers
        {
            public float ReactionDelayMult;
            public float MinVeterancyFloor;
            public float TacticalAggressionMult;
            public float DefenderHoldMult;
            public float WitnessedKillerBonusMult;
            public float WitnessedKillerWindowMult;
            public float HvtScanIntervalMult;
            public float ArtilleryCooldownMult;
        }

        public static int ResolveEffectiveTacticalIntensityTier(
            int preset,
            bool vanillaPvpMode,
            bool hasSingleHumanSide,
            bool unitSameSideAsHumans)
        {
            if (preset <= 0)
                return 0;
            if (preset == 1)
                return 1;
            if (preset == 2)
                return 2;
            if (vanillaPvpMode)
                return 0;
            if (!hasSingleHumanSide)
                return 2;
            return unitSameSideAsHumans ? 0 : 2;
        }

        public static TacticalIntensityModifiers GetTacticalIntensityModifiers(int effectiveTier)
        {
            switch (effectiveTier)
            {
                case 1:
                    return new TacticalIntensityModifiers
                    {
                        ReactionDelayMult = 0.82f,
                        MinVeterancyFloor = 0.30f,
                        TacticalAggressionMult = 1.12f,
                        DefenderHoldMult = 1.18f,
                        WitnessedKillerBonusMult = 1.25f,
                        WitnessedKillerWindowMult = 1.22f,
                        HvtScanIntervalMult = 0.82f,
                        ArtilleryCooldownMult = 0.96f
                    };
                case 2:
                    return new TacticalIntensityModifiers
                    {
                        ReactionDelayMult = 0.68f,
                        MinVeterancyFloor = 0.60f,
                        TacticalAggressionMult = 1.20f,
                        DefenderHoldMult = 1.32f,
                        WitnessedKillerBonusMult = 1.50f,
                        WitnessedKillerWindowMult = 1.44f,
                        HvtScanIntervalMult = 0.65f,
                        ArtilleryCooldownMult = 0.92f
                    };
                default:
                    return new TacticalIntensityModifiers
                    {
                        ReactionDelayMult = 1.0f,
                        MinVeterancyFloor = 0.0f,
                        TacticalAggressionMult = 1.0f,
                        DefenderHoldMult = 1.0f,
                        WitnessedKillerBonusMult = 1.0f,
                        WitnessedKillerWindowMult = 1.0f,
                        HvtScanIntervalMult = 1.0f,
                        ArtilleryCooldownMult = 1.0f
                    };
            }
        }

        public struct KillzoneCluster
        {
            public float CenterX;
            public float CenterY;
            public float CenterZ;
            public float ShooterX;
            public float ShooterY;
            public float ShooterZ;
            public bool HasShooter;
            public int DeathCount;
            public float FirstDeathTime;
            public float LastDeathTime;
            public bool ReportedToNet;
            public bool Active;
        }

        /// <summary>
        /// Fixed-size zero-allocation per-side killzone cluster ring buffer promoting repeated
        /// casualties inside a tight radius into longer-lived open-lane beaten zones for
        /// radio-connected or visually sighted approaching squads.
        /// </summary>
        public sealed class KillzoneClusterRing
        {
            public const int Capacity = 16;
            public const float MergeRadiusMeters = 18.0f;
            public const float MaxVerticalDeltaMeters = 6.5f;
            public const int MinDeathsToActivate = 3;
            public const float CandidateTtlSeconds = 35.0f;
            public const float ActiveTtlSeconds = 55.0f;
            public const float AvoidanceRadiusMeters = 20.0f;
            public const float RadioAwarenessMaxMeters = 135.0f;
            public const float DirectVisualAwarenessMaxMeters = 42.0f;
            public const float CloseProximityAwarenessMaxMeters = 22.0f;

            private readonly KillzoneCluster[] _slots = new KillzoneCluster[Capacity];

            public void Clear()
            {
                Array.Clear(_slots, 0, Capacity);
            }

            public void RecordCasualty(
                float x,
                float y,
                float z,
                float shooterX,
                float shooterY,
                float shooterZ,
                bool hasShooter,
                bool reportedToNet,
                float now)
            {
                float mergeRadSq = MergeRadiusMeters * MergeRadiusMeters;
                int freeIdx = -1;
                int evictIdx = 0;
                int evictScore = int.MaxValue;
                float evictTime = float.MaxValue;

                for (int i = 0; i < Capacity; i++)
                {
                    ref KillzoneCluster s = ref _slots[i];
                    if (s.Active)
                    {
                        float ttl = s.DeathCount >= MinDeathsToActivate ? ActiveTtlSeconds : CandidateTtlSeconds;
                        float age = now - s.LastDeathTime;
                        if (age < 0f || age > ttl)
                            s.Active = false;
                    }

                    if (!s.Active)
                    {
                        if (freeIdx < 0)
                            freeIdx = i;
                        continue;
                    }

                    float dx = x - s.CenterX;
                    float dz = z - s.CenterZ;
                    float dy = LogicMath.Abs(y - s.CenterY);
                    if (dy <= MaxVerticalDeltaMeters && (dx * dx + dz * dz) <= mergeRadSq)
                    {
                        s.DeathCount++;
                        int w = s.DeathCount < 6 ? s.DeathCount : 6;
                        float invW = 1.0f / w;
                        s.CenterX += (x - s.CenterX) * invW;
                        s.CenterY += (y - s.CenterY) * invW;
                        s.CenterZ += (z - s.CenterZ) * invW;
                        s.LastDeathTime = now;
                        s.ReportedToNet = s.ReportedToNet || reportedToNet;

                        if (hasShooter)
                        {
                            if (s.HasShooter)
                            {
                                float sdx = shooterX - s.ShooterX;
                                float sdz = shooterZ - s.ShooterZ;
                                if ((sdx * sdx + sdz * sdz) <= 28.0f * 28.0f)
                                {
                                    s.ShooterX = (s.ShooterX + shooterX) * 0.5f;
                                    s.ShooterY = (s.ShooterY + shooterY) * 0.5f;
                                    s.ShooterZ = (s.ShooterZ + shooterZ) * 0.5f;
                                }
                                else
                                {
                                    s.ShooterX = shooterX;
                                    s.ShooterY = shooterY;
                                    s.ShooterZ = shooterZ;
                                }
                            }
                            else
                            {
                                s.HasShooter = true;
                                s.ShooterX = shooterX;
                                s.ShooterY = shooterY;
                                s.ShooterZ = shooterZ;
                            }
                        }
                        return;
                    }

                    int prioScore = s.DeathCount >= MinDeathsToActivate ? (100 + s.DeathCount) : s.DeathCount;
                    if (prioScore < evictScore || (prioScore == evictScore && s.LastDeathTime < evictTime))
                    {
                        evictScore = prioScore;
                        evictTime = s.LastDeathTime;
                        evictIdx = i;
                    }
                }

                int targetIdx = freeIdx >= 0 ? freeIdx : evictIdx;
                _slots[targetIdx] = new KillzoneCluster
                {
                    CenterX = x,
                    CenterY = y,
                    CenterZ = z,
                    ShooterX = hasShooter ? shooterX : 0f,
                    ShooterY = hasShooter ? shooterY : 0f,
                    ShooterZ = hasShooter ? shooterZ : 0f,
                    HasShooter = hasShooter,
                    DeathCount = 1,
                    FirstDeathTime = now,
                    LastDeathTime = now,
                    ReportedToNet = reportedToNet,
                    Active = true
                };
            }

            public bool TryFindBlockingApproachKillzone(
                float startX,
                float startY,
                float startZ,
                float destX,
                float destZ,
                bool hasRadio,
                float maxLookaheadMeters,
                float now,
                out KillzoneCluster match,
                out bool needsVisualLosCheck)
            {
                match = default;
                needsVisualLosCheck = false;

                float radioSq = RadioAwarenessMaxMeters * RadioAwarenessMaxMeters;
                float visSq = DirectVisualAwarenessMaxMeters * DirectVisualAwarenessMaxMeters;
                float closeSq = CloseProximityAwarenessMaxMeters * CloseProximityAwarenessMaxMeters;
                float bestDistSq = float.MaxValue;
                int bestDeaths = 0;
                bool found = false;

                for (int i = 0; i < Capacity; i++)
                {
                    ref KillzoneCluster s = ref _slots[i];
                    if (!s.Active)
                        continue;

                    float age = now - s.LastDeathTime;
                    if (age < 0f || age > ActiveTtlSeconds)
                    {
                        if (age > ActiveTtlSeconds)
                            s.Active = false;
                        continue;
                    }
                    if (s.DeathCount < MinDeathsToActivate)
                        continue;

                    float dx = s.CenterX - startX;
                    float dz = s.CenterZ - startZ;
                    float obsDistSq = dx * dx + dz * dz;
                    bool knownByRadio = hasRadio && s.ReportedToNet && obsDistSq <= radioSq;
                    bool knownByVisual = !knownByRadio && obsDistSq <= visSq;
                    if (!knownByRadio && !knownByVisual)
                        continue;

                    if (!DoesAdvanceSegmentIntersectBarrage(
                            startX, startY, startZ,
                            destX, destZ,
                            s.CenterX, s.CenterY, s.CenterZ,
                            AvoidanceRadiusMeters,
                            maxLookaheadMeters))
                    {
                        continue;
                    }

                    bool isBetter = !found ||
                                    obsDistSq < bestDistSq - 36.0f ||
                                    (LogicMath.Abs(obsDistSq - bestDistSq) <= 36.0f && s.DeathCount > bestDeaths);
                    if (isBetter)
                    {
                        found = true;
                        bestDistSq = obsDistSq;
                        bestDeaths = s.DeathCount;
                        match = s;
                        needsVisualLosCheck = !knownByRadio && obsDistSq > closeSq;
                    }
                }

                return found;
            }

            public bool IsPointInsideActiveKillzone(
                float px,
                float py,
                float pz,
                float obsX,
                float obsY,
                float obsZ,
                bool hasRadio,
                float now,
                out bool hasShooter,
                out float shooterX,
                out float shooterZ,
                out int deathCount)
            {
                hasShooter = false;
                shooterX = 0f;
                shooterZ = 0f;
                deathCount = 0;

                float radioSq = RadioAwarenessMaxMeters * RadioAwarenessMaxMeters;
                float visSq = 38.0f * 38.0f;
                float avoidSq = AvoidanceRadiusMeters * AvoidanceRadiusMeters;
                bool found = false;

                for (int i = 0; i < Capacity; i++)
                {
                    ref KillzoneCluster s = ref _slots[i];
                    if (!s.Active)
                        continue;

                    float age = now - s.LastDeathTime;
                    if (age < 0f || age > ActiveTtlSeconds)
                    {
                        if (age > ActiveTtlSeconds)
                            s.Active = false;
                        continue;
                    }
                    if (s.DeathCount < MinDeathsToActivate)
                        continue;

                    if (LogicMath.Abs(py - s.CenterY) > MaxVerticalDeltaMeters)
                        continue;

                    float pdx = px - s.CenterX;
                    float pdz = pz - s.CenterZ;
                    if ((pdx * pdx + pdz * pdz) > avoidSq)
                        continue;

                    float odx = s.CenterX - obsX;
                    float odz = s.CenterZ - obsZ;
                    float obsDistSq = odx * odx + odz * odz;
                    bool knownByRadio = hasRadio && s.ReportedToNet && obsDistSq <= radioSq;
                    bool knownByVisual = !knownByRadio && obsDistSq <= visSq;
                    if (!knownByRadio && !knownByVisual)
                        continue;

                    if (!found || s.DeathCount > deathCount)
                    {
                        found = true;
                        deathCount = s.DeathCount;
                        hasShooter = s.HasShooter;
                        shooterX = s.ShooterX;
                        shooterZ = s.ShooterZ;
                    }
                }

                return found;
            }
        }

        public static bool EvaluateKillzoneAvoidanceEligibility(
            bool isDefending,
            bool isRetreating,
            bool isHumanSquad,
            bool isGarrisoned,
            bool isInVehicle,
            bool isOnBridge,
            bool isGyokusai,
            bool hasActiveTask,
            float distToObjMeters,
            bool hasActiveFlankCorridor,
            bool inShellEscape,
            float now,
            float nextAvoidTime)
        {
            if (isDefending || isRetreating || isHumanSquad || isGarrisoned || isInVehicle || isOnBridge || isGyokusai)
                return false;
            if (!hasActiveTask || distToObjMeters <= 24.0f)
                return false;
            if (hasActiveFlankCorridor || inShellEscape)
                return false;
            return now >= nextAvoidTime;
        }

        public static int ComputeKillzoneAvoidanceFlankSign(
            float startX,
            float startZ,
            float destX,
            float destZ,
            in KillzoneCluster kz,
            int squadHash)
        {
            float ax = destX - startX;
            float az = destZ - startZ;
            float aLenSq = ax * ax + az * az;
            if (aLenSq > 0.25f)
            {
                float invLen = 1.0f / LogicMath.Sqrt(aLenSq);
                ax *= invLen;
                az *= invLen;
                float rx = az;
                float rz = -ax;

                if (kz.HasShooter)
                {
                    float sx = kz.ShooterX - kz.CenterX;
                    float sz = kz.ShooterZ - kz.CenterZ;
                    float sLenSq = sx * sx + sz * sz;
                    if (sLenSq > 4.0f)
                    {
                        float sInv = 1.0f / LogicMath.Sqrt(sLenSq);
                        float dot = (sx * sInv) * rx + (sz * sInv) * rz;
                        if (dot >= 0.18f) return -1;
                        if (dot <= -0.18f) return 1;
                    }
                }

                float cx = kz.CenterX - startX;
                float cz = kz.CenterZ - startZ;
                float latOffset = cx * rx + cz * rz;
                if (latOffset >= 3.0f) return -1;
                if (latOffset <= -3.0f) return 1;
            }

            return (squadHash & 1) == 0 ? 1 : -1;
        }

        public static bool IsCoverExposedToKillzone(
            float coverX,
            float coverZ,
            float coverFwdX,
            float coverFwdZ,
            float coverLookWidenessDeg,
            bool hasShooter,
            float shooterX,
            float shooterZ)
        {
            if (!hasShooter || coverLookWidenessDeg >= 175.0f)
                return true;

            float fLenSq = coverFwdX * coverFwdX + coverFwdZ * coverFwdZ;
            float tx = shooterX - coverX;
            float tz = shooterZ - coverZ;
            float tLenSq = tx * tx + tz * tz;
            if (fLenSq < 0.001f || tLenSq < 0.25f)
                return true;

            float fInv = 1.0f / LogicMath.Sqrt(fLenSq);
            float tInv = 1.0f / LogicMath.Sqrt(tLenSq);
            float dot = (coverFwdX * fInv) * (tx * tInv) + (coverFwdZ * fInv) * (tz * tInv);
            return dot < 0.55f;
        }

        /// <summary>
        /// Anchors the single-letter minimap squad code snugly to the right of the NATO icon, vertically centered.
        /// </summary>
        public static void ComputeMinimapSquadLetterOffset(
            float iconWidth,
            float iconHeight,
            out float outX,
            out float outY)
        {
            outX = LogicMath.Clamp(iconWidth * 0.50f + 9.0f, 15.0f, 24.0f);
            outY = 0f;
        }

        /// <summary>
        /// Suppresses redundant default PUSH text pills in crowded zoomed-in clusters while preserving
        /// distinctive roles (FLANK, ANVIL, WDRW, GARR, BLDG) and pinned squad alerts.
        /// </summary>
        public static bool ShouldShowZoomedHqSquadBadge(
            HqMapNetRoleCode role,
            bool isPinned,
            int nearbySquadCount)
        {
            if (role != HqMapNetRoleCode.Advance || isPinned)
                return true;
            return nearbySquadCount < 2;
        }

        private static readonly float[] _badgeYOffsets = { 0f, 18f, -18f, 36f, -36f, 54f, -54f };

        /// <summary>
        /// Shifts stacked zoomed-in HQ map badges vertically onto the nearest non-overlapping slot within clip bounds.
        /// </summary>
        public static float ResolveNonOverlappingBadgeY(
            float desiredX,
            float desiredY,
            float badgeW,
            float badgeH,
            float minY,
            float maxY,
            float[] placedXs,
            float[] placedYs,
            float[] placedWs,
            int placedCount)
        {
            float clampedDesired = LogicMath.Clamp(desiredY, minY, maxY);
            if (placedXs == null || placedYs == null || placedWs == null || placedCount <= 0)
                return clampedDesired;

            for (int o = 0; o < _badgeYOffsets.Length; o++)
            {
                float candY = LogicMath.Clamp(desiredY + _badgeYOffsets[o], minY, maxY);
                bool overlaps = false;
                for (int i = 0; i < placedCount; i++)
                {
                    float minDx = (badgeW + placedWs[i]) * 0.5f + 2.0f;
                    float minDy = badgeH + 1.5f;
                    if (LogicMath.Abs(desiredX - placedXs[i]) < minDx &&
                        LogicMath.Abs(candY - placedYs[i]) < minDy)
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (!overlaps)
                    return candY;
            }

            return clampedDesired;
        }

        public enum CutoffAttackerAction : byte
        {
            None = 0,
            LinkUpForwardFriendly = 1,
            MarchToGunfire = 2,
            AdvanceToObjective = 3
        }

        public static bool ShouldAllowRelayCohesionLeash(
            bool isConnectedToRadioNet,
            bool isDefendingObjective,
            bool isGarrisoned,
            bool hasActiveTask,
            float selfDistToTaskSq,
            float relayDistToTaskSq,
            float relayDist,
            float relayRadius)
        {
            if (relayRadius <= 1f || relayDist <= relayRadius * 0.85f)
                return false;

            if (isConnectedToRadioNet)
                return false;

            if (hasActiveTask && relayDistToTaskSq > selfDistToTaskSq + (20f * 20f))
                return false;

            return true;
        }

        public static CutoffAttackerAction EvaluateCutoffAttackerFailsafe(
            bool isConnectedToRadioNet,
            bool isDefendingObjective,
            bool isGarrisoned,
            bool hasActiveThreat,
            bool isRetreating,
            bool isInVehicle,
            bool hasActiveTask,
            float distToTask,
            bool hasForwardFriendlySquad,
            float forwardFriendlyDist,
            bool hasGunfireDirection,
            float gunfireDist)
        {
            if (isConnectedToRadioNet || isDefendingObjective || isGarrisoned || hasActiveThreat || isRetreating || isInVehicle)
                return CutoffAttackerAction.None;

            if (hasActiveTask && distToTask <= 30f)
                return CutoffAttackerAction.None;

            if (hasForwardFriendlySquad && forwardFriendlyDist >= 28f && forwardFriendlyDist <= 220f)
                return CutoffAttackerAction.LinkUpForwardFriendly;

            if (hasGunfireDirection && gunfireDist >= 40f && gunfireDist <= 340f)
                return CutoffAttackerAction.MarchToGunfire;

            if (hasActiveTask && distToTask > 35f)
                return CutoffAttackerAction.AdvanceToObjective;

            return CutoffAttackerAction.None;
        }

        public static bool ShouldAllowAiCovertHoldFire(
            bool isConnectedToRadioNet,
            bool isDefendingObjective,
            bool isInCutoffLinkUpWindow,
            bool wantStealthFlank,
            bool wantTacticianInfil,
            bool preferAmbushWhenAlone,
            bool isLowVisibility = false,
            float minDistToThreatOrObj = 9999f)
        {
            if (!isDefendingObjective && isInCutoffLinkUpWindow)
                return false;

            bool allowDoctrineAmbush = preferAmbushWhenAlone && !isConnectedToRadioNet && isDefendingObjective;
            if (allowDoctrineAmbush)
                return true;

            if (!(wantStealthFlank || wantTacticianInfil))
                return false;

            if (!isDefendingObjective && !isLowVisibility && minDistToThreatOrObj > 65.0f)
                return false;

            return true;
        }

        public static bool ShouldReleaseAiCovertHoldFire(
            bool expired,
            bool isEnemyAwareOfSquad,
            float leaderSuppression,
            bool leaderBleeding,
            float distToThreat,
            float distToObj,
            bool isSquadCharging,
            bool isDefendingObjective,
            float objectiveCaptureProgress,
            bool isLowVisibility,
            bool hasActiveVisualThreat)
        {
            if (expired ||
                isEnemyAwareOfSquad ||
                leaderSuppression >= 8.0f ||
                leaderBleeding ||
                distToThreat <= 36.0f ||
                distToObj <= 36.0f ||
                isSquadCharging ||
                (isDefendingObjective && objectiveCaptureProgress >= 0.35f))
            {
                return true;
            }

            if (!isDefendingObjective && !isLowVisibility && hasActiveVisualThreat && distToThreat <= 95.0f)
                return true;

            return false;
        }

        public static void ResolveHqMapSquadRoleAndTargetSource(
            bool isOnRetreatTask,
            bool hasFlankWp,
            bool isGarrison,
            bool isMountedVehicle,
            bool hasNetDirective,
            byte netDirectiveKind,
            bool hasValidNetDirectiveTarget,
            bool hasActiveFlankCorridor,
            bool hasValidFlankCorridorTarget,
            bool hasActiveBuildingStrongpoint,
            bool hasValidBuildingAnchor,
            out HqMapNetRoleCode role,
            out HqMapTargetSource targetSource)
        {
            if (isOnRetreatTask)
            {
                role = HqMapNetRoleCode.Withdraw;
                targetSource = HqMapTargetSource.CurrentTask;
                return;
            }
            if (hasFlankWp)
            {
                role = HqMapNetRoleCode.Flank;
                targetSource = HqMapTargetSource.FlankWaypointFinal;
                return;
            }
            if (isGarrison)
            {
                role = HqMapNetRoleCode.Garrison;
                targetSource = HqMapTargetSource.CurrentTask;
                return;
            }
            if (hasNetDirective && netDirectiveKind != 0)
            {
                if (netDirectiveKind == 2)
                {
                    role = HqMapNetRoleCode.Anvil;
                    targetSource = hasValidNetDirectiveTarget ? HqMapTargetSource.NetDirectiveTarget : HqMapTargetSource.CurrentTask;
                    return;
                }
                if (netDirectiveKind == 3)
                {
                    role = HqMapNetRoleCode.Flank;
                    targetSource = hasValidNetDirectiveTarget ? HqMapTargetSource.NetDirectiveTarget : HqMapTargetSource.CurrentTask;
                    return;
                }
                if (netDirectiveKind == 4)
                {
                    role = HqMapNetRoleCode.Withdraw;
                    targetSource = hasValidNetDirectiveTarget ? HqMapTargetSource.NetDirectiveTarget : HqMapTargetSource.CurrentTask;
                    return;
                }
                if (netDirectiveKind == 1)
                {
                    role = HqMapNetRoleCode.Advance;
                    targetSource = HqMapTargetSource.CurrentTask;
                    return;
                }
            }
            if (!isMountedVehicle && hasActiveFlankCorridor)
            {
                role = HqMapNetRoleCode.Flank;
                targetSource = hasValidFlankCorridorTarget ? HqMapTargetSource.FlankCorridorTarget : HqMapTargetSource.CurrentTask;
                return;
            }
            if (!isMountedVehicle && hasActiveBuildingStrongpoint)
            {
                role = HqMapNetRoleCode.Building;
                targetSource = hasValidBuildingAnchor ? HqMapTargetSource.BuildingAnchor : HqMapTargetSource.CurrentTask;
                return;
            }

            role = HqMapNetRoleCode.Advance;
            targetSource = HqMapTargetSource.CurrentTask;
        }

        public static bool ShouldTreatHqMapTaskAsStale(
            bool isMissionTask,
            bool missionTaskEnabled,
            bool isPhaseBackedObjective,
            bool hasActivePhaseObjectives,
            bool inActivePhase,
            bool isClearAreaTask,
            bool clearAreaCompleted,
            bool clearAreaExpired)
        {
            if (ShouldRejectRetiredMissionTaskInCanStillAttract(
                    isMissionTask,
                    missionTaskEnabled,
                    isPhaseBackedObjective,
                    hasActivePhaseObjectives,
                    inActivePhase))
            {
                return true;
            }
            return isClearAreaTask && (clearAreaCompleted || clearAreaExpired);
        }

        public static bool ShouldHideVanillaMiniMapOrderIcon(
            bool modEnabled,
            bool hqOverlayEnabled,
            bool hideSettingEnabled,
            bool isLocalPlayerSquad,
            bool isLocalPlayerLeader,
            PlayerHqMapLinkMode linkMode)
        {
            return modEnabled &&
                   hqOverlayEnabled &&
                   hideSettingEnabled &&
                   isLocalPlayerSquad &&
                   !isLocalPlayerLeader &&
                   linkMode != PlayerHqMapLinkMode.NoSignal;
        }

        public static string FormatMinimalPlayerSquadOrderLine(
            string callsign,
            HqMapNetRoleCode role,
            string targetLabel,
            bool hasEntry)
        {
            string cleanCallsign = string.IsNullOrWhiteSpace(callsign) ? "Squad" : callsign.Trim();
            if (!hasEntry)
                return $"YOUR SQUAD ({cleanCallsign}): Awaiting HQ Task";

            string roleWord;
            switch (role)
            {
                case HqMapNetRoleCode.Anvil: roleWord = "ANVIL"; break;
                case HqMapNetRoleCode.Flank: roleWord = "FLANK"; break;
                case HqMapNetRoleCode.Garrison: roleWord = "GARR"; break;
                case HqMapNetRoleCode.Building: roleWord = "BLDG"; break;
                case HqMapNetRoleCode.Withdraw: roleWord = "WDRW"; break;
                default: roleWord = "PUSH"; break;
            }

            string cleanTarget = string.IsNullOrWhiteSpace(targetLabel) ? "Current Objective" : targetLabel.Trim();
            return $"YOUR SQUAD ({cleanCallsign}): {roleWord} -> {cleanTarget}";
        }

        public static bool ShouldRejectHillsideWideFlankWaypoint(
            float leaderY,
            float targetY,
            float flatDistLeaderToTarget,
            float projectedWpY,
            float flatDistWpToTarget,
            bool projectedWpUnderground)
        {
            if (projectedWpUnderground)
                return true;

            float climbNeeded = targetY - leaderY;
            if (climbNeeded >= 7.0f)
            {
                if (projectedWpY < leaderY - 3.5f)
                    return true;

                if ((targetY - projectedWpY) >= 12.0f && flatDistWpToTarget <= 45.0f)
                    return true;

                if (climbNeeded >= 8.0f && flatDistLeaderToTarget <= 75.0f && projectedWpY <= leaderY + 1.0f)
                    return true;
            }

            return false;
        }

        public static bool ShouldEvaluateSquadHillsideStall(float distToObj, float objDeltaY)
        {
            return distToObj > 32.0f || (objDeltaY >= 8.0f && distToObj > 10.0f);
        }
    }
}
