using BepInEx.Configuration;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static class VisionConfig
    {
        public const int CurrentStartupFieldGuideRevision = 2;

        public static ConfigEntry<bool> EnableMod;
        public static ConfigEntry<bool> F6ShowAdvancedTabs;
        public static ConfigEntry<bool> ShowStartupFieldGuide;
        public static ConfigEntry<int> StartupFieldGuideRevision;
        public static ConfigEntry<bool> DebugLogging;
        public static ConfigEntry<bool> EnableHitchFlightRecorder;
        public static ConfigEntry<bool> EnablePerformanceOverlay;
        public static ConfigEntry<bool> EnableBotActionTrace;
        public static ConfigEntry<bool> EnableBehaviorTelemetry;
        public static ConfigEntry<int> BehaviorTelemetrySeed;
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
        public static ConfigEntry<string> CompatTrustedCompanionGuids;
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
        public static ConfigEntry<bool> BailedCrewScavengeAndFight;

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
        public static ConfigEntry<int> InvaderFlagGarrisonMode;
        public static ConfigEntry<bool> EnableProactiveEmplacementStaffing;
        public static ConfigEntry<bool> EnableSmartApcDismount;
        public static ConfigEntry<float> TransportDismountDistanceScale;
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
        public static ConfigEntry<int> TacticalIntensityPreset;
        public static ConfigEntry<bool> EnableInfantryHvtTargeting;
        public static ConfigEntry<bool> EnableWitnessedKillerPriority;
        public static ConfigEntry<float> AiArtilleryFactionCooldownSeconds;

        // 7. Phase 3: Role-Based AI Personalities (3 Archetypes per Infantry & Vehicle Role)
        public static ConfigEntry<bool> EnableRolePersonalities;
        public static ConfigEntry<bool> EnableInfantryPersonalities;
        public static ConfigEntry<bool> EnableVehicleAndPilotPersonalities;
        public static ConfigEntry<bool> VeterancyCuresSkittishness;
        public static ConfigEntry<bool> ShowPersonalityInSquadRoster;
        public static ConfigEntry<float> AiIndividualismScale;

        // 8. Phase 4: Ballistics, Plane Audio De-Throbber & Battlefield Immersion
        public static ConfigEntry<bool> EnablePlaneAudioSmoothing;
        public static ConfigEntry<bool> EnableDynamicSoldierVoicePitch;
        public static ConfigEntry<float> VoicePitchSpread;
        public static ConfigEntry<bool> EnableThinCoverBulletPenetration;
        public static ConfigEntry<bool> EnableHumanBulletOverPenetration;
        public static ConfigEntry<bool> EnableFlamethrowerTankRupture;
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
        public static ConfigEntry<int> RadioMapOverlayMode;
        public static ConfigEntry<bool> HideVanillaMapOrderWhenRadioLinked;
        public static ConfigEntry<bool> EnableCoopVanillaHqRadioChat;
        public static ConfigEntry<int> OrderNotificationMode;
        public static ConfigEntry<bool> EnableVanillaPvpMode;
        public static ConfigEntry<float> DeathScreenMaxSeconds;
        private static bool[] _prePvpSnapshot;

        public static void Init(ConfigFile config)
        {
            FeatureRegistry.BindAll(config);

            if (Logic.DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(
                    StartupFieldGuideRevision.Value,
                    CurrentStartupFieldGuideRevision))
            {
                ShowStartupFieldGuide.Value = true;
            }

            if (EnableVanillaPvpMode != null && EnableVanillaPvpMode.Value)
                ApplyVanillaPvpMode(true);
        }

        private static ConfigEntry<bool>[] GetVanillaPvpEntries()
            => FeatureRegistry.GetVanillaPvpEntries();

        internal static void ClearVanillaPvpSnapshot()
        {
            _prePvpSnapshot = null;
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
