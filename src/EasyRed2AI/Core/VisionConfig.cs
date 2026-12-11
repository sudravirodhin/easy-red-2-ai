using BepInEx.Configuration;
using UnityEngine;

namespace EasyRed2HumanAI
{
    public static class VisionConfig
    {
        public const int CurrentStartupFieldGuideRevision = 2;

        public static ConfigEntry<bool> EnableMod;
        public static ConfigEntry<bool> ShowStartupFieldGuide;
        public static ConfigEntry<int> StartupFieldGuideRevision;
        public static ConfigEntry<bool> DebugLogging;
        public static ConfigEntry<bool> EnableHitchFlightRecorder;
        public static ConfigEntry<bool> EnablePerformanceOverlay;
        public static ConfigEntry<bool> EnableBotActionTrace;
        public static ConfigEntry<bool> EnableDeathScreenAttribution;
        public static ConfigEntry<bool> EnableDogTagArchive;
        public static ConfigEntry<bool> EnableQuickTapSpot;
        public static ConfigEntry<bool> EnableExtendedRoomNames;
        public static ConfigEntry<bool> EnableLobbyJoinMotd;
        public static ConfigEntry<bool> EnableMultiplayerBattleStatSyncFix;
        public static ConfigEntry<bool> EnableObjectiveTeamplayScoring;
        public static ConfigEntry<bool> EnableAdaptiveAiTickScaling;
        public static ConfigEntry<bool> EnableNativeDetours;
        public static ConfigEntry<bool> EnableAutoModCompatibility;
        public static ConfigEntry<string> CompatYieldOverrides;
        public static ConfigEntry<float> UiScaleMultiplier;
        public static ConfigEntry<KeyCode> MapPickerHotkey;
        public static ConfigEntry<KeyCode> ConfigMenuHotkey;
        public static ConfigEntry<KeyCode> DogTagArchiveHotkey;
        public static ConfigEntry<bool> EnableDebugHotkeys;

        // 1. Infantry Sight & Stance
        public static ConfigEntry<float> StandingSightRange;
        public static ConfigEntry<float> CrouchingSightRange;
        public static ConfigEntry<float> ProneSightRange;
        public static ConfigEntry<bool> PreserveStanceStealthInCombat;
        public static ConfigEntry<bool> EnableRealisticNightDarkness;
        public static ConfigEntry<bool> EnableEnemyUniformDisguise;
        public static ConfigEntry<float> CombatAwareStanceMultiplier;
        public static ConfigEntry<float> FiringRevealDuration;
        public static ConfigEntry<float> FiringSightRangeBonus;

        // 2. Scopes & Optics
        public static ConfigEntry<bool> EnableScopeVisionScaling;
        public static ConfigEntry<float> MaxOpticZoomMultiplier;
        public static ConfigEntry<float> OpticLongRangeHalfFOV;

        // 3. Human FOV Cones & Dynamic Reaction Latency
        public static ConfigEntry<bool> EnforceHumanFOVWhenAlerted;
        public static ConfigEntry<bool> EnableDynamicHumanReactionTime;
        public static ConfigEntry<float> CloseOmnidirectionalRange;
        public static ConfigEntry<float> MidRangeMaxDistance;
        public static ConfigEntry<float> MidRangeHalfFOV;
        public static ConfigEntry<float> LongRangeHalfFOV;

        // 4. Vehicles & Aircraft
        public static ConfigEntry<float> VehicleCamoDistance;
        public static ConfigEntry<bool> LimitAircraftInfantrySpotting;
        public static ConfigEntry<float> AircraftUnmarkedInfantryMaxDist;

        // 5. Phase 2: Veteran Progression (15-Minute Linear Scale & Realistic Caps)
        public static ConfigEntry<bool> EnableVeteranSystem;
        public static ConfigEntry<float> VeteranFullMaturitySeconds;
        public static ConfigEntry<bool> EnableStartingTourVeterans;
        public static ConfigEntry<float> VeteranMaxSpreadReduction;
        public static ConfigEntry<bool> PromoteVeteranRanks;
        public static ConfigEntry<bool> ShowVeteran3DIcons;
        public static ConfigEntry<bool> ShowVeteranSquadRosterTags;

        // 6. Phase 2: 5-Tier Survival Priority, Stance Redirection, Bipods, Muzzle Discipline & Vaulting
        public static ConfigEntry<bool> EnforceStandingWhenOutOfCombat;
        public static ConfigEntry<bool> NeverShootStandingInOpen;
        public static ConfigEntry<bool> EnableGunnerBipodWallMounting;
        public static ConfigEntry<bool> EnableWallShootingPrevention;
        public static ConfigEntry<float> MuzzleObstructionCheckDist;
        public static ConfigEntry<bool> EnableAutoPeekOverCover;
        public static ConfigEntry<bool> EnableFriendlyFireAvoidance;
        public static ConfigEntry<float> FriendlyFireConeDegrees;
        public static ConfigEntry<float> FriendlyFireCorridorWidth;
        public static ConfigEntry<bool> EnableAntiStacking;
        public static ConfigEntry<float> MinFriendlySpacingMeters;
        public static ConfigEntry<bool> EnableWallVaulting;
        public static ConfigEntry<bool> EnableComradeLiberation;
        public static ConfigEntry<float> LiberateSearchRadius;
        public static ConfigEntry<bool> EnableSmartTankCrewRepair;
        public static ConfigEntry<bool> EnableSmartWallSideCover;
        public static ConfigEntry<bool> EnableThreatSectorConcentration;
        public static ConfigEntry<bool> EnableLocalContactCallouts;
        public static ConfigEntry<bool> EnableLastKnownSuppression;
        public static ConfigEntry<bool> EnableIndoorCeilingPronePrevention;
        public static ConfigEntry<bool> EnableBoundingOverwatch;
        public static ConfigEntry<bool> EnableMacroObjectiveDirector;
        public static ConfigEntry<bool> EnableCoordinatedCounterattacks;
        public static ConfigEntry<bool> EnableProactiveEmplacementStaffing;
        public static ConfigEntry<bool> EnableSmartApcDismount;
        public static ConfigEntry<bool> EnableFriendlyVehicleRightOfWay;
        public static ConfigEntry<bool> EnableFullVehicleTakeover;
        public static ConfigEntry<bool> PreventSmallArmsFireAtTanks;
        public static ConfigEntry<bool> EnablePointBlankMelee;
        public static ConfigEntry<bool> EnableStrategicDoorDiscipline;
        public static ConfigEntry<bool> EnableCombinedArmsPrioritySupport;
        public static ConfigEntry<bool> EnableBridgeCrossingDiscipline;
        public static ConfigEntry<bool> EnableLiveGrenadeReflexes;
        public static ConfigEntry<bool> EnableShellShockSurrender;
        public static ConfigEntry<bool> EnableRadiomanIntelNet;
        public static ConfigEntry<bool> EnableTacticalVoiceCallouts;
        public static ConfigEntry<bool> EnableFactionNetDoctrines;
        public static ConfigEntry<bool> EnableBattleAtmosphereDirectives;
        public static ConfigEntry<bool> BroadcastBattleAtmosphereChat;
        public static ConfigEntry<bool> EnableCoopAirborneSpawnFix;
        public static ConfigEntry<bool> EnableTankRockUnstickAssist;
        public static ConfigEntry<bool> EnableUrgentVehicleCruiseSpeed;
        public static ConfigEntry<bool> EnableVehicleRoadAndClearPathing;
        public static ConfigEntry<bool> EnableSmartVehicleAmmoSelection;
        public static ConfigEntry<bool> EnableAntiDogpileMedicTriage;
        public static ConfigEntry<bool> EnableBuddyResupply;
        public static ConfigEntry<bool> EnableEmergentWearableScavenge;
        public static ConfigEntry<bool> EnableBuddyCasualtyDragging;
        public static ConfigEntry<bool> EnableFieldCasualtyStabilization;
        public static ConfigEntry<bool> EnableTacticalRetreatsAndRegroup;
        public static ConfigEntry<bool> EnableSpecialMunitionsAndSappers;
        public static ConfigEntry<bool> EnableEmergentDecisionEngine;
        public static ConfigEntry<bool> EnableEmergentDebugTelemetry;
        public static ConfigEntry<bool> EnableArmorObjectiveStandoff;
        public static ConfigEntry<bool> EnableCoordinatedChargeDiscipline;
        public static ConfigEntry<bool> EnableProceduralMicroCover;
        public static ConfigEntry<float> CoverSeekRadiusMeters;
        public static ConfigEntry<int> CoverDisciplinePreset;
        public static ConfigEntry<bool> EnableInfantryHvtTargeting;
        public static ConfigEntry<float> AiArtilleryFactionCooldownSeconds;

