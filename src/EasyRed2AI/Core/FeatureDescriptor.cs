using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using EasyRed2HumanAI.Logic;
using UnityEngine;

namespace EasyRed2HumanAI
{
    internal enum FeatureValueKind : byte
    {
        Bool = 0,
        Float = 1,
        Int = 2,
        String = 3,
        KeyCode = 4
    }

    internal enum FeatureUiWidget : byte
    {
        None = 0,
        Toggle = 1,
        CustomCycle = 2
    }

    internal enum FeatureUiDynamicLabel : byte
    {
        None = 0,
        PerformanceOverlayF8 = 1,
        PtfoHostSynced = 2,
        MasterModF8 = 3,
        DogTagArchiveKey = 4,
        DebugHotkeys = 5
    }

    internal enum FeatureToggleHook : byte
    {
        None = 0,
        NativeDetoursToast = 1,
        AutoCompatRefreshToast = 2,
        VanillaPvpModeApply = 3
    }

    internal readonly struct FeatureSectionDescriptor
    {
        public readonly int Id;
        public readonly int TabIndex;
        public readonly bool RightColumn;
        public readonly float TopGap;
        public readonly string Title;

        public FeatureSectionDescriptor(int id, int tabIndex, bool rightColumn, float topGap, string title)
        {
            Id = id;
            TabIndex = tabIndex;
            RightColumn = rightColumn;
            TopGap = topGap;
            Title = title;
        }
    }

    /// <summary>
    /// Single declarative metadata descriptor for a VisionConfig setting, its optional ModCompat
    /// yield bit, VanillaPvP restore membership, and F6 ConfigMenu layout position.
    /// </summary>
    internal sealed class FeatureDescriptor
    {
        public string ConfigSection { get; }
        public string ConfigKey { get; }
        public string Description { get; }
        public FeatureValueKind ValueKind { get; }
        public bool BoolDefault { get; }
        public float FloatDefault { get; }
        public int IntDefault { get; }
        public string StringDefault { get; }
        public KeyCode KeyCodeDefault { get; }
        public bool HasRange { get; }
        public float MinFloat { get; }
        public float MaxFloat { get; }
        public int MinInt { get; }
        public int MaxInt { get; }
        public Func<ConfigEntry<bool>> BoolEntryGetter { get; }
        public CompatYieldFlags CompatFlag { get; }
        public bool IsVanillaPvpEntry { get; }
        public int SectionId { get; }
        public int UiOrder { get; }
        public FeatureUiWidget UiWidget { get; }
        public string UiLabel { get; }
        public bool IncludeInSectionBundle { get; }
        public FeatureUiDynamicLabel DynamicLabel { get; }
        public FeatureToggleHook ToggleHook { get; }
        public ConfigEntryBase BoundEntry { get; internal set; }

        private readonly Action<ConfigFile, FeatureDescriptor> _bindAction;

        public FeatureDescriptor(
            string configSection,
            string configKey,
            string description,
            FeatureValueKind valueKind,
            bool boolDefault,
            float floatDefault,
            int intDefault,
            string stringDefault,
            KeyCode keyCodeDefault,
            bool hasRange,
            float minFloat,
            float maxFloat,
            int minInt,
            int maxInt,
            Action<ConfigFile, FeatureDescriptor> bindAction,
            Func<ConfigEntry<bool>> boolEntryGetter,
            CompatYieldFlags compatFlag,
            bool isVanillaPvpEntry,
            int sectionId,
            int uiOrder,
            FeatureUiWidget uiWidget,
            string uiLabel,
            bool includeInSectionBundle,
            FeatureUiDynamicLabel dynamicLabel,
            FeatureToggleHook toggleHook)
        {
            ConfigSection = configSection;
            ConfigKey = configKey;
            Description = description;
            ValueKind = valueKind;
            BoolDefault = boolDefault;
            FloatDefault = floatDefault;
            IntDefault = intDefault;
            StringDefault = stringDefault;
            KeyCodeDefault = keyCodeDefault;
            HasRange = hasRange;
            MinFloat = minFloat;
            MaxFloat = maxFloat;
            MinInt = minInt;
            MaxInt = maxInt;
            _bindAction = bindAction;
            BoolEntryGetter = boolEntryGetter;
            CompatFlag = compatFlag;
            IsVanillaPvpEntry = isVanillaPvpEntry;
            SectionId = sectionId;
            UiOrder = uiOrder;
            UiWidget = uiWidget;
            UiLabel = uiLabel;
            IncludeInSectionBundle = includeInSectionBundle;
            DynamicLabel = dynamicLabel;
            ToggleHook = toggleHook;
        }

        public void Bind(ConfigFile config) => _bindAction(config, this);

        public void ResetToDefault()
        {
            if (BoundEntry == null)
                return;

            switch (ValueKind)
            {
                case FeatureValueKind.Bool:
                    if (BoundEntry is ConfigEntry<bool> b) b.Value = BoolDefault;
                    break;
                case FeatureValueKind.Float:
                    if (BoundEntry is ConfigEntry<float> f) f.Value = FloatDefault;
                    break;
                case FeatureValueKind.Int:
                    if (BoundEntry is ConfigEntry<int> i) i.Value = IntDefault;
                    break;
                case FeatureValueKind.String:
                    if (BoundEntry is ConfigEntry<string> s) s.Value = StringDefault;
                    break;
                case FeatureValueKind.KeyCode:
                    if (BoundEntry is ConfigEntry<KeyCode> k) k.Value = KeyCodeDefault;
                    break;
            }
        }
    }

    internal static class FeatureRegistry
    {
        public static readonly FeatureSectionDescriptor[] Sections = new FeatureSectionDescriptor[]
        {
            new FeatureSectionDescriptor(0, 0, false, 0f, "H.A.R.M. 3-Tier Emergent AI & HQ Command Net"),
            new FeatureSectionDescriptor(1, 0, false, 8f, "Emergent Squad & Battlefield Actions"),
            new FeatureSectionDescriptor(2, 0, true, 0f, "Infantry Combat, Cover & CQB"),
            new FeatureSectionDescriptor(3, 1, false, 0f, "Vanilla Infantry & Camera Bugfixes"),
            new FeatureSectionDescriptor(4, 1, true, 0f, "Vanilla Vehicle, Plane & MP Sync Fixes"),
            new FeatureSectionDescriptor(5, 2, false, 0f, "Human Vision, Gaze & Memory"),
            new FeatureSectionDescriptor(6, 2, true, 0f, "Ballistics, Armor & Environment Realism"),
            new FeatureSectionDescriptor(7, 3, false, 0f, "15-Minute Veteran Progression"),
            new FeatureSectionDescriptor(8, 3, true, 0f, "30 Role Personalities & Doctrines"),
            new FeatureSectionDescriptor(9, 4, false, 0f, "CPU & Network Frame-Time Optimizations"),
            new FeatureSectionDescriptor(10, 4, false, 10f, "Performance & Diagnostics (Default OFF)"),
            new FeatureSectionDescriptor(11, 4, false, 10f, "Multiplayer Gameplay Enhancements (Default OFF)"),
            new FeatureSectionDescriptor(12, 4, false, 10f, "Squad Roster, Map & Overhead Names"),
            new FeatureSectionDescriptor(13, 4, false, 4f, "HQ Map & Onboarding"),
            new FeatureSectionDescriptor(14, 4, true, 0f, "Player QoL & Obituary"),
        };

        private static ConfigEntry<bool>[] _cachedVanillaPvpEntries;

