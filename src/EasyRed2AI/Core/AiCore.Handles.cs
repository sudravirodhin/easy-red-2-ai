using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Corvostudio.Weapons;
using EasyRed2HumanAI.Logic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Photon.Pun;
using UnityEngine;

namespace EasyRed2HumanAI
{
    public static partial class AiCore
    {
        private static readonly Dictionary<IntPtr, Vehicle> _turretVehicleCache = new Dictionary<IntPtr, Vehicle>(64);
        private static readonly Dictionary<IntPtr, (IntPtr TurretPtr, Turret Obj)> _turretByAiPtr = new Dictionary<IntPtr, (IntPtr TurretPtr, Turret Obj)>(64);
        private static readonly Dictionary<IntPtr, TurretAI> _turretAiByPtr = new Dictionary<IntPtr, TurretAI>(64);
        private static readonly Dictionary<IntPtr, TurretFastTraits> _turretTraitsCache = new Dictionary<IntPtr, TurretFastTraits>(96);
        internal struct ColliderEnvMeta
        {
            public bool IsVehicle;
            public IntPtr RootPtr;
            public byte ImpactMaterialClass;
        }
        private static readonly Dictionary<IntPtr, ColliderEnvMeta> _vehicleColliderCache = new Dictionary<IntPtr, ColliderEnvMeta>(256);
        private static readonly Dictionary<int, ColliderEnvMeta> _vehicleColliderCacheById = new Dictionary<int, ColliderEnvMeta>(256);
        public static SoldierFastHandles CachedLocalPlayerHandles;
        public static IntPtr CachedLocalPlayerSquadPtr;
        public struct LocalPlayerFastHandles
        {
            public PlayerController Controller;
            public Soldier Soldier;
            public SoldierFastHandles SoldierHandles;
            public Vehicle ControlledVehicle;
            public Squad Squad;
            public IntPtr SquadPtr;
            public string Faction;
            public bool HasControlledCharacter;
            public bool HasPlayer;
        }
        private static int _localPlayerCacheFrame = -1;
        private static LocalPlayerFastHandles _cachedLocalPlayerState;
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> _envRayScratch;
        private static readonly Dictionary<string, float> _debugLogCooldowns = new Dictionary<string, float>(32);
        private static readonly Dictionary<int, (bool HasMod, float ExpireTime)> _playerModdedCache = new Dictionary<int, (bool HasMod, float ExpireTime)>(16);
        private static readonly List<Vector3> _cachedRemotePlayerPositions = new List<Vector3>(12);
        private static float _nextRemotePlayerPosScanTime;

        // =====================================================================
        // Zero-Allocation Faction Relation & Entity Fast-Handle Caches
        // Eliminates thousands of per-frame IL2CPP string marshaling calls
        // (ManagedStringToIl2Cpp / Il2CppStringToManaged) and finalizable
        // Il2CppObjectBase wrapper GCHandle allocations across 100+ bots.
        // =====================================================================
        public enum CachedDestKind : byte
        {
            None = 0,
            Other = 1,
            CombatCover = 2,
            VehicleRepair = 3,
            MedicHeal = 4,
            DestinationWithoutCover = 5
        }

        public sealed class SoldierFastHandles
        {
            public IntPtr Ptr;
            public IntPtr AiPtr;
            public int DiagId;
            public string CachedFullName = string.Empty;
            public float NextSquadNameOccCheckTime;
            public bool CachedSquadNameOccluded;
            public Soldier Ref;
            public SoldierAI Ai;
            public Transform Tr;
            public Transform RootTr;
            public SyncSoldier Syncher;
            public bool SyncherChecked;
            public string Faction = string.Empty;
            public float NextFactionRefreshTime;

            public float CachedOpticZoom = 1.0f;
            public float NextOpticCheckTime;

            public float CachedCamoMultiplier = 1.0f;
            public float NextCamoCheckTime;

            public AttachmentBipod CachedBipod;
            public bool CachedIsGunner;
            public float NextBipodCheckTime;

            public IntPtr CachedDestPtr;
            public CachedDestKind DestKind;
            public float NextDestCheckTime;
            public CombatCover CachedCover;
            public VehicleRepairTask CachedRepairTask;
            public MedicHealingDestination CachedHealDest;
            public AiDestination CachedDest;
            public DestinationWithoutCover CachedNoCoverDest;
            public Spottable CachedSpottable;

            public float NextMortarCheckTime;
            public bool CachedHasHeldMortar;
            public VehicleFastHandles CachedVehicleHandles;
            public float NextVehicleHandleCheckTime;

            public Squad CachedSquad;
            public float NextSquadRefreshTime;

            public int LastMoveTimeFrame = -1;
            public bool CachedIsMoveTimeResult;
            public int LastEndpointFrame = -1;
            public float NextEndpointCheckTime;
            public Vector3 CachedEndpoint;
            public int CachedNodesCount;
            public IntPtr CachedPathPtr;
            public A.d CachedPathObj;
            public float NextMoveDirectRedirectPathTime;
            public Vector3 LastRedirectedMoveDest;

            public float NextInventoryWeightAuditTime;
            public float PendingPickedWeaponRefillTime;
            public int PendingPickedWeaponSlot = -1;

            public float CreatedAtTime;
            public float LastSpawnOrientTime;
            public float NextEnclosedSeatCheckTime;
            public bool CachedIsButtonedArmoredCrew;
            public float EnemySyringeCaptureUntil;
            public bool IsRetreatDespawning;
            public float RetreatDespawnForceCleanupAt;
            public float LastCoopSpawnHealTime;
            public float SurrenderedSinceTime;
            public float UnliberatedWithNearbyAllySince;
            public bool SectorOverrunLastStandUsed;
            public float SectorOverrunLastStandUntil;
            public Vector3 SectorOverrunLastStandTargetPos;
            public bool SectorOverrunLastStandCharge;
            public Vector3 WatchdogAnchorPos;
            public float WatchdogStationarySince;
            public float NextAnomalyAlertTime;
            public Vector3 LastHumanActivePos;
            public float LastHumanActiveYaw;
            public float LastHumanActiveTime;
            public float NextWitnessReactTime;
            public bool InSmokeCached;
            public float NextInSmokeCheckTime;
            public uint CachedVoiceIdentityHash;
            public bool VoiceIdentityHashComputed;
            public uint VoiceLineCounter;
            public uint VoiceTakeCounter;
            public int LastSpotVoiceEvalClip;
            public float LastSpotVoiceEvalTime;
            public bool LastSpotVoiceEvalAllowed;
            public int LastOrderBarkClip = -1;
            public float LastOrderBarkTime;
            public AudioLowPassFilter CachedVoiceLowPass;
            public AudioHighPassFilter CachedVoiceHighPass;
            public AudioDistortionFilter CachedVoiceDistortion;
            public bool VoiceFiltersActive;
            public bool VoiceFiltersTracked;
            public float VoiceFiltersExpireUnscaledTime;
            public LookParameters CachedLookRot;
            public bool LookRotChecked;
            public InventoryManager CachedInventory;
            public bool InventoryChecked;
            public float NextInventoryItemsCacheTime;
            public bool CachedHasBandage;
            public bool CachedHasSmoke;
            public bool CachedHasFrag;
            public bool CachedHasUsableSmallArms;
            public float NextCoopOrderRelayTime;
            public int LastOwnershipFrame = -1;
            public bool CachedIsAlive;
            public bool CachedIsLocallyOwnedBot;
            public int LastFacePosFrame = -1;
            public Vector3 CachedFacePos;
            public int LastFireDirFrame = -1;
            public Vector3 CachedFireDir;
            public int LastSpotPosFrame = -1;
            public Vector3 CachedSpotPos;
            public AiParams CachedAiParams;
            public bool AiParamsChecked;
            public AIUsingPath CachedAiUsingPath;
            public int LastTrFrame = -1;
            public Vector3 CachedPos;
            public Vector3 CachedFwd;

            // Promoted v1.1.12 contracts & per-unit state (zero extra static dicts)
            internal SoldierOrderLease OrderLease;
            public int LockedSeatIndex = -1;
            public IntPtr LockedSeatVehiclePtr;
            public float LockedSeatUntil;
            public float LastAntiClipRecoveryTime;
            public bool FieldStabilizedOnce;
            public float StabilizeStartTime;
            public IntPtr StabilizeTargetPtr;
            public VirtualItem QueuedThrowItem;
            public Vector3 QueuedThrowTarget;
            public float QueuedThrowDeadline;
            public bool HasQueuedThrow;
            public float DisplacedByHumanUntil;
            public IntPtr DisplacedFromVehiclePtr;
            public float VehicleCrouchDwellUntil;
            public float NextVehicleCrouchEvalTime;
            public IntPtr PendingEmplacementPtr;
            public float PendingEmplacementUntil;

            internal BotMoveOverrideState MoveOverride;
            internal SoldierVeterancyState Veterancy;
            internal SoldierVisionState Vision;
            internal SoldierStanceState Stance;
            internal SoldierCombatState Combat;
            internal SoldierGoapState Goap;
            internal EmergentEngine.SoldierEmergentState Emergent;
        }

        internal static InfantryPose ToInfantryPose(SoldierPose pose)
        {
            if (pose == SoldierPose.Prone)
                return InfantryPose.Prone;
            if (pose == SoldierPose.Crouch)
                return InfantryPose.Crouch;
            return InfantryPose.Standing;
        }

        internal enum BotMoveOverrideKind : byte
        {
            None = 0,
            GoapAction = 1,
            CasualtyDrag = 2,
            UnstickSidestep = 3,
            SapperStepBack = 4,
            EmergencyFallback = 5,
            VehicleEvade = 6,
            GrenadeReflex = 7
        }

        internal struct BotMoveOverrideState
        {
            public BotMoveOverrideKind Kind;
            public Vector3 Dest;
            public float ExpireTime;
        }

        internal struct SoldierVeterancyState
        {
            public VeteranAndTacticsPatches.SoldierRecord Record;
            public float NextPromotionCheckTime;
            public float NextFireXpTime;
            public bool KillXpAwarded;
        }

        internal struct SoldierVisionState
        {
            public float LastFiredTime;
            public bool IsTurningToWatchSector;
            public float NextSpotterCalloutTime;
            public float NextSuppressiveGrenadeTime;
            public float NextSuppressiveBurstCountTime;
            public float NextCornerPieCountTime;
            public int LastMovementRoutineRenderFrame;
            public int LastUpdateMoveDirRenderFrame;
            public byte LastMovementRoutineCatchUpMode; // 0 = VanillaFallthrough, 1 = CommittedMoveSprint, 2 = CommittedMoveWalk, 3 = CornerPie
            public VeteranAndTacticsPatches.WatchWindowCache WatchWindow;
            public VeteranAndTacticsPatches.ThreatSectorCache ThreatSector;
            public VeteranAndTacticsPatches.LocalCalloutRecord LocalCallout;
            public VeteranAndTacticsPatches.LastKnownTargetInfo LastKnownTarget;
            public VeteranAndTacticsPatches.CornerPieState CornerPie;
            public VeteranAndTacticsPatches.StationaryWatchState StationaryWatch;
            public VeteranAndTacticsPatches.CoverEyeBlockState CoverEyeBlock;
            public Spottable UnderFireAttacker;
            public IntPtr UnderFireAttackerPtr;
            public Vector3 UnderFireFromPos;
            public float UnderFireUntil;
            public float UnderFireStartedAt;
            public float UnderFireWakeAt;
            public float UnderFireTurnWakeStamp;
            public float LastPostTurnUnderFireWakeTime;
            public float LastProximityWakeTime;
            public float NextNearMissAlertTime;
            public float NextIncomingFireSuppressTime;
            public float NextBlastMaskCheckTime;
            public float CachedBlastDeafening01;
            public float WatchDirHoldUntil;
            public bool WasMovingLastWatchTick;
            public bool LearnedUniformRegistered;
            public bool IsDisguisedInEnemyUniform;
            public int DisguisedAsSide;
            public bool DisguiseBlown;
            public float DisguiseClearSince;
            public float NextDisguiseResetProbeTime;
            public float NextDefenderDoorwayCalloutTime;
            public byte LastCoverMaterialClass;
            public float NextCoverMaterialProbeTime;
        }

