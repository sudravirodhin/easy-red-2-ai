using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using BepInEx;
using UnityEngine;

namespace EasyRed2HumanAI
{
    internal enum BehaviorEventKind : byte
    {
        SessionStart = 0,
        Pulse = 1,
        BombDrop = 2,
        BombRefill = 3,
        TurretFire = 4,
        WeaponSwitch = 5,
        SoldierShot = 6,
        GrenadeThrow = 7,
        Melee = 8,
        Bandage = 9,
        Incapacitated = 10,
        SoldierKilled = 11,
        FriendlyFireHit = 12,
        VehicleDisabled = 13
    }

    /// <summary>
    /// Mode-agnostic passive A/B telemetry recorder writing paired Vanilla (F8 OFF) and Battle Hardened (F8 ON)
    /// gameplay metrics to <c>BepInEx/BehaviorAB.jsonl</c> on a dedicated background writer thread.
    /// Zero AI gameplay mutation: safe when <see cref="VisionConfig.EnableMod"/> is false.
    /// </summary>
    public static class BehaviorTelemetry
    {
        private const int RingCapacity = 4096;
        private const int RingMask = RingCapacity - 1;
        private const long MaxLogBytes = 25L * 1024L * 1024L;
        private const float PulseIntervalSeconds = 5.0f;
        private const float FastMobilitySampleIntervalSeconds = 1.0f;
        private const float StuckWindowSeconds = 10.0f;

        private struct BehaviorRecord
        {
            public BehaviorEventKind Kind;
            public int SessionId;
            public float ElapsedSec;
            public long UnixMs;

            // Session metadata
            public string Mode;
            public string Version;
            public string MapName;
            public string ModsCsv;
            public int Seed;
            public byte CleanStart;
            public string InvFaction;
            public string DefFaction;

            // Entity fields
            public int ActorId;
            public int TargetActorId;
            public string Side;
            public string OtherSide;
            public string TagA;
            public string TagB;
            public Vector3 Pos;
            public float FloatA;
            public float FloatB;
            public int IntA;
            public int IntB;
            public byte FlagA;
            public byte FlagB;
            public byte FlagC;

            // Periodic 5s pulse snapshot
            public int Phase;
            public int InvTickets;
            public int InvTicketsMax;
            public int ObjCount;
            public int ObjInvHeld;
            public int ObjDefHeld;
            public float ObjAvgProg;

            public int PlanesAlive;
            public int PlanesDive;
            public int PlanesDogfight;
            public int PlanesPatrol;
            public int PlanesBomberRun;
            public int PlanesRefill;
            public int PlanesStuckRefill;

            public int TanksAlive;
            public int TanksHasTgt;
            public int TanksMuted5s;
            public int TanksFrozenOffAngle;
            public int TanksMoving;
            public int AtkTanks;
            public int AtkTankFlips;
            public int AtkTankStopStarts;
            public float AtkTankApproachM;
            public int StalePhaseLocks;
            public int HfUnderFire;

            public int InfAlive;
            public int InfIncap;
            public int InfAt;
            public int InfAtHolding;
            public int InfStanding;
            public int InfCrouch;
            public int InfProne;
            public int InfInCover;
            public int InfStuck;
            public int InfHasTgt;
            public int AtkInfOpen;
            public int AtkInfOpenCp;
            public int DefInfAlive;
            public int DefInfInCover;
            public int DefInfMovingOut;
            public int DefCoverBreaks;
            public int DefSweepDetaches;
            public int DefCoverGoneEjects;
            public int DefCoverShelterEjects;
            public int DefSendCoversShuffles;
        }

        private struct BotTrackState
        {
            public Vector3 LastPos;
            public float LastMovedTime;
            public float LastShotRecordTime;
            public int LastAmmoCount;
            public float LastMeleeTime;
            public float LastBandageTime;
            public int LastDownState; // -1 unset, 0 up, 1 down
            public int LastSeenPulseId;
            public int DiagId;
            public string Side;
            public float SquadTaskRetiredSince;
            public bool HasPrevCoverState;
            public bool WasInCover;
            public IntPtr LastCoverDestPtr;
            public Vector3 LastCoverPos;
            public Vector3 LastFastPos;
            public bool HasLastFastPos;
        }

        private struct VehTrackState
        {
            public Vector3 LastPos;
            public float LastMovedTime;
            public float LastTurretFireTime;
            public float FirstTargetSeenTime;
            public bool HadTargetPrev;
            public int LastSeenPulseId;
            public int DiagId;
            public Vector3 LastSetDest;
            public Vector3 LastOrderPos;
            public bool HasLastDest;
            public bool WasMoving;
            public bool HasPrevMoveState;
            public float LastDistToObj;
            public bool HasLastDistToObj;
            public IntPtr LastTaskPtr;
            public float TaskRetiredSince;
            public int WindowDestFlips;
            public int WindowStopStarts;
            public float WindowApproachM;
        }

        private static readonly BehaviorRecord[] _ring = new BehaviorRecord[RingCapacity];
        private static int _ringHead;
        private static int _ringTail;
        private static int _ringCount;
        private static readonly object _queueLock = new object();
        private static readonly AutoResetEvent _wakeWriter = new AutoResetEvent(false);
        private static Thread _writerThread;
        private static volatile bool _writerRunning;

        private static readonly Dictionary<IntPtr, BotTrackState> _botTrackers = new Dictionary<IntPtr, BotTrackState>(256);
        private static readonly Dictionary<IntPtr, VehTrackState> _vehTrackers = new Dictionary<IntPtr, VehTrackState>(64);
        private static readonly HashSet<IntPtr> _disabledVehiclePtrs = new HashSet<IntPtr>(64);
        private static readonly HashSet<IntPtr> _killedSoldierPtrs = new HashSet<IntPtr>(256);
        private static readonly List<MissionObjective> _objScratch = new List<MissionObjective>(16);
        private static readonly List<IntPtr> _pruneBuffer = new List<IntPtr>(64);

        private static volatile bool _enabled;
        private static bool _sessionStarted;
        private static bool _toggledMidSession;
        private static bool _cleanStart;
        private static int _sessionSeq;
        private static float _sessionStartBattleTime;
        private static float _nextPulseTime;
        private static float _nextFastMobilitySampleTime;
        private static int _pulseSeq;
        private static int _appliedSeed;

        // HUD live counters for current active session segment
        private static int _hudBombs;
        private static int _hudTankShots;
        private static int _hudAtSwaps;

        // 5s pulse window & session-cumulative defender cover-integrity counters
        private static int _winDefCoverBreaks;
        private static int _winDefSweepDetaches;
        private static int _winDefCoverGoneEjects;
        private static int _winDefCoverShelterEjects;
        private static int _winDefSendCoversShuffles;
        private static int _sessPulseCount;
        private static int _sessDefInfSamples;
        private static int _sessDefInfInCoverSamples;
        private static int _sessDefInfMovingOutSamples;
        private static int _sessDefCoverBreaks;
        private static int _sessDefSweepDetaches;
        private static int _sessDefCoverGoneEjects;
        private static int _sessDefCoverShelterEjects;
        private static int _sessDefSendCoversShuffles;
        private static bool _sessDefChurnRedFlagEmitted;

        public static bool IsEnabled
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _enabled;
        }

        public static void RefreshConfigState()
        {
            bool want = VisionConfig.EnableBehaviorTelemetry != null && VisionConfig.EnableBehaviorTelemetry.Value;
            bool wasEnabled = _enabled;
            _enabled = want;

            if (want)
            {
                EnsureWriterThreadRunning();
                if (!wasEnabled && !_sessionStarted)
                {
                    BattleData bd = TryGetBattleDataSafe();
                    if (bd != null)
                        BeginNewSession(AiCore.FastTime, bd, cleanStart: false);
                }
            }
            else if (wasEnabled)
            {
                _wakeWriter.Set();
            }
        }

        public static void NotifyModToggled()
        {
            RefreshConfigState();
            if (!_enabled)
                return;

            BattleData bd = TryGetBattleDataSafe();
            if (bd == null)
                return;

            float now = AiCore.FastTime;
            if (_sessionStarted)
                EmitPulseInternal(now, bd);

            _toggledMidSession = true;
            BeginNewSession(now, bd, cleanStart: false);
        }

        public static void OnSceneRestart()
        {
            _botTrackers.Clear();
            _vehTrackers.Clear();
            _disabledVehiclePtrs.Clear();
            _killedSoldierPtrs.Clear();
            _objScratch.Clear();
            _pruneBuffer.Clear();

            _sessionStarted = false;
            _toggledMidSession = false;
            _cleanStart = false;
            _sessionStartBattleTime = 0f;
            _nextPulseTime = 0f;
            _nextFastMobilitySampleTime = 0f;
            _pulseSeq = 0;
            _appliedSeed = 0;
            _hudBombs = 0;
            _hudTankShots = 0;
            _hudAtSwaps = 0;
            ResetDefenderCoverCounters();

            RefreshConfigState();
            if (_enabled && VisionConfig.BehaviorTelemetrySeed != null && VisionConfig.BehaviorTelemetrySeed.Value > 0)
            {
                int seed = VisionConfig.BehaviorTelemetrySeed.Value;
                _appliedSeed = seed;
                try { UnityEngine.Random.InitState(seed); } catch { }
            }
        }

        public static bool TryGetHudBadgeSnapshot(
            out bool isBh,
            out float elapsedSec,
            out bool cleanStart,
            out int bombs,
            out int tankShots,
            out int atSwaps,
            out int seed)
        {
            isBh = VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value;
            cleanStart = _cleanStart;
            bombs = _hudBombs;
            tankShots = _hudTankShots;
            atSwaps = _hudAtSwaps;
            seed = _appliedSeed > 0 ? _appliedSeed : (VisionConfig.BehaviorTelemetrySeed != null ? VisionConfig.BehaviorTelemetrySeed.Value : 0);

            if (!_enabled || !_sessionStarted)
            {
                elapsedSec = 0f;
                return _enabled;
            }

            elapsedSec = Mathf.Max(0f, AiCore.FastTime - _sessionStartBattleTime);
            return true;
        }