        public static readonly FeatureDescriptor[] All = new FeatureDescriptor[]
        {
            Bool("0. General", "EnableMod", true, "Master toggle for the Easy Red 2 Humanized AI Vision & Awareness mod.", e => VisionConfig.EnableMod = e, () => VisionConfig.EnableMod, sectionId: 14, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, includeInSectionBundle: false, dynamicLabel: FeatureUiDynamicLabel.MasterModF8),
            Bool("0. General", "F6ShowAdvancedTabs", false, "F6 Feature Menu View: false = Quick Setup landing page (curated everyday controls, default), true = Advanced (All 5 Tabs).", e => VisionConfig.F6ShowAdvancedTabs = e, () => VisionConfig.F6ShowAdvancedTabs),
            Bool("0. General", "ShowStartupFieldGuide", true, "Show the one-time Battle Hardened Field Guide card on the Main Menu at startup (auto-turns OFF once dismissed; re-open anytime from F6).", e => VisionConfig.ShowStartupFieldGuide = e, () => VisionConfig.ShowStartupFieldGuide, sectionId: 13, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Show Welcome Field Guide on Startup"),
            Int("0. General", "StartupFieldGuideRevision", 0, "Internal revision counter for one-time Welcome Field Guide updates (automatically updated when dismissed).", e => VisionConfig.StartupFieldGuideRevision = e),
            Bool("0. General", "EnableVanillaPvpMode", false, "Vanilla PvP Mode: disables local-player ballistics, reload-cancel, spotting, and HUD/spectator advantages for fair PvP with unmodded clients while keeping Host AI upgrades active.", e => VisionConfig.EnableVanillaPvpMode = e, () => VisionConfig.EnableVanillaPvpMode, sectionId: 11, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Vanilla PvP Mode (Disable Local Ballistics/HUD Edge)", toggleHook: FeatureToggleHook.VanillaPvpModeApply),
            Bool("0. General", "DebugLogging", false, "Log periodic AI spotting/vision statistics to the BepInEx console for tuning.", e => VisionConfig.DebugLogging = e, () => VisionConfig.DebugLogging, sectionId: 10, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Diagnostic Debug Logs (BepInEx Console)"),
            Bool("0. General", "EnableHitchFlightRecorder", false, "Diagnostics: Enable the zero-allocation [HitchAutopsy] (>28ms frame-spike profiler) and 15s [HitchSummary] GC/subsystem flight recorder in BepInEx/LogOutput.log (default false).", e => VisionConfig.EnableHitchFlightRecorder = e, () => VisionConfig.EnableHitchFlightRecorder, sectionId: 10, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Hitch Flight Recorder (LogOutput + 15s Benchmarks)"),
            Bool("0. General", "EnablePerformanceOverlay", false, "Performance Proof (Default OFF): Display a compact top-right live Performance & Mod CPU Cost pill (FPS, Frame ms, Max ms, exact Battle Hardened CPU ms + top subsystems, Hitches, PatchErrs) so you can verify mod overhead live while toggling F8.", e => VisionConfig.EnablePerformanceOverlay = e, () => VisionConfig.EnablePerformanceOverlay, sectionId: 10, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, dynamicLabel: FeatureUiDynamicLabel.PerformanceOverlayF8),
            Bool("0. General", "EnableBotActionTrace", false, "Diagnostics: Write transition-only machine-readable per-bot GOAP, combat, bandage, melee, retreat, and vault events to BepInEx/BotActionTrace.jsonl on a background thread with zero main-thread I/O hitches (default false).", e => VisionConfig.EnableBotActionTrace = e, () => VisionConfig.EnableBotActionTrace, sectionId: 10, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Per-Bot Action Trace (BotActionTrace.jsonl)"),
            Bool("0. General", "EnableBehaviorTelemetry", false, "Diagnostics: Record paired Vanilla (F8 OFF) vs Battle Hardened (F8 ON) A/B behavior scorecard events and 5s snapshots to BepInEx/BehaviorAB.jsonl on a background thread (default false).", e => VisionConfig.EnableBehaviorTelemetry = e, () => VisionConfig.EnableBehaviorTelemetry, sectionId: 10, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "A/B Behavior Telemetry (BehaviorAB.jsonl)"),
            Int("0. General", "BehaviorTelemetrySeed", 0, "Diagnostics: Optional fixed RNG seed applied on fresh mission load when A/B Behavior Telemetry is enabled (0 = normal random; cycle 0 / 1337 / 4242 / 9001 or set custom integer in .cfg).", e => VisionConfig.BehaviorTelemetrySeed = e, minVal: 0, maxVal: 999999, sectionId: 10, uiOrder: 6, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("0. General", "EnableDeathScreenAttribution", true, "Display who killed you, whether it was Friendly Fire, what weapon/vehicle/explosive was used, hit location, and distance on the death screen.", e => VisionConfig.EnableDeathScreenAttribution = e, () => VisionConfig.EnableDeathScreenAttribution, sectionId: 14, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Death Screen Kill Attribution + Age"),
            Bool("0. General", "EnableDogTagArchive", true, "QoL & Immersion: Persistently records every Common, Rare, and Unique dogtag you recover when opening a fallen soldier's inventory into a lean searchable archive (BepInEx/config/BattleHardened_DogTags.jsonl) — storing name, rank, nation, birth-death years (age), battle, Unix timestamp, and whether they were a fallen friend you brought home or an enemy trophy.", e => VisionConfig.EnableDogTagArchive = e, () => VisionConfig.EnableDogTagArchive, sectionId: 14, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, dynamicLabel: FeatureUiDynamicLabel.DogTagArchiveKey),
            Bool("0. General", "EnableQuickTapSpot", true, "QoL: Short-pressing your configured Squad Orders keybind (GameInput.OrdersMenu, default Tab) spots in your look direction (PlayerController.TrySpotInLookDirection), even as a Squad Leader or Radioman, while holding the key still opens the radial Squad Orders wheel.", e => VisionConfig.EnableQuickTapSpot = e, () => VisionConfig.EnableQuickTapSpot, compatFlag: CompatYieldFlags.QuickTapSpot, isVanillaPvpEntry: true, sectionId: 14, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Short-Press Orders Key to Spot"),
            Bool("0. General", "EnableExtendedRoomNames", true, "QoL: Lift vanilla's 8-character multiplayer room name cap up to 64 characters when hosting or searching for servers.", e => VisionConfig.EnableExtendedRoomNames = e, () => VisionConfig.EnableExtendedRoomNames, sectionId: 14, uiOrder: 9, uiWidget: FeatureUiWidget.Toggle, uiLabel: "64-Char Multiplayer Room Names"),
            Bool("0. General", "EnableLobbyJoinMotd", true, "Co-op / Multiplayer QoL: When hosting a room, sends a concise one-time welcome message exclusively to newly joining players explaining Battle Hardened's humanized AI vision, cover/night realism, and squad radio mechanics.", e => VisionConfig.EnableLobbyJoinMotd = e, () => VisionConfig.EnableLobbyJoinMotd, sectionId: 14, uiOrder: 10, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Host Lobby Welcome MOTD (Joiners)"),
            Bool("0. General", "EnableMultiplayerBattleStatSyncFix", true, "Co-op / Multiplayer Fix: Fixes broken vanilla multiplayer scoreboard Kills, Deaths (including vehicle/plane crew deaths and abandoned bleed-outs), Score, and Score-descending row sorting, and prevents Photon CustomProperties clobbering and EndBattleGUI races so Casualties, Prisoners, and Vehicles Lost match accurately across Host and all Clients.", e => VisionConfig.EnableMultiplayerBattleStatSyncFix = e, () => VisionConfig.EnableMultiplayerBattleStatSyncFix, sectionId: 4, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "MP Scoreboard, Casualties & Stat Sync Fix"),
            Bool("0. General", "EnableObjectiveTeamplayScoring", false, "Opt-in multiplayer enhancement (default OFF; NOT a vanilla fix). Controlled by the Multiplayer Host via Photon Room CustomProperties ('bh_ptfo') so all modded players in a lobby use identical scoring rules. Requires EnableMultiplayerBattleStatSyncFix. Awards scoreboard bonuses: +1 Objective Attack/Defense Kill, +1 per 10s while actively capturing/reclaiming/contesting an objective (never uncontested rear-flag sitting), +5 Objective Capture completion, +2 Friendly Syringe Revive, and +3 Enemy Combat Vehicle Disable.", e => VisionConfig.EnableObjectiveTeamplayScoring = e, () => VisionConfig.EnableObjectiveTeamplayScoring, sectionId: 11, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Objective & Teamplay Scoring (PTFO, Host-Synced)", dynamicLabel: FeatureUiDynamicLabel.PtfoHostSynced),
            Bool("0. General", "EnableAdaptiveAiTickScaling", true, "Performance & Responsiveness (SP & Co-op): Dynamically scales Creature.ProcessSequentialUpdates from vanilla's hardcoded 1 slot/frame up to 2-3 active on-foot SoldierAI brain ticks/frame in large battles (while skipping non-soldier vehicle/dead slots without wasting a frame tick, and backing off automatically if frame time exceeds 25ms).", e => VisionConfig.EnableAdaptiveAiTickScaling = e, () => VisionConfig.EnableAdaptiveAiTickScaling, compatFlag: CompatYieldFlags.AdaptiveAiTickScaling, sectionId: 9, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Adaptive AI Brain Tick Scaling (SP & Co-op)"),
            Bool("0. General", "EnableNativeDetours", true, "Performance & Mod Compatibility (Win64, Restart Required): Use Win64 native INativeDetour trampolines on uncontested hot AI/pathing/vehicle-AI hooks for minimal CPU and zero GC overhead. Shared targets patched by another mod automatically fall back per-method to HarmonyX chaining; set false for manual 100% HarmonyX mode (hot A* Harmony wrappers are skipped when disabled).", e => VisionConfig.EnableNativeDetours = e, () => VisionConfig.EnableNativeDetours, compatFlag: CompatYieldFlags.NativeDetours, sectionId: 9, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Win64 Native AI Detours (Restart; OFF = 100% Harmony)", toggleHook: FeatureToggleHook.NativeDetoursToast),
            Bool("0. General", "EnableAutoModCompatibility", true, "Auto-Compatibility (Recommended): Automatically detects installed companion & overhaul BepInEx mods at startup, yields overlapping functional subsystems cleanly without touching your saved .cfg preferences, and falls back to HarmonyX only on specific detour targets touched by another mod.", e => VisionConfig.EnableAutoModCompatibility = e, () => VisionConfig.EnableAutoModCompatibility, sectionId: 9, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Auto-Mod Compatibility (Yield Overlapping Mods)", toggleHook: FeatureToggleHook.AutoCompatRefreshToast),
            Str("0. General", "CompatYieldOverrides", "", "Auto-Compatibility: Comma-separated CompatYieldFlags names overridden back ON by user choice in F6 (persisted across restarts; NativeDetours always remains startup-locked).", e => VisionConfig.CompatYieldOverrides = e),
            Str("0. General", "CompatTrustedCompanionGuids", "", "Auto-Compatibility: Optional comma-separated BepInEx plugin GUIDs for personal or unlisted clean-companion mods so they do not auto-yield Win64 NativeDetours (per-method Smart NativeDetour fallback still protects any shared target automatically).", e => VisionConfig.CompatTrustedCompanionGuids = e),
            Float("0. General", "UiScaleMultiplier", 1.0f, "UI scale multiplier applied on top of automatic 1080p-normalized DPI scaling (e.g. 1.0 = auto 2.0x at 4K / 1.33x at 1440p; range 0.75 - 1.50) for F5, F6, F10 banners, and Spectator Bot Inspector.", e => VisionConfig.UiScaleMultiplier = e),
            Key("0. General", "MapPickerHotkey", KeyCode.F5, "Hotkey to open the standalone In-Game Campaign & Mission Picker window (default F5).", e => VisionConfig.MapPickerHotkey = e),
            Key("0. General", "ConfigMenuHotkey", KeyCode.F6, "Hotkey to open the 5-Tab Feature & Settings Menu (default F6; on MacBooks without Fn-lock you can rebind to e.g. Backslash or Home).", e => VisionConfig.ConfigMenuHotkey = e),
            Key("0. General", "DogTagArchiveHotkey", KeyCode.F7, "Hotkey to open the searchable Dogtag Collection Archive ('Brought Home' & 'Trophies', default F7; set to None to open only via the F6 menu button).", e => VisionConfig.DogTagArchiveHotkey = e),
            Bool("0. General", "EnableDebugHotkeys", true, "Enable F8 (Mod ON/OFF), F9 (Reload Config), and F10 (Live Telemetry Stats) debug/testing hotkeys (F5/F6/F7 remain individually rebindable; Spectator F-cycle stays active).", e => VisionConfig.EnableDebugHotkeys = e, () => VisionConfig.EnableDebugHotkeys, sectionId: 14, uiOrder: 13, uiWidget: FeatureUiWidget.Toggle, dynamicLabel: FeatureUiDynamicLabel.DebugHotkeys),
            Float("1. Infantry Sight & Stance", "StandingSightRange", 150f, "Base distance (meters) at which un-scoped AI can spot a Standing soldier (Vanilla: 220m unspotted / 300m in combat).", e => VisionConfig.StandingSightRange = e),
            Float("1. Infantry Sight & Stance", "CrouchingSightRange", 80f, "Base distance (meters) at which un-scoped AI can spot a Crouching soldier (Vanilla: 50m unspotted / 300m in combat).", e => VisionConfig.CrouchingSightRange = e),
            Float("1. Infantry Sight & Stance", "ProneSightRange", 40f, "Base distance (meters) at which un-scoped AI can spot a Prone soldier (Vanilla: 37m unspotted / 300m in combat).", e => VisionConfig.ProneSightRange = e),
            Bool("1. Infantry Sight & Stance", "PreserveStanceStealthInCombat", true, "If true, squad combat awareness (IsEnemyAwareOfThisSquad) no longer jumps crouched/prone soldiers to a flat 300m visibility.", e => VisionConfig.PreserveStanceStealthInCombat = e, () => VisionConfig.PreserveStanceStealthInCombat, sectionId: 5, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Preserve Stance Stealth in Combat"),
            Bool("1. Infantry Sight & Stance", "EnableRealisticNightDarkness", true, "Realistic Night Darkness & Muzzle-Flare Contrast: Sharply reduces AI vision on silent unlit infantry, vehicles, and aircraft in darkness while making active muzzle flashes stand out brightly within the observer's sight cone.", e => VisionConfig.EnableRealisticNightDarkness = e, () => VisionConfig.EnableRealisticNightDarkness, sectionId: 5, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Night Darkness & Muzzle-Flare Contrast"),
            Bool("1. Infantry Sight & Stance", "EnableEnemyUniformDisguise", true, "Enemy Uniform Disguise & Blue-on-Blue Stealth (Player Only): Wearing an enemy uniform lets enemy infantry ignore you until you harm or kill an enemy (resets after 20s clear >35m with zero enemy LOS), while non-squad friendlies shoot you on sight until you take off or swap uniforms.", e => VisionConfig.EnableEnemyUniformDisguise = e, () => VisionConfig.EnableEnemyUniformDisguise, sectionId: 5, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Enemy Uniform Disguise & Blue-on-Blue"),
            Float("1. Infantry Sight & Stance", "CombatAwareStanceMultiplier", 1.20f, "Multiplier applied to stance sight range when the enemy is aware of your squad's general area (e.g. 1.2x means 40m prone becomes 48m instead of 300m).", e => VisionConfig.CombatAwareStanceMultiplier = e),
            Float("1. Infantry Sight & Stance", "FiringRevealDuration", 4.0f, "Seconds after an individual soldier fires a weapon during which that specific soldier is easier to spot (muzzle flash/smoke/sound).", e => VisionConfig.FiringRevealDuration = e),
            Float("1. Infantry Sight & Stance", "FiringSightRangeBonus", 85f, "Extra distance (meters) added to an individual soldier's visibility for FiringRevealDuration seconds after they shoot.", e => VisionConfig.FiringSightRangeBonus = e),
            Bool("2. Scopes & Optics", "EnableScopeVisionScaling", true, "Scale AI sight distance by the observer's actual weapon scope or turret optic zoom (60 / AimingFOV).", e => VisionConfig.EnableScopeVisionScaling = e, () => VisionConfig.EnableScopeVisionScaling, sectionId: 5, uiOrder: 8, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Scope & Turret Optic Vision Scaling"),
            Float("2. Scopes & Optics", "MaxOpticZoomMultiplier", 2.25f, "Maximum sight range multiplier granted to scoped marksmen/snipers and magnified tank optics.", e => VisionConfig.MaxOpticZoomMultiplier = e),
            Float("2. Scopes & Optics", "OpticLongRangeHalfFOV", 25f, "Half-angle FOV cone (degrees, so 25 = 50 deg total cone) required for a scoped sniper or turret to spot targets beyond un-scoped eye range.", e => VisionConfig.OpticLongRangeHalfFOV = e),
            Bool("3. Human FOV Cones", "EnforceHumanFOVWhenAlerted", true, "Enforces continuous distance-scaled 'squint' vision cones (wide close peripheral awareness tapering smoothly with distance) and platform-specific tank/emplacement/aircraft arcs.", e => VisionConfig.EnforceHumanFOVWhenAlerted = e, () => VisionConfig.EnforceHumanFOVWhenAlerted, sectionId: 5, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Enforce Human Squint FOV Cones"),
            Bool("3. Human FOV Cones", "EnableDynamicHumanReactionTime", true, "Models human 'Watching vs. Caught Out' reaction latency, eliminating vanilla's 2.5s statue freeze while enforcing realistic recognition, shoulder/turn, sight-settle, and Tank Commander -> Gunner intercom callout delays.", e => VisionConfig.EnableDynamicHumanReactionTime = e, () => VisionConfig.EnableDynamicHumanReactionTime, sectionId: 5, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Dynamic Human Reaction & Tank Intercom"),
            Float("3. Human FOV Cones", "CloseOmnidirectionalRange", 12f, "Point-blank distance (meters) within which on-foot infantry can hear/sense nearby enemies in 360 degrees before smoothly tapering into wide close-combat peripheral vision.", e => VisionConfig.CloseOmnidirectionalRange = e),
            Float("3. Human FOV Cones", "MidRangeMaxDistance", 75f, "Upper distance (meters) for mid-range peripheral vision before transitioning to the narrower long-range gaze cone.", e => VisionConfig.MidRangeMaxDistance = e),
            Float("3. Human FOV Cones", "MidRangeHalfFOV", 80f, "Half-angle FOV (degrees, 80 = 160 deg total cone) for spotting enemies at mid range (CloseOmnidirectionalRange to MidRangeMaxDistance).", e => VisionConfig.MidRangeHalfFOV = e),
            Float("3. Human FOV Cones", "LongRangeHalfFOV", 45f, "Half-angle FOV (degrees, 45 = 90 deg total cone) for spotting enemies beyond MidRangeMaxDistance.", e => VisionConfig.LongRangeHalfFOV = e),
            Float("4. Vehicles & Aircraft", "VehicleCamoDistance", 550f, "Base distance (meters) at which vehicles can be spotted (Vanilla: 550m).", e => VisionConfig.VehicleCamoDistance = e),
            Bool("4. Vehicles & Aircraft", "LimitAircraftInfantrySpotting", true, "If true, AI aircraft will only spot ground infantry from afar if their squad is Marked (spotted) or near a radio request, rather than X-ray spotting un-marked infantry across the map.", e => VisionConfig.LimitAircraftInfantrySpotting = e, () => VisionConfig.LimitAircraftInfantrySpotting, sectionId: 5, uiOrder: 9, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Limit Aircraft Infantry Spotting"),
            Float("4. Vehicles & Aircraft", "AircraftUnmarkedInfantryMaxDist", 180f, "Maximum distance (meters) at which an aircraft pilot can spot an un-marked, non-stealth infantryman on the ground without a squad marker.", e => VisionConfig.AircraftUnmarkedInfantryMaxDist = e),
            Bool("4. Vehicles & Aircraft", "BailedCrewScavengeAndFight", false, "Optional (default OFF): Bailed-out AI tank/vehicle crews stay on foot to scavenge nearby weapons and keep fighting instead of retreating to rear spawns when their vehicle is destroyed.", e => VisionConfig.BailedCrewScavengeAndFight = e, () => VisionConfig.BailedCrewScavengeAndFight, sectionId: 4, uiOrder: 13, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Bailed Tank Crews Scavenge & Fight (Skip Retreat)", includeInSectionBundle: false),
            Bool("5. Veteran Progression", "EnableVeteranSystem", true, "Enable the 15-minute linear Veteran-Hardened progression system (survivors gradually become more cautious, steady, and cover-responsive up to realistic human caps).", e => VisionConfig.EnableVeteranSystem = e, () => VisionConfig.EnableVeteranSystem, sectionId: 7, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "15-Minute Veteran Progression (Master)"),
            Float("5. Veteran Progression", "VeteranFullMaturitySeconds", 900f, "Survival time in seconds (900s = 15 minutes) required for a soldier to linearly reach 100% Veteran status.", e => VisionConfig.VeteranFullMaturitySeconds = e),
            Bool("5. Veteran Progression", "EnableStartingTourVeterans", true, "Allow soldiers to occasionally spawn with prior-tour veterancy (role-weighted for NCOs/specialists/crew, plus a rare chance for an entire squad to spawn as a seasoned or A-Team veteran unit).", e => VisionConfig.EnableStartingTourVeterans = e, () => VisionConfig.EnableStartingTourVeterans),
            Float("5. Veteran Progression", "VeteranMaxSpreadReduction", 0.20f, "Maximum weapon dispersion reduction at 100% Veteran cap (0.20 = 20% steadier aim; never laser-accurate or impossible to kill).", e => VisionConfig.VeteranMaxSpreadReduction = e),
            Bool("5. Veteran Progression", "PromoteVeteranRanks", true, "Dynamically promote surviving soldiers in rank (Private -> Corporal -> Sergeant -> First Sergeant) and update their 3D uniform shoulder rank decals.", e => VisionConfig.PromoteVeteranRanks = e, () => VisionConfig.PromoteVeteranRanks, sectionId: 7, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Field Rank Promotions & Uniform Decals"),
            Bool("5. Veteran Progression", "ShowVeteran3DIcons", true, "Display an in-game 3D overhead chevron badge above friendly (and spectated) Veteran soldiers alongside Squad Leader / Medic / Radioman icons.", e => VisionConfig.ShowVeteran3DIcons = e, () => VisionConfig.ShowVeteran3DIcons, sectionId: 7, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "3D Overhead Veteran Chevron Icons"),
            Bool("5. Veteran Progression", "ShowVeteranSquadRosterTags", true, "Display [Vet I], [Vet II], and [Vet III ★] tags and rank colors in the bottom-left squad member UI.", e => VisionConfig.ShowVeteranSquadRosterTags = e, () => VisionConfig.ShowVeteranSquadRosterTags, sectionId: 7, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Squad Roster Veteran Tags"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnforceStandingWhenOutOfCombat", true, "Redirect vanilla's 'favourite fighting pose': bots stay fully standing (uncrouched) when moving or out of combat unless actively engaging a target, suppressed, bandaging in cover, or stealth-following a crouched squad leader.", e => VisionConfig.EnforceStandingWhenOutOfCombat = e, () => VisionConfig.EnforceStandingWhenOutOfCombat, sectionId: 3, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Enforce Standing Speed Out of Combat"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "NeverShootStandingInOpen", true, "Firing from standing is ineffective: bots always at least Crouch when shooting (and Machine Gunners drop Prone or mount on cover) unless peeking over high cover or high-wall bipod mounted.", e => VisionConfig.NeverShootStandingInOpen = e, () => VisionConfig.NeverShootStandingInOpen, sectionId: 3, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Never Shoot Standing Upright in Open"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableGunnerBipodWallMounting", true, "Machine gunners and automatic riflemen (BAR, Bren, MG34/42, DP-27, etc.) actively seek out walls/sandbags/windowsills for stability and mount their bipods on wall surfaces or the ground.", e => VisionConfig.EnableGunnerBipodWallMounting = e, () => VisionConfig.EnableGunnerBipodWallMounting, sectionId: 2, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Gunner Bipod Wall, Bridge & Ground Mounting"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableWallShootingPrevention", true, "Priority 3 (Muzzle Discipline): Prevent bots from shooting straight into walls, windowsills, sandbags, or terrain crests right in front of their gun barrel.", e => VisionConfig.EnableWallShootingPrevention = e, () => VisionConfig.EnableWallShootingPrevention, sectionId: 3, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Wall-Muzzle Shooting Prevention"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "MuzzleObstructionCheckDist", 2.2f, "Distance (meters) in front of the weapon muzzle to check for wall/cover obstruction before pulling the trigger.", e => VisionConfig.MuzzleObstructionCheckDist = e),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableAutoPeekOverCover", true, "When a bot's muzzle is blocked by low cover (sandbag/windowsill), automatically step up one stance (Prone -> Crouch, Crouch -> Stand) to peek over the obstacle.", e => VisionConfig.EnableAutoPeekOverCover = e, () => VisionConfig.EnableAutoPeekOverCover, compatFlag: CompatYieldFlags.AutoPeekOverCover, sectionId: 2, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Auto-Peek Over Low Cover"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableFriendlyFireAvoidance", true, "Hold fire if a friendly soldier is in the line of fire, and make friendly bots avoid claiming cover or walking upright into a human player's active aiming crosshair (ducking under sights, sidestepping clear, or passing behind the player).", e => VisionConfig.EnableFriendlyFireAvoidance = e, () => VisionConfig.EnableFriendlyFireAvoidance, sectionId: 3, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Friendly Fire Line-of-Fire Avoidance"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "FriendlyFireConeDegrees", 5.0f, "Half-angle cone (degrees) around the line of fire within which a friendly soldier causes the AI to hold fire (5.0 deg base, 6.5 deg for veterans).", e => VisionConfig.FriendlyFireConeDegrees = e),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "FriendlyFireCorridorWidth", 0.65f, "Close-range lateral corridor width (meters) within 8m of the muzzle where friendly torso/shoulders block firing.", e => VisionConfig.FriendlyFireCorridorWidth = e),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableAntiStacking", true, "Prevent bots from stacking on top of friendly soldiers when stopping to aim/shoot by nudging them laterally into a firing line.", e => VisionConfig.EnableAntiStacking = e, () => VisionConfig.EnableAntiStacking, compatFlag: CompatYieldFlags.AntiStacking, sectionId: 2, uiOrder: 13, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Anti-Stacking Personal Spacing"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "MinFriendlySpacingMeters", 2.4f, "Minimum personal space separation (meters) maintained between friendly soldiers when stationary/firing.", e => VisionConfig.MinFriendlySpacingMeters = e),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableWallVaulting", true, "Priority 2 (Objective Mobility): Teach AI soldiers to vault over low walls, fences, and sandbags when advancing.", e => VisionConfig.EnableWallVaulting = e, () => VisionConfig.EnableWallVaulting, sectionId: 2, uiOrder: 12, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Wall & Fence Vaulting"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableComradeLiberation", true, "Priority 4 (Rescue & Liberate): Nearby unpinned friendly bots actively move toward surrendered comrades and liberate them.", e => VisionConfig.EnableComradeLiberation = e, () => VisionConfig.EnableComradeLiberation, sectionId: 1, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Surrendered Comrade Liberation"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "LiberateSearchRadius", 30.0f, "Radius (meters) within which unpinned friendly bots search for surrendered comrades to liberate.", e => VisionConfig.LiberateSearchRadius = e),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableSmartTankCrewRepair", true, "Tank and vehicle crews route to the sheltered leeward/rear side of the vehicle hull (opposite the enemy firing line / turret threat direction) and crouch behind the armor before repairing.", e => VisionConfig.EnableSmartTankCrewRepair = e, () => VisionConfig.EnableSmartTankCrewRepair, compatFlag: CompatYieldFlags.SmartTankCrewRepair, sectionId: 4, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Sheltered Tank Crew Repair & Remount Fix"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableSmartWallSideCover", true, "Ensure defenders and squads stand BEHIND walls/cover (with the wall between the soldier and incoming fire) rather than standing on the exposed front side with the wall at their back, and keep stationary cover/objective defenders crouched.", e => VisionConfig.EnableSmartWallSideCover = e, () => VisionConfig.EnableSmartWallSideCover, sectionId: 2, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Stand BEHIND Walls (Smart Wall Cover)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableThreatSectorConcentration", true, "Stationary defenders and overwatch troops orient their gaze toward known enemy contact sectors (spotted/loud/aware squads) and spot targets along their watched sector faster, while leaving quiet unspotted flanks open to flanking maneuvers.", e => VisionConfig.EnableThreatSectorConcentration = e, () => VisionConfig.EnableThreatSectorConcentration, sectionId: 5, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Threat-Sector Gaze & Window Alignment"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableLocalContactCallouts", true, "When a soldier visually spots an enemy, share that enemy's last-known contact position with nearby friendly bots within 15m so nearby squadmates orient their gaze toward the threat sector without granting X-ray wallhacks.", e => VisionConfig.EnableLocalContactCallouts = e, () => VisionConfig.EnableLocalContactCallouts, sectionId: 5, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Local Contact Callouts (15m Radius)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableLastKnownSuppression", true, "When a confirmed enemy ducks behind cover, stationary Machine Gunners / automatic riflemen fire a short suppressive burst at the last-known cover edge and nearby infantry within range can flush the cover with a fragmentation grenade.", e => VisionConfig.EnableLastKnownSuppression = e, () => VisionConfig.EnableLastKnownSuppression, sectionId: 5, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Last-Known Suppressive Fire & Grenades"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableIndoorCeilingPronePrevention", true, "Prevent soldiers inside buildings, bunkers, and pillboxes (where a low ceiling is overhead) from dropping Prone under windowsills or stairs, keeping them in a functional Crouch fighting stance.", e => VisionConfig.EnableIndoorCeilingPronePrevention = e, () => VisionConfig.EnableIndoorCeilingPronePrevention, sectionId: 3, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Indoor Low-Ceiling Prone Prevention"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableBoundingOverwatch", true, "Attacking infantry advancing under suppression execute staggered 5-second crouched bounds alternated with 4-second overwatch firing pauses so half the squad provides covering fire while the other half advances.", e => VisionConfig.EnableBoundingOverwatch = e, () => VisionConfig.EnableBoundingOverwatch, compatFlag: CompatYieldFlags.BoundingOverwatch, sectionId: 2, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Attacker Bounding Overwatch"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableMacroObjectiveDirector", true, "6.0s MasterClient HQ Objective Command: keeps ~20% of autonomous squads garrisoning newly captured objectives (prioritizing contested/threatened points) while directing remaining squads to attack or counterattack uncaptured objectives.", e => VisionConfig.EnableMacroObjectiveDirector = e, () => VisionConfig.EnableMacroObjectiveDirector, compatFlag: CompatYieldFlags.MacroObjectiveDirector, sectionId: 0, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Objective Garrison, Pivot & Counterattack"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableCoordinatedCounterattacks", true, "HQ Coordinated Counterattacks: counts squads already en route to a lost objective, lets one nearby squad probe straight back in when intel shows it undefended, stages briefly (max 8s) to push together with incoming reinforcements when defended so held points keep their defenders, and rallies available AI squads onto one reachable objective if all points are lost (never overrides player or scripted squads).", e => VisionConfig.EnableCoordinatedCounterattacks = e, () => VisionConfig.EnableCoordinatedCounterattacks, compatFlag: CompatYieldFlags.MacroObjectiveDirector, sectionId: 0, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Coordinated Counterattacks (Rally & Push)"),
            Int("6. Tactical Self-Preservation & Muzzle Discipline", "InvaderFlagGarrisonMode", -1, "Invader Objective Garrison count on freshly captured flags (-1 = Auto [Doctrine, default], 0 = Off, 1 = 1 Squad per held flag, 2 = 2 Squads per held flag).", e => VisionConfig.InvaderFlagGarrisonMode = e, minVal: -1, maxVal: 2, compatFlag: CompatYieldFlags.MacroObjectiveDirector, sectionId: 0, uiOrder: 9, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableProactiveEmplacementStaffing", true, "Defending and garrisoning squads proactively assign an available rifleman/gunner to crew nearby empty static weapons (MG tripods, bunker MGs, AT guns, AA guns) or parked armed halftracks facing the threat sector.", e => VisionConfig.EnableProactiveEmplacementStaffing = e, () => VisionConfig.EnableProactiveEmplacementStaffing, compatFlag: CompatYieldFlags.ProactiveEmplacementStaffing, sectionId: 0, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Proactive Static Gun & Halftrack Staffing"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableSmartApcDismount", true, "Infantry riding in AI-driven APCs, halftracks, and trucks dismount at tiered standoff distances (85-120m or behind +35m defilade cover for unarmored trucks; 55-80m for armed/armored halftracks) on hot/enemy objectives, or on non-omniscient sight, gunfire, radio intel, suppression, or close-LOS ambushes (armed halftracks keep their driver & MG gunner aboard).", e => VisionConfig.EnableSmartApcDismount = e, () => VisionConfig.EnableSmartApcDismount, compatFlag: CompatYieldFlags.SmartApcDismount, sectionId: 2, uiOrder: 14, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Smart APC Dismount & Crew Seat Swap"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "TransportDismountDistanceScale", 1.0f, "Scales transport objective-approach dismount & defilade standoff distance (clamped 0.50-1.80; F6 cycles Close 0.75x / Balanced 1.0x [default] / Cautious 1.3x, or set any custom multiplier in .cfg). Combat sight, gunfire, ambush, and suppression reflexes remain unscaled.", e => VisionConfig.TransportDismountDistanceScale = e, minVal: 0.50f, maxVal: 1.80f, compatFlag: CompatYieldFlags.SmartApcDismount, sectionId: 2, uiOrder: 15, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableFriendlyVehicleRightOfWay", true, "Friendly Infantry Right-of-Way & Anti-Roadkill: AI tanks and wheeled vehicles yield/brake when friendly soldiers (player or AI) or mechanics are in their driving/reversing corridor, nudge friendly AI infantry to step aside off the tracks/road, and prevent friendly vehicles from roadkilling same-faction soldiers on contact.", e => VisionConfig.EnableFriendlyVehicleRightOfWay = e, () => VisionConfig.EnableFriendlyVehicleRightOfWay, compatFlag: CompatYieldFlags.FriendlyVehicleRightOfWay, sectionId: 4, uiOrder: 8, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Friendly Right-of-Way & Client Roadkill Fix"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableFullVehicleTakeover", true, "Full-Vehicle Human Takeover: allows players to enter fully crewed slow/halted (<= 12 km/h) friendly ground vehicles by cleanly displacing the lowest-priority AI seat occupant into a 45s follow/escort role.", e => VisionConfig.EnableFullVehicleTakeover = e, () => VisionConfig.EnableFullVehicleTakeover, sectionId: 4, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Full-Vehicle Human Takeover (Displace AI Seat)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableFieldCasualtyStabilization", true, "Field Casualty Stabilization: allows players and nearby AI squadmates to stabilize a downed friendly's bleeding once (+45s bleed-out grace) using a bandage (casualty's own first-aid packet first, then helper's) until a medic reaches them.", e => VisionConfig.EnableFieldCasualtyStabilization = e, () => VisionConfig.EnableFieldCasualtyStabilization, sectionId: 1, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Field Casualty Stabilization (Bandage Bleed-Out)"),
            Float("8. Ballistics & Immersion", "DeathScreenMaxSeconds", 3.0f, "Player QoL: Caps how long the vanilla death screen lingers before squad respawn (0.0 = Vanilla uncapped, default 3.0s; respects Lights-Out Death mod when installed).", e => VisionConfig.DeathScreenMaxSeconds = e, minVal: 0.0f, maxVal: 15.0f, sectionId: 14, uiOrder: 3, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "PreventSmallArmsFireAtTanks", true, "Stop infantry from uselessly firing small arms (rifles, SMGs, MGs, pistols) or throwing standard fragmentation grenades (< 12mm penetration) at buttoned-up armored tanks/vehicles unless they can actually penetrate a vehicle part/wheel/track or flush out an exposed crew member.", e => VisionConfig.PreventSmallArmsFireAtTanks = e, () => VisionConfig.PreventSmallArmsFireAtTanks, sectionId: 4, uiOrder: 9, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Stop Small-Arms Fire at Tanks / Aim Crew"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnablePointBlankMelee", true, "In point-blank CQB (<= 3.8m with bayonet, <= 2.5m with any weapon, or <= 5.0m when empty/reloading/bolt-cycling), bots automatically fix/unfold bayonets, stand up, close distance, draw knives when empty, and execute bayonet stabs, melee slashes, and rifle butt-strokes instead of crouched point-blank mag-dumping.", e => VisionConfig.EnablePointBlankMelee = e, () => VisionConfig.EnablePointBlankMelee, sectionId: 2, uiOrder: 8, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Point-Blank Bayonet & Melee CQB"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableStrategicDoorDiscipline", true, "Strategic Door & Window Shutter Discipline: prevents indoor bots from accidentally popping open closed window shutters and side doors as they walk past, closes doors behind advancing/garrisoning troops once squadmates are clear, and pulls window shutters closed when heavily suppressed, reloading, or bandaging.", e => VisionConfig.EnableStrategicDoorDiscipline = e, () => VisionConfig.EnableStrategicDoorDiscipline, sectionId: 2, uiOrder: 9, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Strategic Door & Shutter Discipline"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableCombinedArmsPrioritySupport", true, "Combined-Arms Priority Support: AI tanks, emplacements/turrets, and CAS aircraft prioritize KNOWN enemy squads and vehicles (Spotted/Marked squads, active Friendly Radio Support Requests, and enemy squads actively engaging friendly infantry) instead of randomly attacking lone targets or orbiting the first objective in the list.", e => VisionConfig.EnableCombinedArmsPrioritySupport = e, () => VisionConfig.EnableCombinedArmsPrioritySupport, compatFlag: CompatYieldFlags.CombinedArmsPrioritySupport, sectionId: 0, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Combined-Arms Known Target Priority"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableBridgeCrossingDiscipline", true, "Bridge Crossing, Parapet Cover & Bipod Propping: prevents vanilla's 5m-35m sideways squad-spacing scatter from flinging waypoints off bridges into rivers/ravines, while letting suppressed bridge troops hug deck-safe parapet walls/pillars, prop gunner bipods on bridge balustrades, and bound safely along the span.", e => VisionConfig.EnableBridgeCrossingDiscipline = e, () => VisionConfig.EnableBridgeCrossingDiscipline, sectionId: 2, uiOrder: 10, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Bridge Cover, Wall Hug & Crossing Discipline"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableLiveGrenadeReflexes", true, "Live Grenade Kick-Back & Evasion Reflexes: brave/close bots can safely kick back reachable live enemy time-fuse grenades clear of friendlies and walls (synced in Co-op), while other threatened soldiers shout a grenade warning and sprint out of the blast radius or dive prone.", e => VisionConfig.EnableLiveGrenadeReflexes = e, () => VisionConfig.EnableLiveGrenadeReflexes, compatFlag: CompatYieldFlags.LiveGrenadeReflexes, sectionId: 2, uiOrder: 11, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Live Grenade Kick-Back & Evasion Reflexes"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableShellShockSurrender", true, "Shell-Shocked & Skittish Dynamic Surrender: isolated, heavily suppressed/shell-shocked Skittish ([Cautious] / [Triage]) or green rookie soldiers who are overrun at close range (<= 18m) with no inspiring Squad Leader nearby can dynamically surrender (SurrenderSynched), and can later be liberated by friendly counterattacks.", e => VisionConfig.EnableShellShockSurrender = e, () => VisionConfig.EnableShellShockSurrender, sectionId: 1, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Shell-Shocked & Skittish Surrender"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableRadiomanIntelNet", true, "Radioman-Gated Command & Combined-Arms Net: squads only broadcast distant enemy contacts/armor sightings to friendly Tanks, CAS Aircraft, Artillery, and HQ Reserve Squads if they have an alive Radioman within 30m of their Squad Leader or are within 45m voice/visual contact of friendly forces.", e => VisionConfig.EnableRadiomanIntelNet = e, () => VisionConfig.EnableRadiomanIntelNet, sectionId: 0, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Radioman-Gated Command Net"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableTacticalVoiceCallouts", true, "Audible GOAP Plan Voice Callouts: soldiers audibly announce coordinated plan transitions in their native faction voice ('Covering fire!', 'I'm moving!', 'Grenade!', 'Radioman is dead!', 'I'll take his seat!').", e => VisionConfig.EnableTacticalVoiceCallouts = e, () => VisionConfig.EnableTacticalVoiceCallouts, sectionId: 0, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Audible Tactical Voice Callouts"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableFactionNetDoctrines", true, "Nation-Specific Command Net & Tactical Doctrines: gives all 20 Easy Red 2 factions (USA, Germany, USSR, UK, Japan, France, Italy, Poland, China, Finland, Mongolia, Manchukuo, Canada, Australia, New Zealand, India, Gurkha, Greece, Romania, Hungary + balanced default fallback) historically authentic radio net, flanking, emplacement, and GOAP cost habits.", e => VisionConfig.EnableFactionNetDoctrines = e, () => VisionConfig.EnableFactionNetDoctrines, sectionId: 8, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "20-Nation Historical Command Doctrines"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableBattleAtmosphereDirectives", true, "Battle Atmosphere Directives (9 Theater Archetypes): applies bounded +/-10-25% historical theater & mission-specific doctrine modifiers at battle load (Order No. 227, Kessel Pocket, Urban Fortress, Amphibious Beachhead, Siege of Bastogne, Pacific Bunker & Night Gyokusai, Mountain Ridge Grind, Blitzkrieg Schwerpunkt, Night Airborne Coup de Main).", e => VisionConfig.EnableBattleAtmosphereDirectives = e, () => VisionConfig.EnableBattleAtmosphereDirectives, sectionId: 8, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Battle Atmosphere Directives (9 Theater Archetypes)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "BroadcastBattleAtmosphereChat", true, "Broadcast [HQ Dispatch] Atmosphere Banner in Chat: posts a single brief historical theater directive dispatch ~4s after battle load (local chat in Solo; Host-synced to all vanilla & modded players in Co-op).", e => VisionConfig.BroadcastBattleAtmosphereChat = e, () => VisionConfig.BroadcastBattleAtmosphereChat, sectionId: 8, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Broadcast [HQ Dispatch] Atmosphere Banner in Chat"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableCoopAirborneSpawnFix", true, "Vanilla Co-op Fix: hot-starts aircraft engine, throttle, and cruise velocity when a multiplayer client spawns into an airborne plane, and keeps remote client aircraft isGrounded state synced on the Host so enemy AI fighters intercept them.", e => VisionConfig.EnableCoopAirborneSpawnFix = e, () => VisionConfig.EnableCoopAirborneSpawnFix, sectionId: 4, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Co-op Airborne Plane Spawn Hot-Start Fix"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableTankRockUnstickAssist", true, "Vanilla Physics Fix: applies a smooth sprocket/track crawl impulse when a tank's discrete WheelCollider rays get high-centered on a rock, stump, or trench lip while throttle is held.", e => VisionConfig.EnableTankRockUnstickAssist = e, () => VisionConfig.EnableTankRockUnstickAssist, sectionId: 4, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Tank Rock / Obstacle Unstick Assist"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableUrgentVehicleCruiseSpeed", true, "Vanilla AI Fix: lifts vanilla AIVehicle's hardcoded 16-17 km/h speed governor on clear straightaways (scaled to each vehicle's maxKmhSpeed: up to ~44-46 km/h for transports, ~40 km/h for armored cars, ~34 km/h for fast tanks) while keeping vanilla cornering, waypoint lookahead braking, and friendly right-of-way intact.", e => VisionConfig.EnableUrgentVehicleCruiseSpeed = e, () => VisionConfig.EnableUrgentVehicleCruiseSpeed, compatFlag: CompatYieldFlags.UrgentVehicleCruiseSpeed, sectionId: 4, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Urgent AI Vehicle Straightaway Cruise Speed"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableVehicleRoadAndClearPathing", true, "Vehicle & Tank Pathing Differentiation: biases A.F.vehicleGrid (wheeled vehicles and tanks; never infantry) toward mapped roads (excluding rivers), wide unobstructed corridors, and gentler grades, and prevents any-angle path smoothing from corner-cutting off curving roads into trees, rubble, or tight gaps.", e => VisionConfig.EnableVehicleRoadAndClearPathing = e, () => VisionConfig.EnableVehicleRoadAndClearPathing, compatFlag: CompatYieldFlags.VehicleRoadAndClearPathing, sectionId: 4, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Vehicle & Tank Road / Clear-Route Pathing"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableSmartVehicleAmmoSelection", true, "Vanilla AI Fix: prevents tanks and attack planes from wasting heavy AP/APHE/HEAT cannon rounds on foot infantry when they have a loaded Coaxial, Hull, or Wing Machine Gun.", e => VisionConfig.EnableSmartVehicleAmmoSelection = e, () => VisionConfig.EnableSmartVehicleAmmoSelection, compatFlag: CompatYieldFlags.SmartVehicleAmmoSelection, sectionId: 4, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Smart Vehicle & Plane Ammo (HE vs AP)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableAntiDogpileMedicTriage", true, "Vanilla AI Fix: prevents 3-4 medics from dogpiling the same wounded soldier (caps at 1 medic, or 2 max if the first is distant/suppressed), releases the claim immediately if the medic dies or goes down, and fans extra medics out to other wounded allies.", e => VisionConfig.EnableAntiDogpileMedicTriage = e, () => VisionConfig.EnableAntiDogpileMedicTriage, compatFlag: CompatYieldFlags.AntiDogpileMedicTriage, sectionId: 3, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Anti-Dogpile Medic Triage & Claim Release"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableBuddyResupply", true, "Emergent GOAP Buddy Resupply: bots visit live Medics for extra bandages (RefillBandages), borrow ammo from Riflemen/Support carriers (BorrowAmmos), and Support carriers proactively feed dry MG/AT squadmates.", e => VisionConfig.EnableBuddyResupply = e, () => VisionConfig.EnableBuddyResupply, sectionId: 1, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Buddy Resupply (Medic Bandage & Ammo Share)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableEmergentWearableScavenge", true, "Emergent GOAP Radio Inheritance & Helmet Recovery: squads that lost their Radioman can loot and equip (SetWerable) a fallen friendly or enemy radio backpack to reconnect to the HQ Command Net, and helmetless bots pick up knocked-off or player-gifted helmets.", e => VisionConfig.EnableEmergentWearableScavenge = e, () => VisionConfig.EnableEmergentWearableScavenge, sectionId: 1, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Field Radio Inheritance & Helmet Gifting"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableBuddyCasualtyDragging", true, "Emergent GOAP Buddy Casualty Dragging: nearby riflemen drag/carry (CarryBodySynched) wounded teammates out of open fire into cover or directly to a nearby friendly/player Medic.", e => VisionConfig.EnableBuddyCasualtyDragging = e, () => VisionConfig.EnableBuddyCasualtyDragging, compatFlag: CompatYieldFlags.BuddyCasualtyDragging, sectionId: 1, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Buddy Casualty Dragging to Cover / Medic"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableTacticalRetreatsAndRegroup", true, "3-Tier Tactical Retreats & Regroup: enables Command Net sector withdrawals for shattered squads, Squad Leader fighting withdrawals (smoke + 'Retreat!' callout + fallback rally point) when mauled or facing uncounterable close armor, and individual 'Oh Shit' break-contact sprints before surrendering.", e => VisionConfig.EnableTacticalRetreatsAndRegroup = e, () => VisionConfig.EnableTacticalRetreatsAndRegroup, compatFlag: CompatYieldFlags.TacticalRetreatsAndRegroup, sectionId: 1, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "3-Tier Tactical Retreats & Regroup"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableSpecialMunitionsAndSappers", true, "Special Munitions & Sapper AI: teaches bots to deploy AT/AP pressure mines along safe defensive/bridge choke points (with friendly proximity & objective-edge safety checks and friendly vehicle mine avoidance), use heavy satchels against enemy bunkers/emplacements, and deploy heavy tripod/weapon recipes.", e => VisionConfig.EnableSpecialMunitionsAndSappers = e, () => VisionConfig.EnableSpecialMunitionsAndSappers, sectionId: 1, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Special Munitions & Sappers (Mines, Satchels, Tripods)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableEmergentDecisionEngine", true, "H.A.R.M. 3-Tier Emergent Decision Engine (Heuristic Action & Risk Model — Survive/Win + Lethality Lever, Asymmetric Danger Stamps, Two-Speed Reflexes, and 2-3 Ply Prerequisites).", e => VisionConfig.EnableEmergentDecisionEngine = e, () => VisionConfig.EnableEmergentDecisionEngine, sectionId: 0, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "H.A.R.M. 3-Tier Emergent Decision Engine"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableEmergentDebugTelemetry", false, "Diagnostics (Default OFF): emits 30s + match-end emergent signal telemetry summaries ([HARMTelemetry], [HARMMIA], [HARMT3]) to BepInEx/LogOutput.log (default false).", e => VisionConfig.EnableEmergentDebugTelemetry = e, () => VisionConfig.EnableEmergentDebugTelemetry, sectionId: 10, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Emergent Signal Debug Telemetry"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableArmorObjectiveStandoff", true, "Armor Objective Overwatch Standoff: holds gun tanks and armored vehicles at a 55-80m LOS overwatch perimeter outside contested objectives (and 65m for friendly tankSupport calls) instead of rushing into close infantry CQB, except flamethrower tanks, transports, or wiped-out infantry / overtime desperation.", e => VisionConfig.EnableArmorObjectiveStandoff = e, () => VisionConfig.EnableArmorObjectiveStandoff, compatFlag: CompatYieldFlags.CombinedArmsPrioritySupport, sectionId: 0, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Armor & Artillery Standoff / Hull Facing"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableCoordinatedChargeDiscipline", true, "Coordinated Banzai & Squad Charge Discipline: requires critical mass (>= 5 alive attackers/nearby friendlies), living Squad Leader, and tight cohesion (~22m) before triggering Banzai/Squad charges or vanilla isChargeSquad surges so isolated 1-3 man remnants fight with stealth & cover instead of solo suicide charges.", e => VisionConfig.EnableCoordinatedChargeDiscipline = e, () => VisionConfig.EnableCoordinatedChargeDiscipline, compatFlag: CompatYieldFlags.TacticalRetreatsAndRegroup, sectionId: 0, uiOrder: 8, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Coordinated Banzai & Charge Discipline"),
            Int("6. Tactical Self-Preservation & Muzzle Discipline", "TacticalIntensityPreset", 0, "Opt-in AI tactical intensity preset (0 = Standard [default], 1 = Hardened [both sides], 2 = Ruthless [both sides], 3 = Elite Enemy [enemies Ruthless, allies Standard; falls back to Ruthless if no single human side, Standard in Vanilla PvP]). Zero HP/damage/ESP cheats.", e => VisionConfig.TacticalIntensityPreset = e, minVal: 0, maxVal: 3, sectionId: 0, uiOrder: 10, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableProceduralMicroCover", true, "Procedural Micro-Cover Fallback: when map-authored static CombatCover nodes are absent (e.g. Pacific jungles, dunes, rocks, berms), probes solid nearby boulders, trees, earthen banks, and wall corners (<= 9.5m) for crouched 3D-LOS-shielded micro-cover.", e => VisionConfig.EnableProceduralMicroCover = e, () => VisionConfig.EnableProceduralMicroCover, compatFlag: CompatYieldFlags.ProceduralMicroCover, sectionId: 2, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Procedural Micro-Cover Fallback (Rocks / Trees / Berms)"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "CoverSeekRadiusMeters", 14.0f, "Base search radius (meters, clamped 10-32m; F6 cycles 14m / 20m / 26m) for Infantry CombatCover seeking.", e => VisionConfig.CoverSeekRadiusMeters = e, sectionId: 2, uiOrder: 4, uiWidget: FeatureUiWidget.CustomCycle),
            Int("6. Tactical Self-Preservation & Muzzle Discipline", "CoverDisciplinePreset", 1, "H.A.R.M. Infantry Cover Discipline preset (0 = Aggressive [push longer under light fire], 1 = Balanced [default], 2 = Cautious [seek cover earlier and hold shelter longer]).", e => VisionConfig.CoverDisciplinePreset = e, sectionId: 2, uiOrder: 5, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableInfantryHvtTargeting", true, "Infantry High-Value Target (HVT) Priority: prioritizes firing Machine Gunners, AT gunners near friendly armor, Squad Leaders, Radiomen, and Snipers cleanly (stronger for Marksmen and Veterans) with historical theater-aware Medic rules and zero artificial player bias.", e => VisionConfig.EnableInfantryHvtTargeting = e, () => VisionConfig.EnableInfantryHvtTargeting, sectionId: 2, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Infantry HVT Target Priority (MG / AT / SL / Radio)"),
            Bool("6. Tactical Self-Preservation & Muzzle Discipline", "EnableWitnessedKillerPriority", true, "Witnessed Killer Target Priority: allies who witness or hear a close squadmate get killed prioritize firing back at that killer (strictly requires line of sight, ranks below immediate self-defense and <18m CQB, escalates on multi-kills, and treats AI and human killers identically).", e => VisionConfig.EnableWitnessedKillerPriority = e, () => VisionConfig.EnableWitnessedKillerPriority, sectionId: 2, uiOrder: 17, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Witnessed Killer Target Priority (Squadmates)"),
            Float("6. Tactical Self-Preservation & Muzzle Discipline", "AiArtilleryFactionCooldownSeconds", 75.0f, "Minimum faction-wide cooldown (seconds, 0-300; set 0 to disable for external cooldown mods) between AI explosive artillery fire missions (HE/APHE). Human player and smoke calls are unaffected.", e => VisionConfig.AiArtilleryFactionCooldownSeconds = e, compatFlag: CompatYieldFlags.AiArtilleryFactionCooldown, sectionId: 2, uiOrder: 16, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("7. AI Role Personalities", "EnableRolePersonalities", true, "Master toggle for the 3-per-role AI Personality system across all infantry, vehicle, and aircraft roles.", e => VisionConfig.EnableRolePersonalities = e, () => VisionConfig.EnableRolePersonalities, sectionId: 8, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Enable AI Role Personalities (Master)"),
            Bool("7. AI Role Personalities", "EnableInfantryPersonalities", true, "Enable role-weighted personalities for Squad Leaders, Assaulters, Riflemen, Machine Gunners, Marksmen, Anti-Tank/Sappers, and Medics.", e => VisionConfig.EnableInfantryPersonalities = e, () => VisionConfig.EnableInfantryPersonalities, sectionId: 8, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Infantry Role Personalities (21 Types)"),
            Bool("7. AI Role Personalities", "EnableVehicleAndPilotPersonalities", true, "Enable role-weighted personalities for Armored Tank Crews, Light/Wheeled Vehicle Crews, and Aircraft Pilots.", e => VisionConfig.EnableVehicleAndPilotPersonalities = e, () => VisionConfig.EnableVehicleAndPilotPersonalities, sectionId: 8, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Vehicle & Pilot Personalities (9 Types)"),
            Bool("7. AI Role Personalities", "VeterancyCuresSkittishness", true, "Cautious/Skittish rookies gradually shed their panic suppression penalties as they survive and gain Veterancy while retaining their smart cover habits.", e => VisionConfig.VeterancyCuresSkittishness = e, () => VisionConfig.VeterancyCuresSkittishness, sectionId: 8, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Veterancy Cures Skittishness"),
            Bool("7. AI Role Personalities", "ShowPersonalityInSquadRoster", true, "Display each squadmate's personality trait (e.g. [Shock], [Anchor], [Deadeye]) in the bottom-left Squad Roster UI.", e => VisionConfig.ShowPersonalityInSquadRoster = e, () => VisionConfig.ShowPersonalityInSquadRoster, sectionId: 8, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Show Personalities in Squad Roster"),
            Float("7. AI Role Personalities", "AiIndividualismScale", 1.0f, "Scales individual soldier initiative vs. strict squad discipline (0.0 = Off / Strict Squad, 0.5 = Disciplined, 1.0 = Balanced [default]). Updates live without restarting.", e => VisionConfig.AiIndividualismScale = e, minVal: 0.0f, maxVal: 1.0f, sectionId: 8, uiOrder: 8, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("8. Ballistics & Immersion", "EnablePlaneAudioSmoothing", true, "Client-side Plane Engine Loop De-Throbber: desynchronizes aircraft loop start times across near/far audio clips, clamps Doppler pitch spikes (<= 0.22), and low-pass smooths engine pitch transitions to eliminate repetitive flyby throbbing.", e => VisionConfig.EnablePlaneAudioSmoothing = e, () => VisionConfig.EnablePlaneAudioSmoothing, compatFlag: CompatYieldFlags.PlaneAudioSmoothing, sectionId: 4, uiOrder: 10, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Plane Engine Audio Loop De-Throbber"),
            Bool("8. Ballistics & Immersion", "EnableDynamicSoldierVoicePitch", true, "Individualistic soldier vocal personas: gives each soldier a bell-curved pitch shift, subtle FMOD vocal timbre (warmth/crispness, suppressed grit, enclosed armor intercom), consistent per-soldier take selection, and natural volume projection.", e => VisionConfig.EnableDynamicSoldierVoicePitch = e, () => VisionConfig.EnableDynamicSoldierVoicePitch, sectionId: 4, uiOrder: 11, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Individualistic Soldier Voices (Pitch, Timbre & Takes)"),
            Float("8. Ballistics & Immersion", "VoicePitchSpread", 0.035f, "Bell-curved per-soldier vocal pitch spread (clamped 0.00-0.50 in .cfg; F6 cycles Off 0% / Subtle +-2.5% / Natural +-3.5% [default] / Wide +-5.0%; values >0.07 are experimental/exaggerated).", e => VisionConfig.VoicePitchSpread = e, sectionId: 4, uiOrder: 12, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("8. Ballistics & Immersion", "EnableThinCoverBulletPenetration", true, "Material-aware thin-cover bullet penetration: allows full-power rifle, MG, and high-caliber rounds to penetrate thin wooden fences, doors, shutters, and light planks once with reduced velocity while solid terrain, masonry, and armor still stop rounds.", e => VisionConfig.EnableThinCoverBulletPenetration = e, () => VisionConfig.EnableThinCoverBulletPenetration, compatFlag: CompatYieldFlags.ThinCoverPenetration, isVanillaPvpEntry: true, sectionId: 6, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Thin-Cover Wood Bullet Penetration"),
            Bool("8. Ballistics & Immersion", "EnableHumanBulletOverPenetration", true, "Realistic human bullet over-penetration: allows full-power rifle, MG, HMG, and anti-materiel rounds with sufficient kinetic energy and clean exit geometry to pass through a soldier once with reduced velocity/damage and slight deflection, while pistols and SMGs stop inside torso/armor.", e => VisionConfig.EnableHumanBulletOverPenetration = e, () => VisionConfig.EnableHumanBulletOverPenetration, isVanillaPvpEntry: true, sectionId: 6, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Human Bullet Over-Penetration (Rifle/HMG)"),
            Bool("8. Ballistics & Immersion", "EnableFlamethrowerTankRupture", true, "Flamethrower Fuel-Tank Rupture: direct rear-chest hits on a flamethrower carrier can ignite their backpack fuel tank into a localized ~3m flash-fire and brief burning patch (rare on standard ball rounds, high on tracers/heavy MG/fire/HE; symmetric for AI and human carriers; off in Vanilla PvP Mode).", e => VisionConfig.EnableFlamethrowerTankRupture = e, () => VisionConfig.EnableFlamethrowerTankRupture, compatFlag: CompatYieldFlags.FlamethrowerTankRupture, isVanillaPvpEntry: true, sectionId: 6, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Flamethrower Fuel-Tank Rupture (Rear-Chest Hits)"),
            Bool("8. Ballistics & Immersion", "EnableRealisticVehicleArmorAndTopAttack", true, "Realistic aircraft top-attack AP roof penetration, cockpit MG spall protection, and enclosed tank crew external blast protection.", e => VisionConfig.EnableRealisticVehicleArmorAndTopAttack = e, () => VisionConfig.EnableRealisticVehicleArmorAndTopAttack, compatFlag: CompatYieldFlags.RealisticVehicleArmor, isVanillaPvpEntry: true, sectionId: 6, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Realistic Vehicle Armor & Top-Attack AP"),
            Bool("8. Ballistics & Immersion", "EnableParachuteWindDrift", true, "Airborne parachute realism: softens paratrooper vertical descent speed by ~25% and adds smooth high-altitude canopy wind drift that tapers off before landing.", e => VisionConfig.EnableParachuteWindDrift = e, () => VisionConfig.EnableParachuteWindDrift, compatFlag: CompatYieldFlags.ParachuteWindDrift, sectionId: 6, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Parachute Wind Drift & Slower Descent"),
            Bool("8. Ballistics & Immersion", "EnableSpectatorHudRetention", true, "Keep the Mission Objectives/Tickets/Phase HUD (MissionStatusGUI) and 3D world objective/unit markers visible in Free Camera and Auto Battle Camera (press F in Spectator/Free Cam to cycle Full Tactical -> Objectives Only -> Clean Cinema).", e => VisionConfig.EnableSpectatorHudRetention = e, () => VisionConfig.EnableSpectatorHudRetention, compatFlag: CompatYieldFlags.SpectatorHudRetention, isVanillaPvpEntry: true, sectionId: 14, uiOrder: 6, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Spectator Tactical HUD + Overhead Net (F Cycles)"),
            Bool("8. Ballistics & Immersion", "EnableFriendlyBlastWarnings", true, "Warn human players when inside a confirmed, actively serviced friendly artillery barrage blast radius (requires an active squad radio or relay link when Realistic Radio Net is enabled, except for your own squad's strike; centered HUD banner for modded players).", e => VisionConfig.EnableFriendlyBlastWarnings = e, () => VisionConfig.EnableFriendlyBlastWarnings, isVanillaPvpEntry: true, sectionId: 14, uiOrder: 12, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Friendly Blast Warnings (Radio-Gated)"),
            Bool("8. Ballistics & Immersion", "EnableSpectatorBotInspector", true, "Display a live Spectator Bot Inspector readout (Bot #ID matching BotActionTrace.jsonl, Role/Personality, Veterancy, Net/Squad Order, GOAP Goal -> Actions, and Combat Vitals) below the top Objective Bar when aiming near a bot in Free Camera.", e => VisionConfig.EnableSpectatorBotInspector = e, () => VisionConfig.EnableSpectatorBotInspector, isVanillaPvpEntry: true, sectionId: 14, uiOrder: 7, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Spectator Hovered-Bot H.A.R.M. Inspector (F Cycles)"),
            Bool("8. Ballistics & Immersion", "EnableCalmAutoCamera", true, "Smooth, cinematic Auto Battle Camera: enforces a 3.5s minimum shot hold, removes 0-grace 0.8s lookahead chain-cutting, extends shot duration (10-16s), softens damping/handheld jitter, fixes 50Hz vehicle/plane render stutter, and calms respawn-menu mouse hover flickering.", e => VisionConfig.EnableCalmAutoCamera = e, () => VisionConfig.EnableCalmAutoCamera, sectionId: 14, uiOrder: 8, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Calm Auto Battle Camera (Anti-Thrash & Smooth)"),
            Bool("8. Ballistics & Immersion", "EnableObjectiveBarFactionNames", true, "QoL: Display formatted Faction + Alliance names (e.g. 'Germany (Axis)', 'USSR (Allies)') on the matching Left and Right sides of the top Objective Bar.", e => VisionConfig.EnableObjectiveBarFactionNames = e, () => VisionConfig.EnableObjectiveBarFactionNames, sectionId: 14, uiOrder: 5, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Objective Bar Faction + Side Names"),
            Bool("8. Ballistics & Immersion", "EnableBloodSmokeWaterOcclusion", true, "Vanilla Visual Fix: suppresses disembodied 'ghost' blood sprays when flesh impacts occur underwater, across a water surface, or behind/inside tactical smoke clouds (swapping to ImpactFX_flesh_noBlood so impact audio still plays), and normalizes pooled blood particle depth-sorting so ambient map smoke and water transparencies never sort behind blood mist.", e => VisionConfig.EnableBloodSmokeWaterOcclusion = e, () => VisionConfig.EnableBloodSmokeWaterOcclusion, isVanillaPvpEntry: true, sectionId: 3, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Smoke & Water Blood Spray Occlusion Fix"),
            Bool("8. Ballistics & Immersion", "EnableTacticalReloadAndBipodCancel", true, "Player QoL: allows emergency animation canceling during reloads and mounted bipod states (weapon switch, knife/melee, grenade throw, vault, single-bullet fire interrupt, brief sprint hold, or dismounting bipod) without enabling fast-reload timing or ammo exploits.", e => VisionConfig.EnableTacticalReloadAndBipodCancel = e, () => VisionConfig.EnableTacticalReloadAndBipodCancel, compatFlag: CompatYieldFlags.TacticalReloadAndBipodCancel, isVanillaPvpEntry: true, sectionId: 14, uiOrder: 11, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Tactical Reload & Bipod Animation Cancel"),
            Bool("8. Ballistics & Immersion", "EnableAlwaysShowSquadNames", true, "Player QoL: Always display your squadmates' names in the bottom-left Squad Roster HUD during gameplay (instead of hiding them unless selecting a squad or respawning).", e => VisionConfig.EnableAlwaysShowSquadNames = e, () => VisionConfig.EnableAlwaysShowSquadNames, isVanillaPvpEntry: true, sectionId: 12, uiOrder: 0, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Always Show Squad Roster Names (Bottom-Left)"),
            Bool("8. Ballistics & Immersion", "EnableInWorldSquadMemberNames", true, "Player QoL: Draw 3D overhead names in-world exclusively for members of your own squad within 65m (other friendly squads remain hover-only so the screen stays uncluttered).", e => VisionConfig.EnableInWorldSquadMemberNames = e, () => VisionConfig.EnableInWorldSquadMemberNames, isVanillaPvpEntry: true, sectionId: 12, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Always Show Own Squad 3D Overhead Names"),
            Bool("8. Ballistics & Immersion", "EnableMapSquadLabels", true, "Player QoL: Label friendly squads on the tactical map (M) with their single-letter phonetic squad code (A, B, C, etc., matching Able, Baker, Charlie...).", e => VisionConfig.EnableMapSquadLabels = e, () => VisionConfig.EnableMapSquadLabels, isVanillaPvpEntry: true, sectionId: 12, uiOrder: 2, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Map & 3D Squad Letters (A, B, C...)"),
            Bool("8. Ballistics & Immersion", "EnableRadioMapHqOverlay", true, "Radio-Gated M-Map HQ Net: When opening the tactical map (M) with a live Radioman/relay link, displays HQ's active Tier 3 plan, friendly squad roles/maneuver arrows, and synced Co-op status (freezes stale if your radio link is cut).", e => VisionConfig.EnableRadioMapHqOverlay = e, () => VisionConfig.EnableRadioMapHqOverlay, isVanillaPvpEntry: true, sectionId: 13, uiOrder: 1, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Radio-Gated M-Map HQ Command Net Overlay"),
            Int("8. Ballistics & Immersion", "RadioMapOverlayMode", 0, "M-Map HQ Overlay Density: 0 = Full Tactical Net [default], 1 = Minimal (My Squad + Arty).", e => VisionConfig.RadioMapOverlayMode = e, minVal: 0, maxVal: 1, sectionId: 13, uiOrder: 2, uiWidget: FeatureUiWidget.CustomCycle),
            Bool("8. Ballistics & Immersion", "HideVanillaMapOrderWhenRadioLinked", true, "When connected to HQ radio as a squad member (not SL), hides the duplicate vanilla M-map order marker so only the aligned HQ command arrow is shown (automatically reappears if cut off from radio).", e => VisionConfig.HideVanillaMapOrderWhenRadioLinked = e, () => VisionConfig.HideVanillaMapOrderWhenRadioLinked, isVanillaPvpEntry: true, sectionId: 13, uiOrder: 3, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Hide Duplicate Vanilla M-Map Order Icon (When Radio Linked)"),
            Bool("8. Ballistics & Immersion", "EnableCoopVanillaHqRadioChat", true, "Co-op Host: Send brief rate-limited [HQ Radio] plan updates to unmodded vanilla Co-op teammates whose squad has an active radio link.", e => VisionConfig.EnableCoopVanillaHqRadioChat = e, () => VisionConfig.EnableCoopVanillaHqRadioChat, sectionId: 13, uiOrder: 4, uiWidget: FeatureUiWidget.Toggle, uiLabel: "Co-op Vanilla Client [HQ Radio] Chat Briefs"),
            Int("8. Ballistics & Immersion", "OrderNotificationMode", 0, "Player QoL: HQ & Squad center banner verbosity (0 = Balanced [default], 1 = Minimal Urgent Only, 2 = Full Radio Feed).", e => VisionConfig.OrderNotificationMode = e, minVal: 0, maxVal: 2, sectionId: 13, uiOrder: 5, uiWidget: FeatureUiWidget.CustomCycle),
        };

        public static void BindAll(ConfigFile config)
        {
            _cachedVanillaPvpEntries = null;
            for (int i = 0; i < All.Length; i++)
                All[i].Bind(config);
            AiCore.RefreshHotFlags();
        }

        public static void ResetAllToDefaults()
        {
            for (int i = 0; i < All.Length; i++)
                All[i].ResetToDefault();
        }

        public static ConfigEntry<bool>[] GetVanillaPvpEntries()
        {
            if (_cachedVanillaPvpEntries != null)
                return _cachedVanillaPvpEntries;

            var list = new List<ConfigEntry<bool>>(16);
            for (int i = 0; i < All.Length; i++)
            {
                FeatureDescriptor d = All[i];
                if (d.IsVanillaPvpEntry && d.BoolEntryGetter != null)
                {
                    ConfigEntry<bool> entry = d.BoolEntryGetter();
                    if (entry != null)
                        list.Add(entry);
                }
            }
            _cachedVanillaPvpEntries = list.ToArray();
            return _cachedVanillaPvpEntries;
        }

        public static void RegisterModCompatEntries(Action<ConfigEntry<bool>, CompatYieldFlags> mapEntry)
        {
            if (mapEntry == null)
                return;

            for (int i = 0; i < All.Length; i++)
            {
                FeatureDescriptor d = All[i];
                if (d.ValueKind == FeatureValueKind.Bool &&
                    d.CompatFlag != CompatYieldFlags.None &&
                    d.BoolEntryGetter != null)
                {
                    mapEntry(d.BoolEntryGetter(), d.CompatFlag);
                }
            }
        }

        public static FeatureDescriptor[][] BuildSectionRows()
        {
            int secCount = Sections.Length;
            var buckets = new List<FeatureDescriptor>[secCount];
            for (int s = 0; s < secCount; s++)
                buckets[s] = new List<FeatureDescriptor>(16);

            for (int i = 0; i < All.Length; i++)
            {
                FeatureDescriptor d = All[i];
                if (d.SectionId >= 0 && d.SectionId < secCount && d.UiWidget != FeatureUiWidget.None)
                    buckets[d.SectionId].Add(d);
            }

            var rows = new FeatureDescriptor[secCount][];
            for (int s = 0; s < secCount; s++)
            {
                buckets[s].Sort((a, b) => a.UiOrder.CompareTo(b.UiOrder));
                rows[s] = buckets[s].ToArray();
            }
            return rows;
        }

        public static ConfigEntry<bool>[][] BuildSectionBundles(FeatureDescriptor[][] sectionRows)
        {
            int secCount = sectionRows.Length;
            var bundles = new ConfigEntry<bool>[secCount][];
            var scratch = new List<ConfigEntry<bool>>(16);
            for (int s = 0; s < secCount; s++)
            {
                scratch.Clear();
                FeatureDescriptor[] rowList = sectionRows[s];
                for (int r = 0; r < rowList.Length; r++)
                {
                    FeatureDescriptor d = rowList[r];
                    if (d.IncludeInSectionBundle && d.UiWidget == FeatureUiWidget.Toggle && d.BoolEntryGetter != null)
                    {
                        ConfigEntry<bool> entry = d.BoolEntryGetter();
                        if (entry != null)
                            scratch.Add(entry);
                    }
                }
                bundles[s] = scratch.ToArray();
            }
            return bundles;
        }

        private static FeatureDescriptor Bool(
            string configSection,
            string configKey,
            bool defaultVal,
            string description,
            Action<ConfigEntry<bool>> assign,
            Func<ConfigEntry<bool>> get,
            CompatYieldFlags compatFlag = CompatYieldFlags.None,
            bool isVanillaPvpEntry = false,
            int sectionId = -1,
            int uiOrder = 0,
            FeatureUiWidget uiWidget = FeatureUiWidget.None,
            string uiLabel = "",
            bool includeInSectionBundle = true,
            FeatureUiDynamicLabel dynamicLabel = FeatureUiDynamicLabel.None,
            FeatureToggleHook toggleHook = FeatureToggleHook.None)
        {
            return new FeatureDescriptor(
                configSection, configKey, description, FeatureValueKind.Bool,
                defaultVal, 0f, 0, null, KeyCode.None,
                false, 0f, 0f, 0, 0,
                (cfg, d) =>
                {
                    ConfigEntry<bool> bound = cfg.Bind(d.ConfigSection, d.ConfigKey, d.BoolDefault, d.Description);
                    d.BoundEntry = bound;
                    assign(bound);
                },
                get, compatFlag, isVanillaPvpEntry, sectionId, uiOrder, uiWidget,
                uiLabel, includeInSectionBundle, dynamicLabel, toggleHook);
        }

        private static FeatureDescriptor Float(
            string configSection,
            string configKey,
            float defaultVal,
            string description,
            Action<ConfigEntry<float>> assign,
            float? minVal = null,
            float? maxVal = null,
            CompatYieldFlags compatFlag = CompatYieldFlags.None,
            int sectionId = -1,
            int uiOrder = 0,
            FeatureUiWidget uiWidget = FeatureUiWidget.None)
        {
            bool hasRange = minVal.HasValue && maxVal.HasValue;
            return new FeatureDescriptor(
                configSection, configKey, description, FeatureValueKind.Float,
                false, defaultVal, 0, null, KeyCode.None,
                hasRange, minVal ?? 0f, maxVal ?? 0f, 0, 0,
                (cfg, d) =>
                {
                    ConfigEntry<float> bound = d.HasRange
                        ? cfg.Bind(d.ConfigSection, d.ConfigKey, d.FloatDefault, new ConfigDescription(d.Description, new AcceptableValueRange<float>(d.MinFloat, d.MaxFloat)))
                        : cfg.Bind(d.ConfigSection, d.ConfigKey, d.FloatDefault, d.Description);
                    d.BoundEntry = bound;
                    assign(bound);
                },
                null, compatFlag, false, sectionId, uiOrder, uiWidget,
                "", false, FeatureUiDynamicLabel.None, FeatureToggleHook.None);
        }

        private static FeatureDescriptor Int(
            string configSection,
            string configKey,
            int defaultVal,
            string description,
            Action<ConfigEntry<int>> assign,
            int? minVal = null,
            int? maxVal = null,
            CompatYieldFlags compatFlag = CompatYieldFlags.None,
            int sectionId = -1,
            int uiOrder = 0,
            FeatureUiWidget uiWidget = FeatureUiWidget.None)
        {
            bool hasRange = minVal.HasValue && maxVal.HasValue;
            return new FeatureDescriptor(
                configSection, configKey, description, FeatureValueKind.Int,
                false, 0f, defaultVal, null, KeyCode.None,
                hasRange, 0f, 0f, minVal ?? 0, maxVal ?? 0,
                (cfg, d) =>
                {
                    ConfigEntry<int> bound = d.HasRange
                        ? cfg.Bind(d.ConfigSection, d.ConfigKey, d.IntDefault, new ConfigDescription(d.Description, new AcceptableValueRange<int>(d.MinInt, d.MaxInt)))
                        : cfg.Bind(d.ConfigSection, d.ConfigKey, d.IntDefault, d.Description);
                    d.BoundEntry = bound;
                    assign(bound);
                },
                null, compatFlag, false, sectionId, uiOrder, uiWidget,
                "", false, FeatureUiDynamicLabel.None, FeatureToggleHook.None);
        }

        private static FeatureDescriptor Str(
            string configSection,
            string configKey,
            string defaultVal,
            string description,
            Action<ConfigEntry<string>> assign)
        {
            return new FeatureDescriptor(
                configSection, configKey, description, FeatureValueKind.String,
                false, 0f, 0, defaultVal, KeyCode.None,
                false, 0f, 0f, 0, 0,
                (cfg, d) =>
                {
                    ConfigEntry<string> bound = cfg.Bind(d.ConfigSection, d.ConfigKey, d.StringDefault, d.Description);
                    d.BoundEntry = bound;
                    assign(bound);
                },
                null, CompatYieldFlags.None, false, -1, 0, FeatureUiWidget.None,
                "", false, FeatureUiDynamicLabel.None, FeatureToggleHook.None);
        }

        private static FeatureDescriptor Key(
            string configSection,
            string configKey,
            KeyCode defaultVal,
            string description,
            Action<ConfigEntry<KeyCode>> assign)
        {
            return new FeatureDescriptor(
                configSection, configKey, description, FeatureValueKind.KeyCode,
                false, 0f, 0, null, defaultVal,
                false, 0f, 0f, 0, 0,
                (cfg, d) =>
                {
                    ConfigEntry<KeyCode> bound = cfg.Bind(d.ConfigSection, d.ConfigKey, d.KeyCodeDefault, d.Description);
                    d.BoundEntry = bound;
                    assign(bound);
                },
                null, CompatYieldFlags.None, false, -1, 0, FeatureUiWidget.None,
                "", false, FeatureUiDynamicLabel.None, FeatureToggleHook.None);
        }
    }
}
