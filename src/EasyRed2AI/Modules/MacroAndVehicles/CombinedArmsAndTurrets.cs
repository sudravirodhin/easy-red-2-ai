using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        // =====================================================================
        // PHASE 3: Macro Objective Director, Static Gun Staffing, Smart APC
        // Dismounting & Tank Standoff / Reverse Discipline
        // =====================================================================
        private static float _nextMacroDirectorTime;
        internal static readonly Dictionary<IntPtr, IntPtr> _garrisonAssignedObjectiveBySquad = new Dictionary<IntPtr, IntPtr>(64);
        internal static readonly Dictionary<IntPtr, float> _assignedEmplacementUntil = new Dictionary<IntPtr, float>(128);
        internal static readonly Dictionary<IntPtr, IntPtr> _assignedEmplacementVehicle = new Dictionary<IntPtr, IntPtr>(128);
        private static float _nextGroundedCrewRetreatCheckTime;
        public static int CombinedArmsPriorityAssistsCount;
        public static int KamikazeDivesTriggeredCount;
        public static int TankRockUnsticksCount;
        public static int SmartAmmoSwitchesCount;

        internal static readonly Dictionary<IntPtr, TurretAI> _turretAiByTurretPtr = new Dictionary<IntPtr, TurretAI>(64);
        private static readonly Dictionary<IntPtr, bool> _lastTurretTargetWasVehicle = new Dictionary<IntPtr, bool>(64);

        private struct ActiveRadioSupportInfo
        {
            public string Faction;
            public Vector3 Position;
            public RadioRequest RequestType;
            public Squad SourceSquad;
        }

        private struct KnownEnemyCluster
        {
            public string Faction;
            public Vector3 Position;
            public float BasePriority;
            public bool IsMarkedOrPinPoint;
            public bool IsHalfMarked;
            public bool NearRadioRequest;
            public bool IsEngagingFriendlies;
            public Spottable VehicleTarget;
            public Spottable PrimarySoldier;
            public Spottable SecondarySoldier;
        }

        private struct AirborneAircraftInfo
        {
            public string Faction;
            public VehiclePlane Plane;
            public Spottable Spottable;
            public Vector3 Position;
            public bool IsBomber;
        }

        private struct ActiveGroundVehicleInfo
        {
            public IntPtr VehPtr;
            public Vehicle Veh;
            public Spottable Spottable;
            public string Faction;
            public Vector3 Position;
            public Vector3 Forward;
            public Vector3 TargetDest;
            public float HalfWidth;
            public float HalfLength;
            public float SpeedMs;
            public bool IsTank;
            public bool IsCombatArmored;
            public bool HasMainTurret;
            public bool IsPlayerInsideOrDriving;
            public bool IsStoppedOrShooting;
        }

        private static float _nextCombinedArmsIntelRefreshTime;
        private static int _emplacementScanCursor;
        private static readonly HashSet<IntPtr> _seenRepairStationPtrs = new HashSet<IntPtr>(8);
        private static readonly List<ActiveRadioSupportInfo> _activeRadioRequests = new List<ActiveRadioSupportInfo>(16);
        private static readonly List<KnownEnemyCluster> _knownEnemyClusters = new List<KnownEnemyCluster>(32);
        private static readonly List<AirborneAircraftInfo> _airborneAircraft = new List<AirborneAircraftInfo>(16);
        private static readonly List<ActiveGroundVehicleInfo> _activeGroundVehicles = new List<ActiveGroundVehicleInfo>(24);
        private static readonly HashSet<IntPtr> _seenGroundVehiclePtrs = new HashSet<IntPtr>(24);
        internal static readonly Dictionary<IntPtr, Vector3> _claimedVehicleDestinations = new Dictionary<IntPtr, Vector3>(24);
        private static readonly List<IntPtr> _reusableExpiredEmplacementBots = new List<IntPtr>(16);
        private static readonly Spottable[] _mgSweepCandBuf = new Spottable[4];
        private static readonly float[] _mgSweepAngleBuf = new float[4];

        public static void ClearCombinedArmsCaches()
        {
            _activeRadioRequests.Clear();
            _knownEnemyClusters.Clear();
            _airborneAircraft.Clear();
            _activeGroundVehicles.Clear();
            _seenGroundVehiclePtrs.Clear();
            _claimedVehicleDestinations.Clear();
            _reusableExpiredEmplacementBots.Clear();
            Array.Clear(_mgSweepCandBuf, 0, _mgSweepCandBuf.Length);
            _activeRepairStations.Clear();
            _seenRepairStationPtrs.Clear();
            _squadOrderedToVehicle.Clear();
            _unreachableEmplacementUntil.Clear();
            _currentDirectorBattleData = null;
            _emplacementScanCursor = 0;
            ResetSpawnerReservations();
            _nextGroundedCrewRetreatCheckTime = 0f;
            _turretAiByTurretPtr.Clear();
            _lastTurretTargetWasVehicle.Clear();
            _nextCombinedArmsIntelRefreshTime = 0f;
            _nextMacroDirectorTime = 0f;
            _macroDirectorStarvedSince = 0f;
            _lastFastObjCheckTime = 0f;
            _lastFastPhasePtr = IntPtr.Zero;
            _lastFastObjStateHash = 0;
            _lastSecuredTaskPtrs.Clear();
            _objectiveLostToInvaderAt.Clear();
            _reusableOnFlagNoRadioSquads.Clear();
            _reusableEmptySquadList.Clear();
            _garrisonAssignedObjectiveBySquad.Clear();
            _assignedEmplacementUntil.Clear();
            _assignedEmplacementVehicle.Clear();
            _squadTaskCommittedUntil.Clear();
            _nextSquadAttritionPivotTime.Clear();
            _pendingMacroSquadOrders.Clear();
            _lastObservedBattlePhasePtr = IntPtr.Zero;
            _lastObservedObjectiveSetHash = 0;
            _objectiveAttrition.Clear();
            _squadObjectiveLossTrackers.Clear();
            _nextTurretFFCheckTime.Clear();
            _turretFFBlockedUntil.Clear();
            _pendingTurretIntercom.Clear();
            _turretSightReaction.Clear();
            _planeAttackReaction.Clear();
            _cachedVehicleSolidColliders.Clear();
            _ignoredFriendlyVehicleCollisions.Clear();
            _ignoredFriendlyCollisionPairs.Clear();
            _nextIgnoredVehicleCollisionSweepTime = 0f;
            _pendingPlayerHqOrder = default;
            _nextPlayerHqOrderAllowedTime = 0f;
            _nextPlayerHqUrgentAllowedTime = 0f;
            _lastPlayerHqOrderAcceptedUntil = 0f;
            _playerBalkedTaskUntil.Clear();
            _playerBalkedFlankUntil = 0f;
            _playerBalkedFlankPos = Vector3.zero;
            _spawnRescueScatterCounter = 0;
            _minimapMarkerTextByImgPtr.Clear();
            ResetVehicleMarkerSpriteCache();
            _lastUnitMarkerTextComp = null;
            _lastUsedUnitMarkerIndex = -1;
            _insideMiniMapUpdate = false;
            _lastPooledMarker3DEntry = null;
            _squad3DMarkerEntries.Clear();
            _marker3DEntryOwnerByEntryPtr.Clear();
            _marker3DEntryTexts.Clear();
            _activeSquad3DLabels.Clear();
            _pendingStaggeredBailouts.Clear();
            _reusableActiveObjectives.Clear();
            _reusableHeldObjectives.Clear();
            _reusableUnheldObjectives.Clear();
            _reusableSquadsByFaction.Clear();
            _reusablePlayerSquadsByFaction.Clear();
            _reusableActiveFactions.Clear();
            _reusableAllEnemyLeaderPositions.Clear();
            _reusableAssignedGarrisonSquads.Clear();
            _reusableCutoffGarrisonEntries.Clear();
            if (_sortThreatEnemyPositions != null)
            {
                _sortThreatEnemyPositions.Clear();
                _sortThreatEnemyPositions = null;
            }
            _reusableAttritionKeys.Clear();
            _reusableActiveTaskPtrs.Clear();
            _reusableSeenLossSquadPtrs.Clear();
            _reusableDeadLossSquadPtrs.Clear();
            _reusableRetiredGarrisonKeys.Clear();
            _reusablePlayerCandidateObjs.Clear();
        }

        private struct PendingTurretIntercomHandoff
        {
            public Spottable Target;
            public float ReadyTime;
            public float AngleAdj;
        }

        internal struct TurretSightReactionState
        {
            public IntPtr LastTargetPtr;
            public float LastSeenTime;
            public float LockedUntil;
        }

        internal struct PlaneAttackReactionState
        {
            public IntPtr LastTargetPtr;
            public float HoldFireUntil;
            public AIPlane.PlaneAIState LastPlaneState;
            public bool HasObservedState;
            public float LastAdjustedNextUpdateCheck;
            public float NextDiveGroundCheckTime;
            public float DivePrepStartTime;
        }

        private struct IgnoredFriendlyVehicleCollisionEntry
        {
            public CharacterController Controller;
            public Collider VehCollider;
            public long PairKey;
            public float RestoreTime;
        }

        private static readonly Dictionary<IntPtr, PendingTurretIntercomHandoff> _pendingTurretIntercom =
            new Dictionary<IntPtr, PendingTurretIntercomHandoff>(32);
        internal static readonly Dictionary<IntPtr, TurretSightReactionState> _turretSightReaction =
            new Dictionary<IntPtr, TurretSightReactionState>(64);
        internal static readonly Dictionary<IntPtr, PlaneAttackReactionState> _planeAttackReaction =
            new Dictionary<IntPtr, PlaneAttackReactionState>(32);
        private static readonly Dictionary<IntPtr, Collider[]> _cachedVehicleSolidColliders =
            new Dictionary<IntPtr, Collider[]>(32);
        private static readonly List<IgnoredFriendlyVehicleCollisionEntry> _ignoredFriendlyVehicleCollisions =
            new List<IgnoredFriendlyVehicleCollisionEntry>(64);
        private static readonly HashSet<long> _ignoredFriendlyCollisionPairs = new HashSet<long>();
        private static float _nextIgnoredVehicleCollisionSweepTime;
        public static int TankIntercomHandoffsCount;

        private static bool TryRecordCombinedArmsAssist(IntPtr vehPtr, float now)
        {
            if (AiCore.TryGetVehicleHandles(vehPtr, out AiCore.VehicleFastHandles vh))
            {
                if (now < vh.NextCombinedArmsAssistCountTime)
                    return false;
                vh.NextCombinedArmsAssistCountTime = now + 6.0f;
            }
            CombinedArmsPriorityAssistsCount++;
            return VisionConfig.DebugLogging.Value;
        }

        internal static string GetVehicleCrewFaction(Vehicle veh, Turret turret = null)
        {
            if (!AiCore.IsUnityAlive(veh))
                return null;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            float now = AiCore.FastTime;
            if (vh != null &&
                now < vh.NextCrewFactionCheckTime &&
                now >= vh.NextCrewFactionCheckTime - 2.0f &&
                !string.IsNullOrEmpty(vh.LastKnownFaction))
            {
                return vh.LastKnownFaction;
            }

            string resolved = null;

            if (!ReferenceEquals(turret, null) && AiCore.IsUnityAlive(turret))
            {
                Soldier gunner = turret.GetSittedUnit(veh);
                if (AiCore.IsUnityAlive(gunner))
                {
                    string gf = AiCore.GetCachedFaction(gunner);
                    if (!string.IsNullOrEmpty(gf) && gf != "Civilian")
                        resolved = gf;
                }
            }

            // Check seated crew members before falling back to veh.GetVehicleFaction(), because runway-spawned
            // planes and newly boarded vehicles can temporarily report "Civilian" in GetVehicleFaction()!
            if (resolved == null)
            {
                var seats = veh.seats;
                if (seats != null)
                {
                    for (int i = 0; i < seats.Length; i++)
                    {
                        Seats s = seats[i];
                        if (s != null && s.unitSet != null)
                        {
                            string sf = AiCore.GetCachedFaction(s.unitSet);
                            if (!string.IsNullOrEmpty(sf) && sf != "Civilian")
                            {
                                resolved = sf;
                                break;
                            }
                        }
                    }
                }
            }

            if (resolved == null)
            {
                string vf = AiCore.InternFaction(veh.GetVehicleFaction());
                if (!string.IsNullOrEmpty(vf) && vf != "Civilian")
                    resolved = vf;
            }

            if (resolved == null && vh != null && !string.IsNullOrEmpty(vh.LastKnownFaction))
            {
                resolved = vh.LastKnownFaction;
            }

            if (!string.IsNullOrEmpty(resolved) && vh != null)
            {
                vh.LastKnownFaction = resolved;
                vh.NextCrewFactionCheckTime = now + 0.50f;
            }

            return resolved;
        }

        private static void TryRegisterAirborneAircraft(VehiclePlane vp, string pilotFaction)
        {
            if (vp == null || vp.Pointer == IntPtr.Zero || vp.transform == null || !vp.CanFight())
                return;

            // Fix vanilla VehiclePlane.FixedUpdate (0x18085011B) skipping isGrounded updates for remote Co-op client pilots!
            if (VisionConfig.EnableCoopAirborneSpawnFix.Value && !vp.OwnDriverOrVehicle())
            {
                vp.RefreshGrounded();
            }

            if (vp.isGrounded || _airborneAircraft.Count >= 16)
                return;

            string faction = (!string.IsNullOrEmpty(pilotFaction) && pilotFaction != "Civilian")
                ? pilotFaction
                : GetVehicleCrewFaction(vp);
            if (string.IsNullOrEmpty(faction))
                return;

            for (int a = 0; a < _airborneAircraft.Count; a++)
            {
                if (_airborneAircraft[a].Plane != null && _airborneAircraft[a].Plane.Pointer == vp.Pointer)
                    return;
            }

            _airborneAircraft.Add(new AirborneAircraftInfo
            {
                Faction = faction,
                Plane = vp,
                Spottable = vp.Cast<Spottable>(),
                Position = vp.transform.position,
                IsBomber = vp.planeType == PlaneType.Bomber
            });
        }

        [HarmonyPatch(typeof(RepairStation), nameof(RepairStation.Update))]
        public static class RepairStation_Update_Patch
        {
            public static void Prefix(RepairStation __instance)
            {
                if (ReferenceEquals(__instance, null))
                    return;

                IntPtr ptr = __instance.Pointer;
                if (ptr != IntPtr.Zero && _seenRepairStationPtrs.Add(ptr))
                {
                    if (_activeRepairStations.Count < 32)
                        _activeRepairStations.Add(__instance);
                }
            }
        }

        private static void RefreshCombinedArmsIntelIfNeeded()
        {
            float now = AiCore.FastTime;
            if (now < _nextCombinedArmsIntelRefreshTime && _nextCombinedArmsIntelRefreshTime - now <= 5.0f)
                return;

            // Defer non-urgent intel rebuild by 1 frame if SquadLeaderRoutine / WorldSnapshot / MacroDirector already ran this frame
            if (AiCore.IsHeavyWorkFrame() && _nextCombinedArmsIntelRefreshTime > 0f && now < _nextCombinedArmsIntelRefreshTime + 0.60f)
                return;

            AiCore.NotifyDirectorWorkThisFrame();
            long profIntelStart = HitchProfiler.Begin();
            try
            {
            _nextCombinedArmsIntelRefreshTime = now + 1.0f;
            _activeRadioRequests.Clear();
            _knownEnemyClusters.Clear();
            _airborneAircraft.Clear();
            _activeGroundVehicles.Clear();
            _seenGroundVehiclePtrs.Clear();

            // Prune destroyed/deactivated RepairStations (passive registration happens in RepairStation_Update_Patch,
            // avoiding FindObjectsOfType<RepairStation>() mid-combat spikes).
            for (int rIdx = _activeRepairStations.Count - 1; rIdx >= 0; rIdx--)
            {
                RepairStation st = _activeRepairStations[rIdx];
                if (!AiCore.FastActiveAndEnabled(st))
                {
                    if (!ReferenceEquals(st, null) && st.Pointer != IntPtr.Zero)
                        _seenRepairStationPtrs.Remove(st.Pointer);
                    _activeRepairStations.RemoveAt(rIdx);
                }
            }

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            int solCount = AiCore.WorldSoldierCount;
            if (sqCount == 0 && solCount == 0)
                return;

            var squads = AiCore.WorldSquads;
            var soldiers = AiCore.WorldSoldiers;
            int hullObbScansThisRefresh = 0;

            // Pass 0: Scan all mounted soldiers in WorldSoldiers for airborne aircraft AND active movable ground vehicles
            for (int i = 0; i < solCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                if (!sSnap.IsOnVehicle || sSnap.Ptr == IntPtr.Zero)
                    continue;

                Soldier sRef = sSnap.Ref;
                if (!AiCore.IsUnityAlive(sRef))
                    continue;

                Vehicle v = sRef.GetCurrentVehicle();
                if (!AiCore.IsUnityAlive(v))
                    continue;

                if (v.IsAirVehicle())
                {
                    VehiclePlane vp = v.TryCast<VehiclePlane>();
                    if (AiCore.IsUnityAlive(vp))
                        TryRegisterAirborneAircraft(vp, sSnap.Faction);
                }
                else if (!v.IsDisabled() &&
                         !v.IsCoverDestroyed() &&
                         _seenGroundVehiclePtrs.Add(v.Pointer) &&
                         _activeGroundVehicles.Count < 24)
                {
                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
                    Transform vTr = (vh != null && AiCore.IsUnityAlive(vh.Tr)) ? vh.Tr : v.transform;
                    if (!AiCore.IsUnityAlive(vTr))
                        continue;

                    MovableVehicle mv = v.TryCast<MovableVehicle>();
                    if (AiCore.IsUnityAlive(mv))
                    {
                        string vf = (!string.IsNullOrEmpty(sSnap.Faction) && sSnap.Faction != "Civilian")
                            ? sSnap.Faction
                            : GetVehicleCrewFaction(v);
                        if (!string.IsNullOrEmpty(vf))
                        {
                            vTr.GetPositionAndRotation(out Vector3 vPos, out Quaternion vRot);
                            Vector3 vFwd = AiCore.QuaternionForward(in vRot);
                            vFwd.y = 0f;
                            vFwd = AiCore.VecSqrMag(in vFwd) > 0.001f ? AiCore.VecNorm(in vFwd) : AiCore.VecForward;
                            float extX;
                            float extY;
                            if (vh != null && vh.HasCachedExtents)
                            {
                                extX = vh.CachedExtents.x;
                                extY = vh.CachedExtents.y;
                            }
                            else if (hullObbScansThisRefresh < 2)
                            {
                                hullObbScansThisRefresh++;
                                Vector2 ext = GetCachedVehicleHalfExtents(v);
                                extX = ext.x;
                                extY = ext.y;
                            }
                            else
                            {
                                extX = 1.55f;
                                extY = 2.85f;
                            }
                            float spd = AiCore.Abs(mv.GetCurrentSpeed());
                            IntPtr vPtr = v.Pointer;
                            Vector3 tDest = _claimedVehicleDestinations.TryGetValue(vPtr, out Vector3 cd) ? cd : vPos;
                            bool isTank = !ReferenceEquals(v.TryCast<VehicleTank>(), null);
                            bool hasMainTurret = AiCore.IsUnityAlive(v.GetMainTurret(false));
                            bool isCombatArmored = v.CanFight() && (isTank || (!v.IsTransportVehicle() && GetVehicleMaxHullArmorMm(v) >= 12.0f));
                            Spottable vSpot = AiCore.GetCachedSpottable(vh) ?? v.Cast<Spottable>();

                            _activeGroundVehicles.Add(new ActiveGroundVehicleInfo
                            {
                                VehPtr = vPtr,
                                Veh = v,
                                Spottable = vSpot,
                                Faction = vf,
                                Position = vPos,
                                Forward = vFwd,
                                TargetDest = tDest,
                                HalfWidth = extX,
                                HalfLength = extY,
                                SpeedMs = spd,
                                IsTank = isTank,
                                IsCombatArmored = isCombatArmored,
                                HasMainTurret = hasMainTurret,
                                IsPlayerInsideOrDriving = AiCore.IsAnyHumanPlayerInsideVehicle(v) || AiCore.IsAnyHumanPlayerDriving(v),
                                IsStoppedOrShooting = spd < 1.15f
                            });
                        }
                    }
                }
            }

            AiCore.PruneDict(_claimedVehicleDestinations, _seenGroundVehiclePtrs);

            // Pass 1: Collect active confirmed offensive radio support requests
            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                if (!sqSnap.LeaderIsAlive || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                Squad sq = sqSnap.Ref;
                if (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero && sq.RadioRequestActiveAndConfirmed())
                {
                    RadioRequest reqType = sq.radioRequest;
                    if (reqType == RadioRequest.tankSupport ||
                        sq.RadioRequestIsExplosiveArtillery ||
                        reqType == RadioRequest.artillerySmoke)
                    {
                        _activeRadioRequests.Add(new ActiveRadioSupportInfo
                        {
                            Faction = sqSnap.Faction,
                            Position = sq.radioRequestPosition,
                            RequestType = reqType,
                            SourceSquad = sq
                        });
                        if (_activeRadioRequests.Count >= 16)
                            break;
                    }
                }
            }

            // Pass 2: Collect KNOWN enemy squads & combat vehicles (Marked, Radio-Requested, or Actively Engaging Friendlies)
            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                Squad sq = sqSnap.Ref;
                Soldier refSoldier = sqSnap.RefSoldier;
                if (ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero || sqSnap.UnitCount == 0 || !AiCore.IsUnityAlive(refSoldier) || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                Vehicle mountedVeh = refSoldier.IsOnVehicle() ? refSoldier.GetCurrentVehicle() : null;
                bool hasMountedVeh = AiCore.IsUnityAlive(mountedVeh);
                if (hasMountedVeh && mountedVeh.IsAirVehicle())
                {
                    VehiclePlane vp = mountedVeh.TryCast<VehiclePlane>();
                    if (AiCore.IsUnityAlive(vp))
                        TryRegisterAirborneAircraft(vp, sqSnap.Faction);
                    continue;
                }

                string sqFaction = sqSnap.Faction;
                Vector3 sqPos = sqSnap.RefPos;

                bool isPinPoint = sq.isMarkedPinPoint;
                bool isMarked = sq.isMarked || isPinPoint;
                bool isHalfMarked = sq.isHalfMarked;
                bool isAware = sqSnap.IsSpottedOrAware;

                bool nearRadio = false;
                RadioRequest matchedRadioType = RadioRequest.waiting;
                for (int r = 0; r < _activeRadioRequests.Count; r++)
                {
                    ActiveRadioSupportInfo req = _activeRadioRequests[r];
                    if (req.RequestType == RadioRequest.artillerySmoke || AiCore.AreSameSideFactions(req.Faction, sqFaction))
                        continue;

                    if (AiCore.VecDistSq(in req.Position, in sqPos) <= 85.0f * 85.0f)
                    {
                        nearRadio = true;
                        matchedRadioType = req.RequestType;
                        break;
                    }
                }

                Soldier primaryFoot = null;
                Vector3 primaryFootPos = sqPos;
                bool hasPrimaryFoot = false;
                int primaryFootRank = 0;
                Soldier secondaryFoot = null;
                bool hasSecondaryFoot = false;
                bool anyUnitSpottedOrFiring = false;
                int aliveCount = sqSnap.UnitCount;
                int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;

                for (int i = sqSnap.UnitStartIndex; i < end; i++)
                {
                    ref AiCore.SoldierSnapshot uSnap = ref soldiers[i];
                    if (uSnap.Ptr == IntPtr.Zero || uSnap.HasSurrendered || uSnap.IsInjured)
                        continue;

                    Soldier u = uSnap.Ref;
                    if (!AiCore.IsUnityAlive(u))
                        continue;

                    bool uFired = VisionPatches.HasFiredRecently(u, uSnap.IsUsingBipod ? 6.5f : 3.5f);
                    if (uSnap.IsSpotted || uFired)
                        anyUnitSpottedOrFiring = true;

                    if (!uSnap.IsOnVehicle)
                    {
                        int rank = 1;
                        if ((uSnap.IsUsingBipod || uSnap.IsMachineGunner || u.hasMg) && uFired)
                            rank = 5;
                        else if (uSnap.IsUsingBipod)
                            rank = 4;
                        else if (u.hasMg || u.isAtUnit || uSnap.IsMachineGunner || uSnap.IsAntiTank)
                            rank = 3;
                        else if (u.m_pose == SoldierPose.Idle || uSnap.IsSpotted || uFired)
                            rank = 2;

                        if (!hasPrimaryFoot)
                        {
                            primaryFoot = u;
                            primaryFootPos = uSnap.Pos;
                            primaryFootRank = rank;
                            hasPrimaryFoot = true;
                        }
                        else if (rank > primaryFootRank)
                        {
                            if (!hasSecondaryFoot && !ReferenceEquals(primaryFoot, null))
                            {
                                secondaryFoot = primaryFoot;
                                hasSecondaryFoot = true;
                            }
                            primaryFoot = u;
                            primaryFootPos = uSnap.Pos;
                            primaryFootRank = rank;
                        }
                        else if (!hasSecondaryFoot)
                        {
                            secondaryFoot = u;
                            hasSecondaryFoot = true;
                        }
                    }
                }

                if (!isMarked && !isHalfMarked && !isAware && !nearRadio && !anyUnitSpottedOrFiring)
                    continue;

                bool hasEnemyGroundVehicle = hasMountedVeh && mountedVeh.CanFight() && !mountedVeh.IsAirVehicle();

                // Tier 3 Radioman Intel Gate: unmarked enemy contacts only reach the Team Combined-Arms Net
                // if a friendly squad/vehicle/aircraft within range is actually connected to the Radio Net!
                if (!isMarked && !isHalfMarked && !nearRadio && !CanBroadcastEnemyContactToTeamNet(sq, sqPos, sqFaction, hasEnemyGroundVehicle))
                    continue;

                float priority = AiCore.Min(aliveCount * 2.5f, 15.0f);
                if (isPinPoint)
                    priority += 55.0f;
                else if (isMarked)
                    priority += 45.0f;
                else if (isHalfMarked)
                    priority += 28.0f;

                if (nearRadio)
                {
                    priority += 50.0f;
                    if (matchedRadioType == RadioRequest.tankSupport || matchedRadioType == RadioRequest.artilleryAPHE)
                        priority += 15.0f;
                }

                if (isAware)
                    priority += 24.0f;
                if (anyUnitSpottedOrFiring)
                    priority += 10.0f;

                Spottable vehSpottable = null;
                if (hasMountedVeh)
                {
                    // Never broadcast an airborne aircraft's pilot Soldier (`refSoldier`) as a ground cluster target!
                    // That caused ground MGs and turrets to assign the pilot's Soldier body directly as CurrentVisibleTarget.
                    if (mountedVeh.IsAirVehicle())
                    {
                        if (!hasPrimaryFoot)
                            continue;
                    }
                    else if (mountedVeh.CanFight())
                    {
                        vehSpottable = mountedVeh.Cast<Spottable>();
                        priority += AiCore.IsUnityAlive(mountedVeh.GetMainTurret(false)) ? 32.0f : 12.0f;
                    }
                }

                Soldier firstSoldier = hasPrimaryFoot ? primaryFoot : (!hasMountedVeh ? refSoldier : null);
                bool hasFirstSoldier = AiCore.IsUnityAlive(firstSoldier);
                Spottable firstSpottable = hasFirstSoldier ? firstSoldier.Cast<Spottable>() : null;
                Spottable secondSpottable = hasSecondaryFoot ? secondaryFoot.Cast<Spottable>() : null;
                Vector3 clusterPos = hasPrimaryFoot ? primaryFootPos : sqPos;

                _knownEnemyClusters.Add(new KnownEnemyCluster
                {
                    Faction = sqFaction,
                    Position = clusterPos,
                    BasePriority = priority,
                    IsMarkedOrPinPoint = isMarked,
                    IsHalfMarked = isHalfMarked,
                    NearRadioRequest = nearRadio,
                    IsEngagingFriendlies = isAware || anyUnitSpottedOrFiring,
                    VehicleTarget = vehSpottable,
                    PrimarySoldier = firstSpottable,
                    SecondarySoldier = secondSpottable
                });

                if (_knownEnemyClusters.Count >= 32)
                    break;
            }
            }
            finally
            {
                HitchProfiler.End(HitchBucket.CombinedArmsIntel, profIntelStart);
            }
        }

        private static float EvaluateExistingTargetPriority(Spottable target, string myFaction, Vector3 originPos, bool hasHeavyGun)
        {
            if (!AiCore.IsValidAliveSpottable(target))
                return -999f;

            Vector3 targetPos = target.GetCenterOfUnit();
            float dist = Vector3.Distance(originPos, targetPos);
            bool isVeh = target.IsWheeledVehicleOrTank();
            bool targetHasMainTurret = false;
            bool targetIsAt = false;
            bool targetIsEmplacedFiringMg = false;
            bool isPinPoint = false;
            bool isMarked = false;
            bool isHalfMarked = false;
            bool isEngagingFriendlies = false;

            if (isVeh)
            {
                Vehicle v = target.TryCast<Vehicle>();
                if (v != null)
                {
                    targetHasMainTurret = AiCore.IsUnityAlive(v.GetMainTurret(false));
                    Squad vSq = v.GetSquadInside();
                    if (vSq != null)
                    {
                        isPinPoint = vSq.isMarkedPinPoint;
                        isMarked = vSq.isMarked;
                        isHalfMarked = vSq.isHalfMarked;
                        isEngagingFriendlies = vSq.IsEnemyAwareOfThisSquad;
                    }
                }
            }
            else
            {
                Soldier s = target.TryCast<Soldier>();
                if (s != null)
                {
                    if (AiCore.TryGetSoldierHandles(s.Pointer, out AiCore.SoldierFastHandles sh) && sh != null)
                    {
                        targetIsAt = sh.Combat.CachedHasUsableAt;
                        targetIsEmplacedFiringMg = AiCore.UsingBipodFast(s) &&
                                                   (s.hasMg || sh.Combat.CachedIsMachineGunner) &&
                                                   VisionPatches.HasFiredRecently(s, 6.5f);
                    }
                    else
                    {
                        targetIsAt = s.isAtUnit;
                    }

                    if (s.joinedSquad != null)
                    {
                        Squad sq = s.joinedSquad;
                        isPinPoint = sq.isMarkedPinPoint;
                        isMarked = sq.isMarked;
                        isHalfMarked = sq.isHalfMarked;
                        isEngagingFriendlies = sq.IsEnemyAwareOfThisSquad;
                    }
                }
            }

            bool nearRadio = false;
            for (int r = 0; r < _activeRadioRequests.Count; r++)
            {
                ActiveRadioSupportInfo req = _activeRadioRequests[r];
                if (req.RequestType != RadioRequest.artillerySmoke &&
                    AiCore.AreSameSideFactions(req.Faction, myFaction) &&
                    (req.Position - targetPos).sqrMagnitude <= 85.0f * 85.0f)
                {
                    nearRadio = true;
                    break;
                }
            }

            return VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(
                distMeters: dist,
                hasHeavyGun: hasHeavyGun,
                isVehicle: isVeh,
                targetHasMainTurret: targetHasMainTurret,
                targetIsAntiTank: targetIsAt,
                targetIsEmplacedFiringMg: targetIsEmplacedFiringMg,
                isPinPoint: isPinPoint,
                isMarked: isMarked,
                isHalfMarked: isHalfMarked,
                nearRadio: nearRadio,
                isEngagingFriendlies: isEngagingFriendlies);
        }

        private static bool CanTurretSeeWithIntercom(TurretAI turretAi, Spottable cand, bool allowBypass)
        {
            if (!allowBypass)
                return turretAi.CanSee(cand);

            VisionPatches.AllowCommanderIntercomFovBypass = true;
            try
            {
                return turretAi.CanSee(cand);
            }
            finally
            {
                VisionPatches.AllowCommanderIntercomFovBypass = false;
            }
        }

        private static bool TrySelectTankMgSweepTarget(
            Turret turret,
            TurretAI turretAi,
            AiCore.VehicleFastHandles vh,
            IntPtr turretPtr,
            string myFaction,
            Vector3 firePos,
            Vector3 curFireDir,
            float bulletSpeed,
            float bulletGrav,
            bool loneButtonedUpArmor,
            bool canBypassGunSlitViaSpotter,
            float now,
            out Spottable chosenTarget,
            out float chosenAngleAdj)
        {
            chosenTarget = null;
            chosenAngleAdj = 0f;
            if (now < vh.NextMgSweepTime)
                return false;

            int sweepCount = 0;
            int clusterCount = _knownEnemyClusters.Count;
            for (int c = 0; c < clusterCount && sweepCount < _mgSweepCandBuf.Length; c++)
            {
                KnownEnemyCluster cluster = _knownEnemyClusters[c];
                if (AiCore.AreSameSideFactions(cluster.Faction, myFaction))
                    continue;

                Spottable cand = AiCore.IsValidAliveSpottable(cluster.PrimarySoldier)
                    ? cluster.PrimarySoldier
                    : cluster.SecondarySoldier;
                if (!AiCore.IsValidAliveSpottable(cand))
                    continue;

                Vector3 candPos = cand.GetCenterOfUnit();
                Vector3 toCand = AiCore.VecSub(in candPos, in firePos);
                float dist = AiCore.VecMag(in toCand);
                if (dist < 10.0f || dist > 220.0f)
                    continue;

                Vector3 dirToCand = AiCore.VecScale(in toCand, 1.0f / dist);
                float lonePeriscopeHalfFov = dist <= 65.0f ? 75.0f : 60.0f;
                if (loneButtonedUpArmor && AiCore.VecAngle(in curFireDir, in dirToCand) > lonePeriscopeHalfFov)
                    continue;

                if (!turret.CanShootInDirection(dirToCand, 1.0f))
                    continue;

                float angleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(dist, bulletSpeed, bulletGrav, out bool canReach);
                if (!canReach || !CanTurretSeeWithIntercom(turretAi, cand, canBypassGunSlitViaSpotter))
                    continue;

                _mgSweepCandBuf[sweepCount] = cand;
                _mgSweepAngleBuf[sweepCount] = angleAdj;
                sweepCount++;
            }

            if (sweepCount < 2)
                return false;

            int nextIdx = VehicleAndTurretPolicy.SelectNextMgSweepClusterIndex(sweepCount, vh.MgSweepCursor);
            if (_mgSweepCandBuf[nextIdx].Pointer == vh.LastMgSweepTargetPtr)
                nextIdx = (nextIdx + 1) % sweepCount;

            vh.MgSweepCursor = nextIdx;
            chosenTarget = _mgSweepCandBuf[nextIdx];
            chosenAngleAdj = _mgSweepAngleBuf[nextIdx];
            vh.LastMgSweepTargetPtr = chosenTarget.Pointer;
            vh.NextMgSweepTime = now + 2.35f + ((AiCore.GetDeterministicHash(turretPtr, nextIdx) & 15) * 0.055f);
            return true;
        }

        private static bool CanTankShellIndoorTargetFacade(Turret turret, Vehicle veh, Spottable target)
        {
            if (turret == null || veh == null || veh.transform == null || !AiCore.IsValidAliveSpottable(target))
                return false;

            if (target.IsWheeledVehicleOrTank() || target.IsAirVehicle())
                return false;

            if (turret.GetCaliber() < 37.0f)
                return false;

            turret.CheckBullets(out bool hasHe, out _, out _, out _);
            if (!hasHe)
                return false;

            Vector3 targetPos = target.GetCenterOfUnit();
            if (!AiCore.HasLowCeilingOverhead(targetPos, 3.8f))
                return false;

            Vector3 firePos = turret.GetFirePos();
            Vector3 toTarget = targetPos - firePos;
            float dist = toTarget.magnitude;
            if (dist < 16.0f || dist > 320.0f)
                return false;

            return !AiCore.RaycastEnvironment(firePos, toTarget / dist, dist - 5.5f, veh.transform.root, out _);
        }

        private struct TurretPrioritizeContext
        {
            public TurretAI TurretAi;
            public Vehicle Veh;
            public Turret Turret;
            public AiCore.TurretFastTraits Traits;
            public Soldier Gunner;
            public bool PlayerInVeh;
            public bool IsAiSecondaryInPlayerVeh;
            public string MyFaction;
            public AiCore.VehicleFastHandles Vh;
            public float Now;
            public Vector3 FirePos;
            public Spottable CurTarget;
            public bool CheckFF;
            public bool IsIndirectOrArty;
            public IntPtr GunnerPtr;
            public IntPtr TurretPtr;
            public bool HasActiveUnderFire;
            public bool IsEnclosedArmorGun;
            public bool HasInternalSpotter;
            public bool HasInfantryEscort;
            public bool HasCommanderCupolaSpot;
            public bool CombinedArms;
            public bool HasHe;
            public bool HasAp;
            public bool HasFire;
            public float Caliber;
            public bool HasHeavyGun;
            public bool CanDamageLightVehicles;
            public float CurScore;
            public float BulletSpeed;
            public float BulletGrav;
            public Vector3 CurFireDir;
            public bool CanBypassGunSlitViaSpotter;
            public bool LoneButtonedUpArmor;
            public Spottable BestCandidate;
            public float BestScore;
            public float BestAngleAdj;
            public IntPtr ActiveUfCandPtr;
        }

        public static void TryPrioritizeKnownTargetForTurret(TurretAI turretAi, Vehicle veh)
        {
            if (!AiCore.IsUnityAlive(turretAi) || !AiCore.IsUnityAlive(veh))
                return;

            Turret turret = AiCore.GetCachedTurretForAi(turretAi);
            if (!AiCore.IsUnityAlive(turret) || !veh.CanFight())
                return;

            AiCore.TurretFastTraits traits = AiCore.GetCachedTurretTraits(turret);
            if (traits.IsCommanderTurret)
                return;

            Soldier gunner = turret.GetSittedUnit(veh);
            if (AiCore.IsUnityAlive(gunner) && AiCore.IsAnyHumanPlayerSoldier(gunner))
                return;

            bool playerInVeh = AiCore.IsAnyHumanPlayerInsideVehicle(veh);
            if (playerInVeh && !AiCore.IsUnityAlive(gunner))
                return;

            bool isAiSecondaryInPlayerVeh = playerInVeh &&
                                            AiCore.IsUnityAlive(gunner) &&
                                            !traits.IsCommanderTurret &&
                                            (traits.IsSecondaryTurret || !traits.CanShoot360);

            string myFaction = GetVehicleCrewFaction(veh, turret);
            if (string.IsNullOrEmpty(myFaction))
                return;

            AiCore.VehicleFastHandles vh = traits.VehHandles ?? AiCore.GetOrCreateVehicleHandles(veh);
            float now = AiCore.FastTime;
            Vector3 firePos = turret.GetFirePos();
            IntPtr curTargetPtr = AiCore.GetRawTurretVisibleTargetPtr(turretAi);
            Spottable curTarget = curTargetPtr != IntPtr.Zero ? AiCore.GetCachedSpottableByPtr(curTargetPtr) : null;

            var ctx = new TurretPrioritizeContext
            {
                TurretAi = turretAi,
                Veh = veh,
                Turret = turret,
                Traits = traits,
                Gunner = gunner,
                PlayerInVeh = playerInVeh,
                IsAiSecondaryInPlayerVeh = isAiSecondaryInPlayerVeh,
                MyFaction = myFaction,
                Vh = vh,
                Now = now,
                FirePos = firePos,
                CurTarget = curTarget,
                CheckFF = VisionConfig.FriendlyFireConeDegrees.Value > 0.1f,
                IsIndirectOrArty = traits.IsIndirectOrArty,
                GunnerPtr = gunner != null ? gunner.Pointer : IntPtr.Zero,
                TurretPtr = turret.Pointer
            };

            if (TryHandleAirOrPendingTurretHandoff(ref ctx))
                return;

            ctx.HasCommanderCupolaSpot = !playerInVeh &&
                                         vh != null &&
                                         vh.CommanderSpottedTarget != null &&
                                         (now - vh.CommanderSpotTime) <= 4.2f &&
                                         AiCore.IsValidAliveSpottable(vh.CommanderSpottedTarget);

            ctx.CombinedArms = ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport);
            if (!ctx.CombinedArms && !ctx.HasCommanderCupolaSpot && !ctx.HasActiveUnderFire)
                return;

            if ((!playerInVeh || isAiSecondaryInPlayerVeh) && ctx.CombinedArms)
                RefreshCombinedArmsIntelIfNeeded();

            turret.CheckBullets(out ctx.HasHe, out ctx.HasAp, out ctx.HasFire, out _);
            ctx.Caliber = turret.GetCaliber();
            ctx.HasHeavyGun = ctx.HasHe || ctx.HasAp || ctx.Caliber >= 20.0f;
            ctx.CanDamageLightVehicles = ctx.HasHeavyGun || ctx.HasFire || ctx.Caliber >= 12.0f;

            ctx.CurScore = ctx.CurTarget != null
                ? EvaluateExistingTargetPriority(ctx.CurTarget, myFaction, firePos, ctx.HasHeavyGun)
                : -999f;

            ctx.BulletSpeed = turret.GetBulletSpeed();
            ctx.BulletGrav = turret.GetBulletGravity();
            ctx.CurFireDir = turret.GetFireDir();
            ctx.CanBypassGunSlitViaSpotter = ctx.IsEnclosedArmorGun && (ctx.HasInternalSpotter || ctx.HasInfantryEscort);
            ctx.LoneButtonedUpArmor = ctx.IsEnclosedArmorGun && !ctx.HasInternalSpotter && !ctx.HasInfantryEscort;

            ctx.BestCandidate = null;
            ctx.BestScore = ctx.CurScore + 18.0f;
            ctx.BestAngleAdj = 0f;
            ctx.ActiveUfCandPtr = IntPtr.Zero;

            if (ScanTurretUnderFireAndCommanderSpots(ref ctx))
                return;

            ScanTurretClusterAndCloseThreats(ref ctx);
            ApplyTurretCandidateOrRadioRequest(ref ctx);
        }

        private static bool TryHandleAirOrPendingTurretHandoff(ref TurretPrioritizeContext ctx)
        {
            TurretAI turretAi = ctx.TurretAi;
            Vehicle veh = ctx.Veh;
            Turret turret = ctx.Turret;
            AiCore.TurretFastTraits traits = ctx.Traits;
            bool playerInVeh = ctx.PlayerInVeh;
            string myFaction = ctx.MyFaction;
            AiCore.VehicleFastHandles vh = ctx.Vh;
            float now = ctx.Now;
            Vector3 firePos = ctx.FirePos;
            bool checkFF = ctx.CheckFF;
            bool isIndirectOrArty = ctx.IsIndirectOrArty;
            IntPtr gunnerPtr = ctx.GunnerPtr;
            IntPtr turretPtr = ctx.TurretPtr;

            // Air Vehicle Defensive Gunners (Tail/Waist/Dorsal): return fire on attacking planes or AA shooters
            if (veh.IsAirVehicle())
            {
                if (vh != null &&
                    now < vh.UnderFireUntil &&
                    AiCore.IsValidAliveSpottable(vh.UnderFireAttacker))
                {
                    Spottable ufAirAtk = vh.UnderFireAttacker;
                    bool shouldSwitch = ReferenceEquals(ctx.CurTarget, null) ||
                                        !AiCore.IsValidAliveSpottable(ctx.CurTarget) ||
                                        (!ctx.CurTarget.IsAirVehicle() && ufAirAtk.IsAirVehicle());
                    if (shouldSwitch)
                    {
                        Vector3 ufPos = ufAirAtk.GetCenterOfUnit();
                        Vector3 toUf = AiCore.VecSub(in ufPos, in firePos);
                        float ufDist = AiCore.VecMag(in toUf);
                        if (ufDist >= 8.0f &&
                            ufDist <= 1150.0f &&
                            turret.CanShootInDirection(AiCore.VecScale(in toUf, 1.0f / ufDist), 1.0f))
                        {
                            float ufAirAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(
                                ufDist, turret.GetBulletSpeed(), turret.GetBulletGravity(), out bool ufAirReach);
                            if (ufAirReach)
                            {
                                bool airCanSee;
                                VisionPatches.AllowCommanderIntercomFovBypass = true;
                                try
                                {
                                    airCanSee = turretAi.CanSee(ufAirAtk);
                                }
                                finally
                                {
                                    VisionPatches.AllowCommanderIntercomFovBypass = false;
                                }

                                if (airCanSee)
                                {
                                    turretAi.CurrentVisibleTarget = ufAirAtk;
                                    turretAi.supportedSquad = null;
                                    turretAi.targetAngleAdjust = ufAirAngleAdj;
                                    turretAi.targetInWeaponRange = true;
                                    turret.SelectBestAmmo(ufAirAtk);
                                }
                            }
                        }
                    }
                }
                return true;
            }

            // 1. Sanitize danger-close indirect/artillery targets & radio support requests before vanilla fires into friendlies!
            if (!playerInVeh && checkFF && isIndirectOrArty)
            {
                if (ctx.CurTarget != null && AiCore.IsValidAliveSpottable(ctx.CurTarget) && !ctx.CurTarget.IsAirVehicle())
                {
                    if (AiCore.IsIndirectFireImpactDangerClose(myFaction, ctx.CurTarget.GetCenterOfUnit(), gunnerPtr, 40.0f, 48.0f))
                    {
                        turretAi.CurrentVisibleTarget = null;
                        ctx.CurTarget = null;
                        FriendlyFirePrevented++;
                    }
                }

                bool isSmokeReq = turretAi.supportedSquad != null &&
                                  turretAi.supportedSquad.radioRequest == RadioRequest.artillerySmoke;
                if (turretAi.HasRadioSupportRequest &&
                    !isSmokeReq &&
                    AiCore.IsIndirectFireImpactDangerClose(myFaction, turretAi.RadioRequestTargetPosition, gunnerPtr, 40.0f, 48.0f))
                {
                    turretAi.supportedSquad = null;
                    FriendlyFirePrevented++;
                }
            }

            ctx.HasActiveUnderFire = vh != null &&
                                     now < vh.UnderFireUntil &&
                                     AiCore.IsValidAliveSpottable(vh.UnderFireAttacker);

            if (ctx.CurTarget != null)
            {
                if (!AiCore.IsValidAliveSpottable(ctx.CurTarget))
                {
                    turretAi.CurrentVisibleTarget = null;
                    ctx.CurTarget = null;
                }
                else
                {
                    if (ctx.CurTarget.IsAirVehicle())
                    {
                        Vector3 airCenter = ctx.CurTarget.GetCenterOfUnit();
                        Vector3 toAir = AiCore.VecSub(in airCenter, in firePos);
                        float airDist = AiCore.VecMag(in toAir);
                        float horiz = AiCore.Sqrt(toAir.x * toAir.x + toAir.z * toAir.z);
                        float elevDeg = Mathf.Atan2(toAir.y, AiCore.Max(0.01f, horiz)) * Mathf.Rad2Deg;
                        bool canShootAir = airDist >= 5.0f && turret.CanShootInDirection(AiCore.VecScale(in toAir, 1.0f / airDist), 1.0f);
                        turret.CheckBullets(out _, out _, out _, out bool hasTimeFuseFlak);
                        bool isMainTankTurret = vh != null && vh.IsTank && !traits.IsSecondaryTurret && !traits.IsExposedCrewSeat;
                        if (VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(
                                veh.IsAirVehicle(),
                                traits.IsAA,
                                hasTimeFuseFlak,
                                isMainTankTurret,
                                traits.MaxElevationDeg,
                                elevDeg,
                                canShootAir))
                        {
                            return true;
                        }
                        turretAi.CurrentVisibleTarget = null;
                        ctx.CurTarget = null;
                    }

                    Vector3 curCenter = ctx.CurTarget != null ? ctx.CurTarget.GetCenterOfUnit() : firePos;
                    float curDist = ctx.CurTarget != null ? AiCore.VecDist(in firePos, in curCenter) : 999f;
                    // Never override point-blank direct-fire self-defense
                    if (ctx.CurTarget != null && !isIndirectOrArty && curDist < 32.0f)
                    {
                        _pendingTurretIntercom.Remove(turretPtr);
                        return true;
                    }

                    // Never distract from an active close/mid-range duel against an armed enemy vehicle
                    if (ctx.CurTarget != null && ctx.CurTarget.IsWheeledVehicleOrTank() && curDist < 130.0f)
                    {
                        Vehicle curVeh = ctx.CurTarget.TryCast<Vehicle>();
                        if (AiCore.IsUnityAlive(curVeh) && AiCore.IsUnityAlive(curVeh.GetMainTurret(false)))
                        {
                            _pendingTurretIntercom.Remove(turretPtr);
                            return true;
                        }
                    }
                }
            }

            if (playerInVeh && !ctx.HasActiveUnderFire && !ctx.IsAiSecondaryInPlayerVeh)
                return true;

            ctx.IsEnclosedArmorGun = vh != null &&
                                     vh.IsWheeledOrTank &&
                                     !traits.IsExposedCrewSeat &&
                                     !traits.IsAA &&
                                     !isIndirectOrArty;

            ctx.HasInternalSpotter = true;
            ctx.HasInfantryEscort = false;
            if ((!playerInVeh || ctx.IsAiSecondaryInPlayerVeh) && ctx.IsEnclosedArmorGun)
            {
                if (playerInVeh)
                {
                    ctx.HasInternalSpotter = true;
                    ctx.HasInfantryEscort = false;
                }
                else
                {
                    AiCore.GetCachedVehicleSpotterStatus(vh, myFaction, now, out ctx.HasInternalSpotter, out ctx.HasInfantryEscort);
                }
                if (!ctx.HasInternalSpotter && !ctx.HasInfantryEscort)
                {
                    // Lone buttoned-up tank with dead/missing commander and no nearby friendly infantry escort:
                    // cancel any pending intercom handoff; the gunner can only see inside their narrow gun-sight arc
                    // (except when actively under incoming fire via Step -1 below!).
                    _pendingTurretIntercom.Remove(turretPtr);
                }
                else if (_pendingTurretIntercom.TryGetValue(turretPtr, out PendingTurretIntercomHandoff pending))
                {
                    if (!AiCore.IsValidAliveSpottable(pending.Target) ||
                        (ctx.HasActiveUnderFire && vh.UnderFireAttackerPtr != pending.Target.Pointer))
                    {
                        _pendingTurretIntercom.Remove(turretPtr);
                    }
                    else if (now < pending.ReadyTime)
                    {
                        // Commander / infantry escort is actively calling out the flank bearing over intercom/hull phone
                        return true;
                    }
                    else
                    {
                        _pendingTurretIntercom.Remove(turretPtr);
                        Vector3 pPos = pending.Target.GetCenterOfUnit();
                        Vector3 pTo = AiCore.VecSub(in pPos, in firePos);
                        float pDist = AiCore.VecMag(in pTo);
                        if (pDist >= 4.0f && turret.CanShootInDirection(AiCore.VecScale(in pTo, 1.0f / pDist), 1.0f))
                        {
                            bool canEngageHandedOff;
                            VisionPatches.AllowCommanderIntercomFovBypass = true;
                            try
                            {
                                canEngageHandedOff = turretAi.CanSee(pending.Target);
                            }
                            finally
                            {
                                VisionPatches.AllowCommanderIntercomFovBypass = false;
                            }

                            if (!canEngageHandedOff && CanTankShellIndoorTargetFacade(turret, veh, pending.Target))
                                canEngageHandedOff = true;

                            if (canEngageHandedOff)
                            {
                                turretAi.CurrentVisibleTarget = pending.Target;
                                turretAi.supportedSquad = null;
                                turretAi.targetAngleAdjust = pending.AngleAdj;
                                turretAi.targetInWeaponRange = true;
                                turret.SelectBestAmmo(pending.Target);
                                TankIntercomHandoffsCount++;
                                if (TryRecordCombinedArmsAssist(veh.Pointer, now))
                                {
                                    AiCore.LogDebug(
                                        "TankIntercom",
                                        $"{myFaction} {(ctx.HasInternalSpotter ? "tank commander" : "infantry escort")} handed off flank target ({pDist:F0}m) to enclosed gunner.");
                                }
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static bool ScanTurretUnderFireAndCommanderSpots(ref TurretPrioritizeContext ctx)
        {
            TurretAI turretAi = ctx.TurretAi;
            Vehicle veh = ctx.Veh;
            Turret turret = ctx.Turret;
            AiCore.TurretFastTraits traits = ctx.Traits;
            string myFaction = ctx.MyFaction;
            AiCore.VehicleFastHandles vh = ctx.Vh;
            Vector3 firePos = ctx.FirePos;
            bool checkFF = ctx.CheckFF;
            bool isIndirectOrArty = ctx.IsIndirectOrArty;
            IntPtr gunnerPtr = ctx.GunnerPtr;
            bool hasHe = ctx.HasHe;
            float caliber = ctx.Caliber;
            bool hasHeavyGun = ctx.HasHeavyGun;
            bool canDamageLightVehicles = ctx.CanDamageLightVehicles;
            float bulletSpeed = ctx.BulletSpeed;
            float bulletGrav = ctx.BulletGrav;

            // -1. Active Under-Fire Counter-Fire (works even for lone buttoned-up armor: crew feels which side was hit!)
            if (ctx.HasActiveUnderFire)
            {
                Spottable ufCand = vh.UnderFireAttacker;
                bool ufIsAir = ufCand.IsAirVehicle();
                bool ufIsVeh = !ufIsAir && ufCand.IsWheeledVehicleOrTank();
                if ((!ufIsAir || traits.IsAA) && (!ufIsVeh || canDamageLightVehicles))
                {
                    Vector3 ufPos = ufCand.GetCenterOfUnit();
                    Vector3 toUf = AiCore.VecSub(in ufPos, in firePos);
                    float ufDist = AiCore.VecMag(in toUf);
                    float ufMaxDist = ufIsAir ? 900.0f : (ufIsVeh ? 600.0f : (isIndirectOrArty ? 650.0f : 360.0f));
                    if (ufDist >= 4.0f && ufDist <= ufMaxDist && turret.CanShootInDirection(AiCore.VecScale(in toUf, 1.0f / ufDist), 1.0f))
                    {
                        Vehicle ufVeh = ufIsVeh ? ufCand.TryCast<Vehicle>() : null;
                        if (ufVeh == null || CanTurretEffectivelyDamageArmoredVehicle(turret, ufVeh, ufDist))
                        {
                            bool ufSafe = true;
                            if (checkFF && (isIndirectOrArty || (!ufIsVeh && hasHe && caliber >= 50.0f)))
                            {
                                float safeR = isIndirectOrArty ? 30.0f : 10.0f;
                                float playerSafeR = isIndirectOrArty ? 36.0f : 15.0f;
                                if (AiCore.IsIndirectFireImpactDangerClose(myFaction, ufPos, gunnerPtr, safeR, playerSafeR))
                                    ufSafe = false;
                            }

                            if (ufSafe)
                            {
                                float ufAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(ufDist, bulletSpeed, bulletGrav, out bool ufReach);
                                if (ufReach)
                                {
                                    bool ufCanSee;
                                    VisionPatches.AllowCommanderIntercomFovBypass = true;
                                    try
                                    {
                                        ufCanSee = turretAi.CanSee(ufCand);
                                    }
                                    finally
                                    {
                                        VisionPatches.AllowCommanderIntercomFovBypass = false;
                                    }

                                    if (ufCanSee || CanTankShellIndoorTargetFacade(turret, veh, ufCand))
                                    {
                                        float ufScore = (vh.UnderFireIsHeavy ? 135.0f : 96.0f) + (ufIsVeh && hasHeavyGun ? 40.0f : 0f) - (ufDist * 0.08f);
                                        if (ufScore > ctx.BestScore)
                                        {
                                            ctx.BestScore = ufScore;
                                            ctx.BestCandidate = ufCand;
                                            ctx.BestAngleAdj = ufAngleAdj;
                                            ctx.ActiveUfCandPtr = ufCand.Pointer;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (ctx.PlayerInVeh && !ctx.IsAiSecondaryInPlayerVeh)
            {
                if (ctx.BestCandidate != null && (ctx.CurTarget == null || ctx.BestCandidate.Pointer != ctx.CurTarget.Pointer))
                {
                    turretAi.CurrentVisibleTarget = ctx.BestCandidate;
                    turretAi.supportedSquad = null;
                    turretAi.targetAngleAdjust = ctx.BestAngleAdj;
                    turretAi.targetInWeaponRange = true;
                    turret.SelectBestAmmo(ctx.BestCandidate);
                }
                return true;
            }

            // 0. Intra-vehicle Tank Commander Cupola / Periscope direct spot (highest priority intra-crew handoff)
            if (ctx.HasCommanderCupolaSpot && (!ctx.LoneButtonedUpArmor))
            {
                Spottable cmdCand = vh.CommanderSpottedTarget;
                bool cmdIsVeh = cmdCand.IsWheeledVehicleOrTank();
                if (!cmdCand.IsAirVehicle() && (!cmdIsVeh || canDamageLightVehicles))
                {
                    Vector3 cmdPos = cmdCand.GetCenterOfUnit();
                    Vector3 toCmd = AiCore.VecSub(in cmdPos, in firePos);
                    float cmdDist = AiCore.VecMag(in toCmd);
                    float cmdMaxDist = cmdIsVeh ? 550.0f : 320.0f;
                    if (cmdDist >= 6.0f && cmdDist <= cmdMaxDist && turret.CanShootInDirection(AiCore.VecScale(in toCmd, 1.0f / cmdDist), 1.0f))
                    {
                        Vehicle cmdVeh = cmdIsVeh ? cmdCand.TryCast<Vehicle>() : null;
                        if (cmdVeh == null || CanTurretEffectivelyDamageArmoredVehicle(turret, cmdVeh, cmdDist))
                        {
                            bool cmdSafe = true;
                            if (checkFF && !cmdIsVeh && hasHe && caliber >= 50.0f &&
                                AiCore.IsIndirectFireImpactDangerClose(myFaction, cmdPos, gunnerPtr, 10.0f, 15.0f))
                            {
                                cmdSafe = false;
                            }

                            if (cmdSafe)
                            {
                                float cmdAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(cmdDist, bulletSpeed, bulletGrav, out bool cmdReach);
                                if (cmdReach)
                                {
                                    bool cmdGunCanSee;
                                    VisionPatches.AllowCommanderIntercomFovBypass = true;
                                    try
                                    {
                                        cmdGunCanSee = turretAi.CanSee(cmdCand);
                                    }
                                    finally
                                    {
                                        VisionPatches.AllowCommanderIntercomFovBypass = false;
                                    }

                                    if (cmdGunCanSee || CanTankShellIndoorTargetFacade(turret, veh, cmdCand))
                                    {
                                        float cmdScore = 95.0f + (cmdIsVeh && hasHeavyGun ? 40.0f : 0f) - (cmdDist * 0.10f);
                                        if (cmdScore > ctx.BestScore)
                                        {
                                            ctx.BestScore = cmdScore;
                                            ctx.BestCandidate = cmdCand;
                                            ctx.BestAngleAdj = cmdAngleAdj;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static void ScanTurretClusterAndCloseThreats(ref TurretPrioritizeContext ctx)
        {
            TurretAI turretAi = ctx.TurretAi;
            Vehicle veh = ctx.Veh;
            Turret turret = ctx.Turret;
            string myFaction = ctx.MyFaction;
            AiCore.VehicleFastHandles vh = ctx.Vh;
            float now = ctx.Now;
            Vector3 firePos = ctx.FirePos;
            bool checkFF = ctx.CheckFF;
            bool isIndirectOrArty = ctx.IsIndirectOrArty;
            IntPtr gunnerPtr = ctx.GunnerPtr;
            bool hasHe = ctx.HasHe;
            float caliber = ctx.Caliber;
            bool hasHeavyGun = ctx.HasHeavyGun;
            bool canDamageLightVehicles = ctx.CanDamageLightVehicles;
            float bulletSpeed = ctx.BulletSpeed;
            float bulletGrav = ctx.BulletGrav;
            Vector3 curFireDir = ctx.CurFireDir;
            bool canBypassGunSlitViaSpotter = ctx.CanBypassGunSlitViaSpotter;
            bool loneButtonedUpArmor = ctx.LoneButtonedUpArmor;

            int clusterCount = ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport) ? _knownEnemyClusters.Count : 0;
            for (int i = 0; i < clusterCount; i++)
            {
                KnownEnemyCluster cluster = _knownEnemyClusters[i];
                if (AiCore.AreSameSideFactions(cluster.Faction, myFaction))
                    continue;

                for (int pass = 0; pass < 3; pass++)
                {
                    Spottable cand = null;
                    bool isVehCand = false;
                    if (pass == 0)
                    {
                        if (!canDamageLightVehicles || cluster.VehicleTarget == null)
                            continue;
                        cand = cluster.VehicleTarget;
                        isVehCand = true;
                    }
                    else if (pass == 1)
                    {
                        cand = cluster.PrimarySoldier;
                    }
                    else
                    {
                        cand = cluster.SecondarySoldier;
                    }

                    if (!AiCore.IsValidAliveSpottable(cand))
                        continue;

                    Vector3 candPos = cand.GetCenterOfUnit();
                    Vector3 toCand = AiCore.VecSub(in candPos, in firePos);
                    float dist = AiCore.VecMag(in toCand);
                    float maxDist = isVehCand ? 550.0f : (isIndirectOrArty ? 650.0f : 320.0f);
                    if (dist < (isIndirectOrArty ? 34.0f : 8.0f) || dist > maxDist)
                        continue;

                    Vector3 dirToCand = AiCore.VecScale(in toCand, 1.0f / dist);

                    // Lone buttoned-up tank with no alive commander and no friendly infantry escort within 18.5m:
                    // restrict team-net snapping to the gunner's realistic periscope/vision-block forward arc.
                    float lonePeriscopeHalfFov = dist <= 65.0f ? 75.0f : 60.0f;
                    if (loneButtonedUpArmor && AiCore.VecAngle(in curFireDir, in dirToCand) > lonePeriscopeHalfFov)
                        continue;

                    Vehicle candVeh = isVehCand ? cand.TryCast<Vehicle>() : null;
                    bool candHasMainTurret = candVeh != null && AiCore.IsUnityAlive(candVeh.GetMainTurret(false));
                    bool candIsAt = false;
                    bool candIsEmplacedFiringMg = false;
                    if (!isVehCand)
                    {
                        if (AiCore.TryGetSoldierHandles(cand.Pointer, out AiCore.SoldierFastHandles candSolH) && candSolH != null)
                        {
                            candIsAt = candSolH.Combat.CachedHasUsableAt;
                            candIsEmplacedFiringMg = AiCore.UsingBipodFast(candSolH.Ref) &&
                                                     (candSolH.Ref.hasMg || candSolH.Combat.CachedIsMachineGunner) &&
                                                     VisionPatches.HasFiredRecently(candSolH.Ref, 6.5f);
                        }
                    }

                    float candScore = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(
                        distMeters: dist,
                        hasHeavyGun: hasHeavyGun,
                        isVehicle: isVehCand,
                        targetHasMainTurret: candHasMainTurret,
                        targetIsAntiTank: candIsAt,
                        targetIsEmplacedFiringMg: candIsEmplacedFiringMg,
                        isPinPoint: false,
                        isMarked: cluster.IsMarkedOrPinPoint,
                        isHalfMarked: cluster.IsHalfMarked,
                        nearRadio: cluster.NearRadioRequest,
                        isEngagingFriendlies: cluster.IsEngagingFriendlies,
                        clusterUnitBonus: AiCore.Min(cluster.BasePriority * 0.10f, 10.0f));
                    if (candScore <= ctx.BestScore)
                        continue;

                    if (!turret.CanShootInDirection(dirToCand, 1.0f))
                        continue;

                    if (isVehCand && candVeh != null && !CanTurretEffectivelyDamageArmoredVehicle(turret, candVeh, dist))
                        continue;

                    if (checkFF && (isIndirectOrArty || (!isVehCand && hasHe && caliber >= 50.0f)))
                    {
                        float safeR = isIndirectOrArty ? 30.0f : 10.0f;
                        float playerSafeR = isIndirectOrArty ? 36.0f : 15.0f;
                        if (AiCore.IsIndirectFireImpactDangerClose(myFaction, candPos, gunnerPtr, safeR, playerSafeR))
                            continue;
                    }

                    float angleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(dist, bulletSpeed, bulletGrav, out bool canReach);
                    if (!canReach)
                        continue;

                    bool canDirectlySee = CanTurretSeeWithIntercom(turretAi, cand, canBypassGunSlitViaSpotter);

                    if (!canDirectlySee)
                    {
                        if (!VehicleAndTurretPolicy.CanIndirectArtilleryEngageClusterWithoutRadio(isIndirectOrArty, canDirectlySee: false))
                            continue;

                        // Building Demolition / Strongpoint Shelling:
                        // If a tank or field gun has High-Explosive shells (hasHe && caliber >= 37mm) and a known/spotted
                        // enemy soldier is hiding inside a building (behind a closed shutter or interior wall),
                        // allow the tank to shell the building's exterior facade if the line of fire from the barrel
                        // up to the building's outer wall (dist - 5.5m) is unobstructed!
                        bool canShellBuildingFacade =
                            !isVehCand &&
                            hasHe &&
                            caliber >= 37.0f &&
                            dist >= 16.0f &&
                            (cluster.IsMarkedOrPinPoint || cluster.IsHalfMarked || cluster.NearRadioRequest || cluster.IsEngagingFriendlies) &&
                            AiCore.HasLowCeilingOverhead(candPos, 3.8f) &&
                            !AiCore.RaycastEnvironment(firePos, dirToCand, dist - 5.5f, veh.transform.root, out _);

                        if (!canShellBuildingFacade)
                            continue;

                        if (canShellBuildingFacade && VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug(
                                "BuildingHE",
                                $"{myFaction} {caliber:F0}mm HE turret targeting building facade to flush indoor enemy ({dist:F0}m).",
                                5.0f);
                        }
                    }

                    ctx.BestScore = candScore;
                    ctx.BestCandidate = cand;
                    ctx.BestAngleAdj = angleAdj;
                    break; // Found a valid visible target in this cluster
                }
            }

            if (!isIndirectOrArty)
            {
                // Direct-sight close-threat Pass A: Close enemy combat armor (<= 145m) bypasses Radioman cluster gate
                if (canDamageLightVehicles && _activeGroundVehicles.Count > 0)
                {
                    int gvCount = _activeGroundVehicles.Count;
                    for (int gi = 0; gi < gvCount; gi++)
                    {
                        ActiveGroundVehicleInfo gv = _activeGroundVehicles[gi];
                        if (!gv.IsCombatArmored ||
                            gv.VehPtr == IntPtr.Zero ||
                            !AiCore.IsUnityAlive(gv.Veh) ||
                            AiCore.AreSameSideFactions(gv.Faction, myFaction))
                        {
                            continue;
                        }

                        Spottable gvSpot = AiCore.IsValidAliveSpottable(gv.Spottable) ? gv.Spottable : null;
                        if (ReferenceEquals(gvSpot, null))
                            continue;

                        Vector3 gvPos = gvSpot.GetCenterOfUnit();
                        Vector3 toGv = AiCore.VecSub(in gvPos, in firePos);
                        float gvDist = AiCore.VecMag(in toGv);
                        if (gvDist < 8.0f || gvDist > 145.0f)
                            continue;

                        Vector3 dirToGv = AiCore.VecScale(in toGv, 1.0f / gvDist);
                        float maxCone = gvDist <= 70.0f ? 48.0f : 32.0f;
                        if (loneButtonedUpArmor && AiCore.VecAngle(in curFireDir, in dirToGv) > maxCone)
                            continue;

                        float gvScore = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(
                            distMeters: gvDist,
                            hasHeavyGun: hasHeavyGun,
                            isVehicle: true,
                            targetHasMainTurret: gv.HasMainTurret,
                            targetIsAntiTank: false,
                            targetIsEmplacedFiringMg: false,
                            isPinPoint: false,
                            isMarked: false,
                            isHalfMarked: false,
                            nearRadio: false,
                            isEngagingFriendlies: true);
                        if (gvScore <= ctx.BestScore)
                            continue;

                        if (!turret.CanShootInDirection(dirToGv, 1.0f) ||
                            !CanTurretEffectivelyDamageArmoredVehicle(turret, gv.Veh, gvDist))
                        {
                            continue;
                        }

                        if (checkFF && hasHe && caliber >= 50.0f &&
                            AiCore.IsIndirectFireImpactDangerClose(myFaction, gvPos, gunnerPtr, 20.0f, 26.0f))
                        {
                            continue;
                        }

                        float gvAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(gvDist, bulletSpeed, bulletGrav, out bool gvReach);
                        if (!gvReach || !CanTurretSeeWithIntercom(turretAi, gvSpot, canBypassGunSlitViaSpotter))
                            continue;

                        ctx.BestScore = gvScore;
                        ctx.BestCandidate = gvSpot;
                        ctx.BestAngleAdj = gvAngleAdj;
                    }
                }

                // Direct-sight close-threat Pass B: Close AT (<= 65m) or CQB infantry (<= 38m)
                bool hasCloseArmorDuel =
                    (ctx.BestCandidate != null && ctx.BestCandidate.IsWheeledVehicleOrTank()) ||
                    (ctx.CurTarget != null && ctx.CurTarget.IsWheeledVehicleOrTank() && Vector3.Distance(firePos, ctx.CurTarget.GetCenterOfUnit()) <= 120.0f);
                if (!hasCloseArmorDuel)
                {
                    AiCore.EnsureWorldSnapshot();
                    int wCount = AiCore.WorldSoldierCount;
                    var wSoldiers = AiCore.WorldSoldiers;
                    int topIdx0 = -1, topIdx1 = -1, topIdx2 = -1;
                    float topSc0 = ctx.BestScore, topSc1 = ctx.BestScore, topSc2 = ctx.BestScore;

                    for (int wi = 0; wi < wCount; wi++)
                    {
                        ref AiCore.SoldierSnapshot ws = ref wSoldiers[wi];
                        if (ws.Ptr == IntPtr.Zero ||
                            ws.IsOnVehicle ||
                            ws.HasSurrendered ||
                            ws.IsInjured ||
                            !AiCore.AreEnemyFactions(myFaction, ws.Faction))
                        {
                            continue;
                        }

                        float maxFootDist = ws.IsAntiTank ? 65.0f : 38.0f;
                        Vector3 toFoot = AiCore.VecSub(in ws.Pos, in firePos);
                        float dSq = AiCore.VecSqrMag(in toFoot);
                        if (dSq < 36.0f || dSq > maxFootDist * maxFootDist)
                            continue;

                        float d = AiCore.Sqrt(dSq);
                        Vector3 dirToFoot = AiCore.VecScale(in toFoot, 1.0f / d);
                        float maxCone = d <= 24.0f ? 48.0f : 32.0f;
                        if (loneButtonedUpArmor && AiCore.VecAngle(in curFireDir, in dirToFoot) > maxCone)
                            continue;

                        Soldier sRef = ws.Ref;
                        bool firedRecently = !ReferenceEquals(sRef, null) && VisionPatches.HasFiredRecently(sRef, 4.0f);
                        bool emplacedFiringMg = ws.IsUsingBipod &&
                                                (ws.IsMachineGunner || (!ReferenceEquals(sRef, null) && sRef.hasMg)) &&
                                                !ReferenceEquals(sRef, null) &&
                                                VisionPatches.HasFiredRecently(sRef, 6.5f);
                        float footScore = VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(
                            distMeters: d,
                            hasHeavyGun: hasHeavyGun,
                            isVehicle: false,
                            targetHasMainTurret: false,
                            targetIsAntiTank: ws.IsAntiTank,
                            targetIsEmplacedFiringMg: emplacedFiringMg,
                            isPinPoint: false,
                            isMarked: false,
                            isHalfMarked: false,
                            nearRadio: false,
                            isEngagingFriendlies: firedRecently);

                        if (footScore > topSc0)
                        {
                            topSc2 = topSc1; topIdx2 = topIdx1;
                            topSc1 = topSc0; topIdx1 = topIdx0;
                            topSc0 = footScore; topIdx0 = wi;
                        }
                        else if (footScore > topSc1)
                        {
                            topSc2 = topSc1; topIdx2 = topIdx1;
                            topSc1 = footScore; topIdx1 = wi;
                        }
                        else if (footScore > topSc2)
                        {
                            topSc2 = footScore; topIdx2 = wi;
                        }
                    }

                    for (int ci = 0; ci < 3; ci++)
                    {
                        int wi = ci == 0 ? topIdx0 : (ci == 1 ? topIdx1 : topIdx2);
                        if (wi < 0)
                            break;

                        float cScore = ci == 0 ? topSc0 : (ci == 1 ? topSc1 : topSc2);
                        if (cScore <= ctx.BestScore)
                            continue;

                        Soldier candSol = wSoldiers[wi].Ref;
                        if (!AiCore.IsUnityAlive(candSol) || !AiCore.IsAliveFast(candSol) || AiCore.HasSurrendedFast(candSol))
                            continue;

                        Spottable cSpot = AiCore.GetCachedSpottableByPtr(wSoldiers[wi].Ptr) ?? candSol.TryCast<Spottable>();
                        if (!AiCore.IsValidAliveSpottable(cSpot))
                            continue;

                        Vector3 cPos = cSpot.GetCenterOfUnit();
                        Vector3 toC = AiCore.VecSub(in cPos, in firePos);
                        float cDist = AiCore.VecMag(in toC);
                        if (cDist < 6.0f || !turret.CanShootInDirection(AiCore.VecScale(in toC, 1.0f / cDist), 1.0f))
                            continue;

                        if (checkFF && hasHe && caliber >= 50.0f &&
                            AiCore.IsIndirectFireImpactDangerClose(myFaction, cPos, gunnerPtr, 20.0f, 26.0f))
                        {
                            continue;
                        }

                        float cAngleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(cDist, bulletSpeed, bulletGrav, out bool cReach);
                        if (!cReach || !CanTurretSeeWithIntercom(turretAi, cSpot, canBypassGunSlitViaSpotter))
                            continue;

                        ctx.BestScore = cScore;
                        ctx.BestCandidate = cSpot;
                        ctx.BestAngleAdj = cAngleAdj;
                        break;
                    }
                }
            }

            if (ctx.CombinedArms &&
                !isIndirectOrArty &&
                vh != null &&
                (vh.IsTank || (!veh.IsTransportVehicle() && GetVehicleMaxHullArmorMm(veh) >= 12.0f)) &&
                ctx.ActiveUfCandPtr == IntPtr.Zero &&
                (ctx.BestCandidate == null || (!ctx.BestCandidate.IsWheeledVehicleOrTank() && !ctx.BestCandidate.IsAirVehicle())) &&
                (ctx.CurTarget == null || (!ctx.CurTarget.IsWheeledVehicleOrTank() && !ctx.CurTarget.IsAirVehicle())))
            {
                bool activeWeaponIsMg = !hasHeavyGun;
                if (!activeWeaponIsMg)
                {
                    TurretGun tg = turret.TryCast<TurretGun>();
                    TurretWeapon selW = tg != null ? tg.selectedWeapon : null;
                    BulletData selBd = selW != null ? (selW.GetBulletDataFor(tg.selectedAmmo_id) ?? selW.BulletData) : null;
                    if (selBd != null && selBd.caliber > 0.1f && selBd.caliber < 15.0f)
                        activeWeaponIsMg = true;
                }

                if (activeWeaponIsMg &&
                    TrySelectTankMgSweepTarget(
                        turret,
                        turretAi,
                        vh,
                        ctx.TurretPtr,
                        myFaction,
                        firePos,
                        curFireDir,
                        bulletSpeed,
                        bulletGrav,
                        loneButtonedUpArmor,
                        canBypassGunSlitViaSpotter,
                        now,
                        out Spottable sweepCand,
                        out float sweepAngleAdj))
                {
                    ctx.BestCandidate = sweepCand;
                    ctx.BestAngleAdj = sweepAngleAdj;
                }
            }
        }

        private static void ApplyTurretCandidateOrRadioRequest(ref TurretPrioritizeContext ctx)
        {
            TurretAI turretAi = ctx.TurretAi;
            Vehicle veh = ctx.Veh;
            Turret turret = ctx.Turret;
            Soldier gunner = ctx.Gunner;
            string myFaction = ctx.MyFaction;
            float now = ctx.Now;
            Vector3 firePos = ctx.FirePos;
            bool checkFF = ctx.CheckFF;
            bool isIndirectOrArty = ctx.IsIndirectOrArty;
            IntPtr gunnerPtr = ctx.GunnerPtr;
            bool hasHe = ctx.HasHe;
            float bulletSpeed = ctx.BulletSpeed;
            float bulletGrav = ctx.BulletGrav;

            if (ctx.BestCandidate != null)
            {
                if (ctx.CurTarget == null || ctx.BestCandidate.Pointer != ctx.CurTarget.Pointer)
                {
                    float offBoreDeg = Vector3.Angle(ctx.CurFireDir, ctx.BestCandidate.GetCenterOfUnit() - firePos);
                    if (ctx.BestCandidate.Pointer != ctx.ActiveUfCandPtr &&
                        ctx.CanBypassGunSlitViaSpotter &&
                        offBoreDeg > 26.0f &&
                        VisionConfig.EnableDynamicHumanReactionTime.Value)
                    {
                        float gunnerVet = gunner != null ? GetVeterancy01(gunner) : 0f;
                        SoldierPersonality crewPers = GetVehicleCrewPersonality(veh);
                        float jitter = (AiCore.GetDeterministicHash(ctx.TurretPtr, ctx.BestCandidate.Pointer.GetHashCode()) & 31) * 0.011f;
                        float baseCallout = ctx.HasInternalSpotter ? 0.78f : 1.08f;
                        float handoffDelay = (baseCallout + jitter + Mathf.Clamp01(offBoreDeg / 180.0f) * 0.18f) *
                                             Mathf.Lerp(1.0f, 0.76f, gunnerVet);
                        if (crewPers == SoldierPersonality.TankCrew_Brawler)
                            handoffDelay *= 0.88f;

                        handoffDelay = Mathf.Clamp(handoffDelay, 0.65f, 1.48f);
                        _pendingTurretIntercom[ctx.TurretPtr] = new PendingTurretIntercomHandoff
                        {
                            Target = ctx.BestCandidate,
                            ReadyTime = now + handoffDelay,
                            AngleAdj = ctx.BestAngleAdj
                        };
                        turretAi.nextRefreshTime = Mathf.Min(turretAi.nextRefreshTime, now + handoffDelay + 0.04f);
                        return;
                    }

                    turretAi.CurrentVisibleTarget = ctx.BestCandidate;
                    turretAi.supportedSquad = null;
                    turretAi.targetAngleAdjust = ctx.BestAngleAdj;
                    turretAi.targetInWeaponRange = true;
                    turret.SelectBestAmmo(ctx.BestCandidate);
                    if (TryRecordCombinedArmsAssist(veh.Pointer, now))
                    {
                        AiCore.LogDebug(
                            "CombArmsTurret",
                            $"{myFaction} turret prioritized known/marked enemy squad target (score:{ctx.BestScore:F0}).");
                    }
                }
                return;
            }

            if (ctx.PlayerInVeh)
                return;

            // Fix vanilla RefreshTargets quirk (0x180832b3e): allow on-map HE/Smoke artillery/howitzers/mortars and tanks
            // to answer friendly Team Net radio support requests both when idle (curTarget == null) and when only
            // a low-priority unmarked lone infantryman was spotted far away (including allied coalition factions & rear-line pits).
            bool hasSmoke = HasTurretSmokeShellAmmo(turret);
            if ((hasHe || hasSmoke || isIndirectOrArty) && (ctx.CurTarget == null || ctx.CurScore < 26.0f) && !turretAi.HasRadioSupportRequest)
            {
                turretAi.FindBestArtilleryRequest();
                if (!turretAi.HasRadioSupportRequest &&
                    (isIndirectOrArty || (gunner != null && gunner.joinedSquad != null && IsSquadConnectedToRadioNet(gunner.joinedSquad))))
                {
                    RefreshCombinedArmsIntelIfNeeded();
                    Squad bestReqSquad = null;
                    float bestReqDist = float.MaxValue;
                    for (int r = 0; r < _activeRadioRequests.Count; r++)
                    {
                        ActiveRadioSupportInfo req = _activeRadioRequests[r];
                        if (req.RequestType == RadioRequest.tankSupport ||
                            !AiCore.AreSameSideFactions(req.Faction, myFaction) ||
                            req.SourceSquad == null ||
                            req.SourceSquad.Pointer == IntPtr.Zero ||
                            !req.SourceSquad.RadioRequestActiveAndConfirmed())
                        {
                            continue;
                        }

                        if (!hasSmoke && req.RequestType == RadioRequest.artillerySmoke)
                            continue;
                        if (!hasHe && req.RequestType == RadioRequest.artilleryHE)
                            continue;

                        Vector3 toReq = req.Position - firePos;
                        float reqDist = toReq.magnitude;
                        if (reqDist < 20.0f || reqDist >= bestReqDist)
                            continue;

                        if (!isIndirectOrArty)
                        {
                            if (reqDist < 25.0f || reqDist > 380.0f)
                                continue;
                            Vector3 toSmokeTarget = (req.Position + Vector3.up * 2.0f) - firePos;
                            float smokeRayDist = toSmokeTarget.magnitude;
                            if (smokeRayDist > 6.0f &&
                                AiCore.RaycastEnvironment(firePos, toSmokeTarget / smokeRayDist, smokeRayDist - 5.5f, veh.transform.root, out _))
                            {
                                continue;
                            }
                        }

                        if (!turret.CanShootInDirection(toReq / reqDist, 1.0f))
                            continue;

                        Corvostudio.Weapons.BulletInstance.CalculateTrajectory(reqDist, bulletSpeed, bulletGrav, out bool reqCanReach);
                        if (!reqCanReach)
                            continue;

                        bestReqDist = reqDist;
                        bestReqSquad = req.SourceSquad;
                    }

                    if (bestReqSquad != null)
                    {
                        turretAi.supportedSquad = bestReqSquad;
                        turretAi.supportStartFireTime = now + 2.5f;
                    }
                }

                if (turretAi.HasRadioSupportRequest)
                {
                    bool isSmokeReq = turretAi.supportedSquad != null &&
                                      turretAi.supportedSquad.radioRequest == RadioRequest.artillerySmoke;
                    Vector3 radioPos = turretAi.RadioRequestTargetPosition;
                    bool dangerClose = checkFF && !isSmokeReq && AiCore.IsIndirectFireImpactDangerClose(
                        myFaction,
                        radioPos,
                        gunnerPtr,
                        isIndirectOrArty ? 40.0f : 22.0f,
                        isIndirectOrArty ? 48.0f : 28.0f);
                    if (dangerClose)
                    {
                        turretAi.supportedSquad = null;
                        FriendlyFirePrevented++;
                        return;
                    }

                    float rDist = Vector3.Distance(turret.transform.position, radioPos);
                    float rAngle = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(rDist, bulletSpeed, bulletGrav, out bool rCanReach);
                    if (rCanReach)
                    {
                        bool ammoOk = true;
                        if (turretAi.supportedSquad != null)
                        {
                            ammoOk = isSmokeReq
                                ? (hasSmoke && turret.SelectBestAmmo(RadioRequest.artillerySmoke))
                                : (turret.SelectBestAmmo(turretAi.supportedSquad.radioRequest) || hasHe);
                        }
                        if (!ammoOk)
                        {
                            turretAi.supportedSquad = null;
                            return;
                        }
                        turretAi.CurrentVisibleTarget = null;
                        turretAi.targetAngleAdjust = rAngle;
                        turretAi.targetInWeaponRange = true;
                        if (TryRecordCombinedArmsAssist(veh.Pointer, Time.time))
                        {
                            AiCore.LogDebug(
                                "CombArmsRadio",
                                isSmokeReq
                                    ? $"{myFaction} Smoke turret answering friendly radio smoke request ({rDist:F0}m)."
                                    : $"{myFaction} HE turret answering friendly radio support request ({rDist:F0}m).");
                        }
                    }
                    else
                    {
                        turretAi.supportedSquad = null;
                    }
                }
            }
        }

        // =====================================================================
        // Emplacement & Vehicle Turret Friendly Fire Prevention (TurretAI.AutoPilot / TurretGun)
        // =====================================================================
        internal static bool IsTurretDirectFireBlockedByWall(
            Vector3 pivotPos,
            Vector3 firePos,
            Vector3 fireDir,
            bool isAirVehicle,
            bool isIndirect,
            bool isExplosive,
            bool hasTargetPos,
            float targetDist,
            Transform ignoreRoot)
        {
            if (isAirVehicle || isIndirect)
                return false;

            // 0. Direct-fire barrel/muzzle clip check: ignore own hull/gun-shield and vehicle hulls, catch solid walls/berms.
            //    For non-explosive small-arms tripods/MGs whose transform pivot sits low behind sandbags/parapets while the
            //    muzzle clears the top, cast along the elevated barrel line instead of diagonally up from tripod feet.
            Vector3 barrelStart = pivotPos;
            if (!isExplosive && (firePos.y - pivotPos.y) > 0.25f)
                barrelStart = new Vector3(pivotPos.x, firePos.y - 0.10f, pivotPos.z);
            if ((firePos - barrelStart).sqrMagnitude > 0.04f &&
                AiCore.LinecastEnvironment(barrelStart, firePos, ignoreRoot, out _, ignoreVehicles: true))
            {
                return true;
            }

            // 1. Direct-fire explosive/autocannon muzzle check: prevent detonating on masonry right in front of barrel
            //    without muting point-blank tank-vs-tank duels or hitting a building behind a close target.
            if (isExplosive)
            {
                float wallCheckDist = hasTargetPos
                    ? Mathf.Min(5.2f, targetDist - 0.35f)
                    : 5.2f;
                if (wallCheckDist > 0.25f &&
                    AiCore.IsDirectionBlockedByEnvironment(firePos, fireDir, wallCheckDist, ignoreRoot, ignoreVehicles: true))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool ShouldBlockTurretFriendlyFire(TurretAI turretAi, Turret turret, Soldier gunner, bool forceFreshCheck = false)
        {
            if (!AiCore.IsUnityAlive(turret))
                return false;

            IntPtr turretPtr = turret.Pointer;
            if (ReferenceEquals(turretAi, null))
            {
                if (!_turretAiByTurretPtr.TryGetValue(turretPtr, out turretAi) || !AiCore.IsUnityAlive(turretAi))
                {
                    turretAi = turret.GetTurretAI();
                    if (AiCore.IsUnityAlive(turretAi))
                        _turretAiByTurretPtr[turretPtr] = turretAi;
                }
            }

            Vehicle rootVeh = AiCore.GetCachedTurretVehicle(turret);
            if (!AiCore.IsUnityAlive(gunner) && AiCore.IsUnityAlive(rootVeh))
                gunner = turret.GetSittedUnit(rootVeh);

            if (AiCore.IsUnityAlive(gunner) && AiCore.IsAnyHumanPlayerSoldier(gunner))
                return false;

            bool ownedGunnerOrVeh =
                (AiCore.IsUnityAlive(gunner) && AiCore.IsLocallyOwnedBot(gunner)) ||
                (AiCore.IsUnityAlive(rootVeh) && AiCore.IsLocallyOwnedVehicle(rootVeh));
            if (!ownedGunnerOrVeh)
                return false;

            float now = AiCore.FastTime;

            if (!forceFreshCheck && _nextTurretFFCheckTime.TryGetValue(turretPtr, out float nextCheck) && now < nextCheck)
                return _turretFFBlockedUntil.TryGetValue(turretPtr, out float blockedUntil) && now < blockedUntil;

            _nextTurretFFCheckTime[turretPtr] = now + 0.10f;

            string myFaction = AiCore.IsUnityAlive(gunner) ? AiCore.GetCachedFaction(gunner) : null;
            if (string.IsNullOrEmpty(myFaction))
                myFaction = GetVehicleCrewFaction(rootVeh, turret);
            if (string.IsNullOrEmpty(myFaction))
            {
                _turretFFBlockedUntil.Remove(turretPtr);
                return false;
            }

            Vector3 firePos = turret.GetFirePos();
            Vector3 fireDir = turret.GetFireDir();
            float fDirSq = AiCore.VecSqrMag(in fireDir);
            if (fDirSq < 0.001f)
            {
                _turretFFBlockedUntil.Remove(turretPtr);
                return false;
            }
            fireDir = AiCore.VecScale(in fireDir, 1.0f / AiCore.Sqrt(fDirSq));

            bool hasTargetPos = false;
            Vector3 targetPos = AiCore.VecZero;
            IntPtr curTurretVisPtr = IntPtr.Zero;
            if (AiCore.IsUnityAlive(turretAi))
            {
                curTurretVisPtr = AiCore.GetRawTurretVisibleTargetPtr(turretAi);
                if (curTurretVisPtr != IntPtr.Zero)
                {
                    if (AiCore.TryResolveSpottableByPtr(curTurretVisPtr, out AiCore.SoldierFastHandles tvSolH, out AiCore.VehicleFastHandles tvVehH, out _))
                    {
                        int frame = AiCore.FastFrameCount;
                        if (tvSolH != null && AiCore.IsUnityAlive(tvSolH.Tr))
                        {
                            Vector3 sPos = AiCore.GetCachedPosition(tvSolH, frame);
                            targetPos = AiCore.Vec3(sPos.x, sPos.y + 0.85f, sPos.z);
                            hasTargetPos = true;
                        }
                        else if (tvVehH != null && AiCore.IsUnityAlive(tvVehH.Tr))
                        {
                            targetPos = AiCore.GetCachedVehicleSpotPosition(tvVehH, frame);
                            hasTargetPos = true;
                        }
                        else
                        {
                            Spottable curTurretVis = AiCore.GetCachedSpottableByPtr(curTurretVisPtr);
                            if (curTurretVis != null && AiCore.TryGetSpottableCenter(curTurretVis, out targetPos))
                                hasTargetPos = true;
                        }
                    }
                    else
                    {
                        // Stale surrendered or syringe-captured target in TurretAI: clear and block fire immediately!
                        turretAi.CurrentVisibleTarget = null;
                        turretAi.targetInWeaponRange = false;
                        return true;
                    }
                }
                else if (turretAi.HasRadioSupportRequest)
                {
                    targetPos = turretAi.RadioRequestTargetPosition;
                    hasTargetPos = true;
                }
            }

            AiCore.TryGetSelectedTurretAmmoTraits(turret, out float caliber, out bool selectedIsExplosive, out float explosionRadius, out bool selectedIsSmoke);
            bool hasDirectVisibleTarget = curTurretVisPtr != IntPtr.Zero && hasTargetPos;
            bool isRadioBarrage = !hasDirectVisibleTarget && AiCore.IsUnityAlive(turretAi) && turretAi.HasRadioSupportRequest;
            AiCore.TurretFastTraits tTraits = AiCore.GetCachedTurretTraits(turret);
            bool isUpIndirect = turret.IsUpIndirectFire();
            bool isIndirectShot = VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(
                isUpIndirect,
                !hasDirectVisibleTarget && tTraits.IsIndirectOrArty,
                isRadioBarrage);
            if (selectedIsSmoke && isIndirectShot)
            {
                _turretFFBlockedUntil.Remove(turretPtr);
                return false;
            }
            bool isExplosive = !selectedIsSmoke && (selectedIsExplosive || isIndirectShot);
            bool isPrecisionApCannon = !isExplosive && !selectedIsSmoke && !isIndirectShot && caliber >= 19.5f;

            // Fallback for indirect-fire mortars/howitzers (e.g. delayed FireOnReloadDone or unlinked target):
            // compute the exact ballistic ground impact point from current tube elevation!
            if (isIndirectShot && !hasTargetPos)
            {
                TurretGun tg = AiCore.IsTurretGunPtr(turretPtr) ? Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<TurretGun>(turretPtr) : null;
                if (AiCore.IsUnityAlive(tg))
                {
                    float estRange = tg.GetFireRangeAtCurrentRotation();
                    if (estRange >= 15.0f && estRange <= 2500.0f)
                    {
                        Vector3 flatDir = AiCore.Vec3(fireDir.x, 0f, fireDir.z);
                        float fdSq = AiCore.VecSqrMag(in flatDir);
                        if (fdSq > 0.001f)
                        {
                            Vector3 normFlat = AiCore.VecScale(in flatDir, 1.0f / AiCore.Sqrt(fdSq));
                            targetPos = AiCore.VecAddScaled(in firePos, in normFlat, estRange);
                            hasTargetPos = true;
                        }
                    }
                }
            }

            float targetDist = hasTargetPos ? AiCore.VecDist(in firePos, in targetPos) : 45.0f;
            float maxCheckDist = hasTargetPos
                ? (isExplosive
                    ? AiCore.Clamp(targetDist + 5.0f, 12.0f, 200.0f)
                    : AiCore.Clamp(targetDist - 0.5f, 6.0f, 180.0f))
                : 45.0f;
            float baseConeDeg = VisionConfig.FriendlyFireConeDegrees.Value;

            float aiDangerCloseBlast = VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(
                isIndirectShot, isExplosive, selectedIsSmoke, caliber, explosionRadius, targetIsPlayer: false);
            float playerDangerCloseBlast = VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(
                isIndirectShot, isExplosive, selectedIsSmoke, caliber, explosionRadius, targetIsPlayer: true);
            float maxBlastRadius = AiCore.Max(aiDangerCloseBlast, playerDangerCloseBlast);

            // 0 & 1. Block direct-fire ground vehicle turrets whose barrel or explosive muzzle is blocked by a solid wall/berm
            //       (ignores static emplacements, skyward AA fire, own hull/gun-shield, and enemy vehicle hulls).
            bool vehAlive = AiCore.IsUnityAlive(rootVeh);
            AiCore.VehicleFastHandles rootVh = vehAlive ? AiCore.GetOrCreateVehicleHandles(rootVeh) : null;
            bool isAirVeh = rootVh != null ? rootVh.IsAir : (vehAlive && rootVeh.IsAirVehicle());
            bool isStaticEmplacement = rootVh != null ? rootVh.IsStaticEmplacement : (vehAlive && rootVeh.IsStatic());
            if (VisionConfig.EnableWallShootingPrevention.Value && !isAirVeh && !isIndirectShot && !isStaticEmplacement && fireDir.y < 0.22f)
            {
                Transform ignoreRoot = rootVh != null && AiCore.IsUnityAlive(rootVh.RootTr)
                    ? rootVh.RootTr
                    : (vehAlive && AiCore.IsUnityAlive(rootVeh.transform)
                        ? rootVeh.transform.root
                        : (AiCore.IsUnityAlive(turret.transform) ? turret.transform.root : null));
                Vector3 pivotPos = AiCore.IsUnityAlive(turret.transform) ? AiCore.FastGetPosition(turret.transform) : firePos;
                if (IsTurretDirectFireBlockedByWall(pivotPos, firePos, fireDir, isAirVeh, isIndirectShot, isExplosive, hasTargetPos, targetDist, ignoreRoot))
                {
                    _turretFFBlockedUntil[turretPtr] = now + 0.30f;
                    WallsBlocked++;
                    return true;
                }
            }

            IntPtr gunnerPtr = AiCore.IsUnityAlive(gunner) ? gunner.Pointer : IntPtr.Zero;
            IntPtr rootVehPtr = vehAlive ? rootVeh.Pointer : IntPtr.Zero;
            int curFrame = AiCore.FastFrameCount;

            // 2. Always check the Human Player first in O(1) so friendly emplacements/turrets never shoot through or mortar the player!
            AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
            if (lp.HasPlayer &&
                !string.IsNullOrEmpty(lp.Faction) &&
                AiCore.AreSameSideFactions(myFaction, lp.Faction))
            {
                if (IsFriendlySoldierInTurretFireDanger(
                    lp.Soldier, lp.SoldierHandles, gunnerPtr, rootVehPtr, curFrame, firePos, fireDir, maxCheckDist,
                    baseConeDeg, isIndirectShot, isExplosive, isPrecisionApCannon, hasTargetPos, targetPos, aiDangerCloseBlast, playerDangerCloseBlast))
                {
                    _turretFFBlockedUntil[turretPtr] = now + 0.25f;
                    FriendlyFirePrevented++;
                    return true;
                }
            }

            // 3. Check all friendly squads in the firing corridor or explosive impact zone
            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount > 0)
            {
                float maxLineRangeSq = (maxCheckDist + 45f) * (maxCheckDist + 45f);
                float maxBlastRangeSq = (maxBlastRadius + 48f) * (maxBlastRadius + 48f);
                var squads = AiCore.WorldSquads;
                var soldiers = AiCore.WorldSoldiers;

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.UnitCount == 0 || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;

                    if (!AiCore.AreSameSideFactions(myFaction, sqSnap.Faction))
                        continue;

                    bool nearLine = !isIndirectShot && AiCore.VecDistSq(in sqSnap.RefPos, in firePos) <= maxLineRangeSq;
                    float blastDx = sqSnap.RefPos.x - targetPos.x;
                    float blastDz = sqSnap.RefPos.z - targetPos.z;
                    float blastSq2D = blastDx * blastDx + blastDz * blastDz;
                    bool nearBlast = hasTargetPos && maxBlastRadius > 0f && blastSq2D <= maxBlastRangeSq;
                    if (!nearLine && !nearBlast)
                        continue;

                    int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                    for (int i = sqSnap.UnitStartIndex; i < end; i++)
                    {
                        ref AiCore.SoldierSnapshot solSnap = ref soldiers[i];
                        if (solSnap.Ptr == gunnerPtr || solSnap.Ref == null)
                            continue;

                        if (IsFriendlySoldierInTurretFireDanger(
                            solSnap.Ref, solSnap.Handles, gunnerPtr, rootVehPtr, curFrame, firePos, fireDir, maxCheckDist,
                            baseConeDeg, isIndirectShot, isExplosive, isPrecisionApCannon, hasTargetPos, targetPos, aiDangerCloseBlast, playerDangerCloseBlast))
                        {
                            _turretFFBlockedUntil[turretPtr] = now + 0.25f;
                            FriendlyFirePrevented++;
                            return true;
                        }
                    }
                }
            }

            _turretFFBlockedUntil.Remove(turretPtr);
            return false;
        }

        private static bool IsFriendlySoldierInTurretFireDanger(
            Soldier friend,
            AiCore.SoldierFastHandles fHandles,
            IntPtr gunnerPtr,
            IntPtr rootVehPtr,
            int curFrame,
            Vector3 firePos,
            Vector3 fireDir,
            float maxCheckDist,
            float baseConeDeg,
            bool isIndirect,
            bool isExplosive,
            bool isPrecisionApCannon,
            bool hasTargetPos,
            Vector3 targetPos,
            float aiDangerCloseBlast,
            float playerDangerCloseBlast)
        {
            if (fHandles == null)
                fHandles = AiCore.IsUnityAlive(friend) ? AiCore.GetOrCreateSoldierHandles(friend) : null;
            if (fHandles == null || !AiCore.IsUnityNativePtrAlive(fHandles.Ptr) || !AiCore.IsAliveFast(fHandles) || fHandles.Ptr == gunnerPtr || !AiCore.IsUnityAlive(fHandles.Tr))
                return false;

            if (rootVehPtr != IntPtr.Zero && AiCore.IsOnVehicleFast(fHandles.Ref))
            {
                AiCore.VehicleFastHandles fVehH = AiCore.GetCachedCurrentVehicleHandles(fHandles, AiCore.FastTime);
                if (fVehH != null && fVehH.Ptr == rootVehPtr)
                    return false;
            }

            bool isPlayer = AiCore.IsAnyHumanPlayerSoldier(fHandles);
            Vector3 basePos = AiCore.GetCachedPosition(fHandles, curFrame);
            Vector3 chestPos = AiCore.Vec3(basePos.x, basePos.y + (fHandles.Ref.m_pose == SoldierPose.Prone ? 0.32f : 0.95f), basePos.z);
            Vector3 feetPos = AiCore.Vec3(basePos.x, basePos.y + 0.45f, basePos.z);

            // A. Danger-Close Explosive Blast Radius around the target impact point (3D + sloped-terrain XZ check for indirect mortars)
            float blastR = isPlayer ? playerDangerCloseBlast : aiDangerCloseBlast;
            if (hasTargetPos && blastR > 0f)
            {
                float blastRSq = blastR * blastR;
                Vector3 impDelta = AiCore.VecSub(in chestPos, in targetPos);
                if (AiCore.VecSqrMag(in impDelta) <= blastRSq)
                    return true;

                if ((isIndirect || isExplosive) && AiCore.Abs(impDelta.y) <= (isIndirect ? 14.0f : 6.0f))
                {
                    if ((impDelta.x * impDelta.x + impDelta.z * impDelta.z) <= blastRSq)
                        return true;
                }
            }

            Vector3 toFriend = AiCore.VecSub(in chestPos, in firePos);
            float distSq = AiCore.VecSqrMag(in toFriend);
            if (distSq < 0.04f)
                return false;

            float dist = AiCore.Sqrt(distSq);

            // B. Point-Blank Muzzle Danger Zone (explosive muzzle blast wedge vs tight small-arms barrel lane)
            float closeMuzzleDist = isExplosive ? 3.5f : 2.8f;
            float closeMuzzleHalfAngle = isExplosive ? 45.0f : 18.0f;
            if (dist <= closeMuzzleDist && AiCore.VecAngle(in fireDir, in toFriend) <= closeMuzzleHalfAngle)
                return true;

            // C. Direct Line-of-Fire Corridor & Cone
            if (!isIndirect && dist <= maxCheckDist)
            {
                float along = AiCore.VecDot(in toFriend, in fireDir);
                if (along > 0.4f && along <= maxCheckDist)
                {
                    Vector3 rayPt = AiCore.VecAddScaled(in firePos, in fireDir, along);
                    float minPerp3D = AiCore.Min(AiCore.VecDist(in rayPt, in chestPos), AiCore.VecDist(in rayPt, in feetPos));
                    float flatDx = rayPt.x - chestPos.x;
                    float flatDz = rayPt.z - chestPos.z;
                    float flatPerp2D = MathF.Sqrt(flatDx * flatDx + flatDz * flatDz);
                    SoldierPose fPose = fHandles.Ref.m_pose;
                    float friendHeadY = basePos.y + (fPose == SoldierPose.Prone ? 0.50f : (fPose == SoldierPose.Crouch ? 1.25f : 1.78f));
                    float angleDeg = AiCore.VecAngle(in fireDir, in toFriend);
                    if (VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(
                            isPlayer, isExplosive, isPrecisionApCannon,
                            along, maxCheckDist, fireDir.y, rayPt.y,
                            basePos.y, friendHeadY, minPerp3D, flatPerp2D, angleDeg, baseConeDeg))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsFriendlySoldierInTurretFireDanger(
            Soldier friend,
            AiCore.SoldierFastHandles fHandles,
            IntPtr gunnerPtr,
            IntPtr rootVehPtr,
            int curFrame,
            Vector3 firePos,
            Vector3 fireDir,
            float maxCheckDist,
            float baseConeDeg,
            bool isIndirect,
            bool isExplosive,
            bool hasTargetPos,
            Vector3 targetPos,
            float dangerCloseBlastRadius)
        {
            return IsFriendlySoldierInTurretFireDanger(
                friend, fHandles, gunnerPtr, rootVehPtr, curFrame, firePos, fireDir, maxCheckDist,
                baseConeDeg, isIndirect, isExplosive, isPrecisionApCannon: false, hasTargetPos, targetPos,
                aiDangerCloseBlast: dangerCloseBlastRadius,
                playerDangerCloseBlast: dangerCloseBlastRadius + 6.0f);
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.UnitCanChangeCover))]
        public static class Squad_UnitCanChangeCover_Patch
        {
            public static void Postfix(Soldier __0, ref bool __result)
            {
                try
                {
                    if (!__result || !VisionConfig.EnableMod.Value || __0 == null)
                        return;

                    IntPtr ptr = __0.Pointer;
                    float now = Time.time;
                    if (IsActivelyHeadingToEmplacement(__0, now))
                    {
                        __result = false;
                        return;
                    }

                    IntPtr destPtr = AiCore.GetRawTargetDestinationPtr(__0);
                    if (AiCore.IsVehicleRepairOrMedicHealDestPtr(destPtr))
                    {
                        __result = false;
                        return;
                    }

                    AiCore.TryGetSoldierHandles(ptr, out var coverHandles);

                    float supp = __0.GetSuppressionValue();
                    IntPtr curVisPtr = (coverHandles == null || coverHandles.Ai == null)
                        ? IntPtr.Zero
                        : AiCore.GetRawVisibleTargetPtr(coverHandles.Ai);

                    if (!__0.IsSquadLeader() && coverHandles != null && coverHandles.Tr != null)
                    {
                        Squad followSq = AiCore.GetCachedSquad(coverHandles, now) ?? __0.joinedSquad;
                        if (followSq != null &&
                            followSq.order == Order.follow &&
                            followSq.Leader != null &&
                            followSq.Leader.IsAlive &&
                            AiCore.IsAnyHumanPlayerSoldier(followSq.Leader) &&
                            followSq.Leader.transform != null)
                        {
                            Vector3 myPos = coverHandles.Tr.position;
                            Vector3 ldrPos = followSq.Leader.transform.position;
                            float distSq = AiCore.VecDistSq(in myPos, in ldrPos);
                            if (CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(
                                    true,
                                    AiCore.IsHumanSoldierAfk(followSq.Leader, now, 25.0f),
                                    distSq,
                                    __0.isBleeding,
                                    AiCore.IsReloadingFast(__0),
                                    supp))
                            {
                                coverHandles.Stance.LocalCoverProtectedUntil = 0f;
                                coverHandles.Stance.CoverSettledUntil = 0f;
                                coverHandles.Stance.CoverArrivedTime = 0f;
                                coverHandles.Stance.SettledCoverPtr = IntPtr.Zero;
                                coverHandles.Goap.Plan.LockUnitCoverChange = false;
                                coverHandles.Stance.NoLocalCoverUntil = AiCore.Max(coverHandles.Stance.NoLocalCoverUntil, now + 3.0f);
                                coverHandles.Stance.NextLocalCoverSeekTime = AiCore.Max(coverHandles.Stance.NextLocalCoverSeekTime, now + 3.0f);
                                return;
                            }
                        }
                    }

                    Squad sqPeek = (coverHandles != null && coverHandles.Tr != null)
                        ? (AiCore.GetCachedSquad(coverHandles, now) ?? __0.joinedSquad)
                        : null;
                    bool hasSqPeek = sqPeek != null && sqPeek.Pointer != IntPtr.Zero;
                    bool allowDefenderContestCheck = false;
                    if (!__0.isBleeding && supp < 48.0f && hasSqPeek && _squadBlackboards.TryGetValue(sqPeek.Pointer, out SquadBlackboard peekBoard))
                    {
                        allowDefenderContestCheck = peekBoard.IsDefendingObjective && peekBoard.IsObjectiveTickingAgainstUs(now);
                    }

                    // Release stale post-combat cover locks immediately when an unengaged attacker falls
                    // outside their squad's move order area (even during squad-level combat) or when a calm
                    // non-defender squad re-orients > 105 deg!
                    if (!__0.isBleeding &&
                        ((supp < 22.0f && curVisPtr == IntPtr.Zero) || allowDefenderContestCheck) &&
                        coverHandles != null &&
                        coverHandles.Tr != null)
                    {
                        Squad sq = sqPeek;
                        if (hasSqPeek)
                        {
                            bool engagedOrUnderFire =
                                now < coverHandles.Vision.UnderFireUntil ||
                                (coverHandles.Stance.LastCoverEngageTime > 0f &&
                                 now - coverHandles.Stance.LastCoverEngageTime <= 6.0f);
                            bool intactCover = AiCore.ResolveTargetDestination(coverHandles) == AiCore.CachedDestKind.CombatCover &&
                                               AiCore.IsCombatCoverIntact(coverHandles.CachedCover);
                            bool localThreatBreak = VeteranAndTacticsPatches.CheckLocalDirectionalCoverBreakThreat(__0, coverHandles, now);
                            float minAttackerDwell = CoverAndStancePolicy.ComputeAttackerCoverMinDwell(
                                engagedOrUnderFire, VeteranAndTacticsPatches.GetCoverDisciplineHoldScale());
                            bool holdingMinAttackerDwell = intactCover &&
                                                           !localThreatBreak &&
                                                           coverHandles.Stance.CoverArrivedTime > 0f &&
                                                           (now - coverHandles.Stance.CoverArrivedTime) < minAttackerDwell;

                            bool inOrderArea = sq.IsInsideMoveOrderArea(coverHandles.Tr.position);
                            bool outsideOrderArea = !engagedOrUnderFire && !inOrderArea;
                            string fac = AiCore.GetCachedFaction(coverHandles, now);
                            bool isTrueDefender = VeteranAndTacticsPatches.IsSquadActivelyDefendingHeldObjective(sq, fac);
                            bool isDefOrVantage = isTrueDefender ||
                                                  (intactCover &&
                                                   VeteranAndTacticsPatches.IsCoverSpotVantageOrWindow(coverHandles.CachedCover, coverHandles.Tr.position));

                            var curAct = coverHandles.Emergent.HasDecision
                                ? coverHandles.Emergent.CurrentDecision.Step0
                                : EmergentEngine.EmergentActionId.None;
                            bool keepSpecialTask =
                                coverHandles.MoveOverride.Kind == AiCore.BotMoveOverrideKind.CasualtyDrag ||
                                coverHandles.Goap.Plan.IsEvacuatingBailedCrew ||
                                curAct == EmergentEngine.EmergentActionId.ResupplyAmmo ||
                                curAct == EmergentEngine.EmergentActionId.MaintainRadioLink ||
                                curAct == EmergentEngine.EmergentActionId.LiberatePrisoner;

                            bool hasSquadBoard = _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard cb);
                            SquadTask sqCurTask = sq.currentTask;
                            bool objTickingAgainst = hasSquadBoard && cb.IsObjectiveTickingAgainstUs(now);
                            float objZoneMargin = objTickingAgainst ? 1.0f : 1.20f;
                            bool inObjZone = (sqCurTask == null || sqCurTask.Pointer == IntPtr.Zero)
                                ? inOrderArea
                                : sqCurTask.IsInsideTaskArea(coverHandles.Tr.position, objZoneMargin);
                            bool criticalContest = objTickingAgainst && cb.ObjectiveCaptureProgress >= 0.20f;

                            bool isFortifiedCover = intactCover &&
                                                    coverHandles.CachedCover != null &&
                                                    coverHandles.CachedCover.Pointer != IntPtr.Zero &&
                                                    VeteranAndTacticsPatches.GetOrCacheStaticCoverMeta(coverHandles.CachedCover, coverHandles.CachedCover.Pointer).IsFortifiedOrTrench;
                            bool anchoredBeach = AiCore.IsDefenderAnchoredOverlookingActiveBeach(
                                sq, coverHandles.Tr.position, isTrueDefender, intactCover, isFortifiedCover);
                            bool anchoredFortified = anchoredBeach ||
                                                     AiCore.IsDefenderAnchoredInFortifiedPosition(
                                                         sq, coverHandles.Tr.position, isTrueDefender, intactCover, isFortifiedCover);

                            if (CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(
                                    isTrueDefender, inOrderArea, inObjZone, objTickingAgainst, engagedOrUnderFire, holdingMinAttackerDwell,
                                    keepSpecialTask || (isTrueDefender && objTickingAgainst && supp >= 48.0f),
                                    anchoredBeach, anchoredFortified, criticalContest) &&
                                (!(isTrueDefender && objTickingAgainst && !inObjZone) ||
                                 EmergentRuntimeBridge.TryAuthorizeDefenderCoverReleaseForContest(__0, coverHandles, sq, sqCurTask, fac, cb.ObjectiveCaptureProgress, isFortifiedCover, now)))
                            {
                                coverHandles.Stance.LocalCoverProtectedUntil = 0f;
                                coverHandles.Stance.CoverSettledUntil = 0f;
                                coverHandles.Stance.CoverArrivedTime = 0f;
                                coverHandles.Stance.SettledCoverPtr = IntPtr.Zero;
                                coverHandles.Goap.Plan.LockUnitCoverChange = false;
                                coverHandles.Stance.NoLocalCoverUntil = AiCore.Max(coverHandles.Stance.NoLocalCoverUntil, now + 4.5f);
                                coverHandles.Stance.NextLocalCoverSeekTime = AiCore.Max(coverHandles.Stance.NextLocalCoverSeekTime, now + 4.5f);
                                return;
                            }

                            bool hasActiveSquadThreat = hasSquadBoard && cb.HasActiveThreat;
                            if (supp < 5.0f && !hasActiveSquadThreat)
                            {
                                if (holdingMinAttackerDwell)
                                {
                                    __result = false;
                                    return;
                                }

                                // Defenders & vantage overwatch bots stay committed on intact cover until timer expires or local directional threat hits.
                                if (isDefOrVantage && intactCover && !localThreatBreak && now < coverHandles.Stance.CoverSettledUntil)
                                {
                                    __result = false;
                                    return;
                                }

                                bool staleCoverAngle = false;
                                if (!outsideOrderArea &&
                                    !engagedOrUnderFire &&
                                    !isDefOrVantage &&
                                    now >= coverHandles.Stance.CoverSettledUntil &&
                                    intactCover &&
                                    coverHandles.CachedCover != null &&
                                    coverHandles.CachedCover.localLookAngleWideness < 165f)
                                {
                                    Vector3 sqDir = sq.formationDirection;
                                    sqDir.y = 0f;
                                    Vector3 covFwd = coverHandles.CachedCover.GetLookRotation() * Vector3.forward;
                                    covFwd.y = 0f;
                                    if (sqDir.sqrMagnitude > 0.01f && covFwd.sqrMagnitude > 0.01f &&
                                        Vector3.Angle(covFwd, sqDir) > 105.0f)
                                    {
                                        staleCoverAngle = true;
                                    }
                                }

                                if (staleCoverAngle && (localThreatBreak || !intactCover) && !keepSpecialTask)
                                {
                                    coverHandles.Stance.LocalCoverProtectedUntil = 0f;
                                    coverHandles.Goap.Plan.LockUnitCoverChange = false;
                                    return;
                                }
                            }
                        }
                    }

                    if (coverHandles != null &&
                        (coverHandles.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex ||
                         coverHandles.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade) &&
                        now < coverHandles.MoveOverride.ExpireTime)
                    {
                        __result = false;
                        return;
                    }

                    if (coverHandles != null &&
                        (now < coverHandles.Stance.LocalCoverProtectedUntil || now < coverHandles.Stance.CoverSettledUntil))
                    {
                        __result = false;
                        return;
                    }

                    if (HasActiveGoapCoverLock(ptr, now))
                    {
                        __result = false;
                    }
                }
                catch { }
            }
        }

        internal static bool IsTaskPtrInCurrentPhaseObjectives(IntPtr taskPtr, out bool hasActivePhaseObjectives)
        {
            hasActivePhaseObjectives = false;
            if (taskPtr == IntPtr.Zero)
                return false;

            BattleManager bm = BattleManager.instance;
            BattlePhase phase = AiCore.TryGetCurrentBattlePhase(bm);
            var phaseObjs = phase != null ? phase.objectives : null;
            if (phaseObjs == null)
                return false;

            int pLen = phaseObjs.Length;
            for (int i = 0; i < pLen; i++)
            {
                MissionObjective o = phaseObjs[i];
                if (o == null || o.Pointer == IntPtr.Zero)
                    continue;
                MissionTask ot = o.missionTask;
                if (ot == null || ot.Pointer == IntPtr.Zero)
                    continue;
                hasActivePhaseObjectives = true;
                if (ot.Pointer == taskPtr)
                    return true;
            }
            return false;
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.SquadLeaderRoutine))]
        public static class Squad_SquadLeaderRoutine_Patch
        {
            public static bool Prefix(Squad __instance, Soldier __0, ref bool __1, out long __state)
            {
                // Vanilla SquadLeaderRoutine executes 8x CoverManager octree + pathfinding queries in a single frame.
                // Flag the frame so WorldSnapshot, MacroDirector, CleanupDictionaries, and flank octree scans shift to clean frames!
                AiCore.NotifyHeavyWorkThisFrame();
                __state = HitchProfiler.BeginTopLevel();

                try
                {
                    if (VisionConfig.EnableMod.Value &&
                        __instance != null &&
                        __instance.Pointer != IntPtr.Zero &&
                        !AiCore.IsAnyHumanPlayerSoldier(__instance.Leader))
                    {
                        float now = Time.time;
                        IntPtr sqPtr = __instance.Pointer;
                        SquadTask curTask = __instance.currentTask;
                        MissionTask curMt = (curTask != null && curTask.Pointer != IntPtr.Zero) ? curTask.TryCast<MissionTask>() : null;
                        bool isConquerTask = curMt != null && curTask.TryCast<MissionTaskConquerArea>() != null;
                        bool isFrontlineTask = !isConquerTask && curMt != null && curTask.TryCast<MissionTaskPushFrontline>() != null;
                        bool curTaskEnabled = curMt == null || curMt.IsTaskEnabled();
                        bool hasActivePhaseObjs = false;
                        bool curTaskInActivePhase = !(isConquerTask || isFrontlineTask) || IsTaskPtrInCurrentPhaseObjectives(curTask.Pointer, out hasActivePhaseObjs);
                        bool isRetiredMissionTask = CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(
                            curMt != null,
                            curTaskEnabled,
                            isConquerTask || isFrontlineTask,
                            hasActivePhaseObjs,
                            curTaskInActivePhase);

                        if (isRetiredMissionTask)
                        {
                            __instance.timed_order_end = 0f;
                            _garrisonAssignedObjectiveBySquad.Remove(sqPtr);
                        }

                        // Prevent native Leader_OrderAttackCurrentTask (which ignores timed_order_end and Order.follow!)
                        // from overwriting active mod Fighting Withdrawals, Follow Columns, Hillside Detours, Hammer Pincers,
                        // or properly stationed Conquest garrisons every ~0.8s!
                        if (__1 && !isRetiredMissionTask)
                        {
                            bool holdingHammerFlank =
                                __instance.order == Order.attackFromSide &&
                                _squadBlackboards.TryGetValue(sqPtr, out SquadBlackboard flkB) &&
                                flkB.NetDirective == SquadNetDirective.Hammer_WideFlankEnvelopment &&
                                now < flkB.NetDirectiveExpireTime &&
                                (!AiCore.IsUnityAlive(__instance.Leader) ||
                                 !AiCore.IsUnityAlive(__instance.Leader.transform) ||
                                 (__instance.Leader.transform.position - flkB.NetDirectiveTargetPos).sqrMagnitude > 22.0f * 22.0f);

                            bool holdingActiveFlankWaypoint =
                                __instance.order == Order.attackFromSide &&
                                AiCore.TryResolveSquadActiveFlankWaypoint(__instance, now, out _, out _);

                            bool holdingActiveDefenseOrder = false;
                            if (__instance.order == Order.defend &&
                                !__instance.InChargeTime() &&
                                !IsSquadOnRetreatTask(__instance) &&
                                __0 != null && __0.Pointer != IntPtr.Zero &&
                                AiCore.IsUnityAlive(__0.transform))
                            {
                                string ldrFac = AiCore.GetCachedFaction(__0);
                                if (IsSquadActivelyDefendingHeldObjective(__instance, ldrFac))
                                {
                                    Vector3 ldrPos = AiCore.FastGetPosition(__0.transform);
                                    bool nearDefObj = curTask == null || curTask.Pointer == IntPtr.Zero ||
                                                      curTask.IsInsideTaskArea(ldrPos, 1.35f) ||
                                                      (__instance.IsInsideMoveOrderArea(ldrPos) &&
                                                       curTask.IsInsideTaskArea(__instance.moveOrderPosition, 1.35f));
                                    if (nearDefObj && __instance.units != null)
                                    {
                                        var defUnits = __instance.units;
                                        for (int di = 0; di < defUnits.Count; di++)
                                        {
                                            Soldier du = defUnits[di];
                                            if (du != null && du.Pointer != IntPtr.Zero && !du.IsDead && du.HasDestinationAssigned)
                                            {
                                                holdingActiveDefenseOrder = true;
                                                break;
                                            }
                                        }
                                    }
                                }
                            }

                            bool holdTimedOrder =
                                __instance.timed_order_end > now ||
                                holdingHammerFlank ||
                                holdingActiveFlankWaypoint ||
                                holdingActiveDefenseOrder ||
                                IsSquadVehicleSeekingRepairStation(__instance) ||
                                IsSquadVehicleAnsweringTankSupport(__instance) ||
                                IsSquadVehicleHoldingObjectiveStandoff(__instance) ||
                                (_garrisonAssignedObjectiveBySquad.TryGetValue(sqPtr, out IntPtr garPtr) &&
                                 AiCore.GetRawSquadCurrentTaskPtr(__instance) == garPtr &&
                                 __instance.order == Order.defend &&
                                 !__instance.HoldFire);

                            if (holdTimedOrder)
                            {
                                __1 = false;
                            }
                        }

                        // Vanilla Squad.SquadLeaderRoutine checks GetTaskCompletationPercentage() >= 1.0f BEFORE
                        // TaskCanStillAttract(), which immediately calls CalculateSquadTask() on captured A while
                        // another phase objective B is open — wiping defender retake orders and looping "attackThere"!
                        if (!isRetiredMissionTask &&
                            isConquerTask &&
                            __0 != null &&
                            __0.Pointer != IntPtr.Zero &&
                            __0.joinedSquad != null &&
                            !__0.IsCharging())
                        {
                            float compPct = curTask.GetTaskCompletationPercentage();
                            if (compPct >= 0.9999f)
                            {
                                bool stillAttracts = __instance.TaskCanStillAttract(__0.faction);
                                if (CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(
                                        isCharging: false,
                                        hasCurrentTask: true,
                                        isConquerAreaTask: true,
                                        completionPct: compPct,
                                        taskCanStillAttract: stillAttracts,
                                        leaderIsHumanPlayer: false,
                                        isTaskEnabled: curTaskEnabled,
                                        isTaskInActivePhase: !hasActivePhaseObjs || curTaskInActivePhase))
                                {
                                    __0.joinedSquad.UpdateSquadData();
                                    if (__1)
                                        __instance.Leader_OrderAttackCurrentTask(__0);
                                    __instance.OrderLeaveAllVehiclesAndCovers(false, true, false);
                                    Spottable bestEnemy = __0.GetCurrentBestVisibleEnemy();
                                    if (bestEnemy != null && bestEnemy.Pointer != IntPtr.Zero)
                                        ResourcesManager.TrySpotSquad(bestEnemy, __0);
                                    return false;
                                }
                            }
                        }
                    }
                }
                catch { }
                return true;
            }

            public static void Finalizer(long __state)
            {
                HitchProfiler.End(HitchBucket.VanSquadLeaderRtn, __state);
            }
        }

        [HarmonyPatch(typeof(ResourcesManager), nameof(ResourcesManager.TrySpotSquad))]
        public static class ResourcesManager_TrySpotSquad_Patch
        {
            public static bool Prefix(Spottable __0, Soldier __1, ref bool __result)
            {
                if (ReferenceEquals(__0, null) || __0.Pointer == IntPtr.Zero)
                {
                    __result = false;
                    return false;
                }
                if (!EvaluateTrySpotSquadPrefix(__0.Pointer, __0, __1, out bool forcedResult))
                {
                    __result = forcedResult;
                    return false;
                }
                return true;
            }

            private static bool EvaluateTrySpotSquadPrefix(IntPtr bestEnemyPtr, Spottable bestEnemyOrNull, Soldier __1, out bool __result)
            {
                __result = false;
                if (bestEnemyPtr == IntPtr.Zero ||
                    ReferenceEquals(__1, null) || __1 == null || __1.Pointer == IntPtr.Zero ||
                    __1.joinedSquad == null)
                {
                    return false;
                }

                if (!AiCore.IsInMultiplayerRoom())
                    return true;

                SyncSoldier spotterSyncher = __1.GetSyncher();
                bool validSpotterSyncher = !ReferenceEquals(spotterSyncher, null) && spotterSyncher != null && spotterSyncher.Pointer != IntPtr.Zero;

                Soldier enemySoldier = AiCore.TryGetSoldierHandles(bestEnemyPtr, out AiCore.SoldierFastHandles enemySolH) && enemySolH != null
                    ? enemySolH.Ref
                    : (bestEnemyOrNull ?? AiCore.GetCachedSpottableByPtr(bestEnemyPtr))?.TryCast<Soldier>();
                if (!ReferenceEquals(enemySoldier, null) && enemySoldier != null && enemySoldier.Pointer != IntPtr.Zero)
                {
                    Squad enemySq = enemySoldier.joinedSquad;
                    if (ReferenceEquals(enemySq, null) || enemySq == null || enemySq.Pointer == IntPtr.Zero)
                        return false;

                    SyncSoldier enemySyncher = enemySoldier.GetSyncher();
                    if (!validSpotterSyncher || ReferenceEquals(enemySyncher, null) || enemySyncher == null || enemySyncher.Pointer == IntPtr.Zero)
                    {
                        __result = enemySq.MarkSquad(__1);
                        return false;
                    }
                    return true;
                }

                Vehicle enemyVeh = AiCore.TryGetVehicleHandles(bestEnemyPtr, out AiCore.VehicleFastHandles enemyVehH) && enemyVehH != null
                    ? enemyVehH.Ref
                    : (bestEnemyOrNull ?? AiCore.GetCachedSpottableByPtr(bestEnemyPtr))?.TryCast<Vehicle>();
                if (!ReferenceEquals(enemyVeh, null) && enemyVeh != null && enemyVeh.Pointer != IntPtr.Zero)
                {
                    Squad vehSq = enemyVeh.GetSquadInside();
                    if (ReferenceEquals(vehSq, null) || vehSq == null || vehSq.Pointer == IntPtr.Zero)
                        return false;

                    Soldier vehLeader = vehSq.Leader;
                    SyncSoldier leaderSyncher = (!ReferenceEquals(vehLeader, null) && vehLeader != null && vehLeader.Pointer != IntPtr.Zero)
                        ? vehLeader.GetSyncher()
                        : null;

                    if (!validSpotterSyncher || ReferenceEquals(leaderSyncher, null) || leaderSyncher == null || leaderSyncher.Pointer == IntPtr.Zero)
                    {
                        __result = vehSq.MarkSquad(__1);
                        return false;
                    }
                    return true;
                }

                return true;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.TaskCanStillAttract))]
        [CompatDomain(CompatYieldFlags.MacroObjectiveDirector)]
        public static class Squad_TaskCanStillAttract_Patch
        {
            private static bool ShouldHoldNewCaptureSquadBriefly(Squad sq, string faction, IntPtr taskPtr, MissionObjective capturedObj)
            {
                if (VisionConfig.InvaderFlagGarrisonMode != null && VisionConfig.InvaderFlagGarrisonMode.Value == 0)
                    return false;

                if (AiCore.HasAnyHumanPlayerInSquad(sq) || AiCore.IsTrueVehicleCrewSquad(sq))
                    return false;

                Soldier leader = sq.Leader;
                if (leader == null ||
                    leader.Pointer == IntPtr.Zero ||
                    !leader.IsAlive ||
                    leader.transform == null ||
                    AiCore.IsSoldierInVehicleOrTransition(leader))
                {
                    return false;
                }

                foreach (var kv in _garrisonAssignedObjectiveBySquad)
                {
                    if (kv.Value == taskPtr)
                        return false;
                }

                Vector3 leaderPos = leader.transform.position;
                float holdR = Mathf.Max(32.0f, capturedObj.objectiveRadius + 14.0f);
                if (!capturedObj.IsInsideObjectiveArea(leaderPos, 1.35f) &&
                    (leaderPos - capturedObj.GetTaskPosition()).sqrMagnitude > holdR * holdR)
                {
                    return false;
                }

                int facGroundSquads = 0;
                int wsCount = AiCore.WorldSquadCount;
                var wsArr = AiCore.WorldSquads;
                for (int s = 0; s < wsCount; s++)
                {
                    ref AiCore.SquadSnapshot ws = ref wsArr[s];
                    if (ws.LeaderIsAlive &&
                        ws.UnitCount > 0 &&
                        !ws.IsVehicleCrew &&
                        !string.IsNullOrEmpty(ws.Faction) &&
                        AiCore.AreSameSideFactions(faction, ws.Faction))
                    {
                        facGroundSquads++;
                        if (facGroundSquads >= 2)
                            return true;
                    }
                }
                return false;
            }

            public static void Postfix(Squad __instance, string __0, ref bool __result)
            {
                try
                {
                    IntPtr taskPtr = AiCore.GetRawSquadCurrentTaskPtr(__instance);
                    if (!VisionConfig.EnableMod.Value || taskPtr == IntPtr.Zero)
                    {
                        return;
                    }
                    bool macroEnabled = ModCompat.IsEnabled(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector);
                    bool isGarrisonAssigned =
                        macroEnabled &&
                        _garrisonAssignedObjectiveBySquad.TryGetValue(__instance.Pointer, out IntPtr garrisonObjPtr) &&
                        taskPtr == garrisonObjPtr;

                    // Fix vanilla Dynamic Operations bug: BattleManager.ActiveObjectives(false) skips any MissionObjectiveScripted
                    // where both canAttractAllies == false && canAttractAxis == false, causing Squad.TaskCanStillAttract (0x18080B170)
                    // to fall through and return TRUE forever when a Lua phase/wave script deactivates an objective!
                    var scriptedList = MissionObjectiveScripted.scriptedMissionObjectives;
                    if (scriptedList != null)
                    {
                        int sCount = scriptedList.Count;
                        for (int i = 0; i < sCount; i++)
                        {
                            MissionObjectiveScripted sObj = scriptedList[i];
                            if (sObj != null && sObj.missionTask != null && sObj.missionTask.Pointer == taskPtr)
                            {
                                if (!sObj.IsSettedUp() ||
                                    sObj.IsSecured() ||
                                    !sObj.missionTask.IsTaskEnabled() ||
                                    (!sObj.canAttractAllies && !sObj.canAttractAxis))
                                {
                                    __result = false;
                                    return;
                                }

                                if (isGarrisonAssigned)
                                {
                                    __result = true;
                                    return;
                                }

                                if (__result && !string.IsNullOrEmpty(__0) && !sObj.CanAttractFaction(__0))
                                {
                                    if (macroEnabled)
                                    {
                                        BattleManager sBm = BattleManager.instance;
                                        BattleData sBd = sBm != null ? sBm.battleData : null;
                                        if (AiCore.ClassifyMissionObjectiveForFaction(sObj, __0, sBd, out bool sHeld, out _, out _) && sHeld)
                                        {
                                            bool hasOtherAttract = false;
                                            for (int j = 0; j < sCount; j++)
                                            {
                                                if (j == i) continue;
                                                MissionObjectiveScripted other = scriptedList[j];
                                                if (other != null &&
                                                    other.Pointer != IntPtr.Zero &&
                                                    other.IsSettedUp() &&
                                                    !other.IsSecured() &&
                                                    other.missionTask != null &&
                                                    other.missionTask.IsTaskEnabled() &&
                                                    other.CanAttractFaction(__0))
                                                {
                                                    hasOtherAttract = true;
                                                    break;
                                                }
                                            }
                                            if (hasOtherAttract && ShouldHoldNewCaptureSquadBriefly(__instance, __0, taskPtr, sObj))
                                            {
                                                __result = true;
                                                return;
                                            }
                                        }
                                    }
                                    __result = false;
                                }
                                return;
                            }
                        }
                    }

                    SquadTask rawCurTask = __instance.currentTask;
                    MissionTask curMt = (rawCurTask != null && rawCurTask.Pointer != IntPtr.Zero) ? rawCurTask.TryCast<MissionTask>() : null;
                    if (curMt != null && curMt.Pointer != IntPtr.Zero)
                    {
                        bool mtEnabled = curMt.IsTaskEnabled();
                        bool isPhaseBacked = curMt.TryCast<MissionTaskConquerArea>() != null || curMt.TryCast<MissionTaskPushFrontline>() != null;
                        bool hasActivePhaseObjs = false;
                        bool inActivePhase = !isPhaseBacked || IsTaskPtrInCurrentPhaseObjectives(taskPtr, out hasActivePhaseObjs);
                        if (CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(
                                true,
                                mtEnabled,
                                isPhaseBacked,
                                hasActivePhaseObjs,
                                inActivePhase))
                        {
                            _garrisonAssignedObjectiveBySquad.Remove(__instance.Pointer);
                            __result = false;
                            return;
                        }
                    }

                    if (!__result && isGarrisonAssigned)
                    {
                        __result = true;
                        return;
                    }

                    // Close the 0-6s capture-flip window AND keep Defender retake tasks active on Classic Operation
                    // (MissionTaskConquerArea) while another phase objective remains open.
                    if (!__result &&
                        !isGarrisonAssigned &&
                        !string.IsNullOrEmpty(__0) &&
                        macroEnabled &&
                        !AiCore.IsAnyHumanPlayerSoldier(__instance.Leader) &&
                        !AiCore.IsTrueVehicleCrewSquad(__instance))
                    {
                        BattleManager bm = BattleManager.instance;
                        BattlePhase phase = AiCore.TryGetCurrentBattlePhase(bm);
                        var phaseObjs = phase != null ? phase.objectives : null;
                        if (phaseObjs != null)
                        {
                            MissionObjective matchedObj = null;
                            bool hasOtherUnheld = false;
                            int pLen = phaseObjs.Length;
                            for (int i = 0; i < pLen; i++)
                            {
                                MissionObjective o = phaseObjs[i];
                                if (o == null || o.Pointer == IntPtr.Zero || o.gameObject == null || !o.gameObject.activeInHierarchy)
                                    continue;
                                MissionTask ot = o.missionTask;
                                if (ot == null || ot.Pointer == IntPtr.Zero || !ot.IsTaskEnabled())
                                    continue;

                                if (ot.Pointer == taskPtr)
                                    matchedObj = o;
                                else if (!o.IsSecured())
                                    hasOtherUnheld = true;
                            }

                            if (matchedObj != null &&
                                hasOtherUnheld &&
                                matchedObj.IsSecured() &&
                                matchedObj.missionTask.TryCast<MissionTaskConquerArea>() != null)
                            {
                                string invFac = matchedObj.GetSecuredFaction();
                                if (string.IsNullOrEmpty(invFac) && bm != null && bm.battleData != null)
                                    invFac = bm.battleData.GetInvadersFaction();

                                if (!string.IsNullOrEmpty(invFac))
                                {
                                    if (AiCore.AreSameSideFactions(__0, invFac))
                                    {
                                        if (ShouldHoldNewCaptureSquadBriefly(__instance, __0, taskPtr, matchedObj))
                                            __result = true;
                                    }
                                    else if (AiCore.ShouldAllowDefenderRetakeOnSecuredConquerArea(matchedObj, __0, bm != null ? bm.battleData : null))
                                    {
                                        __result = true;
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }
        }
    }
}