        public static void TickPeriodicPulse(float now)
        {
            if (!_enabled)
                return;

            BattleData bd = TryGetBattleDataSafe();
            if (bd == null)
                return;

            if (!_sessionStarted)
            {
                bool clean = AiCore.FastTimeSinceLevelLoad <= 12.0f && !_toggledMidSession;
                BeginNewSession(now, bd, clean);
            }

            if (now >= _nextFastMobilitySampleTime || now < _nextFastMobilitySampleTime - 15.0f)
            {
                _nextFastMobilitySampleTime = now + FastMobilitySampleIntervalSeconds;
                TickFastMobilitySample(now, bd);
            }

            if (now >= _nextPulseTime || now < _nextPulseTime - 15.0f)
            {
                _nextPulseTime = now + PulseIntervalSeconds;
                EmitPulseInternal(now, bd);
            }
        }

        private static void TickFastMobilitySample(float now, BattleData bd)
        {
            if (!_enabled || bd == null)
                return;

            try
            {
                var allVeh = Vehicle.allVehicles;
                if (allVeh == null)
                    return;

                int vCount = allVeh.Count;
                for (int i = 0; i < vCount; i++)
                {
                    Vehicle v = allVeh[i];
                    if (v == null || v.Pointer == IntPtr.Zero || v.IsDisabled())
                        continue;
                    if (v.IsAirVehicle() || v.IsStatic() || !v.CanFight() || AiCore.IsAnyHumanPlayerInsideVehicle(v))
                        continue;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
                    float armorMm = VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(v, vh);
                    bool isArmor = (vh != null && vh.IsTank) || armorMm >= 15.0f;
                    if (!isArmor)
                        continue;

                    Turret mt = v.GetMainTurret(false);
                    if (mt == null || mt.Pointer == IntPtr.Zero)
                        continue;
                    Soldier gunner = mt.GetSittedUnit(v);
                    if (gunner == null || gunner.Pointer == IntPtr.Zero || !gunner.IsAlive || !gunner.IsAI())
                        continue;

                    AIVehicle aiVeh = GetAiVehCached(v, vh);
                    if (aiVeh == null || aiVeh.Pointer == IntPtr.Zero)
                        continue;

                    string fac = AiCore.GetCachedFaction(gunner);
                    if (string.IsNullOrEmpty(fac))
                        fac = v.GetVehicleFaction();
                    bool isInvader = !string.IsNullOrEmpty(fac) && bd.IsInvaderFaction(fac);

                    Squad sq = aiVeh.squadInside;
                    SquadTask curTask = (sq != null && sq.Pointer != IntPtr.Zero) ? sq.currentTask : null;
                    IntPtr curTaskPtr = (curTask != null && curTask.Pointer != IntPtr.Zero) ? curTask.Pointer : IntPtr.Zero;

                    IntPtr vPtr = v.Pointer;
                    _vehTrackers.TryGetValue(vPtr, out VehTrackState vt);

                    MissionTask curMt = curTaskPtr != IntPtr.Zero ? curTask.TryCast<MissionTask>() : null;
                    if (curMt != null && curMt.Pointer != IntPtr.Zero && !curMt.IsTaskEnabled())
                    {
                        if (vt.TaskRetiredSince <= 0f)
                            vt.TaskRetiredSince = now;
                    }
                    else
                    {
                        vt.TaskRetiredSince = 0f;
                    }

                    Vector3 vPos = (vh != null && vh.Tr != null) ? vh.Tr.position : v.transform.position;
                    float speed = v.GetCurrentSpeed();
                    Vector3 curSetDest = aiVeh.setVehicleDestination;
                    Vector3 curOrderPos = (sq != null && sq.Pointer != IntPtr.Zero) ? sq.moveOrderPosition : Vector3.zero;

                    if (isInvader && curTaskPtr != IntPtr.Zero)
                    {
                        Vector3 taskDest = curTask.GetTaskDestination();
                        float curDist = Vector3.Distance(vPos, taskDest);
                        float objRad = Mathf.Clamp(curTask.GetTaskAreaRadius(), 14f, 45f);

                        if (vt.HasLastDest && vt.LastTaskPtr == curTaskPtr)
                        {
                            bool setDestFlipped = vt.LastSetDest.sqrMagnitude > 1.0f && curSetDest.sqrMagnitude > 1.0f &&
                                                  Vector3.Distance(curSetDest, vt.LastSetDest) > 18.0f;
                            bool orderPosFlipped = sq != null && sq.Pointer != IntPtr.Zero && sq.order != Order.follow &&
                                                   vt.LastOrderPos.sqrMagnitude > 1.0f && curOrderPos.sqrMagnitude > 1.0f &&
                                                   Vector3.Distance(curOrderPos, vt.LastOrderPos) > 18.0f;
                            if (setDestFlipped || orderPosFlipped)
                                vt.WindowDestFlips++;

                            if (vt.HasLastDistToObj && curDist > objRad + 15.0f)
                                vt.WindowApproachM += Mathf.Clamp(vt.LastDistToObj - curDist, -40f, 40f);
                        }

                        if (!aiVeh.hasEnemyTank)
                        {
                            bool curMoving = speed >= 1.5f;
                            bool curStopped = speed <= 0.5f;
                            if (vt.HasPrevMoveState)
                            {
                                if ((vt.WasMoving && curStopped) || (!vt.WasMoving && curMoving))
                                {
                                    vt.WindowStopStarts++;
                                    vt.WasMoving = curMoving;
                                }
                            }
                            else if (curMoving || curStopped)
                            {
                                vt.WasMoving = curMoving;
                                vt.HasPrevMoveState = true;
                            }
                        }

                        vt.LastDistToObj = curDist;
                        vt.HasLastDistToObj = true;
                    }
                    else
                    {
                        vt.HasLastDistToObj = false;
                    }

                    vt.LastSetDest = curSetDest;
                    vt.LastOrderPos = curOrderPos;
                    vt.HasLastDest = true;
                    vt.LastTaskPtr = curTaskPtr;
                    _vehTrackers[vPtr] = vt;
                }
            }
            catch { }

            // 1Hz defender cover-break transition sampling (uniform in both Vanilla & BH)
            try
            {
                var allSquads = Squad.AllSquads;
                if (allSquads == null || allSquads.Count == 0)
                    return;

                foreach (var sqKvp in allSquads)
                {
                    Squad sq = sqKvp.Value;
                    if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null)
                        continue;

                    var units = sq.units;
                    int uCount = units.Count;
                    if (uCount <= 0)
                        continue;

                    bool sqFacResolved = false;
                    bool sqIsDefender = false;
                    for (int uIdx = 0; uIdx < uCount; uIdx++)
                    {
                        Soldier u = units[uIdx];
                        if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || u.IsDead || !u.IsAI() || AiCore.IsAnyHumanPlayerSoldier(u))
                            continue;
                        if (u.IsOnVehicle() || u.HasSurrended() || u.IsInjured)
                            continue;

                        if (!sqFacResolved)
                        {
                            string uFac = AiCore.GetCachedFaction(u);
                            sqIsDefender = !string.IsNullOrEmpty(uFac) && bd.IsDefenderFaction(uFac);
                            sqFacResolved = true;
                            if (!sqIsDefender)
                                break;
                        }

                        bool inCover = u.IsOnCover();
                        Vector3 uPos = u.transform.position;
                        AiDestination td = u.targetDestination;
                        IntPtr curDestPtr = (!ReferenceEquals(td, null) && td != null) ? td.Pointer : IntPtr.Zero;
                        IntPtr uPtr = u.Pointer;
                        _botTrackers.TryGetValue(uPtr, out BotTrackState bt);
                        if (bt.HasPrevCoverState && bt.WasInCover && !inCover)
                        {
                            // Ignore brief 1-tick IsOnCover() peek/lean flickers while still assigned to the exact same CombatCover within 3m.
                            bool sameCoverPeek = bt.LastCoverDestPtr != IntPtr.Zero &&
                                                 curDestPtr == bt.LastCoverDestPtr &&
                                                 (uPos - bt.LastCoverPos).sqrMagnitude <= 3.0f * 3.0f;
                            if (!sameCoverPeek)
                                _winDefCoverBreaks++;
                        }
                        if (inCover)
                        {
                            bt.LastCoverDestPtr = curDestPtr;
                            bt.LastCoverPos = uPos;
                        }
                        else if (curDestPtr != bt.LastCoverDestPtr)
                        {
                            bt.LastCoverDestPtr = IntPtr.Zero;
                        }
                        bt.WasInCover = inCover;
                        bt.HasPrevCoverState = true;
                        bt.LastFastPos = uPos;
                        bt.HasLastFastPos = true;
                        _botTrackers[uPtr] = bt;
                    }
                }
            }
            catch { }
        }

        private static void ResetDefenderCoverCounters()
        {
            _winDefCoverBreaks = 0;
            _winDefSweepDetaches = 0;
            _winDefCoverGoneEjects = 0;
            _winDefCoverShelterEjects = 0;
            _winDefSendCoversShuffles = 0;
            _sessPulseCount = 0;
            _sessDefInfSamples = 0;
            _sessDefInfInCoverSamples = 0;
            _sessDefInfMovingOutSamples = 0;
            _sessDefCoverBreaks = 0;
            _sessDefSweepDetaches = 0;
            _sessDefCoverGoneEjects = 0;
            _sessDefCoverShelterEjects = 0;
            _sessDefSendCoversShuffles = 0;
            _sessDefChurnRedFlagEmitted = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsDefenderSoldierSafe(Soldier s)
        {
            if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return false;
            BattleData bd = TryGetBattleDataSafe();
            if (bd == null)
                return false;
            string fac = AiCore.GetCachedFaction(s);
            return !string.IsNullOrEmpty(fac) && bd.IsDefenderFaction(fac);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordDefenderSweepDetach(Soldier s)
        {
            if (!_enabled || !IsDefenderSoldierSafe(s))
                return;
            _winDefSweepDetaches++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordDefenderCoverGoneEject(Soldier s, bool shelterCheckOnly)
        {
            if (!_enabled || !IsDefenderSoldierSafe(s))
                return;
            _winDefCoverGoneEjects++;
            if (shelterCheckOnly)
                _winDefCoverShelterEjects++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordDefenderSendCoversShuffle(Squad sq)
        {
            if (!_enabled || ReferenceEquals(sq, null) || sq == null || sq.Pointer == IntPtr.Zero)
                return;
            try
            {
                Soldier ldr = sq.Leader;
                if (IsDefenderSoldierSafe(ldr))
                    _winDefSendCoversShuffles++;
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordBombDrop(VehiclePlane vp, int bombsLeftAfter)
        {
            if (!_enabled || ReferenceEquals(vp, null) || vp == null || vp.Pointer == IntPtr.Zero)
                return;

            try
            {
                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                bool isHuman = AiCore.IsAnyHumanPlayerInsideVehicle(vp);
                if (isHuman)
                    return;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(vp);
                AIPlane aiPlane = GetAiPlaneCached(vp, vh);
                string planeState = (aiPlane != null && aiPlane.Pointer != IntPtr.Zero) ? aiPlane.planeState.ToString() : "Unknown";
                bool hasTgt = aiPlane != null && aiPlane.Pointer != IntPtr.Zero && aiPlane.targetToAttack != null;
                string vehFac = vp.GetVehicleFaction();
                string side = ResolveSideTag(vehFac, bd);
                Vector3 pos = (vh != null && vh.Tr != null) ? vh.Tr.position : vp.transform.position;

                _hudBombs++;

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.BombDrop,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = vh != null ? (vh.Ptr.GetHashCode() & 0x7FFFFFFF) : (vp.Pointer.GetHashCode() & 0x7FFFFFFF),
                    Side = side,
                    TagA = SafeShortName(vp.name),
                    TagB = planeState,
                    Pos = pos,
                    IntA = bombsLeftAfter,
                    FlagA = hasTgt ? (byte)1 : (byte)0
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordBombRefill(VehiclePlane vp, int refilledCount, int bombsLeftAfter)
        {
            if (!_enabled || refilledCount <= 0 || ReferenceEquals(vp, null) || vp == null || vp.Pointer == IntPtr.Zero)
                return;

            try
            {
                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;
                if (AiCore.IsAnyHumanPlayerInsideVehicle(vp))
                    return;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(vp);
                AIPlane aiPlane = GetAiPlaneCached(vp, vh);
                string planeState = (aiPlane != null && aiPlane.Pointer != IntPtr.Zero) ? aiPlane.planeState.ToString() : "Unknown";
                string side = ResolveSideTag(vp.GetVehicleFaction(), bd);

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.BombRefill,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = vp.Pointer.GetHashCode() & 0x7FFFFFFF,
                    Side = side,
                    TagA = SafeShortName(vp.name),
                    TagB = planeState,
                    IntA = refilledCount,
                    IntB = bombsLeftAfter
                });
            }
            catch { }
        }

        public static void RecordTurretFire(TurretGun tg, Vehicle rootVeh, Soldier gunner, bool blockedByBhFf)
        {
            if (!_enabled || ReferenceEquals(tg, null) || tg == null || tg.Pointer == IntPtr.Zero)
                return;

            try
            {
                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                if (rootVeh == null || rootVeh.Pointer == IntPtr.Zero)
                    rootVeh = AiCore.GetCachedTurretVehicle(tg);
                if (gunner != null && gunner.Pointer != IntPtr.Zero && AiCore.IsAnyHumanPlayerSoldier(gunner))
                    return;
                if (gunner == null && rootVeh != null && AiCore.IsAnyHumanPlayerInsideVehicle(rootVeh))
                    return;

                float now = AiCore.FastTime;
                AiCore.VehicleFastHandles vh = rootVeh != null ? AiCore.GetOrCreateVehicleHandles(rootVeh) : null;
                string vehKind = ClassifyVehicleKind(rootVeh, vh);
                string fac = (gunner != null && gunner.Pointer != IntPtr.Zero)
                    ? AiCore.GetCachedFaction(gunner)
                    : (rootVeh != null ? rootVeh.GetVehicleFaction() : string.Empty);
                string side = ResolveSideTag(fac, bd);

                // Read selected weapon ammo directly (never TurretGun.GetCaliber() which reads weapons[0].ammos[0])
                TurretWeapon selW = tg.selectedWeapon;
                BulletData bullet = selW != null ? (selW.GetBulletDataFor(tg.selectedAmmo_id) ?? selW.BulletData) : null;
                float caliber = bullet != null ? bullet.caliber : 0f;
                bool isHe = bullet != null && (bullet.IsHe() || bullet.IsFlak());
                bool isAp = !isHe && bullet != null && bullet.IsAp() && caliber >= 19.5f;
                bool isMg = !isHe && !isAp && caliber > 0f;

                float tgtDist = -1f;
                byte tgtIsArmor = 0;
                TurretAI tai = tg.GetTurretAI();
                Spottable tgt = tai != null ? tai.CurrentVisibleTarget : null;
                if (!ReferenceEquals(tgt, null) && tgt.Pointer != IntPtr.Zero)
                {
                    Vector3 vPos = rootVeh != null ? rootVeh.transform.position : tg.transform.position;
                    tgtDist = Vector3.Distance(vPos, tgt.GetPosition());
                    if (AiCore.TryResolveSpottableByPtr(tgt.Pointer, out _, out AiCore.VehicleFastHandles tgtVh, out _) &&
                        tgtVh != null && tgtVh.Ref != null &&
                        (tgtVh.IsTank || VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(tgtVh.Ref, tgtVh) >= 12f))
                    {
                        tgtIsArmor = 1;
                    }
                }

                if (!blockedByBhFf && rootVeh != null && rootVeh.Pointer != IntPtr.Zero)
                {
                    IntPtr vPtr = rootVeh.Pointer;
                    _vehTrackers.TryGetValue(vPtr, out VehTrackState vt);
                    vt.LastTurretFireTime = now;
                    vt.DiagId = vPtr.GetHashCode() & 0x7FFFFFFF;
                    _vehTrackers[vPtr] = vt;

                    if (vehKind == "tank" || vehKind == "apc")
                        _hudTankShots++;
                }

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.TurretFire,
                    SessionId = _sessionSeq,
                    ElapsedSec = now - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = rootVeh != null ? (rootVeh.Pointer.GetHashCode() & 0x7FFFFFFF) : (tg.Pointer.GetHashCode() & 0x7FFFFFFF),
                    Side = side,
                    TagA = vehKind,
                    TagB = rootVeh != null ? SafeShortName(rootVeh.name) : "Turret",
                    FloatA = caliber,
                    FloatB = tgtDist,
                    FlagA = (byte)(isHe ? 1 : (isAp ? 2 : (isMg ? 3 : 0))), // 1=HE,2=AP,3=MG
                    FlagB = blockedByBhFf ? (byte)1 : (byte)0,
                    FlagC = tgtIsArmor
                });
            }
            catch { }
        }

        internal static void RecordTurretPreemptFfBlock(Turret turret, Soldier gunner)
        {
            if (!_enabled || ReferenceEquals(turret, null) || turret == null || turret.Pointer == IntPtr.Zero)
                return;

            try
            {
                Vehicle rootVeh = AiCore.GetCachedTurretVehicle(turret);
                float now = AiCore.FastTime;
                if (rootVeh != null && rootVeh.Pointer != IntPtr.Zero)
                {
                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(rootVeh);
                    if (vh != null)
                    {
                        if (now < vh.NextTelemetryFfBlockTime)
                            return;
                        vh.NextTelemetryFfBlockTime = now + 1.0f;
                    }
                }

                TurretGun tg = AiCore.IsTurretGunPtr(turret.Pointer)
                    ? Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<TurretGun>(turret.Pointer)
                    : turret.TryCast<TurretGun>();
                if (tg != null && tg.Pointer != IntPtr.Zero)
                    RecordTurretFire(tg, rootVeh, gunner, blockedByBhFf: true);
            }
            catch { }
        }

        public static void FlushForShutdown()
        {
            if (!_enabled)
                return;

            try
            {
                if (_sessionStarted)
                {
                    BattleData bd = TryGetBattleDataSafe();
                    if (bd != null)
                        EmitPulseInternal(AiCore.FastTime, bd);
                }
                _wakeWriter.Set();

                for (int i = 0; i < 14; i++)
                {
                    int rem;
                    lock (_queueLock) { rem = _ringCount; }
                    if (rem <= 0)
                        break;
                    Thread.Sleep(25);
                }
                Thread.Sleep(40);
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordWeaponSwitch(Soldier s, bool fromAt, int toSlot)
        {
            if (!_enabled || ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!s.IsAI() || AiCore.IsAnyHumanPlayerSoldier(s))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                GenericGun toGun = s.GetHeldGun(toSlot);
                bool toAt = toGun != null && toGun.Pointer != IntPtr.Zero && toGun.IsAtWeapon();
                if (fromAt || toAt)
                    _hudAtSwaps++;

                float tgtDist = -1f;
                byte tgtArmor = 0;
                SoldierAI ai = s.aiController;
                if (ai != null && ai.Pointer != IntPtr.Zero)
                {
                    IntPtr visPtr = AiCore.GetRawVisibleTargetPtr(ai);
                    if (visPtr != IntPtr.Zero)
                    {
                        tgtDist = ai.distFromTarget;
                        if (AiCore.TryResolveSpottableByPtr(visPtr, out _, out AiCore.VehicleFastHandles tVh, out _) &&
                            tVh != null && tVh.Ref != null &&
                            (tVh.IsTank || VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(tVh.Ref, tVh) >= 12f))
                        {
                            tgtArmor = 1;
                        }
                    }
                }

                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
                string side = ResolveSideTag(AiCore.GetCachedFaction(s), bd);
                string gunName = (toGun != null && toGun.Pointer != IntPtr.Zero) ? SafeShortName(toGun.name) : "NonGun";

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.WeaponSwitch,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = h != null ? h.DiagId : (s.Pointer.GetHashCode() & 0x7FFFFFFF),
                    Side = side,
                    TagA = gunName,
                    IntA = toSlot,
                    FloatA = tgtDist,
                    FlagA = fromAt ? (byte)1 : (byte)0,
                    FlagB = toAt ? (byte)1 : (byte)0,
                    FlagC = tgtArmor
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordSoldierShot(Soldier s)
        {
            if (!_enabled || ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!s.IsAI() || AiCore.IsAnyHumanPlayerSoldier(s))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                GenericGun gun = s.GetHeldGun(0);
                if (gun == null || gun.Pointer == IntPtr.Zero)
                    return;

                bool isAt = gun.IsAtWeapon();
                int curAmmo = gun.GetCurrentAmmoCount() + gun.GetCurrentChamberedAmmoCount();
                float now = AiCore.FastTime;
                IntPtr ptr = s.Pointer;
                _botTrackers.TryGetValue(ptr, out BotTrackState bt);

                int rounds = 1;
                bool ammoDropped = bt.LastAmmoCount > curAmmo && (bt.LastAmmoCount - curAmmo) <= 20;
                if (ammoDropped)
                    rounds = bt.LastAmmoCount - curAmmo;

                bt.LastAmmoCount = curAmmo;
                if (!isAt && !ammoDropped && bt.LastShotRecordTime > 0f && now - bt.LastShotRecordTime < 0.30f)
                {
                    _botTrackers[ptr] = bt;
                    return;
                }

                bt.LastShotRecordTime = now;
                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
                bt.DiagId = h != null ? h.DiagId : (ptr.GetHashCode() & 0x7FFFFFFF);
                string side = ResolveSideTag(AiCore.GetCachedFaction(s), bd);
                bt.Side = side;
                _botTrackers[ptr] = bt;

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.SoldierShot,
                    SessionId = _sessionSeq,
                    ElapsedSec = now - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = bt.DiagId,
                    Side = side,
                    TagA = SafeShortName(gun.name),
                    IntA = rounds,
                    FlagA = isAt ? (byte)1 : (byte)0
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordGrenadeThrow(Soldier s, VirtualItem item, Spottable target)
        {
            if (!_enabled || ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!s.IsAI() || AiCore.IsAnyHumanPlayerSoldier(s))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                string gtype = "frag";
                string itemName = item != null ? (item.item_id ?? "grenade") : "grenade";
                if (item != null)
                {
                    if (AiCore.IsNonLethalSmokeItem(item))
                        gtype = "smoke";
                    else if (AiCore.TryGetThrowablePrefabInfo(item, out AiCore.ThrowablePrefabInfo info))
                    {
                        if (info.IsPressureMine) gtype = "mine";
                        else if (info.IsSatchelOrHeavyDemo) gtype = "at_demo";
                    }
                }

                byte tgtArmor = 0;
                if (!ReferenceEquals(target, null) && target.Pointer != IntPtr.Zero &&
                    AiCore.TryResolveSpottableByPtr(target.Pointer, out _, out AiCore.VehicleFastHandles tVh, out _) &&
                    tVh != null && tVh.Ref != null &&
                    (tVh.IsTank || VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(tVh.Ref, tVh) >= 12f))
                {
                    tgtArmor = 1;
                }

                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.GrenadeThrow,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = h != null ? h.DiagId : (s.Pointer.GetHashCode() & 0x7FFFFFFF),
                    Side = ResolveSideTag(AiCore.GetCachedFaction(s), bd),
                    TagA = gtype,
                    TagB = itemName,
                    FlagA = tgtArmor
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordMelee(Soldier s)
        {
            if (!_enabled || ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!s.IsAI() || AiCore.IsAnyHumanPlayerSoldier(s))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                float now = AiCore.FastTime;
                IntPtr ptr = s.Pointer;
                _botTrackers.TryGetValue(ptr, out BotTrackState bt);
                if (bt.LastMeleeTime > 0f && now - bt.LastMeleeTime < 0.75f)
                    return;
                bt.LastMeleeTime = now;
                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
                bt.DiagId = h != null ? h.DiagId : (ptr.GetHashCode() & 0x7FFFFFFF);
                _botTrackers[ptr] = bt;

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.Melee,
                    SessionId = _sessionSeq,
                    ElapsedSec = now - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = bt.DiagId,
                    Side = ResolveSideTag(AiCore.GetCachedFaction(s), bd)
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordBandage(Soldier s, bool isSelf)
        {
            if (!_enabled || ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!s.IsAI() || AiCore.IsAnyHumanPlayerSoldier(s))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                float now = AiCore.FastTime;
                IntPtr ptr = s.Pointer;
                _botTrackers.TryGetValue(ptr, out BotTrackState bt);
                if (bt.LastBandageTime > 0f && now - bt.LastBandageTime < 1.50f)
                    return;
                bt.LastBandageTime = now;
                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
                bt.DiagId = h != null ? h.DiagId : (ptr.GetHashCode() & 0x7FFFFFFF);
                _botTrackers[ptr] = bt;

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.Bandage,
                    SessionId = _sessionSeq,
                    ElapsedSec = now - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = bt.DiagId,
                    Side = ResolveSideTag(AiCore.GetCachedFaction(s), bd),
                    FlagA = isSelf ? (byte)1 : (byte)0
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordIncapacitatedChange(Soldier s, bool isDown)
        {
            if (!_enabled || ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!s.IsAI() || AiCore.IsAnyHumanPlayerSoldier(s))
                    return;

                if (!isDown && (!s.IsAlive || s.IsDead))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                IntPtr ptr = s.Pointer;
                _botTrackers.TryGetValue(ptr, out BotTrackState bt);
                int desired = isDown ? 1 : 0;
                if (bt.LastDownState == desired)
                    return;
                bt.LastDownState = desired;
                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
                bt.DiagId = h != null ? h.DiagId : (ptr.GetHashCode() & 0x7FFFFFFF);
                _botTrackers[ptr] = bt;

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.Incapacitated,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = bt.DiagId,
                    Side = ResolveSideTag(AiCore.GetCachedFaction(s), bd),
                    FlagA = isDown ? (byte)1 : (byte)0
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordSoldierKilled(Soldier victim, IntPtr attackerPtr)
        {
            if (!_enabled || ReferenceEquals(victim, null) || victim == null || victim.Pointer == IntPtr.Zero)
                return;

            try
            {
                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                IntPtr vPtr = victim.Pointer;
                if (!_killedSoldierPtrs.Add(vPtr))
                    return;

                string vFac = AiCore.GetCachedFaction(victim);
                string vSide = ResolveSideTag(vFac, bd);
                bool inVeh = victim.IsOnVehicle();
                bool isAtVictim = victim.isAtUnit;

                int killerId = 0;
                string kSide = string.Empty;
                byte isFf = 0;
                if (attackerPtr != IntPtr.Zero && attackerPtr != new IntPtr(-1))
                {
                    if (AiCore.TryResolveSpottableByPtr(attackerPtr, out AiCore.SoldierFastHandles kH, out _, out _) && kH != null && kH.Ref != null)
                    {
                        killerId = kH.DiagId;
                        string kFac = AiCore.GetCachedFaction(kH, AiCore.FastTime);
                        kSide = ResolveSideTag(kFac, bd);
                        if (attackerPtr != vPtr && AiCore.AreSameSideFactions(vFac, kFac))
                            isFf = 1;
                    }
                    else
                    {
                        killerId = attackerPtr.GetHashCode() & 0x7FFFFFFF;
                    }
                }

                AiCore.SoldierFastHandles vH = AiCore.GetOrCreateSoldierHandles(victim);
                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.SoldierKilled,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = vH != null ? vH.DiagId : (vPtr.GetHashCode() & 0x7FFFFFFF),
                    TargetActorId = killerId,
                    Side = vSide,
                    OtherSide = kSide,
                    FlagA = isFf,
                    FlagB = isAtVictim ? (byte)1 : (byte)0,
                    FlagC = inVeh ? (byte)1 : (byte)0
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordFriendlyFireHit(Soldier victim, Soldier attacker, BulletData bullet)
        {
            if (!_enabled ||
                ReferenceEquals(victim, null) || victim == null || victim.Pointer == IntPtr.Zero ||
                ReferenceEquals(attacker, null) || attacker == null || attacker.Pointer == IntPtr.Zero ||
                victim.Pointer == attacker.Pointer)
            {
                return;
            }

            try
            {
                if (!attacker.IsAI() || AiCore.IsAnyHumanPlayerSoldier(attacker))
                    return;

                string vFac = AiCore.GetCachedFaction(victim);
                string aFac = AiCore.GetCachedFaction(attacker);
                if (!AiCore.AreSameSideFactions(vFac, aFac))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                float caliber = (bullet != null && bullet.Pointer != IntPtr.Zero) ? bullet.caliber : 0f;
                byte isExp = (bullet != null && bullet.Pointer != IntPtr.Zero && bullet.explosion_radius >= 0.45f) ? (byte)1 : (byte)0;
                AiCore.SoldierFastHandles vH = AiCore.GetOrCreateSoldierHandles(victim);
                AiCore.SoldierFastHandles aH = AiCore.GetOrCreateSoldierHandles(attacker);

                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.FriendlyFireHit,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = vH != null ? vH.DiagId : (victim.Pointer.GetHashCode() & 0x7FFFFFFF),
                    TargetActorId = aH != null ? aH.DiagId : (attacker.Pointer.GetHashCode() & 0x7FFFFFFF),
                    Side = ResolveSideTag(aFac, bd),
                    FloatA = caliber,
                    FlagA = isExp
                });
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordVehicleDisabled(Vehicle v)
        {
            if (!_enabled || ReferenceEquals(v, null) || v == null || v.Pointer == IntPtr.Zero)
                return;

            try
            {
                if (!_disabledVehiclePtrs.Add(v.Pointer))
                    return;

                BattleData bd = TryGetBattleDataSafe();
                if (bd == null || !EnsureSessionOnEvent(AiCore.FastTime, bd))
                    return;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
                Enqueue(new BehaviorRecord
                {
                    Kind = BehaviorEventKind.VehicleDisabled,
                    SessionId = _sessionSeq,
                    ElapsedSec = AiCore.FastTime - _sessionStartBattleTime,
                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ActorId = v.Pointer.GetHashCode() & 0x7FFFFFFF,
                    Side = ResolveSideTag(v.GetVehicleFaction(), bd),
                    TagA = ClassifyVehicleKind(v, vh),
                    TagB = SafeShortName(v.name)
                });
            }
            catch { }
        }

        private static bool EnsureSessionOnEvent(float now, BattleData bd)
        {
            if (_sessionStarted)
                return true;
            bool clean = AiCore.FastTimeSinceLevelLoad <= 12.0f && !_toggledMidSession;
            BeginNewSession(now, bd, clean);
            return _sessionStarted;
        }

        private static void BeginNewSession(float now, BattleData bd, bool cleanStart)
        {
            EnsureWriterThreadRunning();

            _sessionSeq++;
            _sessionStarted = true;
            _cleanStart = cleanStart;
            _sessionStartBattleTime = now;
            _nextPulseTime = now + PulseIntervalSeconds;
            _nextFastMobilitySampleTime = now + FastMobilitySampleIntervalSeconds;
            _hudBombs = 0;
            _hudTankShots = 0;
            _hudAtSwaps = 0;
            ResetDefenderCoverCounters();

            string invFac = string.Empty;
            string defFac = string.Empty;
            try
            {
                invFac = bd.GetInvadersFaction() ?? string.Empty;
                defFac = bd.GetDefendersFaction() ?? string.Empty;
            }
            catch { }

            string mode = (VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value) ? "BH" : "VANILLA";
            int seed = _appliedSeed > 0 ? _appliedSeed : (VisionConfig.BehaviorTelemetrySeed != null ? VisionConfig.BehaviorTelemetrySeed.Value : 0);

            Enqueue(new BehaviorRecord
            {
                Kind = BehaviorEventKind.SessionStart,
                SessionId = _sessionSeq,
                ElapsedSec = 0f,
                UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Mode = mode,
                Version = Plugin.DisplayVersion,
                MapName = ResolveMapName(bd),
                ModsCsv = ModCompat.GetDetectedModListCsv() ?? string.Empty,
                Seed = seed,
                CleanStart = cleanStart ? (byte)1 : (byte)0,
                InvFaction = invFac,
                DefFaction = defFac
            });
        }

        private static void EmitPulseInternal(float now, BattleData bd)
        {
            _pulseSeq++;
            int pulseId = _pulseSeq;

            int phaseNum = 0;
            int invTickets = -1;
            int invTicketsMax = bd.invadersTickets;
            try { invTickets = bd.GetRemainingInvaderTickets(); } catch { }

            int objCount = 0;
            int objInvHeld = 0;
            int objDefHeld = 0;
            float objProgSum = 0f;
            try
            {
                BattleManager bm = BattleManager.instance;
                if (bm != null && bm.Pointer != IntPtr.Zero)
                {
                    phaseNum = bm.currentPhaseNum;
                    BattlePhase phase = bm.currentPhase;
                    if (phase != null)
                    {
                        AiCore.CollectActiveMissionObjectives(phase, _objScratch);
                        string invFac = bd.GetInvadersFaction();
                        for (int i = 0; i < _objScratch.Count; i++)
                        {
                            MissionObjective obj = _objScratch[i];
                            if (AiCore.ClassifyMissionObjectiveForFaction(obj, invFac, bd, out bool invHeld, out _, out float prog))
                            {
                                objCount++;
                                if (invHeld) objInvHeld++;
                                else objDefHeld++;
                                objProgSum += prog;
                            }
                        }
                    }
                }
            }
            catch { }
            float objAvgProg = objCount > 0 ? (objProgSum / objCount) : 0f;

            // Air & armor census via Vehicle.allVehicles
            int planesAlive = 0, planesDive = 0, planesDogfight = 0, planesPatrol = 0, planesBomberRun = 0, planesRefill = 0, planesStuckRefill = 0;
            int tanksAlive = 0, tanksHasTgt = 0, tanksMuted5s = 0, tanksFrozenOffAngle = 0, tanksMoving = 0;
            int atkTanks = 0, atkTankFlips = 0, atkTankStopStarts = 0, stalePhaseLocks = 0, hfUnderFire = 0;
            float atkTankApproachM = 0f;

            try
            {
                var allVeh = Vehicle.allVehicles;
                if (allVeh != null)
                {
                    int vCount = allVeh.Count;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vehicle v = allVeh[i];
                        if (v == null || v.Pointer == IntPtr.Zero || v.IsDisabled())
                            continue;

                        AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(v);
                        if (v.IsAirVehicle())
                        {
                            VehiclePlane vp = (vh != null && vh.Plane != null) ? vh.Plane : v.TryCast<VehiclePlane>();
                            if (vp == null || vp.Pointer == IntPtr.Zero || AiCore.IsAnyHumanPlayerInsideVehicle(vp))
                                continue;
                            AIPlane aiPlane = GetAiPlaneCached(vp, vh);
                            if (aiPlane == null || aiPlane.Pointer == IntPtr.Zero || !aiPlane.HasAIDriver)
                                continue;

                            planesAlive++;
                            switch (aiPlane.planeState)
                            {
                                case AIPlane.PlaneAIState.preparingDive:
                                case AIPlane.PlaneAIState.doingDive:
                                case AIPlane.PlaneAIState.exitDive:
                                    planesDive++;
                                    break;
                                case AIPlane.PlaneAIState.targetingPlane:
                                    planesDogfight++;
                                    break;
                                case AIPlane.PlaneAIState.flyingAroundArea:
                                    planesPatrol++;
                                    break;
                                case AIPlane.PlaneAIState.bomberAligning:
                                case AIPlane.PlaneAIState.bomberApproaching:
                                case AIPlane.PlaneAIState.bomberRetreating:
                                    planesBomberRun++;
                                    break;
                                case AIPlane.PlaneAIState.goingTorefill:
                                    planesRefill++;
                                    if (aiPlane.nearestRepairStation == null || aiPlane.nearestRepairStation.Pointer == IntPtr.Zero)
                                        planesStuckRefill++;
                                    break;
                                case AIPlane.PlaneAIState.doingRefill:
                                    planesRefill++;
                                    break;
                            }
                            continue;
                        }

                        if (v.IsStatic() || !v.CanFight() || AiCore.IsAnyHumanPlayerInsideVehicle(v))
                            continue;

                        float armorMm = VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(v, vh);
                        bool isArmor = (vh != null && vh.IsTank) || armorMm >= 15.0f;
                        if (!isArmor)
                            continue;

                        Turret mt = v.GetMainTurret(false);
                        if (mt == null || mt.Pointer == IntPtr.Zero)
                            continue;
                        Soldier gunner = mt.GetSittedUnit(v);
                        if (gunner == null || gunner.Pointer == IntPtr.Zero || !gunner.IsAlive || !gunner.IsAI())
                            continue;

                        tanksAlive++;
                        Vector3 vPos = (vh != null && vh.Tr != null) ? vh.Tr.position : v.transform.position;
                        IntPtr vPtr = v.Pointer;
                        _vehTrackers.TryGetValue(vPtr, out VehTrackState vt);
                        vt.LastSeenPulseId = pulseId;
                        vt.DiagId = vPtr.GetHashCode() & 0x7FFFFFFF;
                        if (vt.LastMovedTime <= 0f || Vector3.Distance(vPos, vt.LastPos) >= 0.8f)
                        {
                            vt.LastPos = vPos;
                            vt.LastMovedTime = now;
                        }

                        float speed = v.GetCurrentSpeed();
                        if (speed >= 0.8f)
                            tanksMoving++;

                        AIVehicle aiVeh = GetAiVehCached(v, vh);
                        string gunnerFac = AiCore.GetCachedFaction(gunner);
                        if (string.IsNullOrEmpty(gunnerFac))
                            gunnerFac = v.GetVehicleFaction();
                        bool isInvaderTank = !string.IsNullOrEmpty(gunnerFac) && bd.IsInvaderFaction(gunnerFac);
                        Squad vehSq = (aiVeh != null && aiVeh.Pointer != IntPtr.Zero) ? aiVeh.squadInside : null;
                        SquadTask vehTask = (vehSq != null && vehSq.Pointer != IntPtr.Zero) ? vehSq.currentTask : null;
                        if (isInvaderTank && vehTask != null && vehTask.Pointer != IntPtr.Zero)
                            atkTanks++;

                        atkTankFlips += vt.WindowDestFlips;
                        atkTankStopStarts += vt.WindowStopStarts;
                        atkTankApproachM += vt.WindowApproachM;
                        vt.WindowDestFlips = 0;
                        vt.WindowStopStarts = 0;
                        vt.WindowApproachM = 0f;

                        if (vt.TaskRetiredSince > 0f && (now - vt.TaskRetiredSince) >= 10.0f)
                            stalePhaseLocks++;

                        TurretAI tai = mt.GetTurretAI();
                        Spottable tgt = tai != null ? tai.CurrentVisibleTarget : null;
                        bool hasTgt = !ReferenceEquals(tgt, null) && tgt.Pointer != IntPtr.Zero;
                        if (hasTgt)
                        {
                            tanksHasTgt++;
                            if (!vt.HadTargetPrev)
                            {
                                vt.HadTargetPrev = true;
                                vt.FirstTargetSeenTime = now;
                            }

                            float lastFireRef = vt.LastTurretFireTime > 0f ? vt.LastTurretFireTime : vt.FirstTargetSeenTime;
                            if ((now - vt.FirstTargetSeenTime) >= 5.0f && (now - lastFireRef) >= 5.0f)
                                tanksMuted5s++;

                            if (speed < 0.45f && aiVeh != null && aiVeh.Pointer != IntPtr.Zero && aiVeh.resumeDriveTime > now)
                            {
                                Vector3 hullFwd = v.transform.forward;
                                hullFwd.y = 0f;
                                Vector3 toTgt = tgt.GetPosition() - vPos;
                                toTgt.y = 0f;
                                if (hullFwd.sqrMagnitude > 0.01f && toTgt.sqrMagnitude > 0.01f && Vector3.Angle(hullFwd, toTgt) > 25.0f)
                                    tanksFrozenOffAngle++;
                            }
                        }
                        else
                        {
                            vt.HadTargetPrev = false;
                        }
                        _vehTrackers[vPtr] = vt;
                    }
                }
            }
            catch { }

            // Infantry ground census via Squad.AllSquads (uniform in both Vanilla & BH)
            int infAlive = 0, infIncap = 0, infAt = 0, infAtHolding = 0;
            int infStanding = 0, infCrouch = 0, infProne = 0, infInCover = 0, infStuck = 0, infHasTgt = 0;
            int atkInfOpen = 0, atkInfOpenCp = 0;
            int defInfAlive = 0, defInfInCover = 0, defInfMovingOut = 0;

            try
            {
                var allSquads = Squad.AllSquads;
                if (allSquads != null && allSquads.Count > 0)
                {
                    foreach (var sqKvp in allSquads)
                    {
                        Squad sq = sqKvp.Value;
                        if (sq == null || sq.Pointer == IntPtr.Zero || sq.units == null)
                            continue;

                        bool sqHasPlayer = sq.IsPlayerInSquad();
                        SquadTask sqTask = sq.currentTask;
                        bool hasSqTask = sqTask != null && sqTask.Pointer != IntPtr.Zero;
                        Vector3 sqTaskDest = hasSqTask ? sqTask.GetTaskDestination() : Vector3.zero;
                        float sqObjRad = hasSqTask ? Mathf.Clamp(sqTask.GetTaskAreaRadius(), 14f, 45f) : 20f;
                        bool sqIsInvader = false;
                        bool sqIsDefender = false;
                        bool sqFacResolved = false;

                        if (!sqHasPlayer)
                        {
                            Soldier ldr = sq.Leader;
                            if (ldr != null && ldr.Pointer != IntPtr.Zero && ldr.IsAlive && !ldr.IsDead && ldr.IsAI() && !AiCore.IsAnyHumanPlayerSoldier(ldr))
                            {
                                string ldrFac = AiCore.GetCachedFaction(ldr);
                                sqIsInvader = !string.IsNullOrEmpty(ldrFac) && bd.IsInvaderFaction(ldrFac);
                                sqIsDefender = !string.IsNullOrEmpty(ldrFac) && bd.IsDefenderFaction(ldrFac);
                                sqFacResolved = true;

                                IntPtr ldrPtr = ldr.Pointer;
                                _botTrackers.TryGetValue(ldrPtr, out BotTrackState ldrBt);
                                ldrBt.LastSeenPulseId = pulseId;
                                MissionTask sqMt = hasSqTask ? sqTask.TryCast<MissionTask>() : null;
                                if (sqMt != null && sqMt.Pointer != IntPtr.Zero && !sqMt.IsTaskEnabled())
                                {
                                    if (ldrBt.SquadTaskRetiredSince <= 0f)
                                        ldrBt.SquadTaskRetiredSince = now;
                                    else if ((now - ldrBt.SquadTaskRetiredSince) >= 10.0f)
                                        stalePhaseLocks++;
                                }
                                else
                                {
                                    ldrBt.SquadTaskRetiredSince = 0f;
                                }
                                _botTrackers[ldrPtr] = ldrBt;

                                if (sq.HoldFire && (sq.IsEnemyAwareOfThisSquad || ldr.suppressionValue >= 10))
                                    hfUnderFire++;
                            }
                        }

                        var units = sq.units;
                        int uCount = units.Count;
                        for (int uIdx = 0; uIdx < uCount; uIdx++)
                        {
                            Soldier u = units[uIdx];
                            if (u == null || u.Pointer == IntPtr.Zero || !u.IsAlive || u.IsDead || !u.IsAI() || AiCore.IsAnyHumanPlayerSoldier(u))
                                continue;
                            if (u.IsOnVehicle() || u.HasSurrended())
                                continue;

                            if (u.IsInjured)
                            {
                                infIncap++;
                                continue;
                            }

                            infAlive++;
                            if (!sqFacResolved)
                            {
                                string uFac = AiCore.GetCachedFaction(u);
                                sqIsInvader = !string.IsNullOrEmpty(uFac) && bd.IsInvaderFaction(uFac);
                                sqIsDefender = !string.IsNullOrEmpty(uFac) && bd.IsDefenderFaction(uFac);
                                sqFacResolved = true;
                            }

                            GenericGun held0 = u.GetHeldGun(0);
                            bool holdingAt = held0 != null && held0.Pointer != IntPtr.Zero && held0.IsAtWeapon();
                            bool isAt = u.isAtUnit || holdingAt;
                            if (isAt) infAt++;
                            if (holdingAt) infAtHolding++;

                            SoldierPose pose = u.m_pose;
                            if (pose == SoldierPose.Prone) infProne++;
                            else if (pose == SoldierPose.Crouch) infCrouch++;
                            else infStanding++;

                            bool inCover = u.IsOnCover();
                            if (inCover)
                                infInCover++;

                            SoldierAI ai = u.aiController;
                            bool hasVisTgt = ai != null && ai.Pointer != IntPtr.Zero && AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero;
                            if (hasVisTgt)
                                infHasTgt++;

                            Vector3 pos = u.transform.position;
                            if (sqIsInvader && hasSqTask && !inCover && u.suppressionValue < 8 &&
                                (!hasVisTgt || ai.distFromTarget >= 60.0f) &&
                                Vector3.Distance(pos, sqTaskDest) > sqObjRad + 45.0f)
                            {
                                atkInfOpen++;
                                if (pose == SoldierPose.Crouch || pose == SoldierPose.Prone)
                                    atkInfOpenCp++;
                            }

                            IntPtr uPtr = u.Pointer;
                            _botTrackers.TryGetValue(uPtr, out BotTrackState bt);
                            if (sqIsDefender)
                            {
                                defInfAlive++;
                                if (inCover)
                                {
                                    defInfInCover++;
                                }
                                else if ((ai != null && ai.Pointer != IntPtr.Zero && ai.IsMoving()) ||
                                         (bt.HasLastFastPos && Vector3.Distance(pos, bt.LastFastPos) >= 0.45f))
                                {
                                    defInfMovingOut++;
                                }
                            }
                            bt.LastSeenPulseId = pulseId;
                            if (bt.LastMovedTime <= 0f || Vector3.Distance(pos, bt.LastPos) >= 0.75f)
                            {
                                bt.LastPos = pos;
                                bt.LastMovedTime = now;
                            }
                            else if ((now - bt.LastMovedTime) >= StuckWindowSeconds)
                            {
                                infStuck++;
                            }
                            _botTrackers[uPtr] = bt;
                        }
                    }
                }
            }
            catch { }

            PruneStaleTrackers(pulseId);

            int winDefBreaks = _winDefCoverBreaks;
            int winDefSweep = _winDefSweepDetaches;
            int winDefCovGone = _winDefCoverGoneEjects;
            int winDefShelter = _winDefCoverShelterEjects;
            int winDefSendCov = _winDefSendCoversShuffles;
            _winDefCoverBreaks = 0;
            _winDefSweepDetaches = 0;
            _winDefCoverGoneEjects = 0;
            _winDefCoverShelterEjects = 0;
            _winDefSendCoversShuffles = 0;

            float elapsedSec = now - _sessionStartBattleTime;
            _sessPulseCount++;
            _sessDefInfSamples += defInfAlive;
            _sessDefInfInCoverSamples += defInfInCover;
            _sessDefInfMovingOutSamples += defInfMovingOut;
            _sessDefCoverBreaks += winDefBreaks;
            _sessDefSweepDetaches += winDefSweep;
            _sessDefCoverGoneEjects += winDefCovGone;
            _sessDefCoverShelterEjects += winDefShelter;
            _sessDefSendCoversShuffles += winDefSendCov;

            if (!_sessDefChurnRedFlagEmitted &&
                EasyRed2HumanAI.Logic.CoverAndStancePolicy.EvaluateDefenderCoverChurnRedFlag(
                    _sessPulseCount,
                    _sessDefInfSamples,
                    _sessDefInfInCoverSamples,
                    _sessDefInfMovingOutSamples,
                    _sessDefCoverBreaks,
                    elapsedSec,
                    out float defCovPct,
                    out float defMovOutPct,
                    out float defBreaksPerMin))
            {
                _sessDefChurnRedFlagEmitted = true;
                string modeTag = (VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value) ? "BH" : "VANILLA";
                try
                {
                    Plugin.Log?.LogWarning(
                        $"[Watchdog:DefCoverChurn] mode={modeTag} t={elapsedSec:F1}s defCover={defCovPct:F1}% defMovOut={defMovOutPct:F1}% breaks={defBreaksPerMin:F2}/def-min (sweep={_sessDefSweepDetaches} covGone={_sessDefCoverGoneEjects} shelterOnly={_sessDefCoverShelterEjects} sendCov={_sessDefSendCoversShuffles})");
                }
                catch { }
            }

            Enqueue(new BehaviorRecord
            {
                Kind = BehaviorEventKind.Pulse,
                SessionId = _sessionSeq,
                ElapsedSec = elapsedSec,
                UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Phase = phaseNum,
                InvTickets = invTickets,
                InvTicketsMax = invTicketsMax,
                ObjCount = objCount,
                ObjInvHeld = objInvHeld,
                ObjDefHeld = objDefHeld,
                ObjAvgProg = objAvgProg,
                PlanesAlive = planesAlive,
                PlanesDive = planesDive,
                PlanesDogfight = planesDogfight,
                PlanesPatrol = planesPatrol,
                PlanesBomberRun = planesBomberRun,
                PlanesRefill = planesRefill,
                PlanesStuckRefill = planesStuckRefill,
                TanksAlive = tanksAlive,
                TanksHasTgt = tanksHasTgt,
                TanksMuted5s = tanksMuted5s,
                TanksFrozenOffAngle = tanksFrozenOffAngle,
                TanksMoving = tanksMoving,
                AtkTanks = atkTanks,
                AtkTankFlips = atkTankFlips,
                AtkTankStopStarts = atkTankStopStarts,
                AtkTankApproachM = atkTankApproachM,
                StalePhaseLocks = stalePhaseLocks,
                HfUnderFire = hfUnderFire,
                InfAlive = infAlive,
                InfIncap = infIncap,
                InfAt = infAt,
                InfAtHolding = infAtHolding,
                InfStanding = infStanding,
                InfCrouch = infCrouch,
                InfProne = infProne,
                InfInCover = infInCover,
                InfStuck = infStuck,
                InfHasTgt = infHasTgt,
                AtkInfOpen = atkInfOpen,
                AtkInfOpenCp = atkInfOpenCp,
                DefInfAlive = defInfAlive,
                DefInfInCover = defInfInCover,
                DefInfMovingOut = defInfMovingOut,
                DefCoverBreaks = winDefBreaks,
                DefSweepDetaches = winDefSweep,
                DefCoverGoneEjects = winDefCovGone,
                DefCoverShelterEjects = winDefShelter,
                DefSendCoversShuffles = winDefSendCov
            });
        }

        private static void PruneStaleTrackers(int currentPulseId)
        {
            if (_botTrackers.Count > 240)
            {
                _pruneBuffer.Clear();
                foreach (var kv in _botTrackers)
                {
                    if (currentPulseId - kv.Value.LastSeenPulseId >= 6)
                        _pruneBuffer.Add(kv.Key);
                }
                for (int i = 0; i < _pruneBuffer.Count; i++)
                    _botTrackers.Remove(_pruneBuffer[i]);
            }

            if (_vehTrackers.Count > 48)
            {
                _pruneBuffer.Clear();
                foreach (var kv in _vehTrackers)
                {
                    if (currentPulseId - kv.Value.LastSeenPulseId >= 6)
                        _pruneBuffer.Add(kv.Key);
                }
                for (int i = 0; i < _pruneBuffer.Count; i++)
                    _vehTrackers.Remove(_pruneBuffer[i]);
            }
        }

        private static BattleData TryGetBattleDataSafe()
        {
            try
            {
                BattleManager bm = BattleManager.instance;
                if (bm == null || bm.Pointer == IntPtr.Zero)
                    return null;
                BattleData bd = BattleManager.GetCurrentBattleData();
                return (bd != null && bd.Pointer != IntPtr.Zero) ? bd : null;
            }
            catch
            {
                return null;
            }
        }

        private static string ResolveMapName(BattleData bd)
        {
            try
            {
                if (MatchData.data != null && MatchData.data.loadedBattle != null)
                {
                    string n = MatchData.data.loadedBattle.GetBattleName();
                    if (!string.IsNullOrEmpty(n))
                        return n;
                }
            }
            catch { }
            try
            {
                if (bd != null && !string.IsNullOrEmpty(bd.SaveDataId))
                    return bd.SaveDataId;
            }
            catch { }
            return "UnknownMap";
        }

        private static string ResolveSideTag(string faction, BattleData bd)
        {
            if (string.IsNullOrEmpty(faction))
                return "UNK";
            try
            {
                if (bd != null)
                {
                    if (bd.IsInvaderFaction(faction)) return "INV";
                    if (bd.IsDefenderFaction(faction)) return "DEF";
                }
            }
            catch { }
            return AiCore.InternFaction(faction);
        }

        private static string ClassifyVehicleKind(Vehicle v, AiCore.VehicleFastHandles vh)
        {
            if (v == null || v.Pointer == IntPtr.Zero)
                return "unknown";
            if (v.IsAirVehicle())
                return "plane";
            if (v.IsStatic())
                return "static";
            float armorMm = VeteranAndTacticsPatches.GetVehicleMaxHullArmorMm(v, vh);
            if ((vh != null && vh.IsTank) || v.TryCast<VehicleTank>() != null || armorMm >= 20.0f)
                return "tank";
            if (armorMm >= 8.0f)
                return "apc";
            return "soft";
        }

        private static AIPlane GetAiPlaneCached(Vehicle vp, AiCore.VehicleFastHandles vh)
        {
            if (vh != null && vh.AiPlane != null && vh.AiPlane.Pointer != IntPtr.Zero)
                return vh.AiPlane;
            AIPlane p = vp.GetComponent<AIPlane>();
            if (vh != null && p != null && p.Pointer != IntPtr.Zero)
                vh.AiPlane = p;
            return p;
        }

        private static AIVehicle GetAiVehCached(Vehicle v, AiCore.VehicleFastHandles vh)
        {
            if (vh != null)
            {
                if (!vh.AiVehChecked)
                {
                    vh.AiVehChecked = true;
                    vh.AiVeh = v.GetComponent<AIVehicle>();
                }
                return vh.AiVeh;
            }
            return v.GetComponent<AIVehicle>();
        }

        private static string SafeShortName(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return "Unknown";
            int cloneIdx = raw.IndexOf("(Clone)", StringComparison.Ordinal);
            return cloneIdx > 0 ? raw.Substring(0, cloneIdx).TrimEnd() : raw;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Enqueue(in BehaviorRecord rec)
        {
            lock (_queueLock)
            {
                if (_ringCount == RingCapacity)
                {
                    _ringTail = (_ringTail + 1) & RingMask;
                    _ringCount--;
                }
                _ring[_ringHead] = rec;
                _ringHead = (_ringHead + 1) & RingMask;
                _ringCount++;
            }
            _wakeWriter.Set();
        }

        private static void EnsureWriterThreadRunning()
        {
            if (_writerRunning && _writerThread != null && _writerThread.IsAlive)
                return;

            _writerRunning = true;
            _writerThread = new Thread(WriterThreadLoop)
            {
                Name = "ER2AI_BehaviorAB",
                IsBackground = true,
                Priority = System.Threading.ThreadPriority.BelowNormal
            };
            _writerThread.Start();
        }

        private static void WriterThreadLoop()
        {
            string root = Paths.BepInExRootPath;
            string logPath = Path.Combine(root, "BehaviorAB.jsonl");
            string prevPath = Path.Combine(root, "BehaviorAB.prev.jsonl");

            var sb = new StringBuilder(512);
            var batch = new BehaviorRecord[64];
            StreamWriter writer = null;

            try
            {
                while (true)
                {
                    int drained = 0;
                    lock (_queueLock)
                    {
                        while (drained < batch.Length && _ringCount > 0)
                        {
                            batch[drained++] = _ring[_ringTail];
                            _ringTail = (_ringTail + 1) & RingMask;
                            _ringCount--;
                        }
                    }

                    if (drained > 0)
                    {
                        if (writer == null)
                            writer = OpenAppendWriter(logPath);

                        if (writer != null)
                        {
                            for (int i = 0; i < drained; i++)
                            {
                                sb.Length = 0;
                                FormatRecordJson(ref batch[i], sb);
                                writer.WriteLine(sb.ToString());
                            }
                            writer.Flush();

                            if (writer.BaseStream.Length >= MaxLogBytes)
                            {
                                writer.Dispose();
                                writer = null;
                                TryRotateLog(logPath, prevPath);
                            }
                        }
                        continue;
                    }

                    if (!_enabled)
                    {
                        if (writer != null)
                        {
                            try { writer.Flush(); writer.Dispose(); } catch { }
                            writer = null;
                        }
                    }

                    _wakeWriter.WaitOne(1500);
                }
            }
            catch
            {
                if (writer != null)
                {
                    try { writer.Dispose(); } catch { }
                }
                _writerRunning = false;
            }
        }

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static StreamWriter OpenAppendWriter(string path)
        {
            try
            {
                var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 16384);
                return new StreamWriter(fs, Utf8NoBom);
            }
            catch
            {
                return null;
            }
        }

        private static void TryRotateLog(string logPath, string prevPath)
        {
            try
            {
                if (File.Exists(prevPath))
                    File.Delete(prevPath);
                if (File.Exists(logPath))
                    File.Move(logPath, prevPath);
            }
            catch { }
        }

        private static void FormatRecordJson(ref BehaviorRecord r, StringBuilder sb)
        {
            sb.Append("{\"ev\":\"");
            sb.Append(EventKindName(r.Kind));
            sb.Append("\",\"sid\":");
            sb.Append(r.SessionId);
            sb.Append(",\"t\":");
            AppendFloat(sb, r.ElapsedSec, 2);
            sb.Append(",\"ms\":");
            sb.Append(r.UnixMs);

            switch (r.Kind)
            {
                case BehaviorEventKind.SessionStart:
                    AppendKVStr(sb, "mode", r.Mode);
                    AppendKVStr(sb, "ver", r.Version);
                    AppendKVStr(sb, "map", r.MapName);
                    AppendKVStr(sb, "mods", r.ModsCsv);
                    AppendKVInt(sb, "seed", r.Seed);
                    AppendKVInt(sb, "clean", r.CleanStart);
                    AppendKVStr(sb, "inv_fac", r.InvFaction);
                    AppendKVStr(sb, "def_fac", r.DefFaction);
                    break;

                case BehaviorEventKind.Pulse:
                    AppendKVInt(sb, "phase", r.Phase);
                    AppendKVInt(sb, "inv_tkt", r.InvTickets);
                    AppendKVInt(sb, "inv_tkt_max", r.InvTicketsMax);
                    AppendKVInt(sb, "obj_cnt", r.ObjCount);
                    AppendKVInt(sb, "obj_inv", r.ObjInvHeld);
                    AppendKVInt(sb, "obj_def", r.ObjDefHeld);
                    AppendKVFloat(sb, "obj_prog", r.ObjAvgProg, 3);
                    AppendKVInt(sb, "planes", r.PlanesAlive);
                    AppendKVInt(sb, "p_dive", r.PlanesDive);
                    AppendKVInt(sb, "p_dog", r.PlanesDogfight);
                    AppendKVInt(sb, "p_pat", r.PlanesPatrol);
                    AppendKVInt(sb, "p_bomb", r.PlanesBomberRun);
                    AppendKVInt(sb, "p_ref", r.PlanesRefill);
                    AppendKVInt(sb, "p_stuck_ref", r.PlanesStuckRefill);
                    AppendKVInt(sb, "tanks", r.TanksAlive);
                    AppendKVInt(sb, "t_tgt", r.TanksHasTgt);
                    AppendKVInt(sb, "t_mute5", r.TanksMuted5s);
                    AppendKVInt(sb, "t_frz_ang", r.TanksFrozenOffAngle);
                    AppendKVInt(sb, "t_mov", r.TanksMoving);
                    AppendKVInt(sb, "atk_tanks", r.AtkTanks);
                    AppendKVInt(sb, "atk_t_flips", r.AtkTankFlips);
                    AppendKVInt(sb, "atk_t_stopstart", r.AtkTankStopStarts);
                    AppendKVFloat(sb, "atk_t_app_m", r.AtkTankApproachM, 1);
                    AppendKVInt(sb, "stale_phase_locks", r.StalePhaseLocks);
                    AppendKVInt(sb, "hf_under_fire", r.HfUnderFire);
                    AppendKVInt(sb, "inf", r.InfAlive);
                    AppendKVInt(sb, "inf_incap", r.InfIncap);
                    AppendKVInt(sb, "inf_at", r.InfAt);
                    AppendKVInt(sb, "inf_at_hold", r.InfAtHolding);
                    AppendKVInt(sb, "inf_stand", r.InfStanding);
                    AppendKVInt(sb, "inf_crouch", r.InfCrouch);
                    AppendKVInt(sb, "inf_prone", r.InfProne);
                    AppendKVInt(sb, "inf_cover", r.InfInCover);
                    AppendKVInt(sb, "inf_stuck", r.InfStuck);
                    AppendKVInt(sb, "inf_tgt", r.InfHasTgt);
                    AppendKVInt(sb, "atk_inf_open", r.AtkInfOpen);
                    AppendKVInt(sb, "atk_inf_open_cp", r.AtkInfOpenCp);
                    AppendKVInt(sb, "def_inf", r.DefInfAlive);
                    AppendKVInt(sb, "def_inf_cov", r.DefInfInCover);
                    AppendKVInt(sb, "def_inf_mov_out", r.DefInfMovingOut);
                    AppendKVInt(sb, "def_cov_breaks", r.DefCoverBreaks);
                    AppendKVInt(sb, "def_sweep_det", r.DefSweepDetaches);
                    AppendKVInt(sb, "def_cov_gone", r.DefCoverGoneEjects);
                    AppendKVInt(sb, "def_cov_shlt_ej", r.DefCoverShelterEjects);
                    AppendKVInt(sb, "def_send_cov_shuf", r.DefSendCoversShuffles);
                    break;

                case BehaviorEventKind.BombDrop:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVStr(sb, "veh", r.TagA);
                    AppendKVStr(sb, "pstate", r.TagB);
                    AppendKVInt(sb, "bombs_left", r.IntA);
                    AppendKVInt(sb, "has_tgt", r.FlagA);
                    AppendKVFloat(sb, "x", r.Pos.x, 1);
                    AppendKVFloat(sb, "z", r.Pos.z, 1);
                    break;

                case BehaviorEventKind.BombRefill:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVStr(sb, "veh", r.TagA);
                    AppendKVStr(sb, "pstate", r.TagB);
                    AppendKVInt(sb, "refilled", r.IntA);
                    AppendKVInt(sb, "bombs_left", r.IntB);
                    break;

                case BehaviorEventKind.TurretFire:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVStr(sb, "vkind", r.TagA);
                    AppendKVStr(sb, "veh", r.TagB);
                    AppendKVFloat(sb, "cal", r.FloatA, 1);
                    AppendKVStr(sb, "ammo_cls", r.FlagA == 1 ? "HE" : (r.FlagA == 2 ? "AP" : (r.FlagA == 3 ? "MG" : "OTH")));
                    AppendKVFloat(sb, "tgt_dist", r.FloatB, 1);
                    AppendKVInt(sb, "tgt_armor", r.FlagC);
                    AppendKVInt(sb, "blocked_ff", r.FlagB);
                    break;

                case BehaviorEventKind.WeaponSwitch:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVInt(sb, "from_at", r.FlagA);
                    AppendKVInt(sb, "to_at", r.FlagB);
                    AppendKVInt(sb, "slot", r.IntA);
                    AppendKVStr(sb, "gun", r.TagA);
                    AppendKVFloat(sb, "tgt_dist", r.FloatA, 1);
                    AppendKVInt(sb, "tgt_armor", r.FlagC);
                    break;

                case BehaviorEventKind.SoldierShot:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVInt(sb, "is_at", r.FlagA);
                    AppendKVInt(sb, "rounds", r.IntA);
                    AppendKVStr(sb, "gun", r.TagA);
                    break;

                case BehaviorEventKind.GrenadeThrow:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVStr(sb, "gtype", r.TagA);
                    AppendKVStr(sb, "item", r.TagB);
                    AppendKVInt(sb, "tgt_armor", r.FlagA);
                    break;

                case BehaviorEventKind.Melee:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    break;

                case BehaviorEventKind.Bandage:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVInt(sb, "self", r.FlagA);
                    break;

                case BehaviorEventKind.Incapacitated:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVInt(sb, "down", r.FlagA);
                    break;

                case BehaviorEventKind.SoldierKilled:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVInt(sb, "killer", r.TargetActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVStr(sb, "kside", r.OtherSide);
                    AppendKVInt(sb, "ff", r.FlagA);
                    AppendKVInt(sb, "at_unit", r.FlagB);
                    AppendKVInt(sb, "in_veh", r.FlagC);
                    break;

                case BehaviorEventKind.FriendlyFireHit:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVInt(sb, "killer", r.TargetActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVFloat(sb, "cal", r.FloatA, 1);
                    AppendKVInt(sb, "exp", r.FlagA);
                    break;

                case BehaviorEventKind.VehicleDisabled:
                    AppendKVInt(sb, "actor", r.ActorId);
                    AppendKVStr(sb, "side", r.Side);
                    AppendKVStr(sb, "vkind", r.TagA);
                    AppendKVStr(sb, "veh", r.TagB);
                    break;
            }

            sb.Append('}');
        }

        private static string EventKindName(BehaviorEventKind kind)
        {
            switch (kind)
            {
                case BehaviorEventKind.SessionStart: return "session_start";
                case BehaviorEventKind.Pulse: return "pulse";
                case BehaviorEventKind.BombDrop: return "bomb_drop";
                case BehaviorEventKind.BombRefill: return "bomb_refill";
                case BehaviorEventKind.TurretFire: return "turret_fire";
                case BehaviorEventKind.WeaponSwitch: return "weapon_switch";
                case BehaviorEventKind.SoldierShot: return "soldier_shot";
                case BehaviorEventKind.GrenadeThrow: return "grenade_throw";
                case BehaviorEventKind.Melee: return "melee";
                case BehaviorEventKind.Bandage: return "bandage";
                case BehaviorEventKind.Incapacitated: return "incapacitated";
                case BehaviorEventKind.SoldierKilled: return "soldier_killed";
                case BehaviorEventKind.FriendlyFireHit: return "ff_hit";
                case BehaviorEventKind.VehicleDisabled: return "vehicle_disabled";
                default: return "unknown";
            }
        }

        private static void AppendKVStr(StringBuilder sb, string key, string val)
        {
            sb.Append(",\"");
            sb.Append(key);
            sb.Append("\":\"");
            if (!string.IsNullOrEmpty(val))
            {
                for (int i = 0; i < val.Length; i++)
                {
                    char c = val[i];
                    if (c == '"' || c == '\\')
                    {
                        sb.Append('\\');
                        sb.Append(c);
                    }
                    else if (c == '\n') sb.Append("\\n");
                    else if (c == '\r') sb.Append("\\r");
                    else if (c == '\t') sb.Append("\\t");
                    else if (c >= ' ') sb.Append(c);
                }
            }
            sb.Append('"');
        }

        private static void AppendKVInt(StringBuilder sb, string key, int val)
        {
            sb.Append(",\"");
            sb.Append(key);
            sb.Append("\":");
            sb.Append(val);
        }

        private static void AppendKVFloat(StringBuilder sb, string key, float val, int decimals)
        {
            sb.Append(",\"");
            sb.Append(key);
            sb.Append("\":");
            AppendFloat(sb, val, decimals);
        }

        private static void AppendFloat(StringBuilder sb, float val, int decimals)
        {
            if (float.IsNaN(val) || float.IsInfinity(val))
            {
                sb.Append('0');
                return;
            }
            if (decimals <= 1) sb.Append(val.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            else if (decimals == 2) sb.Append(val.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            else sb.Append(val.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
