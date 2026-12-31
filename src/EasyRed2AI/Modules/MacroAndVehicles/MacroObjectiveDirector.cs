using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        private static int _macroDirectorSubPhase;
        private static float _macroDirectorStarvedSince;
        private static float _lastFastObjCheckTime;
        private static IntPtr _lastFastPhasePtr;
        private static int _lastFastObjStateHash;
        private static readonly HashSet<IntPtr> _lastSecuredTaskPtrs = new HashSet<IntPtr>(16);
        private static readonly Dictionary<IntPtr, float> _objectiveLostToInvaderAt = new Dictionary<IntPtr, float>(16);
        private static readonly List<Squad> _reusableOnFlagNoRadioSquads = new List<Squad>(16);
        private static readonly List<Squad> _reusableEmptySquadList = new List<Squad>(0);

        internal static bool IsObjectiveRecentlyLostToInvaders(IntPtr taskPtr, float now)
        {
            if (taskPtr == IntPtr.Zero)
                return false;
            if (_lastSecuredTaskPtrs.Contains(taskPtr))
                return true;
            return _objectiveLostToInvaderAt.TryGetValue(taskPtr, out float lostAt) && (now - lostAt) <= 180.0f;
        }

        private static void CheckFastObjectiveOrPhaseFlip(BattleManager bm, float now)
        {
            if (now < _lastFastObjCheckTime)
                return;
            _lastFastObjCheckTime = now + 0.5f;

            BattlePhase phase = AiCore.TryGetCurrentBattlePhase(bm);
            IntPtr phasePtr = (phase != null && phase.Pointer != IntPtr.Zero) ? phase.Pointer : IntPtr.Zero;
            int stateHash = 17;

            if (phase != null)
            {
                var pObjs = phase.objectives;
                if (pObjs != null)
                {
                    int len = pObjs.Length;
                    for (int i = 0; i < len; i++)
                    {
                        MissionObjective o = pObjs[i];
                        if (o == null || o.Pointer == IntPtr.Zero || o.gameObject == null || !o.gameObject.activeInHierarchy)
                            continue;
                        MissionTask mt = o.missionTask;
                        if (mt == null || mt.Pointer == IntPtr.Zero || !mt.IsTaskEnabled())
                            continue;
                        IntPtr tp = mt.Pointer;
                        bool sec = o.IsSecured();
                        if (sec)
                        {
                            if (_lastSecuredTaskPtrs.Add(tp))
                                _objectiveLostToInvaderAt[tp] = now;
                        }
                        else
                        {
                            _lastSecuredTaskPtrs.Remove(tp);
                            if (_objectiveLostToInvaderAt.ContainsKey(tp) && mt.GetTaskCompletationPercentage() <= 0.10f)
                                _objectiveLostToInvaderAt.Remove(tp);
                        }
                        stateHash = (stateHash * 397) ^ tp.GetHashCode() ^ (sec ? 0x10101 : 0);
                    }
                }
            }

            var sList = MissionObjectiveScripted.scriptedMissionObjectives;
            if (sList != null)
            {
                int sLen = sList.Count;
                for (int i = 0; i < sLen; i++)
                {
                    MissionObjectiveScripted so = sList[i];
                    if (so == null || so.Pointer == IntPtr.Zero || !so.IsSettedUp() || so.missionTask == null || so.missionTask.Pointer == IntPtr.Zero || !so.missionTask.IsTaskEnabled())
                        continue;
                    IntPtr tp = so.missionTask.Pointer;
                    bool sec = so.IsSecured();
                    int sFlags = (sec ? 1 : 0) | (so.canAttractAllies ? 2 : 0) | (so.canAttractAxis ? 4 : 0);
                    if (!string.IsNullOrEmpty(so.securedFaction))
                        sFlags ^= so.securedFaction.GetHashCode() & 0x7FFF0;
                    stateHash = (stateHash * 397) ^ tp.GetHashCode() ^ sFlags;
                }
            }

            if (phasePtr != _lastFastPhasePtr || stateHash != _lastFastObjStateHash)
            {
                bool hadPrev = _lastFastPhasePtr != IntPtr.Zero || _lastFastObjStateHash != 0;
                _lastFastPhasePtr = phasePtr;
                _lastFastObjStateHash = stateHash;
                if (hadPrev)
                    RequestImmediateMacroReevaluation(preferTeamNet: false);
            }
        }

        private static float _nextLocalHumanWpCheckTime;

        private static void TickLocalHumanBypassedFlankWaypoint(float now)
        {
            if (now < _nextLocalHumanWpCheckTime && _nextLocalHumanWpCheckTime - now <= 5.0f)
                return;
            _nextLocalHumanWpCheckTime = now + 0.45f;

            AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
            if (!lp.HasPlayer ||
                ReferenceEquals(lp.Soldier, null) ||
                !lp.Soldier.IsAlive ||
                AiCore.IsSoldierInVehicleOrTransition(lp.Soldier) ||
                ReferenceEquals(lp.Squad, null) ||
                lp.Squad.Pointer == IntPtr.Zero ||
                lp.Squad.order != Order.attackFromSide ||
                !AiCore.IsUnityAlive(lp.Soldier.transform))
            {
                return;
            }

            AiCore.SoldierFastHandles lph = AiCore.GetOrCreateSoldierHandles(lp.Soldier);
            if (lph == null ||
                AiCore.ResolveTargetDestination(lph) != AiCore.CachedDestKind.DestinationWaypoint ||
                ReferenceEquals(lph.CachedWaypoint, null) ||
                lph.CachedWaypoint.Pointer == IntPtr.Zero ||
                lph.CachedWaypoint.coverReached)
            {
                return;
            }

            Vector3 wpPos = lph.CachedWaypoint.GetCoverPosition();
            Vector3 finalPos = lp.Squad.moveOrderPosition;
            Vector3 myPos = AiCore.FastGetPosition(lp.Soldier.transform);
            if (CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(
                    myPos.x,
                    myPos.z,
                    wpPos.x,
                    wpPos.z,
                    finalPos.x,
                    finalPos.z,
                    AiCore.VecSqrMag(in finalPos) > 0.1f,
                    isHumanPlayer: true))
            {
                lph.CachedWaypoint.OnCoverReached(lp.Soldier);
                AiCore.InvalidateTargetDestinationCache(lp.Soldier);
            }
        }

        public static void UpdateMacroObjectiveAndEmplacementDirector()
        {
            if (!VisionConfig.EnableMod.Value)
                return;

            float now = AiCore.FastTime;
            ProcessPendingStaggeredBailouts(now);
            DrainOnePendingMacroSquadOrderIfReady(now);

            BattleManager bmGuard = BattleManager.instance;
            if (bmGuard != null && bmGuard.Pointer != IntPtr.Zero && !BattleManager.isBattleEnded && !bmGuard.isPreview)
            {
                try { TickLocalHumanBypassedFlankWaypoint(now); } catch { }
                try { SweepStrandedLandingCraftOccupants(now); } catch { }
            }

            if (AiCore.IsMasterClient() && ModCompat.IsEnabled(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector))
            {
                BattleManager bmFast = BattleManager.instance;
                if (bmFast != null && bmFast.Pointer != IntPtr.Zero && !BattleManager.isBattleEnded && !bmFast.isPreview)
                {
                    try { CheckFastObjectiveOrPhaseFlip(bmFast, now); } catch { }
                }
            }

            if (now < _nextMacroDirectorTime && _nextMacroDirectorTime - now <= 10.0f)
                return;

            if (_macroDirectorStarvedSince <= 0f || now - _macroDirectorStarvedSince > 15.0f)
                _macroDirectorStarvedSince = now;

            // Never run global squad/vehicle directors on a slow spike frame or on the same frame as dictionary pruning,
            // but allow moderate 60Hz VSync frames once overdue by >= 0.75s so Macro Director can never be starved!
            bool forceModerateSlot = (now - _macroDirectorStarvedSince) >= 0.75f;
            if (!AiCore.TryClaimHeavyFrameWorkSlot(forceModerateSlot))
                return;

            _macroDirectorStarvedSince = 0f;
            _nextMacroDirectorTime = now + 2.0f;

            int step = _macroDirectorSubPhase;
            _macroDirectorSubPhase = (step + 1) % 3;

            if (!AiCore.IsMasterClient())
            {
                if (step == 0 && ModCompat.IsEnabled(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector))
                {
                    try { TryUpdateLocalClientSquadLeaderSuggestion(); } catch { }
                }
                return;
            }

            BattleManager bm = BattleManager.instance;
            if (bm == null || bm.Pointer == IntPtr.Zero || BattleManager.isBattleEnded || bm.isPreview)
            {
                _garrisonAssignedObjectiveBySquad.Clear();
                _objectiveLostToInvaderAt.Clear();
                _lastSecuredTaskPtrs.Clear();
                return;
            }

            // Note: Reworked vanilla & custom Mission Editor V2 (sp_ME_...) battles have bm.currentPhase == null
            // and store objectives in MissionObjectiveScripted.scriptedMissionObjectives instead of BattlePhase.objectives.
            // Never return early when phase == null so Garrisons, Emplacement Staffing, and TeamNet Anvil/Hammer all run!
            BattlePhase phase = AiCore.TryGetCurrentBattlePhase(bm);

            // Stagger the 3 heavy global passes across separate 2.0s steps (full cycle = 6.0s)
            // so Macro Objective assignment, Emplacement staffing, and TeamNet Anvil/Hammer never collide on one frame.
            HitchProfiler.RecordMacroStep(step);

            if (step == 0)
            {
                if (ModCompat.IsEnabled(VisionConfig.EnableMacroObjectiveDirector, CompatYieldFlags.MacroObjectiveDirector))
                {
                    long p0 = HitchProfiler.Begin();
                    try { RunMacroObjectiveDirector(phase); }
                    catch (Exception ex) { AiCore.ReportPatchException("MacroDir", ex); }
                    finally { HitchProfiler.End(HitchBucket.MacroDirector, p0); }
                }
                else if (_garrisonAssignedObjectiveBySquad.Count > 0)
                {
                    _garrisonAssignedObjectiveBySquad.Clear();
                }
            }
            else if (step == 1)
            {
                if (ModCompat.IsEnabled(VisionConfig.EnableProactiveEmplacementStaffing, CompatYieldFlags.ProactiveEmplacementStaffing))
                {
                    long p1 = HitchProfiler.Begin();
                    try { RunProactiveEmplacementStaffing(now); }
                    finally { HitchProfiler.End(HitchBucket.Emplacements, p1); }
                }
            }
            else
            {
                // Tier 3 Team Net GOAP Coordinator (Anvil & Hammer multi-squad tactics across Radio-Connected squads)
                long p2 = HitchProfiler.Begin();
                try { RunTeamNetGoapCoordinator(now); }
                catch (Exception ex) { AiCore.ReportPatchException("TeamNet", ex); }
                finally { HitchProfiler.End(HitchBucket.TeamNetGoap, p2); }
            }
        }

        private static readonly List<MissionObjective> _reusableActiveObjectives = new List<MissionObjective>(16);
        private static readonly List<MissionObjective> _reusableHeldObjectives = new List<MissionObjective>(16);
        private static readonly List<MissionObjective> _reusableUnheldObjectives = new List<MissionObjective>(16);
        private static readonly Dictionary<string, List<Squad>> _reusableSquadsByFaction = new Dictionary<string, List<Squad>>(4);
        private static readonly Dictionary<string, List<Squad>> _reusablePlayerSquadsByFaction = new Dictionary<string, List<Squad>>(4);
        private static readonly HashSet<string> _reusableActiveFactions = new HashSet<string>();
        private static readonly List<KeyValuePair<string, Vector3>> _reusableAllEnemyLeaderPositions = new List<KeyValuePair<string, Vector3>>(48);
        private static readonly HashSet<IntPtr> _reusableAssignedGarrisonSquads = new HashSet<IntPtr>(16);
        private static readonly List<KeyValuePair<string, IntPtr>> _reusableCutoffGarrisonEntries = new List<KeyValuePair<string, IntPtr>>(8);
        internal struct HqBattlePlanState
        {
            public bool HasDefensiveLine;
            public float DefLineX0;
            public float DefLineZ0;
            public float DefLineX1;
            public float DefLineZ1;
            public float DefFaceDirX;
            public float DefFaceDirZ;
            public IntPtr AnchoredTaskPtr0;
            public IntPtr AnchoredTaskPtr1;
            public bool LineBreached;
            public float BreachUntil;
            public int ReplanGeneration;

            public bool HasActiveFrontLine;
            public float FrontX0;
            public float FrontZ0;
            public float FrontX1;
            public float FrontZ1;
            public float FrontDirX;
            public float FrontDirZ;
        }

        internal static readonly HqBattlePlanState[] _hqBattlePlans = new HqBattlePlanState[2];
        private static readonly PointXZ[] _directorFriendlyPos = new PointXZ[48];
        private static readonly PointXZ[] _directorEnemyPos = new PointXZ[48];

        private static BattleData _currentDirectorBattleData;
        private static string _sortThreatFaction;
        private static List<KeyValuePair<string, Vector3>> _sortThreatEnemyPositions;
        private static bool _hasSortEnemyFrontRef;
        private static Vector3 _sortEnemyFrontRef;
        private static float _sortFrontlineBias = 1.0f;
        private static readonly Comparison<MissionObjective> _heldObjectiveThreatComparison = CompareHeldObjectivesByThreat;

        private static int CompareHeldObjectivesByThreat(MissionObjective a, MissionObjective b)
        {
            float dA = GetObjectiveThreatPriorityScore(a, _sortThreatFaction, _sortThreatEnemyPositions);
            float dB = GetObjectiveThreatPriorityScore(b, _sortThreatFaction, _sortThreatEnemyPositions);
            return dA.CompareTo(dB);
        }

        internal static bool TryGetActiveFrontlineWatchForSoldier(string faction, Vector3 obsPos, out Vector3 watchDir)
        {
            watchDir = Vector3.zero;
            if (string.IsNullOrEmpty(faction))
                return false;

            int sIdx = EmergentRuntimeBridge.ResolveSideIndex(faction);
            HqBattlePlanState plan = _hqBattlePlans[sIdx];
            if (!plan.HasActiveFrontLine)
                return false;

            if (!CommandAndHqPolicy.IsPointNearOrPastFrontLine(
                plan.FrontX0,
                plan.FrontZ0,
                plan.FrontX1,
                plan.FrontZ1,
                plan.FrontDirX,
                plan.FrontDirZ,
                obsPos.x,
                obsPos.z,
                52.0f))
            {
                return false;
            }

            watchDir = new Vector3(plan.FrontDirX, 0f, plan.FrontDirZ);
            return watchDir.sqrMagnitude > 0.01f;
        }

        internal static bool TryGetHqDefensiveLineForSide(
            int sideIdx,
            out float x0,
            out float z0,
            out float x1,
            out float z1,
            out float dirX,
            out float dirZ,
            out bool breached)
        {
            x0 = 0f;
            z0 = 0f;
            x1 = 0f;
            z1 = 0f;
            dirX = 0f;
            dirZ = 0f;
            breached = false;
            if ((uint)sideIdx > 1u)
                return false;

            HqBattlePlanState plan = _hqBattlePlans[sideIdx];
            if (!plan.HasDefensiveLine)
                return false;

            x0 = plan.DefLineX0;
            z0 = plan.DefLineZ0;
            x1 = plan.DefLineX1;
            z1 = plan.DefLineZ1;
            dirX = plan.DefFaceDirX;
            dirZ = plan.DefFaceDirZ;
            breached = plan.LineBreached && AiCore.FastTime < plan.BreachUntil;
            return true;
        }

        private struct ObjectiveAttritionKey : IEquatable<ObjectiveAttritionKey>
        {
            public string Faction;
            public IntPtr TaskPtr;

            public bool Equals(ObjectiveAttritionKey other)
            {
                return TaskPtr == other.TaskPtr &&
                       (ReferenceEquals(Faction, other.Faction) || string.Equals(Faction, other.Faction, StringComparison.Ordinal));
            }

            public override bool Equals(object obj) => obj is ObjectiveAttritionKey other && Equals(other);

            public override int GetHashCode()
            {
                int h1 = Faction != null ? StringComparer.Ordinal.GetHashCode(Faction) : 0;
                int h2 = TaskPtr.GetHashCode();
                return (h1 * 397) ^ h2;
            }
        }

        private struct ObjectiveAttritionState
        {
            public float DecayedLosses;
            public float LastUpdateTime;
            public float PivotCooldownUntil;
            public float AvoidUntil;
        }

        private struct SquadObjectiveLossTracker
        {
            public string Faction;
            public IntPtr TaskPtr;
            public Vector3 LastPos;
            public int LastAliveCount;
            public float LastSeenTime;
            public bool HadRadioContact;
        }

        private static readonly Dictionary<ObjectiveAttritionKey, ObjectiveAttritionState> _objectiveAttrition =
            new Dictionary<ObjectiveAttritionKey, ObjectiveAttritionState>(32);
        private static readonly Dictionary<IntPtr, SquadObjectiveLossTracker> _squadObjectiveLossTrackers =
            new Dictionary<IntPtr, SquadObjectiveLossTracker>(64);
        internal static readonly Dictionary<IntPtr, float> _nextSquadAttritionPivotTime =
            new Dictionary<IntPtr, float>(64);
        private static readonly List<ObjectiveAttritionKey> _reusableAttritionKeys = new List<ObjectiveAttritionKey>(32);
        private static readonly HashSet<IntPtr> _reusableActiveTaskPtrs = new HashSet<IntPtr>(16);
        private static readonly HashSet<IntPtr> _reusableSeenLossSquadPtrs = new HashSet<IntPtr>(64);
        private static readonly List<IntPtr> _reusableDeadLossSquadPtrs = new List<IntPtr>(32);

        private static bool TryGetObjectivePositionByTaskPtr(List<MissionObjective> activeObjectives, IntPtr taskPtr, out Vector3 objPos)
        {
            for (int i = 0; i < activeObjectives.Count; i++)
            {
                MissionObjective obj = activeObjectives[i];
                if (obj != null && obj.missionTask != null && obj.missionTask.Pointer == taskPtr)
                {
                    objPos = obj.GetTaskPosition();
                    return true;
                }
            }
            objPos = Vector3.zero;
            return false;
        }

        private static void RecordObjectiveAttritionCasualties(string faction, IntPtr taskPtr, int casualties, float now)
        {
            if (casualties <= 0 || taskPtr == IntPtr.Zero || string.IsNullOrEmpty(faction))
                return;

            var key = new ObjectiveAttritionKey { Faction = faction, TaskPtr = taskPtr };
            if (!_objectiveAttrition.TryGetValue(key, out ObjectiveAttritionState state))
            {
                state.LastUpdateTime = now;
            }
            state.DecayedLosses = Mathf.Min(28.0f, state.DecayedLosses + casualties);
            state.LastUpdateTime = now;
            _objectiveAttrition[key] = state;
        }

        private static void UpdateObjectiveAttritionTelemetry(List<MissionObjective> activeObjectives, float now)
        {
            _reusableActiveTaskPtrs.Clear();
            for (int i = 0; i < activeObjectives.Count; i++)
            {
                MissionObjective obj = activeObjectives[i];
                if (obj != null && obj.missionTask != null && obj.missionTask.Pointer != IntPtr.Zero)
                    _reusableActiveTaskPtrs.Add(obj.missionTask.Pointer);
            }

            if (_objectiveAttrition.Count > 0)
            {
                _reusableAttritionKeys.Clear();
                foreach (var k in _objectiveAttrition.Keys)
                    _reusableAttritionKeys.Add(k);

                for (int i = 0; i < _reusableAttritionKeys.Count; i++)
                {
                    ObjectiveAttritionKey key = _reusableAttritionKeys[i];
                    if (!_reusableActiveTaskPtrs.Contains(key.TaskPtr))
                    {
                        _objectiveAttrition.Remove(key);
                        continue;
                    }

                    ObjectiveAttritionState st = _objectiveAttrition[key];
                    float dt = Mathf.Max(0f, now - st.LastUpdateTime);
                    st.DecayedLosses *= Mathf.Exp(-dt * 0.014f); // ~49.5s half-life
                    st.LastUpdateTime = now;

                    if (st.DecayedLosses < 0.15f && now >= st.PivotCooldownUntil && now >= st.AvoidUntil)
                        _objectiveAttrition.Remove(key);
                    else
                        _objectiveAttrition[key] = st;
                }
                _reusableAttritionKeys.Clear();
            }

            _reusableSeenLossSquadPtrs.Clear();
            int sqCount = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            const float maxAttritionRadiusSq = 195.0f * 195.0f;

            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref worldSquads[s];
                if (sqSnap.Ptr == IntPtr.Zero || sqSnap.UnitCount <= 0 || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                _reusableSeenLossSquadPtrs.Add(sqSnap.Ptr);
                if (sqSnap.IsVehicleCrew || sqSnap.RefOnPlane)
                    continue;

                Squad sq = sqSnap.Ref;
                IntPtr curTaskPtr = (sq != null && sq.currentTask != null) ? sq.currentTask.Pointer : IntPtr.Zero;
                bool hasRadio = !VisionConfig.EnableRadiomanIntelNet.Value ||
                                sqSnap.HasRadioOrRelay ||
                                (sq != null && IsSquadConnectedToRadioNet(sq));

                if (_squadObjectiveLossTrackers.TryGetValue(sqSnap.Ptr, out SquadObjectiveLossTracker prev))
                {
                    int lost = prev.LastAliveCount - sqSnap.UnitCount;
                    if (lost > 0 &&
                        prev.TaskPtr != IntPtr.Zero &&
                        _reusableActiveTaskPtrs.Contains(prev.TaskPtr) &&
                        (curTaskPtr == prev.TaskPtr || curTaskPtr == IntPtr.Zero) &&
                        now - prev.LastSeenTime <= 20.0f &&
                        (hasRadio || prev.HadRadioContact) &&
                        TryGetObjectivePositionByTaskPtr(activeObjectives, prev.TaskPtr, out Vector3 objPos))
                    {
                        float curDistSq = (sqSnap.RefPos - objPos).sqrMagnitude;
                        float prevDistSq = (prev.LastPos - objPos).sqrMagnitude;
                        if (curDistSq <= maxAttritionRadiusSq || prevDistSq <= maxAttritionRadiusSq)
                        {
                            RecordObjectiveAttritionCasualties(sqSnap.Faction, prev.TaskPtr, lost, now);
                        }
                    }
                }

                _squadObjectiveLossTrackers[sqSnap.Ptr] = new SquadObjectiveLossTracker
                {
                    Faction = sqSnap.Faction,
                    TaskPtr = curTaskPtr,
                    LastPos = sqSnap.RefPos,
                    LastAliveCount = sqSnap.UnitCount,
                    LastSeenTime = now,
                    HadRadioContact = hasRadio
                };
            }

            if (_squadObjectiveLossTrackers.Count > 0)
            {
                _reusableDeadLossSquadPtrs.Clear();
                foreach (var kvp in _squadObjectiveLossTrackers)
                {
                    if (!_reusableSeenLossSquadPtrs.Contains(kvp.Key))
                        _reusableDeadLossSquadPtrs.Add(kvp.Key);
                }

                for (int i = 0; i < _reusableDeadLossSquadPtrs.Count; i++)
                {
                    IntPtr deadPtr = _reusableDeadLossSquadPtrs[i];
                    SquadObjectiveLossTracker prev = _squadObjectiveLossTrackers[deadPtr];
                    _squadObjectiveLossTrackers.Remove(deadPtr);

                    if (prev.LastAliveCount > 0 &&
                        prev.TaskPtr != IntPtr.Zero &&
                        _reusableActiveTaskPtrs.Contains(prev.TaskPtr) &&
                        now - prev.LastSeenTime <= 20.0f &&
                        TryGetObjectivePositionByTaskPtr(activeObjectives, prev.TaskPtr, out Vector3 objPos) &&
                        (prev.LastPos - objPos).sqrMagnitude <= maxAttritionRadiusSq)
                    {
                        bool wipeReported = !VisionConfig.EnableRadiomanIntelNet.Value || prev.HadRadioContact;
                        if (!wipeReported)
                        {
                            // A nearby friendly radio-linked squad within 95m witnesses the squad wipe and reports it on the Net
                            for (int s = 0; s < sqCount; s++)
                            {
                                ref AiCore.SquadSnapshot ally = ref worldSquads[s];
                                if (ally.UnitCount > 0 &&
                                    ally.HasRadioOrRelay &&
                                    AiCore.AreSameSideFactions(prev.Faction, ally.Faction) &&
                                    (ally.RefPos - prev.LastPos).sqrMagnitude <= 95.0f * 95.0f)
                                {
                                    wipeReported = true;
                                    break;
                                }
                            }
                        }

                        if (wipeReported)
                        {
                            RecordObjectiveAttritionCasualties(prev.Faction, prev.TaskPtr, Mathf.Min(prev.LastAliveCount, 6), now);
                        }
                    }
                }
                _reusableDeadLossSquadPtrs.Clear();
            }
            _reusableSeenLossSquadPtrs.Clear();
        }

        private static void CollectActiveMacroObjectives(BattlePhase phase, List<MissionObjective> activeObjectives)
        {
            AiCore.CollectActiveMissionObjectives(phase, activeObjectives);
        }

        private static void TryUpdateLocalClientSquadLeaderSuggestion()
        {
            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (ReferenceEquals(localPlayer, null) || localPlayer == null || !localPlayer.IsAlive || string.IsNullOrEmpty(localPlayer.faction))
                return;

            Squad sq = localPlayer.joinedSquad;
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.Leader == null || sq.Leader.Pointer != localPlayer.Pointer)
                return;

            if (AiCore.IsTrueVehicleCrewSquad(sq) || !IsSquadConnectedToRadioNet(sq))
                return;

            BattleManager bm = BattleManager.instance;
            if (bm == null || bm.Pointer == IntPtr.Zero || BattleManager.isBattleEnded || bm.isPreview)
                return;

            BattlePhase phase = AiCore.TryGetCurrentBattlePhase(bm);
            var activeObjectives = _reusableActiveObjectives;
            CollectActiveMacroObjectives(phase, activeObjectives);
            if (activeObjectives.Count == 0)
                return;

            BattleData bd = null;
            try { bd = BattleManager.GetCurrentBattleData(); } catch { }
            _currentDirectorBattleData = bd;

            string faction = localPlayer.faction;
            var heldObjectives = _reusableHeldObjectives;
            var unheldObjectives = _reusableUnheldObjectives;
            heldObjectives.Clear();
            unheldObjectives.Clear();

            for (int i = 0; i < activeObjectives.Count; i++)
            {
                MissionObjective obj = activeObjectives[i];
                if (AiCore.ClassifyMissionObjectiveForFaction(obj, faction, bd, out bool isHeld, out bool canAttract, out _))
                {
                    if (isHeld)
                        heldObjectives.Add(obj);
                    else if (canAttract)
                        unheldObjectives.Add(obj);
                }
            }

            var allEnemyLeaderPositions = _reusableAllEnemyLeaderPositions;
            allEnemyLeaderPositions.Clear();
            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref worldSquads[s];
                if (sqSnap.LeaderIsAlive && sqSnap.UnitCount > 0 && !string.IsNullOrEmpty(sqSnap.Faction))
                    allEnemyLeaderPositions.Add(new KeyValuePair<string, Vector3>(sqSnap.Faction, sqSnap.RefPos));
            }

            TrySuggestObjectiveForPlayerSquadLeader(sq, faction, heldObjectives, unheldObjectives, null, allEnemyLeaderPositions);
        }

        private static bool TryComputeEnemyFrontReferencePoint(
            string faction,
            List<MissionObjective> heldObjectives,
            List<MissionObjective> unheldObjectives,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions,
            out Vector3 frontRef)
        {
            frontRef = Vector3.zero;
            if (unheldObjectives != null && unheldObjectives.Count > 0)
            {
                Vector3 sum = Vector3.zero;
                int n = 0;
                for (int i = 0; i < unheldObjectives.Count; i++)
                {
                    if (unheldObjectives[i] == null) continue;
                    sum += unheldObjectives[i].GetTaskPosition();
                    n++;
                }
                if (n > 0)
                {
                    frontRef = sum / n;
                    return true;
                }
            }

            if (allEnemyLeaderPositions != null && allEnemyLeaderPositions.Count > 0)
            {
                Vector3 sum = Vector3.zero;
                int n = 0;
                for (int i = 0; i < allEnemyLeaderPositions.Count; i++)
                {
                    var kv = allEnemyLeaderPositions[i];
                    if (AiCore.AreSameSideFactions(faction, kv.Key))
                        continue;
                    sum += kv.Value;
                    n++;
                }
                if (n > 0)
                {
                    frontRef = sum / n;
                    return true;
                }
            }

            if (heldObjectives != null && heldObjectives.Count > 0)
            {
                Vector3 heldMid = Vector3.zero;
                int hn = 0;
                for (int i = 0; i < heldObjectives.Count; i++)
                {
                    if (heldObjectives[i] == null) continue;
                    heldMid += heldObjectives[i].GetTaskPosition();
                    hn++;
                }
                if (hn > 0)
                {
                    heldMid /= hn;
                    if (AiCore.TryGetEnemySpawnDirection(faction, heldMid, out Vector3 spDir))
                    {
                        frontRef = heldMid + spDir * 220.0f;
                        return true;
                    }
                }
            }

            return false;
        }

        private static void UpdateHqBattlePlanForFaction(
            string faction,
            BattleData bd,
            List<MissionObjective> heldObjectives,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions,
            bool hasEnemyFrontRef,
            Vector3 enemyFrontRef,
            float now)
        {
            int sIdx = EmergentRuntimeBridge.ResolveSideIndex(faction);
            HqBattlePlanState plan = _hqBattlePlans[sIdx];

            int fN = 0;
            for (int i = 0; i < eligibleSquads.Count && fN < _directorFriendlyPos.Length; i++)
            {
                Squad sq = eligibleSquads[i];
                if (sq != null && sq.Leader != null && sq.Leader.transform != null)
                {
                    Vector3 p = sq.Leader.transform.position;
                    _directorFriendlyPos[fN++] = new PointXZ(p.x, p.z);
                }
            }

            int eN = 0;
            for (int i = 0; i < allEnemyLeaderPositions.Count && eN < _directorEnemyPos.Length; i++)
            {
                var kv = allEnemyLeaderPositions[i];
                if (!AiCore.AreSameSideFactions(faction, kv.Key))
                {
                    _directorEnemyPos[eN++] = new PointXZ(kv.Value.x, kv.Value.z);
                }
            }

            if (fN > 0 && eN > 0 &&
                CommandAndHqPolicy.TryComputeFrontLineSeam(
                    _directorFriendlyPos,
                    fN,
                    _directorEnemyPos,
                    eN,
                    out float fx0,
                    out float fz0,
                    out float fx1,
                    out float fz1,
                    out float fdx,
                    out float fdz))
            {
                plan.HasActiveFrontLine = true;
                plan.FrontX0 = fx0;
                plan.FrontZ0 = fz0;
                plan.FrontX1 = fx1;
                plan.FrontZ1 = fz1;
                plan.FrontDirX = fdx;
                plan.FrontDirZ = fdz;
            }
            else if (hasEnemyFrontRef && heldObjectives != null && heldObjectives.Count > 0)
            {
                Vector3 anchor = heldObjectives[0].GetTaskPosition();
                Vector3 toEnemy = enemyFrontRef - anchor;
                toEnemy.y = 0f;
                if (toEnemy.sqrMagnitude >= 9.0f)
                {
                    Vector3 d = toEnemy.normalized;
                    Vector3 mid = Vector3.Lerp(anchor, enemyFrontRef, 0.45f);
                    Vector3 tan = new Vector3(-d.z, 0f, d.x);
                    plan.HasActiveFrontLine = true;
                    plan.FrontX0 = mid.x - tan.x * 85f;
                    plan.FrontZ0 = mid.z - tan.z * 85f;
                    plan.FrontX1 = mid.x + tan.x * 85f;
                    plan.FrontZ1 = mid.z + tan.z * 85f;
                    plan.FrontDirX = d.x;
                    plan.FrontDirZ = d.z;
                }
                else
                {
                    plan.HasActiveFrontLine = false;
                }
            }
            else
            {
                plan.HasActiveFrontLine = false;
            }

            // Detect breach of previous defensive line before updating anchors
            if (plan.HasDefensiveLine)
            {
                bool lostAnchor0 = plan.AnchoredTaskPtr0 != IntPtr.Zero &&
                                   IsTaskPtrInList(plan.AnchoredTaskPtr0, unheldObjectives);
                bool lostAnchor1 = plan.AnchoredTaskPtr1 != IntPtr.Zero &&
                                   IsTaskPtrInList(plan.AnchoredTaskPtr1, unheldObjectives);
                float maxDrain = 0f;
                for (int h = 0; h < heldObjectives.Count; h++)
                {
                    MissionObjective ho = heldObjectives[h];
                    if (ho == null || ho.missionTask == null) continue;
                    IntPtr tp = ho.missionTask.Pointer;
                    if ((tp == plan.AnchoredTaskPtr0 || tp == plan.AnchoredTaskPtr1) &&
                        AiCore.ClassifyMissionObjectiveForFaction(ho, faction, bd, out bool ih, out _, out float urg) &&
                        ih &&
                        urg > maxDrain)
                    {
                        maxDrain = urg;
                    }
                }

                float midX = (plan.DefLineX0 + plan.DefLineX1) * 0.5f;
                float midZ = (plan.DefLineZ0 + plan.DefLineZ1) * 0.5f;
                float halfW = 0.5f * Mathf.Sqrt(
                    (plan.DefLineX1 - plan.DefLineX0) * (plan.DefLineX1 - plan.DefLineX0) +
                    (plan.DefLineZ1 - plan.DefLineZ0) * (plan.DefLineZ1 - plan.DefLineZ0));

                bool breached = CommandAndHqPolicy.EvaluateDefensiveLineBreach(midX, midZ, plan.DefFaceDirX, plan.DefFaceDirZ, halfW, 0f, 0f, lostAnchor0 || lostAnchor1, maxDrain);
                if (!breached && eN > 0)
                {
                    for (int e = 0; e < eN; e++)
                    {
                        if (CommandAndHqPolicy.EvaluateDefensiveLineBreach(midX, midZ, plan.DefFaceDirX, plan.DefFaceDirZ, halfW, _directorEnemyPos[e].X, _directorEnemyPos[e].Z, false, 0f))
                        {
                            breached = true;
                            break;
                        }
                    }
                }

                if (breached && (!plan.LineBreached || now >= plan.BreachUntil))
                {
                    plan.LineBreached = true;
                    plan.BreachUntil = now + 22.0f;
                    plan.ReplanGeneration++;
                    // Clear non-player reserve task commitment hysteresis so HQ immediately replans around breach
                    for (int s = 0; s < eligibleSquads.Count; s++)
                    {
                        Squad sq = eligibleSquads[s];
                        if (sq != null && !AiCore.HasAnyHumanPlayerInSquad(sq) && !IsSquadLockedInCloseFirefight(sq))
                            _squadTaskCommittedUntil.Remove(sq.Pointer);
                    }
                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug("HqDefenseLine", $"{faction} HQ defensive line BREACHED (gen:{plan.ReplanGeneration}) -> triggering immediate replan.", 4.0f);
                    }
                }
                else if (plan.LineBreached && now >= plan.BreachUntil)
                {
                    plan.LineBreached = false;
                }
            }

            if (heldObjectives != null && heldObjectives.Count > 0 && hasEnemyFrontRef)
            {
                Vector3 a0 = heldObjectives[0].GetTaskPosition();
                plan.AnchoredTaskPtr0 = heldObjectives[0].missionTask != null ? heldObjectives[0].missionTask.Pointer : IntPtr.Zero;
                plan.AnchoredTaskPtr1 = IntPtr.Zero;

                Vector3 face = enemyFrontRef - a0;
                face.y = 0f;
                Vector3 faceDir = face.sqrMagnitude > 1.0f ? face.normalized : Vector3.forward;

                if (heldObjectives.Count >= 2)
                {
                    Vector3 a1 = heldObjectives[1].GetTaskPosition();
                    Vector3 mid = (a0 + a1) * 0.5f;
                    Vector3 f2 = enemyFrontRef - mid;
                    f2.y = 0f;
                    if (f2.sqrMagnitude > 1.0f)
                        faceDir = f2.normalized;

                    Vector3 span = a1 - a0;
                    span.y = 0f;
                    if (span.magnitude >= 24.0f)
                    {
                        plan.AnchoredTaskPtr1 = heldObjectives[1].missionTask != null ? heldObjectives[1].missionTask.Pointer : IntPtr.Zero;
                        Vector3 spanDir = span.normalized;
                        Vector3 p0 = a0 - spanDir * 36.0f + faceDir * 24.0f;
                        Vector3 p1 = a1 + spanDir * 36.0f + faceDir * 24.0f;
                        plan.HasDefensiveLine = true;
                        plan.DefLineX0 = p0.x;
                        plan.DefLineZ0 = p0.z;
                        plan.DefLineX1 = p1.x;
                        plan.DefLineZ1 = p1.z;
                        plan.DefFaceDirX = faceDir.x;
                        plan.DefFaceDirZ = faceDir.z;
                    }
                }

                if (plan.AnchoredTaskPtr1 == IntPtr.Zero)
                {
                    Vector3 tan = new Vector3(-faceDir.z, 0f, faceDir.x);
                    Vector3 p0 = a0 - tan * 72.0f + faceDir * 26.0f;
                    Vector3 p1 = a0 + tan * 72.0f + faceDir * 26.0f;
                    plan.HasDefensiveLine = true;
                    plan.DefLineX0 = p0.x;
                    plan.DefLineZ0 = p0.z;
                    plan.DefLineX1 = p1.x;
                    plan.DefLineZ1 = p1.z;
                    plan.DefFaceDirX = faceDir.x;
                    plan.DefFaceDirZ = faceDir.z;
                }
            }
            else
            {
                plan.HasDefensiveLine = false;
                plan.AnchoredTaskPtr0 = IntPtr.Zero;
                plan.AnchoredTaskPtr1 = IntPtr.Zero;
                plan.LineBreached = false;
            }

            _hqBattlePlans[sIdx] = plan;
        }

        private static bool IsTaskPtrInList(IntPtr taskPtr, List<MissionObjective> list)
        {
            if (taskPtr == IntPtr.Zero || list == null)
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].missionTask != null && list[i].missionTask.Pointer == taskPtr)
                    return true;
            }
            return false;
        }

        private static void SortHeldObjectivesForFaction(
            string faction,
            bool isDefender,
            List<MissionObjective> heldObjectives,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions,
            bool hasEnemyFrontRef,
            Vector3 enemyFrontRef)
        {
            if (heldObjectives == null || heldObjectives.Count <= 1)
                return;
            _sortThreatFaction = faction;
            _sortThreatEnemyPositions = allEnemyLeaderPositions;
            _hasSortEnemyFrontRef = hasEnemyFrontRef;
            _sortEnemyFrontRef = enemyFrontRef;
            _sortFrontlineBias = isDefender ? AiCore.ActiveMissionOverrides.DefenderFrontlineBias : 1.0f;
            heldObjectives.Sort(_heldObjectiveThreatComparison);
        }

        private static MissionObjective PickBestDefenseObjectiveForSquad(
            Vector3 leaderPos,
            string faction,
            List<MissionObjective> heldObjectives,
            List<Squad> eligibleSquads)
        {
            if (heldObjectives == null || heldObjectives.Count == 0)
                return null;
            if (heldObjectives.Count == 1)
                return heldObjectives[0];

            int frontTierCount = Mathf.Min(heldObjectives.Count, Mathf.Max(1, (heldObjectives.Count + 1) / 2));
            bool anyFrontEmpty = false;
            for (int h = 0; h < frontTierCount; h++)
            {
                MissionObjective fObj = heldObjectives[h];
                if (fObj == null || fObj.missionTask == null) continue;
                if (CountAlliedGroundSquadsOnObjective(faction, fObj.missionTask.Pointer, fObj.GetTaskPosition(), true) == 0)
                {
                    anyFrontEmpty = true;
                    break;
                }
            }

            float idealSqPerObj = Mathf.Max(1.0f, eligibleSquads.Count / (float)heldObjectives.Count);
            MissionObjective best = heldObjectives[0];
            float bestScore = float.MaxValue;

            for (int h = 0; h < heldObjectives.Count; h++)
            {
                MissionObjective obj = heldObjectives[h];
                if (obj == null || obj.missionTask == null) continue;
                Vector3 objPos = obj.GetTaskPosition();
                int assigned = CountAlliedGroundSquadsOnObjective(faction, obj.missionTask.Pointer, objPos, true);
                float dist = Vector3.Distance(leaderPos, objPos) + 30.0f;
                bool isFront = h < frontTierCount;
                float weight = isFront ? 0.65f : (anyFrontEmpty || assigned >= 1 ? 3.20f : 1.45f);

                if (isFront && assigned == 0)
                    weight *= 0.35f;
                else if (assigned >= idealSqPerObj)
                    weight *= 1.0f + (assigned - idealSqPerObj + 1.0f) * 0.60f;

                weight *= (1.0f + h * 0.25f);
                float score = dist * weight;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = obj;
                }
            }

            return best;
        }

        private static void TryDispatchDefenderRetakeFlank(
            string faction,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            HashSet<IntPtr> garrisonSquads,
            float now)
        {
            if (unheldObjectives == null || unheldObjectives.Count == 0 || eligibleSquads.Count < 3)
                return;

            int activeCounterPushSquads = 0;
            Squad bestFlanker = null;
            float bestDistSq = float.MaxValue;
            Vector3 flankTargetPos = unheldObjectives[0].GetTaskPosition();

            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad sq = eligibleSquads[s];
                if (sq == null || sq.Pointer == IntPtr.Zero || (garrisonSquads != null && garrisonSquads.Contains(sq.Pointer)))
                    continue;
                if (!IsSquadTaskInObjectiveList(sq, unheldObjectives))
                    continue;

                int flankAlive = AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot flkSnap)
                    ? flkSnap.UnitCount
                    : (sq.units != null ? sq.units.Count : 0);
                if (!CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(flankAlive, isAlreadyInsideUnheldObjective: false))
                    continue;

                activeCounterPushSquads++;
                if (activeCounterPushSquads < 2 ||
                    AiCore.HasAnyHumanPlayerInSquad(sq) ||
                    sq.Leader == null || sq.Leader.transform == null ||
                    sq.InChargeTime() || IsSquadActivelyRetreating(sq.Pointer, now) ||
                    IsSquadLockedInCloseFirefight(sq) ||
                    _squadOrderedToVehicle.ContainsKey(sq.Pointer))
                {
                    continue;
                }

                if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) &&
                    (now < b.NextHammerOrderTime || now < b.NetDirectiveExpireTime))
                {
                    continue;
                }

                if (!TryGetAliveSquadLeaderPos(sq, out Vector3 sqLeaderPos))
                    continue;

                Vector3 tgtPos = sq.currentTask != null ? sq.currentTask.GetTaskDestination() : flankTargetPos;
                float dSq = (tgtPos - sqLeaderPos).sqrMagnitude;
                if (dSq >= 52f * 52f && dSq <= 210f * 210f && dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestFlanker = sq;
                    flankTargetPos = tgtPos;
                }
            }

            if (bestFlanker == null || !TryGetAliveSquadLeaderPos(bestFlanker, out Vector3 flankerStartPos))
                return;

            Vector3 toObj = flankTargetPos - flankerStartPos;
            toObj.y = 0f;
            float d = toObj.magnitude;
            if (d < 10f) return;

            Vector3 fwd = toObj / d;
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            int prefSide = ((AiCore.GetDeterministicHash(bestFlanker.Pointer, 701) & 1) == 0) ? 1 : -1;
            if (!TrySelectSafeFlankDirection(flankerStartPos, fwd, right, flankTargetPos, 0.42f, 0.907f, prefSide, out Vector3 flankDir, out int chosenSide))
                return;

            bool syncOnline = Photon.Pun.PhotonNetwork.InRoom;
            if (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.45f))
                return;
            try
            {
                bestFlanker.AttackFromSide(flankDir, flankTargetPos, 24.0f);
                if (_squadBlackboards.TryGetValue(bestFlanker.Pointer, out SquadBlackboard fb))
                {
                    fb.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                    fb.NetDirectiveExpireTime = now + 26.0f;
                    fb.NetDirectiveTargetPos = flankTargetPos;
                    fb.NextHammerOrderTime = now + 28.0f;
                    IntPtr fbTaskPtr = bestFlanker.currentTask != null ? bestFlanker.currentTask.Pointer : IntPtr.Zero;
                    RecordPersistentFlankCorridor(ref fb, fbTaskPtr, (sbyte)chosenSide, flankerStartPos, flankTargetPos, right, now);
                    _squadBlackboards[bestFlanker.Pointer] = fb;
                }
                GoapPinAndFlankCount++;
                if (VisionConfig.DebugLogging.Value)
                    AiCore.LogDebug("MacroDirector", $"{faction} defender squad '{bestFlanker.squadName}' executing behind-lines retake flank!", 4.0f);
            }
            catch { }
        }

        private static void TryDispatchInvaderCounterFlankInterceptor(
            string faction,
            List<MissionObjective> heldObjectives,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            HashSet<IntPtr> garrisonSquads,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions,
            float now)
        {
            if (eligibleSquads.Count < 3 || allEnemyLeaderPositions == null || allEnemyLeaderPositions.Count == 0 || unheldObjectives.Count == 0)
                return;

            Vector3 mainTargetPos = unheldObjectives[0].GetTaskPosition();
            Vector3 threatPos = Vector3.zero;
            bool foundFlankThreat = false;
            float bestThreatScore = float.MaxValue;

            for (int e = 0; e < allEnemyLeaderPositions.Count; e++)
            {
                var kv = allEnemyLeaderPositions[e];
                if (AiCore.AreSameSideFactions(faction, kv.Key))
                    continue;

                Vector3 ep = kv.Value;
                bool nearHeldOrAlly = false;
                for (int h = 0; h < heldObjectives.Count; h++)
                {
                    if ((heldObjectives[h].GetTaskPosition() - ep).sqrMagnitude <= 165f * 165f)
                    {
                        nearHeldOrAlly = true;
                        break;
                    }
                }
                if (!nearHeldOrAlly)
                {
                    for (int s = 0; s < eligibleSquads.Count; s++)
                    {
                        if (TryGetAliveSquadLeaderPos(eligibleSquads[s], out Vector3 allyPos) &&
                            (allyPos - ep).sqrMagnitude <= 145f * 145f)
                        {
                            nearHeldOrAlly = true;
                            break;
                        }
                    }
                }
                if (!nearHeldOrAlly)
                    continue;

                // Measure lateral offset off main friendly attack corridor
                if (TryGetAliveSquadLeaderPos(eligibleSquads[0], out Vector3 refSqPos))
                {
                    Vector3 corr = mainTargetPos - refSqPos;
                    corr.y = 0f;
                    if (corr.sqrMagnitude > 16f)
                    {
                        Vector3 cFwd = corr.normalized;
                        Vector3 rel = ep - refSqPos;
                        rel.y = 0f;
                        float lat = Mathf.Abs(rel.x * (-cFwd.z) + rel.z * cFwd.x);
                        if (lat < 42.0f)
                            continue;
                    }
                }

                float dMainSq = (ep - mainTargetPos).sqrMagnitude;
                if (dMainSq < bestThreatScore)
                {
                    bestThreatScore = dMainSq;
                    threatPos = ep;
                    foundFlankThreat = true;
                }
            }

            if (!foundFlankThreat)
                return;

            Squad bestInterceptor = null;
            float bestDistSq = 155f * 155f;
            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad cand = eligibleSquads[s];
                if (cand == null || cand.Pointer == IntPtr.Zero || (garrisonSquads != null && garrisonSquads.Contains(cand.Pointer)))
                    continue;
                if (AiCore.HasAnyHumanPlayerInSquad(cand) || !TryGetAliveSquadLeaderPos(cand, out Vector3 candPos))
                    continue;
                if (cand.InChargeTime() || IsSquadActivelyRetreating(cand.Pointer, now) ||
                    IsSquadLockedInCloseFirefight(cand) || _squadOrderedToVehicle.ContainsKey(cand.Pointer) ||
                    IsSquadDugInFortifiedCover(cand))
                {
                    continue;
                }
                if (cand.order == Order.defend &&
                    cand.Leader != null &&
                    IsSquadActivelyDefendingHeldObjective(cand, AiCore.GetCachedFaction(cand.Leader)))
                {
                    int inCovCount = 0;
                    var cUnits = cand.units;
                    if (cUnits != null)
                    {
                        for (int ci = 0; ci < cUnits.Count; ci++)
                        {
                            Soldier cu = cUnits[ci];
                            if (cu != null && cu.Pointer != IntPtr.Zero && !cu.IsDead && cu.IsOnCover())
                                inCovCount++;
                        }
                    }
                    if (inCovCount >= 2)
                        continue;
                }
                if (_squadBlackboards.TryGetValue(cand.Pointer, out SquadBlackboard b) &&
                    (now < b.NextHammerOrderTime || now < b.NetDirectiveExpireTime))
                {
                    continue;
                }

                float dSq = (candPos - threatPos).sqrMagnitude;
                if (dSq >= 28f * 28f && dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestInterceptor = cand;
                }
            }

            if (bestInterceptor == null || !TryGetAliveSquadLeaderPos(bestInterceptor, out Vector3 interceptorStartPos))
                return;

            Vector3 toThreat = threatPos - interceptorStartPos;
            toThreat.y = 0f;
            float d = toThreat.magnitude;
            if (d < 8f) return;

            Vector3 fwd = toThreat / d;
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            int prefSide = ((AiCore.GetDeterministicHash(bestInterceptor.Pointer, 709) & 1) == 0) ? 1 : -1;
            if (!TrySelectSafeFlankDirection(interceptorStartPos, fwd, right, threatPos, 0.58f, 0.815f, prefSide, out Vector3 interceptDir, out int chosenSide))
                return;

            bool syncOnline = Photon.Pun.PhotonNetwork.InRoom;
            if (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.45f))
                return;
            try
            {
                bestInterceptor.AttackFromSide(interceptDir, threatPos, 20.0f);
                if (_squadBlackboards.TryGetValue(bestInterceptor.Pointer, out SquadBlackboard ib))
                {
                    ib.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                    ib.NetDirectiveExpireTime = now + 24.0f;
                    ib.NetDirectiveTargetPos = threatPos;
                    ib.NextHammerOrderTime = now + 28.0f;
                    IntPtr ibTaskPtr = bestInterceptor.currentTask != null ? bestInterceptor.currentTask.Pointer : IntPtr.Zero;
                    RecordPersistentFlankCorridor(ref ib, ibTaskPtr, (sbyte)chosenSide, interceptorStartPos, threatPos, right, now);
                    _squadBlackboards[bestInterceptor.Pointer] = ib;
                }
                GoapPinAndFlankCount++;
                if (VisionConfig.DebugLogging.Value)
                    AiCore.LogDebug("MacroDirector", $"{faction} invader squad '{bestInterceptor.squadName}' intercepting enemy flank threat!", 4.0f);
            }
            catch { }
        }

        private static bool IsObjectiveKnownDefendedByIntel(
            MissionObjective obj,
            string faction,
            float now)
        {
            if (obj == null || obj.missionTask == null || string.IsNullOrEmpty(faction))
                return false;

            Vector3 objPos = obj.GetTaskPosition();
            IntPtr taskPtr = obj.missionTask.Pointer;
            const float intelRadSq = 95.0f * 95.0f;

            // 1. Radio-Net confirmed enemy clusters
            int clCount = _knownEnemyClusters.Count;
            for (int c = 0; c < clCount; c++)
            {
                KnownEnemyCluster cl = _knownEnemyClusters[c];
                if (!AiCore.AreSameSideFactions(faction, cl.Faction) &&
                    (cl.Position - objPos).sqrMagnitude <= intelRadSq)
                {
                    return true;
                }
            }

            // 2. Recent team casualties recorded at this objective
            if (_objectiveAttrition.TryGetValue(new ObjectiveAttritionKey { Faction = faction, TaskPtr = taskPtr }, out ObjectiveAttritionState attr) &&
                attr.DecayedLosses >= 1.5f &&
                (now - attr.LastUpdateTime) <= 35.0f)
            {
                return true;
            }

            // 3. Audible enemy gunfire near the objective
            if (VisionPatches.TryGetNearestEnemyGunfirePosition(objPos, faction, 95.0f, 12.0f, out _))
                return true;

            // 4. Spotted or actively combat-aware enemy squads near the objective (never unspotted global scan)
            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot snap = ref worldSquads[i];
                if (!snap.LeaderIsAlive || string.IsNullOrEmpty(snap.Faction) || !snap.IsSpottedOrAware)
                    continue;
                if (!AiCore.AreSameSideFactions(faction, snap.Faction) &&
                    (snap.RefPos - objPos).sqrMagnitude <= intelRadSq)
                {
                    return true;
                }
            }

            return false;
        }

        private static IntPtr _lastObservedBattlePhasePtr;
        private static int _lastObservedObjectiveSetHash;
        private static readonly IntPtr[] _reusableActiveTaskArray = new IntPtr[32];
        private static int _reusableActiveTaskCount;
        private static readonly List<IntPtr> _reusableRetiredGarrisonKeys = new List<IntPtr>(16);

        private static void ReleaseStaleSectorCoverLocksForSquad(Squad sq, Vector3 newTargetPos, float keepRadius)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || AiCore.HasAnyHumanPlayerInSquad(sq) || sq.units == null)
                return;

            var units = sq.units;
            int uCount = units.Count;
            float keepSq = keepRadius > 0f ? keepRadius * keepRadius : -1f;

            for (int i = 0; i < uCount; i++)
            {
                Soldier u = units[i];
                if (u == null ||
                    u.Pointer == IntPtr.Zero ||
                    !u.IsAlive ||
                    !u.IsAI() ||
                    !AiCore.IsLocallyOwnedBot(u) ||
                    AiCore.IsSoldierInVehicleOrTransition(u))
                {
                    continue;
                }

                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(u);
                if (h == null || h.Tr == null)
                    continue;

                AiCore.CachedDestKind dk = AiCore.ResolveTargetDestination(h);
                if (dk == AiCore.CachedDestKind.VehicleRepair || dk == AiCore.CachedDestKind.MedicHeal)
                    continue;

                bool isStale = keepSq < 0f || (h.Tr.position - newTargetPos).sqrMagnitude > keepSq;
                if (!isStale && dk == AiCore.CachedDestKind.CombatCover && h.CachedCover != null)
                {
                    isStale = (h.CachedCover.GetCoverPosition() - newTargetPos).sqrMagnitude > keepSq;
                }

                if (!isStale)
                    continue;

                h.Stance.CoverSettledUntil = 0f;
                h.Stance.LocalCoverProtectedUntil = 0f;
                h.Stance.SettledCoverPtr = IntPtr.Zero;
                CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(u.Pointer);
                if (u.HasDestinationAssigned &&
                    (dk == AiCore.CachedDestKind.CombatCover || dk == AiCore.CachedDestKind.DestinationWithoutCover) &&
                    !_assignedEmplacementVehicle.ContainsKey(u.Pointer))
                {
                    u.CoverPosition(null);
                }
            }
        }

        private static bool IsSquadAnyMemberInTransportOrTransition(Squad sq)
        {
            if (sq == null || sq.units == null)
                return false;
            var units = sq.units;
            int uCount = units.Count;
            for (int i = 0; i < uCount; i++)
            {
                Soldier u = units[i];
                if (u != null && u.Pointer != IntPtr.Zero && u.IsAlive && AiCore.IsSoldierInVehicleOrTransition(u))
                    return true;
            }
            return false;
        }

        private static bool IsSquadBoundToOperativeStaticEmplacement(Squad sq)
        {
            if (sq == null || sq.units == null)
                return false;
            var units = sq.units;
            int uCount = units.Count;
            for (int i = 0; i < uCount; i++)
            {
                Soldier u = units[i];
                if (u != null && u.Pointer != IntPtr.Zero && u.IsAlive && u.dontLeaveVehicle &&
                    AiCore.IsSoldierHoldingOperativeStaticEmplacement(u))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsSquadUnloadingOrScripted(Squad sq, ref AiCore.SquadSnapshot sqSnap)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return true;

            if (IsSquadBoundToOperativeStaticEmplacement(sq))
                return true;

            Soldier leader = sqSnap.Leader;
            bool leaderCantCommand = leader == null ||
                                     leader.dontLeaveVehicle ||
                                     (leader.Params != null && (!leader.Params.canGiveOrders || !leader.Params.canMove));
            bool hasAiCovert = _squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard sb) && sb.IsAiCovertHoldFireActive;
            bool scriptedHold = sq.HoldFire && !hasAiCovert;

            bool anyInVehicleOrTrans = leader != null && AiCore.IsSoldierInVehicleOrTransition(leader);
            if (!anyInVehicleOrTrans && sqSnap.UnitCount > 0)
            {
                var soldiers = AiCore.WorldSoldiers;
                int uStart = Math.Max(0, sqSnap.UnitStartIndex);
                int uEnd = Math.Min(AiCore.WorldSoldierCount, uStart + sqSnap.UnitCount);
                for (int uIdx = uStart; uIdx < uEnd; uIdx++)
                {
                    ref AiCore.SoldierSnapshot us = ref soldiers[uIdx];
                    if (us.IsOnVehicle || (us.Ref != null && AiCore.IsSoldierInVehicleOrTransition(us.Ref)))
                    {
                        anyInVehicleOrTrans = true;
                        break;
                    }
                }
            }

            return CommandAndHqPolicy.IsSquadUnavailableForHqReinforcement(
                fullySpawned: sq.fullySpawned,
                anyMemberInTransportOrTransition: anyInVehicleOrTrans,
                leaderCannotGiveOrdersOrMove: leaderCantCommand,
                hasScriptedHoldFire: scriptedHold,
                isPlayerSquad: sqSnap.IsPlayerInSquad,
                isVehicleCrew: sqSnap.IsVehicleCrew);
        }

        private static bool IsSquadEligibleForCoordinatedCounterattack(Squad sq, float now)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || AiCore.HasAnyHumanPlayerInSquad(sq) || !sq.fullySpawned)
                return false;
            if (IsSquadBoundToOperativeStaticEmplacement(sq))
                return false;
            Soldier leader = sq.Leader;
            if (leader == null || !leader.IsAlive || !AiCore.IsLocallyOwnedBot(leader) || leader.dontLeaveVehicle)
                return false;
            if (leader.Params != null && (!leader.Params.canGiveOrders || !leader.Params.canMove))
                return false;
            if (sq.isChargeSquad || sq.InChargeTime() || IsSquadAnyMemberInTransportOrTransition(sq))
                return false;
            if (IsSquadActivelyRetreating(sq.Pointer, now) ||
                IsSquadLockedInCloseFirefight(sq) ||
                IsSquadVehicleSeekingRepairStation(sq) ||
                IsSquadVehicleAnsweringTankSupport(sq) ||
                IsSquadVehicleHoldingObjectiveStandoff(sq) ||
                _squadOrderedToVehicle.ContainsKey(sq.Pointer))
            {
                return false;
            }

            bool hasBhCovertHold = _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) && b.IsAiCovertHoldFireActive;
            if (sq.HoldFire && !hasBhCovertHold)
                return false;

            return true;
        }

        private static MissionObjective PickReachableRallyObjectiveForFaction(
            string faction,
            BattleData bd,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            float now)
        {
            if (unheldObjectives == null || unheldObjectives.Count == 0)
                return null;
            if (unheldObjectives.Count == 1)
                return unheldObjectives[0];

            Vector3 centroid = Vector3.zero;
            int n = 0;
            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad sq = eligibleSquads[s];
                if (sq != null && sq.Leader != null && sq.Leader.transform != null)
                {
                    centroid += sq.Leader.transform.position;
                    n++;
                }
            }
            if (n > 0)
                centroid /= n;

            MissionObjective best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < unheldObjectives.Count; i++)
            {
                MissionObjective obj = unheldObjectives[i];
                if (obj == null || obj.missionTask == null || obj.missionTask.Pointer == IntPtr.Zero)
                    continue;

                Vector3 pos = obj.GetTaskPosition();
                float score = (n > 0 ? Vector3.Distance(centroid, pos) : 0f) + 30.0f;

                if (AiCore.ClassifyMissionObjectiveForFaction(obj, faction, bd, out bool ih, out _, out float urg) && !ih && urg >= 0.15f)
                    score *= Mathf.Lerp(0.85f, 0.50f, urg);

                if (_objectiveAttrition.TryGetValue(new ObjectiveAttritionKey { Faction = faction, TaskPtr = obj.missionTask.Pointer }, out ObjectiveAttritionState attr) &&
                    now < attr.AvoidUntil)
                {
                    score *= 2.4f;
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    best = obj;
                }
            }

            return best ?? unheldObjectives[0];
        }

        private static void TryCoordinateCounterattackStagingForFaction(
            string faction,
            BattleData bd,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            HashSet<IntPtr> garrisonSquads,
            float now)
        {
            if (unheldObjectives == null || unheldObjectives.Count == 0 || eligibleSquads == null || eligibleSquads.Count == 0)
                return;

            bool syncOnline = Photon.Pun.PhotonNetwork.InRoom;
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            bool lowTickets = bd != null && !ConquestEconomy.IsActive && bd.invadersTickets > 0 && bd.IsInvaderFaction(faction) &&
                              (bd.GetRemainingInvaderTickets() / Mathf.Max(40.0f, (float)bd.invadersTickets)) <= 0.16f;

            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad sq = eligibleSquads[s];
                if (sq == null || sq.Pointer == IntPtr.Zero)
                    continue;

                _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b);
                bool wasStaging = b.IsStagingCounterattack;

                if ((garrisonSquads != null && garrisonSquads.Contains(sq.Pointer)) ||
                    !IsSquadEligibleForCoordinatedCounterattack(sq, now))
                {
                    if (wasStaging)
                    {
                        b.IsStagingCounterattack = false;
                        b.CounterattackStageUntil = 0f;
                        b.CounterattackTargetTaskPtr = IntPtr.Zero;
                        _squadBlackboards[sq.Pointer] = b;
                    }
                    continue;
                }

                IntPtr curTaskPtr = sq.currentTask != null ? sq.currentTask.Pointer : IntPtr.Zero;
                MissionObjective targetObj = null;
                for (int o = 0; o < unheldObjectives.Count; o++)
                {
                    MissionObjective uo = unheldObjectives[o];
                    if (uo != null && uo.missionTask != null && uo.missionTask.Pointer == curTaskPtr)
                    {
                        targetObj = uo;
                        break;
                    }
                }

                if (targetObj == null || (wasStaging && b.CounterattackTargetTaskPtr != curTaskPtr))
                {
                    if (wasStaging)
                    {
                        b.IsStagingCounterattack = false;
                        b.CounterattackStageUntil = 0f;
                        b.CounterattackTargetTaskPtr = IntPtr.Zero;
                        _squadBlackboards[sq.Pointer] = b;
                    }
                    if (targetObj == null)
                        continue;
                }

                if (!TryGetAliveSquadLeaderPos(sq, out Vector3 leaderPos))
                    continue;
                Vector3 objPos = targetObj.GetTaskPosition();
                float distToObj = Vector3.Distance(leaderPos, objPos);

                bool hasInbound = false;
                float minReinforcementGap = float.MaxValue;
                IntPtr bestSupportSqPtr = IntPtr.Zero;
                int bestSupportAlive = 0;
                for (int r = 0; r < eligibleSquads.Count; r++)
                {
                    if (r == s) continue;
                    Squad other = eligibleSquads[r];
                    if (other == null || other.Pointer == IntPtr.Zero || (garrisonSquads != null && garrisonSquads.Contains(other.Pointer)))
                        continue;
                    if (other.currentTask == null || other.currentTask.Pointer != curTaskPtr)
                        continue;
                    if (!IsSquadEligibleForCoordinatedCounterattack(other, now))
                        continue;
                    if (!TryGetAliveSquadLeaderPos(other, out Vector3 otherPos))
                        continue;

                    float otherDistToObj = Vector3.Distance(otherPos, objPos);
                    if (otherDistToObj >= distToObj - 12.0f)
                    {
                        hasInbound = true;
                        float gap = Vector3.Distance(leaderPos, otherPos);
                        if (gap < minReinforcementGap)
                        {
                            minReinforcementGap = gap;
                            bestSupportSqPtr = other.Pointer;
                            bestSupportAlive = other.units != null ? other.units.Count : 0;
                        }
                    }
                }

                float capUrg = 0f;
                AiCore.ClassifyMissionObjectiveForFaction(targetObj, faction, bd, out _, out _, out capUrg);
                bool objDefended = IsObjectiveKnownDefendedByIntel(targetObj, faction, now);
                bool urgent = capUrg >= 0.30f || lowTickets;
                bool freshlyLost = _objectiveLostToInvaderAt.TryGetValue(curTaskPtr, out float lostAt) && (now - lostAt) <= 45.0f;

                CoordinatedCounterattackAction action = CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(
                    objDefended,
                    hasInbound,
                    distToObj,
                    minReinforcementGap,
                    wasStaging,
                    now,
                    b.CounterattackStageUntil,
                    urgent,
                    freshlyLostObjective: freshlyLost);

                if (wasStaging && action == CoordinatedCounterattackAction.StageForReinforcements && b.CounterattackSupportSquadPtr != IntPtr.Zero)
                {
                    bool supStillAssigned = false;
                    int supAliveNow = 0;
                    bool supRecalled = garrisonSquads != null && garrisonSquads.Contains(b.CounterattackSupportSquadPtr);
                    var wSquads = AiCore.WorldSquads;
                    int wSqCount = AiCore.WorldSquadCount;
                    for (int ws = 0; ws < wSqCount; ws++)
                    {
                        if (wSquads[ws].Ptr == b.CounterattackSupportSquadPtr)
                        {
                            supAliveNow = wSquads[ws].UnitCount;
                            Squad sRef = wSquads[ws].Ref;
                            supStillAssigned = sRef != null && sRef.currentTask != null && sRef.currentTask.Pointer == curTaskPtr;
                            break;
                        }
                    }

                    if (CommandAndHqPolicy.EvaluateStagedCounterattackReassessment(
                        isConnectedToRadioNet: IsSquadConnectedToRadioNet(sq),
                        supportStillAssignedToTarget: supStillAssigned,
                        supportAliveCount: supAliveNow,
                        supportInitialAlive: b.CounterattackSupportInitialAlive,
                        supportRecalledToGarrison: supRecalled,
                        now: now,
                        stageUntil: b.CounterattackStageUntil))
                    {
                        action = CoordinatedCounterattackAction.ReleaseLaunch;
                    }
                }

                if (action == CoordinatedCounterattackAction.StageForReinforcements)
                {
                    if (!wasStaging)
                    {
                        if (Time.frameCount == _lastMacroImmediateOrderFrame ||
                            (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            continue;
                        }

                        Vector3 approach = leaderPos - objPos;
                        approach.y = 0f;
                        Vector3 awayDir = approach.sqrMagnitude > 4f
                            ? approach.normalized
                            : (AiCore.IsUnityAlive(sq.Leader) && AiCore.IsUnityAlive(sq.Leader.transform) ? -sq.Leader.transform.forward : Vector3.back);
                        float stageDist = Mathf.Clamp(distToObj, 76.0f, 102.0f);
                        Vector3 rawStage = objPos + awayDir * stageDist;
                        Vector3 stageSpot = AiCore.TrySnapWalkableGroundProbe(leaderPos, rawStage, 12.0f, 22.0f, 0.55f, 3.0f, hasWater, waterY, out Vector3 snapped)
                            ? snapped
                            : leaderPos;

                        _lastMacroImmediateOrderFrame = Time.frameCount;
                        b.IsStagingCounterattack = true;
                        b.CounterattackTargetTaskPtr = curTaskPtr;
                        b.CounterattackStageAnchor = stageSpot;
                        b.CounterattackStageUntil = now + CommandAndHqPolicy.ComputeCounterattackStageDurationSeconds(freshlyLost);
                        b.CounterattackSupportSquadPtr = bestSupportSqPtr;
                        b.CounterattackSupportInitialAlive = bestSupportAlive;
                        _squadBlackboards[sq.Pointer] = b;

                        try
                        {
                            sq.formationDirection = -awayDir;
                            sq.HoldArea(stageSpot, 14.0f, false);
                            sq.timed_order_end = Mathf.Max(sq.timed_order_end, b.CounterattackStageUntil);
                            if (VisionConfig.DebugLogging.Value)
                                AiCore.LogDebug("CoordinatedCounterattack", $"{faction} squad '{sq.squadName}' staging {stageDist:F0}m outside defended '{GetObjectiveDebugLabel(targetObj)}' (inbound gap:{minReinforcementGap:F0}m).", 4.0f);
                        }
                        catch { }
                        return;
                    }
                    else if ((sq.moveOrderPosition - b.CounterattackStageAnchor).sqrMagnitude > 8.0f * 8.0f &&
                             Time.frameCount != _lastMacroImmediateOrderFrame &&
                             (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                    {
                        _lastMacroImmediateOrderFrame = Time.frameCount;
                        try
                        {
                            Vector3 faceObj = objPos - b.CounterattackStageAnchor;
                            faceObj.y = 0f;
                            if (faceObj.sqrMagnitude > 1f)
                                sq.formationDirection = faceObj.normalized;
                            sq.HoldArea(b.CounterattackStageAnchor, 14.0f, false);
                            sq.timed_order_end = Mathf.Max(sq.timed_order_end, b.CounterattackStageUntil);
                        }
                        catch { }
                        return;
                    }
                }
                else if (action == CoordinatedCounterattackAction.ReleaseLaunch && wasStaging)
                {
                    b.IsStagingCounterattack = false;
                    b.CounterattackStageUntil = 0f;
                    b.CounterattackTargetTaskPtr = IntPtr.Zero;
                    b.CounterattackSupportSquadPtr = IntPtr.Zero;
                    b.CounterattackSupportInitialAlive = 0;
                    _squadBlackboards[sq.Pointer] = b;
                    AssignAiSquadMacroTask(sq, targetObj, now, 45.0f, releaseStaleCovers: true);
                    if (VisionConfig.DebugLogging.Value)
                        AiCore.LogDebug("CoordinatedCounterattack", $"{faction} squad '{sq.squadName}' launching synchronized counterattack on '{GetObjectiveDebugLabel(targetObj)}'.", 4.0f);
                }
            }
        }

        private static bool TryGetAliveSquadLeaderPos(Squad sq, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;
            Soldier leader = sq.Leader;
            if (!AiCore.IsUnityAlive(leader) || !leader.IsAlive || !AiCore.IsUnityAlive(leader.transform))
                return false;
            pos = leader.transform.position;
            return true;
        }

        private static void RunMacroObjectiveDirector(BattlePhase phase)
        {
            var activeObjectives = _reusableActiveObjectives;
            CollectActiveMacroObjectives(phase, activeObjectives);

            if (activeObjectives.Count == 0)
            {
                _garrisonAssignedObjectiveBySquad.Clear();
                _squadTaskCommittedUntil.Clear();
                _objectiveLostToInvaderAt.Clear();
                return;
            }

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount == 0)
                return;

            float now = AiCore.FastTime;
            UpdateObjectiveAttritionTelemetry(activeObjectives, now);

            // Workstream D (#34): Detect BattlePhase transitions & retired objectives and sweep stale phase state cleanly.
            IntPtr phasePtr = (phase != null && phase.Pointer != IntPtr.Zero) ? phase.Pointer : IntPtr.Zero;
            int objHash = activeObjectives.Count;
            _reusableActiveTaskCount = 0;
            for (int i = 0; i < activeObjectives.Count; i++)
            {
                MissionObjective ao = activeObjectives[i];
                if (ao != null && ao.missionTask != null && ao.missionTask.Pointer != IntPtr.Zero)
                {
                    IntPtr tp = ao.missionTask.Pointer;
                    objHash = (objHash * 397) ^ tp.GetHashCode();
                    if (_reusableActiveTaskCount < _reusableActiveTaskArray.Length)
                        _reusableActiveTaskArray[_reusableActiveTaskCount++] = tp;
                }
            }
            if (phasePtr != _lastObservedBattlePhasePtr || objHash != _lastObservedObjectiveSetHash)
            {
                _lastObservedBattlePhasePtr = phasePtr;
                _lastObservedObjectiveSetHash = objHash;

                if (_garrisonAssignedObjectiveBySquad.Count > 0)
                {
                    _reusableRetiredGarrisonKeys.Clear();
                    foreach (var kv in _garrisonAssignedObjectiveBySquad)
                    {
                        if (CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(kv.Value, _reusableActiveTaskArray, _reusableActiveTaskCount))
                            _reusableRetiredGarrisonKeys.Add(kv.Key);
                    }
                    for (int k = 0; k < _reusableRetiredGarrisonKeys.Count; k++)
                        _garrisonAssignedObjectiveBySquad.Remove(_reusableRetiredGarrisonKeys[k]);
                    _reusableRetiredGarrisonKeys.Clear();
                }

                if (_objectiveLostToInvaderAt.Count > 0)
                {
                    _reusableRetiredGarrisonKeys.Clear();
                    foreach (var kv in _objectiveLostToInvaderAt)
                    {
                        if (CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(kv.Key, _reusableActiveTaskArray, _reusableActiveTaskCount))
                            _reusableRetiredGarrisonKeys.Add(kv.Key);
                    }
                    for (int k = 0; k < _reusableRetiredGarrisonKeys.Count; k++)
                        _objectiveLostToInvaderAt.Remove(_reusableRetiredGarrisonKeys[k]);
                    _reusableRetiredGarrisonKeys.Clear();
                }

                for (int pIdx = _pendingMacroSquadOrders.Count - 1; pIdx >= 0; pIdx--)
                {
                    if (CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(_pendingMacroSquadOrders[pIdx].ExpectedTaskPtr, _reusableActiveTaskArray, _reusableActiveTaskCount))
                        _pendingMacroSquadOrders.RemoveAt(pIdx);
                }

                var wSquadsPhase = AiCore.WorldSquads;
                for (int sIdx = 0; sIdx < sqCount; sIdx++)
                {
                    ref AiCore.SquadSnapshot ss = ref wSquadsPhase[sIdx];
                    if (ss.Ptr == IntPtr.Zero || ss.IsPlayerInSquad || ss.Ref == null)
                        continue;

                    if (_squadBlackboards.TryGetValue(ss.Ptr, out SquadBlackboard sbPhase))
                    {
                        bool modSb = false;
                        if (sbPhase.IsStagingCounterattack &&
                            CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(sbPhase.CounterattackTargetTaskPtr, _reusableActiveTaskArray, _reusableActiveTaskCount))
                        {
                            sbPhase.IsStagingCounterattack = false;
                            sbPhase.CounterattackStageUntil = 0f;
                            sbPhase.CounterattackTargetTaskPtr = IntPtr.Zero;
                            sbPhase.CounterattackSupportSquadPtr = IntPtr.Zero;
                            sbPhase.CounterattackSupportInitialAlive = 0;
                            modSb = true;
                        }
                        if (sbPhase.HasPersistentFlankCorridor &&
                            CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(sbPhase.FlankCorridorTaskPtr, _reusableActiveTaskArray, _reusableActiveTaskCount))
                        {
                            sbPhase.HasPersistentFlankCorridor = false;
                            sbPhase.FlankCorridorInterruptedByContact = false;
                            sbPhase.FlankCorridorTaskPtr = IntPtr.Zero;
                            modSb = true;
                        }
                        if (modSb)
                            _squadBlackboards[ss.Ptr] = sbPhase;
                    }

                    if (ss.Ref.currentTask != null &&
                        ss.Ref.currentTask.Pointer != IntPtr.Zero &&
                        CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(ss.Ref.currentTask.Pointer, _reusableActiveTaskArray, _reusableActiveTaskCount))
                    {
                        _squadTaskCommittedUntil.Remove(ss.Ptr);
                        ReleaseStaleSectorCoverLocksForSquad(ss.Ref, ss.RefPos, 0f);
                    }
                }

                if (VisionConfig.DebugLogging.Value)
                    AiCore.LogDebug("HqPhaseClean", $"Phase transition swept stale HQ orders/locks (activeObjs:{_reusableActiveTaskCount}).", 3.0f);
            }

            var squadsByFaction = _reusableSquadsByFaction;
            var playerSquadsByFaction = _reusablePlayerSquadsByFaction;
            var activeFactions = _reusableActiveFactions;
            var allEnemyLeaderPositions = _reusableAllEnemyLeaderPositions;

            foreach (var kv in squadsByFaction) kv.Value.Clear();
            foreach (var kv in playerSquadsByFaction) kv.Value.Clear();
            activeFactions.Clear();
            allEnemyLeaderPositions.Clear();

            _reusableCutoffGarrisonEntries.Clear();
            _reusableOnFlagNoRadioSquads.Clear();
            var worldSquads = AiCore.WorldSquads;
            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref worldSquads[s];
                if (!sqSnap.LeaderIsAlive || sqSnap.UnitCount == 0 || string.IsNullOrEmpty(sqSnap.Faction))
                    continue;

                Squad sq = sqSnap.Ref;
                bool sqAlive = sq != null && sq.Pointer != IntPtr.Zero;
                Soldier leader = sqAlive ? sq.Leader : null;
                bool leaderAlive = AiCore.IsUnityAlive(leader) && leader.IsAlive;
                bool leaderHasTr = leaderAlive && AiCore.IsUnityAlive(leader.transform);
                if (!CommandAndHqPolicy.CanIncludeSquadInMacroDirector(sqAlive, leaderAlive, leaderHasTr))
                    continue;

                allEnemyLeaderPositions.Add(new KeyValuePair<string, Vector3>(sqSnap.Faction, sqSnap.RefPos));

                // When the Human Player is the Squad Leader, vanilla SoldierAI.SquadOrdersRoutine does not run,
                // so if the player's squad has no active objective (or their previous objective was captured/lost)
                // and is connected to the Team Radio Net, let the Team Net suggest the next priority objective
                // (strictly on the local player's machine so Host never overwrites remote clients)!
                if (AiCore.IsAnyHumanPlayerSoldier(leader))
                {
                    _garrisonAssignedObjectiveBySquad.Remove(sqSnap.Ptr);
                    bool isLocalSl = AiCore.IsLocalPlayerInSquad(sq, out bool isLocalLeader) && isLocalLeader;
                    bool isRemoteCoopSl = !isLocalSl &&
                                          AiCore.IsInMultiplayerRoom() &&
                                          AiCore.IsMasterClient();
                    if ((isLocalSl || isRemoteCoopSl) &&
                        !sqSnap.IsVehicleCrew &&
                        IsSquadConnectedToRadioNet(sq))
                    {
                        if (!playerSquadsByFaction.TryGetValue(sqSnap.Faction, out List<Squad> pList))
                        {
                            pList = new List<Squad>(4);
                            playerSquadsByFaction[sqSnap.Faction] = pList;
                        }
                        pList.Add(sq);
                        activeFactions.Add(sqSnap.Faction);
                    }
                    continue;
                }

                if (sqSnap.IsVehicleCrew || sqSnap.LeaderOnVehicle || !AiCore.IsLocallyOwnedBot(leader))
                {
                    _garrisonAssignedObjectiveBySquad.Remove(sqSnap.Ptr);
                    continue;
                }

                if (IsSquadUnloadingOrScripted(sq, ref sqSnap))
                {
                    _garrisonAssignedObjectiveBySquad.Remove(sqSnap.Ptr);
                    continue;
                }

                // Tier 3 Team Net Gate: Only squads that can hear the Team Radio Net can be dynamically
                // re-tasked across objectives by the Macro Director. Disconnected squads stay on their last known task,
                // EXCEPT on-flag NCO garrison retention when standing directly on a newly captured/held objective!
                if (!IsSquadConnectedToRadioNet(sq))
                {
                    if (_garrisonAssignedObjectiveBySquad.TryGetValue(sqSnap.Ptr, out IntPtr cutGarPtr))
                    {
                        if (!CommandAndHqPolicy.IsTaskPtrRetiredFromPhase(cutGarPtr, _reusableActiveTaskArray, _reusableActiveTaskCount) &&
                            sq.currentTask != null &&
                            sq.currentTask.Pointer == cutGarPtr)
                        {
                            BattleData bdCut = BattleManager.GetCurrentBattleData();
                            bool isDefCut = bdCut != null && bdCut.IsDefenderFaction(sqSnap.Faction);
                            bool releaseQuietInvaderGarrison = false;
                            if (!isDefCut)
                            {
                                MissionObjective garObj = null;
                                bool hasOtherUnheld = false;
                                for (int oIdx = 0; oIdx < activeObjectives.Count; oIdx++)
                                {
                                    MissionObjective ao = activeObjectives[oIdx];
                                    if (ao == null || ao.missionTask == null || ao.missionTask.Pointer == IntPtr.Zero)
                                        continue;
                                    if (ao.missionTask.Pointer == cutGarPtr)
                                        garObj = ao;
                                    else if (AiCore.ClassifyMissionObjectiveForFaction(ao, sqSnap.Faction, bdCut, out bool aoHeld, out bool aoAttract, out _) && !aoHeld && aoAttract)
                                        hasOtherUnheld = true;
                                }
                                if (garObj != null && hasOtherUnheld)
                                {
                                    Vector3 garPos = garObj.GetTaskPosition();
                                    bool enemyNear = false;
                                    for (int eIdx = 0; eIdx < sqCount; eIdx++)
                                    {
                                        ref AiCore.SquadSnapshot es = ref worldSquads[eIdx];
                                        if (!es.LeaderIsAlive || es.UnitCount <= 0 || string.IsNullOrEmpty(es.Faction))
                                            continue;
                                        if (!AiCore.AreEnemyFactions(sqSnap.Faction, es.Faction))
                                            continue;
                                        if ((es.RefPos - garPos).sqrMagnitude <= 140f * 140f)
                                        {
                                            enemyNear = true;
                                            break;
                                        }
                                    }
                                    if (!enemyNear)
                                        releaseQuietInvaderGarrison = true;
                                }
                            }
                            if (!releaseQuietInvaderGarrison)
                            {
                                _reusableCutoffGarrisonEntries.Add(new KeyValuePair<string, IntPtr>(sqSnap.Faction, cutGarPtr));
                                continue;
                            }
                            _garrisonAssignedObjectiveBySquad.Remove(sqSnap.Ptr);
                            continue;
                        }
                        _garrisonAssignedObjectiveBySquad.Remove(sqSnap.Ptr);
                    }

                    if (!sq.InChargeTime() &&
                        !IsSquadActivelyRetreating(sqSnap.Ptr, now) &&
                        !_squadOrderedToVehicle.ContainsKey(sqSnap.Ptr))
                    {
                        _reusableOnFlagNoRadioSquads.Add(sq);
                        activeFactions.Add(sqSnap.Faction);
                    }
                    continue;
                }

                if (!squadsByFaction.TryGetValue(sqSnap.Faction, out List<Squad> fList))
                {
                    fList = new List<Squad>(16);
                    squadsByFaction[sqSnap.Faction] = fList;
                }
                fList.Add(sq);
                activeFactions.Add(sqSnap.Faction);
            }

            BattleData bd = null;
            try { bd = BattleManager.GetCurrentBattleData(); } catch { }
            _currentDirectorBattleData = bd;

            foreach (string faction in activeFactions)
            {
                var heldObjectives = _reusableHeldObjectives;
                var unheldObjectives = _reusableUnheldObjectives;
                heldObjectives.Clear();
                unheldObjectives.Clear();

                for (int i = 0; i < activeObjectives.Count; i++)
                {
                    MissionObjective obj = activeObjectives[i];
                    if (AiCore.ClassifyMissionObjectiveForFaction(obj, faction, bd, out bool isHeld, out bool canAttract, out _))
                    {
                        if (isHeld)
                            heldObjectives.Add(obj);
                        else if (canAttract)
                            unheldObjectives.Add(obj);
                    }
                }

                // Suggest an objective over the Team Radio Net for any Player Squad Leader who has no active objective
                if (playerSquadsByFaction.TryGetValue(faction, out List<Squad> playerSquads))
                {
                    squadsByFaction.TryGetValue(faction, out List<Squad> facAiSquads);
                    for (int pIdx = 0; pIdx < playerSquads.Count; pIdx++)
                    {
                        TrySuggestObjectiveForPlayerSquadLeader(
                            playerSquads[pIdx],
                            faction,
                            heldObjectives,
                            unheldObjectives,
                            facAiSquads,
                            allEnemyLeaderPositions);
                    }
                }

                if (!squadsByFaction.TryGetValue(faction, out List<Squad> eligibleSquads) || eligibleSquads == null)
                    eligibleSquads = _reusableEmptySquadList;

                int onFlagNoRadioCount = 0;
                if (heldObjectives.Count > 0 && _reusableOnFlagNoRadioSquads.Count > 0)
                {
                    for (int nIdx = 0; nIdx < _reusableOnFlagNoRadioSquads.Count; nIdx++)
                    {
                        Squad nrSq = _reusableOnFlagNoRadioSquads[nIdx];
                        if (nrSq == null || nrSq.Leader == null || nrSq.Leader.transform == null) continue;
                        if (!AiCore.AreSameSideFactions(faction, nrSq.Leader.faction)) continue;
                        Vector3 nrPos = nrSq.Leader.transform.position;
                        for (int h = 0; h < heldObjectives.Count; h++)
                        {
                            MissionObjective hObj = heldObjectives[h];
                            if (hObj == null || hObj.missionTask == null) continue;
                            float hz = Mathf.Max(30.0f, hObj.objectiveRadius + 12.0f);
                            if ((nrPos - hObj.GetTaskPosition()).sqrMagnitude <= hz * hz || hObj.IsInsideObjectiveArea(nrPos, 1.25f))
                            {
                                onFlagNoRadioCount++;
                                break;
                            }
                        }
                    }
                }

                if (eligibleSquads.Count == 0 && onFlagNoRadioCount == 0)
                    continue;

                bool isDefenderFaction = bd != null && bd.IsDefenderFaction(faction);
                bool hasEnemyFrontRef = TryComputeEnemyFrontReferencePoint(
                    faction, heldObjectives, unheldObjectives, allEnemyLeaderPositions, out Vector3 enemyFrontRef);
                SortHeldObjectivesForFaction(faction, isDefenderFaction, heldObjectives, allEnemyLeaderPositions, hasEnemyFrontRef, enemyFrontRef);
                if (eligibleSquads.Count > 0)
                    UpdateHqBattlePlanForFaction(faction, bd, heldObjectives, unheldObjectives, eligibleSquads, allEnemyLeaderPositions, hasEnemyFrontRef, enemyFrontRef, now);

                // If this faction holds 1+ objectives while also having 1+ uncaptured/contested objectives to attack:
                // Allocate balanced Defender anchor vs retake split OR Invader doctrine/F6 garrison share,
                // prioritizing held objectives closest to the front or threatened by enemies.
                FactionForceSnapshot force = GetFactionForceSnapshot(faction);
                bool coordEnabled = ModCompat.IsEnabled(VisionConfig.EnableCoordinatedCounterattacks, CompatYieldFlags.MacroObjectiveDirector);
                int totalGroundForGarrison = eligibleSquads.Count + onFlagNoRadioCount;
                if (heldObjectives.Count > 0 && unheldObjectives.Count > 0 && totalGroundForGarrison >= 2)
                {
                    int contestedHeldCount = 0;
                    for (int h = 0; h < heldObjectives.Count; h++)
                    {
                        if (isDefenderFaction)
                        {
                            float closestEnemySq = GetClosestEnemyDistanceSqToPoint(heldObjectives[h].GetTaskPosition(), faction, allEnemyLeaderPositions);
                            float heldUrg = 0f;
                            AiCore.ClassifyMissionObjectiveForFaction(heldObjectives[h], faction, bd, out _, out _, out heldUrg);
                            if (CommandAndHqPolicy.IsHeldObjectiveActivelyPressedForGarrison(closestEnemySq, heldUrg))
                                contestedHeldCount++;
                        }
                        else if (GetObjectiveThreatPriorityScore(heldObjectives[h], faction, allEnemyLeaderPositions) <= 135f * 135f)
                        {
                            contestedHeldCount++;
                        }
                    }

                    int enRouteUnheldCount = 0;
                    if (coordEnabled && contestedHeldCount > 0 && eligibleSquads.Count >= 4)
                    {
                        for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                        {
                            if (IsSquadTaskInObjectiveList(eligibleSquads[sIdx], unheldObjectives))
                                enRouteUnheldCount++;
                        }
                    }

                    float garrisonRatio = GetFactionCommandProfile(faction).GarrisonSquadRatio;
                    int invF6Mode = VisionConfig.InvaderFlagGarrisonMode != null ? VisionConfig.InvaderFlagGarrisonMode.Value : -1;
                    int targetGarrisonCount = CommandAndHqPolicy.ComputeTargetGarrisonCount(
                        isDefenderFaction,
                        totalGroundForGarrison,
                        heldObjectives.Count,
                        contestedHeldCount,
                        enRouteUnheldCount,
                        coordEnabled,
                        garrisonRatio,
                        AiCore.ActiveMissionOverrides.InvaderObjectiveGuardRatio,
                        invF6Mode);

                    var assignedGarrisonSquads = _reusableAssignedGarrisonSquads;
                    assignedGarrisonSquads.Clear();
                    for (int g = 0; g < targetGarrisonCount; g++)
                    {
                        MissionObjective heldObj = heldObjectives[g % heldObjectives.Count];
                        if (heldObj == null || heldObj.missionTask == null || heldObj.missionTask.Pointer == IntPtr.Zero)
                            continue;
                        IntPtr heldTaskPtr = heldObj.missionTask.Pointer;
                        int cutoffCountOnObj = 0;
                        for (int c = 0; c < _reusableCutoffGarrisonEntries.Count; c++)
                        {
                            var ce = _reusableCutoffGarrisonEntries[c];
                            if (ce.Value == heldTaskPtr && AiCore.AreSameSideFactions(faction, ce.Key))
                                cutoffCountOnObj++;
                        }
                        if (g >= heldObjectives.Count && (g / heldObjectives.Count) < cutoffCountOnObj)
                            continue;

                        Vector3 objPos = heldObj.GetTaskPosition();
                        float holdZoneDist = Mathf.Max(30.0f, heldObj.objectiveRadius + 12.0f);
                        float holdZoneDistSq = holdZoneDist * holdZoneDist;
                        Squad bestSquad = null;
                        float bestScore = float.MaxValue;
                        float minChallengerDistSq = float.MaxValue;
                        Squad incumbentGarrisonSq = null;
                        float incumbentDistSq = float.MaxValue;
                        if (eligibleSquads.Count == 2)
                        {
                            for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                            {
                                Squad cand2 = eligibleSquads[sIdx];
                                if (assignedGarrisonSquads.Contains(cand2.Pointer))
                                    continue;
                                bool alrGar = (_garrisonAssignedObjectiveBySquad.TryGetValue(cand2.Pointer, out IntPtr curT2) && curT2 == heldTaskPtr) ||
                                              (cand2.currentTask != null && cand2.currentTask.Pointer == heldTaskPtr);
                                if (!TryGetAliveSquadLeaderPos(cand2, out Vector3 cand2Pos))
                                    continue;
                                float cdSq = (cand2Pos - objPos).sqrMagnitude;
                                if (alrGar)
                                {
                                    incumbentGarrisonSq = cand2;
                                    incumbentDistSq = cdSq;
                                }
                                else if (cdSq < minChallengerDistSq)
                                {
                                    minChallengerDistSq = cdSq;
                                }
                            }
                        }

                        for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                        {
                            Squad cand = eligibleSquads[sIdx];
                            if (assignedGarrisonSquads.Contains(cand.Pointer))
                                continue;

                            bool alreadyOnThisGarrison =
                                (_garrisonAssignedObjectiveBySquad.TryGetValue(cand.Pointer, out IntPtr curTaskPtr) && curTaskPtr == heldTaskPtr) ||
                                (cand.currentTask != null && cand.currentTask.Pointer == heldTaskPtr);

                            if (!alreadyOnThisGarrison && AiCore.HasAnyHumanPlayerInSquad(cand))
                                continue;

                            if (eligibleSquads.Count == 2 &&
                                incumbentGarrisonSq != null &&
                                cand.Pointer != incumbentGarrisonSq.Pointer &&
                                CommandAndHqPolicy.ShouldKeepLastTwoSquadsRoleSticky(eligibleSquads.Count, true, incumbentDistSq, minChallengerDistSq))
                            {
                                continue;
                            }

                            if (!TryGetAliveSquadLeaderPos(cand, out Vector3 candPos))
                                continue;
                            float dSq = (candPos - objPos).sqrMagnitude;
                            bool isPhysicallyAtHeld = dSq <= holdZoneDistSq || heldObj.IsInsideObjectiveArea(candPos, 1.25f);

                            // Never yank a squad that is already committed to attacking an active unheld objective,
                            // locked in an active close firefight, or contains the human player back to rear garrison duty
                            // unless that squad is already on or physically holding this objective!
                            if (!CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(
                                    alreadyOnThisGarrison,
                                    isPhysicallyAtHeld,
                                    IsSquadCommittedToActiveObjective(cand, unheldObjectives, now),
                                    IsSquadLockedInCloseFirefight(cand),
                                    allowFallbackPass: false,
                                    isCloseToUnheldObjective: false))
                            {
                                continue;
                            }

                            // Strong continuity bonus if this squad is already garrisoning or physically holding this objective
                            if (alreadyOnThisGarrison)
                            {
                                dSq *= (eligibleSquads.Count <= 2 ? 0.04f : 0.25f);
                            }
                            else if (isPhysicallyAtHeld)
                            {
                                dSq *= 0.35f;
                            }

                            if (dSq < bestScore)
                            {
                                bestScore = dSq;
                                bestSquad = cand;
                            }
                        }

                        // Allow no-radio squads standing physically on the held objective to stay as NCO garrison
                        // rather than letting them wander off while pulling a distant radio squad back!
                        for (int nIdx = 0; nIdx < _reusableOnFlagNoRadioSquads.Count; nIdx++)
                        {
                            Squad nrCand = _reusableOnFlagNoRadioSquads[nIdx];
                            if (nrCand == null || nrCand.Pointer == IntPtr.Zero || assignedGarrisonSquads.Contains(nrCand.Pointer))
                                continue;
                            if (nrCand.Leader == null || nrCand.Leader.transform == null || AiCore.HasAnyHumanPlayerInSquad(nrCand))
                                continue;
                            if (!AiCore.AreSameSideFactions(faction, nrCand.Leader.faction))
                                continue;

                            Vector3 nrPos = nrCand.Leader.transform.position;
                            float nrDistSq = (nrPos - objPos).sqrMagnitude;
                            bool nrAtHeld = nrDistSq <= holdZoneDistSq || heldObj.IsInsideObjectiveArea(nrPos, 1.25f);
                            if (!nrAtHeld)
                                continue;

                            float weightedScore = nrDistSq * 0.30f;
                            if (weightedScore < bestScore)
                            {
                                bestScore = weightedScore;
                                bestSquad = nrCand;
                            }
                        }

                        if (bestSquad == null)
                        {
                            for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                            {
                                Squad cand = eligibleSquads[sIdx];
                                if (assignedGarrisonSquads.Contains(cand.Pointer) || AiCore.HasAnyHumanPlayerInSquad(cand))
                                    continue;

                                if (!TryGetAliveSquadLeaderPos(cand, out Vector3 candPos))
                                    continue;
                                float dSq = (candPos - objPos).sqrMagnitude;
                                bool isPhysicallyAtHeld = dSq <= holdZoneDistSq || heldObj.IsInsideObjectiveArea(candPos, 1.25f);
                                bool isCloseToUnheld = cand.currentTask != null &&
                                                       IsSquadTaskInObjectiveList(cand, unheldObjectives) &&
                                                       (candPos - cand.currentTask.GetTaskDestination()).sqrMagnitude <= 50.0f * 50.0f;
                                if (!CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(
                                        false,
                                        isPhysicallyAtHeld,
                                        false,
                                        IsSquadLockedInCloseFirefight(cand),
                                        allowFallbackPass: true,
                                        isCloseToUnheldObjective: isCloseToUnheld))
                                {
                                    continue;
                                }

                                if (isPhysicallyAtHeld)
                                    dSq *= 0.35f;

                                if (dSq < bestScore)
                                {
                                    bestScore = dSq;
                                    bestSquad = cand;
                                }
                            }
                        }

                        if (bestSquad != null)
                        {
                            assignedGarrisonSquads.Add(bestSquad.Pointer);
                            bool isNewGarrison = !_garrisonAssignedObjectiveBySquad.TryGetValue(bestSquad.Pointer, out IntPtr prevTaskPtr) ||
                                                 prevTaskPtr != heldTaskPtr;
                            _garrisonAssignedObjectiveBySquad[bestSquad.Pointer] = heldTaskPtr;

                            if (isNewGarrison || !IsSquadProperlyHoldingGarrison(bestSquad, heldObj, heldTaskPtr))
                            {
                                AssignAiSquadMacroTask(bestSquad, heldObj, now, 50.0f, isGarrisonHold: true);
                                ConsumeInitialHqSpawnBriefingIfNoRadio(bestSquad);
                                if (isNewGarrison)
                                {
                                    MacroGarrisonsAssignedCount++;
                                    if (VisionConfig.DebugLogging.Value)
                                    {
                                        AiCore.LogDebug("MacroDirector", $"{faction} squad '{bestSquad.squadName}' assigned to garrison held objective '{GetObjectiveDebugLabel(heldObj)}'.");
                                    }
                                }
                            }
                        }
                    }

                    // Ensure all non-garrison squads push/counterattack the uncaptured objectives instead of lingering on a captured point
                    for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                    {
                        Squad sq = eligibleSquads[sIdx];
                        if (assignedGarrisonSquads.Contains(sq.Pointer))
                            continue;

                        if (isDefenderFaction && !AiCore.HasAnyHumanPlayerInSquad(sq))
                        {
                            int aliveMembers = AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot sqSnap)
                                ? sqSnap.UnitCount
                                : (sq.units != null ? sq.units.Count : 0);
                            bool isAlreadyInsideUnheld = false;
                            bool hasLeaderPos = false;
                            Vector3 leaderPos = Vector3.zero;
                            if (AiCore.IsUnityAlive(sq.Leader) && AiCore.IsUnityAlive(sq.Leader.transform))
                            {
                                hasLeaderPos = true;
                                leaderPos = sq.Leader.transform.position;
                                for (int uIdx = 0; uIdx < unheldObjectives.Count; uIdx++)
                                {
                                    MissionObjective uObj = unheldObjectives[uIdx];
                                    if (!AiCore.IsUnityAlive(uObj) || ReferenceEquals(uObj.missionTask, null) || uObj.missionTask.Pointer == IntPtr.Zero)
                                        continue;
                                    float inRad = Mathf.Max(28.0f, uObj.objectiveRadius + 6.0f);
                                    if ((leaderPos - uObj.GetTaskPosition()).sqrMagnitude <= inRad * inRad ||
                                        uObj.IsInsideObjectiveArea(leaderPos, 1.05f))
                                    {
                                        isAlreadyInsideUnheld = true;
                                        break;
                                    }
                                }
                            }

                            if (!CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(aliveMembers, isAlreadyInsideUnheld))
                            {
                                MissionObjective bestHeld = hasLeaderPos
                                    ? PickBestDefenseObjectiveForSquad(leaderPos, faction, heldObjectives, eligibleSquads)
                                    : (heldObjectives.Count > 0 ? heldObjectives[0] : null);
                                if (AiCore.IsUnityAlive(bestHeld) && !ReferenceEquals(bestHeld.missionTask, null) && bestHeld.missionTask.Pointer != IntPtr.Zero)
                                {
                                    assignedGarrisonSquads.Add(sq.Pointer);
                                    IntPtr bestHeldPtr = bestHeld.missionTask.Pointer;
                                    _garrisonAssignedObjectiveBySquad[sq.Pointer] = bestHeldPtr;
                                    if (!IsSquadProperlyHoldingGarrison(sq, bestHeld, bestHeldPtr))
                                    {
                                        AssignAiSquadMacroTask(sq, bestHeld, now, 45.0f, isGarrisonHold: true);
                                    }
                                    ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                                    continue;
                                }
                            }
                        }

                        _garrisonAssignedObjectiveBySquad.Remove(sq.Pointer);

                        // Only reassign if sq.currentTask is null or no longer in unheldObjectives (e.g., objective was just captured!)
                        bool onActiveUnheld = IsSquadTaskInObjectiveList(sq, unheldObjectives);
                        if (!onActiveUnheld && TryGetAliveSquadLeaderPos(sq, out Vector3 atkLeaderPos))
                        {
                            MissionObjective bestUnheld = PickBestAttackObjectiveForSquad(atkLeaderPos, faction, unheldObjectives, eligibleSquads);
                            if (bestUnheld != null && bestUnheld.missionTask != null)
                            {
                                AssignAiSquadMacroTask(sq, bestUnheld, now, 45.0f);
                                ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                                if (VisionConfig.DebugLogging.Value)
                                {
                                    AiCore.LogDebug("MacroDirector", $"{faction} squad '{sq.squadName}' directed to attack/counterattack '{GetObjectiveDebugLabel(bestUnheld)}'.");
                                }
                            }
                        }
                        else
                        {
                            ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                        }
                    }

                    if (force.SprawlFactor01 >= 0.25f)
                    {
                        TryDeploySurplusDefenseScreen(faction, heldObjectives, eligibleSquads, force, allEnemyLeaderPositions, now);
                    }
                    if (unheldObjectives.Count >= 2 && eligibleSquads.Count >= 3)
                    {
                        TrySpreadOversaturatedAttackers(faction, unheldObjectives, eligibleSquads, assignedGarrisonSquads, force, now);
                    }

                    if (unheldObjectives.Count >= 2 && eligibleSquads.Count >= 2)
                    {
                        TryExecuteTeamNetAttritionPivot(faction, bd, unheldObjectives, eligibleSquads, assignedGarrisonSquads, now);
                    }

                    if (isDefenderFaction && AiCore.ActiveMissionOverrides.DefenderCounterPush)
                    {
                        TryDispatchDefenderRetakeFlank(faction, unheldObjectives, eligibleSquads, assignedGarrisonSquads, now);
                    }
                    else if (!isDefenderFaction && AiCore.ActiveMissionOverrides.InvaderCounterFlank)
                    {
                        TryDispatchInvaderCounterFlankInterceptor(faction, heldObjectives, unheldObjectives, eligibleSquads, assignedGarrisonSquads, allEnemyLeaderPositions, now);
                    }

                    if (coordEnabled)
                    {
                        TryCoordinateCounterattackStagingForFaction(faction, bd, unheldObjectives, eligibleSquads, assignedGarrisonSquads, now);
                    }
                }
                else if (heldObjectives.Count > 1 && unheldObjectives.Count == 0 && eligibleSquads.Count >= 2)
                {
                    // Pure defense across multiple held objectives (e.g., Invasion Defenders):
                    // Clear any stale garrison overrides so captured objectives never remain pinned in TaskCanStillAttract,
                    // and distribute unassigned/excess squads to front-most exposed objectives first!
                    for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                    {
                        Squad sq = eligibleSquads[sIdx];
                        MissionObjective activeHeld = null;
                        if (sq.currentTask != null && sq.currentTask.Pointer != IntPtr.Zero)
                        {
                            IntPtr curPtr = sq.currentTask.Pointer;
                            for (int h = 0; h < heldObjectives.Count; h++)
                            {
                                if (heldObjectives[h].missionTask != null && heldObjectives[h].missionTask.Pointer == curPtr)
                                {
                                    activeHeld = heldObjectives[h];
                                    break;
                                }
                            }
                        }

                        if (activeHeld == null && TryGetAliveSquadLeaderPos(sq, out Vector3 defLeaderPos))
                        {
                            activeHeld = PickBestDefenseObjectiveForSquad(defLeaderPos, faction, heldObjectives, eligibleSquads);
                            if (activeHeld != null && activeHeld.missionTask != null)
                            {
                                AssignAiSquadMacroTask(sq, activeHeld, now, 45.0f, isGarrisonHold: true);
                            }
                        }
                        else if (activeHeld.missionTask != null &&
                                 !IsSquadProperlyHoldingGarrison(sq, activeHeld, activeHeld.missionTask.Pointer))
                        {
                            AssignAiSquadMacroTask(sq, activeHeld, now, 45.0f, isGarrisonHold: true);
                        }

                        // On Conquest / PushTheFrontline total-out (when holding all flags and CanAttractFaction == false),
                        // maintain _garrisonAssignedObjectiveBySquad so TaskCanStillAttract keeps defenders on the flags!
                        if (activeHeld != null && activeHeld.missionTask != null && !activeHeld.CanAttractFaction(faction))
                            _garrisonAssignedObjectiveBySquad[sq.Pointer] = activeHeld.missionTask.Pointer;
                        else
                            _garrisonAssignedObjectiveBySquad.Remove(sq.Pointer);

                        ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                    }

                    // 1) Ensure all frontline/threatened held objectives (front tier OR enemy within 240m or capture bar ticking)
                    //    have at least 1 defending squad instead of bunching everyone on the safe rear flag!
                    int frontTierCount = Mathf.Min(heldObjectives.Count, Mathf.Max(1, (heldObjectives.Count + 1) / 2));
                    for (int h = 0; h < heldObjectives.Count; h++)
                    {
                        MissionObjective heldObj = heldObjectives[h];
                        if (heldObj == null || heldObj.missionTask == null || heldObj.missionTask.Pointer == IntPtr.Zero)
                            continue;
                        IntPtr heldTaskPtr = heldObj.missionTask.Pointer;
                        Vector3 objPos = heldObj.GetTaskPosition();
                        float exposureScore = GetObjectiveThreatPriorityScore(heldObj, faction, allEnemyLeaderPositions);
                        if (h >= frontTierCount && exposureScore > 240f * 240f)
                            continue;

                        bool hasDefenderAssigned = CountAlliedGroundSquadsOnObjective(faction, heldTaskPtr, objPos, true) > 0;
                        if (!hasDefenderAssigned)
                        {
                            bool isUrgentRescue = exposureScore <= 110f * 110f || h < frontTierCount;
                            Squad bestReserve = PickBestReserveDefenderSquad(
                                eligibleSquads,
                                heldObjectives,
                                heldTaskPtr,
                                objPos,
                                now,
                                isUrgentRescue,
                                faction,
                                allEnemyLeaderPositions);
                            if (bestReserve != null)
                            {
                                if (!heldObj.CanAttractFaction(faction))
                                    _garrisonAssignedObjectiveBySquad[bestReserve.Pointer] = heldTaskPtr;
                                AssignAiSquadMacroTask(bestReserve, heldObj, now, 50.0f, releaseStaleCovers: true, isGarrisonHold: true);
                                MacroGarrisonsAssignedCount++;
                                if (VisionConfig.DebugLogging.Value)
                                {
                                    AiCore.LogDebug("MacroDirector", $"{faction} reserve squad '{bestReserve.squadName}' shifted to defend frontline objective '{GetObjectiveDebugLabel(heldObj)}'.");
                                }
                            }
                        }
                    }

                    // 2) If a frontline objective (index 0) is under attack or closer to enemy front while a safe rear secondary
                    //    objective (closestEnemySq > 175m) has 2+ squads sitting idle (or 1+ while total < heldCount), shift excess forward.
                    MissionObjective primaryThreatObj = heldObjectives[0];
                    if (primaryThreatObj != null && primaryThreatObj.missionTask != null && primaryThreatObj.missionTask.Pointer != IntPtr.Zero)
                    {
                        float primaryThreatSq = GetObjectiveThreatPriorityScore(primaryThreatObj, faction, allEnemyLeaderPositions);
                        if (primaryThreatSq <= 240f * 240f)
                        {
                            bool primaryUrgentContest = primaryThreatSq <= 55f * 55f ||
                                (AiCore.ClassifyMissionObjectiveForFaction(primaryThreatObj, faction, bd, out bool pHeld, out _, out float pUrg) &&
                                 pHeld && pUrg >= 0.15f);
                            float quietEnemyThresholdSq = primaryUrgentContest ? (95f * 95f) : (175f * 175f);
                            IntPtr primaryTaskPtr = primaryThreatObj.missionTask.Pointer;
                            Vector3 primaryPos = primaryThreatObj.GetTaskPosition();

                            for (int h = heldObjectives.Count - 1; h >= 1; h--)
                            {
                                MissionObjective quietObj = heldObjectives[h];
                                if (quietObj == null || quietObj.missionTask == null || quietObj.missionTask.Pointer == IntPtr.Zero)
                                    continue;
                                float quietEnemySq = GetObjectiveThreatPriorityScore(quietObj, faction, allEnemyLeaderPositions);
                                if (quietEnemySq <= quietEnemyThresholdSq)
                                    continue;
                                if (primaryUrgentContest &&
                                    AiCore.ClassifyMissionObjectiveForFaction(quietObj, faction, bd, out bool qHeld, out _, out float qUrg) &&
                                    qHeld && qUrg >= 0.10f)
                                {
                                    continue;
                                }

                                IntPtr quietTaskPtr = quietObj.missionTask.Pointer;
                                int quietSquadCount = 0;
                                Squad closestExcessSquad = null;
                                float closestExcessDistSq = float.MaxValue;

                                for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                                {
                                    Squad sq = eligibleSquads[sIdx];
                                    if (sq.currentTask != null && sq.currentTask.Pointer == quietTaskPtr)
                                    {
                                        quietSquadCount++;
                                        // Never strip player squads, recently reassigned squads, active local firefights, or dug-in fortified squads (unless urgent frontline emergency)
                                        if (AiCore.HasAnyHumanPlayerInSquad(sq) ||
                                            (_squadTaskCommittedUntil.TryGetValue(sq.Pointer, out float qCommit) && now < qCommit && primaryThreatSq > 55f * 55f) ||
                                            (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard qBoard) && qBoard.HasActiveThreat) ||
                                            (primaryThreatSq > 55f * 55f && IsSquadDugInFortifiedCover(sq)))
                                        {
                                            continue;
                                        }

                                        if (!TryGetAliveSquadLeaderPos(sq, out Vector3 sqPos))
                                            continue;
                                        float dSq = (sqPos - primaryPos).sqrMagnitude;
                                        if (dSq > 65f * 65f && !IsSquadConnectedToRadioNet(sq))
                                            continue;

                                        if (dSq < closestExcessDistSq)
                                        {
                                            closestExcessDistSq = dSq;
                                            closestExcessSquad = sq;
                                        }
                                    }
                                }

                                int totalQuietDefenders = Mathf.Max(
                                    quietSquadCount,
                                    CountAlliedGroundSquadsOnObjective(faction, quietTaskPtr, quietObj.GetTaskPosition(), false));
                                if (totalQuietDefenders >= 2 && closestExcessSquad != null)
                                {
                                    if (!primaryThreatObj.CanAttractFaction(faction))
                                        _garrisonAssignedObjectiveBySquad[closestExcessSquad.Pointer] = primaryTaskPtr;
                                    AssignAiSquadMacroTask(closestExcessSquad, primaryThreatObj, now, 50.0f, releaseStaleCovers: true, isGarrisonHold: true);
                                    MacroGarrisonsAssignedCount++;
                                    if (VisionConfig.DebugLogging.Value)
                                    {
                                        AiCore.LogDebug("MacroDirector", $"{faction} excess defender squad '{closestExcessSquad.squadName}' shifted from rear '{GetObjectiveDebugLabel(quietObj)}' to reinforce '{GetObjectiveDebugLabel(primaryThreatObj)}'.");
                                    }
                                    break;
                                }
                            }
                        }
                    }

                    if (force.SprawlFactor01 >= 0.25f)
                    {
                        TryDeploySurplusDefenseScreen(faction, heldObjectives, eligibleSquads, force, allEnemyLeaderPositions, now);
                    }
                }
                else
                {
                    MissionObjective singleNonAttractHeld =
                        (heldObjectives.Count == 1 && unheldObjectives.Count == 0 && !heldObjectives[0].CanAttractFaction(faction))
                            ? heldObjectives[0]
                            : null;

                    bool hasAnyScriptedUnheld = false;
                    bool allUnheldScriptedNeutral = true;
                    for (int i = 0; i < unheldObjectives.Count; i++)
                    {
                        MissionObjective uo = unheldObjectives[i];
                        MissionObjectiveScripted sObj = uo != null ? uo.TryCast<MissionObjectiveScripted>() : null;
                        if (sObj != null)
                        {
                            hasAnyScriptedUnheld = true;
                            if (!string.IsNullOrEmpty(sObj.securedFaction) ||
                                (uo.missionTask != null && uo.missionTask.GetTaskCompletationPercentage() >= 0.05f))
                            {
                                allUnheldScriptedNeutral = false;
                            }
                        }
                    }

                    bool allLostRally = singleNonAttractHeld == null &&
                                        CommandAndHqPolicy.ShouldUseAllLostRallyFocus(
                                            heldObjectives.Count,
                                            unheldObjectives.Count,
                                            eligibleSquads.Count,
                                            coordEnabled,
                                            isDefenderFaction,
                                            hasAnyScriptedUnheld,
                                            allUnheldScriptedNeutral);
                    MissionObjective rallyObj = allLostRally
                        ? PickReachableRallyObjectiveForFaction(faction, bd, unheldObjectives, eligibleSquads, now)
                        : null;

                    for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
                    {
                        Squad sq = eligibleSquads[sIdx];
                        if (singleNonAttractHeld != null && singleNonAttractHeld.missionTask != null)
                        {
                            IntPtr heldPtr = singleNonAttractHeld.missionTask.Pointer;
                            _garrisonAssignedObjectiveBySquad[sq.Pointer] = heldPtr;
                            if (!IsSquadProperlyHoldingGarrison(sq, singleNonAttractHeld, heldPtr))
                                AssignAiSquadMacroTask(sq, singleNonAttractHeld, now, 45.0f, isGarrisonHold: true);
                            continue;
                        }

                        _garrisonAssignedObjectiveBySquad.Remove(sq.Pointer);

                        // In pure attack (heldObjectives.Count == 0 && unheldObjectives.Count > 0):
                        // if all lost (non-opening), rally eligible unengaged squads onto ONE reachable objective;
                        // otherwise distribute across unheld objectives when previous objectives are captured.
                        if (rallyObj != null && rallyObj.missionTask != null && IsSquadEligibleForCoordinatedCounterattack(sq, now))
                        {
                            bool onRally = sq.currentTask != null && sq.currentTask.Pointer == rallyObj.missionTask.Pointer;
                            if (!onRally && !IsSquadCommittedToActiveObjective(sq, unheldObjectives, now))
                            {
                                AssignAiSquadMacroTask(sq, rallyObj, now, 45.0f);
                            }
                        }
                        else if (unheldObjectives.Count > 0 &&
                                 !IsSquadTaskInObjectiveList(sq, unheldObjectives) &&
                                 TryGetAliveSquadLeaderPos(sq, out Vector3 nextAtkPos))
                        {
                            MissionObjective nextAttack = PickBestAttackObjectiveForSquad(nextAtkPos, faction, unheldObjectives, eligibleSquads);
                            if (nextAttack != null && nextAttack.missionTask != null)
                            {
                                AssignAiSquadMacroTask(sq, nextAttack, now, 45.0f);
                            }
                        }
                        ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                    }

                    if (!(allLostRally && eligibleSquads.Count <= 4) &&
                        unheldObjectives.Count >= 2 &&
                        eligibleSquads.Count >= 3)
                    {
                        TrySpreadOversaturatedAttackers(faction, unheldObjectives, eligibleSquads, null, force, now);
                    }

                    if (unheldObjectives.Count >= 2 && eligibleSquads.Count >= 2)
                    {
                        TryExecuteTeamNetAttritionPivot(faction, bd, unheldObjectives, eligibleSquads, null, now);
                    }
                }
            }

            // Expire local counterattack staging timers cleanly for CUT OFF squads without peeking at remote support losses
            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref worldSquads[s];
                if (sqSnap.Ptr == IntPtr.Zero || sqSnap.IsPlayerInSquad || sqSnap.Ref == null || !sqSnap.LeaderIsAlive)
                    continue;
                if (_squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard cb) &&
                    cb.IsStagingCounterattack &&
                    now >= cb.CounterattackStageUntil &&
                    !IsSquadConnectedToRadioNet(sqSnap.Ref))
                {
                    cb.IsStagingCounterattack = false;
                    cb.CounterattackStageUntil = 0f;
                    IntPtr relPtr = cb.CounterattackTargetTaskPtr;
                    cb.CounterattackTargetTaskPtr = IntPtr.Zero;
                    cb.CounterattackSupportSquadPtr = IntPtr.Zero;
                    cb.CounterattackSupportInitialAlive = 0;
                    _squadBlackboards[sqSnap.Ptr] = cb;

                    if (relPtr != IntPtr.Zero && !AiCore.IsAnyHumanPlayerSoldier(sqSnap.Leader) && AiCore.IsLocallyOwnedBot(sqSnap.Leader))
                    {
                        for (int o = 0; o < activeObjectives.Count; o++)
                        {
                            MissionObjective mObj = activeObjectives[o];
                            if (mObj != null && mObj.missionTask != null && mObj.missionTask.Pointer == relPtr)
                            {
                                AssignAiSquadMacroTask(sqSnap.Ref, mObj, now, 45.0f, releaseStaleCovers: true);
                                break;
                            }
                        }
                    }
                }
            }
        }

        private static void TryExecuteTeamNetAttritionPivot(
            string faction,
            BattleData bd,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            HashSet<IntPtr> garrisonSquads,
            float now)
        {
            if (unheldObjectives == null || unheldObjectives.Count < 2 || eligibleSquads == null || eligibleSquads.Count < 2)
                return;

            float threshold = GetFactionCommandProfile(faction).AttritionPivotThreshold;
            MissionObjective worstStalledObj = null;
            ObjectiveAttritionKey worstKey = default;
            ObjectiveAttritionState worstState = default;
            float worstLosses = threshold;

            for (int i = 0; i < unheldObjectives.Count; i++)
            {
                MissionObjective cand = unheldObjectives[i];
                if (cand == null || cand.missionTask == null || cand.missionTask.Pointer == IntPtr.Zero)
                    continue;

                var key = new ObjectiveAttritionKey { Faction = faction, TaskPtr = cand.missionTask.Pointer };
                if (!_objectiveAttrition.TryGetValue(key, out ObjectiveAttritionState st))
                    continue;

                if (!AiCore.ClassifyMissionObjectiveForFaction(cand, faction, bd, out bool isHeld, out _, out float urgency) || isHeld)
                    continue;

                // Breakthrough underway: friendly troops are actively capturing the zone (>= 30% progress), so push through!
                if (urgency >= 0.30f)
                {
                    st.DecayedLosses *= 0.65f;
                    _objectiveAttrition[key] = st;
                    continue;
                }

                if (now < st.PivotCooldownUntil || urgency >= 0.20f || st.DecayedLosses < worstLosses)
                    continue;

                worstLosses = st.DecayedLosses;
                worstStalledObj = cand;
                worstKey = key;
                worstState = st;
            }

            if (worstStalledObj == null)
                return;

            IntPtr stalledTaskPtr = worstKey.TaskPtr;
            Vector3 stalledPos = worstStalledObj.GetTaskPosition();

            // Anti-ping-pong comparative gate: only pivot off the meatgrinder if at least one OTHER active unheld
            // objective either has a genuine active breakthrough (>= 40% cap) OR is clearly less bloody with AvoidUntil expired!
            bool hasViableAlternative = false;
            for (int i = 0; i < unheldObjectives.Count; i++)
            {
                MissionObjective alt = unheldObjectives[i];
                if (alt == null || alt.missionTask == null || alt.missionTask.Pointer == IntPtr.Zero || alt.missionTask.Pointer == stalledTaskPtr)
                    continue;

                var altKey = new ObjectiveAttritionKey { Faction = faction, TaskPtr = alt.missionTask.Pointer };
                _objectiveAttrition.TryGetValue(altKey, out ObjectiveAttritionState altState);

                float altUrgency = 0f;
                AiCore.ClassifyMissionObjectiveForFaction(alt, faction, bd, out _, out _, out altUrgency);

                bool isGenuineBreakthrough = altUrgency >= 0.40f;
                bool isClearlySofter = now >= altState.AvoidUntil &&
                                       altState.DecayedLosses < worstState.DecayedLosses * 0.55f &&
                                       (worstState.DecayedLosses - altState.DecayedLosses) >= 3.0f &&
                                       (altUrgency >= 0.20f || altState.DecayedLosses < threshold * 0.85f);
                if (isGenuineBreakthrough || isClearlySofter)
                {
                    hasViableAlternative = true;
                    break;
                }
            }

            if (!hasViableAlternative)
                return;

            // Count attacking squads currently on stalledObj and check whether non-eligible friendly forces
            // (players, disconnected AI squads, tanks) are already fixing the point before holding back an extra squad!
            int squadsOnStalled = 0;
            IntPtr pinningSquadPtr = IntPtr.Zero;
            float closestDistSq = float.MaxValue;

            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad sq = eligibleSquads[s];
                if (sq == null || sq.Leader == null || sq.Leader.transform == null)
                    continue;
                if (garrisonSquads != null && garrisonSquads.Contains(sq.Pointer))
                    continue;
                if (sq.currentTask == null || sq.currentTask.Pointer != stalledTaskPtr)
                    continue;

                squadsOnStalled++;
                float dSq = (sq.Leader.transform.position - stalledPos).sqrMagnitude;
                if (dSq < closestDistSq)
                {
                    closestDistSq = dSq;
                    pinningSquadPtr = sq.Pointer;
                }
            }

            if (squadsOnStalled == 0)
                return;

            int totalAlliedOnStalled = CountAlliedGroundSquadsOnObjective(faction, stalledTaskPtr, stalledPos, true);
            int nonEligibleFixingUnits = Mathf.Max(0, totalAlliedOnStalled - squadsOnStalled);
            bool keepFixingSquad = nonEligibleFixingUnits == 0 && eligibleSquads.Count >= 3 && squadsOnStalled >= 2;

            // Stamp AvoidUntil BEFORE PickBestAttackObjectiveForSquad runs so pivoting squads naturally avoid stalledObj
            worstState.PivotCooldownUntil = now + 90.0f;
            worstState.AvoidUntil = now + 105.0f;
            _objectiveAttrition[worstKey] = worstState;

            int pivotedNow = 0;
            string stalledName = null;

            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad sq = eligibleSquads[s];
                if (sq == null || sq.Leader == null || sq.Leader.transform == null)
                    continue;
                if (garrisonSquads != null && garrisonSquads.Contains(sq.Pointer))
                    continue;
                if (sq.currentTask == null || sq.currentTask.Pointer != stalledTaskPtr)
                    continue;
                if (keepFixingSquad && sq.Pointer == pinningSquadPtr)
                    continue;
                if (_nextSquadAttritionPivotTime.TryGetValue(sq.Pointer, out float nextPivot) && now < nextPivot)
                    continue;

                if (!CanSquadDisengageForAttritionPivot(sq, stalledPos, out bool shouldPopDisengageSmoke))
                    continue;

                MissionObjective pivotObj = PickBestAttackObjectiveForSquad(
                    sq.Leader.transform.position,
                    faction,
                    unheldObjectives,
                    eligibleSquads);

                if (pivotObj == null || pivotObj.missionTask == null || pivotObj.missionTask.Pointer == stalledTaskPtr)
                    continue;

                if (shouldPopDisengageSmoke && _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard pivBoard))
                {
                    TryPopSquadRetreatSmoke(sq, sq.Leader, ref pivBoard, now);
                    _squadBlackboards[sq.Pointer] = pivBoard;
                }

                _nextSquadAttritionPivotTime[sq.Pointer] = now + 135.0f;
                AssignAiSquadMacroTask(sq, pivotObj, now, 80.0f, releaseStaleCovers: true);
                TrySayTacticalVoice(sq.Leader, sq, VoiceManager.VoiceClip.attackThere, 0.20f);
                MacroObjectivePivotsCount++;
                pivotedNow++;

                if (VisionConfig.DebugLogging.Value)
                {
                    if (stalledName == null)
                        stalledName = GetObjectiveDebugLabel(worstStalledObj);
                    AiCore.LogDebug(
                        "AttritionPivot",
                        $"{faction} Command Net pivoted squad '{sq.squadName}' off high-loss '{stalledName}' (losses:{worstState.DecayedLosses:F1} >= {threshold:F1}) -> '{GetObjectiveDebugLabel(pivotObj)}'.",
                        3.0f);
                }
            }

            // If no eligible squad could break contact (or only 1 of 3+ squads broke away), shorten re-check cooldown
            // so newly respawned or disentangling squads can join the pivot instead of trickling 1 per 90s.
            if (pivotedNow == 0)
            {
                worstState.PivotCooldownUntil = now + 18.0f;
                _objectiveAttrition[worstKey] = worstState;
            }
            else if (pivotedNow == 1 && squadsOnStalled >= 3)
            {
                worstState.PivotCooldownUntil = now + 32.0f;
                _objectiveAttrition[worstKey] = worstState;
            }
        }

        private static bool CanSquadDisengageForAttritionPivot(
            Squad sq,
            Vector3 stalledPos,
            out bool shouldPopDisengageSmoke)
        {
            shouldPopDisengageSmoke = false;
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.Leader == null || sq.Leader.transform == null)
                return false;
            if (sq.InChargeTime() || _squadOrderedToVehicle.ContainsKey(sq.Pointer))
                return false;

            float minSafePivotDist = AiCore.HasAnyHumanPlayerInSquad(sq) ? 42.0f : 30.0f;
            if ((sq.Leader.transform.position - stalledPos).sqrMagnitude <= minSafePivotDist * minSafePivotDist)
                return false;

            float leaderSupp = sq.Leader.GetSuppressionValue();
            if (leaderSupp >= 48.0f)
                return false;

            bool closeThreat = false;
            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) && b.HasActiveThreat)
            {
                float dSq = (b.ThreatPosition - b.SquadCenter).sqrMagnitude;
                if (dSq <= 28.0f * 28.0f)
                    return false;
                closeThreat = dSq <= 65.0f * 65.0f;
            }

            shouldPopDisengageSmoke = leaderSupp >= 14.0f || closeThreat;
            return true;
        }

        private static bool IsSquadTaskInObjectiveList(Squad sq, List<MissionObjective> objectives)
        {
            if (sq == null || sq.currentTask == null || sq.currentTask.Pointer == IntPtr.Zero || objectives == null)
                return false;

            IntPtr curPtr = sq.currentTask.Pointer;
            for (int i = 0; i < objectives.Count; i++)
            {
                MissionObjective obj = objectives[i];
                if (obj != null && obj.missionTask != null && obj.missionTask.Pointer == curPtr)
                    return true;
            }
            return false;
        }

        private static bool IsSquadCommittedToActiveObjective(Squad sq, List<MissionObjective> validObjectives, float now)
        {
            if (!IsSquadTaskInObjectiveList(sq, validObjectives))
                return false;

            // When a Human Player is a subordinate member of an AI-led squad, keep the AI Squad Leader
            // committed to the current active objective until it is actually captured or lost!
            if (AiCore.HasAnyHumanPlayerInSquad(sq))
                return true;

            if (_squadTaskCommittedUntil.TryGetValue(sq.Pointer, out float commitUntil) && now < commitUntil)
                return true;

            if (sq.Leader != null && sq.Leader.transform != null)
            {
                float distToTaskSq = (sq.Leader.transform.position - sq.currentTask.GetTaskDestination()).sqrMagnitude;
                if (distToTaskSq <= 85.0f * 85.0f)
                    return true;
            }

            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard board) && board.HasActiveThreat)
                return true;

            return false;
        }

        private static bool IsSquadLockedInCloseFirefight(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            Soldier leader = sq.Leader;
            if (leader != null && leader.IsAlive && leader.GetSuppressionValue() >= 18)
                return true;

            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard board) && board.HasActiveThreat)
            {
                if ((board.ThreatPosition - board.SquadCenter).sqrMagnitude <= 55.0f * 55.0f)
                    return true;
            }

            return false;
        }

        private struct PendingMacroSquadOrder
        {
            public Squad SquadRef;
            public IntPtr SquadPtr;
            public IntPtr ExpectedTaskPtr;
            public float ExpireTime;
            public bool ReleaseStaleCovers;
            public bool IsGarrisonHold;
        }

        private static readonly List<PendingMacroSquadOrder> _pendingMacroSquadOrders = new List<PendingMacroSquadOrder>(16);
        private static int _lastMacroImmediateOrderFrame = -1;

        private static bool IsSquadProperlyHoldingGarrison(Squad sq, MissionObjective heldObj, IntPtr heldTaskPtr)
        {
            if (sq == null || heldObj == null || heldObj.missionTask == null)
                return true;

            if (sq.currentTask == null || sq.currentTask.Pointer != heldTaskPtr)
                return false;

            if (sq.HoldFire || sq.order != Order.defend)
                return false;

            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) &&
                b.IsOuterScreenSquad &&
                Time.time < b.OuterScreenUntil)
            {
                BattleData bd = _currentDirectorBattleData ?? BattleManager.GetCurrentBattleData();
                string fac = sq.Leader != null ? sq.Leader.faction : null;
                if (!string.IsNullOrEmpty(fac) &&
                    AiCore.ClassifyMissionObjectiveForFaction(heldObj, fac, bd, out bool isHeld, out _, out float capProg) &&
                    isHeld &&
                    capProg >= 0.35f &&
                    b.CloserFriendlyUnitsToObjective < 5)
                {
                    b.IsOuterScreenSquad = false;
                    b.OuterScreenUntil = 0f;
                    _squadBlackboards[sq.Pointer] = b;
                    return false;
                }

                return (sq.moveOrderPosition - b.OuterScreenAnchor).sqrMagnitude <= 14.0f * 14.0f;
            }

            return (sq.moveOrderPosition - heldObj.missionTask.GetTaskDestination()).sqrMagnitude <= 4.0f ||
                   heldObj.missionTask.IsInsideTaskArea(sq.moveOrderPosition, 0.95f);
        }

        private static Vector3 ComputeSquadOrderFacingDirection(
            Squad sq,
            Soldier leader,
            Vector3 orderPos,
            bool isAttackObjective)
        {
            if (isAttackObjective && leader != null && leader.transform != null)
            {
                Vector3 approach = orderPos - leader.transform.position;
                approach.y = 0f;
                if (approach.sqrMagnitude >= 12.0f * 12.0f)
                    return approach.normalized;
            }

            IntPtr sqPtr = sq != null ? sq.Pointer : IntPtr.Zero;
            string fac = leader != null ? AiCore.GetCachedFaction(leader) : null;
            Vector3 facingDir = Vector3.zero;
            if (sqPtr != IntPtr.Zero && _squadBlackboards.TryGetValue(sqPtr, out SquadBlackboard gb))
            {
                if (gb.HasActiveThreat)
                    facingDir = gb.ThreatDirection;
                else if (gb.LastKnownThreatTime > 0f && (Time.time - gb.LastKnownThreatTime) <= 20.0f)
                    facingDir = gb.LastKnownThreatPos - orderPos;
            }
            facingDir.y = 0f;
            if (facingDir.sqrMagnitude < 0.01f && !string.IsNullOrEmpty(fac))
            {
                if (VisionPatches.TryGetDominantEnemyGunfireDirection(orderPos, fac, 185.0f, 7.0f, out Vector3 gfDir, out _))
                    facingDir = gfDir;
                else if (AiCore.TryGetNearestEnemyOrContestedObjectiveDirection(fac, orderPos, out Vector3 objDir))
                    facingDir = objDir;
                else if (AiCore.TryGetEnemySpawnDirection(fac, orderPos, out Vector3 spDir))
                    facingDir = spDir;
            }
            facingDir.y = 0f;
            return facingDir.sqrMagnitude > 0.01f ? facingDir.normalized : Vector3.zero;
        }

        private static void ExecuteMacroSquadTaskOrder(
            Squad sq,
            Soldier leader,
            SquadTask task,
            bool releaseStaleCovers,
            bool isGarrisonHold)
        {
            if (releaseStaleCovers)
            {
                AllowExplicitSquadUnstallRelease = true;
                try { sq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                catch { }
                finally { AllowExplicitSquadUnstallRelease = false; }
            }

            if (isGarrisonHold && task != null && task.Pointer != IntPtr.Zero)
            {
                // Native Squad.Leader_OrderAttackCurrentTask (0x180806F70) checks BattleData.IsDefenderFaction, which
                // returns FALSE for the invader-slot team on Dynamic Conquest even on their own held flags—rolling
                // 68% AttackFromSide wide arcs and 20-40% SetHoldFireOrder(true)! Issue explicit HoldArea + fire-at-will.
                if (sq.HoldFire)
                {
                    try { sq.SetHoldFireOrder(false, false, false, Photon.Pun.PhotonNetwork.InRoom); } catch { }
                }

                Vector3 holdPos = task.GetTaskDestination();
                float holdRadius = Mathf.Max(10.0f, task.GetTaskAreaRadius());

                // Native Squad.HoldArea (0x180805E60) calls SendUnitsToCovers WITHOUT updating sq.formationDirection (+0x44)!
                // Orient formationDirection toward the active threat / enemy objective / enemy spawn BEFORE HoldArea runs.
                Vector3 garrisonDir = ComputeSquadOrderFacingDirection(sq, leader, holdPos, isAttackObjective: false);
                if (garrisonDir.sqrMagnitude > 0.01f)
                {
                    sq.formationDirection = garrisonDir;
                }

                sq.HoldArea(holdPos, holdRadius, false);
            }
            else if (!IsSquadOnRetreatTask(sq) &&
                     task != null &&
                     task.Pointer != IntPtr.Zero &&
                     leader != null &&
                     leader.transform != null &&
                     !sq.InChargeTime())
            {
                BattleData curBd = _currentDirectorBattleData ?? BattleManager.GetCurrentBattleData();
                string ldrFac = AiCore.GetCachedFaction(leader);
                bool isDefCounter = !string.IsNullOrEmpty(ldrFac) && curBd != null && curBd.IsDefenderFaction(ldrFac);
                if (isDefCounter)
                {
                    bool covertHold = _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard bHf) && bHf.IsAiCovertHoldFireActive;
                    if (sq.HoldFire && !covertHold)
                    {
                        try { sq.SetHoldFireOrder(false, false, false, Photon.Pun.PhotonNetwork.InRoom); } catch { }
                    }

                    Vector3 dest = task.GetTaskDestination();
                    Vector3 ldrPos = leader.transform.position;
                    Vector3 toDest = dest - ldrPos;
                    toDest.y = 0f;
                    float flatDist = toDest.magnitude;
                    if (flatDist >= 42.0f)
                    {
                        Vector3 fwd = toDest / flatDist;
                        Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
                        int hash = AiCore.GetDeterministicHash(sq.Pointer, 733);
                        float sign = (hash & 1) == 0 ? 1.0f : -1.0f;
                        float angleDeg = 18.0f + ((hash >> 2) & 3) * 6.0f;
                        float rad = angleDeg * Mathf.Deg2Rad;
                        Vector3 attackDir = (fwd * Mathf.Cos(rad) + right * (sign * Mathf.Sin(rad))).normalized;
                        if (DoesStraightLineCrossDeepWater(ldrPos, ldrPos + attackDir * (flatDist * 0.70f)))
                            attackDir = fwd;

                        float ordRad = Mathf.Clamp(Mathf.Max(10.0f, task.GetTaskAreaRadius()), 14.0f, 24.0f);
                        sq.formationDirection = attackDir;
                        sq.AttackFromSide(attackDir, dest, ordRad);
                        sq.timed_order_end = AiCore.FastTime + 14.0f;
                        return;
                    }

                    Vector3 atkDir = ComputeSquadOrderFacingDirection(sq, leader, dest, isAttackObjective: true);
                    if (atkDir.sqrMagnitude > 0.01f)
                        sq.formationDirection = atkDir;
                }
                sq.Leader_OrderAttackCurrentTask(leader);
            }
            else
            {
                sq.Leader_OrderAttackCurrentTask(leader);
            }
        }

        private static void RemovePendingMacroSquadOrder(IntPtr sqPtr)
        {
            for (int i = _pendingMacroSquadOrders.Count - 1; i >= 0; i--)
            {
                if (_pendingMacroSquadOrders[i].SquadPtr == sqPtr)
                    _pendingMacroSquadOrders.RemoveAt(i);
            }
        }

        private static void EnqueuePendingMacroSquadOrder(
            Squad sq,
            IntPtr expectedTaskPtr,
            float now,
            bool releaseStaleCovers,
            bool isGarrisonHold)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || expectedTaskPtr == IntPtr.Zero)
                return;

            IntPtr sqPtr = sq.Pointer;
            PendingMacroSquadOrder entry = new PendingMacroSquadOrder
            {
                SquadRef = sq,
                SquadPtr = sqPtr,
                ExpectedTaskPtr = expectedTaskPtr,
                ExpireTime = now + 12.0f,
                ReleaseStaleCovers = releaseStaleCovers,
                IsGarrisonHold = isGarrisonHold
            };

            for (int i = 0; i < _pendingMacroSquadOrders.Count; i++)
            {
                if (_pendingMacroSquadOrders[i].SquadPtr == sqPtr)
                {
                    _pendingMacroSquadOrders[i] = entry;
                    return;
                }
            }

            if (_pendingMacroSquadOrders.Count < 24)
            {
                _pendingMacroSquadOrders.Add(entry);
            }
        }

        private static void DrainOnePendingMacroSquadOrderIfReady(float now)
        {
            if (_pendingMacroSquadOrders.Count == 0 ||
                Time.frameCount == _lastMacroImmediateOrderFrame ||
                AiCore.IsHeavyWorkFrame() ||
                AiCore.IsFrameSpike(0.026f) ||
                !AiCore.IsMasterClient())
            {
                return;
            }

            BattleManager bm = BattleManager.instance;
            if (bm == null || bm.Pointer == IntPtr.Zero || BattleManager.isBattleEnded || bm.isPreview)
            {
                _pendingMacroSquadOrders.Clear();
                return;
            }

            for (int i = 0; i < _pendingMacroSquadOrders.Count; )
            {
                PendingMacroSquadOrder p = _pendingMacroSquadOrders[i];
                Squad sq = p.SquadRef;
                if (sq == null ||
                    p.SquadPtr == IntPtr.Zero ||
                    sq.Pointer != p.SquadPtr ||
                    now >= p.ExpireTime)
                {
                    _pendingMacroSquadOrders.RemoveAt(i);
                    continue;
                }

                Soldier leader = sq.Leader;
                if (leader == null ||
                    leader.Pointer == IntPtr.Zero ||
                    !leader.IsAlive ||
                    AiCore.IsAnyHumanPlayerSoldier(leader) ||
                    !AiCore.IsLocallyOwnedBot(leader) ||
                    sq.currentTask == null ||
                    sq.currentTask.Pointer != p.ExpectedTaskPtr ||
                    IsSquadActivelyRetreating(p.SquadPtr, now) ||
                    IsSquadVehicleSeekingRepairStation(sq) ||
                    IsSquadVehicleAnsweringTankSupport(sq) ||
                    IsSquadVehicleHoldingObjectiveStandoff(sq) ||
                    sq.InChargeTime() ||
                    _squadOrderedToVehicle.ContainsKey(p.SquadPtr))
                {
                    _pendingMacroSquadOrders.RemoveAt(i);
                    continue;
                }

                if (Photon.Pun.PhotonNetwork.InRoom && !AiCore.TryConsumeBotRpcBudget(0.45f))
                    return;

                _lastMacroImmediateOrderFrame = Time.frameCount;
                _pendingMacroSquadOrders.RemoveAt(i);
                try
                {
                    ExecuteMacroSquadTaskOrder(sq, leader, sq.currentTask, p.ReleaseStaleCovers, p.IsGarrisonHold);
                }
                catch { }
                return;
            }
        }

        private static void AssignAiSquadMacroTask(
            Squad sq,
            MissionObjective obj,
            float now,
            float commitDuration,
            bool releaseStaleCovers = false,
            bool isGarrisonHold = false)
        {
            if (sq == null || obj == null || obj.missionTask == null)
                return;

            if (!CommandAndHqPolicy.ShouldAllowMacroTaskAssignment(IsSquadOnRetreatTask(sq) || IsSquadActivelyRetreating(sq.Pointer, now)))
                return;

            IntPtr newTaskPtr = obj.missionTask.Pointer;
            bool changed = sq.currentTask == null || sq.currentTask.Pointer != newTaskPtr;
            bool shouldReleaseCovers = CommandAndHqPolicy.ShouldReleaseStaleSectorCoverLocks(
                changed,
                AiCore.HasAnyHumanPlayerInSquad(sq),
                releaseStaleCovers);
            bool needsGarrisonHold = isGarrisonHold && !IsSquadProperlyHoldingGarrison(sq, obj, newTaskPtr);
            SquadTask squadTask = obj.missionTask.Cast<SquadTask>();
            sq.currentTask = squadTask;
            _squadTaskCommittedUntil[sq.Pointer] = now + (AiCore.HasAnyHumanPlayerInSquad(sq) ? Mathf.Max(commitDuration, 65.0f) : commitDuration);

            if (shouldReleaseCovers)
            {
                float keepRad = Mathf.Max(22.0f, squadTask.GetTaskAreaRadius() + 6.0f);
                ReleaseStaleSectorCoverLocksForSquad(sq, squadTask.GetTaskDestination(), keepRad);
            }

            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard clrBoard))
            {
                bool touchedBoard = false;
                if (changed)
                {
                    clrBoard.HasActiveObjectiveTask = true;
                    clrBoard.IsDefendingObjective = isGarrisonHold;
                    clrBoard.PrevObjectiveTaskPtr = newTaskPtr;
                    clrBoard.ObjectiveTickingAgainstUntil = 0f;
                    touchedBoard = true;
                }
                if (clrBoard.IsOuterScreenSquad || clrBoard.IsStagingCounterattack || (changed && clrBoard.HasPersistentFlankCorridor))
                {
                    clrBoard.IsOuterScreenSquad = false;
                    clrBoard.OuterScreenUntil = 0f;
                    clrBoard.IsStagingCounterattack = false;
                    clrBoard.CounterattackStageUntil = 0f;
                    clrBoard.CounterattackTargetTaskPtr = IntPtr.Zero;
                    if (changed)
                    {
                        clrBoard.HasPersistentFlankCorridor = false;
                        clrBoard.FlankCorridorInterruptedByContact = false;
                    }
                    touchedBoard = true;
                }
                if (touchedBoard)
                    _squadBlackboards[sq.Pointer] = clrBoard;
            }

            bool vehicleMissionBusy = IsSquadVehicleSeekingRepairStation(sq) || IsSquadVehicleAnsweringTankSupport(sq) || IsSquadVehicleHoldingObjectiveStandoff(sq);

            if ((changed || needsGarrisonHold) &&
                !vehicleMissionBusy &&
                AiCore.HasActiveTimedSquadOrderFast(sq, now) &&
                !AiCore.IsSquadActivelyChargingFast(sq, now) &&
                !IsSquadActivelyRetreating(sq.Pointer, now))
            {
                sq.timed_order_end = 0f;
            }

            // Cap immediate task orders (which run CoverManager.GetCovers + reliable PhotonView.RPCs)
            // to at most 1 squad per frame; any additional reassigned squads are queued into _pendingMacroSquadOrders
            // so every pivoted/garrisoned squad executes on the next non-heavy frames!
            int frame = Time.frameCount;
            if ((changed || needsGarrisonHold) &&
                !vehicleMissionBusy &&
                sq.Leader != null &&
                sq.Leader.IsAlive &&
                !AiCore.IsAnyHumanPlayerSoldier(sq.Leader) &&
                AiCore.IsLocallyOwnedBot(sq.Leader) &&
                !IsSquadActivelyRetreating(sq.Pointer, now) &&
                !AiCore.IsSquadActivelyChargingFast(sq, now))
            {
                if (frame != _lastMacroImmediateOrderFrame &&
                    !AiCore.IsHeavyWorkFrame() &&
                    (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
                {
                    _lastMacroImmediateOrderFrame = frame;
                    RemovePendingMacroSquadOrder(sq.Pointer);
                    try
                    {
                        ExecuteMacroSquadTaskOrder(sq, sq.Leader, squadTask, releaseStaleCovers || shouldReleaseCovers, isGarrisonHold);
                    }
                    catch { }
                }
                else
                {
                    EnqueuePendingMacroSquadOrder(sq, newTaskPtr, now, releaseStaleCovers || shouldReleaseCovers, isGarrisonHold);
                }
            }

            if (changed && sq.IsPlayerInSquad())
            {
                RecordNotifiedPlayerSquadTask(squadTask);
                NotifyPlayerSquadTaskUpdated(sq);
                if (IsSquadConnectedToRadioNet(sq))
                {
                    Vector3? listenerPos = sq.Leader != null && sq.Leader.transform != null
                        ? sq.Leader.transform.position
                        : (Vector3?)null;
                    string objName = AiCore.GetVanillaObjectiveDisplayName(obj, listenerPos);
                    string distBearing = listenerPos.HasValue
                        ? $" \u2014 {AiCore.FormatRelativeBearingAndDistance(listenerPos.Value, obj.GetTaskPosition())}"
                        : "";
                    AiCore.TryShowLocalPlayerRadioHint(
                        sq,
                        $"Squad Radio: New squad objective \u2014 {objName}{distBearing}",
                        requireLeader: false,
                        minInterval: 10.0f);
                }
            }
        }

        internal struct PlayerPendingHqOrderState
        {
            public bool IsActive;
            public PendingHqOrderKind Kind;
            public IntPtr SquadPtr;
            public IntPtr TargetTaskPtr;
            public MissionObjective TargetObj;
            public SquadTask TargetTask;
            public Vector3 WorldPos;
            public Vector3 FlankDirection;
            public bool IsAttackObjective;
            public bool IsUrgentDefend;
            public string ShortActionLabel;
            public string MapBadgeText;
            public float CreatedTime;
            public float ExpiresTime;
        }

        private static PlayerPendingHqOrderState _pendingPlayerHqOrder;
        private static float _nextPlayerHqOrderAllowedTime;
        private static float _nextPlayerHqUrgentAllowedTime;
        private static float _lastPlayerHqOrderAcceptedUntil;
        private static readonly Dictionary<IntPtr, float> _playerBalkedTaskUntil = new Dictionary<IntPtr, float>(8);
        private static float _playerBalkedFlankUntil;
        private static Vector3 _playerBalkedFlankPos;

        internal static void RequestImmediateMacroReevaluation(bool preferTeamNet = false)
        {
            _nextMacroDirectorTime = 0f;
            _macroDirectorSubPhase = preferTeamNet ? 2 : 0;
        }

        internal static bool IsTaskBalkedByPlayer(IntPtr taskPtr, float now)
        {
            if (taskPtr == IntPtr.Zero)
                return false;

            if (_playerBalkedTaskUntil.TryGetValue(taskPtr, out float until))
            {
                if (now < until)
                    return true;
                _playerBalkedTaskUntil.Remove(taskPtr);
            }
            return false;
        }

        internal static bool IsFlankBalkedByPlayer(Vector3 threatPos, float now)
        {
            if (now >= _playerBalkedFlankUntil)
                return false;

            Vector3 delta = threatPos - _playerBalkedFlankPos;
            delta.y = 0f;
            return delta.sqrMagnitude <= 45.0f * 45.0f;
        }

        internal static bool TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState state)
        {
            state = default;
            if (!_pendingPlayerHqOrder.IsActive)
                return false;

            float now = AiCore.FastTime;
            if (now >= _pendingPlayerHqOrder.ExpiresTime)
            {
                _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 30.0f);
                _pendingPlayerHqOrder = default;
                return false;
            }

            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (localPlayer == null || !localPlayer.IsAlive || localPlayer.IsInjured || localPlayer.HasSurrended() || !localPlayer.IsSquadLeader())
            {
                _pendingPlayerHqOrder = default;
                return false;
            }

            Squad sq = localPlayer.joinedSquad;
            if (sq == null || sq.Pointer != _pendingPlayerHqOrder.SquadPtr ||
                sq.Leader == null || sq.Leader.Pointer != localPlayer.Pointer)
            {
                _pendingPlayerHqOrder = default;
                return false;
            }

            if (!IsSquadConnectedToRadioNet(sq) ||
                (_pendingPlayerHqOrder.Kind == PendingHqOrderKind.TacticalFlank && !HasLiveRadioOrRelayLink(sq)))
            {
                // Avoid re-toasting immediately if a Radioman link flickers out and reconnects.
                _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 30.0f);
                _pendingPlayerHqOrder = default;
                return false;
            }

            if (_pendingPlayerHqOrder.Kind == PendingHqOrderKind.ObjectiveTask)
            {
                MissionObjective obj = _pendingPlayerHqOrder.TargetObj;
                SquadTask targetTask = _pendingPlayerHqOrder.TargetTask;
                if (obj == null || obj.Pointer == IntPtr.Zero ||
                    targetTask == null || targetTask.Pointer == IntPtr.Zero ||
                    targetTask.Pointer != _pendingPlayerHqOrder.TargetTaskPtr)
                {
                    _pendingPlayerHqOrder = default;
                    return false;
                }

                // Clear automatically if player already switched to this task manually.
                if (sq.currentTask != null && sq.currentTask.Pointer == _pendingPlayerHqOrder.TargetTaskPtr)
                {
                    _pendingPlayerHqOrder = default;
                    return false;
                }

                BattleData bd = BattleManager.instance != null ? BattleManager.instance.battleData : null;
                if (!AiCore.ClassifyMissionObjectiveForFaction(obj, localPlayer.faction, bd, out bool isHeld, out bool canAttract, out _))
                {
                    _pendingPlayerHqOrder = default;
                    return false;
                }

                if (_pendingPlayerHqOrder.IsAttackObjective && (isHeld || !canAttract))
                {
                    _pendingPlayerHqOrder = default;
                    return false;
                }

                if (!_pendingPlayerHqOrder.IsAttackObjective && !isHeld)
                {
                    _pendingPlayerHqOrder = default;
                    return false;
                }
            }

            state = _pendingPlayerHqOrder;
            return true;
        }

        internal static void PostPendingPlayerHqOrder(
            Squad playerSq,
            PendingHqOrderKind kind,
            MissionObjective targetObj,
            SquadTask targetTask,
            Vector3 worldPos,
            Vector3 flankDir,
            bool isAttackObjective,
            string shortActionLabel,
            string toastLabel,
            string mapBadgeText,
            float durationSeconds,
            bool isUrgentDefend = false)
        {
            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (playerSq == null || playerSq.Pointer == IntPtr.Zero ||
                localPlayer == null || !localPlayer.IsAlive || localPlayer.IsInjured || localPlayer.HasSurrended() ||
                !localPlayer.IsSquadLeader() ||
                !AiCore.IsLocalPlayerInSquad(playerSq, out bool isLocalLeader) ||
                !isLocalLeader ||
                !IsSquadConnectedToRadioNet(playerSq) ||
                (kind == PendingHqOrderKind.TacticalFlank && !HasLiveRadioOrRelayLink(playerSq)))
            {
                return;
            }

            float now = AiCore.FastTime;
            IntPtr taskPtr = targetTask != null ? targetTask.Pointer : IntPtr.Zero;

            bool hasActivePending = TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState existing);
            bool sameTarget = false;
            if (hasActivePending &&
                existing.Kind == kind &&
                existing.SquadPtr == playerSq.Pointer)
            {
                sameTarget = kind == PendingHqOrderKind.ObjectiveTask
                    ? (existing.TargetTaskPtr == taskPtr && existing.IsAttackObjective == isAttackObjective)
                    : ((existing.WorldPos - worldPos).sqrMagnitude <= 22.0f * 22.0f);
            }

            float committedUntil = _lastPlayerHqOrderAcceptedUntil;
            if (kind == PendingHqOrderKind.ObjectiveTask &&
                _squadTaskCommittedUntil.TryGetValue(playerSq.Pointer, out float sqCommittedUntil) &&
                sqCommittedUntil > committedUntil)
            {
                committedUntil = sqCommittedUntil;
            }

            PlayerHqOrderPostDecision gate = CommandAndHqPolicy.EvaluatePlayerHqOrderPostGate(
                now,
                hasActivePending,
                existing.Kind,
                existing.IsUrgentDefend,
                sameTarget,
                kind,
                isUrgentDefend,
                _nextPlayerHqOrderAllowedTime,
                _nextPlayerHqUrgentAllowedTime,
                committedUntil);

            if (gate == PlayerHqOrderPostDecision.RefreshSameTarget)
            {
                _pendingPlayerHqOrder.WorldPos = worldPos;
                _pendingPlayerHqOrder.FlankDirection = flankDir;
                _pendingPlayerHqOrder.ShortActionLabel = shortActionLabel;
                _pendingPlayerHqOrder.ExpiresTime = Mathf.Max(_pendingPlayerHqOrder.ExpiresTime, now + durationSeconds);
                return;
            }

            if (gate != PlayerHqOrderPostDecision.AllowNew)
                return;

            _pendingPlayerHqOrder = new PlayerPendingHqOrderState
            {
                IsActive = true,
                Kind = kind,
                SquadPtr = playerSq.Pointer,
                TargetTaskPtr = taskPtr,
                TargetObj = targetObj,
                TargetTask = targetTask,
                WorldPos = worldPos,
                FlankDirection = flankDir,
                IsAttackObjective = isAttackObjective,
                IsUrgentDefend = isUrgentDefend,
                ShortActionLabel = shortActionLabel,
                MapBadgeText = mapBadgeText,
                CreatedTime = now,
                ExpiresTime = now + durationSeconds
            };

            _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 40.0f);
            _nextPlayerHqUrgentAllowedTime = Mathf.Max(_nextPlayerHqUrgentAllowedTime, now + 20.0f);
            _nextPlayerTier3RadioTime = Mathf.Max(_nextPlayerTier3RadioTime, now + 40.0f);

            string hintSubject = string.IsNullOrEmpty(toastLabel) ? shortActionLabel : toastLabel;
            AiCore.TryShowLocalPlayerRadioHint(
                playerSq,
                $"HQ Radio: Order available \u2014 {hintSubject} [Radial]",
                requireLeader: true,
                minInterval: 8.0f,
                notifyRemoteVanillaSquadmates: false,
                bypassCooldown: isUrgentDefend);
            RefreshSquadHeaderLabel();

            // Play Radioman / NCO radio voice cue when available.
            if (playerSq.units != null)
            {
                var units = playerSq.units;
                int count = units.Count;
                for (int i = 0; i < count; i++)
                {
                    Soldier u = units[i];
                    if (u != null && u.IsAlive && !AiCore.IsAnyHumanPlayerSoldier(u) && u.IsRadioman())
                    {
                        TrySayTacticalVoice(u, playerSq, VoiceManager.VoiceClip.attackThere, 0.25f);
                        break;
                    }
                }
            }

            if (VisionConfig.DebugLogging.Value)
            {
                AiCore.LogDebug(
                    "MacroDirector",
                    $"Posted pending HQ order ({kind}: '{shortActionLabel}') for Player Squad Leader ('{playerSq.squadName}').");
            }
        }

        internal static void AcceptPendingPlayerHqOrder()
        {
            if (!TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState state))
                return;

            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            Squad playerSq = localPlayer != null ? localPlayer.joinedSquad : null;
            if (localPlayer == null || !localPlayer.IsAlive || localPlayer.IsInjured || localPlayer.HasSurrended() ||
                !localPlayer.IsSquadLeader() ||
                playerSq == null || playerSq.Pointer != state.SquadPtr ||
                playerSq.Leader == null || playerSq.Leader.Pointer != localPlayer.Pointer)
                return;

            _pendingPlayerHqOrder = default;

            try
            {
                float now = AiCore.FastTime;
                if (state.Kind == PendingHqOrderKind.ObjectiveTask &&
                    state.TargetTask != null &&
                    state.TargetTask.Pointer != IntPtr.Zero)
                {
                    playerSq.currentTask = state.TargetTask;
                    _squadTaskCommittedUntil[playerSq.Pointer] = now + 75.0f;
                    _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 60.0f);
                    _nextPlayerHqUrgentAllowedTime = Mathf.Max(_nextPlayerHqUrgentAllowedTime, now + 20.0f);
                    _lastPlayerHqOrderAcceptedUntil = Mathf.Max(_lastPlayerHqOrderAcceptedUntil, now + 60.0f);
                    _nextPlayerTier3RadioTime = Mathf.Max(_nextPlayerTier3RadioTime, now + 60.0f);

                    if (_squadBlackboards.TryGetValue(playerSq.Pointer, out SquadBlackboard clrBoard) && clrBoard.IsOuterScreenSquad)
                    {
                        clrBoard.IsOuterScreenSquad = false;
                        clrBoard.OuterScreenUntil = 0f;
                        _squadBlackboards[playerSq.Pointer] = clrBoard;
                    }

                    if (AiCore.HasActiveTimedSquadOrderFast(playerSq, now) && !AiCore.IsSquadActivelyChargingFast(playerSq, now))
                        playerSq.timed_order_end = 0f;

                    if (playerSq.HoldFire)
                    {
                        try { playerSq.SetHoldFireOrder(false, false, false, Photon.Pun.PhotonNetwork.InRoom); } catch { }
                    }

                    AllowExplicitSquadUnstallRelease = true;
                    try { playerSq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                    catch { }
                    finally { AllowExplicitSquadUnstallRelease = false; }

                    Vector3 objPos = state.TargetTask.GetTaskDestination();
                    if (objPos.sqrMagnitude < 0.01f)
                        objPos = state.WorldPos;
                    float objRadius = Mathf.Max(10.0f, state.TargetTask.GetTaskAreaRadius());

                    Vector3 facingDir = ComputeSquadOrderFacingDirection(playerSq, localPlayer, objPos, state.IsAttackObjective);
                    if (facingDir.sqrMagnitude > 0.01f)
                        playerSq.formationDirection = facingDir;

                    // Issue vanilla HoldArea order cleanly: sets moveOrderPosition/Radius, plays SL order anim & voice,
                    // dispatches AI squadmates to tactical covers inside the objective area, updates GUI, and sends SyncSqOrder RPC.
                    playerSq.HoldArea(objPos, objRadius, false);

                    RecordNotifiedPlayerSquadTask(state.TargetTask);
                    ConsumeInitialHqSpawnBriefingIfNoRadio(playerSq);
                    NotifyPlayerSquadTaskUpdated(playerSq);
                    RefreshSquadHeaderLabel();
                }
                else if (state.Kind == PendingHqOrderKind.TacticalFlank)
                {
                    if (playerSq.HoldFire)
                    {
                        try { playerSq.SetHoldFireOrder(false, false, false, Photon.Pun.PhotonNetwork.InRoom); } catch { }
                    }

                    AllowExplicitSquadUnstallRelease = true;
                    try { playerSq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                    catch { }
                    finally { AllowExplicitSquadUnstallRelease = false; }

                    Vector3 flankDir = state.FlankDirection.sqrMagnitude > 0.01f
                        ? state.FlankDirection.normalized
                        : Vector3.forward;
                    playerSq.formationDirection = flankDir;
                    playerSq.AttackFromSide(flankDir, state.WorldPos, 24.0f);
                    _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 50.0f);
                    _nextPlayerHqUrgentAllowedTime = Mathf.Max(_nextPlayerHqUrgentAllowedTime, now + 20.0f);
                    _lastPlayerHqOrderAcceptedUntil = Mathf.Max(_lastPlayerHqOrderAcceptedUntil, now + 50.0f);
                    _nextPlayerTier3RadioTime = Mathf.Max(_nextPlayerTier3RadioTime, now + 50.0f);
                    localPlayer.Say(VoiceManager.VoiceClip.attackThere, 0.05f);
                    if (Photon.Pun.PhotonNetwork.InRoom)
                    {
                        try { localPlayer.SyncSay(VoiceManager.VoiceClip.attackThere, -1); } catch { }
                    }
                    RefreshSquadHeaderLabel();
                }

                AiCore.ShowPlayerOrderOrRadioNotification($"HQ Radio: Copy — {state.ShortActionLabel} (squad ordered)");
            }
            catch { }
        }

        internal static void BalkPendingPlayerHqOrder()
        {
            if (!TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState state))
                return;

            float now = AiCore.FastTime;
            if (state.Kind == PendingHqOrderKind.ObjectiveTask && state.TargetTaskPtr != IntPtr.Zero)
            {
                _playerBalkedTaskUntil[state.TargetTaskPtr] = now + 75.0f;
            }
            else if (state.Kind == PendingHqOrderKind.TacticalFlank)
            {
                _playerBalkedFlankUntil = now + 75.0f;
                _playerBalkedFlankPos = state.WorldPos;
            }

            _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 45.0f);
            _nextPlayerHqUrgentAllowedTime = Mathf.Max(_nextPlayerHqUrgentAllowedTime, now + 20.0f);
            _nextPlayerTier3RadioTime = Mathf.Max(_nextPlayerTier3RadioTime, now + 45.0f);

            _pendingPlayerHqOrder = default;
            RequestImmediateMacroReevaluation(preferTeamNet: state.Kind == PendingHqOrderKind.TacticalFlank);

            try
            {
                AiCore.ShowPlayerOrderOrRadioNotification("HQ Radio: Balked HQ order — holding current initiative (reassigning net)");
            }
            catch { }
        }

        private static MissionObjective FindObjectiveWithTaskPtr(List<MissionObjective> objectives, IntPtr taskPtr)
        {
            if (objectives == null || taskPtr == IntPtr.Zero)
                return null;

            for (int i = 0; i < objectives.Count; i++)
            {
                MissionObjective cand = objectives[i];
                if (cand != null && cand.missionTask != null && cand.missionTask.Pointer == taskPtr)
                    return cand;
            }
            return null;
        }

        private static readonly List<MissionObjective> _reusablePlayerCandidateObjs = new List<MissionObjective>(12);

        private static void TrySuggestObjectiveForPlayerSquadLeader(
            Squad playerSq,
            string faction,
            List<MissionObjective> heldObjectives,
            List<MissionObjective> unheldObjectives,
            List<Squad> facAiSquads,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions)
        {
            if (playerSq == null || playerSq.Leader == null || playerSq.Leader.transform == null)
                return;

            if (!IsSquadConnectedToRadioNet(playerSq))
                return;

            bool isLocalSl = AiCore.IsLocalPlayerInSquad(playerSq, out bool isLocalLeader) && isLocalLeader;
            Photon.Realtime.Player remoteVanillaSl = null;
            if (!isLocalSl)
            {
                if (!AiCore.IsInMultiplayerRoom() || !AiCore.IsMasterClient() || !AiCore.IsAnyHumanPlayerSoldier(playerSq.Leader))
                    return;

                SyncSoldier syn = playerSq.Leader.soldierSyncher;
                if (syn == null || syn.OwnSyncher)
                    return;

                Photon.Realtime.Player owner = syn.Controller ?? syn.Owner;
                if (owner == null || owner.IsLocal || AiCore.IsPhotonPlayerConfirmedModded(owner))
                    return;

                remoteVanillaSl = owner;
            }

            // Re-validate any currently held pending order first so stale/completed entries clear automatically.
            if (isLocalSl)
                TryGetActivePendingPlayerHqOrder(out _);

            float now = AiCore.FastTime;
            Vector3 leaderPos = playerSq.Leader.transform.position;
            IntPtr curTaskPtr = playerSq.currentTask != null ? playerSq.currentTask.Pointer : IntPtr.Zero;

            bool hasActiveObjective = IsSquadTaskInObjectiveList(playerSq, unheldObjectives) ||
                                      IsSquadTaskInObjectiveList(playerSq, heldObjectives);

            if (hasActiveObjective)
            {
                ConsumeInitialHqSpawnBriefingIfNoRadio(playerSq);
                if (!HasLiveRadioOrRelayLink(playerSq))
                    return;

                // 1. Check for Urgent Undefended Defense: nearby held objective under active threat with no defenders.
                if (heldObjectives != null && heldObjectives.Count > 0)
                {
                    MissionObjective urgentDefend = null;
                    float bestScore = 155f * 155f;
                    for (int i = 0; i < heldObjectives.Count; i++)
                    {
                        MissionObjective cand = heldObjectives[i];
                        if (cand == null || cand.missionTask == null || cand.missionTask.Pointer == IntPtr.Zero)
                            continue;
                        if (cand.missionTask.Pointer == curTaskPtr || (isLocalSl && IsTaskBalkedByPlayer(cand.missionTask.Pointer, now)))
                            continue;
                        if ((cand.GetTaskPosition() - leaderPos).sqrMagnitude > 260f * 260f)
                            continue;
                        if (CountAlliedGroundSquadsOnObjective(faction, cand.missionTask.Pointer, cand.GetTaskPosition(), true) > 0)
                            continue;

                        float score = GetObjectiveThreatPriorityScore(cand, faction, allEnemyLeaderPositions);
                        if (score <= bestScore)
                        {
                            bestScore = score;
                            urgentDefend = cand;
                        }
                    }

                    if (urgentDefend != null)
                    {
                        string fullLabel = AiCore.GetVanillaObjectiveDisplayName(urgentDefend, leaderPos, out string shortLetter);
                        if (remoteVanillaSl != null)
                        {
                            string bearing = AiCore.FormatRelativeBearingAndDistance(leaderPos, urgentDefend.GetTaskPosition());
                            AiCore.SendTargetedVanillaChatMessage(
                                remoteVanillaSl,
                                $"HQ Radio ({AiCore.FormatSquadPhoneticCallsign(playerSq)}): Urgent \u2014 {fullLabel} ({bearing}) needs defense!",
                                minPlayerInterval: 45.0f);
                            return;
                        }

                        string shortPoint = !string.IsNullOrEmpty(shortLetter) ? shortLetter : fullLabel;
                        PostPendingPlayerHqOrder(
                            playerSq,
                            PendingHqOrderKind.ObjectiveTask,
                            urgentDefend,
                            urgentDefend.missionTask.Cast<SquadTask>(),
                            urgentDefend.GetTaskPosition(),
                            Vector3.zero,
                            isAttackObjective: false,
                            shortActionLabel: $"Defend {shortPoint}",
                            toastLabel: $"Urgent: Defend {fullLabel}",
                            mapBadgeText: "[HQ]",
                            durationSeconds: 55.0f,
                            isUrgentDefend: true);
                        return;
                    }
                }

                if (isLocalSl &&
                    (now < _nextPlayerHqOrderAllowedTime ||
                     now < _lastPlayerHqOrderAcceptedUntil ||
                     (_squadTaskCommittedUntil.TryGetValue(playerSq.Pointer, out float sqCommUntil) && now < sqCommUntil)))
                {
                    return;
                }

                // 2. Check for HQ Attrition Pivot if player squad is grinding on a heavily stalled meatgrinder objective.
                if (curTaskPtr != IntPtr.Zero && unheldObjectives != null && unheldObjectives.Count >= 2)
                {
                    MissionObjective currentAttackObj = FindObjectiveWithTaskPtr(unheldObjectives, curTaskPtr);
                    if (currentAttackObj != null)
                    {
                        bool postedPivot = false;
                        var key = new ObjectiveAttritionKey { Faction = faction, TaskPtr = curTaskPtr };
                        if (_objectiveAttrition.TryGetValue(key, out ObjectiveAttritionState attState))
                        {
                            float threshold = GetFactionCommandProfile(faction).AttritionPivotThreshold;
                            if ((now < attState.AvoidUntil || attState.DecayedLosses >= threshold) &&
                                CanSquadDisengageForAttritionPivot(playerSq, currentAttackObj.GetTaskPosition(), out _))
                            {
                                var candidates = _reusablePlayerCandidateObjs;
                                candidates.Clear();
                                for (int i = 0; i < unheldObjectives.Count; i++)
                                {
                                    MissionObjective cand = unheldObjectives[i];
                                    if (cand == null || cand.missionTask == null || cand.missionTask.Pointer == IntPtr.Zero)
                                        continue;
                                    if (cand.missionTask.Pointer == curTaskPtr || (isLocalSl && IsTaskBalkedByPlayer(cand.missionTask.Pointer, now)))
                                        continue;
                                    candidates.Add(cand);
                                }

                                if (candidates.Count > 0)
                                {
                                    MissionObjective pivotObj = PickBestAttackObjectiveForSquad(leaderPos, faction, candidates, facAiSquads) ?? candidates[0];
                                    string fullLabel = AiCore.GetVanillaObjectiveDisplayName(pivotObj, leaderPos, out string shortLetter);
                                    if (remoteVanillaSl != null)
                                    {
                                        string bearing = AiCore.FormatRelativeBearingAndDistance(leaderPos, pivotObj.GetTaskPosition());
                                        AiCore.SendTargetedVanillaChatMessage(
                                            remoteVanillaSl,
                                            $"HQ Radio ({AiCore.FormatSquadPhoneticCallsign(playerSq)}): Heavy losses here \u2014 consider pivoting to {fullLabel} ({bearing})",
                                            minPlayerInterval: 45.0f);
                                    }
                                    else
                                    {
                                        string shortPoint = !string.IsNullOrEmpty(shortLetter) ? shortLetter : fullLabel;
                                        PostPendingPlayerHqOrder(
                                            playerSq,
                                            PendingHqOrderKind.ObjectiveTask,
                                            pivotObj,
                                            pivotObj.missionTask.Cast<SquadTask>(),
                                            pivotObj.GetTaskPosition(),
                                            Vector3.zero,
                                            isAttackObjective: true,
                                            shortActionLabel: $"Pivot {shortPoint}",
                                            toastLabel: $"Pivot \u2014 Attack {fullLabel}",
                                            mapBadgeText: "[HQ]",
                                            durationSeconds: 60.0f);
                                    }
                                    postedPivot = true;
                                }
                                candidates.Clear();
                            }
                        }

                        // 2B. Check for Oversaturated Sector Spread if current attack objective is crowded.
                        if (!postedPivot &&
                            (leaderPos - currentAttackObj.GetTaskPosition()).sqrMagnitude > 55.0f * 55.0f &&
                            !IsSquadLockedInCloseFirefight(playerSq) &&
                            (!isLocalSl || !TryGetActivePendingPlayerHqOrder(out _)))
                        {
                            FactionForceSnapshot force = GetFactionForceSnapshot(faction);
                            float idealUnitsPerObj = Mathf.Max(8.0f, force.FriendlyAliveGround / (float)unheldObjectives.Count);
                            int curUnits = CountAlliedGroundUnitsOnObjective(faction, curTaskPtr, currentAttackObj.GetTaskPosition(), out int curSqCnt, true);
                            if (curSqCnt >= 2 && curUnits >= 14 && curUnits >= idealUnitsPerObj * 1.45f)
                            {
                                MissionObjective lightObj = null;
                                float bestLightUnits = float.MaxValue;
                                for (int i = 0; i < unheldObjectives.Count; i++)
                                {
                                    MissionObjective cand = unheldObjectives[i];
                                    if (cand == null || cand.missionTask == null || cand.missionTask.Pointer == IntPtr.Zero)
                                        continue;
                                    IntPtr candTaskPtr = cand.missionTask.Pointer;
                                    if (candTaskPtr == curTaskPtr || (isLocalSl && IsTaskBalkedByPlayer(candTaskPtr, now)))
                                        continue;
                                    bool avoidLight = _objectiveAttrition.TryGetValue(new ObjectiveAttritionKey { Faction = faction, TaskPtr = candTaskPtr }, out ObjectiveAttritionState lAttr) &&
                                                      now < lAttr.AvoidUntil;
                                    if (avoidLight)
                                        continue;

                                    int candUnits = CountAlliedGroundUnitsOnObjective(faction, candTaskPtr, cand.GetTaskPosition(), out _, true);
                                    if (candUnits <= idealUnitsPerObj * 0.65f && candUnits + 6 <= curUnits && candUnits < bestLightUnits)
                                    {
                                        bestLightUnits = candUnits;
                                        lightObj = cand;
                                    }
                                }

                                if (lightObj != null)
                                {
                                    string fullLabel = AiCore.GetVanillaObjectiveDisplayName(lightObj, leaderPos, out string shortLetter);
                                    if (remoteVanillaSl != null)
                                    {
                                        string bearing = AiCore.FormatRelativeBearingAndDistance(leaderPos, lightObj.GetTaskPosition());
                                        AiCore.SendTargetedVanillaChatMessage(
                                            remoteVanillaSl,
                                            $"HQ Radio ({AiCore.FormatSquadPhoneticCallsign(playerSq)}): Sector crowded \u2014 consider shifting to {fullLabel} ({bearing})",
                                            minPlayerInterval: 45.0f);
                                    }
                                    else
                                    {
                                        string shortPoint = !string.IsNullOrEmpty(shortLetter) ? shortLetter : fullLabel;
                                        PostPendingPlayerHqOrder(
                                            playerSq,
                                            PendingHqOrderKind.ObjectiveTask,
                                            lightObj,
                                            lightObj.missionTask.Cast<SquadTask>(),
                                            lightObj.GetTaskPosition(),
                                            Vector3.zero,
                                            isAttackObjective: true,
                                            shortActionLabel: $"Spread {shortPoint}",
                                            toastLabel: $"Sector Crowded \u2014 Attack {fullLabel}",
                                            mapBadgeText: "[HQ]",
                                            durationSeconds: 55.0f);
                                    }
                                }
                            }
                        }
                    }
                }

                return;
            }

            // 3. Player Squad Leader currently has NO valid phase objective: propose best non-balked objective via HQ Radio (never overwrite currentTask).
            MissionObjective suggestedObj = null;
            bool isAttackObj = false;

            if (unheldObjectives != null && unheldObjectives.Count > 0)
            {
                var candidates = _reusablePlayerCandidateObjs;
                candidates.Clear();
                for (int i = 0; i < unheldObjectives.Count; i++)
                {
                    MissionObjective cand = unheldObjectives[i];
                    if (cand != null && cand.missionTask != null && cand.missionTask.Pointer != IntPtr.Zero &&
                        (!isLocalSl || !IsTaskBalkedByPlayer(cand.missionTask.Pointer, now)))
                    {
                        candidates.Add(cand);
                    }
                }

                if (candidates.Count > 0)
                {
                    suggestedObj = PickBestAttackObjectiveForSquad(leaderPos, faction, candidates, facAiSquads);
                    isAttackObj = true;
                }
                candidates.Clear();
            }
            else if (heldObjectives != null && heldObjectives.Count > 0)
            {
                var candidates = _reusablePlayerCandidateObjs;
                candidates.Clear();
                for (int i = 0; i < heldObjectives.Count; i++)
                {
                    MissionObjective cand = heldObjectives[i];
                    if (cand != null && cand.missionTask != null && cand.missionTask.Pointer != IntPtr.Zero &&
                        (!isLocalSl || !IsTaskBalkedByPlayer(cand.missionTask.Pointer, now)))
                    {
                        candidates.Add(cand);
                    }
                }

                if (candidates.Count > 0)
                {
                    MissionObjective bestThreatened = null;
                    float bestThreatScore = 165f * 165f;
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        MissionObjective cand = candidates[i];
                        float score = GetObjectiveThreatPriorityScore(cand, faction, allEnemyLeaderPositions);
                        if (score <= bestThreatScore)
                        {
                            bestThreatScore = score;
                            bestThreatened = cand;
                        }
                    }
                    suggestedObj = bestThreatened ?? GetClosestObjectiveToPosition(leaderPos, faction, candidates);
                }
                candidates.Clear();
            }

            if (suggestedObj == null || suggestedObj.missionTask == null)
                return;

            ConsumeInitialHqSpawnBriefingIfNoRadio(playerSq);

            string objFull = AiCore.GetVanillaObjectiveDisplayName(suggestedObj, leaderPos, out string objShortLetter);
            string verb = isAttackObj ? "Attack" : "Defend";
            if (remoteVanillaSl != null)
            {
                string bearing = AiCore.FormatRelativeBearingAndDistance(leaderPos, suggestedObj.GetTaskPosition());
                AiCore.SendTargetedVanillaChatMessage(
                    remoteVanillaSl,
                    $"HQ Radio ({AiCore.FormatSquadPhoneticCallsign(playerSq)}): Suggested objective \u2014 {verb} {objFull} ({bearing})",
                    minPlayerInterval: 45.0f);
                return;
            }

            string objShort = !string.IsNullOrEmpty(objShortLetter) ? objShortLetter : objFull;
            PostPendingPlayerHqOrder(
                playerSq,
                PendingHqOrderKind.ObjectiveTask,
                suggestedObj,
                suggestedObj.missionTask.Cast<SquadTask>(),
                suggestedObj.GetTaskPosition(),
                Vector3.zero,
                isAttackObjective: isAttackObj,
                shortActionLabel: $"{verb} {objShort}",
                toastLabel: $"{verb} {objFull}",
                mapBadgeText: "[HQ]",
                durationSeconds: 65.0f);
        }

        private static IntPtr _lastNotifiedPlayerSquadTaskPtr;
        private static float _lastNotifiedPlayerSquadTaskTime;

        internal static void RecordNotifiedPlayerSquadTask(SquadTask task)
        {
            if (task != null && task.Pointer != IntPtr.Zero)
            {
                _lastNotifiedPlayerSquadTaskPtr = task.Pointer;
                _lastNotifiedPlayerSquadTaskTime = Time.unscaledTime;
            }
        }

        private static void NotifyPlayerSquadTaskUpdated(Squad sq)
        {
            if (sq == null)
                return;

            try
            {
                // Intentionally do NOT start sq.UpdateSquadTaskUI() (which waits 1.0s and triggers vanilla's
                // generic "New squad objective" banner on top of our rich contextual radio toast!).
                PlayerGUI.UpdateSquadGUI();
            }
            catch { }
        }

        private static MissionObjective FindActiveMissionObjectiveForTaskPtr(IntPtr taskPtr)
        {
            if (taskPtr == IntPtr.Zero)
                return null;

            try
            {
                BattlePhase phase = AiCore.TryGetCurrentBattlePhase(BattleManager.instance);
                MissionObjective[] phaseObjs = phase != null ? phase.objectives : null;
                if (phaseObjs != null)
                {
                    for (int i = 0; i < phaseObjs.Length; i++)
                    {
                        MissionObjective cand = phaseObjs[i];
                        if (cand != null && cand.missionTask != null && cand.missionTask.Pointer == taskPtr)
                            return cand;
                    }
                }

                var scriptedList = MissionObjectiveScripted.scriptedMissionObjectives;
                if (scriptedList != null)
                {
                    int sCount = scriptedList.Count;
                    for (int i = 0; i < sCount; i++)
                    {
                        MissionObjectiveScripted cand = scriptedList[i];
                        if (cand != null && cand.missionTask != null && cand.missionTask.Pointer == taskPtr)
                            return cand;
                    }
                }
            }
            catch { }
            return null;
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OnSquadTaskUpdated))]
        public static class PlayerController_OnSquadTaskUpdated_Patch
        {
            public static bool Prefix()
            {
                if (!VisionConfig.EnableMod.Value)
                    return true;

                try
                {
                    Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
                    Squad sq = localPlayer != null ? localPlayer.joinedSquad : null;
                    SquadTask curTask = sq != null ? sq.currentTask : null;
                    if (localPlayer == null || !localPlayer.IsAlive || curTask == null || curTask.Pointer == IntPtr.Zero)
                        return false;

                    float now = Time.unscaledTime;
                    if (curTask.Pointer == _lastNotifiedPlayerSquadTaskPtr && (now - _lastNotifiedPlayerSquadTaskTime) < 8.0f)
                        return false;

                    _lastNotifiedPlayerSquadTaskPtr = curTask.Pointer;
                    _lastNotifiedPlayerSquadTaskTime = now;

                    Vector3? pPos = localPlayer.transform != null ? localPlayer.transform.position : (Vector3?)null;
                    MissionObjective matchedObj = FindActiveMissionObjectiveForTaskPtr(curTask.Pointer);
                    if (matchedObj != null)
                    {
                        BattleData curBd = BattleManager.GetCurrentBattleData();
                        AiCore.ClassifyMissionObjectiveForFaction(matchedObj, localPlayer.faction, curBd, out bool isHeld, out _, out _);
                        string verb = isHeld ? "Defend" : "Attack";
                        string objLabel = AiCore.GetVanillaObjectiveDisplayName(matchedObj, pPos);
                        string distBearing = pPos.HasValue
                            ? $" \u2014 {AiCore.FormatRelativeBearingAndDistance(pPos.Value, matchedObj.GetTaskPosition())}"
                            : "";
                        AiCore.ShowPlayerOrderOrRadioNotification($"Squad Radio: {verb} {objLabel}{distBearing}");
                    }
                    else
                    {
                        string desc = null;
                        try { desc = curTask.GetTaskString(); } catch { }
                        string distBearing = "";
                        if (pPos.HasValue)
                        {
                            try { distBearing = $" \u2014 {AiCore.FormatRelativeBearingAndDistance(pPos.Value, curTask.GetTaskDestination())}"; }
                            catch { }
                        }
                        string cleanDesc = string.IsNullOrWhiteSpace(desc) ? "Updated objective" : desc.Trim();
                        AiCore.ShowPlayerOrderOrRadioNotification($"Squad Order: {cleanDesc}{distBearing}");
                    }
                }
                catch { }

                return false;
            }
        }

        internal struct FactionForceSnapshot
        {
            public int FriendlyAliveGround;
            public int EnemyAliveGround;
            public int FriendlyGroundSquads;
            public float ForceRatio;
            public float SprawlFactor01;
        }

        internal static FactionForceSnapshot GetFactionForceSnapshot(string faction)
        {
            FactionForceSnapshot res = default;
            if (string.IsNullOrEmpty(faction))
                return res;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot snap = ref worldSquads[i];
                if (snap.Ptr == IntPtr.Zero || snap.UnitCount <= 0 || snap.RefOnPlane || string.IsNullOrEmpty(snap.Faction))
                    continue;

                if (AiCore.AreSameSideFactions(faction, snap.Faction))
                {
                    res.FriendlyAliveGround += snap.UnitCount;
                    res.FriendlyGroundSquads++;
                }
                else
                {
                    res.EnemyAliveGround += snap.UnitCount;
                }
            }

            res.ForceRatio = res.FriendlyAliveGround / Mathf.Max(1.0f, res.EnemyAliveGround);
            if (res.FriendlyAliveGround < 28 || res.FriendlyGroundSquads < 4 || res.ForceRatio < 0.72f)
            {
                res.SprawlFactor01 = 0f;
                return res;
            }

            float raw = Mathf.InverseLerp(28.0f, 78.0f, res.FriendlyAliveGround);
            if (res.ForceRatio >= 1.15f)
                raw += 0.15f;
            else if (res.ForceRatio < 0.90f)
                raw *= 0.65f;

            float doctrineScale = GetFactionCommandProfile(faction).FlankLateralBias >= 0.85f ? 1.12f : 0.95f;
            res.SprawlFactor01 = Mathf.Clamp01(raw * doctrineScale);
            return res;
        }

        private static int CountAlliedGroundSquadsOnObjective(
            string faction,
            IntPtr taskPtr,
            Vector3 objPos,
            bool includeNearbyPlayersAndArmor = true)
        {
            CountAlliedGroundUnitsOnObjective(faction, taskPtr, objPos, out int squadCount, includeNearbyPlayersAndArmor);
            return squadCount;
        }

        private static int CountAlliedGroundUnitsOnObjective(
            string faction,
            IntPtr taskPtr,
            Vector3 objPos,
            out int squadCount,
            bool includeNearbyPlayersAndArmor = true)
        {
            squadCount = 0;
            if (taskPtr == IntPtr.Zero || string.IsNullOrEmpty(faction))
                return 0;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            int unitCount = 0;
            float now = AiCore.FastTime;

            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot snap = ref worldSquads[i];
                if (snap.Ptr == IntPtr.Zero || snap.UnitCount <= 0 || snap.RefOnPlane || string.IsNullOrEmpty(snap.Faction))
                    continue;
                if (!AiCore.AreSameSideFactions(faction, snap.Faction))
                    continue;

                Squad sq = snap.Ref;
                if (sq != null && sq.currentTask != null && sq.currentTask.Pointer == taskPtr)
                {
                    squadCount++;
                    unitCount += snap.UnitCount;
                    continue;
                }

                if (includeNearbyPlayersAndArmor &&
                    (snap.IsPlayerInSquad || snap.LeaderOnGroundVehicle) &&
                    (snap.RefPos - objPos).sqrMagnitude <= 85.0f * 85.0f)
                {
                    if (snap.IsPlayerInSquad &&
                        (IsTaskBalkedByPlayer(taskPtr, now) ||
                         (_pendingPlayerHqOrder.IsActive && _pendingPlayerHqOrder.SquadPtr == snap.Ptr && _pendingPlayerHqOrder.TargetTaskPtr == taskPtr)))
                    {
                        continue;
                    }
                    squadCount++;
                    unitCount += snap.UnitCount;
                }
            }

            return unitCount;
        }

        private static MissionObjective PickBestAttackObjectiveForSquad(
            Vector3 leaderPos,
            string faction,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads)
        {
            if (unheldObjectives == null || unheldObjectives.Count == 0)
                return null;
            if (unheldObjectives.Count == 1)
                return unheldObjectives[0];

            BattleData bd = _currentDirectorBattleData ?? BattleManager.GetCurrentBattleData();
            FactionForceSnapshot force = GetFactionForceSnapshot(faction);
            float idealUnitsPerObj = Mathf.Max(8.0f, force.FriendlyAliveGround / (float)unheldObjectives.Count);
            MissionObjective bestObj = null;
            float bestScore = float.MaxValue;

            for (int i = 0; i < unheldObjectives.Count; i++)
            {
                MissionObjective obj = unheldObjectives[i];
                if (obj == null || obj.missionTask == null)
                    continue;

                IntPtr taskPtr = obj.missionTask.Pointer;
                Vector3 objPos = obj.GetTaskPosition();
                int assignedUnits = CountAlliedGroundUnitsOnObjective(faction, taskPtr, objPos, out int assignedAttackers, true);

                float dist = Vector3.Distance(leaderPos, objPos) + 25.0f;
                float weight = 1.0f;

                // Ensure every open attack objective gets pressuring mass instead of funneling into a single lane
                if (assignedAttackers == 0 || assignedUnits == 0)
                {
                    weight *= 0.48f;
                }
                else if (force.SprawlFactor01 > 0f && assignedUnits > idealUnitsPerObj * 1.25f)
                {
                    float excess = (assignedUnits / idealUnitsPerObj) - 1.25f;
                    weight *= 1.0f + Mathf.Min(excess, 2.5f) * Mathf.Lerp(0.45f, 0.85f, force.SprawlFactor01);
                }
                else if (assignedAttackers >= 3)
                {
                    weight *= 1.0f + (assignedAttackers - 2) * 0.22f;
                }

                // Reinforce flags where friendly troops are already ticking capture progress so caps finish decisively!
                bool classified = AiCore.ClassifyMissionObjectiveForFaction(obj, faction, bd, out bool isHeld, out _, out float urgency);
                if (classified && !isHeld && urgency > 0.05f)
                {
                    weight *= Mathf.Lerp(0.92f, 0.62f, urgency);
                }

                // Team-Net Attrition Avoidance: steer fresh spawns and pivoting squads away from stalled meatgrinder objectives
                // (< 25% capture progress) toward softer/unstaffed objectives!
                if ((!classified || urgency < 0.25f) &&
                    _objectiveAttrition.TryGetValue(new ObjectiveAttritionKey { Faction = faction, TaskPtr = taskPtr }, out ObjectiveAttritionState attrState))
                {
                    if (attrState.DecayedLosses >= 2.0f)
                        weight *= (1.0f + Mathf.Min(attrState.DecayedLosses, 16.0f) * 0.16f);
                    if (Time.time < attrState.AvoidUntil)
                        weight *= 2.85f;
                }

                float score = dist * weight;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestObj = obj;
                }
            }

            return bestObj ?? GetClosestObjectiveToPosition(leaderPos, faction, unheldObjectives);
        }

        private static void TrySpreadOversaturatedAttackers(
            string faction,
            List<MissionObjective> unheldObjectives,
            List<Squad> eligibleSquads,
            HashSet<IntPtr> garrisonSquads,
            FactionForceSnapshot force,
            float now)
        {
            float idealUnitsPerObj = Mathf.Max(8.0f, force.FriendlyAliveGround / (float)unheldObjectives.Count);
            MissionObjective heavyObj = null;
            int heavyUnits = 0;
            MissionObjective lightObj = null;
            float lightScore = float.MaxValue;

            for (int i = 0; i < unheldObjectives.Count; i++)
            {
                MissionObjective obj = unheldObjectives[i];
                if (obj == null || obj.missionTask == null || obj.missionTask.Pointer == IntPtr.Zero)
                    continue;

                IntPtr tPtr = obj.missionTask.Pointer;
                int units = CountAlliedGroundUnitsOnObjective(faction, tPtr, obj.GetTaskPosition(), out int sqCnt, true);

                if (sqCnt >= 2 && units >= 12 && units >= idealUnitsPerObj * 1.40f && units > heavyUnits)
                {
                    heavyUnits = units;
                    heavyObj = obj;
                }

                bool avoidLight = _objectiveAttrition.TryGetValue(new ObjectiveAttritionKey { Faction = faction, TaskPtr = tPtr }, out ObjectiveAttritionState lAttr) &&
                                  now < lAttr.AvoidUntil;
                if (!avoidLight && units <= idealUnitsPerObj * 0.60f)
                {
                    float ls = units;
                    if (ls < lightScore)
                    {
                        lightScore = ls;
                        lightObj = obj;
                    }
                }
            }

            if (heavyObj == null || lightObj == null || heavyObj.missionTask.Pointer == lightObj.missionTask.Pointer || lightScore + 5.0f > heavyUnits)
                return;

            IntPtr heavyPtr = heavyObj.missionTask.Pointer;
            Vector3 heavyPos = heavyObj.GetTaskPosition();
            Vector3 lightPos = lightObj.GetTaskPosition();
            Squad bestOuter = null;
            float bestScore = float.MaxValue;

            for (int s = 0; s < eligibleSquads.Count; s++)
            {
                Squad cand = eligibleSquads[s];
                if (cand == null || cand.Leader == null || cand.Leader.transform == null || AiCore.HasAnyHumanPlayerInSquad(cand))
                    continue;
                if (garrisonSquads != null && garrisonSquads.Contains(cand.Pointer))
                    continue;
                if (cand.currentTask == null || cand.currentTask.Pointer != heavyPtr)
                    continue;
                if (_squadTaskCommittedUntil.TryGetValue(cand.Pointer, out float cUntil) && now < cUntil)
                    continue;
                if (cand.InChargeTime() || _squadOrderedToVehicle.ContainsKey(cand.Pointer) || IsSquadLockedInCloseFirefight(cand))
                    continue;
                if ((cand.Leader.transform.position - heavyPos).sqrMagnitude <= 45.0f * 45.0f)
                    continue;

                float dLightSq = (cand.Leader.transform.position - lightPos).sqrMagnitude;
                if (dLightSq < bestScore)
                {
                    bestScore = dLightSq;
                    bestOuter = cand;
                }
            }

            if (bestOuter != null)
            {
                AssignAiSquadMacroTask(bestOuter, lightObj, now, 55.0f);
                ConsumeInitialHqSpawnBriefingIfNoRadio(bestOuter);
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug(
                        "TeamNetSprawl",
                        $"{faction} spread excess attacker '{bestOuter.squadName}' off saturated '{GetObjectiveDebugLabel(heavyObj)}' ({heavyUnits}u) -> '{GetObjectiveDebugLabel(lightObj)}'.",
                        3.5f);
                }
            }
        }

        private static bool IsSquadDugInFortifiedCover(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null)
                return false;

            int fortifiedCount = 0;
            var units = sq.units;
            int count = units.Count;
            for (int i = 0; i < count; i++)
            {
                Soldier u = units[i];
                if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || !u.IsOnCover())
                    continue;
                if (!AiCore.TryGetSoldierHandles(u.Pointer, out AiCore.SoldierFastHandles uh) || uh == null)
                    continue;
                if (AiCore.ResolveTargetDestination(uh) != AiCore.CachedDestKind.CombatCover ||
                    !AiCore.IsCombatCoverIntact(uh.CachedCover) ||
                    uh.CachedCover == null ||
                    uh.CachedCover.Pointer == IntPtr.Zero)
                {
                    continue;
                }
                if (VeteranAndTacticsPatches.GetOrCacheStaticCoverMeta(uh.CachedCover, uh.CachedCover.Pointer).IsFortifiedOrTrench)
                {
                    fortifiedCount++;
                    if (fortifiedCount >= 2)
                        return true;
                }
            }
            return false;
        }

        private static void TryDeploySurplusDefenseScreen(
            string faction,
            List<MissionObjective> heldObjectives,
            List<Squad> eligibleSquads,
            FactionForceSnapshot force,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions,
            float now)
        {
            if (heldObjectives == null || heldObjectives.Count == 0 || eligibleSquads.Count < 3)
                return;

            BattleData bd = _currentDirectorBattleData ?? BattleManager.GetCurrentBattleData();
            bool isDefFac = bd != null && !string.IsNullOrEmpty(faction) && bd.IsDefenderFaction(faction);
            AiCore.BattleTheaterSnapshot theater = AiCore.GetBattleTheaterSnapshot();
            if (!CommandAndHqPolicy.ShouldDeploySurplusDefenseScreen(
                    isDefFac,
                    AiCore.IsLateWarPacificDefenseTheater(),
                    theater.Atmosphere))
            {
                return;
            }
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            bool syncOnline = Photon.Pun.PhotonNetwork.InRoom;

            for (int h = 0; h < heldObjectives.Count; h++)
            {
                MissionObjective heldObj = heldObjectives[h];
                if (heldObj == null || heldObj.missionTask == null || heldObj.missionTask.Pointer == IntPtr.Zero)
                    continue;

                if (AiCore.ClassifyMissionObjectiveForFaction(heldObj, faction, bd, out bool isHeld, out _, out float capProg) &&
                    (!isHeld || capProg >= 0.25f))
                {
                    continue;
                }

                IntPtr taskPtr = heldObj.missionTask.Pointer;
                Vector3 objPos = heldObj.GetTaskPosition();
                int defUnits = CountAlliedGroundUnitsOnObjective(faction, taskPtr, objPos, out int defSqCount, false);
                if (defSqCount < 2 || defUnits < 14)
                    continue;

                // Keep inner defender closest to flag on the cap; push 1 surplus unengaged squad to a 68-115m flank screen.
                Squad closestInner = null;
                float closestInnerSq = float.MaxValue;
                Squad screenCand = null;
                int existingScreens = 0;

                for (int s = 0; s < eligibleSquads.Count; s++)
                {
                    Squad sq = eligibleSquads[s];
                    if (sq == null || sq.Leader == null || sq.Leader.transform == null)
                        continue;
                    if (sq.currentTask == null || sq.currentTask.Pointer != taskPtr)
                        continue;

                    if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) &&
                        b.IsOuterScreenSquad &&
                        now < b.OuterScreenUntil)
                    {
                        existingScreens++;
                        continue;
                    }

                    float dSq = (sq.Leader.transform.position - objPos).sqrMagnitude;
                    if (dSq < closestInnerSq)
                    {
                        closestInnerSq = dSq;
                        closestInner = sq;
                    }
                }

                int maxScreens = (defSqCount >= 4 && force.SprawlFactor01 >= 0.55f) ? 2 : 1;
                if (existingScreens >= maxScreens || closestInner == null)
                    continue;

                for (int s = 0; s < eligibleSquads.Count; s++)
                {
                    Squad sq = eligibleSquads[s];
                    if (sq == null || sq.Pointer == closestInner.Pointer || AiCore.HasAnyHumanPlayerInSquad(sq) || sq.Leader == null || sq.Leader.transform == null)
                        continue;
                    if (sq.currentTask == null || sq.currentTask.Pointer != taskPtr)
                        continue;
                    if (sq.InChargeTime() || _squadOrderedToVehicle.ContainsKey(sq.Pointer))
                        continue;
                    if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard sb) &&
                        ((sb.IsOuterScreenSquad && now < sb.OuterScreenUntil) || sb.HasActiveThreat))
                    {
                        continue;
                    }

                    screenCand = sq;
                    break;
                }

                if (screenCand == null)
                    continue;

                Vector3 enemyApproach = Vector3.zero;
                float bestEnemySq = float.MaxValue;
                for (int e = 0; e < allEnemyLeaderPositions.Count; e++)
                {
                    var kv = allEnemyLeaderPositions[e];
                    if (AiCore.AreSameSideFactions(faction, kv.Key))
                        continue;
                    float eSq = (kv.Value - objPos).sqrMagnitude;
                    if (eSq < bestEnemySq)
                    {
                        bestEnemySq = eSq;
                        enemyApproach = kv.Value - objPos;
                    }
                }
                enemyApproach.y = 0f;
                if (enemyApproach.sqrMagnitude < 4.0f)
                {
                    if (!AiCore.TryGetEnemySpawnDirection(faction, objPos, out enemyApproach))
                        enemyApproach = screenCand.Leader.transform.forward;
                    enemyApproach.y = 0f;
                }
                if (enemyApproach.sqrMagnitude < 0.01f)
                    continue;

                Vector3 fwd = enemyApproach.normalized;
                Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
                float sideSign = ((AiCore.GetDeterministicHash(screenCand.Pointer, existingScreens + 7) & 1) == 0) ? 1f : -1f;
                float angleDeg = Mathf.Lerp(42.0f, 68.0f, force.SprawlFactor01);
                float screenDist = Mathf.Lerp(72.0f, 114.0f, force.SprawlFactor01);
                Vector3 screenDir = (fwd * Mathf.Cos(angleDeg * Mathf.Deg2Rad) + right * (sideSign * Mathf.Sin(angleDeg * Mathf.Deg2Rad))).normalized;
                Vector3 rawScreen = objPos + screenDir * screenDist;

                if (!AiCore.TrySnapWalkableGroundProbe(objPos, rawScreen, 18.0f, 36.0f, 0.55f, 3.0f, hasWater, waterY, out Vector3 screenPos))
                    continue;

                if (Time.frameCount == _lastMacroImmediateOrderFrame ||
                    (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.45f)))
                {
                    return;
                }

                _lastMacroImmediateOrderFrame = Time.frameCount;
                _squadBlackboards.TryGetValue(screenCand.Pointer, out SquadBlackboard scBoard);
                scBoard.IsOuterScreenSquad = true;
                scBoard.OuterScreenAnchor = screenPos;
                scBoard.OuterScreenUntil = now + 48.0f;
                _squadBlackboards[screenCand.Pointer] = scBoard;

                try
                {
                    screenCand.formationDirection = fwd;
                    screenCand.HoldArea(screenPos, 20.0f, false);
                    screenCand.timed_order_end = Mathf.Max(screenCand.timed_order_end, scBoard.OuterScreenUntil);
                    MacroGarrisonsAssignedCount++;
                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug(
                            "TeamNetSprawl",
                            $"{faction} deployed surplus defense screen squad '{screenCand.squadName}' {screenDist:F0}m out on flank of '{GetObjectiveDebugLabel(heldObj)}'.",
                            3.5f);
                    }
                }
                catch { }
                return;
            }
        }

        private static Squad PickBestReserveDefenderSquad(
            List<Squad> eligibleSquads,
            List<MissionObjective> heldObjectives,
            IntPtr targetTaskPtr,
            Vector3 targetPos,
            float now,
            bool urgentUndefendedRescue = false,
            string faction = null,
            List<KeyValuePair<string, Vector3>> allEnemyLeaderPositions = null)
        {
            Squad bestSquad = null;
            float bestScore = float.MaxValue;

            for (int sIdx = 0; sIdx < eligibleSquads.Count; sIdx++)
            {
                Squad cand = eligibleSquads[sIdx];
                if (cand.currentTask != null && cand.currentTask.Pointer == targetTaskPtr)
                    continue;

                if (AiCore.HasAnyHumanPlayerInSquad(cand))
                    continue;

                if (!urgentUndefendedRescue)
                {
                    // Respect task commitment hysteresis and keep dug-in fortified squads anchored
                    if (IsSquadCommittedToActiveObjective(cand, heldObjectives, now) || IsSquadDugInFortifiedCover(cand))
                        continue;
                }
                else
                {
                    // Urgent rescue of an UNDEFENDED bleeding/threatened flag: allow unengaged squads sitting on
                    // a quiet secondary flag to break their initial spawn hold, while keeping squads in active combat
                    // or defending another threatened flag locked in place!
                    if (_squadBlackboards.TryGetValue(cand.Pointer, out SquadBlackboard board) && board.HasActiveThreat)
                        continue;

                    if (cand.currentTask != null && !string.IsNullOrEmpty(faction) && allEnemyLeaderPositions != null)
                    {
                        IntPtr curPtr = cand.currentTask.Pointer;
                        bool curIsAlsoThreatened = false;
                        for (int h = 0; h < heldObjectives.Count; h++)
                        {
                            MissionObjective hObj = heldObjectives[h];
                            if (hObj != null && hObj.missionTask != null && hObj.missionTask.Pointer == curPtr)
                            {
                                if (GetObjectiveThreatPriorityScore(hObj, faction, allEnemyLeaderPositions) <= 165f * 165f)
                                    curIsAlsoThreatened = true;
                                break;
                            }
                        }
                        if (curIsAlsoThreatened)
                            continue;
                    }
                }

                if (!TryGetAliveSquadLeaderPos(cand, out Vector3 candPos))
                    continue;

                int sameTaskCount = 0;
                if (cand.currentTask != null)
                {
                    IntPtr curPtr = cand.currentTask.Pointer;
                    Soldier cLdr = cand.Leader;
                    string countFac = !string.IsNullOrEmpty(faction) ? faction : (cLdr != null ? cLdr.faction : null);
                    if (!string.IsNullOrEmpty(countFac))
                        sameTaskCount = CountAlliedGroundSquadsOnObjective(countFac, curPtr, cand.currentTask.GetTaskDestination(), false);
                }

                float dSq = (candPos - targetPos).sqrMagnitude;
                // Distant (> 65m) reserve squads can only be re-tasked across the map if connected to the Radio Net
                if (dSq > 65f * 65f && !IsSquadConnectedToRadioNet(cand))
                    continue;

                // Strongly prefer pulling a close inner squad (or a squad from a stacked flag), while penalizing
                // yanking outer-screen / distant squads so outer flank fights stay anchored unless inner troops are gone.
                if (dSq <= 105f * 105f)
                    dSq *= 0.65f;
                else if (dSq > 125f * 125f)
                    dSq *= 2.25f;

                if (_squadBlackboards.TryGetValue(cand.Pointer, out SquadBlackboard candB) &&
                    candB.IsOuterScreenSquad &&
                    now < candB.OuterScreenUntil)
                {
                    dSq *= 2.25f;
                }

                if (cand.currentTask != null && sameTaskCount <= 1)
                {
                    dSq *= 4.0f;
                }

                if (urgentUndefendedRescue && IsSquadDugInFortifiedCover(cand))
                {
                    dSq *= 2.5f;
                }

                if (dSq < bestScore)
                {
                    bestScore = dSq;
                    bestSquad = cand;
                }
            }

            return bestSquad;
        }

        private static float GetObjectiveThreatPriorityScore(
            MissionObjective obj,
            string myFaction,
            List<KeyValuePair<string, Vector3>> leaderPositions)
        {
            if (obj == null)
                return float.MaxValue;

            float bestSq = GetClosestEnemyDistanceSqToPoint(obj.GetTaskPosition(), myFaction, leaderPositions);
            float captureUrgency = 0f;
            if (obj.missionTask != null)
            {
                try
                {
                    BattleData bd = _currentDirectorBattleData ?? BattleManager.GetCurrentBattleData();
                    if (AiCore.ClassifyMissionObjectiveForFaction(obj, myFaction, bd, out bool isHeld, out _, out float contestUrgency) &&
                        isHeld &&
                        contestUrgency > 0.05f)
                    {
                        captureUrgency = contestUrgency;
                    }
                }
                catch { }
            }

            if (_hasSortEnemyFrontRef)
            {
                float distFrontSq = (obj.GetTaskPosition() - _sortEnemyFrontRef).sqrMagnitude;
                return CommandAndHqPolicy.ComputeDefenderFrontlineExposureScore(distFrontSq, bestSq, captureUrgency, _sortFrontlineBias);
            }

            return CommandAndHqPolicy.ComputeDefenderFrontlineExposureScore(bestSq, bestSq, captureUrgency, 1.0f);
        }

        private static float GetClosestEnemyDistanceSqToPoint(
            Vector3 point,
            string myFaction,
            List<KeyValuePair<string, Vector3>> leaderPositions)
        {
            float bestSq = float.MaxValue;
            for (int i = 0; i < leaderPositions.Count; i++)
            {
                var kvp = leaderPositions[i];
                if (kvp.Key == myFaction)
                    continue;
                float dSq = (kvp.Value - point).sqrMagnitude;
                if (dSq < bestSq)
                    bestSq = dSq;
            }
            return bestSq;
        }

        private static MissionObjective GetClosestObjectiveToPosition(Vector3 pos, string faction, List<MissionObjective> list)
        {
            MissionObjective best = null;
            float bestSq = float.MaxValue;
            BattleData bd = _currentDirectorBattleData;
            for (int i = 0; i < list.Count; i++)
            {
                MissionObjective obj = list[i];
                float dSq = (obj.GetTaskPosition() - pos).sqrMagnitude;
                if (obj.missionTask != null)
                {
                    try
                    {
                        if (bd == null)
                            bd = BattleManager.GetCurrentBattleData();

                        if (AiCore.ClassifyMissionObjectiveForFaction(obj, faction, bd, out bool isHeld, out _, out float contestOrProgress))
                        {
                            if (contestOrProgress > 0.15f)
                            {
                                // Weight nearby partially captured/contested objectives higher so squads finish the cap or stop a back-cap
                                dSq *= Mathf.Lerp(0.85f, 0.35f, contestOrProgress);
                            }
                            else if (!isHeld)
                            {
                                // On Conquest opening/flips, slightly favor unclaimed neutral flags over fortified 99% enemy flags at comparable range
                                MissionObjectiveScripted sObj = obj.TryCast<MissionObjectiveScripted>();
                                if (sObj != null && string.IsNullOrEmpty(sObj.securedFaction) && obj.missionTask.GetTaskCompletationPercentage() < 0.05f)
                                {
                                    dSq *= 0.78f;
                                }
                            }
                        }
                    }
                    catch { }
                }
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    best = obj;
                }
            }
            return best;
        }

        public static int UnderwaterSpawnsRescuedCount { get; internal set; }
        private static int _spawnRescueScatterCounter;

        [HarmonyPatch(typeof(SpawnManager._SpawnAISquad_d__45), nameof(SpawnManager._SpawnAISquad_d__45.MoveNext))]
        public static class SpawnManager_SpawnAISquadMoveNext_Patch
        {
            public struct SpawnMoveNextProbeState
            {
                public bool IsStep0;
                public long StartStamp;
            }

            public static void Prefix(SpawnManager._SpawnAISquad_d__45 __instance, out SpawnMoveNextProbeState __state)
            {
                __state = new SpawnMoveNextProbeState
                {
                    IsStep0 = __instance != null &&
                              __instance.Pointer != IntPtr.Zero &&
                              __instance.__1__state == 0 &&
                              __instance.__8__1 == null,
                    StartStamp = HitchProfiler.BeginTopLevel()
                };
            }

            public static void Postfix(SpawnManager._SpawnAISquad_d__45 __instance, SpawnMoveNextProbeState __state)
            {
                try
                {
                    if (__state.IsStep0 &&
                        __instance != null &&
                        __instance.Pointer != IntPtr.Zero &&
                        __instance.__8__1 != null)
                    {
                        SpawnManager spawnedSm = __instance.__4__this;
                        if (spawnedSm != null && spawnedSm.Pointer != IntPtr.Zero)
                        {
                            var vSlots = spawnedSm.spawnOnVehicle;
                            HitchProfiler.RecordSquadSpawned(spawnedSm.squad_id, vSlots != null && vSlots.Length > 0);
                        }
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.VanSpawnSquad, __state.StartStamp);
                }
            }
        }

        // ============================================================================
        // VANILLA COASTAL, AMPHIBIOUS, UNDERGROUND & UNPARACHUTED SPAWN-DEATH FIX
        // Vanilla Soldier.FixedUpdate (y < -1.7f when injured) and Creature.UpdateGenericValues
        // (y < -2.5f on ALL maps, even with zero water!) call KillSynched() directly when
        // !IsOnVehicle() && OwnSyncher, bypassing SetInvincible(2f..10f). Meanwhile,
        // SpawnManager.GetSpawnPosition casts a short 6.7m downward ray (misses steep/mountain
        // slopes, underwater seabeds, or underground spawners), Steps 0..3 yields drop
        // pre-seated passengers, full-boat overflows dump unseated bots offshore, and unseated
        // airborne/CargoPlane-overflow spawns lack openParachuteHeight and fall to death.
        // ============================================================================
        private const float DryMapVoidFloorThresholdY = -2.35f;
        private const float DryMapAcceptMinY = -1.60f;
        private const float ShoreAcceptMinNormalY = 0.60f;
        private const float UnparachutedDropSnapMinAgl = 6.5f;
        private const float AirborneParachuteMinAgl = 45.0f;
        private static readonly float[] _shoreSearchRadii = { 8f, 18f, 32f, 50f, 75f, 105f, 145f, 195f };
        private static readonly int[] _shoreSearchAngleSteps = { 0, 1, -1, 2, -2, 3, -3, 4, -4, 5, -5, 6 };

        private static void GetSpawnFloorThresholds(out float floorMinY, out float acceptMinY)
        {
            if (AiCore.TryGetActiveWaterLevel(out float waterY))
            {
                // Preserve shallow surf down to ~1.30m (e.g. Omaha Beach dismounts & beachhead spawns)
                // while scaling with custom water levels and guarding Creature's global y < -2.5f kill plane.
                floorMinY = Mathf.Max(-2.30f, waterY - 1.30f);
                acceptMinY = Mathf.Max(-2.00f, waterY - 1.05f);
            }
            else
            {
                // Waterless map: never relocate dry trenches/craters above -2.35m; only catch
                // underground/void spawns approaching Creature.UpdateGenericValues (y < -2.5f).
                floorMinY = DryMapVoidFloorThresholdY;
                acceptMinY = DryMapAcceptMinY;
            }
        }

        private static float GetTerrainProbeTopY(float x, float z, float refY)
        {
            float terrY = ResourcesManager.GetTerrainAltitude(new Vector3(x, refY, z), 0f);
            return Mathf.Max(Mathf.Max(refY + 45f, terrY + 35f), 65f);
        }

        private static bool RaycastStaticEnvironmentDown(
            Vector3 origin,
            float maxDistance,
            int mask,
            out RaycastHit envHit)
        {
            Vector3 probe = origin;
            float remaining = maxDistance;
            for (int hop = 0; hop < 3 && remaining > 0.25f; hop++)
            {
                if (!Physics.Raycast(probe, Vector3.down, out envHit, remaining, mask, QueryTriggerInteraction.Ignore))
                {
                    envHit = default;
                    return false;
                }

                if (!AiCore.IsVehicleCollider(envHit.collider))
                    return true;

                float consumed = (probe.y - envHit.point.y) + 0.08f;
                remaining -= consumed;
                probe = new Vector3(origin.x, envHit.point.y - 0.08f, origin.z);
            }

            envHit = default;
            return false;
        }

        private static bool IsUnseatedSpawnGroundSafe(
            Vector3 pos,
            float floorMinY,
            out Vector3 safePos,
            out bool isHighAltitudeDrop)
        {
            safePos = pos;
            isHighAltitudeDrop = false;

            int mask = AiCore.GetSolidEnvironmentMask();
            Vector3 probeStart = new Vector3(pos.x, pos.y + 1.6f, pos.z);
            if (!RaycastStaticEnvironmentDown(probeStart, 600f, mask, out RaycastHit hit) ||
                hit.point.y < floorMinY)
            {
                return false;
            }

            float agl = pos.y - hit.point.y;
            if (agl >= AirborneParachuteMinAgl)
            {
                float terrAlt = ResourcesManager.GetTerrainAltitude(pos, 5f);
                if ((pos.y - terrAlt) > 24.0f)
                {
                    isHighAltitudeDrop = true;
                    return true;
                }
            }

            if (pos.y < floorMinY || agl >= UnparachutedDropSnapMinAgl)
            {
                Vector3 snapped = hit.point + Vector3.up * 0.14f;
                if (hit.normal.y >= ShoreAcceptMinNormalY &&
                    !Physics.CheckSphere(snapped + Vector3.up * 0.95f, 0.26f, mask, QueryTriggerInteraction.Ignore))
                {
                    safePos = snapped;
                    return true;
                }

                return false;
            }

            return true;
        }

        private static bool TrySampleWalkableDryGround(
            float x,
            float z,
            float probeTopY,
            float probeDist,
            float acceptMinY,
            int mask,
            out Vector3 groundPos)
        {
            if (RaycastStaticEnvironmentDown(new Vector3(x, probeTopY, z), probeDist, mask, out RaycastHit hit) &&
                hit.point.y >= acceptMinY &&
                hit.normal.y >= ShoreAcceptMinNormalY &&
                !Physics.CheckSphere(hit.point + Vector3.up * 1.0f, 0.28f, mask, QueryTriggerInteraction.Ignore))
            {
                groundPos = hit.point + Vector3.up * 0.14f;
                return true;
            }

            groundPos = default;
            return false;
        }

        private static Vector3 ApplySquadmateShoreScatter(Vector3 baseDryPos, float acceptMinY, int mask)
        {
            int idx = ++_spawnRescueScatterCounter;
            float angle = idx * 2.399963f;
            float radius = 1.35f + (idx % 4) * 0.85f;
            float sx = baseDryPos.x + Mathf.Cos(angle) * radius;
            float sz = baseDryPos.z + Mathf.Sin(angle) * radius;

            if (TrySampleWalkableDryGround(sx, sz, baseDryPos.y + 8.0f, 18.0f, acceptMinY, mask, out Vector3 scattered))
                return scattered;

            return baseDryPos;
        }

        private static float ComputePreferredLandwardAngleRad(Vector3 origin, string faction)
        {
            var spawns = SpawnManager.activeSpawns;
            if (spawns == null || spawns.Count == 0)
                return 0f;

            float bestFriendlyDistSq = float.MaxValue;
            Vector3 bestFriendlyPos = Vector3.zero;
            bool hasFriendly = false;

            float bestAnyDistSq = float.MaxValue;
            Vector3 bestAnyPos = Vector3.zero;
            bool hasAny = false;

            int count = spawns.Count;
            for (int i = 0; i < count; i++)
            {
                SpawnManager sm = spawns[i];
                if (sm == null || sm.Pointer == IntPtr.Zero || !sm.isActiveAndEnabled || sm.spawnType == SpawnType.None)
                    continue;

                Vector3 smPos = sm.transform.position;
                float dx = smPos.x - origin.x;
                float dz = smPos.z - origin.z;
                float dSq = dx * dx + dz * dz;
                if (dSq <= 36f)
                    continue;

                bool sameSide = string.IsNullOrEmpty(faction) || AiCore.AreSameSideFactions(faction, sm.GetFaction());
                if (sameSide && smPos.y >= -0.5f && dSq < bestFriendlyDistSq)
                {
                    bestFriendlyDistSq = dSq;
                    bestFriendlyPos = smPos;
                    hasFriendly = true;
                }
                else if (smPos.y >= 1.0f && dSq < bestAnyDistSq)
                {
                    bestAnyDistSq = dSq;
                    bestAnyPos = smPos;
                    hasAny = true;
                }
            }

            if (hasFriendly)
                return Mathf.Atan2(bestFriendlyPos.z - origin.z, bestFriendlyPos.x - origin.x);
            if (hasAny)
                return Mathf.Atan2(bestAnyPos.z - origin.z, bestAnyPos.x - origin.x);

            return 0f;
        }

        private static bool TryResolveSafeShoreOrLandSpawnPosition(
            Vector3 origin,
            string faction,
            bool isPlayer,
            float floorMinY,
            float acceptMinY,
            out Vector3 resolvedPos)
        {
            int mask = AiCore.GetSolidEnvironmentMask();
            Vector3 foundDryPos = default;
            bool found = false;

            // 1. Mountain-proof vertical re-probe at (origin.x, origin.z) to clear sunken coastal bunkers or steep hillsides
            float topY = GetTerrainProbeTopY(origin.x, origin.z, origin.y);
            float downDist = Mathf.Max(160f, (topY - floorMinY) + 35f);
            if (TrySampleWalkableDryGround(origin.x, origin.z, topY, downDist, acceptMinY, mask, out Vector3 verticalDry))
            {
                foundDryPos = verticalDry;
                found = true;
            }

            // 2. Landward-biased expanding radial shoreline/hillside search (8m..195m x 12 angles)
            if (!found)
            {
                float baseAngle = ComputePreferredLandwardAngleRad(origin, faction);
                const float angleStepRad = Mathf.PI / 6f;

                for (int rIdx = 0; rIdx < _shoreSearchRadii.Length && !found; rIdx++)
                {
                    float r = _shoreSearchRadii[rIdx];
                    for (int sIdx = 0; sIdx < _shoreSearchAngleSteps.Length; sIdx++)
                    {
                        float ang = baseAngle + _shoreSearchAngleSteps[sIdx] * angleStepRad;
                        float cx = origin.x + Mathf.Cos(ang) * r;
                        float cz = origin.z + Mathf.Sin(ang) * r;
                        float ringTopY = GetTerrainProbeTopY(cx, cz, origin.y);
                        float ringDownDist = Mathf.Max(160f, (ringTopY - floorMinY) + 35f);

                        if (TrySampleWalkableDryGround(cx, cz, ringTopY, ringDownDist, acceptMinY, mask, out Vector3 shoreHit))
                        {
                            foundDryPos = shoreHit;
                            found = true;
                            break;
                        }
                    }
                }
            }

            // 3. Fallback to nearest enabled dry friendly SpawnManager if far offshore (> 195m) or in sheer cliff void
            if (!found)
            {
                var spawns = SpawnManager.activeSpawns;
                if (spawns != null && spawns.Count > 0)
                {
                    float bestSmDistSq = float.MaxValue;
                    Vector3 bestSmPos = default;
                    int smCount = spawns.Count;

                    for (int i = 0; i < smCount; i++)
                    {
                        SpawnManager sm = spawns[i];
                        if (sm == null ||
                            sm.Pointer == IntPtr.Zero ||
                            !sm.isActiveAndEnabled ||
                            sm.spawnType == SpawnType.None ||
                            !sm.UserCanUseSpawner(isPlayer))
                        {
                            continue;
                        }

                        if (!string.IsNullOrEmpty(faction) && !AiCore.AreSameSideFactions(faction, sm.GetFaction()))
                            continue;

                        Vector3 smPos = sm.transform.position;
                        float dSq = (smPos - origin).sqrMagnitude;
                        if (dSq >= bestSmDistSq)
                            continue;

                        float smTopY = GetTerrainProbeTopY(smPos.x, smPos.z, smPos.y);
                        float smDownDist = Mathf.Max(160f, (smTopY - floorMinY) + 35f);
                        if (TrySampleWalkableDryGround(smPos.x, smPos.z, smTopY, smDownDist, acceptMinY, mask, out Vector3 smDry))
                        {
                            bestSmDistSq = dSq;
                            bestSmPos = smDry;
                            found = true;
                        }
                    }

                    if (found)
                        foundDryPos = bestSmPos;
                }
            }

            // 4. Last-resort fallback to nearest alive same-side ground squad on dry terrain
            if (!found)
            {
                AiCore.EnsureWorldSnapshot();
                var squads = AiCore.WorldSquads;
                int sqCount = AiCore.WorldSquadCount;
                float bestSqDistSq = float.MaxValue;
                Vector3 bestSqDry = default;

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.UnitCount <= 0 || sqSnap.RefOnPlane)
                        continue;

                    if (!string.IsNullOrEmpty(faction) && !AiCore.AreSameSideFactions(faction, sqSnap.Faction))
                        continue;

                    Vector3 sqPos = sqSnap.RefPos;
                    float dSq = (sqPos - origin).sqrMagnitude;
                    if (dSq >= bestSqDistSq)
                        continue;

                    float sqTopY = GetTerrainProbeTopY(sqPos.x, sqPos.z, sqPos.y);
                    float sqDownDist = Mathf.Max(160f, (sqTopY - floorMinY) + 35f);
                    if (TrySampleWalkableDryGround(sqPos.x, sqPos.z, sqTopY, sqDownDist, acceptMinY, mask, out Vector3 sqDry))
                    {
                        bestSqDistSq = dSq;
                        bestSqDry = sqDry;
                        found = true;
                    }
                }

                if (found)
                    foundDryPos = bestSqDry;
            }

            if (!found)
            {
                resolvedPos = origin;
                return false;
            }

            resolvedPos = ApplySquadmateShoreScatter(foundDryPos, acceptMinY, mask);
            return true;
        }

        private static void TeleportSpawnedSoldierSafely(Soldier soldier, Vector3 safePos)
        {
            soldier.TeleportTo(safePos);
            soldier.ResetGroundLeavePos();
            soldier.currentVelocity = Vector3.zero;
        }

        /// <summary>
        /// Prevents vanilla coastal/amphibious spawn-drowning, dry-map underground/void spawns below
        /// <c>y = -2.5f</c>, steep cliff-ray misses, and unparachuted high-altitude / <see cref="CargoPlane"/>
        /// overflow falls across all <see cref="SpawnManager._SpawnUnit_d__37"/> execution stages.
        /// </summary>
        [HarmonyPatch(typeof(SpawnManager._SpawnUnit_d__37), nameof(SpawnManager._SpawnUnit_d__37.MoveNext))]
        public static class SpawnManager_SpawnUnitMoveNext_Patch
        {
            public struct SpawnUnitGuardState
            {
                public int PrevState;
                public bool RescuedPreInstantiate;
            }

            public static void Prefix(SpawnManager._SpawnUnit_d__37 __instance, out SpawnUnitGuardState __state)
            {
                __state = default;
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    if (__instance.init_as_ai && Photon.Pun.PhotonNetwork.InRoom && !Photon.Pun.PhotonNetwork.IsMasterClient)
                        return;

                    int st = __instance.__1__state;
                    __state.PrevState = st;

                    Vehicle spawnVeh = __instance.spawnVehicle;
                    bool hasSpawnVeh = spawnVeh != null && spawnVeh.Pointer != IntPtr.Zero;
                    GetSpawnFloorThresholds(out float floorMinY, out float acceptMinY);

                    if (st == 0)
                    {
                        if (hasSpawnVeh)
                        {
                            Vector3 vPos = spawnVeh.transform.position;
                            if (__instance.position.y < floorMinY + 0.5f)
                                __instance.position = new Vector3(vPos.x, Mathf.Max(vPos.y + 2.2f, floorMinY + 2.8f), vPos.z);
                        }
                        else
                        {
                            Vector3 origPos = __instance.position;
                            if (IsUnseatedSpawnGroundSafe(origPos, floorMinY, out Vector3 snappedPos, out _))
                            {
                                if ((snappedPos - origPos).sqrMagnitude > 0.01f)
                                {
                                    __instance.position = snappedPos;
                                    if (origPos.y < floorMinY || (origPos.y - snappedPos.y) >= 18.0f)
                                    {
                                        __state.RescuedPreInstantiate = true;
                                        UnderwaterSpawnsRescuedCount++;

                                        if (VisionConfig.DebugLogging.Value)
                                        {
                                            AiCore.LogDebug(
                                                "SpawnRescue",
                                                $"Snapped unsafe spawn ({__instance.faction}) from {origPos} to {snappedPos}.",
                                                2.0f);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                if (TryResolveSafeShoreOrLandSpawnPosition(
                                        origPos,
                                        __instance.faction,
                                        !__instance.init_as_ai,
                                        floorMinY,
                                        acceptMinY,
                                        out Vector3 rescuedPos))
                                {
                                    __instance.position = rescuedPos;
                                    __state.RescuedPreInstantiate = true;
                                    UnderwaterSpawnsRescuedCount++;

                                    if (VisionConfig.DebugLogging.Value)
                                    {
                                        AiCore.LogDebug(
                                            "SpawnRescue",
                                            $"Relocated underwater/underground spawn ({__instance.faction}) from {origPos} to {rescuedPos}.",
                                            2.0f);
                                    }
                                }
                            }
                        }
                    }
                    else if (st >= 1 && st <= 4 && hasSpawnVeh)
                    {
                        Soldier stagingSol = __instance._s_5__3;
                        if (stagingSol != null &&
                            stagingSol.Pointer != IntPtr.Zero &&
                            AiCore.IsLocallyOwnedSoldier(stagingSol) &&
                            !stagingSol.IsOnVehicle() &&
                            stagingSol.transform.position.y < floorMinY + 0.65f)
                        {
                            Vector3 vPos = spawnVeh.transform.position;
                            Vector3 holdPos = new Vector3(vPos.x, Mathf.Max(vPos.y + 2.2f, floorMinY + 2.8f), vPos.z);
                            TeleportSpawnedSoldierSafely(stagingSol, holdPos);
                        }
                    }
                }
                catch { }
            }

            public static void Postfix(SpawnManager._SpawnUnit_d__37 __instance, bool __result, SpawnUnitGuardState __state)
            {
                if (__result || (__state.PrevState != 3 && __state.PrevState != 4))
                    return;

                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    if (__instance.init_as_ai && Photon.Pun.PhotonNetwork.InRoom && !Photon.Pun.PhotonNetwork.IsMasterClient)
                        return;

                    Soldier s = __instance._s_5__3;
                    if (s == null || s.Pointer == IntPtr.Zero || !AiCore.IsLocallyOwnedSoldier(s) || s.IsOnVehicle())
                        return;

                    GetSpawnFloorThresholds(out float floorMinY, out float acceptMinY);
                    Vector3 postPos = s.transform.position;
                    if (!IsUnseatedSpawnGroundSafe(postPos, floorMinY, out Vector3 postSnapped, out bool isHighAltDrop))
                    {
                        if (TryResolveSafeShoreOrLandSpawnPosition(
                                postPos,
                                __instance.faction,
                                !__instance.init_as_ai,
                                floorMinY,
                                acceptMinY,
                                out Vector3 rescuedPostPos))
                        {
                            TeleportSpawnedSoldierSafely(s, rescuedPostPos);
                            if (__instance.spawnVehicle != null)
                                s.dontLeaveVehicle = false;

                            SoldierAI ai = s.aiController;
                            if (ai != null)
                                ai.moveDirectlyToward_end = 0f;

                            if (!__state.RescuedPreInstantiate)
                                UnderwaterSpawnsRescuedCount++;

                            if (VisionConfig.DebugLogging.Value)
                            {
                                AiCore.LogDebug(
                                    "SpawnRescue",
                                    $"Rescued unseated post-spawn unit ({__instance.faction}) from {postPos} to {rescuedPostPos}.",
                                    2.0f);
                            }
                        }
                    }
                    else if (isHighAltDrop)
                    {
                        if (__instance.spawnVehicle != null)
                            s.dontLeaveVehicle = false;

                        if (!s.FallingWithParachute() && s.useParachuteHeight <= 0.01f)
                        {
                            float terrAlt = ResourcesManager.GetTerrainAltitude(postPos, 5f);
                            s.UseParachute(terrAlt + 450.0f);

                            if (!__state.RescuedPreInstantiate)
                                UnderwaterSpawnsRescuedCount++;

                            if (VisionConfig.DebugLogging.Value)
                            {
                                AiCore.LogDebug(
                                    "SpawnRescue",
                                    $"Armed parachute on high-altitude unseated spawn ({__instance.faction}) at {postPos} (openHeight={terrAlt + 450.0f:F1}).",
                                    2.0f);
                            }
                        }
                    }
                    else if ((postSnapped - postPos).sqrMagnitude > 0.01f)
                    {
                        TeleportSpawnedSoldierSafely(s, postSnapped);
                        if (__instance.spawnVehicle != null)
                            s.dontLeaveVehicle = false;

                        if ((postPos.y < floorMinY || (postPos.y - postSnapped.y) >= 18.0f) && !__state.RescuedPreInstantiate)
                            UnderwaterSpawnsRescuedCount++;
                    }
                }
                catch { }
            }
        }
    }
}