        // 7. Phase 3: Role-Based AI Personalities (3 Archetypes per Infantry & Vehicle Role)
        public static ConfigEntry<bool> EnableRolePersonalities;
        public static ConfigEntry<bool> EnableInfantryPersonalities;
        public static ConfigEntry<bool> EnableVehicleAndPilotPersonalities;
        public static ConfigEntry<bool> VeterancyCuresSkittishness;
        public static ConfigEntry<bool> ShowPersonalityInSquadRoster;

        // 8. Phase 4: Ballistics, Plane Audio De-Throbber & Battlefield Immersion
        public static ConfigEntry<bool> EnablePlaneAudioSmoothing;
        public static ConfigEntry<bool> EnableDynamicSoldierVoicePitch;
        public static ConfigEntry<bool> EnableThinCoverBulletPenetration;
        public static ConfigEntry<bool> EnableHumanBulletOverPenetration;
        public static ConfigEntry<bool> EnableRealisticVehicleArmorAndTopAttack;
        public static ConfigEntry<bool> EnableParachuteWindDrift;
        public static ConfigEntry<bool> EnableSpectatorHudRetention;
        public static ConfigEntry<bool> EnableFriendlyBlastWarnings;
        public static ConfigEntry<bool> EnableSpectatorBotInspector;
        public static ConfigEntry<bool> EnableCalmAutoCamera;
        public static ConfigEntry<bool> EnableObjectiveBarFactionNames;
        public static ConfigEntry<bool> EnableBloodSmokeWaterOcclusion;
        public static ConfigEntry<bool> EnableTacticalReloadAndBipodCancel;
        public static ConfigEntry<bool> EnableAlwaysShowSquadNames;
        public static ConfigEntry<bool> EnableInWorldSquadMemberNames;
        public static ConfigEntry<bool> EnableMapSquadLabels;
        public static ConfigEntry<bool> EnableRadioMapHqOverlay;
        public static ConfigEntry<bool> EnableCoopVanillaHqRadioChat;
        public static ConfigEntry<int> OrderNotificationMode;
        public static ConfigEntry<bool> EnableVanillaPvpMode;
        public static ConfigEntry<float> DeathScreenMaxSeconds;
        private static bool[] _prePvpSnapshot;