        internal struct SoldierStanceState
        {
            public float StanceDropHoldFireUntil;
            public float NextStanceDropAllowed;
            public float CombatStanceHoldUntil;
            public float CombatCrouchLockUntil;
            public float NoProneUntil;
            public float PinnedProneUntil;
            public float NextWallCheckTime;
            public float WallBlockedUntil;
            public float PeekRestoreTime;
            public float NextPeekAllowedTime;
            public float PoseLockUntil;
            public float BipodStandUntil;
            public float BipodProneHoldUntil;
            public byte ConsecutiveProneBipodFails;
            public float NextBipodDeployCheckTime;
            public float NextWallSidestepTime;
            public float LocalCoverProtectedUntil;
            public float NextLocalCoverSeekTime;
            public float NextMicroCoverProbeTime;
            public float CoverSettledUntil;
            public float CoverArrivedTime;
            public IntPtr SettledCoverPtr;
            public float LastCoverEngageTime;
            public float NextStandCrouchLofCheckTime;
            public float NextIndoorCeilingCountTime;
            public float BandageLowPoseUntil;
            public SoldierPose BandageTargetPose;
            public float NextStandLiftAttemptTime;
            public Soldier.LeanDirection DesiredLean;
            public float LeanHoldUntil;
            public float NextLeanProbeTime;
            public float NextCoverIntegrityCheckTime;
            public float NextVantageSeekTime;
            public float NextUnderFireCoverProbeTime;
            public float CachedUnderFireCoverDist;
            public float NoLocalCoverUntil;
            public float ExposedAimYOffset;
            public float ExposedAimUntil;
            public float ExposedAimTargetDist;
            public bool ExposedAimIsAuto;
            public byte ZombieRecoveries;
            public float StealthCrouchUntil;
            public Vector3 LastWallSideCheckPos;
            public Vector3 LastWallSideRearPoint;
            public int LastWallSideCheckOctant;
            public float LastWallSideCheckTime;
            public bool LastWallSideExposed;
            public float PostGrenadeCoverReselectUntil;
            public byte CoverShelterFailStreak;
            public IntPtr CoverTransitDestPtr;
            public float CoverTransitBestDistSq;
            public float CoverTransitNoProgressSince;
            public float WallSideReprobeCooldownUntil;
            public float NextTerrainMicroCoverProbeTime;
            public float ShortCoverDeferStartTime;
            public float PostDuckCrouchFloorUntil;
            public SoldierPose LastTrackedPose;
            public float LastPoseTransitionTime;
            public byte RapidStanceFlipStreak;
            public float LastRapidFlipAlertTime;
            public bool NoCoverDestIsSheltered;
            public float ArmorBlindCrouchUntil;
            public SoldierStanceLease StanceLease;
        }

        internal struct SoldierCombatState
        {
            public float NextFFCheckTime;
            public float FFBlockedUntil;
            public float FFBlockedSince;
            public float NextFFSidestepTime;
            public float NextAntiStackTime;
            public float NextVaultCheckTime;
            public float LiberateMoveStartTime;
            public float LiberateMoveCooldownUntil;
            public float NextBayonetCheckTime;
            public float BayonetHoldUntil;
            public float NextMeleeAttemptTime;
            public float PriorityTargetLockUntil;
            public float NextMeleeStepTime;
            public float NextBoundingHoldCountTime;
            public float NextBridgeAssistCountTime;
            public float NextSurrenderCheckTime;
            public float NextBotDoorCheckTime;
            public float NextBandageBlockCountTime;
            public float BleedingSince;
            public float NextMeleeSuppressCountTime;
            public float NextTankDisciplineCountTime;
            public float NextFriendlyStepAsideTime;
            public float PlayerFireLaneHoldUntil;
            public float PlayerFireLaneHoldStartedAt;
            public float PlayerFireLaneHoldCooldownUntil;
            public IntPtr LastBayonetCheckedGunPtr;
            public IntPtr BayonetMountedByModGunPtr;
            public int LastMeleeEvalFrame;
            public bool CachedInPointBlankMelee;
            public Soldier CachedMeleeEnemy;
            public float CachedMeleeLungeRange;
            public float CachedMeleeCeaseFireRange;
            public float CachedMeleeStrikeRange;
            public int CachedMeleeSlotIndex;
            public IntPtr LastMeleeSwingTargetPtr;
            public float LastMeleeSwingTime;
            public byte ConsecutiveMeleeSwingsOnTarget;
            public byte ConsecutiveSlopeVaultRejects;
            public byte ConsecutiveNoFloorVaultRejects;
            public float MeleeWhiffFallbackUntil;
            public float NextAtCapCheckTime;
            public bool CachedHasUsableAt;
            public float NextRoleTagRefreshTime;
            public bool CachedIsMachineGunner;
            public bool CachedIsSniper;
            public float NextDeadzoneNodeCheckTime;
            public VeteranAndTacticsPatches.FireAndMovementState FireAndMovement;
            public VeteranAndTacticsPatches.RotateAndFireFrameState RotateFireFrame;
            public VeteranAndTacticsPatches.InfantrySightReactionState SightReaction;
            public VeteranAndTacticsPatches.BarbedWireStuckState BarbedWireStuck;
            public VeteranAndTacticsPatches.VehicleAimCache VehicleAim;
            public IntPtr LastEvadedGrenadePtr;
            public float GrenadeReflexCooldownUntil;
            public bool GrenadeBraceProne;
            public bool GrenadeEscapeDirectLine;
            public bool GrenadeEscapeDestShielded;
            public bool GrenadeBracingAtEscape;
            public bool FuelTankRuptured;
            public IntPtr WitnessedKillerPtr;
            public float WitnessedKillerUntil;
            public Vector3 WitnessedKillerPos;
            public byte WitnessedKillerKills;
            public Soldier LastAttackerSoldier;
            public float LastAttackerTime;
            public float LastFatalWitnessNotifyTime;
            public Vector3 PendingSmokeAimPoint;
            public float PendingSmokeAimUntil;
            public IntPtr PendingSmokePrefabPtr;
            public Vector3 PendingLethalAimPoint;
            public float PendingLethalAimUntil;
            public IntPtr PendingLethalPrefabPtr;
            public bool PendingLethalIsVehicle;
            public float PendingLethalVetScale;
            public float ThrowFireHoldUntil;
            public Vector3 PendingThrowFaceDir;
            public float PendingThrowFaceUntil;
            public float PointBlankFaceUntil;
            public Vector3 PointBlankFaceDir;
            public float MovingFireSpeedMult;
            public Vector3 MovingFireTargetPos;
            public bool WasInVehicleOrTransition;
            public float PostDismountReadyWindowUntil;
            public float LastVehicleDismountTime;
            public float NextCqbPriorityScanTime;
            public float NextHvtPriorityScanTime;
            public float NextAtGrenadeOppCheckTime;
            public float NextGrenadeRetryAfterAbortTime;
            public float LastCompletedGrenadeThrowTime;
            public IntPtr AbortedThrowTargetPtr;
            public float AbortedThrowReevalUntil;
            public float CqbHaltUntil;
            public IntPtr LastSemiAutoTargetPtr;
            public float LastSemiAutoShotTime;
            public byte SemiAutoFollowUpCount;
            public Vector3 FrozenMeleeFlankDir;
            public IntPtr FrozenMeleeFlankTargetPtr;
            public IntPtr LastSeenEnemyArmorPtr;
            public Vector3 LastSeenEnemyArmorPos;
            public float LastSeenEnemyArmorUntil;
            public bool PendingLethalFixedBlindPoint;
            public float WitnessHesitateUntil;
            public Vector3 ReservedPathDestPos;
            public float ReservedPathDestUntil;
            public float DeferredSquadOrderRepathAt;
            public bool HasLandingDashActive;
            public float PendingWeaponSwitchUntil;
            public int PendingWeaponSwitchSlot;
            public bool PendingSwitchToAt;
            public float AtCommitUntil;
            public IntPtr AtCommitTargetPtr;
            public float AtWeaponSwapCooldownUntil;
        }

        internal struct SoldierGoapState
        {
            public VeteranAndTacticsPatches.BotGoapPlan Plan;
            public VeteranAndTacticsPatches.BotScavengeCache Scavenge;
            public VeteranAndTacticsPatches.FootStuckState FootStuck;
            public VeteranAndTacticsPatches.CasualtyDragState CasualtyDrag;
            public float NextWeaponUpgradeAllowedTime;
            public float NextBuddyBandageRefillTime;
            public float NextBuddyAmmoResupplyTime;
            public float NextAmmoDropTime;
            public float NextBotBoxOrCrateResupplyTime;
            public float NextSmokeGrenadeTime;
            public float NextSoldierVoiceTime;
            public float NextFlankCoverAssignTime;
            public float NextSpecialMunitionTime;
            public float NextIndividualFallbackTime;
            public float NextOpenScatterTime;
            public float MedicHealStartTime;
            public IntPtr MedicHealTargetPtr;
            public float ActiveSyringeHealUntil;
            public float MedicCloseApproachSince;
            public IntPtr MedicUnreachablePatientPtr;
            public float MedicUnreachableUntil;
            public IntPtr RemountTargetVehiclePtr;
            public float RemountAttemptStartedAt;
            public float RemountCooldownUntil;
            public Vehicle RevivedReturnVehicle;
            public float RevivedReturnUntil;
            public float BailoutShockUntil;
            public Vector3 BailoutWreckPos;
            public float PlayerTankCrewShelterUntil;
            public IntPtr PlayerTankCrewAnchorPlayerPtr;
            public float NextOwnRecoverLifeTime;
            public float DefensiveMedicReturnCoverUntil;
        }

        internal static void SetBotMoveOverride(SoldierFastHandles h, BotMoveOverrideKind kind, Vector3 dest, float expireTime)
        {
            if (h == null)
                return;

            float now = Time.time;
            if (kind >= h.MoveOverride.Kind || now >= h.MoveOverride.ExpireTime)
            {
                if (h.MoveOverride.Kind != BotMoveOverrideKind.None &&
                    h.MoveOverride.Kind != kind &&
                    now < h.MoveOverride.ExpireTime)
                {
                    MoveOverridePreemptionsCount++;
                }

                h.MoveOverride = new BotMoveOverrideState
                {
                    Kind = kind,
                    Dest = dest,
                    ExpireTime = expireTime
                };
            }
        }

        internal static void ClearBotMoveOverride(SoldierFastHandles h, BotMoveOverrideKind kind)
        {
            if (h != null && h.MoveOverride.Kind == kind)
            {
                h.MoveOverride = default;
                if (kind == BotMoveOverrideKind.GrenadeReflex)
                {
                    h.Combat.GrenadeBraceProne = false;
                    h.Combat.GrenadeEscapeDirectLine = false;
                    h.Combat.GrenadeEscapeDestShielded = false;
                }
            }
        }

        internal static string GetMoveOverrideShortLabel(BotMoveOverrideKind kind)
        {
            switch (kind)
            {
                case BotMoveOverrideKind.GoapAction: return "GOAP";
                case BotMoveOverrideKind.CasualtyDrag: return "Drag";
                case BotMoveOverrideKind.UnstickSidestep: return "Unstick";
                case BotMoveOverrideKind.SapperStepBack: return "SapperBack";
                case BotMoveOverrideKind.EmergencyFallback: return "Fallback";
                case BotMoveOverrideKind.VehicleEvade: return "VehEvade";
                case BotMoveOverrideKind.GrenadeReflex: return "Grenade";
                default: return "None";
            }
        }

        public const byte VehicleMarkerKindNone = 0;
        public const byte VehicleMarkerKindMechanized = 1;
        public const byte VehicleMarkerKindTank = 2;
        public const byte VehicleMarkerKindPlane = 3;

        public sealed class VehicleFastHandles
        {
            public IntPtr Ptr;
            public Vehicle Ref;
            public Transform Tr;
            public Transform RootTr;
            public float NextDefensiveSmokeShellTime;
            public float ActiveSmokeShellFireUntil;
            public SyncVehicle Syncher;
            public bool SyncherChecked;
            public float CreatedAtTime;
            public bool IsAir;
            public bool IsWheeledOrTank;
            public bool IsTank;
            public bool IsPlane;
            public bool IsParachute;
            public bool IsStaticEmplacement;
            public byte CachedMarkerVehicleKind;
            public bool MarkerVehicleKindChecked;

            public bool CommanderSeatChecked;
            public int CommanderSeatIndex = -1;
            public bool HasDedicatedCommanderTurret;
            public float NextSpotterCheckTime;
            public bool CachedHasAliveCommanderOrExposedSpotter;
            public bool CachedHasCloseFriendlyEscort;
            public Spottable CommanderSpottedTarget;
            public float CommanderSpotTime;
            public float LastTurretFiredTime;
            public short LastObservedDamage;
            public float LastDamageTime;
            public Vector3 LastHazardPos;
            public float BombsDepletedAt;
            public float FlyingAroundAreaSince;
            public float RefillStateEnteredAt;
            public float RefillCooldownUntil;
            public int BombDropsThisDive;
            public int InitialDiveBombCap;
            public float LastBombDropTime;
            public float DogfightStartedAt;
            public float NextTelemetryFfBlockTime;
            public float OffMapRearmReadyTime;
            public float NextStaticSelfPreservationCheckTime;
            public AIVehicle AiVeh;
            public IntPtr AiVehPtr;
            public float BoardingWaitUntil;
            public bool AiVehChecked;
            public AIPlane AiPlane;
            public IntPtr AiPlanePtr;
            public float LoneGunnerHoldUntil;
            public float NextLoneDriverEvalTime;
            public float EmplacementHazardCooldownUntil;
            public float LastCrewLossTime;
            public int LastObservedPeopleInside;
            public float RepairStationRouteStartedAt;
            public float RepairStationBestDist;
            public float NextRepairStationAttemptTime;
            public Vector3 RepairShelterDir;
            public float RepairShelterCommitUntil;

