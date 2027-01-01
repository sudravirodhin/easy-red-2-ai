using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EasyRed2HumanAI.Logic;
using HarmonyLib;

[assembly: AssemblyTitle("Easy Red 2: Battle Hardened")]
[assembly: AssemblyDescription("Tactical AI, human vision/hearing, combined-arms vehicle tactics, and Co-op QoL mod for Easy Red 2")]
[assembly: AssemblyProduct("Easy Red 2: Battle Hardened")]
[assembly: AssemblyCompany("Sudravirodhin")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion(EasyRed2HumanAI.Plugin.PluginVersion + ".0")]
[assembly: AssemblyFileVersion(EasyRed2HumanAI.Plugin.PluginVersion + ".0")]
[assembly: AssemblyInformationalVersion(EasyRed2HumanAI.Plugin.PluginVersion)]

namespace EasyRed2HumanAI
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency("2ndarium.Rescue.System", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.stixsworldhd.easyred2.ungodlyballistics", BepInDependency.DependencyFlags.SoftDependency)]
    // Intentionally omit SoftDependency("er2realismfixesnoverhaul") so BH loads before Realism Overhaul;
    // BH pre-patches shared TurretAI targets so RO's HotNativeHooks cleanly retains Harmony chaining.
    [BepInDependency("ca.antoi.er2.tacticalai", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("AdvancedCombatMovement", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.stixsworldhd.easyred2.ungodlyai", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("drax.ER2_GunplayOverhaul", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_TankAIOverhaul", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_BloodWorks", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_ImpactFX", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_FleshWounds", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_Gore", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_DeathAnimations", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_ReactiveRagdoll", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_RemoveStains", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_RealisticEffects", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.community.cinematicbleedout", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.community.cinematicbleedout.lightsoutcompat", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_BetterScopes", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.turrettraversespeeds", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.stixsworldhd.easyred2.ungodlygfx", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.stixsworldhd.easyred2.killstreakannouncer", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("easyred2.customaudio", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("liam.easyred2.audio.workbench", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.deathscreen.effect", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.er2.modmanager", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.modmanager", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.highvaluetarget", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.immersivehud", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.dynamicweather", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.immersiveeffects", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.advancedmedic", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.enhancedactions", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.enhancedtps", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.rebuild", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.scoretracker", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.enhancedai", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("cochonnes.er2.vehiclerealism", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.er2.battlehud", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.erv.decaldrop", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("easyred2.artillerycooldown", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.er2.magfix", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_FreeAim", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_Aim_Zoom", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.leave-redeploy", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("easyred2.biggeratexplosions", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.wenyi.er2.customkillsoundframework", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_RealisticSnowfall", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_RealisticRainfall", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_TemporalAA", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("rungrit.er2.fsr3", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_stalingradloudspeakers", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.advancedweaponhandling", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.squadcommand", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.universalgeneration", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_Survivability", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_CheatMenu", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.gore", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.limbtweaks", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.combattweaks", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.deaththroes", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.ragdolldown", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.unitdynamics", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.er2.modernuioverhaul", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("alkern.reinforcement", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("easyred2.aitankignore", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.streaming.overhaul", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.easyred2.hdri", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2_Spawner", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.ssm.asyncoptimizer", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.grenade_avoidance", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.lwb.er2.killfeed", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.hugojansen.er2.killfeed", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.easyred2.downedchance", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.easyred2.postbattlefreeroam", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.morephysics", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.morephysics.unitcollision", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.aifood", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.better_squad_list", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.markeropacityadjust", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.inventorypause", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.throwablewheel", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("eb.easyred2.healthregen", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.dsh.er2.staminaoverhaul", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.weathercontrol", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.er2mods.AdditiveVoices", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.ryan.easyred2.worldhud", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.unitinfooverlay", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.kenbb.er2scoreboard", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.kenbb.er2.hvapammo", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("UniversalRecoilControl", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.404nosleepfound.er2.forwardairsupport", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.wenyi.er2.fovunlock", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.bettermapnavigation", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.voiceChanger", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.juan.er2clothesanywhere", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.historicalir", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.personalmodpack.qol", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.reduxcombatfeed", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.reduxminimap", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.reduxconfigurator", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.animalxavier.er2.formations", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.er2mods.SurrenderAmbush", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.mission.checkpoints", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("qhy.er2.artilleryrange", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("dwm.er2.overlay", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ER2MapRuler", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("qhy.er2.minimap", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("qhy.er2.shellchase", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.bayonet.charge", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.mainquestish.er2commandview", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("er2.blastfx", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BasePlugin
    {
        public const string PluginGuid = "com.antigravity.easyred2.humanai";
        public const string PluginName = "Easy Red 2 - Battle Hardened";
        public const string PluginVersion = "1.3.21";
        public const string DisplayVersion = PluginVersion;

        internal static Plugin Instance;
        internal static new ManualLogSource Log;
        private Harmony _harmony;
        private int _patchesApplied;
        private int _patchesFailed;
        private int _nativeDetoursInstalled;
        private int _nativeDetourFailures;
        private int _smartDetourFallbacks;
        private int _skippedYieldedHotHooks;
        private int _skippedExternalDetourHooks;
        private bool _earlyPatchedRoTurretHooks;
        private bool _postChainloaderDone;
        private bool _legacyBepInEx6;

        internal bool PostChainloaderDone => _postChainloaderDone;
        internal static int PatchesApplied => Instance != null ? Instance._patchesApplied : 0;
        internal static int PatchesFailed => Instance != null ? Instance._patchesFailed : 0;
        internal static int NativeDetoursInstalled => Instance != null ? Instance._nativeDetoursInstalled : 0;
        internal static bool IsLegacyBepInEx6 => Instance != null && Instance._legacyBepInEx6;
        internal static string StartupHealthWarning { get; private set; }

        private void SafePatch(Type patchType)
        {
            if (AiCore.HasExternalRawNativeDetour(patchType, out string extTarget, out string extPrologue))
            {
                _skippedExternalDetourHooks++;
                Log.LogWarning($"[ModCompat] Skipping HarmonyX patch {patchType.Name} on {extTarget} (prologue {extPrologue}): an earlier plugin installed a raw native detour outside Harmony — skipping to prevent double-detour crash.");
                return;
            }

            try
            {
                _harmony.PatchAll(patchType);
                _patchesApplied++;
            }
            catch (Exception ex)
            {
                _patchesFailed++;
                Log.LogError($"Failed to apply patch {patchType.Name}: {ex}");
            }
        }

        private void ApplyEarlySharedHarmonyPatch(Type patchType)
        {
            SafePatch(patchType);
        }

        private static bool HasInstalledRealismOverhaulPlugin()
        {
            try
            {
                string pluginRoot = Paths.PluginPath;
                if (string.IsNullOrEmpty(pluginRoot) || !System.IO.Directory.Exists(pluginRoot))
                    return false;
                foreach (string file in System.IO.Directory.EnumerateFiles(pluginRoot, "*.dll", System.IO.SearchOption.AllDirectories))
                {
                    if (NativeDetourPolicy.IsRealismOverhaulPluginFileName(System.IO.Path.GetFileName(file)))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private bool ShouldUseSmartNativeDetour(bool allowNativeDetours, Type patchType)
        {
            if (!allowNativeDetours)
                return false;

            if (!AiCore.CanInstallSmartNativeDetour(patchType, out string owner))
            {
                _smartDetourFallbacks++;
                Log.LogInfo($"[SmartDetour] {patchType.Name} -> HarmonyX chaining (shared target with '{owner}').");
                return false;
            }

            return true;
        }

        private void RecordSkippedHotHook(string patchName, bool enableFeature)
        {
            _skippedYieldedHotHooks++;
            string reason = !enableFeature
                ? "yielding VehicleRoadAndClearPathing"
                : "EnableNativeDetours=false / shared A* target";
            Log.LogInfo($"[SmartDetour] Skipping managed HarmonyX wrapper on {patchName} ({reason}; protects A* pathfinding throughput).");
        }

        internal static bool IsLegacyBepInEx6Runtime()
        {
            try
            {
                return typeof(BasePlugin).Assembly.GetType("BepInEx.IInputSystem") == null;
            }
            catch
            {
                return false;
            }
        }

        internal static string GetBepInExVersionLabel(bool isLegacy)
        {
            try
            {
                Assembly coreAsm = typeof(Paths).Assembly;
                var infoAttr = coreAsm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                string raw = infoAttr != null && !string.IsNullOrWhiteSpace(infoAttr.InformationalVersion)
                    ? infoAttr.InformationalVersion
                    : coreAsm.GetName().Version?.ToString();
                return NativeDetourPolicy.FormatLoaderVersionLabel(raw, isLegacy);
            }
            catch
            {
                return NativeDetourPolicy.FormatLoaderVersionLabel(null, isLegacy);
            }
        }

        public override void Load()
        {
            Instance = this;
            Log = base.Log;

            VisionConfig.Init(Config);
            VeteranAndTacticsPatches.RegisterCloseCombatSceneResets();
            RegisterAllSceneResets();
            _harmony = new Harmony(PluginGuid);
            _legacyBepInEx6 = IsLegacyBepInEx6Runtime();
            if (_legacyBepInEx6)
            {
                Log.LogWarning("[Compat] Legacy BepInEx 6 runtime detected (missing BepInEx.IInputSystem; <= be.755). Skipping ref-Spottable (Soldier.GetBestVisibleEnemy, SoldierAI.MortarTarget & AIPlane.GetBestAircraftVisibleEnemy) and Il2CppSystem.Nullable<T> (DamageFeedback.OnSoldierHit & KneeMortar.Fire) HarmonyX patches and disabling Win64 NativeDetours (100% HarmonyX mode) to prevent Il2CppInterop trampoline crashes — upgrade to BepInEx 6.0.0-be.791+ recommended.");
            }

            // Bundle 1: Vision, Camo, Threat Sectors & Adaptive AI Brain Tick Scheduler
            SafePatch(typeof(AiCore.Creature_ProcessSequentialUpdates_Patch));
            SafePatch(typeof(AiCore.Soldier_AngleToDirection_Patch));
            SafePatch(typeof(AiCore.Soldier_SignedAngleToDirection_Patch));
            SafePatch(typeof(VisionPatches.Soldier_StartFire_Patch));
            SafePatch(typeof(VisionPatches.BattleManager_Update_Patch));
            SafePatch(typeof(VisionPatches.BattleManager_OnGUI_Patch));
            SafePatch(typeof(VisionPatches.MainMenu_Update_Patch));
            SafePatch(typeof(VisionPatches.ResourcesManager_UsingGUI_Patch));
            SafePatch(typeof(VisionPatches.ResourcesManager_UsingGUIExceptEndBattle_Patch));
            SafePatch(typeof(VisionPatches.BattleLoader_ConnectToNextMatch_Patch));
            SafePatch(typeof(VisionPatches.EndBattleGUI_WaitAnthemEnd_Patch));
            try { VisionPatches.EnsureModUiHostAlive(); } catch (Exception ex) { Log.LogWarning($"MpTransitionBannerBehaviour init skipped: {ex.Message}"); }

            // Bundle 2-5: Infantry Combat, Cover, Macro & Vehicles, Veterancy & Personalities, UI & QoL
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_SequentialUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_TryStopBleeding_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_UseBandages_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_ProcessAiAccuracy_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_OnSuppressed_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_GetSpacingFromSquad_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.LandingCraft_GetOffVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_CalculateMoveOrderDestination_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_MoveDirectlyToward_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_MoveDirectlyTowardNonPhysical_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_MakeSureAiIsNotClippedInsideCollider_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_TeleportAlongPathIfPlayerIsNotLooking_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SquadSoldierLabel_RefreshVisual_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleRepairTask_GetCoverPosition_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleRepairTask_IsReached_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MovableVehicle_CanBeRepaired_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MovableVehicle_RepairPart_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleRepairTask_OnCoverReached_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_CoverPosition_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_SendUnitsToCovers_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_Stop_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_CheckAndOpenDoor_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.AmmoRefillCrate_Start_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_OnSetPlayer_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Throw_Patch));
            if (!_legacyBepInEx6)
                SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_MortarTarget_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.KneeMortar_Use_Patch));
            if (!_legacyBepInEx6)
                SafePatch(typeof(VeteranAndTacticsPatches.KneeMortar_Fire_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Explosion_CreateExplosion_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Bullet_BulletDamage_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.DeathPanel_ShowDeath_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.DeathPanel_IsSkipping_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.DeathPanel_RespawnAfterMoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_ExtractDogTag_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BodyPart_HitPart_Patch));
            if (!_legacyBepInEx6)
                SafePatch(typeof(VisionPatches.Soldier_GetBestVisibleEnemy_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VirtualClothing_GetInventoryInteractions_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SetWerable_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierLodManager_RefreshUniformLod_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.TurretGun_SetGunTriggerPressed_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.TurretGun_StartFire_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.AIPlane_ExitDive_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.AIPlane_NeedRefill_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.AIPlane_RetreatCrew_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_SquadLeaderRoutine_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_Leader_OrderAttackCurrentTask_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_TaskCanStillAttract_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_UnitCanChangeCover_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_SendUnitsToVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncSoldier_SyncSay_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_OrderLeaveVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.InvokeOrder_OrderRepairVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_OrderRepairVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_GetMechanic_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_OpenOrdersMenu_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.InventoryManager_ReceiveNetInventory_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_OrderLeaveAllVehiclesAndCovers_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_IsCoverAvailable_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_IsCoverOccupied_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_OnCoverReached_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.AIVehicle_SwitchSeatAi_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SwitchSeat_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SetPoseVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_RepairVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleWithWheels_DropInfantry_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_SwitchSeat_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleDamagablePart_GetInteractions_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BodyPart_GetInteractions_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Interaction_Call_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_HasSpace_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_GetOnVehicleBestPos_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleWithWheels_GetOnVehicleBestPos_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_GetOnVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleSpawner_SpawnVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleSpawner_IsAvailable_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_OnDisableVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MovableVehicle_OnDisableVehicle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_OnRepaired_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.AIVehicle_RetreatCrew_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.A_f_ClearGrid_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.A_f_InvalidateRadius_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Vehicle_OnVehicleSuppressed_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehiclePlane_OnSquadSpawnInside_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehiclePlane_DropBombs_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehiclePlane_RefillBombBay_Telemetry_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehiclePlane_OnCollisionEnter_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehiclePlane_Explode_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncVehiclePlane_SyncVehiclePosition_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncVehiclePlane_UpdatePosAndRot_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncSoldier_OnPhotonSerializeView_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.TurretGun_SelectBestAmmo_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.TurretWeapon_Reload_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoldierAI_UseBestWearedWeaponCheck_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_MedicRoutine_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MedicHealingDestination_OnCoverReached_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SurrenderSynched_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Surrender_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SetIncapacitated_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_RefreshAnimatorState_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SetAnimatorController_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_OnRetreat_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_UnSurrender_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_MeleeDamageCR_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ResourcesManager_TrySpotSquad_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SpawnManager_SpawnAISquadMoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SpawnManager_SpawnUnitMoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MiniMapGUI_GetNextUnitMarker_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_GetMarkerIcon_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MiniMapGUI_Update_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Marker3DGUI_GetPooled_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Marker3DGUI_DrawOccluded_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Marker3DGUI_LateUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CircularMenu2_ShowCircle_Patch));

            // 64-Character Multiplayer Room Name Limit & Battle-Stat / Scoreboard Sync Fix patches
            SafePatch(typeof(VeteranAndTacticsPatches.ServerListMenu_Awake_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ServerListMenu_Start_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ServerListMenu_OnCreateMatchPressed_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MatchData_SetMultiplayerRoomSettings_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MatchData_UpdateNetworkMatchInfo_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleManager_AddBattleStat_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleManager_CountBattleStat_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleManager_OnWin_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.EndBattleGUI_EndBattle_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Player_SetCustomProperties_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleLoader_OnJoinedRoom_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleLoader_OnPlayerEnteredRoom_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleLoader_OnPlayerPropertiesUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BattleLoader_RequestOwnershipAndSpawnOn_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_OnSquadTaskUpdated_Patch));
            if (!_legacyBepInEx6)
                SafePatch(typeof(VeteranAndTacticsPatches.DamageFeedback_OnSoldierHit_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.DamageFeedback_OnVehicleHit_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Kill_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SetBleeding_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SetOnFire_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_SetFullySpawned_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncSoldier_SyncSquad_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_Join_Patch));
            SafePatch(typeof(VisionPatches.Soldier_TryPlayStepSound_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerGUI_ClearSquadList_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerGUI_ShowSquadList_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerGUI_LayoutSquadEntries_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerGUI_UpdateSquadGUI_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerGUI_GetSquadOrderPosition_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_GetSquadOrderDataForMiniMap_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SquadSoldierLabel_BeginSpawnOnUnit_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncSoldier_SetControlledByPlayer_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_SetPlayer_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_SetPlayer_LightsOutGuard_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MiniMapGUI_ShowPlayerList_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerGUI_RefreshSendAllOrSquadText_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_UseSyrynge_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GameStatistics_OnAlliedRevived_Patch));

            // Bundle 6: Ballistics, Plane Audio De-Throbber & Battlefield Immersion
            SafePatch(typeof(VeteranAndTacticsPatches.VehiclePlane_UpdateMotorSound_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Say_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SyncSay_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SayClip_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BulletInstance_OnHit_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BulletInstance_OnTracerPopped_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BulletInstance_DestroyFX_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BulletInstance_TryRichochet_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleDamagablePart_TryPenetrateArmor_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Damage_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_DamageWithAnimation_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.LoadBalancingClient_OnEvent_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PhotonNetwork_ExecuteRpc_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncSoldier_UpdateSoldierLife_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SyncSoldier_SyncDeath_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ResourcesManager_FactionCanDamageFaction_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.BodyPart_TryDamageWithExplosion_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ItemGrenade_ActivateGrenade_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ItemGrenade_OnCollisionEnter_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ItemGrenade_Kick_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ItemGrenade_ExplodeAfter_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleDamageableTrackPart_TryDamageWithExplosion_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleDamagablePart_TryDamageWithExplosion_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleWithWheels_OnCollisionEnter_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleDamagablePart_OnVehicleCollision_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleDamagablePart_InternalPartToDamageText_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VehicleParachute_MoveDown_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CinematicCameraGUI_EnableCinematicCamera_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CinematicCameraGUI_Close_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_LateUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_ShakeCameraRoutine_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CinematicCameraController_TrackingRigidbody_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CinematicCameraController_MoveAndRotateCamera_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CameraDirector_Awake_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CameraDirector_Update_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CameraDirector_CutOrRetryLater_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CameraDirector_FixedUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CameraDirector_LateUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CameraDirector_RefreshBrowsingSuppression_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MissionStatusGUI_LateUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ObjectiveGUI_LateUpdate_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MissionTaskScripted_GetTaskCompletationColor_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.MissionTaskConquerArea_GetTaskCompletationColor_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ObjectiveGUI_SetPhase_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.ResourcesManager_PlayImpactEffect_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.LimbLeftoverManager_Start_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.CorvoDecal_ApplyMeshData_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_ReloadCR_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_ReloadCRMoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_SingleBulletReload_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_SingleBulletReloadMoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Type11LmgGun_SingleBulletReload_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Type11LmgGun_SingleBulletReloadMoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_ReplaceWithMagazineOrAmmo_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_ChangeBarrell_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.GenericGun_PlayMechanicalSound_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.SoundManager_SpawnAndPlay_ReloadAudio_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_SwitchTo_ReloadCancel_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Melee_ReloadCancel_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_ToggleInventoryKnife_ReloadCancel_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_CycleInventoryKnife_ReloadCancel_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_InstantiateAndThrowAfter_MoveNext_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_CalculateBallisticThrow_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Soldier_Vault_ReloadCancel_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.PlayerController_Update_ReloadAndBipodCancel_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_SetHoldFireOrder_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_TryAssignRadioOrder_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.Squad_GiveRadioRequest_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.RepairStation_Update_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VAI_Movable_UpdateMoveDestination_Patch));
            SafePatch(typeof(VeteranAndTacticsPatches.VAI_MovableArtillery_UpdateMoveDestination_Patch));

            if (HasInstalledRealismOverhaulPlugin())
            {
                Log.LogInfo("[ModCompat] Realism Overhaul plugin detected on disk; pre-patching TurretAI.CanSee & TurretAI.AutoPilot via HarmonyX before RO loads so HotNativeHooks cleanly retains Harmony chaining.");
                ApplyEarlySharedHarmonyPatch(typeof(VisionPatches.TurretAI_CanSee_Patch));
                ApplyEarlySharedHarmonyPatch(typeof(VeteranAndTacticsPatches.TurretAI_AutoPilot_Patch));
                _earlyPatchedRoTurretHooks = true;
            }

            IL2CPPChainloader chainloader = IL2CPPChainloader.Instance;
            if (chainloader != null)
                chainloader.Finished += OnChainloaderFinished;
            else
                FinalizePostChainloaderSetup();
        }

        private void OnChainloaderFinished()
        {
            try
            {
                IL2CPPChainloader chainloader = IL2CPPChainloader.Instance;
                if (chainloader != null)
                    chainloader.Finished -= OnChainloaderFinished;
            }
            catch { }

            FinalizePostChainloaderSetup();
        }

        /// <summary>
        /// Runs after all BepInEx plugins have loaded so ModCompat and Smart NativeDetours see plugins
        /// that load alphabetically after Battle Hardened without double-detour collisions.
        /// </summary>
        internal void FinalizePostChainloaderSetup()
        {
            if (_postChainloaderDone)
                return;
            _postChainloaderDone = true;

            ModCompat.Initialize(Log, _legacyBepInEx6);

            bool cfgNativeDetours = VisionConfig.EnableNativeDetours == null || VisionConfig.EnableNativeDetours.Value;
            bool nativeDetoursYielded = ModCompat.IsYielded(CompatYieldFlags.NativeDetours);
            bool allowNativeDetours =
                NativeDetourPolicy.ShouldAllowNativeDetours(cfgNativeDetours, nativeDetoursYielded, _legacyBepInEx6) &&
                ModCompat.IsEnabled(VisionConfig.EnableNativeDetours, CompatYieldFlags.NativeDetours);
            bool enableAstarPathing =
                ModCompat.IsEnabled(VisionConfig.EnableVehicleRoadAndClearPathing, CompatYieldFlags.VehicleRoadAndClearPathing);

            // Smart NativeDetours (evaluated post-chainloader so later-loading plugins' Harmony patches are visible)
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VisionPatches.Soldier_CamoDistance_Patch), VisionPatches.Soldier_CamoDistance_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VisionPatches.Soldier_CamoDistanceAwareEnemies_Patch), VisionPatches.Soldier_CamoDistanceAwareEnemies_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VisionPatches.Creature_CanSee_Patch), VisionPatches.Creature_CanSee_Patch.InstallNativeDetour);
            if (!_earlyPatchedRoTurretHooks)
                InstallSmartDetourOrPatch(allowNativeDetours, typeof(VisionPatches.TurretAI_CanSee_Patch), VisionPatches.TurretAI_CanSee_Patch.InstallNativeDetour);
            if (!_legacyBepInEx6)
                InstallSmartDetourOrPatch(allowNativeDetours, typeof(VisionPatches.AIPlane_GetBestAircraftVisibleEnemy_Patch), VisionPatches.AIPlane_GetBestAircraftVisibleEnemy_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.Soldier_SetAlertedFor_Patch), VeteranAndTacticsPatches.Soldier_SetAlertedFor_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.SoldierAI_RotateAndFireToward_Patch), VeteranAndTacticsPatches.SoldierAI_RotateAndFireToward_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.SoldierAI_IsMoveTime_Patch), VeteranAndTacticsPatches.SoldierAI_IsMoveTime_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.SoldierAI_UpdateMoveDirection_Patch), VeteranAndTacticsPatches.SoldierAI_UpdateMoveDirection_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.SoldierAI_MovementRoutine_Patch), VeteranAndTacticsPatches.SoldierAI_MovementRoutine_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.CombatCover_IsCoverAvailable_Patch), VeteranAndTacticsPatches.CombatCover_IsCoverAvailable_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.Squad_GetCoveredPositionInArea_Patch), VeteranAndTacticsPatches.Squad_GetCoveredPositionInArea_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.TurretAI_RefreshTargets_Patch), VeteranAndTacticsPatches.TurretAI_RefreshTargets_Patch.InstallNativeDetour);
            if (!_earlyPatchedRoTurretHooks)
                InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.TurretAI_AutoPilot_Patch), VeteranAndTacticsPatches.TurretAI_AutoPilot_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.AIPlane_Update_Patch), VeteranAndTacticsPatches.AIPlane_Update_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.AIVehicle_MovableVehicleRoutine_Patch), VeteranAndTacticsPatches.AIVehicle_MovableVehicleRoutine_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.AIVehicle_MoveTowardCurrentNodeWheeledVehicle_Patch), VeteranAndTacticsPatches.AIVehicle_MoveTowardCurrentNodeWheeledVehicle_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.AIVehicle_MoveTowardCurrentNodeTank_Patch), VeteranAndTacticsPatches.AIVehicle_MoveTowardCurrentNodeTank_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.VehicleTank_FixedUpdate_Patch), VeteranAndTacticsPatches.VehicleTank_FixedUpdate_Patch.InstallNativeDetour);
            InstallAstarHotDetour(enableAstarPathing, allowNativeDetours, typeof(VeteranAndTacticsPatches.A_f_EnqueueOrUpdateOpenNode_Patch), VeteranAndTacticsPatches.A_f_EnqueueOrUpdateOpenNode_Patch.InstallNativeDetour);
            InstallAstarHotDetour(enableAstarPathing, allowNativeDetours, typeof(VeteranAndTacticsPatches.A_f_CanSkipStringPullNode_Patch), VeteranAndTacticsPatches.A_f_CanSkipStringPullNode_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.VehicleWithWheels_OnTriggerEnter_Patch), VeteranAndTacticsPatches.VehicleWithWheels_OnTriggerEnter_Patch.InstallNativeDetour);
            InstallSmartDetourOrPatch(allowNativeDetours, typeof(VeteranAndTacticsPatches.VehiclePlane_FixedUpdate_Patch), VeteranAndTacticsPatches.VehiclePlane_FixedUpdate_Patch.InstallNativeDetour);

            ModCompat.EnsureBloodWorksV2BridgeArmed(_harmony, Log);
            ModCompat.EnsureDeathScreenEffectBridgeArmed(_harmony, Log);
            ModCompat.RecordSmartDetourStats(_nativeDetoursInstalled, _smartDetourFallbacks, _skippedYieldedHotHooks);

            // HitchAutopsy Flight Recorder, Live Perf Overlay & Per-Bot JSONL Action Trace (all default OFF)
            HitchProfiler.RefreshConfigState();
            BotActionTrace.RefreshConfigState();
            BehaviorTelemetry.RefreshConfigState();
            string hitchTag = (HitchProfiler.FlightRecorderActive && HitchProfiler.PerfOverlayActive)
                ? " [HitchAutopsy + PerfOverlay ACTIVE]"
                : (HitchProfiler.FlightRecorderActive
                    ? " [HitchAutopsy Flight Recorder ACTIVE]"
                    : (HitchProfiler.PerfOverlayActive ? " [Live Perf Overlay ACTIVE]" : ""));
            string traceTag = BotActionTrace.IsEnabled ? " [BotActionTrace ACTIVE]" : "";
            string abTag = BehaviorTelemetry.IsEnabled ? " [BehaviorAB ACTIVE]" : "";

            string osLabel = OperatingSystem.IsWindows() ? "Windows"
                : OperatingSystem.IsMacOS() ? "macOS"
                : OperatingSystem.IsLinux() ? "Linux"
                : "OtherOS";
            string bepVer = GetBepInExVersionLabel(_legacyBepInEx6);
            string detourStatus = NativeDetourPolicy.FormatNativeDetourStatus(
                allowNativeDetours,
                nativeDetoursYielded,
                _legacyBepInEx6,
                ModCompat.GetNativeDetourYieldReason());
            string offsetsSummary = AiCore.FormatNativeFieldOffsetsSummary();
            Log.LogInfo($"Platform: {osLabel} ({IntPtr.Size * 8}-bit) | BepInEx: {bepVer} | Patches: {_patchesApplied}/{_patchesApplied + _patchesFailed} OK ({_patchesFailed} failed) | NativeDetours: {_nativeDetoursInstalled} (cfg:{detourStatus}, SmartFallbacks:{_smartDetourFallbacks}, DetourFails:{_nativeDetourFailures}, SkippedHotHooks:{_skippedYieldedHotHooks}, ExtDetourSkips:{_skippedExternalDetourHooks}) | Offsets: {offsetsSummary}");

            if (_patchesFailed > 0 || _nativeDetourFailures > 0 || AiCore.FastOffsetsResolvedCount < AiCore.FastOffsetsExpectedCount)
            {
                StartupHealthWarning = $"ER2 build mismatch detected ({_patchesFailed} patch fail, {_nativeDetourFailures} detour fallback, {AiCore.FastOffsetsResolvedCount}/{AiCore.FastOffsetsExpectedCount} fast offsets) — performance/features may be degraded. Check LogOutput.log or update Battle Hardened.";
                Log.LogWarning($"[CompatHealth] {StartupHealthWarning}");
            }
            else
            {
                StartupHealthWarning = null;
            }

            string mpKeyLbl = VisionConfig.MapPickerHotkey != null ? VisionPatches.FormatKeyLabel(VisionConfig.MapPickerHotkey.Value) : "F5";
            string cfgHotkeyLabel = VisionConfig.ConfigMenuHotkey != null ? VisionPatches.FormatKeyLabel(VisionConfig.ConfigMenuHotkey.Value) : "F6";
            string dtKeyLbl = VisionConfig.DogTagArchiveHotkey != null ? VisionPatches.FormatKeyLabel(VisionConfig.DogTagArchiveHotkey.Value) : "F7";
            string f8Lbl = VisionPatches.FormatDebugHotkeyLabel(UnityEngine.KeyCode.F8);
            string f9Lbl = VisionPatches.FormatDebugHotkeyLabel(UnityEngine.KeyCode.F9);
            string f10Lbl = VisionPatches.FormatDebugHotkeyLabel(UnityEngine.KeyCode.F10);
            Log.LogInfo($"{PluginName} v{DisplayVersion}{hitchTag}{traceTag}{abTag} loaded! (Hotkeys: {mpKeyLbl} Map Picker, {cfgHotkeyLabel} Config Menu / Shift+{cfgHotkeyLabel} Field Guide, {dtKeyLbl} Dogtag Archive, {f8Lbl} Toggle ON/OFF, {f9Lbl} Reload Config, {f10Lbl} Show Live Stats)");
            Log.LogInfo($"Sight Ranges -> Standing: {VisionConfig.StandingSightRange.Value}m | Crouching: {VisionConfig.CrouchingSightRange.Value}m | Prone: {VisionConfig.ProneSightRange.Value}m | MaxOpticZoom: {VisionConfig.MaxOpticZoomMultiplier.Value}x");
            Log.LogInfo($"Tactics -> VeteranCurve: {VisionConfig.VeteranFullMaturitySeconds.Value}s | FFCone: {VisionConfig.FriendlyFireConeDegrees.Value} deg | AntiWall: {VisionConfig.EnableWallShootingPrevention.Value} | Vaulting: {VisionConfig.EnableWallVaulting.Value} | ExtendedRoomNames: {VisionConfig.EnableExtendedRoomNames.Value}");
            ScheduleBackgroundJitPrewarm();
        }

        private void InstallSmartDetourOrPatch(bool allowNativeDetours, Type patchType, Func<bool> installNativeDetour)
        {
            if (ShouldUseSmartNativeDetour(allowNativeDetours, patchType))
            {
                if (installNativeDetour())
                {
                    _nativeDetoursInstalled++;
                    return;
                }

                if (OperatingSystem.IsWindows() && IntPtr.Size == 8)
                {
                    _nativeDetourFailures++;
                    Log.LogWarning($"[SmartDetour] NativeDetour install failed on {patchType.Name}; falling back to HarmonyX wrapper.");
                }
            }

            SafePatch(patchType);
        }

        private void InstallAstarHotDetour(bool enableAstarPathing, bool allowNativeDetours, Type patchType, Func<bool> installNativeDetour)
        {
            if (enableAstarPathing && ShouldUseSmartNativeDetour(allowNativeDetours, patchType))
            {
                if (installNativeDetour())
                {
                    _nativeDetoursInstalled++;
                    return;
                }

                if (OperatingSystem.IsWindows() && IntPtr.Size == 8)
                {
                    _nativeDetourFailures++;
                    Log.LogWarning($"[SmartDetour] NativeDetour install failed on {patchType.Name}; skipping managed A* wrapper for pathfinding throughput.");
                    return;
                }
            }

            if (enableAstarPathing && allowNativeDetours && !OperatingSystem.IsWindows())
                SafePatch(patchType);
            else
                RecordSkippedHotHook(patchType.Name, enableAstarPathing);
        }

        private static void RegisterAllSceneResets()
        {
            BattleStateRegistry.RegisterSceneReset("HitchProfiler", HitchProfiler.ResetOnSceneChange);
            BattleStateRegistry.RegisterSceneReset("BugReportDumper", () => BugReportDumper.FinalizeIfRecording("scene_change"));
            BattleStateRegistry.RegisterSceneReset("BotActionTrace", BotActionTrace.OnSceneRestart);
            BattleStateRegistry.RegisterSceneReset("BehaviorTelemetry", BehaviorTelemetry.OnSceneRestart);
            BattleStateRegistry.RegisterSceneReset("AiCoreSpatial", AiCore.ClearSpatialCaches);
            BattleStateRegistry.RegisterSceneReset("AiCoreTelemetry", AiCore.ResetMatchTelemetryAndExceptions);
            BattleStateRegistry.RegisterSceneReset("VisionCaches", VisionPatches.ClearVisionCaches);
            BattleStateRegistry.RegisterSceneReset("CoopScoreboard", VeteranAndTacticsPatches.ResetMultiplayerBattleStatLedger);
            BattleStateRegistry.RegisterSceneReset("BattleAtmosphere", VeteranAndTacticsPatches.ResetBattleAtmosphereBroadcastState);
            BattleStateRegistry.RegisterSceneReset("Ballistics", () => VeteranAndTacticsPatches.ClearBallisticsCaches(forceClear: true));
            BattleStateRegistry.RegisterSceneReset("DoorsAndCover", () => VeteranAndTacticsPatches.ClearDoorCaches(forceFull: true));
            BattleStateRegistry.RegisterSceneReset("InfantryTactics", VeteranAndTacticsPatches.ClearInfantryTacticsCaches);
            BattleStateRegistry.RegisterSceneReset("CombinedArms", VeteranAndTacticsPatches.ClearCombinedArmsCaches);
            BattleStateRegistry.RegisterSceneReset("VehiclePathing", () => VeteranAndTacticsPatches.ClearVehiclePathingCaches(keepRoadMap: false));
            BattleStateRegistry.RegisterSceneReset("VehicleRoadkill", VeteranAndTacticsPatches.ClearVehicleRoadkillCaches);
            BattleStateRegistry.RegisterSceneReset("GoapCaches", VeteranAndTacticsPatches.ClearGoapCaches);
            BattleStateRegistry.RegisterSceneReset("EmergentBridge", EmergentRuntimeBridge.ResetOnSceneRestart);
            BattleStateRegistry.RegisterSceneReset("DamageAttribution", () => VeteranAndTacticsPatches.PruneExpiredDamageAttributions(UnityEngine.Time.time, forceClear: true));
        }

        private static void ScheduleBackgroundJitPrewarm()
        {
            try
            {
                ThreadPool.QueueUserWorkItem(_ => PrewarmColdJitMethods());
            }
            catch { }
        }

        private static void PrewarmColdJitMethods()
        {
            PrepareMethodsByName(typeof(AiCore), new[]
            {
                nameof(AiCore.EnsureWorldSnapshot)
            });
            PrepareMethodsByName(typeof(EmergentEngine), new[]
            {
                nameof(EmergentEngine.EvaluateDeliberative)
            });
            PrepareMethodsByName(typeof(EmergentRuntimeBridge), new[]
            {
                nameof(EmergentRuntimeBridge.RunEmergentCommandNetTick),
                nameof(EmergentRuntimeBridge.ExecuteEmergentSoldierTick),
                "ExecuteEmergentFootAction"
            });
            PrepareMethodsByName(typeof(VeteranAndTacticsPatches), new[]
            {
                nameof(VeteranAndTacticsPatches.ExecuteEmergentSquadLeaderOrders),
                nameof(VeteranAndTacticsPatches.ExecuteEmergentTeamNetManeuvers),
                nameof(VeteranAndTacticsPatches.GetOrUpdateSquadBlackboard),
                nameof(VeteranAndTacticsPatches.GetFactionCommandProfile),
                nameof(VeteranAndTacticsPatches.TrySteerAircraftOrbitTowardKnownThreat),
                nameof(VeteranAndTacticsPatches.UpdateAircraftDiveTerrainSafetyAndPersonality),
                nameof(VeteranAndTacticsPatches.TryExecuteJapaneseKamikazeDive),
                nameof(VeteranAndTacticsPatches.TrySolveAdaptiveBallisticThrow),
                "RunMacroObjectiveDirector",
                "RunProactiveEmplacementStaffing",
                "RefreshCombinedArmsIntelIfNeeded",
                "ApplyMovableVehicleRoutinePrefix",
                "ApplyMovableVehicleRoutinePostfix",
                "TrySteerVehicleTowardKnownThreat",
                "TryDismountTransportUnderThreat",
                nameof(VeteranAndTacticsPatches.TryEvaluateLoneDriverCombatOrBailout),
                nameof(VeteranAndTacticsPatches.TryUpdateTrackedTankArmorFacing),
                "TryApplyArmorObjectiveStandoff",
                "TryRouteVehicleToRepairStation",
                "RunTurretRefreshTargetsPostfix",
                nameof(VeteranAndTacticsPatches.TryPrioritizeKnownTargetForTurret),
                "GetCachedVehicleLocalHullObb",
                "GetCachedVehicleSolidColliders",
                "TryGetColliderLocalBox",
                "ShouldYieldToFriendlyInfantry",
                "PopulateTurretRefreshState",
                "TryGetNearbyScavengeTarget",
                "ExecuteGoapScavengeSupplyFromCorpse",
                "TryRecoverChronicallyStuckFootBot",
                "TrySeekNearbyCover",
                "HandleGunnerBipodAndWallMounting",
                "TryGetKnownThreatSectorDirection",
                "IsValidVaultObstacle"
            });
            PrepareMethodsByName(typeof(VeteranAndTacticsPatches.SoldierAI_SequentialUpdate_Patch), new[]
            {
                "Prefix",
                "Postfix"
            });
            PrepareMethodsByName(typeof(VeteranAndTacticsPatches.SoldierAI_RotateAndFireToward_Patch), new[]
            {
                "NativeRotateAndFireDetour",
                "EvaluateRotateAndFirePrefix",
                "EvaluateRotateAndFirePostfix",
                "Prefix"
            });
            PrepareMethodsByName(typeof(VeteranAndTacticsPatches.AIVehicle_MovableVehicleRoutine_Patch), new[]
            {
                "NativeMovableRoutineDetour"
            });
            PrepareMethodsByName(typeof(VeteranAndTacticsPatches.TurretAI_RefreshTargets_Patch), new[]
            {
                "NativeRefreshTargetsDetour"
            });
        }

        private static void PrepareMethodsByName(Type ownerType, string[] methodNames)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            MethodInfo[] all;
            try
            {
                all = ownerType.GetMethods(flags);
            }
            catch
            {
                return;
            }

            for (int i = 0; i < methodNames.Length; i++)
            {
                try
                {
                    string targetName = methodNames[i];
                    for (int m = 0; m < all.Length; m++)
                    {
                        MethodInfo mi = all[m];
                        if (mi != null &&
                            string.Equals(mi.Name, targetName, StringComparison.Ordinal) &&
                            !mi.IsGenericMethodDefinition &&
                            !mi.ContainsGenericParameters)
                        {
                            RuntimeHelpers.PrepareMethod(mi.MethodHandle);
                        }
                    }
                }
                catch { }
            }
        }
    }
}