        public static void Init(ConfigFile config)
        {
            EnableMod = config.Bind(
                "0. General",
                "EnableMod",
                true,
                "Master toggle for the Easy Red 2 Humanized AI Vision & Awareness mod.");

            ShowStartupFieldGuide = config.Bind(
                "0. General",
                "ShowStartupFieldGuide",
                true,
                "Show the one-time Battle Hardened Field Guide card on the Main Menu at startup (auto-turns OFF once dismissed; re-open anytime from F6).");

            StartupFieldGuideRevision = config.Bind(
                "0. General",
                "StartupFieldGuideRevision",
                0,
                "Internal revision counter for one-time Welcome Field Guide updates (automatically updated when dismissed).");

            if (Logic.DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(
                    StartupFieldGuideRevision.Value,
                    CurrentStartupFieldGuideRevision))
            {
                ShowStartupFieldGuide.Value = true;
            }

            EnableVanillaPvpMode = config.Bind(
                "0. General",
                "EnableVanillaPvpMode",
                false,
                "Vanilla PvP Mode: disables local-player ballistics, reload-cancel, spotting, and HUD/spectator advantages for fair PvP with unmodded clients while keeping Host AI upgrades active.");

            DebugLogging = config.Bind(
                "0. General",
                "DebugLogging",
                false,
                "Log periodic AI spotting/vision statistics to the BepInEx console for tuning.");

            EnableHitchFlightRecorder = config.Bind(
                "0. General",
                "EnableHitchFlightRecorder",
                false,
                "Diagnostics: Enable the zero-allocation [HitchAutopsy] (>28ms frame-spike profiler) and 15s [HitchSummary] GC/subsystem flight recorder in BepInEx/LogOutput.log (default false).");

            EnablePerformanceOverlay = config.Bind(
                "0. General",
                "EnablePerformanceOverlay",
                false,
                "Performance Proof (Default OFF): Display a compact top-right live Performance & Mod CPU Cost pill (FPS, Frame ms, Max ms, exact Battle Hardened CPU ms + top subsystems, Hitches, PatchErrs) so you can verify mod overhead live while toggling F8.");

            EnableBotActionTrace = config.Bind(
                "0. General",
                "EnableBotActionTrace",
                false,
                "Diagnostics: Write transition-only machine-readable per-bot GOAP, combat, bandage, melee, retreat, and vault events to BepInEx/BotActionTrace.jsonl on a background thread with zero main-thread I/O hitches (default false).");

            EnableDeathScreenAttribution = config.Bind(
                "0. General",
                "EnableDeathScreenAttribution",
                true,
                "Display who killed you, whether it was Friendly Fire, what weapon/vehicle/explosive was used, hit location, and distance on the death screen.");

            EnableDogTagArchive = config.Bind(
                "0. General",
                "EnableDogTagArchive",
                true,
                "QoL & Immersion: Persistently records every Common, Rare, and Unique dogtag you recover when opening a fallen soldier's inventory into a lean searchable archive (BepInEx/config/BattleHardened_DogTags.jsonl) — storing name, rank, nation, birth-death years (age), battle, Unix timestamp, and whether they were a fallen friend you brought home or an enemy trophy.");

            EnableQuickTapSpot = config.Bind(
                "0. General",
                "EnableQuickTapSpot",
                true,
                "QoL: Short-pressing your configured Squad Orders keybind (GameInput.OrdersMenu, default Tab) spots in your look direction (PlayerController.TrySpotInLookDirection), even as a Squad Leader or Radioman, while holding the key still opens the radial Squad Orders wheel.");

            EnableExtendedRoomNames = config.Bind(
                "0. General",
                "EnableExtendedRoomNames",
                true,
                "QoL: Lift vanilla's 8-character multiplayer room name cap up to 64 characters when hosting or searching for servers.");

            EnableLobbyJoinMotd = config.Bind(
                "0. General",
                "EnableLobbyJoinMotd",
                true,
                "Co-op / Multiplayer QoL: When hosting a room, sends a concise one-time welcome message exclusively to newly joining players explaining Battle Hardened's humanized AI vision, cover/night realism, and squad radio mechanics.");

            EnableMultiplayerBattleStatSyncFix = config.Bind(
                "0. General",
                "EnableMultiplayerBattleStatSyncFix",
                true,
                "Co-op / Multiplayer Fix: Fixes broken vanilla multiplayer scoreboard Kills, Deaths (including vehicle/plane crew deaths and abandoned bleed-outs), Score, and Score-descending row sorting, and prevents Photon CustomProperties clobbering and EndBattleGUI races so Casualties, Prisoners, and Vehicles Lost match accurately across Host and all Clients.");

            EnableObjectiveTeamplayScoring = config.Bind(
                "0. General",
                "EnableObjectiveTeamplayScoring",
                false,
                "Opt-in multiplayer enhancement (default OFF; NOT a vanilla fix). Controlled by the Multiplayer Host via Photon Room CustomProperties ('bh_ptfo') so all modded players in a lobby use identical scoring rules. Requires EnableMultiplayerBattleStatSyncFix. Awards scoreboard bonuses: +1 Objective Attack/Defense Kill, +1 per 10s while actively capturing/reclaiming/contesting an objective (never uncontested rear-flag sitting), +5 Objective Capture completion, +2 Friendly Syringe Revive, and +3 Enemy Combat Vehicle Disable.");

            EnableAdaptiveAiTickScaling = config.Bind(
                "0. General",
                "EnableAdaptiveAiTickScaling",
                true,
                "Performance & Responsiveness (SP & Co-op): Dynamically scales Creature.ProcessSequentialUpdates from vanilla's hardcoded 1 slot/frame up to 2-3 active on-foot SoldierAI brain ticks/frame in large battles (while skipping non-soldier vehicle/dead slots without wasting a frame tick, and backing off automatically if frame time exceeds 25ms).");

            EnableNativeDetours = config.Bind(
                "0. General",
                "EnableNativeDetours",
                true,
                "Performance & Mod Compatibility (Win64, Restart Required): Use Win64 native INativeDetour trampolines on uncontested hot AI/pathing/vehicle-AI hooks for minimal CPU and zero GC overhead. Shared targets patched by another mod automatically fall back per-method to HarmonyX chaining; set false for manual 100% HarmonyX mode (hot A* Harmony wrappers are skipped when disabled).");

            EnableAutoModCompatibility = config.Bind(
                "0. General",
                "EnableAutoModCompatibility",
                true,
                "Auto-Compatibility (Recommended): Automatically detects installed companion & overhaul BepInEx mods at startup, yields overlapping functional subsystems cleanly without touching your saved .cfg preferences, and falls back to HarmonyX only on specific detour targets touched by another mod.");

            CompatYieldOverrides = config.Bind(
                "0. General",
                "CompatYieldOverrides",
                "",
                "Auto-Compatibility: Comma-separated CompatYieldFlags names overridden back ON by user choice in F6 (persisted across restarts; NativeDetours always remains startup-locked).");

            UiScaleMultiplier = config.Bind(
                "0. General",
                "UiScaleMultiplier",
                1.0f,
                "UI scale multiplier applied on top of automatic 1080p-normalized DPI scaling (e.g. 1.0 = auto 2.0x at 4K / 1.33x at 1440p; range 0.75 - 1.50) for F5, F6, F10 banners, and Spectator Bot Inspector.");

            MapPickerHotkey = config.Bind(
                "0. General",
                "MapPickerHotkey",
                KeyCode.F5,
                "Hotkey to open the standalone In-Game Campaign & Mission Picker window (default F5).");

            ConfigMenuHotkey = config.Bind(
                "0. General",
                "ConfigMenuHotkey",
                KeyCode.F6,
                "Hotkey to open the 5-Tab Feature & Settings Menu (default F6; on MacBooks without Fn-lock you can rebind to e.g. Backslash or Home).");

            DogTagArchiveHotkey = config.Bind(
                "0. General",
                "DogTagArchiveHotkey",
                KeyCode.F7,
                "Hotkey to open the searchable Dogtag Collection Archive ('Brought Home' & 'Trophies', default F7; set to None to open only via the F6 menu button).");

            EnableDebugHotkeys = config.Bind(
                "0. General",
                "EnableDebugHotkeys",
                true,
                "Enable F8 (Mod ON/OFF), F9 (Reload Config), and F10 (Live Telemetry Stats) debug/testing hotkeys (F5/F6/F7 remain individually rebindable; Spectator F-cycle stays active).");

            // 1. Infantry Sight & Stance
            StandingSightRange = config.Bind(
                "1. Infantry Sight & Stance",
                "StandingSightRange",
                150f,
                "Base distance (meters) at which un-scoped AI can spot a Standing soldier (Vanilla: 220m unspotted / 300m in combat).");

            CrouchingSightRange = config.Bind(
                "1. Infantry Sight & Stance",
                "CrouchingSightRange",
                80f,
                "Base distance (meters) at which un-scoped AI can spot a Crouching soldier (Vanilla: 50m unspotted / 300m in combat).");

            ProneSightRange = config.Bind(
                "1. Infantry Sight & Stance",
                "ProneSightRange",
                40f,
                "Base distance (meters) at which un-scoped AI can spot a Prone soldier (Vanilla: 37m unspotted / 300m in combat).");

            PreserveStanceStealthInCombat = config.Bind(
                "1. Infantry Sight & Stance",
                "PreserveStanceStealthInCombat",
                true,
                "If true, squad combat awareness (IsEnemyAwareOfThisSquad) no longer jumps crouched/prone soldiers to a flat 300m visibility.");

            EnableRealisticNightDarkness = config.Bind(
                "1. Infantry Sight & Stance",
                "EnableRealisticNightDarkness",
                true,
                "Realistic Night Darkness & Muzzle-Flare Contrast: Sharply reduces AI vision on silent unlit infantry, vehicles, and aircraft in darkness while making active muzzle flashes stand out brightly within the observer's sight cone.");

            EnableEnemyUniformDisguise = config.Bind(
                "1. Infantry Sight & Stance",
                "EnableEnemyUniformDisguise",
                true,
                "Enemy Uniform Disguise & Blue-on-Blue Stealth (Player Only): Wearing an enemy uniform lets enemy infantry ignore you until you harm or kill an enemy (resets after 20s clear >35m with zero enemy LOS), while non-squad friendlies shoot you on sight until you take off or swap uniforms.");

            CombatAwareStanceMultiplier = config.Bind(
                "1. Infantry Sight & Stance",
                "CombatAwareStanceMultiplier",
                1.20f,
                "Multiplier applied to stance sight range when the enemy is aware of your squad's general area (e.g. 1.2x means 40m prone becomes 48m instead of 300m).");

            FiringRevealDuration = config.Bind(
                "1. Infantry Sight & Stance",
                "FiringRevealDuration",
                4.0f,
                "Seconds after an individual soldier fires a weapon during which that specific soldier is easier to spot (muzzle flash/smoke/sound).");

            FiringSightRangeBonus = config.Bind(
                "1. Infantry Sight & Stance",
                "FiringSightRangeBonus",
                85f,
                "Extra distance (meters) added to an individual soldier's visibility for FiringRevealDuration seconds after they shoot.");

            // 2. Scopes & Optics
            EnableScopeVisionScaling = config.Bind(
                "2. Scopes & Optics",
                "EnableScopeVisionScaling",
                true,
                "Scale AI sight distance by the observer's actual weapon scope or turret optic zoom (60 / AimingFOV).");

            MaxOpticZoomMultiplier = config.Bind(
                "2. Scopes & Optics",
                "MaxOpticZoomMultiplier",
                2.25f,
                "Maximum sight range multiplier granted to scoped marksmen/snipers and magnified tank optics.");

            OpticLongRangeHalfFOV = config.Bind(
                "2. Scopes & Optics",
                "OpticLongRangeHalfFOV",
                25f,
                "Half-angle FOV cone (degrees, so 25 = 50 deg total cone) required for a scoped sniper or turret to spot targets beyond un-scoped eye range.");

            // 3. Human FOV Cones & Dynamic Reaction Latency
            EnforceHumanFOVWhenAlerted = config.Bind(
                "3. Human FOV Cones",
                "EnforceHumanFOVWhenAlerted",
                true,
                "Enforces continuous distance-scaled 'squint' vision cones (wide close peripheral awareness tapering smoothly with distance) and platform-specific tank/emplacement/aircraft arcs.");

            EnableDynamicHumanReactionTime = config.Bind(
                "3. Human FOV Cones",
                "EnableDynamicHumanReactionTime",
                true,
                "Models human 'Watching vs. Caught Out' reaction latency, eliminating vanilla's 2.5s statue freeze while enforcing realistic recognition, shoulder/turn, sight-settle, and Tank Commander -> Gunner intercom callout delays.");

            CloseOmnidirectionalRange = config.Bind(
                "3. Human FOV Cones",
                "CloseOmnidirectionalRange",
                12f,
                "Point-blank distance (meters) within which on-foot infantry can hear/sense nearby enemies in 360 degrees before smoothly tapering into wide close-combat peripheral vision.");

            MidRangeMaxDistance = config.Bind(
                "3. Human FOV Cones",
                "MidRangeMaxDistance",
                75f,
                "Upper distance (meters) for mid-range peripheral vision before transitioning to the narrower long-range gaze cone.");

            MidRangeHalfFOV = config.Bind(
                "3. Human FOV Cones",
                "MidRangeHalfFOV",
                80f,
                "Half-angle FOV (degrees, 80 = 160 deg total cone) for spotting enemies at mid range (CloseOmnidirectionalRange to MidRangeMaxDistance).");

            LongRangeHalfFOV = config.Bind(
                "3. Human FOV Cones",
                "LongRangeHalfFOV",
                45f,
                "Half-angle FOV (degrees, 45 = 90 deg total cone) for spotting enemies beyond MidRangeMaxDistance.");

            // 4. Vehicles & Aircraft
            VehicleCamoDistance = config.Bind(
                "4. Vehicles & Aircraft",
                "VehicleCamoDistance",
                550f,
                "Base distance (meters) at which vehicles can be spotted (Vanilla: 550m).");

            LimitAircraftInfantrySpotting = config.Bind(
                "4. Vehicles & Aircraft",
                "LimitAircraftInfantrySpotting",
                true,
                "If true, AI aircraft will only spot ground infantry from afar if their squad is Marked (spotted) or near a radio request, rather than X-ray spotting un-marked infantry across the map.");

            AircraftUnmarkedInfantryMaxDist = config.Bind(
                "4. Vehicles & Aircraft",
                "AircraftUnmarkedInfantryMaxDist",
                180f,
                "Maximum distance (meters) at which an aircraft pilot can spot an un-marked, non-stealth infantryman on the ground without a squad marker.");

            // 5. Phase 2: Veteran Progression (15-Minute Linear Scale & Realistic Caps)
            EnableVeteranSystem = config.Bind(
                "5. Veteran Progression",
                "EnableVeteranSystem",
                true,
                "Enable the 15-minute linear Veteran-Hardened progression system (survivors gradually become more cautious, steady, and cover-responsive up to realistic human caps).");

            VeteranFullMaturitySeconds = config.Bind(
                "5. Veteran Progression",
                "VeteranFullMaturitySeconds",
                900f,
                "Survival time in seconds (900s = 15 minutes) required for a soldier to linearly reach 100% Veteran status.");

            EnableStartingTourVeterans = config.Bind(
                "5. Veteran Progression",
                "EnableStartingTourVeterans",
                true,
                "Allow soldiers to occasionally spawn with prior-tour veterancy (role-weighted for NCOs/specialists/crew, plus a rare chance for an entire squad to spawn as a seasoned or A-Team veteran unit).");

            VeteranMaxSpreadReduction = config.Bind(
                "5. Veteran Progression",
                "VeteranMaxSpreadReduction",
                0.20f,
                "Maximum weapon dispersion reduction at 100% Veteran cap (0.20 = 20% steadier aim; never laser-accurate or impossible to kill).");

            PromoteVeteranRanks = config.Bind(
                "5. Veteran Progression",
                "PromoteVeteranRanks",
                true,
                "Dynamically promote surviving soldiers in rank (Private -> Corporal -> Sergeant -> First Sergeant) and update their 3D uniform shoulder rank decals.");

            ShowVeteran3DIcons = config.Bind(
                "5. Veteran Progression",
                "ShowVeteran3DIcons",
                true,
                "Display an in-game 3D overhead chevron badge above friendly (and spectated) Veteran soldiers alongside Squad Leader / Medic / Radioman icons.");

            ShowVeteranSquadRosterTags = config.Bind(
                "5. Veteran Progression",
                "ShowVeteranSquadRosterTags",
                true,
                "Display [Vet I], [Vet II], and [Vet III ★] tags and rank colors in the bottom-left squad member UI.");

            // 6. Phase 2: 5-Tier Survival Priority, Stance Redirection, Bipods, Muzzle Discipline & Vaulting
            EnforceStandingWhenOutOfCombat = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnforceStandingWhenOutOfCombat",
                true,
                "Redirect vanilla's 'favourite fighting pose': bots stay fully standing (uncrouched) when moving or out of combat unless actively engaging a target, suppressed, bandaging in cover, or stealth-following a crouched squad leader.");

