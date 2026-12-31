using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EasyRed2HumanAI.Logic;
using HarmonyLib;
using UnityEngine;

namespace EasyRed2HumanAI
{
    /// <summary>
    /// Detects companion and overhaul BepInEx plugins at startup, automatically yields overlapping
    /// Battle Hardened features without mutating user .cfg entries, and bridges live bot state with AI Rescue System.
    /// </summary>
    public static class ModCompat
    {
        private const int BitCount = 28;
        private const string AiRescueGuid = "2ndarium.Rescue.System";
        private const string DeathScreenEffectGuid = "er2.deathscreen.effect";
        private const string ImmersiveHudGuid = "cochonnes.er2.immersivehud";
        private const string UnitDynamicsGuid = "er2.unitdynamics";
        private const string AcmGuid = "AdvancedCombatMovement";
        private const string ReduxModConfiguratorGuid = "er2.reduxconfigurator";
        private const string BloodWorksManagerGuid = "ER2_BloodWorks";
        private const string ModernUiOverhaulGuid = "com.er2.modernuioverhaul";
        private const string BlastFxGuid = "er2.blastfx";
        private static bool _acmDetected;

        private readonly struct ModRule
        {
            public readonly string Guid;
            public readonly string NamePrefix;
            public readonly string ShortName;
            public readonly CompatModTier Tier;
            public readonly CompatYieldFlags YieldFlags;
            public readonly string HotkeyNote;
            public readonly KeyCode[] SharedHotkeys;

            public ModRule(
                string guid,
                string shortName,
                CompatModTier tier,
                CompatYieldFlags yieldFlags,
                string hotkeyNote = null,
                string namePrefix = null,
                KeyCode[] sharedHotkeys = null)
            {
                Guid = guid;
                NamePrefix = namePrefix;
                ShortName = shortName;
                Tier = tier;
                YieldFlags = yieldFlags;
                HotkeyNote = hotkeyNote;
                SharedHotkeys = sharedHotkeys;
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
            public readonly KeyCode[] SharedHotkeys;

            public DetectedModInfo(string guid, string shortName, string version, CompatModTier tier, CompatYieldFlags yieldFlags, string hotkeyNote, KeyCode[] sharedHotkeys = null)
            {
                Guid = guid;
                ShortName = shortName;
                Version = version;
                Tier = tier;
                YieldFlags = yieldFlags;
                HotkeyNote = hotkeyNote;
                SharedHotkeys = sharedHotkeys;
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
                "F7 (Dogtag Archive)",
                sharedHotkeys: new[] { KeyCode.F7 }),
            new ModRule(
                "local.er2.magfix",
                "Magfix",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.TacticalReloadAndBipodCancel,
                null,
                "magfix"),
            new ModRule(
                "er2.advancedweaponhandling",
                "Adv. Weapon Handling",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.TacticalReloadAndBipodCancel,
                null,
                "Advanced Weapon Handling"),
            new ModRule(
                "er2.squadcommand",
                "Easy Red Gate",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.MacroObjectiveDirector,
                "F8 (God View), M (RTS Rally)",
                "Easy Red Gate",
                new[] { KeyCode.F8, KeyCode.M }),
            new ModRule(
                "com.mainquestish.er2commandview",
                "ER2 Command View",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.MacroObjectiveDirector |
                CompatYieldFlags.TacticalRetreatsAndRegroup,
                "F2 (Command View), M (Map in RTS)",
                "ER2 Command View",
                new[] { KeyCode.M }),
            new ModRule(
                "com.er2mods.FlamethrowerExplode",
                "Flamethrower Explode",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.FlamethrowerTankRupture,
                null,
                "ER2 Explosive Flamethrower Tank"),
            new ModRule(
                "ER2_TankAIOverhaul",
                "Tank AI Overhaul",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.CombinedArmsPrioritySupport |
                CompatYieldFlags.SmartVehicleAmmoSelection |
                CompatYieldFlags.VehicleRoadAndClearPathing |
                CompatYieldFlags.UrgentVehicleCruiseSpeed |
                CompatYieldFlags.SmartApcDismount,
                null,
                "Tank AI Overhaul"),
            new ModRule(
                UnitDynamicsGuid,
                "Unit Anim Overhaul",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.AutoPeekOverCover,
                null,
                "Unit Animation Overhaul"),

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
                "F7 (Dogtag Archive)",
                sharedHotkeys: new[] { KeyCode.F7 }),
            new ModRule(
                "ca.antoi.er2.tacticalai",
                "ER2 Realism Overhaul",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.BoundingOverwatch |
                CompatYieldFlags.MacroObjectiveDirector |
                CompatYieldFlags.AntiStacking |
                CompatYieldFlags.ProactiveEmplacementStaffing |
                CompatYieldFlags.CombinedArmsPrioritySupport |
                CompatYieldFlags.ThinCoverPenetration |
                CompatYieldFlags.SmartApcDismount |
                CompatYieldFlags.ParachuteWindDrift |
                CompatYieldFlags.SpectatorHudRetention |
                CompatYieldFlags.ProceduralMicroCover |
                CompatYieldFlags.AutoPeekOverCover,
                hotkeyNote: null,
                namePrefix: "Easy Red 2 Realism Overhaul"),
            new ModRule(
                AcmGuid,
                "ACM",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.FriendlyVehicleRightOfWay |
                CompatYieldFlags.LiveGrenadeReflexes |
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.TacticalReloadAndBipodCancel |
                CompatYieldFlags.QuickTapSpot |
                CompatYieldFlags.VehicleRoadAndClearPathing |
                CompatYieldFlags.UrgentVehicleCruiseSpeed |
                CompatYieldFlags.SmartApcDismount |
                CompatYieldFlags.CombinedArmsPrioritySupport |
                CompatYieldFlags.SmartVehicleAmmoSelection |
                CompatYieldFlags.MacroObjectiveDirector,
                "F9 (Restart Mission)",
                sharedHotkeys: new[] { KeyCode.F9 }),
            new ModRule(
                "com.stixsworldhd.easyred2.ungodlyai",
                "UngodlyAI",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.AdaptiveAiTickScaling |
                CompatYieldFlags.MacroObjectiveDirector |
                CompatYieldFlags.AntiStacking |
                CompatYieldFlags.TacticalRetreatsAndRegroup |
                CompatYieldFlags.CombinedArmsPrioritySupport,
                "F6 (Feature Menu)",
                sharedHotkeys: new[] { KeyCode.F6 }),

            // Clean Companions (0 functional hook yield required; HarmonyX chains cleanly)
            new ModRule("drax.ER2_GunplayOverhaul", "Gunplay Overhaul", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule(BloodWorksManagerGuid, "BloodWorks Manager", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "BloodWorks Manager"),
            new ModRule("ER2_ImpactFX", "ImpactFX", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_FleshWounds", "Flesh Wounds", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_Gore", "BloodWorks Gore", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_DeathAnimations", "Death Anims", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_ReactiveRagdoll", "Reactive Ragdoll", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_RemoveStains", "Remove Stains", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("ER2_RealisticEffects", "Realistic Effects", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.community.cinematicbleedout", "Cinematic Bleedout", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.community.cinematicbleedout.lightsoutcompat", "Cinematic+LightsOut Compat", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8 (Compat Checkbox)", "Cinematic Bleedout - Lights-out", new[] { KeyCode.F8 }),
            new ModRule("ER2_BetterScopes", "Better Scopes", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.turrettraversespeeds", "Turret Traverse", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6/F8 (diagnostics)", sharedHotkeys: new[] { KeyCode.F6, KeyCode.F8 }),
            new ModRule("com.stixsworldhd.easyred2.ungodlygfx", "UngodlyGFX", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8 (Master Toggle)", sharedHotkeys: new[] { KeyCode.F8 }),
            new ModRule("com.stixsworldhd.easyred2.killstreakannouncer", "Killstreak", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("easyred2.customaudio", "CustomAudio", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("liam.easyred2.audio.workbench", "Audio Workbench", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, sharedHotkeys: new[] { (KeyCode)292 /* F11 */, (KeyCode)293 /* F12 */ }),
            new ModRule("local.ssm.asyncoptimizer", "SSM Async Optimizer", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "SSM v2 Async Optimizer"),
            new ModRule("local.bloodworks.optimizer", "BloodWorks Optimizer", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "BloodWorks 2.1.0 Optimizer"),
            new ModRule(DeathScreenEffectGuid, "Lights-Out Death", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8 (Master Toggle)", sharedHotkeys: new[] { KeyCode.F8 }),
            new ModRule("com.er2.modmanager", "ER2 Mod Manager", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.modmanager", "ER2 Mod Manager", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("er2.highvaluetarget", "ER2 Veteran HVT", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Veteran HVT"),
            new ModRule("ER2_Aim_Zoom", "Better Zoom", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Better Zoom"),
            new ModRule("er2.leave-redeploy", "Leave & Redeploy", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Leave & Redeploy"),
            new ModRule("easyred2.biggeratexplosions", "Bigger AT Explosions", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "BiggerATExplosions"),
            new ModRule("com.wenyi.er2.customkillsoundframework", "Kill Sound Framework", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Custom Kill Sound Framework"),
            new ModRule("ER2_RealisticSnowfall", "Realistic Snowfall", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Realistic Snowfall"),
            new ModRule("ER2_RealisticRainfall", "Realistic Rainfall", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Realistic Rainfall"),
            new ModRule("ER2_TemporalAA", "Temporal AA", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Temporal AA"),
            new ModRule("rungrit.er2.fsr3", "ER2 FSR 3", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 FSR 3"),
            new ModRule("ER2_stalingradloudspeakers", "Stalingrad Loudspeakers", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Stalingrad Loudspeakers"),

            // Cochonnes Dynamic ER2 modular suite (Nexus #72)
            new ModRule(ImmersiveHudGuid, "Immersive HUD", CompatModTier.GameplayCompanion, CompatYieldFlags.TacticalReloadAndBipodCancel, "M (Topo/Atlas Map), F9 (Respawn Menu)", sharedHotkeys: new[] { KeyCode.M, KeyCode.F9 }),
            new ModRule("cochonnes.er2.dynamicweather", "Dynamic Weather", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.immersiveeffects", "Immersive Effects", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.advancedmedic", "Advanced Medic", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.enhancedactions", "Enhanced Actions", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.enhancedtps", "Enhanced TPS", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.rebuild", "ER2 Rebuild", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule("cochonnes.er2.scoretracker", "Score Tracker", CompatModTier.CleanCompanion, CompatYieldFlags.None),
            new ModRule(
                "cochonnes.er2.enhancedai",
                "ER2 Enhanced AI",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.NativeDetours |
                CompatYieldFlags.LiveGrenadeReflexes |
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.CombinedArmsPrioritySupport,
                null,
                "ER2 Enhanced AI"),
            new ModRule(
                "cochonnes.er2.vehiclerealism",
                "ER2 Vehicle Realism",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.RealisticVehicleArmor |
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.PlaneAudioSmoothing,
                null,
                "ER2 Vehicle Realism"),

            // Third-party AI & combat plugins observed in community logs (NamePrefix fallback covers arbitrary author GUIDs)
            new ModRule(
                "local.er2.battlehud",
                "ER-V Battle HUD",
                CompatModTier.HeavyOverhaul,
                CompatYieldFlags.NativeDetours |
                CompatYieldFlags.RealisticVehicleArmor |
                CompatYieldFlags.SmartTankCrewRepair |
                CompatYieldFlags.TacticalReloadAndBipodCancel |
                CompatYieldFlags.QuickTapSpot |
                CompatYieldFlags.PlaneAudioSmoothing,
                "F7/F8/F10 (ER-V HUD/Reload/Splash)",
                "ER2 Battle HUD",
                new[] { KeyCode.F7, KeyCode.F8, KeyCode.F10 }),
            new ModRule("erv.company.gun-audio", "ER-V Gun Audio", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Company Gun Audio"),
            new ModRule("erv.map.colorgrading", "ER-V Color Grading", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Map Color Grading"),
            new ModRule("local.erv.decaldrop", "ER-V Decal Drop", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Decal Drag Import"),
            new ModRule("erv.bf1.death", "ER-V BF1 Death", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V BF1 Death"),
            new ModRule("erv.campaign.gallery", "ER-V Campaign Gallery", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Campaign Gallery"),
            new ModRule("erv.public.armory", "ER-V Armory", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Armory"),
            new ModRule("erv.shanghai.briefing", "ER-V Briefings", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V campaign briefings"),
            new ModRule("erv.iwo.operations", "ER-V Operations", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V | Eighteen operations"),
            new ModRule("erv.company.tiers", "ER-V Company Tiers", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V | Company finish rows"),
            new ModRule("erv.field.motion", "ER-V Field Motion", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Field Motion"),
            new ModRule("erv.front.hud", "ER-V Front HUD", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Front HUD"),
            new ModRule("erv.landing", "ER-V Beach Landings", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Beach Landings"),
            new ModRule("erv.laststand", "ER-V Last Stand", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Last Squad Music"),
            new ModRule("erv.local.quickheal", "ER-V Quick Heal", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V | Field dressing"),
            new ModRule("erv.local.riflecup", "ER-V Rifle Cup", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V | Rifle cup"),
            new ModRule("erv.map.underground", "ER-V Underground Map", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Operation Underground"),
            new ModRule("erv.menu.continuity", "ER-V Menu Music", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Menu Music Continuity"),
            new ModRule("erv.typography", "ER-V Typography", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Typography"),
            new ModRule("erv.operations.invite", "ER-V Ops Invite", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V | Operations 2.5"),
            new ModRule("erv.private-room-search", "ER-V Room Search", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Private Room Search"),
            new ModRule("erv.private.warehouse-collapse", "ER-V Panzerstorm", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Panzerstorm warehouse"),
            new ModRule("erv.sandbox.entry", "ER-V Sandbox Entry", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Sandbox Entry"),
            new ModRule("erv.tank.sight.wheel", "ER-V Tank Sight", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V \u00B7 \u624B\u52A8\u70AE\u955C"),
            new ModRule("erv.training.ui", "ER-V Training UI", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Training and Chinese UI"),
            new ModRule("erv.transport.return", "ER-V Landing Return", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V | Landing return"),
            new ModRule("erv.underground.localmedia", "ER-V Underground Media", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Operation Underground installed media"),
            new ModRule("erv.vehicle.damage.fx", "ER-V Vehicle Damage FX", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER V Vehicle Damage FX"),
            new ModRule(null, "Rock Traversal", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Rock Traversal"),
            new ModRule("erv.underground.workshop.media", "Op Underground Media", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Operation Underground Workshop Media"),
            new ModRule(
                "easyred2.artillerycooldown",
                "Artillery Cooldown",
                CompatModTier.GameplayCompanion,
                CompatYieldFlags.AiArtilleryFactionCooldown,
                null,
                "Artillery Cooldown"),
            new ModRule("er2.grenade_avoidance", "Grenade Avoidance", CompatModTier.GameplayCompanion, CompatYieldFlags.LiveGrenadeReflexes, null, "ER2 Grenade Avoidance"),
            new ModRule("easyred2.aitankignore", "AI Tank Ignore", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "AI Tank Ignore"),
            new ModRule("ER2_Survivability", "ER2 Survivability", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Survivability"),
            new ModRule("er2.aifood", "ER2 AI Food", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 AI Food"),
            new ModRule("er2.combattweaks", "ER2 Combat Tweaks", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Combat Tweaks"),
            new ModRule("alkern.reinforcement", "Reinforcement", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F10 (Reinforcement Menu)", "Reinforcement Easy Red 2", new[] { KeyCode.F10 }),
            new ModRule("com.ryan.easyred2.maxunitsandtickets", "Max Units & Tickets", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Max Units"),
            new ModRule("ER2_FreeAim", "Free Aim", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Free Aim"),
            new ModRule("UniversalRecoilControl", "Universal Recoil", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F5 (Recoil Menu)", "Universal Recoil Control", new[] { KeyCode.F5 }),
            new ModRule("com.er2mods.LocalWorkshop", "Workshop Loader", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 - Local Workshop Loader"),

            // Audited Nexus Ecosystem Clean Companions (BepInEx 6 IL2CPP, 0 NativeDetour overlaps)
            new ModRule("com.easyred2.hdri", "Easy Red 2 HDRI", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6-F10 (HDRI Controls)", "Easy Red 2 HDRI", new[] { KeyCode.F6, KeyCode.F7, KeyCode.F8, KeyCode.F9, KeyCode.F10 }),
            new ModRule("quentin.er2.hdriweathersync", "HDRI Weather Sync", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "HDRI Dynamic Weather Sync"),
            new ModRule("quentin.er2.snowwindsync", "Snow & Rain Wind Sync", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Snow & Rain Wind Sync"),
            new ModRule("er2.streaming.overhaul", "Asset Streaming", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Asset Streaming Overhaul"),
            new ModRule("ER2_Spawner", "ER2 Spawner", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6 (Spawn Menu)", "ER2 Spawner", new[] { KeyCode.F6 }),
            new ModRule("ER2_CheatMenu", "ER2 Cheat Menu", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Cheat Menu"),
            new ModRule("rockfix", "AT Rock Fix", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "rockfix"),
            new ModRule("er2.universalgeneration", "Universal Generation", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Universal Generation"),
            new ModRule("er2.gore", "Gore Enhanced", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Gore Enhanced"),
            new ModRule("er2.limbtweaks", "Limb Tweaks", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Limb Tweaks"),
            new ModRule("er2.deaththroes", "Death Throes", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Death Throes"),
            new ModRule("er2.ragdolldown", "Ragdoll Down", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Ragdoll Down"),
            new ModRule("local.easyred2.downedchance", "Downed Chance", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Downed Chance"),
            new ModRule("er2.morephysics.unitcollision", "More Physics Collision", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 More Physics - Unit Collision"),
            new ModRule("er2.morephysics", "More Physics", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 More Physics"),
            new ModRule("com.er2.modernuioverhaul", "Modern UI Overhaul", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Modern UI Overhaul"),
            new ModRule("com.404nosleepfound.er2.forwardairsupport", "Forward Air Support", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6-F9 (Air Support)", "ER2 Forward Air Support", new[] { KeyCode.F6, KeyCode.F7, KeyCode.F8, KeyCode.F9 }),
            new ModRule("com.404nosleepfound.er2.soviettankdesant", "Soviet Tank Desant", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F5-F10 (Desant Probe)", "ER2 Soviet Tank Desant"),
            new ModRule("jaiden.er2.ghostarmy", "Ghost Army", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Ghost Army"),
            new ModRule("er2.rangefinder", "Simple Rangefinder", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Range Finder"),
            new ModRule("er2.better_squad_list", "Better Squad List", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Better_Squad_List"),
            new ModRule("er2.bettermapnavigation", "Map Waypoints", CompatModTier.CleanCompanion, CompatYieldFlags.None, "M (Map Waypoints)", "BetterMapNavigation", new[] { KeyCode.M }),
            new ModRule("er2.ihud", "Infantry Weapons HUD", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Infantry Weapons HUD"),
            new ModRule("er2.crewdials", "Better Crew Icons", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "CrewDials"),
            new ModRule("er2.compass_and_traverse_indicator", "Compass & Traverse", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "CompassAndTraverseIndicator"),
            new ModRule("er2.whoami", "WhoAmI", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "WhoAmI"),
            new ModRule("er2.cannontime", "Cannon Time Camera", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "CannonTime"),
            new ModRule("er2.customloadout", "Custom Loadout", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "CustomLoadout"),
            new ModRule("com.kenbb.er2.hvapammo", "HVAP Ammo", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "HVAP_Ammo"),
            new ModRule("com.kenbb.er2.ammoandweaponnames_us", "Ammo Names (US)", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "AmmoAndWeaponNames_US"),
            new ModRule("com.kenbb.er2.ammoandweaponnames_ger", "Ammo Names (DE)", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "AmmoAndWeaponNames_Ger"),
            new ModRule("com.kenbb.er2.coaxmgbutton", "Coax MG Button", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "CoaxMGButton"),
            new ModRule("com.kenbb.er2.hullmg_onoff", "Hull MG On-Off", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "HullMG_OnOff"),
            new ModRule("com.kenbb.er2.smartautomaticreload", "Smart Auto Reload", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Smart Automatic Reload"),
            new ModRule("com.kenbb.er2scoreboard", "Live Scoreboard", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F9 (Scoreboard Pause)", "ER2 Scoreboard", new[] { KeyCode.F9 }),
            new ModRule("ER2_Coax_MG_Hotkey", "Coax MG Hotkey", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Coax MG Hotkey"),
            new ModRule("ER2_Boom", "Bigger Explosions", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Explosion Radius"),
            new ModRule("eb.easyred2.healthregen", "Health Regen", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Health Regen"),
            new ModRule("com.dsh.er2.staminaoverhaul", "Running on Empty", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Stamina Overhaul"),
            new ModRule("ER2freelook", "Realistic Free Look", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 FreeLook"),
            new ModRule("com.wenyi.er2.fovunlock", "FOV Unlock", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F7/F8 (FOV Toggle/Menu)", "ER2 FOV Unlock", new[] { KeyCode.F7, KeyCode.F8 }),
            new ModRule("er2.naturalvision", "Natural Vision", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Natural Vision"),
            new ModRule("er2.disablefpsshadow", "Disable FPS Shadow", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Disable FPS Shadow"),
            new ModRule("er2.renderingtweaks", "Rendering Tweaks", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Rendering Tweaks"),
            new ModRule("lovlxshed.er2.removeendscreenblur", "No End-Screen Blur", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Remove End-Of-Match Screen Blur"),
            new ModRule("er2.markeropacityadjust", "Marker Opacity", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Marker Opacity Adjust"),
            new ModRule("com.ryan.easyred2.worldhud", "Squad Members Only", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 World HUD"),
            new ModRule("com.ryan.er2.nointeractionhints", "ER2 Hide Anything", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Hide Anything"),
            new ModRule("er2.footik", "Foot IK", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Foot IK"),
            new ModRule("er2.footplant", "Foot Planting", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Foot Planting"),
            new ModRule("er2.inventorypause", "Inventory Pause", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Inventory Pause"),
            new ModRule("er2.throwablewheel", "Throwable Wheel", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Throwable Wheel"),
            new ModRule("er2.unitinfooverlay", "Unit Inspector", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F10 (Unit Inspector)", "ER2 Unit Inspector", new[] { KeyCode.F10 }),
            new ModRule("er2.weathercontrol", "Sky Control", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Weather Control"),
            new ModRule("er2.zoomanywhere", "Zoom Anywhere", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Zoom Anywhere"),
            new ModRule("com.yourname.easyred2.alwayszoom", "Zoom-In Arma Style", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 - Always Zoom"),
            new ModRule("com.lwb.er2.killfeed", "Kill Feed (HUD)", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8/F9/F10 (Kill Feed UI)", "Easy Red 2 Kill Feed", new[] { KeyCode.F8, KeyCode.F9, KeyCode.F10 }),
            new ModRule("com.you.er2.squadorderminimap", "Squad Order Minimap", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Squad Order Minimap"),
            new ModRule("com.hugojansen.er2.killfeed", "Kill Feed Lite", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Kill Feed"),
            new ModRule("com.hugojansen.er2.sidecompletion", "Faction Completion", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Side Completion"),
            new ModRule("br.er2.factionflags", "Faction Flags", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 - Bandeiras das Faccoes"),
            new ModRule("local.easyred2.postbattlefreeroam", "Post-Battle Free Roam", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Post-Battle Free Roam"),
            new ModRule("er2.pushthefrontlinetweaks", "Push Frontline Tweaks", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Push The Frontline Tweaks"),
            new ModRule("com.zai.unlockalldogtags", "Unlock All Dog Tags", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Unlock All Dog Tags"),
            new ModRule("er2.voiceChanger", "Faction & Voice Changer", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F8 (Faction/Voice Menu)", "Easy Red 2 Voice Changer", new[] { KeyCode.F8 }),
            new ModRule("com.er2mods.AdditiveVoices", "Additive Voice Mixer", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Additive Voice Mixer"),
            new ModRule("com.er2mods.missionorder", "Custom Campaign Order", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 - Custom Campaign Order"),
            new ModRule("com.custom.easyred2rpc", "Better Rich Presence", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Discord RPC"),
            new ModRule("se.headtracker.er2", "HeadTrackER2", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "HeadTrackER2"),
            new ModRule("er2.kamikazedrone", "FPV Kamikaze Drone", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Kamikaze Drone"),
            new ModRule("er2.speedboost", "Speed Boost", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Speed Boost"),
            new ModRule("com.juan.er2clothesanywhere", "Clothes Anywhere", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F6 (Clothes Selector)", "ER2 Clothes Anywhere", new[] { KeyCode.F6 }),

            // Easy Red 2 Field Kit & Redux Modpack (Nexus #187)
            new ModRule("er2.historicalir", "Historical IR", CompatModTier.CleanCompanion, CompatYieldFlags.None, "F7/F8 (ZG1229 IR probe)", "ER2 Historical IR", new[] { KeyCode.F7, KeyCode.F8 }),
            new ModRule("er2.personalmodpack.qol", "FieldKit QoL", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Easy Red 2 Personal Modpack QoL"),
            new ModRule("er2.reduxcombatfeed", "Redux CombatFeed", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Redux CombatFeed"),
            new ModRule("er2.reduxminimap", "Redux Minimap", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Redux Minimap"),
            new ModRule(ReduxModConfiguratorGuid, "Redux Configurator", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Redux Mod Configurator", new[] { (KeyCode)292 /* F11 */ }),

            // Animal Xavier Tactical Command (Nexus #219)
            new ModRule("com.animalxavier.er2.formations", "AX Tactical Formations", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "AX Tactical Formations"),

            // ER2 - Surrender Ambush (Nexus #199)
            new ModRule("com.er2mods.SurrenderAmbush", "Surrender Ambush", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Surrender Ambush"),

            // Mission Checkpoints (Nexus #215)
            new ModRule("er2.mission.checkpoints", "Mission Checkpoints", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Mission Checkpoints"),

            // ER2 Tactical Suite (Nexus #218)
            new ModRule("qhy.er2.artilleryrange", "ER2 Artillery Range", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Artillery Range"),
            new ModRule("dwm.er2.overlay", "ER2 DWM Overlay", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 DWM Overlay"),
            new ModRule("ER2MapRuler", "ER2 Map Ruler", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Map Ruler"),
            new ModRule("qhy.er2.minimap", "ER2 MiniMap", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 \u5C0F\u5730\u56FE"),
            new ModRule("qhy.er2.shellchase", "ER2 Shell Chase", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "ER2 Shell Chase Camera"),

            // Bayonet Charge (Nexus #221)
            new ModRule("er2.bayonet.charge", "Bayonet Charge", CompatModTier.CleanCompanion, CompatYieldFlags.None, null, "Bayonet Charge"),

            // BlastFX (Nexus #213)
            new ModRule(
                BlastFxGuid,
                "BlastFX",
                CompatModTier.CleanCompanion,
                CompatYieldFlags.None,
                "F10 (BlastFX Test)",
                "BlastFX",
                new[] { KeyCode.F10 })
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
        [PersistentAcrossScenes("Detected BepInEx plugin registry populated once at startup")]
        private static readonly List<DetectedModInfo> _detectedMods = new List<DetectedModInfo>(16);
        [PersistentAcrossScenes("Static config-entry to CompatYieldFlags lookup table populated at startup")]
        private static readonly Dictionary<ConfigEntry<bool>, CompatYieldFlags> _entryToFlag = new Dictionary<ConfigEntry<bool>, CompatYieldFlags>(BitCount + 4);
        [PersistentAcrossScenes("Detected shared hotkey owners across installed plugins")]
        private static readonly Dictionary<KeyCode, string> _sharedHotkeyOwners = new Dictionary<KeyCode, string>(16);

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
        private static Func<int> _aiRescueTreatingCount;
        private static Func<int, bool> _aiRescueTreatingContains;
        private static Func<int> _aiRescueDefendingCount;
        private static Func<int, bool> _aiRescueDefendingContains;

        // Live Lights-Out Death Effect bridge (zero-alloc static bool field access)
        private static bool _hasDeathScreenEffectBridge;
        private static AccessTools.FieldRef<bool> _deathScreenEffectActiveRef;
        private static Func<bool> _deathScreenEffectEnabledFn;
        private static Action _deathScreenEffectHideFn;
        private static MethodInfo _deathScreenSetPlayerPrefixMethod;
        private static bool _deathScreenBridgePatchAttempted;
        private static bool _suppressLightsOutNullSetPlayer;

        // Live Cochonnes ER2ImmersiveHUD bridge (zero-alloc static field/delegate access)
        private static bool _hasImmersiveHudBridge;
        private static AccessTools.FieldRef<bool> _ihFullMapIsOpenRef;
        private static AccessTools.FieldRef<UnityEngine.RectTransform> _ihFullMapViewRtRef;
        private static AccessTools.FieldRef<UnityEngine.RectTransform> _ihFullMapContentRtRef;
        private static AccessTools.FieldRef<UnityEngine.Camera> _ihFullMapUiCamRef;
        private static AccessTools.FieldRef<float> _ihFullMapZoomRef;
        private static AccessTools.FieldRef<UnityEngine.CanvasGroup> _ihFullMapViewGroupRef;
        private static Func<UnityEngine.Vector4> _ihGetMapRectFn;

        // Live BloodWorks v2.x bridge (ER2_ImpactFXBW + ER2_GoreBW occlusion & queue sorting)
        private static PluginInfo _impactFxPluginInfo;
        private static PluginInfo _gorePluginInfo;
        private static bool _bloodWorksV2Attempted;
        private static int _bloodWorksV2HooksArmed;
        private static FieldInfo _bwSprayMatField;
        private static FieldInfo _bwSpraySurfaceMatField;
        private static FieldInfo _bwSprayDropMatField;
        private static FieldInfo _bwCrawlTrailMatField;
        private static FieldInfo _bwDriverFluidsField;
        private static FieldInfo _bwDriverDecalsField;
        private static FieldInfo _bwPluginEntrySprayField;
        private static FieldInfo _bwPluginHeavySprayField;
        private static FieldInfo _bwPluginExitSprayField;
        private static FieldInfo _bwPluginHeavyExitSprayField;
        private static FieldInfo _bwPluginPoolPrefabField;
        private static FieldInfo _bwPluginVolGushPrefabsField;
        [PersistentAcrossScenes("BloodWorks v2 normalized material pointers retained across scenes")]
        private static readonly HashSet<IntPtr> _bwNormalizedMatPtrs = new HashSet<IntPtr>(32);
        [PersistentAcrossScenes("BloodWorks v2 normalized prefab pointers retained across scenes")]
        private static readonly HashSet<IntPtr> _bwNormalizedPrefabPtrs = new HashSet<IntPtr>(32);
        private static bool _bwLoggedSprayMatNorm;
        private static bool _bwLoggedPoolPrefabNorm;
        private static bool _bwLoggedGorePrefabNorm;

        public static bool HasHeavyOverhaul { get; private set; }
        public static bool HasUnknownThirdPartyMod { get; private set; }
        public static bool HasModernUiOverhaul { get; private set; }
        public static bool LegacyBepInExBlockedNativeDetours { get; private set; }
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
        private static string _detectedModListCsv = string.Empty;
        public static string GetDetectedModListCsv() => _detectedModListCsv;
        private static string _unauditedModListCsv = string.Empty;
        public static string GetUnauditedModListCsv() => _unauditedModListCsv;

        public static void Initialize(ManualLogSource log, bool isLegacyBepInEx6 = false)
        {
            _detectedMods.Clear();
            _sharedHotkeyOwners.Clear();
            Array.Clear(_bitOwners, 0, _bitOwners.Length);
            _entryToFlag.Clear();
            _detectedYieldMask = CompatYieldFlags.None;
            _sessionOverrideMask = CompatYieldFlags.None;
            _activeYieldMask = CompatYieldFlags.None;
            _nativeDetoursYieldedAtStartup = false;
            HasHeavyOverhaul = false;
            HasUnknownThirdPartyMod = false;
            HasModernUiOverhaul = false;
            _acmDetected = false;
            LegacyBepInExBlockedNativeDetours = isLegacyBepInEx6;
            DetectedOtherModCount = 0;
            DetectedYieldedHookCount = 0;
            ActiveYieldedHookCount = 0;
            NativeDetoursInstalled = 0;
            SmartDetourFallbacks = 0;
            SkippedYieldedHotHooks = 0;
            BannerText = string.Empty;
            _detectedModListCsv = string.Empty;
            _unauditedModListCsv = string.Empty;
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
                            CompatYieldFlags effectiveRuleFlags = rule.YieldFlags;
                            if (NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier((int)rule.Tier))
                                effectiveRuleFlags |= CompatYieldFlags.NativeDetours;

                            KeyCode[] effectiveSharedHotkeys = rule.SharedHotkeys;
                            string effectiveHotkeyNote = rule.HotkeyNote;
                            if (string.Equals(rule.Guid, DeathScreenEffectGuid, StringComparison.OrdinalIgnoreCase) &&
                                TryReadExternalConfigKeyCode("er2.deathscreen.effect.cfg", "Hotkeys", "Toggle", out KeyCode dsToggle))
                            {
                                if (dsToggle == KeyCode.None)
                                {
                                    effectiveSharedHotkeys = null;
                                    effectiveHotkeyNote = null;
                                }
                                else
                                {
                                    effectiveSharedHotkeys = new[] { dsToggle };
                                    effectiveHotkeyNote = dsToggle == KeyCode.F8 ? "F8 (Master Toggle)" : $"{dsToggle} (Toggle)";
                                }
                            }
                            if (string.Equals(rule.Guid, ReduxModConfiguratorGuid, StringComparison.OrdinalIgnoreCase) &&
                                TryReadExternalConfigKeyCode("er2.reduxconfigurator.cfg", "Window", "Hotkey", out KeyCode rcHotkey))
                            {
                                // Redux.ModConfigurator.Plugin.Load resets KeyCode.None back to F11 (292).
                                KeyCode resolvedRcKey = rcHotkey == KeyCode.None ? (KeyCode)292 : rcHotkey;
                                effectiveSharedHotkeys = new[] { resolvedRcKey };
                                effectiveHotkeyNote = (resolvedRcKey == KeyCode.F5 || resolvedRcKey == KeyCode.F6 ||
                                                       resolvedRcKey == KeyCode.F7 || resolvedRcKey == KeyCode.F8 ||
                                                       resolvedRcKey == KeyCode.F9 || resolvedRcKey == KeyCode.F10 ||
                                                       resolvedRcKey == KeyCode.M)
                                    ? $"{resolvedRcKey} (Configurator)"
                                    : null;
                            }
                            if (string.Equals(rule.Guid, BloodWorksManagerGuid, StringComparison.OrdinalIgnoreCase) &&
                                TryReadExternalConfigKeyCode("ER2_BloodWorks.cfg", "Panel", "Panel Key", out KeyCode bwPanelKey) &&
                                (bwPanelKey == KeyCode.F5 || bwPanelKey == KeyCode.F6 ||
                                 bwPanelKey == KeyCode.F7 || bwPanelKey == KeyCode.F8 ||
                                 bwPanelKey == KeyCode.F9 || bwPanelKey == KeyCode.F10 ||
                                 bwPanelKey == KeyCode.M))
                            {
                                effectiveSharedHotkeys = new[] { bwPanelKey };
                                effectiveHotkeyNote = $"{bwPanelKey} (BloodWorks)";
                            }
                            if (string.Equals(rule.Guid, BlastFxGuid, StringComparison.OrdinalIgnoreCase) &&
                                TryReadExternalConfigKeyCode("er2.blastfx.cfg", "General", "Test Key", out KeyCode blastFxKey))
                            {
                                if (blastFxKey == KeyCode.None ||
                                    (blastFxKey != KeyCode.F5 && blastFxKey != KeyCode.F6 &&
                                     blastFxKey != KeyCode.F7 && blastFxKey != KeyCode.F8 &&
                                     blastFxKey != KeyCode.F9 && blastFxKey != KeyCode.F10 &&
                                     blastFxKey != KeyCode.M))
                                {
                                    effectiveSharedHotkeys = null;
                                    effectiveHotkeyNote = null;
                                }
                                else
                                {
                                    effectiveSharedHotkeys = new[] { blastFxKey };
                                    effectiveHotkeyNote = $"{blastFxKey} (BlastFX Test)";
                                }
                            }
                            if (string.Equals(rule.Guid, UnitDynamicsGuid, StringComparison.OrdinalIgnoreCase))
                            {
                                bool animEnabled = !TryReadExternalConfigBool("er2.unitdynamics.cfg", "Animation", "Enabled", out bool parsedAnimEn) || parsedAnimEn;
                                bool coverAimEnabled = !TryReadExternalConfigBool("er2.unitdynamics.cfg", "Animation", "CoverAim", out bool parsedCoverAim) || parsedCoverAim;
                                if (!animEnabled || !coverAimEnabled)
                                    effectiveRuleFlags &= ~CompatYieldFlags.AutoPeekOverCover;
                            }

                            _detectedMods.Add(new DetectedModInfo(guid, rule.ShortName, ver, rule.Tier, effectiveRuleFlags, effectiveHotkeyNote, effectiveSharedHotkeys));
                            RecordSharedHotkeys(effectiveSharedHotkeys, rule.ShortName);
                            if (rule.Tier == CompatModTier.HeavyOverhaul)
                                HasHeavyOverhaul = true;
                            RecordBitOwners(effectiveRuleFlags, rule.ShortName);
                            _detectedYieldMask |= effectiveRuleFlags;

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
                                else if (string.Equals(rule.Guid, AcmGuid, StringComparison.OrdinalIgnoreCase))
                                    _acmDetected = true;
                                else if (string.Equals(rule.Guid, ModernUiOverhaulGuid, StringComparison.OrdinalIgnoreCase))
                                    HasModernUiOverhaul = true;
                            }
                        }
                        else if (NativeDetourPolicy.IsUserTrustedCompanionGuid(
                                     VisionConfig.CompatTrustedCompanionGuids != null ? VisionConfig.CompatTrustedCompanionGuids.Value : null,
                                     guid))
                        {
                            string pluginName = !string.IsNullOrWhiteSpace(rawPluginName) ? rawPluginName : guid;
                            string shortTrusted = TrimUnknownName(pluginName);
                            _detectedMods.Add(new DetectedModInfo(guid, shortTrusted, ver, CompatModTier.CleanCompanion, CompatYieldFlags.None, null));
                        }
                        else
                        {
                            HasUnknownThirdPartyMod = true;
                            string pluginName = !string.IsNullOrWhiteSpace(rawPluginName) ? rawPluginName : guid;
                            string shortUnknown = TrimUnknownName(pluginName);
                            CompatYieldFlags unknownFlags = NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier((int)CompatModTier.UnknownThirdParty)
                                ? CompatYieldFlags.NativeDetours
                                : CompatYieldFlags.None;
                            _detectedMods.Add(new DetectedModInfo(guid, shortUnknown, ver, CompatModTier.UnknownThirdParty, unknownFlags, null));
                            if (unknownFlags != CompatYieldFlags.None)
                            {
                                RecordBitOwners(unknownFlags, shortUnknown);
                                _detectedYieldMask |= unknownFlags;
                            }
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
            if (_detectedMods.Count == 0)
            {
                _detectedModListCsv = string.Empty;
            }
            else
            {
                var sb = new System.Text.StringBuilder(_detectedMods.Count * 24);
                var unauditedSb = new System.Text.StringBuilder(128);
                for (int i = 0; i < _detectedMods.Count; i++)
                {
                    DetectedModInfo m = _detectedMods[i];
                    if (i > 0) sb.Append(", ");
                    sb.Append(m.ShortName).Append(" v").Append(m.Version);
                    if (m.Tier == CompatModTier.UnknownThirdParty)
                    {
                        if (unauditedSb.Length > 0) unauditedSb.Append(", ");
                        unauditedSb.Append(m.ShortName).Append(" v").Append(m.Version).Append(" [").Append(m.Guid).Append(']');
                    }
                }
                _detectedModListCsv = sb.ToString();
                _unauditedModListCsv = unauditedSb.ToString();
            }
            _initialized = true;

            if (aiRescuePlugin != null)
                TryBindAiRescueBridge(aiRescuePlugin, log);
            if (deathScreenPlugin != null)
                TryBindDeathScreenEffectBridge(deathScreenPlugin, log);
            if (immersiveHudPlugin != null)
                TryBindImmersiveHudBridge(immersiveHudPlugin, log);

            LoadPersistedYieldOverrides();
            RefreshActiveMask();
            _nativeDetoursYieldedAtStartup = IsYielded(CompatYieldFlags.NativeDetours);

            if (DetectedOtherModCount > 0 && log != null)
                LogStartupSummary(log);
        }

        private static void RegisterEntryMappings()
        {
            FeatureRegistry.RegisterModCompatEntries(MapEntry);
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

            if (LegacyBepInExBlockedNativeDetours)
                _activeYieldMask |= CompatYieldFlags.NativeDetours;

            ActiveYieldedHookCount = CountBits(_activeYieldMask);
            AiCore.RefreshHotFlags();
            RebuildBannerText();
        }

        public static string GetNativeDetourYieldReason()
        {
            if (LegacyBepInExBlockedNativeDetours)
                return "Legacy BepInEx";
            if (!IsYielded(CompatYieldFlags.NativeDetours))
                return null;
            int bit = BitIndexOf(CompatYieldFlags.NativeDetours);
            if (bit >= 0 && bit < _bitOwners.Length && !string.IsNullOrEmpty(_bitOwners[bit]))
                return NativeDetourPolicy.FormatCompactOwnerList(_bitOwners[bit], 2);
            return "Auto-Compat";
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
                int totalDetours = NativeDetoursInstalled + SmartDetourFallbacks + SkippedYieldedHotHooks;
                if (totalDetours < 23)
                    totalDetours = 23;
                string detourNote = NativeDetoursInstalled > 0
                    ? $" ({NativeDetoursInstalled}/{totalDetours} NativeDetours)"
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
            {
                string ctrlHint = BuildDebugCtrlShiftSummary();
                string extra = string.IsNullOrEmpty(ctrlHint) ? "" : $" | Auto-protected: {ctrlHint}";
                log.LogInfo($"[ModCompat] Shared hotkey heads-up (live rebindable in F6 / Welcome card): {hotkeyList}{extra}");
            }
        }

        private static bool TryReadExternalConfigKeyCode(string cfgFileName, string sectionName, string keyName, out KeyCode parsedKey)
        {
            parsedKey = KeyCode.None;
            try
            {
                string cfgRoot = Paths.ConfigPath;
                if (string.IsNullOrEmpty(cfgRoot))
                    return false;
                string cfgPath = Path.Combine(cfgRoot, cfgFileName);
                if (!File.Exists(cfgPath))
                    return false;

                bool inSection = string.IsNullOrEmpty(sectionName);
                string[] lines = File.ReadAllLines(cfgPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == ';')
                        continue;

                    if (trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                    {
                        string sec = trimmed.Substring(1, trimmed.Length - 2).Trim();
                        inSection = string.Equals(sec, sectionName, StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (!inSection)
                        continue;

                    int eq = trimmed.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string k = trimmed.Substring(0, eq).Trim();
                    if (!string.Equals(k, keyName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string v = trimmed.Substring(eq + 1).Trim();
                    return Enum.TryParse(v, ignoreCase: true, out parsedKey);
                }
            }
            catch { }
            return false;
        }

        private static bool TryReadExternalConfigBool(string cfgFileName, string sectionName, string keyName, out bool parsedBool)
        {
            parsedBool = false;
            try
            {
                string cfgRoot = Paths.ConfigPath;
                if (string.IsNullOrEmpty(cfgRoot))
                    return false;
                string cfgPath = Path.Combine(cfgRoot, cfgFileName);
                if (!File.Exists(cfgPath))
                    return false;

                bool inSection = string.IsNullOrEmpty(sectionName);
                string[] lines = File.ReadAllLines(cfgPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == ';')
                        continue;

                    if (trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                    {
                        string sec = trimmed.Substring(1, trimmed.Length - 2).Trim();
                        inSection = string.Equals(sec, sectionName, StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (!inSection)
                        continue;

                    int eq = trimmed.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string k = trimmed.Substring(0, eq).Trim();
                    if (!string.Equals(k, keyName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string v = trimmed.Substring(eq + 1).Trim();
                    return bool.TryParse(v, out parsedBool);
                }
            }
            catch { }
            return false;
        }

        private static void RecordSharedHotkeys(KeyCode[] keys, string ownerShort)
        {
            if (keys == null || string.IsNullOrEmpty(ownerShort))
                return;

            for (int i = 0; i < keys.Length; i++)
            {
                KeyCode key = keys[i];
                if (key == KeyCode.None)
                    continue;

                if (_sharedHotkeyOwners.TryGetValue(key, out string existing))
                {
                    if (existing.IndexOf(ownerShort, StringComparison.OrdinalIgnoreCase) < 0)
                        _sharedHotkeyOwners[key] = existing + " + " + ownerShort;
                }
                else
                {
                    _sharedHotkeyOwners[key] = ownerShort;
                }
            }
        }

        private static string BuildDebugCtrlShiftSummary()
        {
            KeyCode[] dbg = { KeyCode.F8, KeyCode.F9, KeyCode.F10 };
            var sb = new StringBuilder(64);
            for (int i = 0; i < dbg.Length; i++)
            {
                if (RequiresCtrlModifierForDebugKey(dbg[i], out string owners))
                {
                    if (sb.Length > 0) sb.Append(", ");
                    sb.Append($"{dbg[i]}->Ctrl+{dbg[i]} ({owners})");
                }
            }
            return sb.ToString();
        }

        public static bool TryGetHotkeyConflictOwners(KeyCode key, out string owners)
        {
            owners = null;
            if (!_initialized || !IsAutoCompatEnabled || key == KeyCode.None)
                return false;
            return _sharedHotkeyOwners.TryGetValue(key, out owners);
        }

        public static bool RequiresCtrlModifierForDebugKey(KeyCode key, out string owners)
        {
            owners = null;
            if (key != KeyCode.F8 && key != KeyCode.F9 && key != KeyCode.F10)
                return false;
            return TryGetHotkeyConflictOwners(key, out owners);
        }

        public static string BuildActiveHotkeyConflictsBanner(KeyCode cfgKey, KeyCode mapKey, KeyCode dogTagKey, bool debugEnabled)
        {
            if (!_initialized || !IsAutoCompatEnabled || _sharedHotkeyOwners.Count == 0)
                return string.Empty;

            var sb = new StringBuilder(128);
            AppendKeyConflict(sb, cfgKey, isDebug: false);
            AppendKeyConflict(sb, mapKey, isDebug: false);
            AppendKeyConflict(sb, dogTagKey, isDebug: false);
            if (debugEnabled)
            {
                AppendKeyConflict(sb, KeyCode.F8, isDebug: true);
                AppendKeyConflict(sb, KeyCode.F9, isDebug: true);
                AppendKeyConflict(sb, KeyCode.F10, isDebug: true);
            }
            return sb.ToString();
        }

        private static void AppendKeyConflict(StringBuilder sb, KeyCode key, bool isDebug)
        {
            if (!TryGetHotkeyConflictOwners(key, out string owners))
                return;
            if (sb.Length > 0)
                sb.Append(", ");
            if (isDebug)
                sb.Append($"{owners} ({key} -> Ctrl+{key})");
            else
                sb.Append($"{owners} ({key})");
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
            _aiRescueTreatingCount = null;
            _aiRescueTreatingContains = null;
            _aiRescueDefendingCount = null;
            _aiRescueDefendingContains = null;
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
            _deathScreenEffectEnabledFn = null;
            _deathScreenEffectHideFn = null;
            _deathScreenSetPlayerPrefixMethod = null;
            _deathScreenBridgePatchAttempted = false;
            _suppressLightsOutNullSetPlayer = false;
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
                {
                    try
                    {
                        PropertyInfo enabledProp = effectType.GetProperty("Enabled", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        MethodInfo enabledGetter = enabledProp?.GetGetMethod(true);
                        if (enabledGetter != null)
                            _deathScreenEffectEnabledFn = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), enabledGetter);
                    }
                    catch { _deathScreenEffectEnabledFn = null; }

                    try
                    {
                        MethodInfo hideMethod = effectType.GetMethod("Hide", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
                        if (hideMethod != null)
                            _deathScreenEffectHideFn = (Action)Delegate.CreateDelegate(typeof(Action), hideMethod);
                    }
                    catch { _deathScreenEffectHideFn = null; }

                    try
                    {
                        Type setPlayerPatchType = dsAsm.GetType("ER2DeathScreenEffect.PlayerControllerSetPlayerPatch", false)
                            ?? effectType.GetNestedType("PlayerControllerSetPlayerPatch", BindingFlags.Public | BindingFlags.NonPublic);
                        if (setPlayerPatchType == null)
                        {
                            foreach (Type t in dsAsm.GetTypes())
                            {
                                if (t != null && string.Equals(t.Name, "PlayerControllerSetPlayerPatch", StringComparison.Ordinal))
                                {
                                    setPlayerPatchType = t;
                                    break;
                                }
                            }
                        }
                        _deathScreenSetPlayerPrefixMethod = setPlayerPatchType?.GetMethod("Prefix", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    }
                    catch { _deathScreenSetPlayerPrefixMethod = null; }

                    log?.LogInfo("[ModCompat] Lights-Out Death Effect live bridge: ACTIVE (DeathPanel attribution preserved over blackout)");
                }
            }
            catch (Exception ex)
            {
                ResetDeathScreenEffectBridge();
                log?.LogWarning($"[ModCompat] Lights-Out Death Effect live bridge skipped: {ex.Message}");
            }
        }

        internal static void SetSuppressLightsOutNullSetPlayer(bool suppress)
            => _suppressLightsOutNullSetPlayer = suppress;

        private static bool DeathScreenSetPlayerGuardPrefix()
            => !(_suppressLightsOutNullSetPlayer && IsAutoCompatEnabled);

        internal static void EnsureDeathScreenEffectBridgeArmed(Harmony harmony, ManualLogSource log)
        {
            if (_deathScreenBridgePatchAttempted || harmony == null || !_hasDeathScreenEffectBridge || _deathScreenSetPlayerPrefixMethod == null)
                return;

            _deathScreenBridgePatchAttempted = true;
            try
            {
                harmony.Patch(
                    _deathScreenSetPlayerPrefixMethod,
                    prefix: new HarmonyMethod(typeof(ModCompat), nameof(DeathScreenSetPlayerGuardPrefix)));
                log?.LogInfo("[ModCompat] Lights-Out Death Effect SetPlayer(null) guard: ARMED (premature <1s blackout vanish prevented)");
            }
            catch (Exception ex)
            {
                log?.LogWarning($"[ModCompat] Lights-Out Death Effect SetPlayer(null) guard skipped: {ex.Message}");
            }
        }

        internal static void ReleaseDeathScreenEffectIfActive()
        {
            if (!_hasDeathScreenEffectBridge || !IsAutoCompatEnabled || _deathScreenEffectHideFn == null || !IsDeathScreenEffectActive())
                return;

            try
            {
                _deathScreenEffectHideFn();
            }
            catch { }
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
            _bwSpraySurfaceMatField = null;
            _bwSprayDropMatField = null;
            _bwCrawlTrailMatField = null;
            _bwDriverFluidsField = null;
            _bwDriverDecalsField = null;
            _bwPluginEntrySprayField = null;
            _bwPluginHeavySprayField = null;
            _bwPluginExitSprayField = null;
            _bwPluginHeavyExitSprayField = null;
            _bwPluginPoolPrefabField = null;
            _bwPluginVolGushPrefabsField = null;
            _bwNormalizedMatPtrs.Clear();
            _bwNormalizedPrefabPtrs.Clear();
            _bwLoggedSprayMatNorm = false;
            _bwLoggedPoolPrefabNorm = false;
            _bwLoggedGorePrefabNorm = false;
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
                    Type impactPlugin = impactAsm.GetType("ER2_ImpactFX.Plugin", false);
                    if (impactPlugin != null)
                    {
                        _bwPluginEntrySprayField = impactPlugin.GetField("EntrySprayPrefab", anyStatic);
                        _bwPluginHeavySprayField = impactPlugin.GetField("HeavySprayPrefab", anyStatic);
                        _bwPluginExitSprayField = impactPlugin.GetField("ExitSprayPrefab", anyStatic);
                        _bwPluginHeavyExitSprayField = impactPlugin.GetField("HeavyExitSprayPrefab", anyStatic);
                        _bwPluginPoolPrefabField = impactPlugin.GetField("PoolPrefab", anyStatic);
                        _bwPluginVolGushPrefabsField = impactPlugin.GetField("VolumetricGushPrefabs", anyStatic);
                    }
                }
                catch { }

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
                    _bwSpraySurfaceMatField = sprayPatches?.GetField("_surfaceMaterial", anyStatic);
                    _bwSprayDropMatField = sprayPatches?.GetField("_dropMaterial", anyStatic);
                    MethodInfo mOnHit = sprayPatches?.GetMethod("OnSoldierHit", anyStatic);
                    if (mOnHit != null)
                    {
                        harmony.Patch(mOnHit, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwSprayOnSoldierHitPrefix)));
                        armed++;
                    }
                    MethodInfo mApplyTuning = sprayPatches?.GetMethod("ApplyMaterialTuning", anyStatic, null, Type.EmptyTypes, null);
                    if (mApplyTuning != null)
                    {
                        harmony.Patch(mApplyTuning, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwApplyMaterialTuningPostfix)));
                        armed++;
                    }
                    MethodInfo mSetTemplate = sprayPatches?.GetMethod("SetTemplate", anyStatic);
                    if (mSetTemplate != null)
                    {
                        harmony.Patch(mSetTemplate, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwApplyMaterialTuningPostfix)));
                        armed++;
                    }
                    MethodInfo mSetSurfaceTemplate = sprayPatches?.GetMethod("SetSurfaceTemplate", anyStatic);
                    if (mSetSurfaceTemplate != null)
                    {
                        harmony.Patch(mSetSurfaceTemplate, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwApplyMaterialTuningPostfix)));
                        armed++;
                    }
                    MethodInfo mSetDropTemplate = sprayPatches?.GetMethod("SetDropTemplate", anyStatic);
                    if (mSetDropTemplate != null)
                    {
                        harmony.Patch(mSetDropTemplate, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwApplyMaterialTuningPostfix)));
                        armed++;
                    }
                    if (_bwSprayMatField != null || _bwSpraySurfaceMatField != null || _bwSprayDropMatField != null)
                        BwApplyMaterialTuningPostfix();
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks SprayPatches patch skipped: {ex.Message}"); }

                try
                {
                    Type crawlTrail = impactAsm.GetType("ER2_ImpactFX.CrawlTrail", false);
                    _bwCrawlTrailMatField = crawlTrail?.GetField("_material", anyStatic);
                    MethodInfo mCrawlSetTemplate = crawlTrail?.GetMethod("SetTemplate", anyStatic);
                    if (mCrawlSetTemplate != null)
                    {
                        harmony.Patch(mCrawlSetTemplate, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwApplyMaterialTuningPostfix)));
                        armed++;
                    }
                    if (_bwCrawlTrailMatField != null)
                        BwNormalizeStaticMaterialField(_bwCrawlTrailMatField, "CrawlTrail");
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks CrawlTrail patch skipped: {ex.Message}"); }

                try
                {
                    Type settlePool = impactAsm.GetType("ER2_ImpactFX.Soldier_Kill_BodySettlePool", false);
                    MethodInfo mSpawnUnder = settlePool?.GetMethod("SpawnUnder", anyStatic);
                    if (mSpawnUnder != null)
                    {
                        harmony.Patch(mSpawnUnder, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwBodySettlePoolPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks BodySettlePool patch skipped: {ex.Message}"); }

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

                try
                {
                    Type clipBundle = goreAsm.GetType("ER2_Gore.WoundClipBundle", false);
                    MethodInfo mLoadPrefab = clipBundle?.GetMethod("LoadPrefabTemplate", anyStatic);
                    if (mLoadPrefab != null)
                    {
                        harmony.Patch(mLoadPrefab, postfix: new HarmonyMethod(typeof(ModCompat), nameof(BwGoreLoadPrefabPostfix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks Gore WoundClipBundle patch skipped: {ex.Message}"); }

                try
                {
                    Type decapState = goreAsm.GetType("ER2_Gore.DecapitationState", false);
                    MethodInfo mNeckBlood = decapState?.GetMethod("OnNeckBloodLoaded", anyStatic);
                    if (mNeckBlood != null)
                    {
                        harmony.Patch(mNeckBlood, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwGoreNeckBloodPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks Gore NeckBlood patch skipped: {ex.Message}"); }

                try
                {
                    Type headBurst = goreAsm.GetType("ER2_Gore.HeadBurstState", false);
                    MethodInfo mTrySpawnHead = headBurst?.GetMethod("TrySpawn", anyStatic);
                    if (mTrySpawnHead != null)
                    {
                        harmony.Patch(mTrySpawnHead, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwGoreHeadBurstPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks Gore HeadBurst patch skipped: {ex.Message}"); }

                try
                {
                    Type limbBurst = goreAsm.GetType("ER2_Gore.LimbBurstState", false);
                    MethodInfo mSpawnLimbBurst = limbBurst?.GetMethod("Spawn", anyStatic);
                    if (mSpawnLimbBurst != null)
                    {
                        harmony.Patch(mSpawnLimbBurst, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwGoreLimbBurstPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks Gore LimbBurst patch skipped: {ex.Message}"); }

                try
                {
                    Type limbTrail = goreAsm.GetType("ER2_Gore.LimbTrailState", false);
                    MethodInfo mSpawnLimbTrail = limbTrail?.GetMethod("Spawn", anyStatic);
                    if (mSpawnLimbTrail != null)
                    {
                        harmony.Patch(mSpawnLimbTrail, prefix: new HarmonyMethod(typeof(ModCompat), nameof(BwGoreLimbTrailPrefix)));
                        armed++;
                    }
                }
                catch (Exception ex) { log?.LogWarning($"[ModCompat] BloodWorks Gore LimbTrail patch skipped: {ex.Message}"); }
            }

            _bloodWorksV2HooksArmed = armed;
            if (armed > 0)
                log?.LogInfo($"[ModCompat] BloodWorks v2.x detected: armed {armed} blood smoke/water occlusion bridge hook(s).");
        }

        private static bool BwNormalizePrefabIfNew(UnityEngine.GameObject go, int defaultTargetQueue, bool boostSortingFudge)
        {
            if (go == null || go.Pointer == IntPtr.Zero || !_bwNormalizedPrefabPtrs.Add(go.Pointer))
                return false;

            return VeteranAndTacticsPatches.NormalizeBloodPrefabRenderers(go, defaultTargetQueue, boostSortingFudge) > 0;
        }

        private static void EnsureBwImpactPrefabsNormalized()
        {
            if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                return;

            try
            {
                if (_bwPluginPoolPrefabField != null)
                {
                    var poolGo = _bwPluginPoolPrefabField.GetValue(null) as UnityEngine.GameObject;
                    if (BwNormalizePrefabIfNew(poolGo, 2910, boostSortingFudge: true) && !_bwLoggedPoolPrefabNorm)
                    {
                        _bwLoggedPoolPrefabNorm = true;
                        AiCore.LogDebug("BloodVfx", "Normalized BloodWorks PoolPrefab -> queue 2910, order -20, fudge 50", 10.0f);
                    }
                }

                if (_bwPluginEntrySprayField != null)
                    BwNormalizePrefabIfNew(_bwPluginEntrySprayField.GetValue(null) as UnityEngine.GameObject, 2950, boostSortingFudge: true);
                if (_bwPluginHeavySprayField != null)
                    BwNormalizePrefabIfNew(_bwPluginHeavySprayField.GetValue(null) as UnityEngine.GameObject, 2950, boostSortingFudge: true);
                if (_bwPluginExitSprayField != null)
                    BwNormalizePrefabIfNew(_bwPluginExitSprayField.GetValue(null) as UnityEngine.GameObject, 2950, boostSortingFudge: true);
                if (_bwPluginHeavyExitSprayField != null)
                    BwNormalizePrefabIfNew(_bwPluginHeavyExitSprayField.GetValue(null) as UnityEngine.GameObject, 2950, boostSortingFudge: true);

                if (_bwPluginVolGushPrefabsField != null &&
                    _bwPluginVolGushPrefabsField.GetValue(null) is UnityEngine.GameObject[] gushes)
                {
                    for (int i = 0; i < gushes.Length; i++)
                        BwNormalizePrefabIfNew(gushes[i], 2910, boostSortingFudge: false);
                }

                if (_bwSprayMatField != null)
                    BwApplyMaterialTuningPostfix();
            }
            catch { }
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
            try
            {
                EnsureBwImpactPrefabsNormalized();
                return !IsBloodPointOccluded(__0);
            }
            catch { return true; }
        }

        private static bool BwVolumetricTrySpawnPrefix(UnityEngine.Vector3 __0, ref bool __result)
        {
            try
            {
                EnsureBwImpactPrefabsNormalized();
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
                EnsureBwImpactPrefabsNormalized();
                if (__0 != null && __0.Pointer != IntPtr.Zero && IsBloodPointOccluded(__0.transform.position))
                    return false;
            }
            catch { }
            return true;
        }

        private static bool BwSprayOnSoldierHitPrefix(UnityEngine.Vector3 __0)
        {
            try
            {
                EnsureBwImpactPrefabsNormalized();
                return !IsBloodPointOccluded(__0);
            }
            catch { return true; }
        }

        private static void BwBodySettlePoolPrefix()
        {
            try { EnsureBwImpactPrefabsNormalized(); } catch { }
        }

        private static void BwNormalizeStaticMaterialField(FieldInfo field, string label)
        {
            if (field == null)
                return;

            UnityEngine.Material mat = field.GetValue(null) as UnityEngine.Material;
            if (mat == null || mat.Pointer == IntPtr.Zero)
                return;

            int origQ = mat.renderQueue;
            VeteranAndTacticsPatches.NormalizeSingleBloodMaterial(mat, targetQueue: 2910, trackForRestore: false);
            if (!_bwLoggedSprayMatNorm && origQ > 2910)
            {
                _bwLoggedSprayMatNorm = true;
                AiCore.LogDebug("BloodVfx", $"Normalized BloodWorks {label} '{mat.name}': queue {origQ}->{mat.renderQueue}", 10.0f);
            }
        }

        private static void BwApplyMaterialTuningPostfix()
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                    return;

                BwNormalizeStaticMaterialField(_bwSprayMatField, "SprayPatches");
                BwNormalizeStaticMaterialField(_bwSpraySurfaceMatField, "SpraySurface");
                BwNormalizeStaticMaterialField(_bwSprayDropMatField, "SprayDrop");
                BwNormalizeStaticMaterialField(_bwCrawlTrailMatField, "CrawlTrail");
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

        private static void BwGoreLoadPrefabPostfix(UnityEngine.GameObject __result)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                    return;

                if (BwNormalizePrefabIfNew(__result, 2950, boostSortingFudge: true) && !_bwLoggedGorePrefabNorm)
                {
                    _bwLoggedGorePrefabNorm = true;
                    AiCore.LogDebug("BloodVfx", $"Normalized BloodWorks Gore prefab '{__result.name}' -> queue <=2950", 10.0f);
                }
            }
            catch { }
        }

        private static void BwGoreNeckBloodPrefix(UnityEngine.GameObject __0)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                    return;

                BwNormalizePrefabIfNew(__0, 2910, boostSortingFudge: false);
            }
            catch { }
        }

        private static bool BwGoreHeadBurstPrefix(Soldier __0, UnityEngine.Transform __2, UnityEngine.Transform __3)
        {
            try
            {
                UnityEngine.Transform tr = (__2 != null && __2.Pointer != IntPtr.Zero) ? __2 : (__3 ?? (__0 != null ? __0.transform : null));
                return tr == null || tr.Pointer == IntPtr.Zero || !IsBloodPointOccluded(tr.position);
            }
            catch { return true; }
        }

        private static bool BwGoreLimbBurstPrefix(Soldier __0, UnityEngine.Transform __1)
        {
            try
            {
                UnityEngine.Transform tr = (__1 != null && __1.Pointer != IntPtr.Zero) ? __1 : (__0 != null ? __0.transform : null);
                return tr == null || tr.Pointer == IntPtr.Zero || !IsBloodPointOccluded(tr.position);
            }
            catch { return true; }
        }

        private static bool BwGoreLimbTrailPrefix(UnityEngine.GameObject __0, UnityEngine.Transform __2)
        {
            try
            {
                if (VisionConfig.EnableMod.Value && VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                    BwNormalizePrefabIfNew(__0, 2950, boostSortingFudge: true);
                return __2 == null || __2.Pointer == IntPtr.Zero || !IsBloodPointOccluded(__2.position);
            }
            catch { return true; }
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
                bool boundTreating = TryBindIntDictionaryDelegates(rescuesType, "Treating", out _aiRescueTreatingCount, out _aiRescueTreatingContains);
                bool boundDefending = TryBindIntDictionaryDelegates(rescuesType, "Defending", out _aiRescueDefendingCount, out _aiRescueDefendingContains);

                _hasAiRescueBridge = boundRescuer;
                if (_hasAiRescueBridge)
                {
                    log?.LogInfo($"[ModCompat] AI Rescue System live cooperation bridge: ACTIVE (Rescuer={boundRescuer}, Escort={boundEscort}, Medic={boundMedic}, Treating={boundTreating}, Defending={boundDefending})");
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAcmActive()
        {
            return IsAutoCompatEnabled && _acmDetected;
        }

        /// <summary>
        /// Zero-alloc read of whether Lights-Out Death Effect is installed and currently toggled ON.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasEnabledLightsOutMod()
        {
            if (!_hasDeathScreenEffectBridge || !IsAutoCompatEnabled)
                return false;
            if (_deathScreenEffectEnabledFn == null)
                return true;
            try
            {
                return _deathScreenEffectEnabledFn();
            }
            catch
            {
                return true;
            }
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
                int tc = _aiRescueTreatingCount != null ? _aiRescueTreatingCount() : 0;
                int dc = _aiRescueDefendingCount != null ? _aiRescueDefendingCount() : 0;
                if ((rc | ec | mc | tc | dc) == 0)
                    return false;

                int id = soldier.GetInstanceID();
                return (rc > 0 && _aiRescueByRescuerContains(id)) ||
                       (ec > 0 && _aiRescueByEscortContains(id)) ||
                       (mc > 0 && _aiRescueMedicCallsContains(id)) ||
                       (tc > 0 && _aiRescueTreatingContains(id)) ||
                       (dc > 0 && _aiRescueDefendingContains(id));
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

            if (!_initialized || entry == null)
                return false;
            if (!_entryToFlag.TryGetValue(entry, out CompatYieldFlags flag))
                return false;

            return TryGetFlagYieldStatus(flag, out ownerShort, out isUserOverridden, out isStartupOnly);
        }

        public static bool TryGetFlagYieldStatus(
            CompatYieldFlags flag,
            out string ownerShort,
            out bool isUserOverridden,
            out bool isStartupOnly)
        {
            ownerShort = null;
            isUserOverridden = false;
            isStartupOnly = false;

            if (!_initialized || flag == CompatYieldFlags.None)
                return false;
            if (flag == CompatYieldFlags.NativeDetours && LegacyBepInExBlockedNativeDetours)
            {
                ownerShort = "Legacy BepInEx";
                isStartupOnly = true;
                isUserOverridden = false;
                return true;
            }
            if (!IsAutoCompatEnabled)
                return false;
            if ((_detectedYieldMask & flag) == 0u)
                return false;

            int bit = BitIndexOf(flag);
            ownerShort = (bit >= 0 && bit < _bitOwners.Length && !string.IsNullOrEmpty(_bitOwners[bit]))
                ? _bitOwners[bit]
                : "Other Mod";
            if (flag == CompatYieldFlags.NativeDetours && !string.IsNullOrEmpty(ownerShort))
            {
                string compacted = NativeDetourPolicy.FormatCompactOwnerList(ownerShort, 2);
                if (!string.IsNullOrEmpty(compacted))
                    ownerShort = compacted;
            }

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

            return ToggleFlagSessionOverride(flag, out ownerShort, out nowOverridden);
        }

        public static bool ToggleFlagSessionOverride(
            CompatYieldFlags flag,
            out string ownerShort,
            out bool nowOverridden)
        {
            ownerShort = null;
            nowOverridden = false;

            if (!_initialized || flag == CompatYieldFlags.None || !IsAutoCompatEnabled)
                return false;
            if ((_detectedYieldMask & flag) == 0u)
                return false;

            int bit = BitIndexOf(flag);
            ownerShort = (bit >= 0 && bit < _bitOwners.Length && !string.IsNullOrEmpty(_bitOwners[bit]))
                ? _bitOwners[bit]
                : "Other Mod";
            if (flag == CompatYieldFlags.NativeDetours && !string.IsNullOrEmpty(ownerShort))
            {
                string compacted = NativeDetourPolicy.FormatCompactOwnerList(ownerShort, 2);
                if (!string.IsNullOrEmpty(compacted))
                    ownerShort = compacted;
            }

            if (flag == CompatYieldFlags.NativeDetours && (LegacyBepInExBlockedNativeDetours || _nativeDetoursYieldedAtStartup))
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

            SavePersistedYieldOverrides();
            RefreshActiveMask();
            return true;
        }

        private static void LoadPersistedYieldOverrides()
        {
            _sessionOverrideMask = CompatYieldFlags.None;
            string raw = VisionConfig.CompatYieldOverrides != null ? VisionConfig.CompatYieldOverrides.Value : null;
            if (string.IsNullOrWhiteSpace(raw))
                return;

            CompatYieldFlags parsed = CompatYieldFlags.None;
            string[] tokens = raw.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i].Trim();
                if (string.IsNullOrEmpty(tok))
                    continue;
                if (Enum.TryParse(tok, ignoreCase: true, out CompatYieldFlags flagVal) &&
                    flagVal != CompatYieldFlags.None &&
                    flagVal != CompatYieldFlags.NativeDetours)
                {
                    parsed |= flagVal;
                }
            }

            _sessionOverrideMask = parsed & _detectedYieldMask & ~CompatYieldFlags.NativeDetours;
        }

        private static void SavePersistedYieldOverrides()
        {
            if (VisionConfig.CompatYieldOverrides == null)
                return;

            CompatYieldFlags persistable = _sessionOverrideMask & ~CompatYieldFlags.NativeDetours;
            if (persistable == CompatYieldFlags.None)
            {
                if (!string.IsNullOrEmpty(VisionConfig.CompatYieldOverrides.Value))
                    VisionConfig.CompatYieldOverrides.Value = string.Empty;
                return;
            }

            var sb = new StringBuilder(64);
            for (int bit = 1; bit < BitCount; bit++)
            {
                CompatYieldFlags flagVal = (CompatYieldFlags)(1u << bit);
                if ((persistable & flagVal) == 0u)
                    continue;
                if (sb.Length > 0)
                    sb.Append(',');
                sb.Append(flagVal.ToString());
            }
            VisionConfig.CompatYieldOverrides.Value = sb.ToString();
        }

        public static void ResetSessionOverrides()
        {
            bool hadPersisted = VisionConfig.CompatYieldOverrides != null &&
                                !string.IsNullOrEmpty(VisionConfig.CompatYieldOverrides.Value);
            if (_sessionOverrideMask == CompatYieldFlags.None && !hadPersisted)
                return;
            _sessionOverrideMask = CompatYieldFlags.None;
            SavePersistedYieldOverrides();
            RefreshActiveMask();
        }
    }
}
