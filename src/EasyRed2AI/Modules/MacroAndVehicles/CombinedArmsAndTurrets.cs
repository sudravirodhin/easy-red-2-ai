using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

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
        internal static readonly Dictionary<IntPtr, float> _nextArmorDispersionCountTime = new Dictionary<IntPtr, float>(32);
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
            _nextArmorDispersionCountTime.Clear();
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
            AiCore.PruneDict(_nextArmorDispersionCountTime, _seenGroundVehiclePtrs);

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

            return ComputeTurretTargetPriorityScore(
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

        internal static int SelectNextMgSweepClusterIndex(int eligibleCount, int prevCursor)
        {
            if (eligibleCount <= 1)
                return 0;
            int next = prevCursor + 1;
            if (next < 0 || next >= eligibleCount)
                next = 0;
            return next;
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
                if (loneButtonedUpArmor && AiCore.VecAngle(in curFireDir, in dirToCand) > 32.0f)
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

            int nextIdx = SelectNextMgSweepClusterIndex(sweepCount, vh.MgSweepCursor);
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

        internal static bool CanIndirectArtilleryEngageClusterWithoutRadio(bool isIndirectOrArty, bool canDirectlySee)
        {
            // Indirect artillery/SPGs/mortars may still self-defend against enemies in direct optical sight
            // (canDirectlySee == true), but blind over-hill fire must come strictly from confirmed
            // RadioRequest fire missions (FindBestArtilleryRequest) so AiArtilleryFactionCooldownSeconds
            // and external artillery cooldown mods (e.g. ER2 Artillery System Cooldown) are respected.
            return !isIndirectOrArty || canDirectlySee;
        }

        internal static float ComputeTurretTargetPriorityScore(
            float distMeters,
            bool hasHeavyGun,
            bool isVehicle,
            bool targetHasMainTurret,
            bool targetIsAntiTank,
            bool targetIsEmplacedFiringMg,
            bool isPinPoint,
            bool isMarked,
            bool isHalfMarked,
            bool nearRadio,
            bool isEngagingFriendlies,
            float clusterUnitBonus = 0f)
        {
            float distPenalty = distMeters <= 120.0f
                ? (distMeters * 0.14f)
                : (16.8f + (distMeters - 120.0f) * 0.26f);

            float score = clusterUnitBonus - distPenalty;
            if (isVehicle)
            {
                score += hasHeavyGun ? 48.0f : 18.0f;
                if (hasHeavyGun && targetHasMainTurret)
                    score += Mathf.Lerp(95.0f, 0f, Mathf.Clamp01((distMeters - 45.0f) / 115.0f));
                else
                    score += Mathf.Lerp(45.0f, 0f, Mathf.Clamp01((distMeters - 35.0f) / 85.0f));
            }
            else
            {
                score += 10.0f;
                if (targetIsAntiTank && distMeters <= 75.0f)
                    score += Mathf.Lerp(78.0f, 18.0f, Mathf.Clamp01((distMeters - 18.0f) / 57.0f));
                else if (distMeters <= 45.0f)
                    score += Mathf.Lerp(52.0f, 8.0f, Mathf.Clamp01((distMeters - 12.0f) / 33.0f));
                if (targetIsEmplacedFiringMg && distMeters <= 180.0f)
                    score += 26.0f;
            }

            float intelScale = distMeters <= 140.0f
                ? 1.0f
                : Mathf.Lerp(1.0f, 0.45f, Mathf.Clamp01((distMeters - 140.0f) / 160.0f));

            if (isPinPoint) score += 42.0f * intelScale;
            else if (isMarked) score += 34.0f * intelScale;
            else if (isHalfMarked) score += 20.0f * intelScale;

            if (nearRadio) score += 36.0f * intelScale;
            if (isEngagingFriendlies) score += 18.0f * intelScale;

            return score;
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

            // Air Vehicle Defensive Gunners (Tail/Waist/Dorsal): return fire on attacking planes or AA shooters
            if (veh.IsAirVehicle())
            {
                if (vh != null &&
                    now < vh.UnderFireUntil &&
                    AiCore.IsValidAliveSpottable(vh.UnderFireAttacker))
                {
                    Spottable ufAirAtk = vh.UnderFireAttacker;
                    bool shouldSwitch = ReferenceEquals(curTarget, null) ||
                                        !AiCore.IsValidAliveSpottable(curTarget) ||
                                        (!curTarget.IsAirVehicle() && ufAirAtk.IsAirVehicle());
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
                return;
            }

            bool checkFF = VisionConfig.FriendlyFireConeDegrees.Value > 0.1f;
            bool isIndirectOrArty = turret.IsUpIndirectFire() || turret.IsArtillery();
            IntPtr gunnerPtr = gunner != null ? gunner.Pointer : IntPtr.Zero;
            IntPtr turretPtr = turret.Pointer;

            // 1. Sanitize danger-close indirect/artillery targets & radio support requests before vanilla fires into friendlies!
            if (!playerInVeh && checkFF && isIndirectOrArty)
            {
                if (curTarget != null && AiCore.IsValidAliveSpottable(curTarget) && !curTarget.IsAirVehicle())
                {
                    if (AiCore.IsIndirectFireImpactDangerClose(myFaction, curTarget.GetCenterOfUnit(), gunnerPtr, 40.0f, 48.0f))
                    {
                        turretAi.CurrentVisibleTarget = null;
                        curTarget = null;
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

            bool hasActiveUnderFire = vh != null &&
                                      now < vh.UnderFireUntil &&
                                      AiCore.IsValidAliveSpottable(vh.UnderFireAttacker);

            if (curTarget != null)
            {
                if (!AiCore.IsValidAliveSpottable(curTarget))
                {
                    turretAi.CurrentVisibleTarget = null;
                    curTarget = null;
                }
                else
                {
                    if (curTarget.IsAirVehicle())
                        return;

                    Vector3 curCenter = curTarget.GetCenterOfUnit();
                    float curDist = AiCore.VecDist(in firePos, in curCenter);
                    // Never override point-blank direct-fire self-defense
                    if (!isIndirectOrArty && curDist < 32.0f)
                    {
                        _pendingTurretIntercom.Remove(turretPtr);
                        return;
                    }

                    // Never distract from an active close/mid-range duel against an armed enemy vehicle
                    if (curTarget.IsWheeledVehicleOrTank() && curDist < 130.0f)
                    {
                        Vehicle curVeh = curTarget.TryCast<Vehicle>();
                        if (AiCore.IsUnityAlive(curVeh) && AiCore.IsUnityAlive(curVeh.GetMainTurret(false)))
                        {
                            _pendingTurretIntercom.Remove(turretPtr);
                            return;
                        }
                    }
                }
            }

            if (playerInVeh && !hasActiveUnderFire && !isAiSecondaryInPlayerVeh)
                return;

            bool isEnclosedArmorGun = vh != null &&
                                      vh.IsWheeledOrTank &&
                                      !traits.IsExposedCrewSeat &&
                                      !traits.IsAA &&
                                      !isIndirectOrArty;

            bool hasInternalSpotter = true;
            bool hasInfantryEscort = false;
            if ((!playerInVeh || isAiSecondaryInPlayerVeh) && isEnclosedArmorGun)
            {
                if (playerInVeh)
                {
                    hasInternalSpotter = true;
                    hasInfantryEscort = false;
                }
                else
                {
                    AiCore.GetCachedVehicleSpotterStatus(vh, myFaction, now, out hasInternalSpotter, out hasInfantryEscort);
                }
                if (!hasInternalSpotter && !hasInfantryEscort)
                {
                    // Lone buttoned-up tank with dead/missing commander and no nearby friendly infantry escort:
                    // cancel any pending intercom handoff; the gunner can only see inside their narrow gun-sight arc
                    // (except when actively under incoming fire via Step -1 below!).
                    _pendingTurretIntercom.Remove(turretPtr);
                }
                else if (_pendingTurretIntercom.TryGetValue(turretPtr, out PendingTurretIntercomHandoff pending))
                {
                    if (!AiCore.IsValidAliveSpottable(pending.Target) ||
                        (hasActiveUnderFire && vh.UnderFireAttackerPtr != pending.Target.Pointer))
                    {
                        _pendingTurretIntercom.Remove(turretPtr);
                    }
                    else if (now < pending.ReadyTime)
                    {
                        // Commander / infantry escort is actively calling out the flank bearing over intercom/hull phone
                        return;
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
                                        $"{myFaction} {(hasInternalSpotter ? "tank commander" : "infantry escort")} handed off flank target ({pDist:F0}m) to enclosed gunner.");
                                }
                                return;
                            }
                        }
                    }
                }
            }

            bool hasCommanderCupolaSpot = !playerInVeh &&
                                          vh != null &&
                                          vh.CommanderSpottedTarget != null &&
                                          (now - vh.CommanderSpotTime) <= 4.2f &&
                                          AiCore.IsValidAliveSpottable(vh.CommanderSpottedTarget);

            bool combinedArms = ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport);
            if (!combinedArms && !hasCommanderCupolaSpot && !hasActiveUnderFire)
                return;

            if ((!playerInVeh || isAiSecondaryInPlayerVeh) && combinedArms)
                RefreshCombinedArmsIntelIfNeeded();

            turret.CheckBullets(out bool hasHe, out bool hasAp, out bool hasFire, out _);
            float caliber = turret.GetCaliber();
            bool hasHeavyGun = hasHe || hasAp || caliber >= 20.0f;
            bool canDamageLightVehicles = hasHeavyGun || hasFire || caliber >= 12.0f;

            float curScore = curTarget != null
                ? EvaluateExistingTargetPriority(curTarget, myFaction, firePos, hasHeavyGun)
                : -999f;

            float bulletSpeed = turret.GetBulletSpeed();
            float bulletGrav = turret.GetBulletGravity();
            Vector3 curFireDir = turret.GetFireDir();
            bool canBypassGunSlitViaSpotter = isEnclosedArmorGun && (hasInternalSpotter || hasInfantryEscort);
            bool loneButtonedUpArmor = isEnclosedArmorGun && !hasInternalSpotter && !hasInfantryEscort;

            Spottable bestCandidate = null;
            float bestScore = curScore + 18.0f;
            float bestAngleAdj = 0f;
            IntPtr activeUfCandPtr = IntPtr.Zero;

            // -1. Active Under-Fire Counter-Fire (works even for lone buttoned-up armor: crew feels which side was hit!)
            if (hasActiveUnderFire)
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
                            if (checkFF && (isIndirectOrArty || (hasHe && caliber >= 50.0f)))
                            {
                                float safeR = isIndirectOrArty ? 30.0f : 20.0f;
                                float playerSafeR = isIndirectOrArty ? 36.0f : 26.0f;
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
                                        if (ufScore > bestScore)
                                        {
                                            bestScore = ufScore;
                                            bestCandidate = ufCand;
                                            bestAngleAdj = ufAngleAdj;
                                            activeUfCandPtr = ufCand.Pointer;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (playerInVeh && !isAiSecondaryInPlayerVeh)
            {
                if (bestCandidate != null && (curTarget == null || bestCandidate.Pointer != curTarget.Pointer))
                {
                    turretAi.CurrentVisibleTarget = bestCandidate;
                    turretAi.supportedSquad = null;
                    turretAi.targetAngleAdjust = bestAngleAdj;
                    turretAi.targetInWeaponRange = true;
                    turret.SelectBestAmmo(bestCandidate);
                }
                return;
            }

            // 0. Intra-vehicle Tank Commander Cupola / Periscope direct spot (highest priority intra-crew handoff)
            if (hasCommanderCupolaSpot && (!loneButtonedUpArmor))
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
                            if (checkFF && hasHe && caliber >= 50.0f &&
                                AiCore.IsIndirectFireImpactDangerClose(myFaction, cmdPos, gunnerPtr, 20.0f, 26.0f))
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
                                        if (cmdScore > bestScore)
                                        {
                                            bestScore = cmdScore;
                                            bestCandidate = cmdCand;
                                            bestAngleAdj = cmdAngleAdj;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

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
                    // cannot magically snap its turret onto flank/rear team-net targets outside the gunner's forward sight!
                    if (loneButtonedUpArmor && AiCore.VecAngle(in curFireDir, in dirToCand) > 32.0f)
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

                    float candScore = ComputeTurretTargetPriorityScore(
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
                    if (candScore <= bestScore)
                        continue;

                    if (!turret.CanShootInDirection(dirToCand, 1.0f))
                        continue;

                    if (isVehCand && candVeh != null && !CanTurretEffectivelyDamageArmoredVehicle(turret, candVeh, dist))
                        continue;

                    if (checkFF && (isIndirectOrArty || (hasHe && caliber >= 50.0f)))
                    {
                        float safeR = isIndirectOrArty ? 30.0f : 20.0f;
                        float playerSafeR = isIndirectOrArty ? 36.0f : 26.0f;
                        if (AiCore.IsIndirectFireImpactDangerClose(myFaction, candPos, gunnerPtr, safeR, playerSafeR))
                            continue;
                    }

                    float angleAdj = Corvostudio.Weapons.BulletInstance.CalculateTrajectory(dist, bulletSpeed, bulletGrav, out bool canReach);
                    if (!canReach)
                        continue;

                    bool canDirectlySee = CanTurretSeeWithIntercom(turretAi, cand, canBypassGunSlitViaSpotter);

                    if (!canDirectlySee)
                    {
                        if (!CanIndirectArtilleryEngageClusterWithoutRadio(isIndirectOrArty, canDirectlySee: false))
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

                    bestScore = candScore;
                    bestCandidate = cand;
                    bestAngleAdj = angleAdj;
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

                        float gvScore = ComputeTurretTargetPriorityScore(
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
                        if (gvScore <= bestScore)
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

                        bestScore = gvScore;
                        bestCandidate = gvSpot;
                        bestAngleAdj = gvAngleAdj;
                    }
                }

                // Direct-sight close-threat Pass B: Close AT (<= 65m) or CQB infantry (<= 38m)
                bool hasCloseArmorDuel =
                    (bestCandidate != null && bestCandidate.IsWheeledVehicleOrTank()) ||
                    (curTarget != null && curTarget.IsWheeledVehicleOrTank() && Vector3.Distance(firePos, curTarget.GetCenterOfUnit()) <= 120.0f);
                if (!hasCloseArmorDuel)
                {
                    AiCore.EnsureWorldSnapshot();
                    int wCount = AiCore.WorldSoldierCount;
                    var wSoldiers = AiCore.WorldSoldiers;
                    int topIdx0 = -1, topIdx1 = -1, topIdx2 = -1;
                    float topSc0 = bestScore, topSc1 = bestScore, topSc2 = bestScore;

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
                        float footScore = ComputeTurretTargetPriorityScore(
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
                        if (cScore <= bestScore)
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

                        bestScore = cScore;
                        bestCandidate = cSpot;
                        bestAngleAdj = cAngleAdj;
                        break;
                    }
                }
            }

            if (combinedArms &&
                !isIndirectOrArty &&
                vh != null &&
                (vh.IsTank || (!veh.IsTransportVehicle() && GetVehicleMaxHullArmorMm(veh) >= 12.0f)) &&
                activeUfCandPtr == IntPtr.Zero &&
                (bestCandidate == null || (!bestCandidate.IsWheeledVehicleOrTank() && !bestCandidate.IsAirVehicle())) &&
                (curTarget == null || (!curTarget.IsWheeledVehicleOrTank() && !curTarget.IsAirVehicle())))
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
                        turretPtr,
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
                    bestCandidate = sweepCand;
                    bestAngleAdj = sweepAngleAdj;
                }
            }

            if (bestCandidate != null)
            {
                if (curTarget == null || bestCandidate.Pointer != curTarget.Pointer)
                {
                    float offBoreDeg = Vector3.Angle(curFireDir, bestCandidate.GetCenterOfUnit() - firePos);
                    if (bestCandidate.Pointer != activeUfCandPtr &&
                        canBypassGunSlitViaSpotter &&
                        offBoreDeg > 26.0f &&
                        VisionConfig.EnableDynamicHumanReactionTime.Value)
                    {
                        float gunnerVet = gunner != null ? GetVeterancy01(gunner) : 0f;
                        SoldierPersonality crewPers = GetVehicleCrewPersonality(veh);
                        float jitter = (AiCore.GetDeterministicHash(turretPtr, bestCandidate.Pointer.GetHashCode()) & 31) * 0.011f;
                        float baseCallout = hasInternalSpotter ? 0.78f : 1.08f;
                        float handoffDelay = (baseCallout + jitter + Mathf.Clamp01(offBoreDeg / 180.0f) * 0.18f) *
                                             Mathf.Lerp(1.0f, 0.76f, gunnerVet);
                        if (crewPers == SoldierPersonality.TankCrew_Brawler)
                            handoffDelay *= 0.88f;

                        handoffDelay = Mathf.Clamp(handoffDelay, 0.65f, 1.48f);
                        _pendingTurretIntercom[turretPtr] = new PendingTurretIntercomHandoff
                        {
                            Target = bestCandidate,
                            ReadyTime = now + handoffDelay,
                            AngleAdj = bestAngleAdj
                        };
                        turretAi.nextRefreshTime = Mathf.Min(turretAi.nextRefreshTime, now + handoffDelay + 0.04f);
                        return;
                    }

                    turretAi.CurrentVisibleTarget = bestCandidate;
                    turretAi.supportedSquad = null;
                    turretAi.targetAngleAdjust = bestAngleAdj;
                    turretAi.targetInWeaponRange = true;
                    turret.SelectBestAmmo(bestCandidate);
                    if (TryRecordCombinedArmsAssist(veh.Pointer, now))
                    {
                        AiCore.LogDebug(
                            "CombArmsTurret",
                            $"{myFaction} turret prioritized known/marked enemy squad target (score:{bestScore:F0}).");
                    }
                }
                return;
            }

            if (playerInVeh)
                return;

            // Fix vanilla RefreshTargets quirk (0x180832b3e): allow on-map HE/Smoke artillery/howitzers/mortars and tanks
            // to answer friendly Team Net radio support requests both when idle (curTarget == null) and when only
            // a low-priority unmarked lone infantryman was spotted far away (including allied coalition factions & rear-line pits).
            bool hasSmoke = HasTurretSmokeShellAmmo(turret);
            if ((hasHe || hasSmoke || isIndirectOrArty) && (curTarget == null || curScore < 26.0f) && !turretAi.HasRadioSupportRequest)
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

                        if (!isIndirectOrArty && req.RequestType == RadioRequest.artillerySmoke)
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

            float caliber = turret.GetCaliber();
            bool isArtillery = turret.IsArtillery();
            bool isIndirect = turret.IsUpIndirectFire();
            bool isExplosive = caliber >= 20.0f || isArtillery || isIndirect;

            bool hasTargetPos = false;
            Vector3 targetPos = AiCore.VecZero;
            if (AiCore.IsUnityAlive(turretAi))
            {
                IntPtr curTurretVisPtr = AiCore.GetRawTurretVisibleTargetPtr(turretAi);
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

            // Fallback for indirect-fire mortars/howitzers (e.g. delayed FireOnReloadDone or unlinked target):
            // compute the exact ballistic ground impact point from current tube elevation!
            if ((isIndirect || isArtillery) && !hasTargetPos)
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

            float targetDist = hasTargetPos ? AiCore.VecDist(in firePos, in targetPos) : 160.0f;
            float maxCheckDist = AiCore.Clamp(targetDist + 5.0f, 12.0f, 220.0f);
            float baseConeDeg = VisionConfig.FriendlyFireConeDegrees.Value;

            float dangerCloseBlastRadius = 0f;
            if (isIndirect || isArtillery)
                dangerCloseBlastRadius = 30.0f;
            else if (caliber >= 70.0f)
                dangerCloseBlastRadius = 20.0f;
            else if (caliber >= 37.0f)
                dangerCloseBlastRadius = 12.0f;
            else if (caliber >= 20.0f)
                dangerCloseBlastRadius = 6.5f;

            // 0 & 1. Block direct-fire ground/static turrets whose barrel or explosive muzzle is blocked by a solid wall/berm
            //       (ignores own vehicle/gun-shield and enemy vehicle hulls so point-blank duels and shielded emplacements still fire).
            bool vehAlive = AiCore.IsUnityAlive(rootVeh);
            AiCore.VehicleFastHandles rootVh = vehAlive ? AiCore.GetOrCreateVehicleHandles(rootVeh) : null;
            bool isAirVeh = rootVh != null ? rootVh.IsAir : (vehAlive && rootVeh.IsAirVehicle());
            if (VisionConfig.EnableWallShootingPrevention.Value && !isAirVeh && !isIndirect)
            {
                Transform ignoreRoot = rootVh != null && AiCore.IsUnityAlive(rootVh.RootTr)
                    ? rootVh.RootTr
                    : (vehAlive && AiCore.IsUnityAlive(rootVeh.transform)
                        ? rootVeh.transform.root
                        : (AiCore.IsUnityAlive(turret.transform) ? turret.transform.root : null));
                Vector3 pivotPos = AiCore.IsUnityAlive(turret.transform) ? AiCore.FastGetPosition(turret.transform) : firePos;
                if (IsTurretDirectFireBlockedByWall(pivotPos, firePos, fireDir, isAirVeh, isIndirect, isExplosive, hasTargetPos, targetDist, ignoreRoot))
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
                    baseConeDeg, isIndirect, isExplosive, hasTargetPos, targetPos, dangerCloseBlastRadius))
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
                float maxBlastRangeSq = (dangerCloseBlastRadius + 48f) * (dangerCloseBlastRadius + 48f);
                var squads = AiCore.WorldSquads;
                var soldiers = AiCore.WorldSoldiers;

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.UnitCount == 0 || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;

                    if (!AiCore.AreSameSideFactions(myFaction, sqSnap.Faction))
                        continue;

                    bool nearLine = !isIndirect && AiCore.VecDistSq(in sqSnap.RefPos, in firePos) <= maxLineRangeSq;
                    float blastDx = sqSnap.RefPos.x - targetPos.x;
                    float blastDz = sqSnap.RefPos.z - targetPos.z;
                    float blastSq2D = blastDx * blastDx + blastDz * blastDz;
                    bool nearBlast = hasTargetPos && dangerCloseBlastRadius > 0f && blastSq2D <= maxBlastRangeSq;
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
                            baseConeDeg, isIndirect, isExplosive, hasTargetPos, targetPos, dangerCloseBlastRadius))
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
            bool hasTargetPos,
            Vector3 targetPos,
            float dangerCloseBlastRadius)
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
            if (hasTargetPos && dangerCloseBlastRadius > 0f)
            {
                float blastR = isPlayer ? (dangerCloseBlastRadius + 6.0f) : dangerCloseBlastRadius;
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
                    float perpChest = AiCore.VecDist(in rayPt, in chestPos);
                    float perpFeet = AiCore.VecDist(in rayPt, in feetPos);
                    float minPerp = AiCore.Min(perpChest, perpFeet);

                    // Also account for horizontal (XZ) sweep when vertical separation is within blast/small-arms tolerance
                    float vertSweepLimit = isExplosive ? 2.4f : 1.15f;
                    if (AiCore.Abs(rayPt.y - chestPos.y) <= vertSweepLimit)
                    {
                        float flatDx = rayPt.x - chestPos.x;
                        float flatDz = rayPt.z - chestPos.z;
                        minPerp = AiCore.Min(minPerp, MathF.Sqrt(flatDx * flatDx + flatDz * flatDz));
                    }

                    float corridorRadius = isPlayer
                        ? (isExplosive ? 3.6f : 1.15f)
                        : (isExplosive ? 2.8f : 0.90f);
                    float coneDeg = isPlayer
                        ? AiCore.Max(baseConeDeg, isExplosive ? 8.5f : 6.5f)
                        : AiCore.Max(baseConeDeg, isExplosive ? 6.0f : 5.0f);

                    if (minPerp <= corridorRadius || AiCore.VecAngle(in fireDir, in toFriend) <= coneDeg)
                        return true;
                }
            }

            return false;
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

                    // Release stale post-combat cover locks immediately when a calm, unengaged soldier's squad
                    // moves away or (for non-defender, non-vantage cover after settling) re-orients > 105 deg!
                    if (!__0.isBleeding &&
                        __0.GetSuppressionValue() < 5.0f &&
                        (coverHandles == null || coverHandles.Ai == null || AiCore.GetRawVisibleTargetPtr(coverHandles.Ai) == IntPtr.Zero))
                    {
                        Squad sq = coverHandles != null ? AiCore.GetCachedSquad(coverHandles, now) : __0.joinedSquad;
                        bool hasActiveSquadThreat = sq != null &&
                                                    sq.Pointer != IntPtr.Zero &&
                                                    _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard cb) &&
                                                    cb.HasActiveThreat;
                        if (sq != null && !hasActiveSquadThreat && coverHandles != null && coverHandles.Tr != null)
                        {
                            bool engagedOrUnderFire =
                                now < coverHandles.Vision.UnderFireUntil ||
                                (coverHandles.Stance.LastCoverEngageTime > 0f &&
                                 now - coverHandles.Stance.LastCoverEngageTime <= 6.0f);
                            bool intactCover = AiCore.ResolveTargetDestination(coverHandles) == AiCore.CachedDestKind.CombatCover &&
                                               AiCore.IsCombatCoverIntact(coverHandles.CachedCover);
                            bool localThreatBreak = VeteranAndTacticsPatches.HasLocalDirectionalCoverBreakThreat(__0, coverHandles, now);
                            float minAttackerDwell = VeteranAndTacticsPatches.ComputeAttackerCoverMinDwell(
                                engagedOrUnderFire, VeteranAndTacticsPatches.GetCoverDisciplineHoldScale());
                            bool holdingMinAttackerDwell = intactCover &&
                                                           !localThreatBreak &&
                                                           coverHandles.Stance.CoverArrivedTime > 0f &&
                                                           (now - coverHandles.Stance.CoverArrivedTime) < minAttackerDwell;

                            if (holdingMinAttackerDwell)
                            {
                                __result = false;
                                return;
                            }

                            bool outsideOrderArea = !engagedOrUnderFire && !sq.IsInsideMoveOrderArea(coverHandles.Tr.position);
                            string fac = AiCore.GetCachedFaction(coverHandles, now);
                            bool isDefOrVantage = AiCore.IsAsymmetricDefender(fac) ||
                                                  sq.order == Order.defend ||
                                                  (intactCover &&
                                                   VeteranAndTacticsPatches.IsCoverSpotVantageOrWindow(coverHandles.CachedCover, coverHandles.Tr.position));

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

                            if (outsideOrderArea || (staleCoverAngle && (localThreatBreak || !intactCover)))
                            {
                                var curAct = coverHandles.Emergent.HasDecision
                                    ? coverHandles.Emergent.CurrentDecision.Step0
                                    : EmergentEngine.EmergentActionId.None;
                                bool keepSpecialTask =
                                    coverHandles.MoveOverride.Kind == AiCore.BotMoveOverrideKind.CasualtyDrag ||
                                    coverHandles.Goap.Plan.IsEvacuatingBailedCrew ||
                                    curAct == EmergentEngine.EmergentActionId.ResupplyAmmo ||
                                    curAct == EmergentEngine.EmergentActionId.MaintainRadioLink ||
                                    curAct == EmergentEngine.EmergentActionId.LiberatePrisoner;
                                if (!keepSpecialTask && (!outsideOrderArea || now >= coverHandles.Stance.CoverSettledUntil || localThreatBreak || !intactCover))
                                {
                                    coverHandles.Stance.LocalCoverProtectedUntil = 0f;
                                    if (outsideOrderArea)
                                    {
                                        coverHandles.Stance.CoverSettledUntil = 0f;
                                        coverHandles.Stance.CoverArrivedTime = 0f;
                                        coverHandles.Stance.SettledCoverPtr = IntPtr.Zero;
                                    }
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

        [HarmonyPatch(typeof(Squad), nameof(Squad.SquadLeaderRoutine))]
        public static class Squad_SquadLeaderRoutine_Patch
        {
            public static void Prefix(Squad __instance, ref bool __1, out long __state)
            {
                // Vanilla SquadLeaderRoutine executes 8x CoverManager octree + pathfinding queries in a single frame.
                // Flag the frame so WorldSnapshot, MacroDirector, CleanupDictionaries, and flank octree scans shift to clean frames!
                AiCore.NotifyHeavyWorkThisFrame();
                __state = HitchProfiler.BeginTopLevel();

                try
                {
                    // Prevent native Leader_OrderAttackCurrentTask (which ignores timed_order_end and Order.follow!)
                    // from overwriting active mod Fighting Withdrawals, Follow Columns, Hillside Detours, Hammer Pincers,
                    // or properly stationed Conquest garrisons every ~0.8s!
                    if (VisionConfig.EnableMod.Value &&
                        __1 &&
                        __instance != null &&
                        __instance.Pointer != IntPtr.Zero &&
                        !AiCore.HasAnyHumanPlayerInSquad(__instance))
                    {
                        float now = Time.time;
                        IntPtr sqPtr = __instance.Pointer;
                        bool holdingHammerFlank =
                            __instance.order == Order.attackFromSide &&
                            _squadBlackboards.TryGetValue(sqPtr, out SquadBlackboard flkB) &&
                            flkB.NetDirective == SquadNetDirective.Hammer_WideFlankEnvelopment &&
                            now < flkB.NetDirectiveExpireTime &&
                            (!AiCore.IsUnityAlive(__instance.Leader) ||
                             !AiCore.IsUnityAlive(__instance.Leader.transform) ||
                             (__instance.Leader.transform.position - flkB.NetDirectiveTargetPos).sqrMagnitude > 22.0f * 22.0f);

                        bool holdTimedOrder =
                            __instance.timed_order_end > now ||
                            holdingHammerFlank ||
                            IsSquadVehicleSeekingRepairStation(__instance) ||
                            IsSquadVehicleAnsweringTankSupport(__instance) ||
                            (_garrisonAssignedObjectiveBySquad.TryGetValue(sqPtr, out IntPtr garPtr) &&
                             AiCore.GetRawSquadCurrentTaskPtr(__instance) == garPtr &&
                             __instance.order == Order.defend &&
                             !__instance.HoldFire);

                        if (holdTimedOrder)
                        {
                            __1 = false;
                        }
                    }
                }
                catch { }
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
        public static class Squad_TaskCanStillAttract_Patch
        {
            public static void Postfix(Squad __instance, string __0, ref bool __result)
            {
                try
                {
                    IntPtr taskPtr = AiCore.GetRawSquadCurrentTaskPtr(__instance);
                    if (!VisionConfig.EnableMod.Value || taskPtr == IntPtr.Zero)
                    {
                        return;
                    }
                    bool isGarrisonAssigned =
                        ModCompat.IsEnabled(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector) &&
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
                                    __result = false;
                                }
                                return;
                            }
                        }
                    }

                    if (!__result && isGarrisonAssigned)
                    {
                        __result = true;
                    }
                }
                catch { }
            }
        }
    }
}