            NeverShootStandingInOpen = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "NeverShootStandingInOpen",
                true,
                "Firing from standing is ineffective: bots always at least Crouch when shooting (and Machine Gunners drop Prone or mount on cover) unless peeking over high cover or high-wall bipod mounted.");

            EnableGunnerBipodWallMounting = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableGunnerBipodWallMounting",
                true,
                "Machine gunners and automatic riflemen (BAR, Bren, MG34/42, DP-27, etc.) actively seek out walls/sandbags/windowsills for stability and mount their bipods on wall surfaces or the ground.");

            EnableWallShootingPrevention = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableWallShootingPrevention",
                true,
                "Priority 3 (Muzzle Discipline): Prevent bots from shooting straight into walls, windowsills, sandbags, or terrain crests right in front of their gun barrel.");

            MuzzleObstructionCheckDist = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "MuzzleObstructionCheckDist",
                2.2f,
                "Distance (meters) in front of the weapon muzzle to check for wall/cover obstruction before pulling the trigger.");

            EnableAutoPeekOverCover = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableAutoPeekOverCover",
                true,
                "When a bot's muzzle is blocked by low cover (sandbag/windowsill), automatically step up one stance (Prone -> Crouch, Crouch -> Stand) to peek over the obstacle.");

            EnableFriendlyFireAvoidance = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableFriendlyFireAvoidance",
                true,
                "Hold fire if a friendly soldier is in the line of fire, and make friendly bots avoid claiming cover or walking upright into a human player's active aiming crosshair (ducking under sights, sidestepping clear, or passing behind the player).");

            FriendlyFireConeDegrees = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "FriendlyFireConeDegrees",
                5.0f,
                "Half-angle cone (degrees) around the line of fire within which a friendly soldier causes the AI to hold fire (5.0 deg base, 6.5 deg for veterans).");

            FriendlyFireCorridorWidth = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "FriendlyFireCorridorWidth",
                0.65f,
                "Close-range lateral corridor width (meters) within 8m of the muzzle where friendly torso/shoulders block firing.");

            EnableAntiStacking = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableAntiStacking",
                true,
                "Prevent bots from stacking on top of friendly soldiers when stopping to aim/shoot by nudging them laterally into a firing line.");

            MinFriendlySpacingMeters = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "MinFriendlySpacingMeters",
                2.4f,
                "Minimum personal space separation (meters) maintained between friendly soldiers when stationary/firing.");

            EnableWallVaulting = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableWallVaulting",
                true,
                "Priority 2 (Objective Mobility): Teach AI soldiers to vault over low walls, fences, and sandbags when advancing.");

            EnableComradeLiberation = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableComradeLiberation",
                true,
                "Priority 4 (Rescue & Liberate): Nearby unpinned friendly bots actively move toward surrendered comrades and liberate them.");

            LiberateSearchRadius = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "LiberateSearchRadius",
                30.0f,
                "Radius (meters) within which unpinned friendly bots search for surrendered comrades to liberate.");

            EnableSmartTankCrewRepair = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableSmartTankCrewRepair",
                true,
                "Tank and vehicle crews route to the sheltered leeward/rear side of the vehicle hull (opposite the enemy firing line / turret threat direction) and crouch behind the armor before repairing.");

            EnableSmartWallSideCover = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableSmartWallSideCover",
                true,
                "Ensure defenders and squads stand BEHIND walls/cover (with the wall between the soldier and incoming fire) rather than standing on the exposed front side with the wall at their back, and keep stationary cover/objective defenders crouched.");

            EnableThreatSectorConcentration = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableThreatSectorConcentration",
                true,
                "Stationary defenders and overwatch troops orient their gaze toward known enemy contact sectors (spotted/loud/aware squads) and spot targets along their watched sector faster, while leaving quiet unspotted flanks open to flanking maneuvers.");

            EnableLocalContactCallouts = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableLocalContactCallouts",
                true,
                "When a soldier visually spots an enemy, share that enemy's last-known contact position with nearby friendly bots within 15m so nearby squadmates orient their gaze toward the threat sector without granting X-ray wallhacks.");

            EnableLastKnownSuppression = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableLastKnownSuppression",
                true,
                "When a confirmed enemy ducks behind cover, stationary Machine Gunners / automatic riflemen fire a short suppressive burst at the last-known cover edge and nearby infantry within range can flush the cover with a fragmentation grenade.");

            EnableIndoorCeilingPronePrevention = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableIndoorCeilingPronePrevention",
                true,
                "Prevent soldiers inside buildings, bunkers, and pillboxes (where a low ceiling is overhead) from dropping Prone under windowsills or stairs, keeping them in a functional Crouch fighting stance.");

            EnableBoundingOverwatch = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableBoundingOverwatch",
                true,
                "Attacking infantry advancing under suppression execute staggered 5-second crouched bounds alternated with 4-second overwatch firing pauses so half the squad provides covering fire while the other half advances.");

            EnableMacroObjectiveDirector = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableMacroObjectiveDirector",
                true,
                "6.0s MasterClient HQ Objective Command: keeps ~20% of autonomous squads garrisoning newly captured objectives (prioritizing contested/threatened points) while directing remaining squads to attack or counterattack uncaptured objectives.");

            EnableCoordinatedCounterattacks = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableCoordinatedCounterattacks",
                true,
                "HQ Coordinated Counterattacks: counts squads already en route to a lost objective, lets one nearby squad probe straight back in when intel shows it undefended, stages briefly (max 15s) to push together with incoming reinforcements when defended so held points keep their defenders, and rallies available AI squads onto one reachable objective if all points are lost (never overrides player or scripted squads).");

            EnableProactiveEmplacementStaffing = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableProactiveEmplacementStaffing",
                true,
                "Defending and garrisoning squads proactively assign an available rifleman/gunner to crew nearby empty static weapons (MG tripods, bunker MGs, AT guns, AA guns) or parked armed halftracks facing the threat sector.");

            EnableSmartApcDismount = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableSmartApcDismount",
                true,
                "Infantry riding in AI-driven APCs, halftracks, and trucks dismount immediately when the transport is suppressed, takes hull damage under fire, or comes within 48m of enemy AT/infantry threats rather than riding into point-blank destruction.");

            EnableFriendlyVehicleRightOfWay = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableFriendlyVehicleRightOfWay",
                true,
                "Friendly Infantry Right-of-Way & Anti-Roadkill: AI tanks and wheeled vehicles yield/brake when friendly soldiers (player or AI) or mechanics are in their driving/reversing corridor, nudge friendly AI infantry to step aside off the tracks/road, and prevent friendly vehicles from roadkilling same-faction soldiers on contact.");

            EnableFullVehicleTakeover = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableFullVehicleTakeover",
                true,
                "Full-Vehicle Human Takeover: allows players to enter fully crewed slow/halted (<= 12 km/h) friendly ground vehicles by cleanly displacing the lowest-priority AI seat occupant into a 45s follow/escort role.");

            EnableFieldCasualtyStabilization = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableFieldCasualtyStabilization",
                true,
                "Field Casualty Stabilization: allows players and nearby AI squadmates to stabilize a downed friendly's bleeding once (+45s bleed-out grace) using a bandage (casualty's own first-aid packet first, then helper's) until a medic reaches them.");

            DeathScreenMaxSeconds = config.Bind(
                "8. Ballistics & Immersion",
                "DeathScreenMaxSeconds",
                3.0f,
                new ConfigDescription(
                    "Player QoL: Caps how long the vanilla death screen lingers before squad respawn (0.0 = Vanilla uncapped, default 3.0s; respects Lights-Out Death mod when installed).",
                    new AcceptableValueRange<float>(0.0f, 15.0f)));

            PreventSmallArmsFireAtTanks = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "PreventSmallArmsFireAtTanks",
                true,
                "Stop infantry from uselessly firing small arms (rifles, SMGs, MGs, pistols) or throwing standard fragmentation grenades (< 12mm penetration) at buttoned-up armored tanks/vehicles unless they can actually penetrate a vehicle part/wheel/track or flush out an exposed crew member.");

            EnablePointBlankMelee = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnablePointBlankMelee",
                true,
                "In point-blank CQB (<= 3.8m with bayonet, <= 2.5m with any weapon, or <= 5.0m when empty/reloading/bolt-cycling), bots automatically fix/unfold bayonets, stand up, close distance, draw knives when empty, and execute bayonet stabs, melee slashes, and rifle butt-strokes instead of crouched point-blank mag-dumping.");

            EnableStrategicDoorDiscipline = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableStrategicDoorDiscipline",
                true,
                "Strategic Door & Window Shutter Discipline: prevents indoor bots from accidentally popping open closed window shutters and side doors as they walk past, closes doors behind advancing/garrisoning troops once squadmates are clear, and pulls window shutters closed when heavily suppressed, reloading, or bandaging.");

            EnableCombinedArmsPrioritySupport = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableCombinedArmsPrioritySupport",
                true,
                "Combined-Arms Priority Support: AI tanks, emplacements/turrets, and CAS aircraft prioritize KNOWN enemy squads and vehicles (Spotted/Marked squads, active Friendly Radio Support Requests, and enemy squads actively engaging friendly infantry) instead of randomly attacking lone targets or orbiting the first objective in the list.");

            EnableBridgeCrossingDiscipline = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableBridgeCrossingDiscipline",
                true,
                "Bridge Crossing, Parapet Cover & Bipod Propping: prevents vanilla's 5m-35m sideways squad-spacing scatter from flinging waypoints off bridges into rivers/ravines, while letting suppressed bridge troops hug deck-safe parapet walls/pillars, prop gunner bipods on bridge balustrades, and bound safely along the span.");

            EnableLiveGrenadeReflexes = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableLiveGrenadeReflexes",
                true,
                "Live Grenade Kick-Back & Evasion Reflexes: brave/close bots can safely kick back reachable live enemy time-fuse grenades clear of friendlies and walls (synced in Co-op), while other threatened soldiers shout a grenade warning and sprint out of the blast radius or dive prone.");

            EnableShellShockSurrender = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableShellShockSurrender",
                true,
                "Shell-Shocked & Skittish Dynamic Surrender: isolated, heavily suppressed/shell-shocked Skittish ([Cautious] / [Triage]) or green rookie soldiers who are overrun at close range (<= 18m) with no inspiring Squad Leader nearby can dynamically surrender (SurrenderSynched), and can later be liberated by friendly counterattacks.");

            EnableRadiomanIntelNet = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableRadiomanIntelNet",
                true,
                "Radioman-Gated Command & Combined-Arms Net: squads only broadcast distant enemy contacts/armor sightings to friendly Tanks, CAS Aircraft, Artillery, and HQ Reserve Squads if they have an alive Radioman within 30m of their Squad Leader or are within 45m voice/visual contact of friendly forces.");

            EnableTacticalVoiceCallouts = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableTacticalVoiceCallouts",
                true,
                "Audible GOAP Plan Voice Callouts: soldiers audibly announce coordinated plan transitions in their native faction voice ('Covering fire!', 'I'm moving!', 'Grenade!', 'Radioman is dead!', 'I'll take his seat!').");

            EnableFactionNetDoctrines = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableFactionNetDoctrines",
                true,
                "Nation-Specific Command Net & Tactical Doctrines: gives all 20 Easy Red 2 factions (USA, Germany, USSR, UK, Japan, France, Italy, Poland, China, Finland, Mongolia, Manchukuo, Canada, Australia, New Zealand, India, Gurkha, Greece, Romania, Hungary + balanced default fallback) historically authentic radio net, flanking, emplacement, and GOAP cost habits.");

            EnableBattleAtmosphereDirectives = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableBattleAtmosphereDirectives",
                true,
                "Battle Atmosphere Directives (9 Theater Archetypes): applies bounded +/-10-25% historical theater & mission-specific doctrine modifiers at battle load (Order No. 227, Kessel Pocket, Urban Fortress, Amphibious Beachhead, Siege of Bastogne, Pacific Bunker & Night Gyokusai, Mountain Ridge Grind, Blitzkrieg Schwerpunkt, Night Airborne Coup de Main).");

            BroadcastBattleAtmosphereChat = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "BroadcastBattleAtmosphereChat",
                true,
                "Broadcast [HQ Dispatch] Atmosphere Banner in Chat: posts a single brief historical theater directive dispatch ~4s after battle load (local chat in Solo; Host-synced to all vanilla & modded players in Co-op).");

            EnableCoopAirborneSpawnFix = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableCoopAirborneSpawnFix",
                true,
                "Vanilla Co-op Fix: hot-starts aircraft engine, throttle, and cruise velocity when a multiplayer client spawns into an airborne plane, and keeps remote client aircraft isGrounded state synced on the Host so enemy AI fighters intercept them.");

            EnableTankRockUnstickAssist = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableTankRockUnstickAssist",
                true,
                "Vanilla Physics Fix: applies a smooth sprocket/track crawl impulse when a tank's discrete WheelCollider rays get high-centered on a rock, stump, or trench lip while throttle is held.");

            EnableUrgentVehicleCruiseSpeed = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableUrgentVehicleCruiseSpeed",
                true,
                "Vanilla AI Fix: lifts vanilla AIVehicle's hardcoded 16-17 km/h speed governor on clear straightaways (scaled to each vehicle's maxKmhSpeed: up to ~44-46 km/h for transports, ~40 km/h for armored cars, ~34 km/h for fast tanks) while keeping vanilla cornering, waypoint lookahead braking, and friendly right-of-way intact.");

            EnableVehicleRoadAndClearPathing = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableVehicleRoadAndClearPathing",
                true,
                "Vehicle & Tank Pathing Differentiation: biases A.F.vehicleGrid (wheeled vehicles and tanks; never infantry) toward mapped roads (excluding rivers), wide unobstructed corridors, and gentler grades, and prevents any-angle path smoothing from corner-cutting off curving roads into trees, rubble, or tight gaps.");

            EnableSmartVehicleAmmoSelection = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableSmartVehicleAmmoSelection",
                true,
                "Vanilla AI Fix: prevents tanks and attack planes from wasting heavy AP/APHE/HEAT cannon rounds on foot infantry when they have a loaded Coaxial, Hull, or Wing Machine Gun.");

            EnableAntiDogpileMedicTriage = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableAntiDogpileMedicTriage",
                true,
                "Vanilla AI Fix: prevents 3-4 medics from dogpiling the same wounded soldier (caps at 1 medic, or 2 max if the first is distant/suppressed), releases the claim immediately if the medic dies or goes down, and fans extra medics out to other wounded allies.");

            EnableBuddyResupply = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableBuddyResupply",
                true,
                "Emergent GOAP Buddy Resupply: bots visit live Medics for extra bandages (RefillBandages), borrow ammo from Riflemen/Support carriers (BorrowAmmos), and Support carriers proactively feed dry MG/AT squadmates.");

            EnableEmergentWearableScavenge = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableEmergentWearableScavenge",
                true,
                "Emergent GOAP Radio Inheritance & Helmet Recovery: squads that lost their Radioman can loot and equip (SetWerable) a fallen friendly or enemy radio backpack to reconnect to the HQ Command Net, and helmetless bots pick up knocked-off or player-gifted helmets.");

            EnableBuddyCasualtyDragging = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableBuddyCasualtyDragging",
                true,
                "Emergent GOAP Buddy Casualty Dragging: nearby riflemen drag/carry (CarryBodySynched) wounded teammates out of open fire into cover or directly to a nearby friendly/player Medic.");

            EnableTacticalRetreatsAndRegroup = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableTacticalRetreatsAndRegroup",
                true,
                "3-Tier Tactical Retreats & Regroup: enables Command Net sector withdrawals for shattered squads, Squad Leader fighting withdrawals (smoke + 'Retreat!' callout + fallback rally point) when mauled or facing uncounterable close armor, and individual 'Oh Shit' break-contact sprints before surrendering.");

            EnableSpecialMunitionsAndSappers = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableSpecialMunitionsAndSappers",
                true,
                "Special Munitions & Sapper AI: teaches bots to deploy AT/AP pressure mines along safe defensive/bridge choke points (with friendly proximity & objective-edge safety checks and friendly vehicle mine avoidance), use heavy satchels against enemy bunkers/emplacements, and deploy heavy tripod/weapon recipes.");

            EnableEmergentDecisionEngine = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableEmergentDecisionEngine",
                true,
                "H.A.R.M. 3-Tier Emergent Decision Engine (Heuristic Action & Risk Model — Survive/Win + Lethality Lever, Asymmetric Danger Stamps, Two-Speed Reflexes, and 2-3 Ply Prerequisites).");

            EnableEmergentDebugTelemetry = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableEmergentDebugTelemetry",
                false,
                "Diagnostics (Default OFF): emits 30s + match-end emergent signal telemetry summaries ([HARMTelemetry], [HARMMIA], [HARMT3]) to BepInEx/LogOutput.log (default false).");

            EnableArmorObjectiveStandoff = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableArmorObjectiveStandoff",
                true,
                "Armor Objective Overwatch Standoff: holds gun tanks and armored vehicles at a 55-80m LOS overwatch perimeter outside contested objectives (and 65m for friendly tankSupport calls) instead of rushing into close infantry CQB, except flamethrower tanks, transports, or wiped-out infantry / overtime desperation.");

            EnableCoordinatedChargeDiscipline = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableCoordinatedChargeDiscipline",
                true,
                "Coordinated Banzai & Squad Charge Discipline: requires critical mass (>= 5 alive attackers/nearby friendlies), living Squad Leader, and tight cohesion (~22m) before triggering Banzai/Squad charges or vanilla isChargeSquad surges so isolated 1-3 man remnants fight with stealth & cover instead of solo suicide charges.");

            EnableProceduralMicroCover = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableProceduralMicroCover",
                true,
                "Procedural Micro-Cover Fallback: when map-authored static CombatCover nodes are absent (e.g. Pacific jungles, dunes, rocks, berms), probes solid nearby boulders, trees, earthen banks, and wall corners (<= 9.5m) for crouched 3D-LOS-shielded micro-cover.");

            CoverSeekRadiusMeters = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "CoverSeekRadiusMeters",
                14.0f,
                "Base search radius (meters, clamped 10-32m; F6 cycles 14m / 20m / 26m) for Infantry CombatCover seeking.");

            CoverDisciplinePreset = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "CoverDisciplinePreset",
                1,
                "H.A.R.M. Infantry Cover Discipline preset (0 = Aggressive [push longer under light fire], 1 = Balanced [default], 2 = Cautious [seek cover earlier and hold shelter longer]).");

            EnableInfantryHvtTargeting = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "EnableInfantryHvtTargeting",
                true,
                "Infantry High-Value Target (HVT) Priority: prioritizes firing Machine Gunners, AT gunners near friendly armor, Squad Leaders, Radiomen, and Snipers cleanly (stronger for Marksmen and Veterans) with historical theater-aware Medic rules and zero artificial player bias.");

            AiArtilleryFactionCooldownSeconds = config.Bind(
                "6. Tactical Self-Preservation & Muzzle Discipline",
                "AiArtilleryFactionCooldownSeconds",
                75.0f,
                "Minimum faction-wide cooldown (seconds, 0-300; set 0 to disable for external cooldown mods) between AI explosive artillery fire missions (HE/APHE). Human player and smoke calls are unaffected.");

            // 7. AI Role Personalities (3 Archetypes per Infantry & Vehicle Role)
            EnableRolePersonalities = config.Bind(
                "7. AI Role Personalities",
                "EnableRolePersonalities",
                true,
                "Master toggle for the 3-per-role AI Personality system across all infantry, vehicle, and aircraft roles.");

            EnableInfantryPersonalities = config.Bind(
                "7. AI Role Personalities",
                "EnableInfantryPersonalities",
                true,
                "Enable role-weighted personalities for Squad Leaders, Assaulters, Riflemen, Machine Gunners, Marksmen, Anti-Tank/Sappers, and Medics.");

            EnableVehicleAndPilotPersonalities = config.Bind(
                "7. AI Role Personalities",
                "EnableVehicleAndPilotPersonalities",
                true,
                "Enable role-weighted personalities for Armored Tank Crews, Light/Wheeled Vehicle Crews, and Aircraft Pilots.");

            VeterancyCuresSkittishness = config.Bind(
                "7. AI Role Personalities",
                "VeterancyCuresSkittishness",
                true,
                "Cautious/Skittish rookies gradually shed their panic suppression penalties as they survive and gain Veterancy while retaining their smart cover habits.");

            ShowPersonalityInSquadRoster = config.Bind(
                "7. AI Role Personalities",
                "ShowPersonalityInSquadRoster",
                true,
                "Display each squadmate's personality trait (e.g. [Shock], [Anchor], [Deadeye]) in the bottom-left Squad Roster UI.");

            // 8. Ballistics, Plane Audio De-Throbber & Battlefield Immersion
            EnablePlaneAudioSmoothing = config.Bind(
                "8. Ballistics & Immersion",
                "EnablePlaneAudioSmoothing",
                true,
                "Client-side Plane Engine Loop De-Throbber: desynchronizes aircraft loop start times across near/far audio clips, clamps Doppler pitch spikes (<= 0.22), and low-pass smooths engine pitch transitions to eliminate repetitive flyby throbbing.");

            EnableDynamicSoldierVoicePitch = config.Bind(
                "8. Ballistics & Immersion",
                "EnableDynamicSoldierVoicePitch",
                true,
                "Individualistic deterministic soldier voices: assigns each soldier a consistent subtle vocal pitch offset (0.93x-1.07x) derived from their identity and age, with minor per-callout inflection and combat-stress lift.");

            EnableThinCoverBulletPenetration = config.Bind(
                "8. Ballistics & Immersion",
                "EnableThinCoverBulletPenetration",
                true,
                "Material-aware thin-cover bullet penetration: allows full-power rifle, MG, and high-caliber rounds to penetrate thin wooden fences, doors, shutters, and light planks once with reduced velocity while solid terrain, masonry, and armor still stop rounds.");

            EnableHumanBulletOverPenetration = config.Bind(
                "8. Ballistics & Immersion",
                "EnableHumanBulletOverPenetration",
                true,
                "Realistic human bullet over-penetration: allows full-power rifle, MG, HMG, and anti-materiel rounds with sufficient kinetic energy and clean exit geometry to pass through a soldier once with reduced velocity/damage and slight deflection, while pistols and SMGs stop inside torso/armor.");

            EnableRealisticVehicleArmorAndTopAttack = config.Bind(
                "8. Ballistics & Immersion",
                "EnableRealisticVehicleArmorAndTopAttack",
                true,
                "Realistic aircraft top-attack AP roof penetration, cockpit MG spall protection, and enclosed tank crew external blast protection.");

            EnableParachuteWindDrift = config.Bind(
                "8. Ballistics & Immersion",
                "EnableParachuteWindDrift",
                true,
                "Airborne parachute realism: softens paratrooper vertical descent speed by ~25% and adds smooth high-altitude canopy wind drift that tapers off before landing.");

            EnableSpectatorHudRetention = config.Bind(
                "8. Ballistics & Immersion",
                "EnableSpectatorHudRetention",
                true,
                "Keep the Mission Objectives/Tickets/Phase HUD (MissionStatusGUI) and 3D world objective/unit markers visible in Free Camera and Auto Battle Camera (press F in Spectator/Free Cam to cycle Full Tactical -> Objectives Only -> Clean Cinema).");

            EnableFriendlyBlastWarnings = config.Bind(
                "8. Ballistics & Immersion",
                "EnableFriendlyBlastWarnings",
                true,
                "Warn human players when inside a friendly artillery barrage blast radius (centered HUD banner for modded players, plus team-only Co-op chat alert for vanilla clients).");

            EnableSpectatorBotInspector = config.Bind(
                "8. Ballistics & Immersion",
                "EnableSpectatorBotInspector",
                true,
                "Display a live Spectator Bot Inspector readout (Bot #ID matching BotActionTrace.jsonl, Role/Personality, Veterancy, Net/Squad Order, GOAP Goal -> Actions, and Combat Vitals) below the top Objective Bar when aiming near a bot in Free Camera.");

            EnableCalmAutoCamera = config.Bind(
                "8. Ballistics & Immersion",
                "EnableCalmAutoCamera",
                true,
                "Smooth, cinematic Auto Battle Camera: enforces a 3.5s minimum shot hold, removes 0-grace 0.8s lookahead chain-cutting, extends shot duration (10-16s), softens damping/handheld jitter, fixes 50Hz vehicle/plane render stutter, and calms respawn-menu mouse hover flickering.");

            EnableObjectiveBarFactionNames = config.Bind(
                "8. Ballistics & Immersion",
                "EnableObjectiveBarFactionNames",
                true,
                "QoL: Display formatted Faction + Alliance names (e.g. 'Germany (Axis)', 'USSR (Allies)') on the matching Left and Right sides of the top Objective Bar.");

            EnableBloodSmokeWaterOcclusion = config.Bind(
                "8. Ballistics & Immersion",
                "EnableBloodSmokeWaterOcclusion",
                true,
                "Vanilla Visual Fix: suppresses disembodied 'ghost' blood sprays when flesh impacts occur underwater, across a water surface, or behind/inside tactical smoke clouds (swapping to ImpactFX_flesh_noBlood so impact audio still plays), and normalizes pooled blood particle depth-sorting so ambient map smoke and water transparencies never sort behind blood mist.");

            EnableTacticalReloadAndBipodCancel = config.Bind(
                "8. Ballistics & Immersion",
                "EnableTacticalReloadAndBipodCancel",
                true,
                "Player QoL: allows emergency animation canceling during reloads and mounted bipod states (weapon switch, knife/melee, grenade throw, vault, single-bullet fire interrupt, brief sprint hold, or dismounting bipod) without enabling fast-reload timing or ammo exploits.");

            EnableAlwaysShowSquadNames = config.Bind(
                "8. Ballistics & Immersion",
                "EnableAlwaysShowSquadNames",
                true,
                "Player QoL: Always display your squadmates' names in the bottom-left Squad Roster HUD during gameplay (instead of hiding them unless selecting a squad or respawning).");

            EnableInWorldSquadMemberNames = config.Bind(
                "8. Ballistics & Immersion",
                "EnableInWorldSquadMemberNames",
                true,
                "Player QoL: Draw 3D overhead names in-world exclusively for members of your own squad within 65m (other friendly squads remain hover-only so the screen stays uncluttered).");

            EnableMapSquadLabels = config.Bind(
                "8. Ballistics & Immersion",
                "EnableMapSquadLabels",
                true,
                "Player QoL: Label friendly squads on the tactical map (M) with their single-letter phonetic squad code (A, B, C, etc., matching Able, Baker, Charlie...).");

            EnableRadioMapHqOverlay = config.Bind(
                "8. Ballistics & Immersion",
                "EnableRadioMapHqOverlay",
                true,
                "Radio-Gated M-Map HQ Net: When opening the tactical map (M) with a live Radioman/relay link, displays HQ's active Tier 3 plan, friendly squad roles/maneuver arrows, and synced Co-op status (freezes stale if your radio link is cut).");

            EnableCoopVanillaHqRadioChat = config.Bind(
                "8. Ballistics & Immersion",
                "EnableCoopVanillaHqRadioChat",
                true,
                "Co-op Host: Send brief rate-limited [HQ Radio] plan updates to unmodded vanilla Co-op teammates whose squad has an active radio link.");

            OrderNotificationMode = config.Bind(
                "8. Ballistics & Immersion",
                "OrderNotificationMode",
                0,
                new ConfigDescription(
                    "Player QoL: HQ & Squad order notification style (0 = Compact Corner Dispatch [default], 1 = Minimal M-Map & Voice Only, 2 = Vanilla Center Banner).",
                    new AcceptableValueRange<int>(0, 2)));
            if (EnableVanillaPvpMode != null && EnableVanillaPvpMode.Value)
                ApplyVanillaPvpMode(true);
        }

        private static ConfigEntry<bool>[] GetVanillaPvpEntries()
        {
            return new ConfigEntry<bool>[]
            {
                EnableThinCoverBulletPenetration,
                EnableHumanBulletOverPenetration,
                EnableRealisticVehicleArmorAndTopAttack,
                EnableTacticalReloadAndBipodCancel,
                EnableQuickTapSpot,
                EnableFriendlyBlastWarnings,
                EnableSpectatorHudRetention,
                EnableSpectatorBotInspector,
                EnableBloodSmokeWaterOcclusion,
                EnableAlwaysShowSquadNames,
                EnableInWorldSquadMemberNames,
                EnableMapSquadLabels,
                EnableRadioMapHqOverlay
            };
        }

        public static void ApplyVanillaPvpMode(bool enabled)
        {
            ConfigEntry<bool>[] entries = GetVanillaPvpEntries();
            if (enabled)
            {
                if (_prePvpSnapshot == null || _prePvpSnapshot.Length != entries.Length)
                {
                    _prePvpSnapshot = new bool[entries.Length];
                    for (int i = 0; i < entries.Length; i++)
                        _prePvpSnapshot[i] = entries[i] != null && entries[i].Value;
                }
                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i] != null)
                        entries[i].Value = false;
                }
            }
            else
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i] == null)
                        continue;
                    entries[i].Value = (_prePvpSnapshot != null && i < _prePvpSnapshot.Length)
                        ? _prePvpSnapshot[i]
                        : (entries[i].DefaultValue is bool defVal && defVal);
                }
                _prePvpSnapshot = null;
            }
        }

        public static void SetBundleEntries(bool state, params ConfigEntry<bool>[] entries)
        {
            if (entries == null) return;
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i] != null && !ModCompat.IsEntryAutoYielded(entries[i]))
                    entries[i].Value = state;
            }
        }
    }
}
