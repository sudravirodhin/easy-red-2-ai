using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace EasyRed2HumanAI
{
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
        TacticalRetreatsAndRegroup = 1u << 17
    }

    public enum CompatModTier
    {
        CleanCompanion,
        GameplayCompanion,
        HeavyOverhaul,
        UnknownThirdParty
    }

    /// <summary>
    /// Detects companion and overhaul BepInEx plugins at startup, automatically yields overlapping
    /// Battle Hardened features without mutating user .cfg entries, and bridges live bot state with AI Rescue System.
    /// </summary>
    public static class ModCompat
    {
        private const int BitCount = 18;
        private const string AiRescueGuid = "2ndarium.Rescue.System";
        private const string DeathScreenEffectGuid = "er2.deathscreen.effect";
        private const string ImmersiveHudGuid = "cochonnes.er2.immersivehud";

        private readonly struct ModRule
        {
            public readonly string Guid;
            public readonly string NamePrefix;
            public readonly string ShortName;
            public readonly CompatModTier Tier;
            public readonly CompatYieldFlags YieldFlags;
            public readonly string HotkeyNote;

            public ModRule(
                string guid,
                string shortName,
                CompatModTier tier,
                CompatYieldFlags yieldFlags,
                string hotkeyNote = null,
                string namePrefix = null)
            {
                Guid = guid;
                NamePrefix = namePrefix;
                ShortName = shortName;
                Tier = tier;
                YieldFlags = yieldFlags;
                HotkeyNote = hotkeyNote;
            }
        }

        private readonly struct DetectedModInfo
        {
            public readonly string Guid;
            public readonly string ShortName;
            public readonly string Version;
            public readonly CompatModTier Tier;
            public readonly CompatYieldFlags YieldFlags;
            public readonly string HotkeyNote;

            public DetectedModInfo(string guid, string shortName, string version, CompatModTier tier, CompatYieldFlags yieldFlags, string hotkeyNote)
            {
                Guid = guid;
                ShortName = shortName;
                Version = version;
                Tier = tier;
                YieldFlags = yieldFlags;
                HotkeyNote = hotkeyNote;
            }
        }

        private static readonly ModRule[] KnownModRules =
        {
            // Gameplay Companions (narrow overlap, clean Harmony chaining)
            new ModRule(
                AiRescueGuid,
                "AI Rescue",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.BuddyCasualtyDragging | CompatYieldFlags.AntiDogpileMedicTriage),
            new ModRule(
                "com.stixsworldhd.easyred2.ungodlyballistics",
                "UngodlyBallistics",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.RealisticVehicleArmor,
                "F7 (Dogtag Archive)"),

            // Heavy Overhauls (yield overlapping AI/vehicle subsystems; Smart NativeDetours fallback per-method)
            new ModRule(
                "er2realismfixesnoverhaul",
                "Realism Overhaul",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.RealisticVehicleArmor |
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.CombinedArmsPrioritySupport |
                CompatYieldFlags.SmartVehicleAmmoSelection |
                CompatYieldFlags.VehicleRoadAndClearPathing |
                CompatYieldFlags.UrgentVehicleCruiseSpeed |
                CompatYieldFlags.ProactiveEmplacementStaffing,
                "F7 (Dogtag Archive)"),
            new ModRule(
                "AdvancedCombatMovement",
                "ACM",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.FriendlyVehicleRightOfWay |
                CompatYieldFlags.LiveGrenadeReflexes |
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.TacticalReloadAndBipodCancel |
                CompatYieldFlags.QuickTapSpot |
                CompatYieldFlags.VehicleRoadAndClearPathing |
                CompatYieldFlags.UrgentVehicleCruiseSpeed,
                "F9 (Reload Config)"),
            new ModRule(
                "com.stixsworldhd.easyred2.ungodlyai",
                "UngodlyAI",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.AdaptiveAiTickScaling |
                CompatYieldFlags.MacroObjectiveDirector |
                CompatYieldFlags.AntiStacking |
                CompatYieldFlags.TacticalRetreatsAndRegroup |
                CompatYieldFlags.CombinedArmsPrioritySupport,
                "F6 (Feature Menu)"),

            // Clean Companions (0 functional hook yield required; HarmonyX chains cleanly)
            new ModRule("drax.ER2_GunplayOverhaul", "Gunplay Overhaul", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_ImpactFX", "ImpactFX", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_FleshWounds", "Flesh Wounds", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_Gore", "BloodWorks Gore", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_DeathAnimations", "Death Anims", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_ReactiveRagdoll", "Reactive Ragdoll", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_RemoveStains", "Remove Stains", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_RealisticEffects", "Realistic Effects", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.community.cinematicbleedout", "Cinematic Bleedout", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_BetterScopes", "Better Scopes", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.turrettraversespeeds", "Turret Traverse", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6/F8 (diagnostics)"),
            new ModRule("com.stixsworldhd.easyred2.ungodlygfx", "UngodlyGFX", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8 (Master Toggle)"),
            new ModRule("com.stixsworldhd.easyred2.killstreakannouncer", "Killstreak", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("easyred2.customaudio", "CustomAudio", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("liam.easyred2.audio.workbench", "Audio Workbench", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6/F7 (Config/Dogtags)"),
            new ModRule(DeathScreenEffectGuid, "Lights-Out Death", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8 (Master Toggle)"),
            new ModRule("com.er2.modmanager", "ER2 Mod Manager", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.modmanager", "ER2 Mod Manager", CompatModTier.CleanCompanion, CompatYieldFlags.None),

            // Cochonnes Dynamic ER2 modular suite (Nexus #72)
            new ModRule(ImmersiveHudGuid, "Immersive HUD", CompatModTier.GameplayCompanion, CompatYieldFlags.TacticalReloadAndBipodCancel, "M (Topo/Atlas Map)"),
            new ModRule("cochonnes.er2.dynamicweather", "Dynamic Weather", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.immersiveeffects", "Immersive Effects", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.advancedmedic", "Advanced Medic", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.enhancedactions", "Enhanced Actions", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.enhancedtps", "Enhanced TPS", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.rebuild", "ER2 Rebuild", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.scoretracker", "Score Tracker", CompatModTier.CleanCompanion, CompatYieldFlags.None),

            // Third-party AI & combat plugins observed in community logs (NamePrefix fallback covers arbitrary author GUIDs)
            new ModRule(null, "Grenade Avoidance", CompatModTier.GameplayCompanion, CompatYieldFlags.LiveGrenadeReflexes, null, "ER2 Grenade Avoidance"),
            new ModRule(null, "AI Tank Ignore", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "AI Tank Ignore"),
            new ModRule(null, "ER2 Survivability", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Survivability"),
            new ModRule(null, "ER2 AI Food", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 AI Food"),
            new ModRule(null, "ER2 Combat Tweaks", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Combat Tweaks"),
            new ModRule(null, "Reinforcement", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Reinforcement Easy Red 2"),
            new ModRule(null, "Max Units & Tickets", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Max Units"),
            new ModRule(null, "Free Aim", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Free Aim"),
            new ModRule(null, "Universal Recoil", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Universal Recoil Control"),
            new ModRule(null, "Workshop Loader", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 - Local Workshop Loader")
        };

        /// <summary>
        /// Resolves a loaded BepInEx plugin against KnownModRules using exact GUID priority first,
        /// falling back to case-insensitive metadata NamePrefix when GUID varies or is unknown.
        /// </summary>
        internal static int MatchKnownModRuleIndex(string guid, string pluginName)
        {
            if (!string.IsNullOrWhiteSpace(guid))
            {
                for (int i = 0; i < KnownModRules.Length; i++)
                {
                    string ruleGuid = KnownModRules[i].Guid;
                    if (!string.IsNullOrEmpty(ruleGuid) &&
                        string.Equals(guid, ruleGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(pluginName))
            {
                string trimmedName = pluginName.Trim();
                for (int i = 0; i < KnownModRules.Length; i++)
                {
                    string prefix = KnownModRules[i].NamePrefix;
                    if (!string.IsNullOrEmpty(prefix) &&
                        trimmedName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        private static readonly string[] _bitOwners = new string[BitCount];
        private static readonly List<DetectedModInfo> _detectedMods = new List<DetectedModInfo>(16);
        private static readonly Dictionary<ConfigEntry<bool>, CompatYieldFlags> _entryToFlag = new Dictionary<ConfigEntry<bool>, CompatYieldFlags>(BitCount + 4);

        private static CompatYieldFlags _detectedYieldMask;
        private static CompatYieldFlags _sessionOverrideMask;
        private static CompatYieldFlags _activeYieldMask;
        private static bool _nativeDetoursYieldedAtStartup;
        private static bool _initialized;

        // Live AI Rescue System delegates (zero allocation / zero reflection during gameplay ticks)
        private static bool _hasAiRescueBridge;
        private static Func<int> _aiRescueByRescuerCount;
        private static Func<int, bool> _aiRescueByRescuerContains;
        private static Func<int> _aiRescueByEscortCount;
        private static Func<int, bool> _aiRescueByEscortContains;
        private static Func<int> _aiRescueMedicCallsCount;
        private static Func<int, bool> _aiRescueMedicCallsContains;

        // Live Lights-Out Death Effect bridge (zero-alloc static bool field access)
        private static bool _hasDeathScreenEffectBridge;
        private static AccessTools.FieldRef<bool> _deathScreenEffectActiveRef;

        // Live Cochonnes ER2ImmersiveHUD bridge (zero-alloc static field/delegate access)
        private static bool _hasImmersiveHudBridge;
        private static AccessTools.FieldRef<bool> _ihFullMapIsOpenRef;
        private static AccessTools.FieldRef<UnityEngine.RectTransform> _ihFullMapViewRtRef;
        private static AccessTools.FieldRef<UnityEngine.RectTransform> _ihFullMapContentRtRef;
        private static AccessTools.FieldRef<UnityEngine.Camera> _ihFullMapUiCamRef;
        private static AccessTools.FieldRef<float> _ihFullMapZoomRef;
        private static AccessTools.FieldRef<UnityEngine.CanvasGroup> _ihFullMapViewGroupRef;
        private static Func<UnityEngine.Vector4> _ihGetMapRectFn;

        // Live BloodWorks v2.0.0 bridge (ER2_ImpactFXBW + ER2_GoreBW occlusion & queue sorting)
        private static PluginInfo _impactFxPluginInfo;
        private static PluginInfo _gorePluginInfo;
        private static bool _bloodWorksV2Attempted;
        private static int _bloodWorksV2HooksArmed;
        private static FieldInfo _bwSprayMatField;
        private static FieldInfo _bwDriverFluidsField;
        private static FieldInfo _bwDriverDecalsField;
        private static readonly HashSet<IntPtr> _bwNormalizedMatPtrs = new HashSet<IntPtr>(32);

        public static bool HasHeavyOverhaul { get; private set; }
        public static bool HasBloodWorksV2 => _impactFxPluginInfo != null || _gorePluginInfo != null;
        public static int BloodWorksV2HooksArmed => _bloodWorksV2HooksArmed;
        public static int DetectedOtherModCount { get; private set; }
        public static int DetectedYieldedHookCount { get; private set; }
        public static int ActiveYieldedHookCount { get; private set; }
        public static int NativeDetoursInstalled { get; private set; }
        public static int SmartDetourFallbacks { get; private set; }
        public static int SkippedYieldedHotHooks { get; private set; }
        public static bool HasSessionOverrides => _sessionOverrideMask != CompatYieldFlags.None;
        public static bool IsAutoCompatEnabled => VisionConfig.EnableAutoModCompatibility == null || VisionConfig.EnableAutoModCompatibility.Value;
        public static string BannerText { get; private set; } = string.Empty;

        public static void Initialize(ManualLogSource log)
        {
            _detectedMods.Clear();
            Array.Clear(_bitOwners, 0, _bitOwners.Length);
            _entryToFlag.Clear();
            _detectedYieldMask = CompatYieldFlags.None;
            _sessionOverrideMask = CompatYieldFlags.None;
            _activeYieldMask = CompatYieldFlags.None;
            _nativeDetoursYieldedAtStartup = false;
            HasHeavyOverhaul = false;
            DetectedOtherModCount = 0;
            DetectedYieldedHookCount = 0;
            ActiveYieldedHookCount = 0;
            NativeDetoursInstalled = 0;
            SmartDetourFallbacks = 0;
            SkippedYieldedHotHooks = 0;
            BannerText = string.Empty;
            ResetAiRescueBridge();
            ResetDeathScreenEffectBridge();
            ResetImmersiveHudBridge();
            ResetBloodWorksV2Bridge();

            RegisterEntryMappings();

            PluginInfo aiRescuePlugin = null;
            PluginInfo deathScreenPlugin = null;
            PluginInfo immersiveHudPlugin = null;

            try
            {
                IL2CPPChainloader chainloader = IL2CPPChainloader.Instance;
                Dictionary<string, PluginInfo> plugins = chainloader != null ? chainloader.Plugins : null;
                if (plugins != null)
                {
                    foreach (KeyValuePair<string, PluginInfo> kv in plugins)
                    {
                        string guid = kv.Key;
                        if (string.IsNullOrWhiteSpace(guid) ||
                            string.Equals(guid, Plugin.PluginGuid, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(guid, "com.antigravity.easyred2.benchrunner", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        PluginInfo pInfo = kv.Value;
                        string ver = "?";
                        string rawPluginName = null;
                        if (pInfo != null && pInfo.Metadata != null)
                        {
                            rawPluginName = pInfo.Metadata.Name;
                            object verObj = pInfo.Metadata.GetType().GetProperty("Version")?.GetValue(pInfo.Metadata, null);
                            if (verObj != null)
                                ver = verObj.ToString();
                        }

                        int matchedIdx = MatchKnownModRuleIndex(guid, rawPluginName);
                        if (matchedIdx >= 0)
                        {
                            ModRule rule = KnownModRules[matchedIdx];
                            _detectedMods.Add(new DetectedModInfo(guid, rule.ShortName, ver, rule.Tier, rule.YieldFlags, rule.HotkeyNote));
                            if (rule.Tier == CompatModTier.HeavyOverhaul)
                                HasHeavyOverhaul = true;
                            RecordBitOwners(rule.YieldFlags, rule.ShortName);
                            _detectedYieldMask |= rule.YieldFlags;

                            if (!string.IsNullOrEmpty(rule.Guid))
                            {
                                if (string.Equals(rule.Guid, AiRescueGuid, StringComparison.OrdinalIgnoreCase))
                                    aiRescuePlugin = pInfo;
                                else if (string.Equals(rule.Guid, DeathScreenEffectGuid, StringComparison.OrdinalIgnoreCase))
                                    deathScreenPlugin = pInfo;
                                else if (string.Equals(rule.Guid, ImmersiveHudGuid, StringComparison.OrdinalIgnoreCase))
                                    immersiveHudPlugin = pInfo;
                                else if (string.Equals(rule.Guid, "ER2_ImpactFX", StringComparison.OrdinalIgnoreCase))
                                    _impactFxPluginInfo = pInfo;
                                else if (string.Equals(rule.Guid, "ER2_Gore", StringComparison.OrdinalIgnoreCase))
                                    _gorePluginInfo = pInfo;
                            }
                        }
                        else
                        {
                            string pluginName = !string.IsNullOrWhiteSpace(rawPluginName) ? rawPluginName : guid;
                            _detectedMods.Add(new DetectedModInfo(guid, TrimUnknownName(pluginName), ver, CompatModTier.UnknownThirdParty, CompatYieldFlags.None, null));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                log?.LogWarning($"[ModCompat] Chainloader inspection failed cleanly: {ex.Message}");
            }

            DetectedOtherModCount = _detectedMods.Count;
            DetectedYieldedHookCount = CountBits(_detectedYieldMask);
            _initialized = true;

            if (aiRescuePlugin != null)
                TryBindAiRescueBridge(aiRescuePlugin, log);
            if (deathScreenPlugin != null)
                TryBindDeathScreenEffectBridge(deathScreenPlugin, log);
            if (immersiveHudPlugin != null)
                TryBindImmersiveHudBridge(immersiveHudPlugin, log);

            RefreshActiveMask();
            _nativeDetoursYieldedAtStartup = IsYielded(CompatYieldFlags.NativeDetours);

            if (DetectedOtherModCount > 0 && log != null)
                LogStartupSummary(log);
        }

        private static void RegisterEntryMappings()
        {
            MapEntry(VisionConfig.EnableNativeDetours, CompatYieldFlags.NativeDetours);
            MapEntry(VisionConfig.EnableBuddyCasualtyDragging, CompatYieldFlags.BuddyCasualtyDragging);
            MapEntry(VisionConfig.EnableAntiDogpileMedicTriage, CompatYieldFlags.AntiDogpileMedicTriage);
            MapEntry(VisionConfig.EnableRealisticVehicleArmorAndTopAttack, CompatYieldFlags.RealisticVehicleArmor);
            MapEntry(VisionConfig.EnableFriendlyVehicleRightOfWay, CompatYieldFlags.FriendlyVehicleRightOfWay);
            MapEntry(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair);
            MapEntry(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes);
            MapEntry(VisionConfig.EnableTacticalReloadAndBipodCancel, CompatYieldFlags.TacticalReloadAndBipodCancel);
            MapEntry(VisionConfig.EnableQuickTapSpot, CompatYieldFlags.QuickTapSpot);
            MapEntry(VisionConfig.EnableVehicleRoadAndClearPathing, CompatYieldFlags.VehicleRoadAndClearPathing);
            MapEntry(VisionConfig.EnableUrgentVehicleCruiseSpeed, CompatYieldFlags.UrgentVehicleCruiseSpeed);
            MapEntry(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport);
            MapEntry(VisionConfig.EnableArmorObjectiveStandoff, CompatYieldFlags.CombinedArmsPrioritySupport);
            MapEntry(VisionConfig.EnableSmartVehicleAmmoSelection, CompatYieldFlags.SmartVehicleAmmoSelection);
            MapEntry(VisionConfig.EnableProactiveEmplacementStaffing, CompatYieldFlags.ProactiveEmplacementStaffing);
            MapEntry(VisionConfig.EnableAdaptiveAiTickScaling, CompatYieldFlags.AdaptiveAiTickScaling);
            MapEntry(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector);
            MapEntry(VisionConfig.EnableCoordinatedCounterattacks, CompatYieldFlags.MacroObjectiveDirector);
            MapEntry(VisionConfig.EnableAntiStacking, CompatYieldFlags.AntiStacking);
            MapEntry(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup);
            MapEntry(VisionConfig.EnableCoordinatedChargeDiscipline, CompatYieldFlags.TacticalRetreatsAndRegroup);
        }

        private static void MapEntry(ConfigEntry<bool> entry, CompatYieldFlags flag)
        {
            if (entry != null)
                _entryToFlag[entry] = flag;
        }

        private static void RecordBitOwners(CompatYieldFlags flags, string ownerShort)
        {
            uint mask = (uint)flags;
            for (int bit = 0; bit < BitCount; bit++)
            {
                if ((mask & (1u << bit)) == 0u)
                    continue;
                string existing = _bitOwners[bit];
                if (string.IsNullOrEmpty(existing))
                    _bitOwners[bit] = ownerShort;
                else if (existing.IndexOf(ownerShort, StringComparison.OrdinalIgnoreCase) < 0)
                    _bitOwners[bit] = existing + " + " + ownerShort;
            }
        }

        private static string TrimUnknownName(string name)
        {
            string trimmed = name.Trim();
            return trimmed.Length > 22 ? trimmed.Substring(0, 19) + "..." : trimmed;
        }

        private static int CountBits(CompatYieldFlags flags)
        {
            uint v = (uint)flags;
            int count = 0;
            while (v != 0u)
            {
                count += (int)(v & 1u);
                v >>= 1;
            }
            return count;
        }

        private static int BitIndexOf(CompatYieldFlags singleBit)
        {
            uint v = (uint)singleBit;
            for (int i = 0; i < BitCount; i++)
            {
                if ((v & (1u << i)) != 0u)
                    return i;
            }
            return -1;
        }

        public static void RefreshActiveMask()
        {
            if (IsAutoCompatEnabled)
            {
                _activeYieldMask = _detectedYieldMask & ~_sessionOverrideMask;
                if (_nativeDetoursYieldedAtStartup)
                    _activeYieldMask |= CompatYieldFlags.NativeDetours;
            }
            else
            {
                _activeYieldMask = CompatYieldFlags.None;
            }

            ActiveYieldedHookCount = CountBits(_activeYieldMask);
            RebuildBannerText();
        }

        public static void RecordSmartDetourStats(int installedNative, int harmonyFallbacks, int skippedYieldedHotHooks)
        {
            NativeDetoursInstalled = installedNative;
            SmartDetourFallbacks = harmonyFallbacks;
            SkippedYieldedHotHooks = skippedYieldedHotHooks;
            RebuildBannerText();
        }

        private static void RebuildBannerText()
        {
            if (DetectedOtherModCount <= 0)
            {
                BannerText = string.Empty;
                return;
            }

            StringBuilder modsSb = new StringBuilder(96);
            int maxListed = DetectedOtherModCount <= 4 ? DetectedOtherModCount : 3;
            for (int i = 0; i < maxListed; i++)
            {
                if (i > 0) modsSb.Append(", ");
                modsSb.Append(_detectedMods[i].ShortName);
            }
            if (DetectedOtherModCount > maxListed)
                modsSb.Append($" (+{DetectedOtherModCount - maxListed} more)");

            if (!IsAutoCompatEnabled)
            {
                BannerText = $"Auto-Compat OFF (Manual): {modsSb} | All Battle Hardened toggles under user control";
            }
            else if (ActiveYieldedHookCount > 0)
            {
                string prefix = HasHeavyOverhaul ? "Overhaul Stack" : "Auto-Compat Active";
                string detourNote = NativeDetoursInstalled > 0
                    ? $" ({NativeDetoursInstalled}/20 NativeDetours)"
                    : " (100% Harmony)";
                string ovNote = _sessionOverrideMask != CompatYieldFlags.None ? $" | {CountBits(_sessionOverrideMask)} override" : "";
                BannerText = $"{prefix}: {modsSb} | {ActiveYieldedHookCount} yielded{detourNote}{ovNote}";
            }
            else
            {
                BannerText = $"Auto-Compat: {modsSb} — 0 hook yields (clean Harmony chaining)";
            }

            if (BannerText.Length > 118)
                BannerText = BannerText.Substring(0, 115) + "...";
        }

        private static void LogStartupSummary(ManualLogSource log)
        {
            StringBuilder modList = new StringBuilder(256);
            StringBuilder hotkeyList = new StringBuilder(128);
            for (int i = 0; i < _detectedMods.Count; i++)
            {
                DetectedModInfo m = _detectedMods[i];
                if (i > 0) modList.Append(", ");
                modList.Append($"{m.ShortName} v{m.Version} [{m.Tier}]");
                if (!string.IsNullOrEmpty(m.HotkeyNote))
                {
                    if (hotkeyList.Length > 0) hotkeyList.Append(", ");
                    hotkeyList.Append($"{m.ShortName} -> {m.HotkeyNote}");
                }
            }

            log.LogInfo($"[ModCompat] Detected {DetectedOtherModCount} other plugin(s): {modList}");
            if (IsAutoCompatEnabled && DetectedYieldedHookCount > 0)
            {
                string detourNote = _nativeDetoursYieldedAtStartup
                    ? "NativeDetours auto-yielded (running 100% HarmonyX chaining)."
                    : "Per-method Smart NativeDetours active (automatic HarmonyX fallback only on contested targets).";
                log.LogInfo($"[ModCompat] Auto-Compat ON: {DetectedYieldedHookCount} overlapping feature flag(s) yielded without modifying .cfg. {detourNote}");
            }
            else if (!IsAutoCompatEnabled)
            {
                log.LogWarning($"[ModCompat] Auto-Compat OFF in config: {DetectedYieldedHookCount} potential overlap(s) left under manual .cfg control.");
            }
            else
            {
                log.LogInfo("[ModCompat] All detected mods are Clean Companions — 0 feature yields needed.");
            }

            if (hotkeyList.Length > 0)
                log.LogInfo($"[ModCompat] Shared hotkey heads-up (rebindable in .cfg): {hotkeyList}");
        }

        private static void ResetAiRescueBridge()
        {
            _hasAiRescueBridge = false;
            _aiRescueByRescuerCount = null;
            _aiRescueByRescuerContains = null;
            _aiRescueByEscortCount = null;
            _aiRescueByEscortContains = null;
            _aiRescueMedicCallsCount = null;
            _aiRescueMedicCallsContains = null;
        }

        private static Assembly ResolvePluginAssembly(PluginInfo plugin, string assemblyPrefix)
        {
            Assembly asm = plugin?.Instance?.GetType().Assembly;
            if (asm != null)
                return asm;

            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                string asmName = loaded[i].GetName().Name;
                if (!string.IsNullOrEmpty(asmName) && asmName.StartsWith(assemblyPrefix, StringComparison.OrdinalIgnoreCase))
                    return loaded[i];
            }

            return null;
        }

        private static void ResetDeathScreenEffectBridge()
        {
            _hasDeathScreenEffectBridge = false;
            _deathScreenEffectActiveRef = null;
        }

        private static void TryBindDeathScreenEffectBridge(PluginInfo deathScreenPlugin, ManualLogSource log)
        {
            try
            {
                Assembly dsAsm = ResolvePluginAssembly(deathScreenPlugin, "ER2DeathScreenEffect");
                if (dsAsm == null)
                {
                    log?.LogWarning("[ModCompat] Lights-Out Death Effect detected, but assembly could not be resolved for live bridge.");
                    return;
                }

                Type effectType = dsAsm.GetType("ER2DeathScreenEffect.DeathScreenEffect", false);
                FieldInfo activeField = effectType?.GetField("_active", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (activeField == null || activeField.FieldType != typeof(bool))
                {
                    log?.LogWarning("[ModCompat] Lights-Out Death Effect missing ER2DeathScreenEffect.DeathScreenEffect._active; overlay sync inactive.");
                    return;
                }

                _deathScreenEffectActiveRef = AccessTools.StaticFieldRefAccess<bool>(activeField);
                _hasDeathScreenEffectBridge = _deathScreenEffectActiveRef != null;
                if (_hasDeathScreenEffectBridge)
                    log?.LogInfo("[ModCompat] Lights-Out Death Effect live bridge: ACTIVE (DeathPanel attribution preserved over blackout)");
            }
            catch (Exception ex)
            {
                ResetDeathScreenEffectBridge();
                log?.LogWarning($"[ModCompat] Lights-Out Death Effect live bridge skipped: {ex.Message}");
            }
        }

        private static void ResetImmersiveHudBridge()
        {
            _hasImmersiveHudBridge = false;
            _ihFullMapIsOpenRef = null;
            _ihFullMapViewRtRef = null;
            _ihFullMapContentRtRef = null;
            _ihFullMapUiCamRef = null;
            _ihFullMapZoomRef = null;
            _ihFullMapViewGroupRef = null;
            _ihGetMapRectFn = null;
        }

        private static void ResetBloodWorksV2Bridge()
        {
            _impactFxPluginInfo = null;
            _gorePluginInfo = null;
            _bloodWorksV2Attempted = false;
            _bloodWorksV2HooksArmed = 0;
            _bwSprayMatField = null;
            _bwDriverFluidsField = null;
            _bwDriverDecalsField = null;
            _bwNormalizedMatPtrs.Clear();
        }

        internal static void EnsureBloodWorksV2BridgeArmed(Harmony harmony, ManualLogSource log)
        {
            if (_bloodWorksV2Attempted || harmony == null)
                return;

            Assembly impactAsm = ResolvePluginAssembly(_impactFxPluginInfo, "ER2_ImpactFXBW") ?? ResolvePluginAssembly(null, "ER2_ImpactFX");
            Assembly goreAsm = ResolvePluginAssembly(_gorePluginInfo, "ER2_GoreBW") ?? ResolvePluginAssembly(null, "ER2_Gore");
            if (impactAsm == null && goreAsm == null)
                return;

            _bloodWorksV2Attempted = true;
            int armed = 0;
            const BindingFlags anyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags anyInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            if (impactAsm != null)
            {
                try
                {
                    Type exitBridge = impactAsm.GetType("ER2_ImpactFX.ExitSprayBridge", false);
                    MethodInfo mSpawnExit = exitBridge?.GetMethod("SpawnExit", anyStatic);
                    if (mSpawnExit != null)
                    {
                        harmony.Patch(mSpawnExit, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwSpawnExitPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks ExitSprayBridge patch skipped: {ex.Message}"); }

                try
                {
                    Type volSpray = impactAsm.GetType("ER2_ImpactFX.VolumetricExitSpray", false);
                    MethodInfo mTrySpawn = volSpray?.GetMethod("TrySpawn", anyStatic);
                    if (mTrySpawn != null)
                    {
                        harmony.Patch(mTrySpawn, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwVolumetricTrySpawnPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks VolumetricExitSpray patch skipped: {ex.Message}"); }

                try
                {
                    Type onEnableSpray = impactAsm.GetType("ER2_ImpactFX.ImpactFXManager_OnEnable_SpawnSpray", false);
                    MethodInfo mPostfixBody = onEnableSpray?.GetMethod("PostfixBody", anyStatic);
                    if (mPostfixBody != null)
                    {
                        harmony.Patch(mPostfixBody, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwOnEnableSpawnSprayPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks ImpactFXManager_OnEnable patch skipped: {ex.Message}"); }

                try
                {
                    Type sprayPatches = impactAsm.GetType("ER2_ImpactFX.SprayPatches", false);
                    _bwSprayMatField = sprayPatches?.GetField("_material", anyStatic);
                    MethodInfo mOnHit = sprayPatches?.GetMethod("OnSoldierHit", anyStatic);
                    if (mOnHit != null)
                    {
                        harmony.Patch(mOnHit, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwSprayOnSoldierHitPrefix)));
                        armed++;
                    }
                    MethodInfo mApplyTuning = sprayPatches?.GetMethod("ApplyMaterialTuning", anyStatic);
                    if (mApplyTuning != null)
                    {
                        harmony.Patch(mApplyTuning, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwApplyMaterialTuningPostfix)));
                        armed++;
                    }
                    if (_bwSprayMatField != null)
                        BwApplyMaterialTuningPostfix();
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks SprayPatches patch skipped: {ex.Message}"); }

                try
                {
                    Type volDriver = impactAsm.GetType("ER2_ImpactFX.VolumetricBloodDriver", false);
                    _bwDriverFluidsField = volDriver?.GetField("_fluids", anyInst);
                    _bwDriverDecalsField = volDriver?.GetField("_decals", anyInst);
                    MethodInfo mBegin = volDriver?.GetMethod("Begin", anyInst);
                    if (mBegin != null && (_bwDriverFluidsField != null || _bwDriverDecalsField != null))
                    {
                        harmony.Patch(mBegin, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwVolumetricDriverBeginPostfix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks VolumetricBloodDriver patch skipped: {ex.Message}"); }
            }

            if (goreAsm != null)
            {
                try
                {
                    Type fogFadePatch = goreAsm.GetType("ER2_Gore.LimbLeftoverManager_Start_FogFade", false);
                    MethodInfo mFogPostfix = fogFadePatch?.GetMethod("Postfix", anyStatic);
                    if (mFogPostfix != null)
                    {
                        harmony.Patch(mFogPostfix, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwGoreFogFadePostfix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks Gore FogFade patch skipped: {ex.Message}"); }
            }

            _bloodWorksV2HooksArmed = armed;
            if (armed > 0)
                log?.LogInfo($"[ModCompat] BloodWorks v2.0.0 detected: armed {armed} blood smoke/water occlusion bridge hook(s).");
        }

        private static bool IsBloodPointOccluded(UnityEngine.Vector3 worldPos)
        {
            if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                return false;

            if (!AiCore.TryGetActiveCameraPosition(out UnityEngine.Vector3 camPos))
                return false;

            if (AiCore.IsPointOccludedByWaterOrSmoke(camPos, worldPos))
            {
                VeteranAndTacticsPatches.BloodSmokeWaterOccludedCount++;
                return true;
            }
            return false;
        }

        private static bool BwSpawnExitPrefix(UnityEngine.Vector3 __0)
        {
            try { return !IsBloodPointOccluded(__0); } catch { return true; }
        }

        private static bool BwVolumetricTrySpawnPrefix(UnityEngine.Vector3 __0, ref bool __result)
        {
            try
            {
                if (IsBloodPointOccluded(__0))
                {
                    __result = false;
                    return false;
                }
            }
            catch { }
            return true;
        }

        private static bool BwOnEnableSpawnSprayPrefix(ImpactFXManager __0)
        {
            try
            {
                if (__0 != null && __0.Pointer != IntPtr.Zero && IsBloodPointOccluded(__0.transform.position))
                    return false;
            }
            catch { }
            return true;
        }

        private static bool BwSprayOnSoldierHitPrefix(UnityEngine.Vector3 __0)
        {
            try { return !IsBloodPointOccluded(__0); } catch { return true; }
        }

        private static void BwApplyMaterialTuningPostfix()
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value || _bwSprayMatField == null)
                    return;

                UnityEngine.Material mat = _bwSprayMatField.GetValue(null) as UnityEngine.Material;
                if (mat != null && mat.Pointer != IntPtr.Zero)
                    VeteranAndTacticsPatches.NormalizeSingleBloodMaterial(mat, targetQueue: 2910, trackForRestore: false);
            }
            catch { }
        }

        private static void BwNormalizeRendererArray(UnityEngine.Renderer[] renderers, int targetQueue, bool lowerSortOrder)
        {
            if (renderers == null)
                return;

            for (int i = 0; i < renderers.Length; i++)
            {
                UnityEngine.Renderer r = renderers[i];
                if (r == null || r.Pointer == IntPtr.Zero)
                    continue;

                if (lowerSortOrder && r.sortingOrder > -20)
                    r.sortingOrder = -20;

                UnityEngine.Material sm = r.sharedMaterial;
                if (sm != null && sm.Pointer != IntPtr.Zero && _bwNormalizedMatPtrs.Add(sm.Pointer))
                    VeteranAndTacticsPatches.NormalizeSingleBloodMaterial(sm, targetQueue, trackForRestore: false);

                var mats = r.sharedMaterials;
                if (mats != null)
                {
                    for (int m = 0; m < mats.Length; m++)
                    {
                        UnityEngine.Material mm = mats[m];
                        if (mm != null && mm.Pointer != IntPtr.Zero && _bwNormalizedMatPtrs.Add(mm.Pointer))
                            VeteranAndTacticsPatches.NormalizeSingleBloodMaterial(mm, targetQueue, trackForRestore: false);
                    }
                }
            }
        }

        private static void BwVolumetricDriverBeginPostfix(object __instance)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value || __instance == null)
                    return;

                if (_bwDriverFluidsField != null)
                    BwNormalizeRendererArray(_bwDriverFluidsField.GetValue(__instance) as UnityEngine.Renderer[], 2940, lowerSortOrder: false);
                if (_bwDriverDecalsField != null)
                    BwNormalizeRendererArray(_bwDriverDecalsField.GetValue(__instance) as UnityEngine.Renderer[], 2910, lowerSortOrder: true);
            }
            catch { }
        }

        private static void BwGoreFogFadePostfix(LimbLeftoverManager __0)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value || __0 == null || __0.Pointer == IntPtr.Zero)
                    return;

                VeteranAndTacticsPatches.NormalizeLimbLeftoverBloodRenderers(__0);
            }
            catch { }
        }

        private static void TryBindImmersiveHudBridge(PluginInfo ihPlugin, ManualLogSource log)
        {
            try
            {
                Assembly ihAsm = ResolvePluginAssembly(ihPlugin, "ER2ImmersiveHUD");
                if (ihAsm == null)
                {
                    log?.LogWarning("[ModCompat] ER2ImmersiveHUD detected, but assembly could not be resolved for live map bridge.");
                    return;
                }

                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                Type fullMapType = ihAsm.GetType("ImmersiveHUD.TacticalMap.FullMap", false);
                Type apiType = ihAsm.GetType("ImmersiveHUD.TacticalMap.TacticalMapApi", false);
                FieldInfo isOpenFi = fullMapType?.GetField("IsOpen", flags);
                FieldInfo viewRtFi = fullMapType?.GetField("viewRt", flags);
                FieldInfo contentRtFi = fullMapType?.GetField("contentRt", flags);
                FieldInfo uiCamFi = fullMapType?.GetField("uiCam", flags);
                FieldInfo zoomFi = fullMapType?.GetField("zoom", flags);
                FieldInfo viewGroupFi = fullMapType?.GetField("viewGroup", flags);
                MethodInfo mapRectMi = apiType?.GetMethod("get_MapRect", flags);

                if (isOpenFi == null || isOpenFi.FieldType != typeof(bool) ||
                    viewRtFi == null || viewRtFi.FieldType != typeof(UnityEngine.RectTransform) ||
                    contentRtFi == null || contentRtFi.FieldType != typeof(UnityEngine.RectTransform) ||
                    uiCamFi == null || uiCamFi.FieldType != typeof(UnityEngine.Camera) ||
                    zoomFi == null || zoomFi.FieldType != typeof(float) ||
                    mapRectMi == null || mapRectMi.ReturnType != typeof(UnityEngine.Vector4))
                {
                    log?.LogWarning("[ModCompat] ER2ImmersiveHUD TacticalMap API layout mismatch; Topographic Map HQ overlay bridge inactive.");
                    return;
                }

                _ihFullMapIsOpenRef = AccessTools.StaticFieldRefAccess<bool>(isOpenFi);
                _ihFullMapViewRtRef = AccessTools.StaticFieldRefAccess<UnityEngine.RectTransform>(viewRtFi);
                _ihFullMapContentRtRef = AccessTools.StaticFieldRefAccess<UnityEngine.RectTransform>(contentRtFi);
                _ihFullMapUiCamRef = AccessTools.StaticFieldRefAccess<UnityEngine.Camera>(uiCamFi);
                _ihFullMapZoomRef = AccessTools.StaticFieldRefAccess<float>(zoomFi);
                if (viewGroupFi != null && viewGroupFi.FieldType == typeof(UnityEngine.CanvasGroup))
                    _ihFullMapViewGroupRef = AccessTools.StaticFieldRefAccess<UnityEngine.CanvasGroup>(viewGroupFi);
                _ihGetMapRectFn = (Func<UnityEngine.Vector4>)Delegate.CreateDelegate(typeof(Func<UnityEngine.Vector4>), mapRectMi);

                _hasImmersiveHudBridge = _ihFullMapIsOpenRef != null &&
                                         _ihFullMapViewRtRef != null &&
                                         _ihFullMapContentRtRef != null &&
                                         _ihFullMapUiCamRef != null &&
                                         _ihFullMapZoomRef != null &&
                                         _ihGetMapRectFn != null;

                if (_hasImmersiveHudBridge)
                    log?.LogInfo("[ModCompat] Immersive HUD Topographic Map live bridge: ACTIVE (HQ Radio Net overlay tracks Topo/Atlas map)");
            }
            catch (Exception ex)
            {
                ResetImmersiveHudBridge();
                log?.LogWarning($"[ModCompat] Immersive HUD live map bridge skipped: {ex.Message}");
            }
        }

        private static void TryBindAiRescueBridge(PluginInfo aiRescuePlugin, ManualLogSource log)
        {
            try
            {
                Assembly rescueAsm = ResolvePluginAssembly(aiRescuePlugin, "AIRescueSystem");
                if (rescueAsm == null)
                {
                    log?.LogWarning("[ModCompat] AI Rescue System detected in chainloader, but assembly could not be resolved for live bridge.");
                    return;
                }

                Type rescuesType = rescueAsm.GetType("ER2AIRescue.Rescues", false);
                if (rescuesType == null)
                {
                    log?.LogWarning("[ModCompat] AI Rescue System assembly missing ER2AIRescue.Rescues; falling back to config-level yield only.");
                    return;
                }

                bool boundRescuer = TryBindIntDictionaryDelegates(rescuesType, "ByRescuer", out _aiRescueByRescuerCount, out _aiRescueByRescuerContains);
                bool boundEscort = TryBindIntDictionaryDelegates(rescuesType, "ByEscort", out _aiRescueByEscortCount, out _aiRescueByEscortContains);
                bool boundMedic = TryBindIntDictionaryDelegates(rescuesType, "MedicCalls", out _aiRescueMedicCallsCount, out _aiRescueMedicCallsContains);

                _hasAiRescueBridge = boundRescuer;
                if (_hasAiRescueBridge)
                {
                    log?.LogInfo($"[ModCompat] AI Rescue System live cooperation bridge: ACTIVE (Rescuer={boundRescuer}, Escort={boundEscort}, Medic={boundMedic})");
                }
                else
                {
                    ResetAiRescueBridge();
                    log?.LogWarning("[ModCompat] AI Rescue System ByRescuer dictionary binding failed; live bot yield disabled.");
                }
            }
            catch (Exception ex)
            {
                ResetAiRescueBridge();
                log?.LogWarning($"[ModCompat] AI Rescue System live cooperation bridge skipped: {ex.Message}");
            }
        }

        private static bool TryBindIntDictionaryDelegates(
            Type rescuesType,
            string fieldName,
            out Func<int> countFn,
            out Func<int, bool> containsFn)
        {
            countFn = null;
            containsFn = null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            FieldInfo fi = rescuesType.GetField(fieldName, flags);
            object dictObj = fi != null ? fi.GetValue(null) : null;
            if (dictObj == null)
                return false;

            Type dictType = dictObj.GetType();
            MethodInfo countMi = dictType.GetMethod("get_Count", BindingFlags.Public | BindingFlags.Instance);
            MethodInfo containsMi = dictType.GetMethod("ContainsKey", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(int) }, null);
            if (countMi == null || containsMi == null)
                return false;

            countFn = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), dictObj, countMi);
            containsFn = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), dictObj, containsMi);
            return countFn != null && containsFn != null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsEnabled(ConfigEntry<bool> entry, CompatYieldFlags flag)
        {
            return entry != null && entry.Value && (_activeYieldMask & flag) == 0u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsYielded(CompatYieldFlags flag)
        {
            return (_activeYieldMask & flag) != 0u;
        }

        /// <summary>
        /// Zero-alloc read of Lights-Out Death Effect's active blackout overlay state.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsDeathScreenEffectActive()
        {
            if (!_hasDeathScreenEffectBridge || !IsAutoCompatEnabled || _deathScreenEffectActiveRef == null)
                return false;
            try
            {
                return _deathScreenEffectActiveRef();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Zero-alloc read of Cochonnes ER2ImmersiveHUD FullMap (Topographic / Atlas) visibility.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsImmersiveHudMapOpen()
        {
            if (!_hasImmersiveHudBridge || _ihFullMapIsOpenRef == null)
                return false;
            try
            {
                if (!_ihFullMapIsOpenRef())
                    return false;
                if (_ihFullMapViewGroupRef != null)
                {
                    UnityEngine.CanvasGroup vg = _ihFullMapViewGroupRef();
                    if (vg != null && vg.Pointer != IntPtr.Zero && vg.alpha < 0.35f)
                        return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Zero-alloc snapshot of Cochonnes ER2ImmersiveHUD FullMap transforms, camera, zoom, and world bounds.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetImmersiveHudFullMap(
            out UnityEngine.RectTransform viewRt,
            out UnityEngine.RectTransform contentRt,
            out UnityEngine.Camera uiCam,
            out float zoom,
            out UnityEngine.Vector4 mapRect)
        {
            viewRt = null;
            contentRt = null;
            uiCam = null;
            zoom = 1f;
            mapRect = default;
            if (!IsImmersiveHudMapOpen())
                return false;
            try
            {
                viewRt = _ihFullMapViewRtRef();
                contentRt = _ihFullMapContentRtRef();
                if (!AiCore.IsUnityAlive(viewRt) || !AiCore.IsUnityAlive(contentRt))
                    return false;

                mapRect = _ihGetMapRectFn();
                if (mapRect.z <= 0.001f || mapRect.w <= 0.001f)
                    return false;

                uiCam = _ihFullMapUiCamRef();
                float z = _ihFullMapZoomRef();
                zoom = z > 1f ? z : 1f;
                return true;
            }
            catch
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsExternalRescueBot(Soldier soldier)
        {
            if (!_hasAiRescueBridge || !IsAutoCompatEnabled || soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;
            try
            {
                int rc = _aiRescueByRescuerCount != null ? _aiRescueByRescuerCount() : 0;
                int ec = _aiRescueByEscortCount != null ? _aiRescueByEscortCount() : 0;
                int mc = _aiRescueMedicCallsCount != null ? _aiRescueMedicCallsCount() : 0;
                if ((rc | ec | mc) == 0)
                    return false;

                int id = soldier.GetInstanceID();
                return (rc > 0 && _aiRescueByRescuerContains(id)) ||
                       (ec > 0 && _aiRescueByEscortContains(id)) ||
                       (mc > 0 && _aiRescueMedicCallsContains(id));
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetYieldStatus(
            ConfigEntry<bool> entry,
            out string ownerShort,
            out bool isUserOverridden,
            out bool isStartupOnly)
        {
            ownerShort = null;
            isUserOverridden = false;
            isStartupOnly = false;

            if (!_initialized || entry == null || !IsAutoCompatEnabled)
                return false;
            if (!_entryToFlag.TryGetValue(entry, out CompatYieldFlags flag))
                return false;
            if ((_detectedYieldMask & flag) == 0u)
                return false;

            int bit = BitIndexOf(flag);
            ownerShort = (bit >= 0 && bit < _bitOwners.Length && !string.IsNullOrEmpty(_bitOwners[bit]))
                ? _bitOwners[bit]
                : "Other Mod";

            isStartupOnly = flag == CompatYieldFlags.NativeDetours && _nativeDetoursYieldedAtStartup;
            isUserOverridden = !isStartupOnly && (_sessionOverrideMask & flag) != 0u;
            return true;
        }

        public static bool IsEntryAutoYielded(ConfigEntry<bool> entry)
        {
            return TryGetYieldStatus(entry, out _, out bool isOverridden, out _) && !isOverridden;
        }

        public static bool ToggleSessionOverride(
            ConfigEntry<bool> entry,
            out string ownerShort,
            out bool nowOverridden)
        {
            ownerShort = null;
            nowOverridden = false;

            if (!_initialized || entry == null || !IsAutoCompatEnabled)
                return false;
            if (!_entryToFlag.TryGetValue(entry, out CompatYieldFlags flag))
                return false;
            if ((_detectedYieldMask & flag) == 0u)
                return false;

            int bit = BitIndexOf(flag);
            ownerShort = (bit >= 0 && bit < _bitOwners.Length && !string.IsNullOrEmpty(_bitOwners[bit]))
                ? _bitOwners[bit]
                : "Other Mod";

            if (flag == CompatYieldFlags.NativeDetours && _nativeDetoursYieldedAtStartup)
                return false;

            if ((_sessionOverrideMask & flag) != 0u)
            {
                _sessionOverrideMask &= ~flag;
                nowOverridden = false;
            }
            else
            {
                _sessionOverrideMask |= flag;
                nowOverridden = true;
            }

            RefreshActiveMask();
            return true;
        }

        public static void ResetSessionOverrides()
        {
            if (_sessionOverrideMask == CompatYieldFlags.None)
                return;
            _sessionOverrideMask = CompatYieldFlags.None;
            RefreshActiveMask();
        }
    }
}
