using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using EasyRed2HumanAI.Logic;

namespace EasyRed2HumanAI
{
    public static partial class AiCore
    {
        /// <summary>
        /// Precomputed hot-path feature/compatibility flags (<c>VisionConfig.EnableMod &amp;&amp; EnableX &amp;&amp; ModCompat.IsEnabled(flag)</c>).
        /// Bits <c>0..27</c> map 1-to-1 to <see cref="CompatYieldFlags"/> so build-time <c>[CompatDomain]</c> checks stay exact.
        /// </summary>
        internal enum HotFlag : byte
        {
            // CompatYieldFlags (bits 0..27)
            NativeDetours = 0,
            BuddyCasualtyDragging = 1,
            AntiDogpileMedicTriage = 2,
            RealisticVehicleArmor = 3,
            FriendlyVehicleRightOfWay = 4,
            SmartTankCrewRepair = 5,
            LiveGrenadeReflexes = 6,
            TacticalReloadAndBipodCancel = 7,
            QuickTapSpot = 8,
            VehicleRoadAndClearPathing = 9,
            UrgentVehicleCruiseSpeed = 10,
            CombinedArmsPrioritySupport = 11,
            SmartVehicleAmmoSelection = 12,
            ProactiveEmplacementStaffing = 13,
            AdaptiveAiTickScaling = 14,
            MacroObjectiveDirector = 15,
            AntiStacking = 16,
            TacticalRetreatsAndRegroup = 17,
            PlaneAudioSmoothing = 18,
            AiArtilleryFactionCooldown = 19,
            BoundingOverwatch = 20,
            ThinCoverPenetration = 21,
            SmartApcDismount = 22,
            ParachuteWindDrift = 23,
            SpectatorHudRetention = 24,
            ProceduralMicroCover = 25,
            AutoPeekOverCover = 26,
            FlamethrowerTankRupture = 27,

            // High-frequency VisionConfig booleans (bits 32+)
            EnableMod = 32,
            DebugLogging = 33,
            PreserveStanceStealthInCombat = 34,
            EnableRealisticNightDarkness = 35,
            EnableEnemyUniformDisguise = 36,
            EnableScopeVisionScaling = 37,
            EnforceHumanFOVWhenAlerted = 38,
            EnableDynamicHumanReactionTime = 39,
            LimitAircraftInfantrySpotting = 40,
            EnableVeteranSystem = 41,
            EnforceStandingWhenOutOfCombat = 42,
            NeverShootStandingInOpen = 43,
            EnableGunnerBipodWallMounting = 44,
            EnableWallShootingPrevention = 45,
            EnableFriendlyFireAvoidance = 46,
            EnableWallVaulting = 47,
            EnableSmartWallSideCover = 48,
            EnableThreatSectorConcentration = 49,
            EnableLocalContactCallouts = 50,
            EnableLastKnownSuppression = 51,
            EnableIndoorCeilingPronePrevention = 52,
            EnableBridgeCrossingDiscipline = 53,
            EnablePointBlankMelee = 54,
            PreventSmallArmsFireAtTanks = 55,
            EnableInfantryHvtTargeting = 56,
            EnableWitnessedKillerPriority = 57,
            EnableEmergentDecisionEngine = 58,
            EnableRolePersonalities = 59,
            EnableBloodSmokeWaterOcclusion = 60,
            EnableHumanBulletOverPenetration = 61,
            EnableDeathScreenAttribution = 62,
            EnableRadioMapHqOverlay = 63,
            EnableInWorldSquadMemberNames = 64,
            EnableAlwaysShowSquadNames = 65
        }