            public int UnstickLastFrame = -1;
            public bool UnstickApplyForce;
            public Vector3 UnstickForceVec;
            public float HighCenteredDuration;
            public float NextUnstickCountTime;
            public float NextUnstickRepathTime;
            public float ReverseUnstickUntil;
            public Soldier LastHumanOccupant;
            public float LastHumanInsideTime;
            public Vector3 WatchdogAnchorPos;
            public float WatchdogStationarySince;
            public float NextAnomalyAlertTime;
            public Spottable UnderFireAttacker;
            public IntPtr UnderFireAttackerPtr;
            public Vector3 UnderFireFromPos;
            public float UnderFireUntil;
            public bool UnderFireIsHeavy;
            public float NextUnderFireWakeTime;

            public bool AirborneSpawnHoldActive;
            public float AirborneSpawnHoldUntil;
            public Vector3 AirborneSpawnHoldPos;
            public Quaternion AirborneSpawnHoldRot;
            public bool PlaneHotStarted;
            public bool PlaneGroundSpawnChecked;
            public float PlaneHotStartPendingUntil;
            public float PlaneHotStartWindowUntil;
            public bool PlaneHotStartAllowAi;
            public Spottable CasLockedTarget;
            public float CasLockedTargetUntil;
            public bool WasOwnDriverOrVehicle;
            public bool HasObservedOwnershipState;
            public bool HasRemotePlaneSync;
            public bool RemotePlaneGravitySuppressed;
            public Vector3 RemotePlaneSyncPos;
            public Quaternion RemotePlaneSyncRot;
            public Vector3 RemotePlaneSyncVel;
            public float RemotePlaneSyncReceivedAt;
            public float TankSupportHoldUntil;
            public bool ObjectiveStandoffActive;
            public float ObjectiveStandoffHoldUntil;
            public Vector3 ObjectiveStandoffAnchor;
            public float NextStandoffCountTime;
            public Vector3 LastTrackedWorldPos;
            public float LastTrackedWorldPosTime;
            public Vector3 EstimatedFlatVel;
            public float NextPlayerPedestrianSweepTime;
            public float NextApcCheckTime;
            public float NextApcDismountCooldown;
            public bool HasCachedExtents;
            public Vector4 CachedExtents;
            public float CachedEngineMaxSoundDist;
            public bool EngineSoundDistChecked;
            public float CachedMaxHullArmorMm = -1f;
            public float NextPedestrianScanTime;
            public float YieldUntilTime;
            public float ContinuousYieldStart;
            public float NextFriendlyYieldCountTime;
            public float NextSupportSteerTime;
            public float NextPlaneOrbitSteerTime;
            public float NextCombinedArmsAssistCountTime;
            public bool IsActiveKamikaze;
            public bool KamikazeFactionChecked;
            public bool CannotBeKamikaze;
            public bool KamikazeDecisionMade;
            public bool KamikazeCommitted;
            public float NextKamikazeTargetSearchTime;
            public Squad LastKnownCrewSquad;
            public string LastKnownFaction;
            public bool CrewRetreatedFrom;

            // Tank MG sweeping suppression & trailing-infantry escort pacing state (zero extra dicts)
            public float NextMgSweepTime;
            public int MgSweepCursor;
            public IntPtr LastMgSweepTargetPtr;
            public float NextInfantryEscortScanTime;
            public int CachedTrailingEscortCount;
            public int CachedMidEscortCount;
            public VehicleDamageableWheelPart[] CachedWheelParts;
            public VehicleDamageableTrackPart[] CachedTrackParts;
            public bool MobilityPartsChecked;
            public bool CreditedDestroyed;
            public RepairStation SeekingRepairStation;
            public bool AnsweringTankSupport;
            public byte CachedPersonality;
            public float CachedPersonalityExpireTime;
            public MovableVehicle Movable;
            public VehicleWithWheels Wheeled;
            public VehiclePlane Plane;
            public VehicleTank Tank;
            public Rigidbody CachedRb;
            public bool RbChecked;
            public FloatingObject CachedFloating;
            public bool FloatingChecked;
            public AudioSource CachedEngineSource;
            public float LastArmorCombatEventTime;
            public float LastEnemyArmorSpottedTime;
            public bool EngineSourceChecked;
            public float NextPlaneAudioClipCheckTime;
            public bool PlaneAudioInitialized;
            public IntPtr PlaneAudioLastClipPtr;
            public float PlaneAudioSmoothedPitch;
            public float PlaneAudioPhaseOffset;
            public float PlaneAudioPitchDetune;
            public float CachedExplosionArmor = -1f;
            public float NextFireSeepageTime;
            public IntPtr CachedAiVehPathPtr;
            public A.d CachedAiVehPath;
            public Spottable CachedSpottable;
            public int LastTrFrame = -1;
            public Vector3 CachedPos;
            public Vector3 CachedFwd;
            public int LastSpotPosFrame = -1;
            public Vector3 CachedSpotPos;
            public bool IsIndirectArtyChecked;
            public bool IsIndirectArtyVehicle;
            public bool ArmorFacingActive;
            public Vector3 ArmorFacingDir;
            public float NextArmorFacingScanTime;
            public int SavedVanillaFaceMaxYAngle;
            public bool ForwardTurretDeadZoneChecked;
            public bool HasForwardTurretDeadZone;
            public float NextCrewFactionCheckTime;

            // Promoted v1.1.12 contracts & vehicle state (zero extra static dicts)
            internal VehicleMotionLease MotionLease;
            public float LastMechanicCasualtyTime;
            public float LastHullThreatBearingTime;
            public Vector3 LastHullThreatDir;
            public float HullAdvanceCooldownUntil;
            public float TransportSwapRetryUntil;
            public bool TransportCrewSwapDone;
            public Vector3 LastContactCalloutPos;
            public float LastContactCalloutTime;
            public float LastEngagedTargetSeenTime;
            public Vector3 StandoffReverseStartPos;
            public float StandoffReverseStartTime;
            public float StandoffReverseCooldownUntil;
            public int LandingCraftExitCounter;
            public float LastLandingCraftExitTime;
            internal EmergentEngine.VehicleEmergentState Emergent;
        }

        public struct TurretFastTraits
        {
            public Vehicle RootVehicle;
            public VehicleFastHandles VehHandles;
            public bool IsCommanderTurret;
            public bool IsExposedCrewSeat;
            public bool IsAA;
            public bool IsIndirectOrArty;
            public bool CanShoot360;
            public bool IsSecondaryTurret;
            public float YawBondDeg;
            public float AimFov;
        }

        private struct EnemySpawnDirCacheEntry
        {
            public bool HasCentroid;
            public Vector3 Centroid;
            public float ExpireTime;
        }