        private static ulong _hotFlagsLo;
        private static ulong _hotFlagsHi;
        private static float _nextHotFlagsSyncUnscaledTime;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsHotEnabled(HotFlag flag)
        {
            int bit = (int)flag;
            if (bit < 64)
                return (_hotFlagsLo & (1UL << bit)) != 0UL;
            return (_hotFlagsHi & (1UL << (bit - 64))) != 0UL;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool ReadCfg(ConfigEntry<bool> entry) => entry != null && entry.Value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SetHotBit(ref ulong lo, ref ulong hi, HotFlag flag, bool enabled)
        {
            if (!enabled)
                return;
            int bit = (int)flag;
            if (bit < 64)
                lo |= 1UL << bit;
            else
                hi |= 1UL << (bit - 64);
        }

        internal static void RefreshHotFlags()
        {
            ulong lo = 0UL;
            ulong hi = 0UL;

            bool modOn = ReadCfg(VisionConfig.EnableMod);
            bool dbgOn = ReadCfg(VisionConfig.DebugLogging);

            SetHotBit(ref lo, ref hi, HotFlag.EnableMod, modOn);
            SetHotBit(ref lo, ref hi, HotFlag.DebugLogging, dbgOn);

            if (modOn)
            {
                // Bits 0..27: VisionConfig && !ModCompat.IsYielded (equivalently ModCompat.IsEnabled)
                SetHotBit(ref lo, ref hi, HotFlag.NativeDetours, ReadCfg(VisionConfig.EnableNativeDetours) && !ModCompat.IsYielded(CompatYieldFlags.NativeDetours));
                SetHotBit(ref lo, ref hi, HotFlag.BuddyCasualtyDragging, ReadCfg(VisionConfig.EnableBuddyCasualtyDragging) && !ModCompat.IsYielded(CompatYieldFlags.BuddyCasualtyDragging));
                SetHotBit(ref lo, ref hi, HotFlag.AntiDogpileMedicTriage, ReadCfg(VisionConfig.EnableAntiDogpileMedicTriage) && !ModCompat.IsYielded(CompatYieldFlags.AntiDogpileMedicTriage));
                SetHotBit(ref lo, ref hi, HotFlag.RealisticVehicleArmor, ReadCfg(VisionConfig.EnableRealisticVehicleArmorAndTopAttack) && !ModCompat.IsYielded(CompatYieldFlags.RealisticVehicleArmor));
                SetHotBit(ref lo, ref hi, HotFlag.FriendlyVehicleRightOfWay, ReadCfg(VisionConfig.EnableFriendlyVehicleRightOfWay) && !ModCompat.IsYielded(CompatYieldFlags.FriendlyVehicleRightOfWay));
                SetHotBit(ref lo, ref hi, HotFlag.SmartTankCrewRepair, ReadCfg(VisionConfig.EnableSmartTankCrewRepair) && !ModCompat.IsYielded(CompatYieldFlags.SmartTankCrewRepair));
                SetHotBit(ref lo, ref hi, HotFlag.LiveGrenadeReflexes, ReadCfg(VisionConfig.EnableLiveGrenadeReflexes) && !ModCompat.IsYielded(CompatYieldFlags.LiveGrenadeReflexes));
                SetHotBit(ref lo, ref hi, HotFlag.TacticalReloadAndBipodCancel, ReadCfg(VisionConfig.EnableTacticalReloadAndBipodCancel) && !ModCompat.IsYielded(CompatYieldFlags.TacticalReloadAndBipodCancel));
                SetHotBit(ref lo, ref hi, HotFlag.QuickTapSpot, ReadCfg(VisionConfig.EnableQuickTapSpot) && !ModCompat.IsYielded(CompatYieldFlags.QuickTapSpot));
                SetHotBit(ref lo, ref hi, HotFlag.VehicleRoadAndClearPathing, ReadCfg(VisionConfig.EnableVehicleRoadAndClearPathing) && !ModCompat.IsYielded(CompatYieldFlags.VehicleRoadAndClearPathing));
                SetHotBit(ref lo, ref hi, HotFlag.UrgentVehicleCruiseSpeed, ReadCfg(VisionConfig.EnableUrgentVehicleCruiseSpeed) && !ModCompat.IsYielded(CompatYieldFlags.UrgentVehicleCruiseSpeed));
                SetHotBit(ref lo, ref hi, HotFlag.CombinedArmsPrioritySupport, ReadCfg(VisionConfig.EnableCombinedArmsPrioritySupport) && !ModCompat.IsYielded(CompatYieldFlags.CombinedArmsPrioritySupport));
                SetHotBit(ref lo, ref hi, HotFlag.SmartVehicleAmmoSelection, ReadCfg(VisionConfig.EnableSmartVehicleAmmoSelection) && !ModCompat.IsYielded(CompatYieldFlags.SmartVehicleAmmoSelection));
                SetHotBit(ref lo, ref hi, HotFlag.ProactiveEmplacementStaffing, ReadCfg(VisionConfig.EnableProactiveEmplacementStaffing) && !ModCompat.IsYielded(CompatYieldFlags.ProactiveEmplacementStaffing));
                SetHotBit(ref lo, ref hi, HotFlag.AdaptiveAiTickScaling, ReadCfg(VisionConfig.EnableAdaptiveAiTickScaling) && !ModCompat.IsYielded(CompatYieldFlags.AdaptiveAiTickScaling));
                SetHotBit(ref lo, ref hi, HotFlag.MacroObjectiveDirector, ReadCfg(VisionConfig.EnableMacroObjectiveDirector) && !ModCompat.IsYielded(CompatYieldFlags.MacroObjectiveDirector));
                SetHotBit(ref lo, ref hi, HotFlag.AntiStacking, ReadCfg(VisionConfig.EnableAntiStacking) && !ModCompat.IsYielded(CompatYieldFlags.AntiStacking));
                SetHotBit(ref lo, ref hi, HotFlag.TacticalRetreatsAndRegroup, ReadCfg(VisionConfig.EnableTacticalRetreatsAndRegroup) && !ModCompat.IsYielded(CompatYieldFlags.TacticalRetreatsAndRegroup));
                SetHotBit(ref lo, ref hi, HotFlag.PlaneAudioSmoothing, ReadCfg(VisionConfig.EnablePlaneAudioSmoothing) && !ModCompat.IsYielded(CompatYieldFlags.PlaneAudioSmoothing));
                SetHotBit(ref lo, ref hi, HotFlag.AiArtilleryFactionCooldown, !ModCompat.IsYielded(CompatYieldFlags.AiArtilleryFactionCooldown));
                SetHotBit(ref lo, ref hi, HotFlag.BoundingOverwatch, ReadCfg(VisionConfig.EnableBoundingOverwatch) && !ModCompat.IsYielded(CompatYieldFlags.BoundingOverwatch));
                SetHotBit(ref lo, ref hi, HotFlag.ThinCoverPenetration, ReadCfg(VisionConfig.EnableThinCoverBulletPenetration) && !ModCompat.IsYielded(CompatYieldFlags.ThinCoverPenetration));
                SetHotBit(ref lo, ref hi, HotFlag.SmartApcDismount, ReadCfg(VisionConfig.EnableSmartApcDismount) && !ModCompat.IsYielded(CompatYieldFlags.SmartApcDismount));
                SetHotBit(ref lo, ref hi, HotFlag.ParachuteWindDrift, ReadCfg(VisionConfig.EnableParachuteWindDrift) && !ModCompat.IsYielded(CompatYieldFlags.ParachuteWindDrift));
                SetHotBit(ref lo, ref hi, HotFlag.SpectatorHudRetention, ReadCfg(VisionConfig.EnableSpectatorHudRetention) && !ModCompat.IsYielded(CompatYieldFlags.SpectatorHudRetention));
                SetHotBit(ref lo, ref hi, HotFlag.ProceduralMicroCover, ReadCfg(VisionConfig.EnableProceduralMicroCover) && !ModCompat.IsYielded(CompatYieldFlags.ProceduralMicroCover));
                SetHotBit(ref lo, ref hi, HotFlag.AutoPeekOverCover, ReadCfg(VisionConfig.EnableAutoPeekOverCover) && !ModCompat.IsYielded(CompatYieldFlags.AutoPeekOverCover));
                SetHotBit(ref lo, ref hi, HotFlag.FlamethrowerTankRupture, ReadCfg(VisionConfig.EnableFlamethrowerTankRupture) && !ModCompat.IsYielded(CompatYieldFlags.FlamethrowerTankRupture));

                // Bits 34+: high-frequency VisionConfig booleans
                SetHotBit(ref lo, ref hi, HotFlag.PreserveStanceStealthInCombat, ReadCfg(VisionConfig.PreserveStanceStealthInCombat));
                SetHotBit(ref lo, ref hi, HotFlag.EnableRealisticNightDarkness, ReadCfg(VisionConfig.EnableRealisticNightDarkness));
                SetHotBit(ref lo, ref hi, HotFlag.EnableEnemyUniformDisguise, ReadCfg(VisionConfig.EnableEnemyUniformDisguise));
                SetHotBit(ref lo, ref hi, HotFlag.EnableScopeVisionScaling, ReadCfg(VisionConfig.EnableScopeVisionScaling));
                SetHotBit(ref lo, ref hi, HotFlag.EnforceHumanFOVWhenAlerted, ReadCfg(VisionConfig.EnforceHumanFOVWhenAlerted));
                SetHotBit(ref lo, ref hi, HotFlag.EnableDynamicHumanReactionTime, ReadCfg(VisionConfig.EnableDynamicHumanReactionTime));
                SetHotBit(ref lo, ref hi, HotFlag.LimitAircraftInfantrySpotting, ReadCfg(VisionConfig.LimitAircraftInfantrySpotting));
                SetHotBit(ref lo, ref hi, HotFlag.EnableVeteranSystem, ReadCfg(VisionConfig.EnableVeteranSystem));
                SetHotBit(ref lo, ref hi, HotFlag.EnforceStandingWhenOutOfCombat, ReadCfg(VisionConfig.EnforceStandingWhenOutOfCombat));
                SetHotBit(ref lo, ref hi, HotFlag.NeverShootStandingInOpen, ReadCfg(VisionConfig.NeverShootStandingInOpen));
                SetHotBit(ref lo, ref hi, HotFlag.EnableGunnerBipodWallMounting, ReadCfg(VisionConfig.EnableGunnerBipodWallMounting));
                SetHotBit(ref lo, ref hi, HotFlag.EnableWallShootingPrevention, ReadCfg(VisionConfig.EnableWallShootingPrevention));
                SetHotBit(ref lo, ref hi, HotFlag.EnableFriendlyFireAvoidance, ReadCfg(VisionConfig.EnableFriendlyFireAvoidance));
                SetHotBit(ref lo, ref hi, HotFlag.EnableWallVaulting, ReadCfg(VisionConfig.EnableWallVaulting));
                SetHotBit(ref lo, ref hi, HotFlag.EnableSmartWallSideCover, ReadCfg(VisionConfig.EnableSmartWallSideCover));
                SetHotBit(ref lo, ref hi, HotFlag.EnableThreatSectorConcentration, ReadCfg(VisionConfig.EnableThreatSectorConcentration));
                SetHotBit(ref lo, ref hi, HotFlag.EnableLocalContactCallouts, ReadCfg(VisionConfig.EnableLocalContactCallouts));
                SetHotBit(ref lo, ref hi, HotFlag.EnableLastKnownSuppression, ReadCfg(VisionConfig.EnableLastKnownSuppression));
                SetHotBit(ref lo, ref hi, HotFlag.EnableIndoorCeilingPronePrevention, ReadCfg(VisionConfig.EnableIndoorCeilingPronePrevention));
                SetHotBit(ref lo, ref hi, HotFlag.EnableBridgeCrossingDiscipline, ReadCfg(VisionConfig.EnableBridgeCrossingDiscipline));
                SetHotBit(ref lo, ref hi, HotFlag.EnablePointBlankMelee, ReadCfg(VisionConfig.EnablePointBlankMelee));
                SetHotBit(ref lo, ref hi, HotFlag.PreventSmallArmsFireAtTanks, ReadCfg(VisionConfig.PreventSmallArmsFireAtTanks));
                SetHotBit(ref lo, ref hi, HotFlag.EnableInfantryHvtTargeting, ReadCfg(VisionConfig.EnableInfantryHvtTargeting));
                SetHotBit(ref lo, ref hi, HotFlag.EnableWitnessedKillerPriority, ReadCfg(VisionConfig.EnableWitnessedKillerPriority));
                SetHotBit(ref lo, ref hi, HotFlag.EnableEmergentDecisionEngine, ReadCfg(VisionConfig.EnableEmergentDecisionEngine));
                SetHotBit(ref lo, ref hi, HotFlag.EnableRolePersonalities, ReadCfg(VisionConfig.EnableRolePersonalities));
                SetHotBit(ref lo, ref hi, HotFlag.EnableBloodSmokeWaterOcclusion, ReadCfg(VisionConfig.EnableBloodSmokeWaterOcclusion));
                SetHotBit(ref lo, ref hi, HotFlag.EnableHumanBulletOverPenetration, ReadCfg(VisionConfig.EnableHumanBulletOverPenetration));
                SetHotBit(ref lo, ref hi, HotFlag.EnableDeathScreenAttribution, ReadCfg(VisionConfig.EnableDeathScreenAttribution));
                SetHotBit(ref lo, ref hi, HotFlag.EnableRadioMapHqOverlay, ReadCfg(VisionConfig.EnableRadioMapHqOverlay));
                SetHotBit(ref lo, ref hi, HotFlag.EnableInWorldSquadMemberNames, ReadCfg(VisionConfig.EnableInWorldSquadMemberNames));
                SetHotBit(ref lo, ref hi, HotFlag.EnableAlwaysShowSquadNames, ReadCfg(VisionConfig.EnableAlwaysShowSquadNames));
            }

            _hotFlagsLo = lo;
            _hotFlagsHi = hi;
        }

        internal static void RefreshHotFlagsIfDue(float unscaledNow)
        {
            if (unscaledNow < _nextHotFlagsSyncUnscaledTime && unscaledNow >= _nextHotFlagsSyncUnscaledTime - 5.0f)
                return;

            _nextHotFlagsSyncUnscaledTime = unscaledNow + 0.5f;
            RefreshHotFlags();
        }
    }
}