        private static readonly Dictionary<IntPtr, SoldierFastHandles> _soldierHandlesByPtr = new Dictionary<IntPtr, SoldierFastHandles>(256);
        private static readonly Dictionary<IntPtr, SoldierFastHandles> _soldierHandlesByAiPtr = new Dictionary<IntPtr, SoldierFastHandles>(256);
        private static readonly Dictionary<IntPtr, VehicleFastHandles> _vehicleHandlesByPtr = new Dictionary<IntPtr, VehicleFastHandles>(96);
        private static readonly Dictionary<IntPtr, VehicleFastHandles> _vehicleHandlesByAiVehPtr = new Dictionary<IntPtr, VehicleFastHandles>(64);
        private static readonly Dictionary<IntPtr, VehicleFastHandles> _vehicleHandlesByAiPlanePtr = new Dictionary<IntPtr, VehicleFastHandles>(32);
        private static readonly HashSet<IntPtr> _nonSoldierCreaturePtrs = new HashSet<IntPtr>(64);
        private static readonly HashSet<IntPtr> _nonUnitSpottablePtrs = new HashSet<IntPtr>(64);
        private static readonly Dictionary<(IntPtr, string), EnemySpawnDirCacheEntry> _enemySpawnDirCache = new Dictionary<(IntPtr, string), EnemySpawnDirCacheEntry>(16);
        private static readonly List<SoldierFastHandles> _cachedDetachedSoldiers = new List<SoldierFastHandles>(32);
        private static float _nextDetachedCreatureScanTime;
        public static SoldierFastHandles GetOrCreateSoldierHandles(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return null;
            IntPtr ptr = s.Pointer;
            if (ptr == IntPtr.Zero)
                return null;

            if (_soldierHandlesByPtr.TryGetValue(ptr, out SoldierFastHandles h) && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(ptr))
            {
                return h;
            }

            if (!IsUnityNativePtrAlive(ptr))
                return null;

            Transform tr = s.transform;
            SoldierAI ai = s.aiController;
            IntPtr aiPtr = (!ReferenceEquals(ai, null) && IsUnityAlive(ai)) ? ai.Pointer : IntPtr.Zero;
            float now = FastTime;
            float jitter = (GetDeterministicHash(ptr, 31) & 63) * 0.05f;
            bool inMp = IsInMultiplayerRoom();
            SyncSoldier syn = inMp ? s.soldierSyncher : null;

            h = new SoldierFastHandles
            {
                Ptr = ptr,
                AiPtr = aiPtr,
                DiagId = ++_nextSoldierDiagId,
                CachedFullName = s.name_surname ?? string.Empty,
                Ref = s,
                Ai = ai,
                Tr = tr,
                RootTr = IsUnityAlive(tr) ? tr.root : null,
                Syncher = syn,
                SyncherChecked = !inMp || !ReferenceEquals(syn, null),
                Faction = InternFaction(s.faction),
                NextFactionRefreshTime = now + 5.0f + jitter,
                CreatedAtTime = now
            };

            _soldierHandlesByPtr[ptr] = h;
            if (aiPtr != IntPtr.Zero)
                _soldierHandlesByAiPtr[aiPtr] = h;
            return h;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetSoldierHandlesByPtr(IntPtr ptr, out SoldierFastHandles h)
        {
            if (ptr != IntPtr.Zero && _soldierHandlesByPtr.TryGetValue(ptr, out h) && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(ptr))
                return true;
            h = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedPosition(SoldierFastHandles h, int frame)
        {
            if (h == null || !IsUnityAlive(h.Tr))
                return VecZero;
            if (h.LastTrFrame != frame)
            {
                h.Tr.GetPositionAndRotation(out Vector3 pos, out Quaternion rot);
                h.CachedPos = pos;
                h.CachedFwd = QuaternionForward(in rot);
                h.LastTrFrame = frame;
            }
            return h.CachedPos;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedForward(SoldierFastHandles h, int frame)
        {
            if (h == null || !IsUnityAlive(h.Tr))
                return VecForward;
            if (h.LastTrFrame != frame)
            {
                h.Tr.GetPositionAndRotation(out Vector3 pos, out Quaternion rot);
                h.CachedPos = pos;
                h.CachedFwd = QuaternionForward(in rot);
                h.LastTrFrame = frame;
            }
            return h.CachedFwd;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedVehiclePosition(VehicleFastHandles vh, int frame)
        {
            if (vh == null || !IsUnityAlive(vh.Tr))
                return VecZero;
            if (vh.LastTrFrame != frame)
            {
                vh.Tr.GetPositionAndRotation(out Vector3 pos, out Quaternion rot);
                vh.CachedPos = pos;
                vh.CachedFwd = QuaternionForward(in rot);
                vh.LastTrFrame = frame;
            }
            return vh.CachedPos;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedVehicleForward(VehicleFastHandles vh, int frame)
        {
            if (vh == null || !IsUnityAlive(vh.Tr))
                return VecForward;
            if (vh.LastTrFrame != frame)
            {
                vh.Tr.GetPositionAndRotation(out Vector3 pos, out Quaternion rot);
                vh.CachedPos = pos;
                vh.CachedFwd = QuaternionForward(in rot);
                vh.LastTrFrame = frame;
            }
            return vh.CachedFwd;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedVehicleSpotPosition(VehicleFastHandles vh, int frame)
        {
            if (vh == null || ReferenceEquals(vh.Ref, null) || !IsUnityNativePtrAlive(vh.Ptr))
                return VecZero;
            if (vh.LastSpotPosFrame == frame)
                return vh.CachedSpotPos;
            Vector3 pos = vh.Ref.SpotPosition();
            vh.CachedSpotPos = pos;
            vh.LastSpotPosFrame = frame;
            return pos;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TurretAI GetCachedTurretAiByPtr(IntPtr turretAiPtr)
        {
            if (turretAiPtr == IntPtr.Zero || !IsUnityNativePtrAlive(turretAiPtr))
                return null;
            if (_turretAiByPtr.TryGetValue(turretAiPtr, out TurretAI cached) &&
                !ReferenceEquals(cached, null) &&
                cached.Pointer == turretAiPtr)
            {
                return cached;
            }
            TurretAI resolved = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<TurretAI>(turretAiPtr);
            if (!ReferenceEquals(resolved, null))
            {
                if (_turretAiByPtr.Count > 256)
                    _turretAiByPtr.Clear();
                _turretAiByPtr[turretAiPtr] = resolved;
            }
            return resolved;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetCachedTurretForAiPtr(IntPtr aiPtr, out Turret turret)
        {
            if (aiPtr == IntPtr.Zero || !IsUnityNativePtrAlive(aiPtr))
            {
                turret = null;
                return false;
            }

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetTurretAiTurret > 0)
            {
                IntPtr rawTurretPtr = Marshal.ReadIntPtr(aiPtr + _offsetTurretAiTurret);
                if (rawTurretPtr == IntPtr.Zero || !IsUnityNativePtrAlive(rawTurretPtr))
                {
                    turret = null;
                    return false;
                }

                if (_turretByAiPtr.TryGetValue(aiPtr, out var cached) &&
                    cached.TurretPtr == rawTurretPtr &&
                    !ReferenceEquals(cached.Obj, null))
                {
                    turret = cached.Obj;
                    return true;
                }

                try
                {
                    Turret resolved = new Turret(rawTurretPtr);
                    _turretByAiPtr[aiPtr] = (rawTurretPtr, resolved);
                    turret = resolved;
                    return true;
                }
                catch
                {
                    turret = null;
                    return false;
                }
            }

            if (_turretByAiPtr.TryGetValue(aiPtr, out var entry) && !ReferenceEquals(entry.Obj, null) && IsUnityNativePtrAlive(entry.TurretPtr))
            {
                turret = entry.Obj;
                return true;
            }
            turret = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawTurretVisibleTargetByPtr(IntPtr aiPtr)
        {
            if (aiPtr == IntPtr.Zero || !IsUnityNativePtrAlive(aiPtr))
                return IntPtr.Zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetTurretAiCurrentVisibleTarget > 0)
                return Marshal.ReadIntPtr(aiPtr + _offsetTurretAiCurrentVisibleTarget);

            try
            {
                Spottable vt = new TurretAI(aiPtr).CurrentVisibleTarget;
                return !ReferenceEquals(vt, null) ? vt.Pointer : IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        public static bool IsButtonedUpArmoredVehicleCrew(SoldierFastHandles targetSolH, VehicleFastHandles tvH)
        {
            if (targetSolH == null || tvH == null || tvH.IsAir || ReferenceEquals(tvH.Ref, null) || !IsUnityNativePtrAlive(tvH.Ptr))
                return false;

            float now = FastTime;
            if (now < targetSolH.NextEnclosedSeatCheckTime)
                return targetSolH.CachedIsButtonedArmoredCrew;

            targetSolH.NextEnclosedSeatCheckTime = now + 0.50f;
            bool buttoned = false;
            try
            {
                Vehicle veh = tvH.Ref;
                if (!veh.IsCoverDestroyed() &&
                    VeteranAndTacticsPatches.GetEffectiveVehicleExplosionArmor(veh) >= 8.0f &&
                    VeteranAndTacticsPatches.IsSoldierInEnclosedVehicleSeat(veh, targetSolH.Ref))
                {
                    buttoned = true;
                }
            }
            catch { }

            targetSolH.CachedIsButtonedArmoredCrew = buttoned;
            return buttoned;
        }

        public static bool IsExposedStaticEmplacementGunner(SoldierFastHandles solH, float now)
        {
            if (solH == null || ReferenceEquals(solH.Ref, null) || !IsOnVehicleFast(solH.Ref))
                return false;
            VehicleFastHandles vh = GetCachedCurrentVehicleHandles(solH, now);
            if (vh == null || !vh.IsStaticEmplacement || vh.IsAir)
                return false;
            return !IsButtonedUpArmoredVehicleCrew(solH, vh);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetSoldierHandles(IntPtr ptr, out SoldierFastHandles h)
        {
            if (ptr != IntPtr.Zero && _soldierHandlesByPtr.TryGetValue(ptr, out h) && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(ptr))
                return true;
            h = null;
            return false;
        }

        public static SoldierFastHandles GetOrCreateSoldierHandlesByAi(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null))
                return null;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return null;

            if (_soldierHandlesByAiPtr.TryGetValue(aiPtr, out SoldierFastHandles h) && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(h.Ptr))
                return h;

            if (!IsUnityNativePtrAlive(aiPtr))
                return null;

            Soldier s = ai.character;
            if (ReferenceEquals(s, null) || !IsUnityAlive(s))
                return null;

            h = GetOrCreateSoldierHandles(s);
            if (h != null)
            {
                h.Ai = ai;
                h.AiPtr = aiPtr;
                _soldierHandlesByAiPtr[aiPtr] = h;
            }
            return h;
        }

        public static SoldierFastHandles GetOrCreateSoldierHandlesByAiPtr(IntPtr aiPtr)
        {
            if (aiPtr == IntPtr.Zero)
                return null;
            if (_soldierHandlesByAiPtr.TryGetValue(aiPtr, out SoldierFastHandles h) && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(h.Ptr))
                return h;
            if (!IsUnityNativePtrAlive(aiPtr))
                return null;
            SoldierAI ai = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<SoldierAI>(aiPtr);
            return GetOrCreateSoldierHandlesByAi(ai);
        }

        public static bool TryGetSoldierHandlesFromCreature(Creature c, out SoldierFastHandles h)
        {
            h = null;
            if (ReferenceEquals(c, null))
                return false;
            IntPtr ptr = c.Pointer;
            if (ptr == IntPtr.Zero)
                return false;

            if (_soldierHandlesByPtr.TryGetValue(ptr, out h))
            {
                if (!ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(ptr))
                    return true;
                _soldierHandlesByPtr.Remove(ptr);
                h = null;
                return false;
            }

            if (_nonSoldierCreaturePtrs.Contains(ptr))
                return false;

            if (!IsUnityNativePtrAlive(ptr))
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_classSoldier != IntPtr.Zero && !IsNativePtrAssignableTo(ptr, _classSoldier))
            {
                if (_nonSoldierCreaturePtrs.Count > 128)
                    _nonSoldierCreaturePtrs.Clear();
                _nonSoldierCreaturePtrs.Add(ptr);
                return false;
            }

            Soldier s = c.TryCast<Soldier>();
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
            {
                if (_nonSoldierCreaturePtrs.Count > 128)
                    _nonSoldierCreaturePtrs.Clear();
                _nonSoldierCreaturePtrs.Add(ptr);
                return false;
            }

            h = GetOrCreateSoldierHandles(s);
            return h != null;
        }

        public static string GetCachedFaction(SoldierFastHandles h, float now)
        {
            if (h == null)
                return string.Empty;
            if (now >= h.NextFactionRefreshTime && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(h.Ptr))
            {
                h.Faction = InternFaction(h.Ref.faction);
                h.NextFactionRefreshTime = now + 5.0f;
            }
            return h.Faction;
        }

        public static string GetCachedFaction(Soldier s)
        {
            SoldierFastHandles h = GetOrCreateSoldierHandles(s);
            return h != null ? GetCachedFaction(h, FastTime) : string.Empty;
        }

        public static float GetCachedOpticZoom(SoldierFastHandles h, float now)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return 1.0f;
            if (now < h.NextOpticCheckTime)
                return h.CachedOpticZoom;

            h.NextOpticCheckTime = now + 1.5f;
            float zoom = 1.0f;
            Soldier obs = h.Ref;
            if (obs.HasHeldGun(0))
            {
                GenericGun gun = obs.GetHeldGun(0);
                if (!ReferenceEquals(gun, null) && IsUnityAlive(gun) && (gun.HasScopeWithMagnification() || obs.isMarksMan))
                {
                    float fovMult = gun.GetAimingFOVMultiplier();
                    if (fovMult > 0.01f && fovMult < 0.85f)
                        zoom = Clamp(0.85f / fovMult, 1.0f, VisionConfig.MaxOpticZoomMultiplier.Value);
                    else if (obs.isMarksMan)
                        zoom = Min(1.75f, VisionConfig.MaxOpticZoomMultiplier.Value);
                }
            }
            h.CachedOpticZoom = zoom;
            return zoom;
        }

        public static float GetCachedCamoMultiplier(SoldierFastHandles h, float now)
        {
            if (h == null || h.Ref == null)
                return 1.0f;
            if (now < h.NextCamoCheckTime)
                return h.CachedCamoMultiplier;

            h.NextCamoCheckTime = now + 4.0f;
            Soldier s = h.Ref;
            float camoSum = 0f;
            if (s.hasUniform)
            {
                var u = s.GetUniform;
                if (u != null) camoSum += u.CamoPercReduction;
            }
            if (s.hasVest)
            {
                var v = s.GetVest;
                if (v != null) camoSum += v.CamoPercReduction;
            }
            if (s.hasHeadgear)
            {
                var hg = s.GetHeadgear;
                if (hg != null) camoSum += hg.CamoPercReduction;
            }
            float mult = 1.0f - (camoSum / 3.0f) * 0.4f;
            h.CachedCamoMultiplier = mult;
            return mult;
        }

        public static bool GetCachedGunnerAndBipod(SoldierFastHandles h, float now, out AttachmentBipod bipod)
        {
            bipod = null;
            if (h == null || h.Ref == null)
                return false;

            if (now >= h.NextBipodCheckTime)
            {
                h.NextBipodCheckTime = now + 1.4f;
                Soldier s = h.Ref;
                h.CachedBipod = s.GetHeldFunctionalBipod();
                h.CachedIsGunner = h.CachedBipod != null || s.hasMg || s.IsGunner();
            }

            bipod = h.CachedBipod;
            return h.CachedIsGunner;
        }

        public static Squad GetCachedSquad(SoldierFastHandles h, float now)
        {
            if (h == null || h.Ref == null)
                return null;

            if (now >= h.NextSquadRefreshTime)
            {
                h.NextSquadRefreshTime = now + 0.5f;
                Squad sq = h.Ref.joinedSquad;
                h.CachedSquad = (!ReferenceEquals(sq, null) && sq != null) ? sq : null;
            }
            else if (!ReferenceEquals(h.CachedSquad, null) && h.CachedSquad == null)
            {
                h.CachedSquad = null;
            }

            return h.CachedSquad;
        }

        public static void InvalidateTargetDestinationCache(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
                return;
            if (_soldierHandlesByPtr.TryGetValue(s.Pointer, out SoldierFastHandles h) && h != null)
            {
                h.CachedDestPtr = IntPtr.Zero;
                h.DestKind = CachedDestKind.None;
                h.CachedDest = null;
                h.CachedCover = null;
                h.CachedRepairTask = null;
                h.CachedHealDest = null;
                h.CachedNoCoverDest = null;
                h.NextDestCheckTime = 0f;
                h.NextEndpointCheckTime = 0f;
                h.LastEndpointFrame = -1;
            }
        }

        public static bool HasHeldMortarCached(SoldierFastHandles h, SoldierAI ai, float now)
        {
            if (h == null || ReferenceEquals(ai, null))
                return false;

            if (now >= h.NextMortarCheckTime)
            {
                h.NextMortarCheckTime = now + 0.35f;
                var m = ai.HeldMortar;
                h.CachedHasHeldMortar = !ReferenceEquals(m, null) && m != null;
            }
            return h.CachedHasHeldMortar;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static VehicleFastHandles GetCachedVehicleHandlesForAiVehicle(AIVehicle aiVeh)
        {
            if (ReferenceEquals(aiVeh, null))
                return null;
            IntPtr aiVehPtr = aiVeh.Pointer;
            if (aiVehPtr == IntPtr.Zero)
                return null;

            if (_vehicleHandlesByAiVehPtr.TryGetValue(aiVehPtr, out VehicleFastHandles cachedVh) &&
                !ReferenceEquals(cachedVh.Ref, null) &&
                IsUnityNativePtrAlive(cachedVh.Ptr))
            {
                return cachedVh;
            }

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            VehicleFastHandles vh = null;
            if (_offsetAiVehicleVeh > 0)
            {
                IntPtr rawVehPtr = Marshal.ReadIntPtr(aiVehPtr + _offsetAiVehicleVeh);
                if (rawVehPtr != IntPtr.Zero &&
                    TryGetVehicleHandles(rawVehPtr, out VehicleFastHandles existing) &&
                    !ReferenceEquals(existing.Ref, null) &&
                    existing.Ref != null)
                {
                    vh = existing;
                }
            }

            if (vh == null)
                vh = GetOrCreateVehicleHandles(aiVeh.veh);

            if (vh != null)
            {
                vh.AiVeh = aiVeh;
                vh.AiVehChecked = true;
                vh.AiVehPtr = aiVehPtr;
                _vehicleHandlesByAiVehPtr[aiVehPtr] = vh;
            }
            return vh;
        }

        public static VehicleFastHandles GetOrCreateVehicleHandlesByAiVehiclePtr(IntPtr aiVehPtr)
        {
            if (aiVehPtr == IntPtr.Zero)
                return null;
            if (_vehicleHandlesByAiVehPtr.TryGetValue(aiVehPtr, out VehicleFastHandles vh) &&
                !ReferenceEquals(vh.Ref, null) &&
                IsUnityNativePtrAlive(vh.Ptr))
            {
                return vh;
            }
            if (!IsUnityNativePtrAlive(aiVehPtr))
                return null;
            AIVehicle aiVeh = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<AIVehicle>(aiVehPtr);
            return GetCachedVehicleHandlesForAiVehicle(aiVeh);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static VehicleFastHandles GetCachedVehicleHandlesForAiPlane(AIPlane plane)
        {
            if (ReferenceEquals(plane, null))
                return null;
            IntPtr planePtr = plane.Pointer;
            if (planePtr == IntPtr.Zero)
                return null;

            if (_vehicleHandlesByAiPlanePtr.TryGetValue(planePtr, out VehicleFastHandles cachedVh) &&
                !ReferenceEquals(cachedVh.Ref, null) &&
                IsUnityNativePtrAlive(cachedVh.Ptr))
            {
                return cachedVh;
            }

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            VehicleFastHandles vh = null;
            if (_offsetAiPlaneVeh > 0)
            {
                IntPtr rawVehPtr = Marshal.ReadIntPtr(planePtr + _offsetAiPlaneVeh);
                if (rawVehPtr != IntPtr.Zero &&
                    TryGetVehicleHandles(rawVehPtr, out VehicleFastHandles existing) &&
                    !ReferenceEquals(existing.Ref, null) &&
                    existing.Ref != null)
                {
                    vh = existing;
                }
            }

            if (vh == null)
                vh = GetOrCreateVehicleHandles(plane.veh);

            if (vh != null)
            {
                vh.AiPlane = plane;
                vh.AiPlanePtr = planePtr;
                _vehicleHandlesByAiPlanePtr[planePtr] = vh;
            }
            return vh;
        }

        public static VehicleFastHandles GetOrCreateVehicleHandlesByAiPlanePtr(IntPtr aiPlanePtr)
        {
            if (aiPlanePtr == IntPtr.Zero)
                return null;
            if (_vehicleHandlesByAiPlanePtr.TryGetValue(aiPlanePtr, out VehicleFastHandles vh) &&
                !ReferenceEquals(vh.Ref, null) &&
                IsUnityNativePtrAlive(vh.Ptr))
            {
                return vh;
            }
            if (!IsUnityNativePtrAlive(aiPlanePtr))
                return null;
            AIPlane plane = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<AIPlane>(aiPlanePtr);
            return GetCachedVehicleHandlesForAiPlane(plane);
        }

        public static LocalPlayerFastHandles GetCachedLocalPlayerHandles()
        {
            int curFrame = FastFrameCount;
            if (curFrame == _localPlayerCacheFrame &&
                (ReferenceEquals(_cachedLocalPlayerState.Soldier, null) || IsUnityAlive(_cachedLocalPlayerState.Soldier)))
            {
                return _cachedLocalPlayerState;
            }

            _localPlayerCacheFrame = curFrame;
            LocalPlayerFastHandles res = default;
            try
            {
                PlayerController pc = PlayerController.currentController;
                if (IsUnityAlive(pc))
                {
                    res.Controller = pc;
                    Soldier s = pc.ControlledCharacter;
                    if (IsUnityAlive(s))
                    {
                        res.Soldier = s;
                        res.HasControlledCharacter = true;
                        SoldierFastHandles sh = _soldierHandlesByPtr.TryGetValue(s.Pointer, out SoldierFastHandles existingSh) ? existingSh : null;
                        bool isAlive = sh != null ? IsAliveFast(sh) : IsAliveFast(s);
                        res.HasPlayer = isAlive;
                        if (isAlive)
                        {
                            if (sh == null)
                                sh = GetOrCreateSoldierHandles(s);
                            res.SoldierHandles = sh;
                            float now = FastTime;
                            res.Faction = sh != null ? GetCachedFaction(sh, now) : InternFaction(s.faction);
                            Squad sq = sh != null ? GetCachedSquad(sh, now) : s.joinedSquad;
                            if (!ReferenceEquals(sq, null) && sq != null && sq.Pointer != IntPtr.Zero)
                            {
                                res.Squad = sq;
                                res.SquadPtr = sq.Pointer;
                            }
                        }
                    }

                    Vehicle cv = (res.HasControlledCharacter && IsOnVehicleFast(res.Soldier)) ? pc.ControlledVehicle : null;
                    if (IsUnityAlive(cv))
                        res.ControlledVehicle = cv;
                }
            }
            catch { }

            _cachedLocalPlayerState = res;
            return res;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static VehicleFastHandles GetCachedCurrentVehicleHandles(SoldierFastHandles h, float now)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr) || !IsOnVehicleFast(h.Ref))
            {
                if (h != null)
                    h.CachedVehicleHandles = null;
                return null;
            }

            if (now < h.NextVehicleHandleCheckTime &&
                h.CachedVehicleHandles != null &&
                !ReferenceEquals(h.CachedVehicleHandles.Ref, null) &&
                IsUnityNativePtrAlive(h.CachedVehicleHandles.Ptr))
            {
                return h.CachedVehicleHandles;
            }

            h.NextVehicleHandleCheckTime = now + 0.35f;
            Vehicle curVeh = h.Ref.GetCurrentVehicle();
            VehicleFastHandles vh = IsUnityAlive(curVeh)
                ? GetOrCreateVehicleHandles(curVeh)
                : null;
            h.CachedVehicleHandles = vh;
            return vh;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetVisibleTargetCenterFast(SoldierAI ai, out Vector3 center, bool ignoreAirVehicles = false)
        {
            IntPtr visPtr = GetRawVisibleTargetPtr(ai);
            if (visPtr == IntPtr.Zero)
            {
                center = VecZero;
                return false;
            }

            int frame = FastFrameCount;
            if (_soldierHandlesByPtr.TryGetValue(visPtr, out SoldierFastHandles sh) &&
                sh != null &&
                !ReferenceEquals(sh.Ref, null) &&
                IsAliveFast(sh.Ref) &&
                IsUnityAlive(sh.Tr))
            {
                Vector3 pos = GetCachedPosition(sh, frame);
                center = new Vector3(pos.x, pos.y + 0.90f, pos.z);
                return true;
            }

            if (_vehicleHandlesByPtr.TryGetValue(visPtr, out VehicleFastHandles vh) &&
                vh != null &&
                !ReferenceEquals(vh.Ref, null) &&
                IsUnityNativePtrAlive(vh.Ptr) &&
                vh.Ref.CanFight() &&
                IsUnityAlive(vh.Tr))
            {
                if (ignoreAirVehicles && vh.IsAir)
                {
                    center = VecZero;
                    return false;
                }
                Vector3 pos = GetCachedVehiclePosition(vh, frame);
                center = new Vector3(pos.x, pos.y + 1.10f, pos.z);
                return true;
            }

            if (TryResolveSpottableByPtr(visPtr, out SoldierFastHandles lazySh, out VehicleFastHandles lazyVh, out bool lazyNonUnit))
            {
                if (lazySh != null)
                {
                    Vector3 pos = GetCachedPosition(lazySh, frame);
                    center = Vec3(pos.x, pos.y + 0.90f, pos.z);
                    return true;
                }
                if (lazyVh != null && lazyVh.Ref.CanFight())
                {
                    if (ignoreAirVehicles && lazyVh.IsAir)
                    {
                        center = VecZero;
                        return false;
                    }
                    Vector3 pos = GetCachedVehiclePosition(lazyVh, frame);
                    center = Vec3(pos.x, pos.y + 1.10f, pos.z);
                    return true;
                }
                if (lazyNonUnit)
                {
                    Spottable nonUnitVis = GetCachedSpottableByPtr(visPtr);
                    if (ignoreAirVehicles && !ReferenceEquals(nonUnitVis, null) && nonUnitVis.IsAirVehicle())
                    {
                        center = VecZero;
                        return false;
                    }
                    return TryGetSpottableCenter(nonUnitVis, out center);
                }
            }
            center = VecZero;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawAiPathPtr(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null))
                return IntPtr.Zero;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return IntPtr.Zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierAiPath > 0)
                return Marshal.ReadIntPtr(aiPtr + _offsetSoldierAiPath);

            A.d p = ai.path;
            return (!ReferenceEquals(p, null) && p != null) ? p.Pointer : IntPtr.Zero;
        }

        /// <summary>
        /// Zero-allocation cached <c>A.d</c> path lookup (<c>SoldierAI.path</c>).
        /// Only materializes a managed <c>A.d</c> wrapper when the underlying native path pointer changes.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static A.d GetCachedAiPath(SoldierFastHandles h, SoldierAI ai)
        {
            IntPtr rawPathPtr = GetRawAiPathPtr(ai);
            if (rawPathPtr == IntPtr.Zero)
            {
                if (h != null && h.CachedPathPtr != IntPtr.Zero)
                {
                    h.CachedPathPtr = IntPtr.Zero;
                    h.CachedPathObj = null;
                }
                return null;
            }

            if (h != null)
            {
                if (rawPathPtr == h.CachedPathPtr && !ReferenceEquals(h.CachedPathObj, null))
                    return h.CachedPathObj;

                A.d resolved = ai.path;
                h.CachedPathPtr = rawPathPtr;
                h.CachedPathObj = resolved;
                return resolved;
            }

            return ai.path;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void InvalidateLocalPlayerCache()
        {
            _localPlayerCacheFrame = -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsLocalPlayerFast(IntPtr sPtr)
        {
            if (sPtr == IntPtr.Zero)
                return false;

            LocalPlayerFastHandles lp = GetCachedLocalPlayerHandles();
            return lp.HasControlledCharacter && !ReferenceEquals(lp.Soldier, null) && lp.Soldier.Pointer == sPtr;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsOwnSyncherFast(Syncher syn)
        {
            if (!IsInMultiplayerRoom())
                return true;
            if (ReferenceEquals(syn, null))
                return true;
            IntPtr synPtr = syn.Pointer;
            if (synPtr == IntPtr.Zero)
                return true;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetPhotonViewIsMine > 0)
                return Marshal.ReadByte(synPtr + _offsetPhotonViewIsMine) != 0;

            return syn.OwnSyncher;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void InvalidateSoldierOwnershipCache(Soldier s, bool markDead = false)
        {
            if (ReferenceEquals(s, null))
                return;
            IntPtr sPtr = s.Pointer;
            if (sPtr != IntPtr.Zero && _soldierHandlesByPtr.TryGetValue(sPtr, out SoldierFastHandles h) && h != null)
            {
                h.LastOwnershipFrame = -1;
                if (markDead)
                {
                    h.CachedIsAlive = false;
                    h.CachedIsLocallyOwnedBot = false;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAliveFast(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null))
                return false;

            int frame = FastFrameCount;
            if (h.LastOwnershipFrame == frame)
                return h.CachedIsAlive;

            if (h.Ptr == IntPtr.Zero || !IsUnityNativePtrAlive(h.Ptr))
            {
                h.LastOwnershipFrame = frame;
                h.CachedIsAlive = false;
                h.CachedIsLocallyOwnedBot = false;
                return false;
            }

            bool alive = IsAliveFast(h.Ref);
            h.CachedIsAlive = alive;
            if (!alive)
            {
                h.CachedIsLocallyOwnedBot = false;
                h.LastOwnershipFrame = frame;
                return false;
            }

            bool isLocalPlayer = IsLocalPlayerFast(h.Ptr);
            bool owned = !isLocalPlayer;
            if (owned && IsInMultiplayerRoom())
            {
                SyncSoldier syn = GetCachedSoldierSyncher(h);
                owned = ReferenceEquals(syn, null) || !IsUnityAlive(syn) || (IsOwnSyncherFast(syn) && !syn.controlled_by_player);
            }
            h.CachedIsLocallyOwnedBot = owned;
            h.LastOwnershipFrame = frame;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsOnVehicleFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierCurrentVehicleSeat > 0)
                return Marshal.ReadIntPtr(sPtr + _offsetSoldierCurrentVehicleSeat) != IntPtr.Zero;

            return s.IsOnVehicle();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsEnteringVehicleFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierSetOnVehicleCr > 0)
                return Marshal.ReadIntPtr(sPtr + _offsetSoldierSetOnVehicleCr) != IntPtr.Zero;

            return s.IsEnteringVehicle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsExitingFromVehicleFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierExitVehAnim > 0)
            {
                IntPtr raw = Marshal.ReadIntPtr(sPtr + _offsetSoldierExitVehAnim);
                if (raw == IntPtr.Zero)
                    return false;
                return _offsetObjectCachedPtr > 0 ? IsUnityNativePtrAlive(raw) : s.IsExitingFromVehicle();
            }

            return s.IsExitingFromVehicle();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasSurrendedFast(Soldier s)
        {
            return !ReferenceEquals(s, null) && s.surrended;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool UsingBipodFast(Soldier s)
        {
            return !ReferenceEquals(s, null) && s.usingBipod;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBipodTransitioningFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierBipodHandsAnimCr > 0)
                return Marshal.ReadIntPtr(sPtr + _offsetSoldierBipodHandsAnimCr) != IntPtr.Zero || s.bipodMandatoryUndeploy;

            return s.IsBipodTransitioning();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsCarriedFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierCarryData > 0)
            {
                IntPtr raw = Marshal.ReadIntPtr(sPtr + _offsetSoldierCarryData);
                return raw != IntPtr.Zero && s.IsCarried();
            }

            return s.IsCarried();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsCarryingBodyFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierCarryData > 0)
            {
                IntPtr raw = Marshal.ReadIntPtr(sPtr + _offsetSoldierCarryData);
                return raw != IntPtr.Zero && s.IsCarryingBody();
            }

            return s.IsCarryingBody();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GetSuppressionFast(Soldier s)
        {
            return !ReferenceEquals(s, null) ? (float)s.suppressionValue : 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasMovementsSlowedFast(Soldier s, float now)
        {
            return !ReferenceEquals(s, null) && s.slowDownMovement_time > now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsSpottedFast(Soldier s, float now)
        {
            return !ReferenceEquals(s, null) && s.SpotTimeEnd > now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAimingFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierIsAiming > 0)
                return Marshal.ReadByte(sPtr + _offsetSoldierIsAiming) != 0;

            return s.IsAiming;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsReloadingFast(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierIsReloading > 0)
                return Marshal.ReadByte(sPtr + _offsetSoldierIsReloading) != 0;

            return s.IsReloading;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsReloadingWithoutBoltFast(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
                return false;
            return s.IsReloadingWithoutBoltAction;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsChargingFast(SoldierFastHandles h, float now)
        {
            Squad sq = GetCachedSquad(h, now);
            return !ReferenceEquals(sq, null) && sq.order == Order.charge;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsSquadActivelyChargingFast(Squad sq, float now)
        {
            return !ReferenceEquals(sq, null) && sq.order == Order.charge && sq.timed_order_end > now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasActiveTimedSquadOrderFast(Squad sq, float now)
        {
            return !ReferenceEquals(sq, null) && sq.timed_order_end > now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsStealthFast(SoldierFastHandles h, float now)
        {
            Squad sq = GetCachedSquad(h, now);
            return !ReferenceEquals(sq, null) && sq.holdFire;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsOnCoverFast(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || ResolveTargetDestination(h) != CachedDestKind.CombatCover)
                return false;

            return h.Ref.IsOnCover();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasDestinationAssignedFast(Soldier s)
        {
            return GetRawTargetDestinationPtr(s) != IntPtr.Zero && s.HasDestinationAssigned;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasPathRequestFast(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null))
                return false;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierAiPathRequest > 0)
                return Marshal.ReadIntPtr(aiPtr + _offsetSoldierAiPathRequest) != IntPtr.Zero;

            return ai.HasPathRequest;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int GetPathNodesCountFast(IntPtr pathPtr)
        {
            if (pathPtr == IntPtr.Zero)
                return 0;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetPathStack > 0 && _offsetPathStackSize > 0)
            {
                IntPtr stackPtr = Marshal.ReadIntPtr(pathPtr + _offsetPathStack);
                return stackPtr != IntPtr.Zero ? Marshal.ReadInt32(stackPtr + _offsetPathStackSize) : 0;
            }

            return -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasPathFast(SoldierAI ai)
        {
            IntPtr pPtr = GetRawAiPathPtr(ai);
            if (pPtr == IntPtr.Zero)
                return false;

            int cnt = GetPathNodesCountFast(pPtr);
            if (cnt >= 0)
                return cnt > 0;

            return ai.HasPath;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetMoveDestinationFast(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null))
                return Vector3.zero;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return Vector3.zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierAiMoveDestination > 0)
            {
                int off = _offsetSoldierAiMoveDestination;
                float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(aiPtr + off));
                float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(aiPtr + off + 4));
                float z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(aiPtr + off + 8));
                return new Vector3(x, y, z);
            }

            return ai.MoveDestination;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasEnemyAndCanFireAtHimFast(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null) || !ai.allowFireAtEnemy)
                return false;

            IntPtr visPtr = GetRawVisibleTargetPtr(ai);
            if (visPtr == IntPtr.Zero)
                return false;

            if (_soldierHandlesByPtr.TryGetValue(visPtr, out SoldierFastHandles sh) && !ReferenceEquals(sh.Ref, null) && IsUnityNativePtrAlive(sh.Ptr))
                return true;

            if (_vehicleHandlesByPtr.TryGetValue(visPtr, out VehicleFastHandles vh) && !ReferenceEquals(vh.Ref, null) && IsUnityNativePtrAlive(vh.Ptr))
                return true;

            return ai.HasEnemyAndCanFireAtHim;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsMovingFast(SoldierFastHandles h, SoldierAI ai, float now)
        {
            if (ReferenceEquals(ai, null))
                return false;

            if (ai.moveDirectlyToward_end > now)
                return true;

            if (!HasPathFast(ai))
                return false;

            int frame = FastFrameCount;
            if (h != null && h.LastMoveTimeFrame == frame)
                return h.CachedIsMoveTimeResult;

            return ai.IsMoveTime;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedFacePosition(SoldierFastHandles h, int frame)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return VecZero;

            if (h.LastFacePosFrame == frame)
                return h.CachedFacePos;

            Vector3 pos = h.Ref.FacePosition();
            h.CachedFacePos = pos;
            h.LastFacePosFrame = frame;
            return pos;
        }

        /// <summary>
        /// Safely resolves a soldier's fire direction without calling native <see cref="Soldier.GetFireDir"/> when an FPS
        /// or remote human player holds no item (where vanilla <c>GetHeldItem(0).transform.forward</c> throws NRE).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetSafeSoldierFireDir(Soldier s, SoldierFastHandles h = null, bool isLocalPlayer = false)
        {
            if (!IsUnityAlive(s))
                return VecForward;

            SoldierAI ai = (h != null && IsUnityAlive(h.Ai)) ? h.Ai : s.aiController;
            if (IsUnityAlive(ai))
                return s.GetFireDir();

            if (isLocalPlayer)
            {
                if (!PlayerController.fpsCamera)
                {
                    LookParameters lr = s.lookRotation;
                    if (!ReferenceEquals(lr, null) && lr.Pointer != IntPtr.Zero)
                        return s.GetFireDir();
                }
                else if (IsUnityAlive(s.GetHeldItem()))
                {
                    return s.GetFireDir();
                }

                Camera cam = GetCachedMainCamera(FastTime);
                if (IsUnityAlive(cam) && IsUnityAlive(cam.transform))
                    return FastGetForward(cam.transform);
            }
            else if (IsUnityAlive(s.GetHeldItem()))
            {
                return s.GetFireDir();
            }

            Transform tr = (h != null && IsUnityAlive(h.Tr)) ? h.Tr : s.transform;
            return IsUnityAlive(tr) ? FastGetForward(tr) : VecForward;
        }

        /// <summary>
        /// Safely resolves a soldier's gun muzzle position, falling back to body height when <c>handHeldItemPos</c> is null.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetSafeSoldierGunPosition(Soldier s, SoldierFastHandles h = null)
        {
            if (!IsUnityAlive(s))
                return VecZero;

            if (IsUnityAlive(s.handHeldItemPos))
                return s.GunPosition();

            Transform tr = (h != null && IsUnityAlive(h.Tr)) ? h.Tr : s.transform;
            return IsUnityAlive(tr) ? FastGetPosition(tr) + VecUp * 1.40f : VecZero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedFireDir(SoldierFastHandles h, int frame)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return VecForward;

            if (h.LastFireDirFrame == frame)
                return h.CachedFireDir;

            Vector3 dir = GetSafeSoldierFireDir(h.Ref, h);
            h.CachedFireDir = dir;
            h.LastFireDirFrame = frame;
            return dir;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedSpotPosition(SoldierFastHandles h, int frame)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return VecZero;

            if (h.LastSpotPosFrame == frame)
                return h.CachedSpotPos;

            Vector3 pos = h.Ref.SpotPosition();
            h.CachedSpotPos = pos;
            h.LastSpotPosFrame = frame;
            return pos;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsVehicleOwnedFast(Vehicle v)
        {
            return !ReferenceEquals(v, null) && v.ownDriverOrVehicle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsVehicleDisabledFast(Vehicle v)
        {
            return !ReferenceEquals(v, null) && v.vehicleDisabled;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasDriverAliveFast(Vehicle v)
        {
            if (ReferenceEquals(v, null))
                return false;
            IntPtr vPtr = v.Pointer;
            if (vPtr == IntPtr.Zero)
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetVehicleHasDriverAlive > 0)
                return Marshal.ReadByte(vPtr + _offsetVehicleHasDriverAlive) != 0;

            return v.HasDriverAlive;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBulletHeFast(BulletData d)
        {
            if (ReferenceEquals(d, null))
                return false;
            ShellType st = d.shellType;
            return st == ShellType.HE || st == ShellType.APHE || st == ShellType.Rocket;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBulletSmokeFast(BulletData d)
        {
            return !ReferenceEquals(d, null) && d.shellType == ShellType.Smoke;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBulletFlakFast(BulletData d)
        {
            if (ReferenceEquals(d, null))
                return false;
            ShellType st = d.shellType;
            return st == ShellType.Flak || st == ShellType.TF_Flak;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBulletShotgunFast(BulletData d)
        {
            return !ReferenceEquals(d, null) && d.shellType == ShellType.Shotgun;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBulletFireFast(BulletData d)
        {
            return !ReferenceEquals(d, null) && d.shellType == ShellType.Fire;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBulletHighCaliberFast(BulletData d)
        {
            return !ReferenceEquals(d, null) && d.caliber > 20f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static A.d GetCachedAiVehiclePath(VehicleFastHandles vh, AIVehicle aiVeh)
        {
            if (ReferenceEquals(aiVeh, null))
                return null;
            IntPtr aiVehPtr = aiVeh.Pointer;
            if (aiVehPtr == IntPtr.Zero)
                return null;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetAiVehiclePath <= 0)
                return aiVeh.path;

            IntPtr rawPathPtr = Marshal.ReadIntPtr(aiVehPtr + _offsetAiVehiclePath);
            if (rawPathPtr == IntPtr.Zero)
            {
                if (vh != null && vh.CachedAiVehPathPtr != IntPtr.Zero)
                {
                    vh.CachedAiVehPathPtr = IntPtr.Zero;
                    vh.CachedAiVehPath = null;
                }
                return null;
            }

            if (vh != null)
            {
                if (rawPathPtr == vh.CachedAiVehPathPtr && !ReferenceEquals(vh.CachedAiVehPath, null))
                    return vh.CachedAiVehPath;

                A.d resolved = aiVeh.path;
                vh.CachedAiVehPathPtr = rawPathPtr;
                vh.CachedAiVehPath = resolved;
                return resolved;
            }

            return aiVeh.path;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Rigidbody GetCachedVehicleRb(VehicleFastHandles vh)
        {
            if (vh == null)
                return null;
            if (!vh.RbChecked && (ReferenceEquals(vh.CachedRb, null) || vh.CachedRb == null))
            {
                Rigidbody rb = vh.Movable != null
                    ? vh.Movable.rb
                    : (!ReferenceEquals(vh.Ref, null) && vh.Ref != null ? vh.Ref.GetRigidbody() : null);
                vh.RbChecked = true;
                if (!ReferenceEquals(rb, null) && rb != null && rb.Pointer != IntPtr.Zero)
                {
                    vh.CachedRb = rb;
                }
            }
            return (!ReferenceEquals(vh.CachedRb, null) && vh.CachedRb != null && vh.CachedRb.Pointer != IntPtr.Zero)
                ? vh.CachedRb
                : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static InventoryManager GetCachedInventory(SoldierFastHandles h)
        {
            if (h == null || h.Ref == null)
                return null;
            if (!h.InventoryChecked)
            {
                InventoryManager inv = h.Ref.inventory;
                if (!ReferenceEquals(inv, null) && inv != null && inv.Pointer != IntPtr.Zero)
                {
                    h.CachedInventory = inv;
                    h.InventoryChecked = true;
                }
            }
            return h.CachedInventory;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void InvalidateSoldierInventoryCache(SoldierFastHandles h)
        {
            if (h != null)
                h.NextInventoryItemsCacheTime = 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void InvalidateSoldierInventoryCache(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
                return;
            if (_soldierHandlesByPtr.TryGetValue(s.Pointer, out SoldierFastHandles h) && h != null)
                h.NextInventoryItemsCacheTime = 0f;
        }

        public static void GetCachedInventoryFlags(
            SoldierFastHandles h,
            float now,
            GenericGun heldGun,
            out bool hasBandage,
            out bool hasSmoke,
            out bool hasFrag,
            out bool hasUsableSmallArms)
        {
            hasBandage = false;
            hasSmoke = false;
            hasFrag = false;
            hasUsableSmallArms = false;
            if (h == null || h.Ref == null)
                return;

            if (now < h.NextInventoryItemsCacheTime && now >= h.NextInventoryItemsCacheTime - 2.0f)
            {
                hasBandage = h.CachedHasBandage;
                hasSmoke = h.CachedHasSmoke;
                hasFrag = h.CachedHasFrag;
                hasUsableSmallArms = h.CachedHasUsableSmallArms ||
                                     (heldGun != null && !heldGun.IsAtWeapon() && heldGun.GetCurrentAmmoCount() > 0);
                return;
            }

            h.NextInventoryItemsCacheTime = now + 0.70f + (h.DiagId & 7) * 0.04f;
            InventoryManager inv = GetCachedInventory(h);
            var invInner = inv != null ? inv.inventory : null;
            var items = invInner != null ? invInner.items : null;
            if (items != null)
            {
                int count = items.Count;
                for (int i = 0; i < count; i++)
                {
                    VirtualItem vi = items[i];
                    if (ReferenceEquals(vi, null) || vi == null || vi.Pointer == IntPtr.Zero)
                        continue;

                    if (!hasBandage && vi.TryCast<VirtualBandages>() != null)
                    {
                        hasBandage = true;
                        if (hasSmoke && hasFrag)
                            break;
                        continue;
                    }

                    if (!hasSmoke && IsNonLethalSmokeItem(vi))
                    {
                        hasSmoke = true;
                        if (hasBandage && hasFrag)
                            break;
                        continue;
                    }

                    if (!hasFrag &&
                        vi.TryCast<VirtualATGrenade>() == null &&
                        vi.TryCast<VirtualGrenade>() != null &&
                        !IsPressureMineItem(vi, out _))
                    {
                        hasFrag = true;
                        if (hasBandage && hasSmoke)
                            break;
                    }
                }
            }

            if (heldGun != null && !heldGun.IsAtWeapon() && heldGun.GetCurrentAmmoCount() > 0)
                hasUsableSmallArms = true;
            else
                hasUsableSmallArms = HasUsableSmallArmsAmmo(h.Ref);

            h.CachedHasBandage = hasBandage;
            h.CachedHasSmoke = hasSmoke;
            h.CachedHasFrag = hasFrag;
            h.CachedHasUsableSmallArms = hasUsableSmallArms;
        }

        internal static bool HasUsableSyringe(Soldier soldier)
        {
            if (ReferenceEquals(soldier, null) || soldier == null || soldier.Pointer == IntPtr.Zero || !soldier.hasSyringe)
                return false;

            try
            {
                InventoryManager inv = soldier.inventory;
                if (ReferenceEquals(inv, null) || inv == null)
                    return false;

                VirtualItem syr = inv.FindItemOfType<VirtualSyringe>();
                return !ReferenceEquals(syr, null) && syr != null && syr.Pointer != IntPtr.Zero;
            }
            catch
            {
                return false;
            }
        }

        public static VehicleFastHandles GetOrCreateVehicleHandles(Vehicle v)
        {
            if (ReferenceEquals(v, null))
                return null;
            IntPtr ptr = v.Pointer;
            if (ptr == IntPtr.Zero)
                return null;

            if (_vehicleHandlesByPtr.TryGetValue(ptr, out VehicleFastHandles h) && !ReferenceEquals(h.Ref, null) && IsUnityNativePtrAlive(ptr))
                return h;

            if (!IsUnityNativePtrAlive(ptr))
                return null;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            Transform tr = v.transform;
            bool isAir = v.IsAirVehicle();
            bool isWheeledOrTank = !isAir && v.IsWheeledVehicleOrTank();
            VehiclePlane plane = (isAir && (_classVehiclePlane == IntPtr.Zero || IsNativePtrAssignableTo(ptr, _classVehiclePlane)))
                ? v.TryCast<VehiclePlane>()
                : null;
            bool isPlane = !ReferenceEquals(plane, null);
            VehicleWithWheels wheeled = (isWheeledOrTank && (_classVehicleWithWheels == IntPtr.Zero || IsNativePtrAssignableTo(ptr, _classVehicleWithWheels)))
                ? v.TryCast<VehicleWithWheels>()
                : null;
            VehicleTank tank = (isWheeledOrTank && (_classVehicleTank == IntPtr.Zero || IsNativePtrAssignableTo(ptr, _classVehicleTank)))
                ? v.TryCast<VehicleTank>()
                : null;
            bool isTank = !ReferenceEquals(tank, null);
            bool isPara = !isPlane && !isTank &&
                (_classVehicleParachute != IntPtr.Zero
                    ? IsNativePtrAssignableTo(ptr, _classVehicleParachute)
                    : !ReferenceEquals(v.TryCast<VehicleParachute>(), null));
            MovableVehicle movable = !ReferenceEquals(plane, null)
                ? plane.Cast<MovableVehicle>()
                : (!ReferenceEquals(wheeled, null)
                    ? wheeled.Cast<MovableVehicle>()
                    : (!isPara && (_classMovableVehicle == IntPtr.Zero || IsNativePtrAssignableTo(ptr, _classMovableVehicle))
                        ? v.TryCast<MovableVehicle>()
                        : null));
            Rigidbody rb = !ReferenceEquals(movable, null) ? movable.rb : v.GetRigidbody();
            bool inMp = IsInMultiplayerRoom();
            SyncVehicle syn = inMp ? v.vehicleSyncher : null;
            h = new VehicleFastHandles
            {
                Ptr = ptr,
                Ref = v,
                Tr = tr,
                RootTr = IsUnityAlive(tr) ? tr.root : null,
                Syncher = syn,
                SyncherChecked = !inMp || !ReferenceEquals(syn, null),
                CreatedAtTime = FastTime,
                IsAir = isAir,
                IsWheeledOrTank = isWheeledOrTank,
                IsTank = isTank,
                IsPlane = isPlane,
                IsParachute = isPara,
                IsStaticEmplacement = !isAir && !isWheeledOrTank && !isPara && ReferenceEquals(movable, null),
                Movable = movable,
                Wheeled = wheeled,
                Plane = plane,
                Tank = tank,
                CachedRb = rb,
                RbChecked = !ReferenceEquals(rb, null) && IsUnityAlive(rb)
            };

            _vehicleHandlesByPtr[ptr] = h;
            return h;
        }

        public static bool IsAmphibiousVehicle(Vehicle veh, VehicleFastHandles vh = null)
        {
            if (vh == null && !ReferenceEquals(veh, null))
                vh = GetOrCreateVehicleHandles(veh);
            if (vh == null)
                return false;

            if (!vh.FloatingChecked)
            {
                vh.FloatingChecked = true;
                VehicleWithWheels wheeled = vh.Wheeled;
                vh.CachedFloating = !ReferenceEquals(wheeled, null) && IsUnityAlive(wheeled)
                    ? wheeled.floatingObject
                    : null;
            }
            return IsUnityAlive(vh.CachedFloating);
        }

        /// <summary>
        /// Classifies a vehicle into its cached NATO map/3D marker category (<see cref="VehicleMarkerKindPlane"/>,
        /// <see cref="VehicleMarkerKindTank"/>, <see cref="VehicleMarkerKindMechanized"/>, or
        /// <see cref="VehicleMarkerKindNone"/>) so squad markers reflect the combat vehicle they actually crew.
        /// </summary>
        public static byte GetVehicleMarkerKind(Vehicle veh, VehicleFastHandles vh = null)
        {
            if (!IsUnityAlive(veh))
                return VehicleMarkerKindNone;

            if (vh == null)
                vh = GetOrCreateVehicleHandles(veh);
            if (vh == null)
                return VehicleMarkerKindNone;

            if (vh.MarkerVehicleKindChecked)
                return vh.CachedMarkerVehicleKind;

            byte kind = VehicleMarkerKindNone;
            if (vh.IsPlane)
            {
                // VehiclePlane (fighters/bombers/attack planes); excludes CargoPlane, Glider, and VehicleParachute.
                kind = VehicleMarkerKindPlane;
            }
            else if (vh.IsTank)
            {
                // Tracked tanks, tankettes, SPGs, StuGs, tank destroyers.
                kind = VehicleMarkerKindTank;
            }
            else if (vh.IsWheeledOrTank &&
                     !vh.IsAir &&
                     !vh.IsParachute &&
                     !vh.IsStaticEmplacement &&
                     (_classAutoTransportVehicle != IntPtr.Zero
                         ? !IsNativePtrAssignableTo(vh.Ptr, _classAutoTransportVehicle)
                         : ReferenceEquals(veh.TryCast<AutoTransportVehicle>(), null)))
            {
                float hullArmorMm = VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(veh);
                if (hullArmorMm >= 6.0f)
                {
                    // Armored combat cars / wheeled TDs (!IsTransportVehicle) -> armor oval (mkr_tank);
                    // Armored halftracks / APCs (IsTransportVehicle) -> mechanized oval+X (mkr_mechanized).
                    kind = !veh.IsTransportVehicle()
                        ? VehicleMarkerKindTank
                        : VehicleMarkerKindMechanized;
                }
            }

            vh.CachedMarkerVehicleKind = kind;
            vh.MarkerVehicleKindChecked = true;
            return kind;
        }

        public static bool TryGetVehicleHandles(IntPtr ptr, out VehicleFastHandles h)
        {
            return _vehicleHandlesByPtr.TryGetValue(ptr, out h) && h != null;
        }

        public static bool IsSoldierNonCombatantOrSurrendered(Soldier s, SoldierFastHandles sh = null)
        {
            if (ReferenceEquals(s, null))
                return true;

            IntPtr ptr = s.Pointer;
            if (ptr == IntPtr.Zero || !IsUnityNativePtrAlive(ptr))
                return true;

            if (sh == null)
                _soldierHandlesByPtr.TryGetValue(ptr, out sh);

            bool alive = sh != null ? IsAliveFast(sh) : IsAliveFast(s);
            if (!alive || HasSurrendedFast(s))
                return true;

            return sh != null && FastTime < sh.EnemySyringeCaptureUntil;
        }

        public static bool TryResolveSpottableByPtr(
            IntPtr ptr,
            out SoldierFastHandles solHandles,
            out VehicleFastHandles vehHandles,
            out bool isNonUnitAliveComponent)
        {
            solHandles = null;
            vehHandles = null;
            isNonUnitAliveComponent = false;
            if (ptr == IntPtr.Zero)
                return false;

            if (_soldierHandlesByPtr.TryGetValue(ptr, out solHandles))
            {
                if (!ReferenceEquals(solHandles.Ref, null) && IsUnityNativePtrAlive(ptr) && IsUnityAlive(solHandles.Tr) && !IsSoldierNonCombatantOrSurrendered(solHandles.Ref, solHandles))
                    return true;
                solHandles = null;
                return false;
            }

            if (_vehicleHandlesByPtr.TryGetValue(ptr, out vehHandles))
            {
                if (!ReferenceEquals(vehHandles.Ref, null) && IsUnityNativePtrAlive(ptr) && IsUnityAlive(vehHandles.Tr))
                    return true;
                vehHandles = null;
                return false;
            }

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_nonUnitSpottablePtrs.Contains(ptr))
            {
                if (_classComponent == IntPtr.Zero || !IsNativePtrAssignableTo(ptr, _classComponent) || !IsUnityNativePtrAlive(ptr))
                    return false;
                if (_classCreature != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classCreature) && TryGetCreatureLifeTotalFast(ptr, out int life) && life <= 0)
                    return false;
                isNonUnitAliveComponent = true;
                return true;
            }

            if (_classSoldier != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classSoldier))
            {
                if (!IsUnityNativePtrAlive(ptr))
                    return false;
                try
                {
                    Soldier sol = new Soldier(ptr);
                    solHandles = GetOrCreateSoldierHandles(sol);
                    if (solHandles != null && IsUnityAlive(solHandles.Tr) && !IsSoldierNonCombatantOrSurrendered(sol, solHandles))
                        return true;
                }
                catch { }
                solHandles = null;
                return false;
            }

            if (_classVehicle != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classVehicle))
            {
                if (!IsUnityNativePtrAlive(ptr))
                    return false;
                try
                {
                    Vehicle veh = new Vehicle(ptr);
                    vehHandles = GetOrCreateVehicleHandles(veh);
                    if (vehHandles != null && IsUnityAlive(vehHandles.Tr))
                        return true;
                }
                catch { }
                vehHandles = null;
                return false;
            }

            if (_classComponent != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classComponent))
            {
                if (!IsUnityNativePtrAlive(ptr))
                    return false;
                if (_classCreature != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classCreature))
                {
                    if (TryGetCreatureLifeTotalFast(ptr, out int life) && life <= 0)
                        return false;
                }
                if (_nonUnitSpottablePtrs.Count > 128)
                    _nonUnitSpottablePtrs.Clear();
                _nonUnitSpottablePtrs.Add(ptr);
                isNonUnitAliveComponent = true;
                return true;
            }

            return false;
        }

        public static bool TryResolveSpottableFast(
            Spottable s,
            out SoldierFastHandles solHandles,
            out VehicleFastHandles vehHandles)
        {
            solHandles = null;
            vehHandles = null;
            if (ReferenceEquals(s, null))
                return false;

            IntPtr ptr = s.Pointer;
            if (ptr == IntPtr.Zero)
                return false;

            if (TryResolveSpottableByPtr(ptr, out solHandles, out vehHandles, out bool isNonUnitAlive))
                return true;

            if (_nonUnitSpottablePtrs.Contains(ptr))
            {
                if (_classComponent != IntPtr.Zero)
                    return isNonUnitAlive;
                try
                {
                    Component comp = s.TryCast<Component>();
                    return !ReferenceEquals(comp, null) && IsUnityAlive(comp) && IsUnityAlive(comp.transform);
                }
                catch
                {
                    return false;
                }
            }

            if (_classSoldier != IntPtr.Zero && _classVehicle != IntPtr.Zero && _classComponent != IntPtr.Zero)
                return false;

            try
            {
                Soldier sol = s.TryCast<Soldier>();
                if (!ReferenceEquals(sol, null) && IsUnityAlive(sol))
                {
                    solHandles = GetOrCreateSoldierHandles(sol);
                    if (solHandles != null && IsUnityAlive(solHandles.Tr) && !IsSoldierNonCombatantOrSurrendered(sol, solHandles))
                        return true;
                    solHandles = null;
                    return false;
                }

                Vehicle veh = s.TryCast<Vehicle>();
                if (!ReferenceEquals(veh, null) && IsUnityAlive(veh))
                {
                    vehHandles = GetOrCreateVehicleHandles(veh);
                    if (vehHandles != null && IsUnityAlive(vehHandles.Tr))
                        return true;
                    vehHandles = null;
                    return false;
                }

                Component comp = s.TryCast<Component>();
                if (ReferenceEquals(comp, null) || !IsUnityAlive(comp) || !IsUnityAlive(comp.transform))
                    return false;

                Creature c = s.TryCast<Creature>();
                if (!ReferenceEquals(c, null) && !IsAliveFast(c))
                    return false;

                if (_nonUnitSpottablePtrs.Count > 128)
                    _nonUnitSpottablePtrs.Clear();
                _nonUnitSpottablePtrs.Add(ptr);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void PruneFastHandleCaches(HashSet<IntPtr> activeSoldierPtrs, HashSet<IntPtr> activeVehiclePtrs)
        {
            if (activeSoldierPtrs != null && _soldierHandlesByPtr.Count > 0)
            {
                _sharedPruneBuffer.Clear();
                foreach (var kvp in _soldierHandlesByPtr)
                {
                    if (!activeSoldierPtrs.Contains(kvp.Key))
                    {
                        _sharedPruneBuffer.Add(kvp.Key);
                        if (kvp.Value.AiPtr != IntPtr.Zero)
                            _soldierHandlesByAiPtr.Remove(kvp.Value.AiPtr);
                    }
                }
                for (int i = 0; i < _sharedPruneBuffer.Count; i++)
                    _soldierHandlesByPtr.Remove(_sharedPruneBuffer[i]);
                _sharedPruneBuffer.Clear();
            }

            if (activeVehiclePtrs != null && _vehicleHandlesByPtr.Count > 0)
            {
                _sharedPruneBuffer.Clear();
                foreach (var kvp in _vehicleHandlesByPtr)
                {
                    if (!activeVehiclePtrs.Contains(kvp.Key))
                    {
                        _sharedPruneBuffer.Add(kvp.Key);
                        if (kvp.Value.AiVehPtr != IntPtr.Zero)
                            _vehicleHandlesByAiVehPtr.Remove(kvp.Value.AiVehPtr);
                        if (kvp.Value.AiPlanePtr != IntPtr.Zero)
                            _vehicleHandlesByAiPlanePtr.Remove(kvp.Value.AiPlanePtr);
                    }
                }
                for (int i = 0; i < _sharedPruneBuffer.Count; i++)
                    _vehicleHandlesByPtr.Remove(_sharedPruneBuffer[i]);
                _sharedPruneBuffer.Clear();
            }

            if (_nonSoldierCreaturePtrs.Count > 128)
                _nonSoldierCreaturePtrs.Clear();
            if (_nonUnitSpottablePtrs.Count > 128)
                _nonUnitSpottablePtrs.Clear();
        }

        /// <summary>
        /// Returns true only when <paramref name="s"/> is a living, non-incapacitated prisoner who has
        /// genuinely surrendered (not a downed <c>IsInjured</c> casualty or a retreating soldier in their
        /// 3-second <see cref="Soldier.OnRetreat"/> despawn window).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsTrueSurrenderedPrisoner(Soldier s, SoldierFastHandles h = null)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero || !s.IsAlive || s.IsInjured || s.IsDead || !s.HasSurrended())
                return false;

            if (h == null)
                _soldierHandlesByPtr.TryGetValue(s.Pointer, out h);

            return h == null || !h.IsRetreatDespawning;
        }

        public static void FlushExpiredRetreatDespawningSoldiers(float now)
        {
            if (_soldierHandlesByPtr.Count == 0)
                return;

            foreach (var kvp in _soldierHandlesByPtr)
            {
                SoldierFastHandles h = kvp.Value;
                if (h == null || !h.IsRetreatDespawning || h.RetreatDespawnForceCleanupAt <= 0f || now < h.RetreatDespawnForceCleanupAt)
                    continue;

                Soldier s = h.Ref;
                if (now > h.RetreatDespawnForceCleanupAt + 2.0f &&
                    now >= h.NextAnomalyAlertTime &&
                    !ReferenceEquals(s, null) &&
                    s != null)
                {
                    h.NextAnomalyAlertTime = now + 5.0f;
                    AnomalyRetreatStallCount++;
                    BotActionTrace.RecordEvent(s, BotTraceEventKind.AnomalyAlert, "retreat_despawn_stalled", now - h.RetreatDespawnForceCleanupAt);
                }

                h.RetreatDespawnForceCleanupAt = now + 2.0f;
                if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero || IsAnyHumanPlayerSoldier(s) || !IsLocallyOwnedSoldier(s))
                    continue;

                GameObject go = s.gameObject;
                if (go == null)
                    continue;

                if (s.joinedSquad != null)
                    s.joinedSquad.Leave(s, true);

                ResourcesManager.CleanupNow(go);
            }
        }

        public static Vehicle GetCachedTurretVehicle(Turret turret)
        {
            if (turret == null || turret.Pointer == IntPtr.Zero)
                return null;

            IntPtr ptr = turret.Pointer;
            if (_turretVehicleCache.TryGetValue(ptr, out Vehicle cachedVeh))
            {
                if (cachedVeh != null && cachedVeh.Pointer != IntPtr.Zero)
                    return cachedVeh;
            }

            Vehicle resolved = turret.GetComponentInParent<Vehicle>();
            _turretVehicleCache[ptr] = resolved;
            return resolved;
        }

        public static TurretFastTraits GetCachedTurretTraits(Turret turret)
        {
            if (ReferenceEquals(turret, null) || turret == null || turret.Pointer == IntPtr.Zero)
                return default;

            IntPtr ptr = turret.Pointer;
            if (_turretTraitsCache.TryGetValue(ptr, out TurretFastTraits traits))
            {
                if (traits.RootVehicle == null || traits.RootVehicle.Pointer != IntPtr.Zero)
                    return traits;
            }

            Vehicle rootVeh = GetCachedTurretVehicle(turret);
            VehicleFastHandles vh = rootVeh != null ? GetOrCreateVehicleHandles(rootVeh) : null;
            Seats seat = null;
            try { seat = turret.GetSeat(); } catch { }

            bool can360 = false;
            float yawBondDeg = 180.0f;
            bool isSecondary = false;
            try
            {
                can360 = turret.CanShoot360;
                int rawBond = turret.yAxisBond;
                yawBondDeg = can360 ? 180.0f : Mathf.Clamp(rawBond > 0 ? (float)rawBond : 25.0f, 10.0f, 179.0f);
                if (rootVeh != null)
                {
                    Turret mainTurret = rootVeh.GetMainTurret(false);
                    isSecondary = mainTurret != null && mainTurret.Pointer != ptr;
                }
            }
            catch { }

            bool isSpa = vh != null &&
                         !ReferenceEquals(vh.Wheeled, null) &&
                         vh.Wheeled.aiType == VehicleWithWheels.WheeledVehicleAi.selfPropelledArtillery;

            traits = new TurretFastTraits
            {
                RootVehicle = rootVeh,
                VehHandles = vh,
                IsCommanderTurret = _classTurretCommander != IntPtr.Zero
                    ? IsNativePtrAssignableTo(ptr, _classTurretCommander)
                    : !ReferenceEquals(turret.TryCast<TurretCommander>(), null),
                IsExposedCrewSeat = seat != null && seat.showUnitSet,
                IsAA = turret.isAA,
                IsIndirectOrArty = VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(turret.IsUpIndirectFire(), isSpa),
                CanShoot360 = can360,
                IsSecondaryTurret = isSecondary,
                YawBondDeg = yawBondDeg,
                AimFov = turret.GetAimingFOV()
            };

            _turretTraitsCache[ptr] = traits;
            return traits;
        }

        /// <summary>
        /// Reads the turret's currently selected weapon/ammo slot (<see cref="TurretWeapon"/> + <see cref="BulletData"/>)
        /// instead of <see cref="Turret.GetCaliber"/> (which always reads <c>weapons[0].ammos[0]</c>).
        /// </summary>
        internal static bool TryGetSelectedTurretAmmoTraits(
            Turret turret,
            out float caliberMm,
            out bool isExplosive,
            out float explosionRadius)
        {
            return TryGetSelectedTurretAmmoTraits(turret, out caliberMm, out isExplosive, out explosionRadius, out _);
        }

        internal static bool TryGetSelectedTurretAmmoTraits(
            Turret turret,
            out float caliberMm,
            out bool isExplosive,
            out float explosionRadius,
            out bool isSmoke)
        {
            caliberMm = 0f;
            isExplosive = false;
            explosionRadius = 0f;
            isSmoke = false;
            if (ReferenceEquals(turret, null) || turret == null || turret.Pointer == IntPtr.Zero)
                return false;

            try
            {
                TurretGun tg = IsTurretGunPtr(turret.Pointer)
                    ? Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<TurretGun>(turret.Pointer)
                    : turret.TryCast<TurretGun>();
                if (!ReferenceEquals(tg, null) && tg != null && tg.Pointer != IntPtr.Zero)
                {
                    TurretWeapon selW = tg.selectedWeapon;
                    BulletData bd = selW != null ? (selW.GetBulletDataFor(tg.selectedAmmo_id) ?? selW.BulletData) : null;
                    if (bd != null)
                    {
                        caliberMm = bd.caliber;
                        explosionRadius = bd.explosion_radius;
                        isSmoke = bd.shellType == ShellType.Smoke || bd.IsSmoke();
                        isExplosive = !isSmoke && (bd.IsHe() || bd.IsFlak());
                        return true;
                    }
                }
            }
            catch { }

            try { caliberMm = turret.GetCaliber(); } catch { caliberMm = 0f; }
            isSmoke = false;
            isExplosive = caliberMm >= 20.0f;
            return false;
        }

        /// <summary>
        /// Evaluates (throttled to 0.55s per vehicle) whether an enclosed vehicle/tank currently has an alive
        /// Commander cupola/periscope observer, an unbuttoned/open-top crewman, or friendly infantry within 18.5m
        /// capable of calling out flank targets over the intercom / tank-infantry phone.
        /// </summary>
        public static void GetCachedVehicleSpotterStatus(
            VehicleFastHandles vh,
            string myFaction,
            float now,
            out bool hasAliveCommanderOrExposedSpotter,
            out bool hasCloseFriendlyEscort)
        {
            hasAliveCommanderOrExposedSpotter = false;
            hasCloseFriendlyEscort = false;
            if (vh == null || vh.Ref == null || vh.Tr == null)
                return;

            if (now < vh.NextSpotterCheckTime)
            {
                hasAliveCommanderOrExposedSpotter = vh.CachedHasAliveCommanderOrExposedSpotter;
                hasCloseFriendlyEscort = vh.CachedHasCloseFriendlyEscort;
                return;
            }

            vh.NextSpotterCheckTime = now + 0.55f;
            Vehicle veh = vh.Ref;

            try
            {
                var seats = veh.seats;
                if (seats != null)
                {
                    int sLen = seats.Length;
                    if (!vh.CommanderSeatChecked)
                    {
                        vh.CommanderSeatChecked = true;
                        vh.CommanderSeatIndex = -1;
                        for (int i = 0; i < sLen; i++)
                        {
                            Seats s = seats[i];
                            if (s != null && s.connectedTurret != null && s.connectedTurret.TryCast<TurretCommander>() != null)
                            {
                                vh.CommanderSeatIndex = i;
                                vh.HasDedicatedCommanderTurret = true;
                                break;
                            }
                        }
                    }

                    if (vh.CommanderSeatIndex >= 0 && vh.CommanderSeatIndex < sLen)
                    {
                        Seats cmdSeat = seats[vh.CommanderSeatIndex];
                        if (cmdSeat != null && cmdSeat.unitSet != null && cmdSeat.unitSet.IsAlive)
                            hasAliveCommanderOrExposedSpotter = true;
                    }

                    if (!hasAliveCommanderOrExposedSpotter)
                    {
                        for (int i = 0; i < sLen; i++)
                        {
                            Seats s = seats[i];
                            if (s == null || s.unitSet == null || !s.unitSet.IsAlive)
                                continue;

                            // Exposed open-top / pintle gunner / unbuttoned passenger or dedicated periscope observer seat (non-driver, non-main-gunner)
                            if (s.showUnitSet || (!IsDriverSeatIndex(veh, i) && !s.hasTurret && s.HasPeriscope()))
                            {
                                hasAliveCommanderOrExposedSpotter = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(myFaction))
            {
                EnsureWorldSnapshot();
                Vector3 vPos = vh.Tr.position;
                var squads = WorldSquads;
                int sqCount = WorldSquadCount;
                for (int i = 0; i < sqCount; i++)
                {
                    ref SquadSnapshot sqSnap = ref squads[i];
                    if (sqSnap.UnitCount == 0 || sqSnap.RefOnPlane || sqSnap.LeaderOnVehicle || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;
                    if (!AreSameSideFactions(myFaction, sqSnap.Faction))
                        continue;

                    if ((sqSnap.RefPos - vPos).sqrMagnitude <= 18.5f * 18.5f)
                    {
                        hasCloseFriendlyEscort = true;
                        break;
                    }
                }
            }

            vh.CachedHasAliveCommanderOrExposedSpotter = hasAliveCommanderOrExposedSpotter;
            vh.CachedHasCloseFriendlyEscort = hasCloseFriendlyEscort;
        }

    }
}
