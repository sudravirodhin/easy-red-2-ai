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
        private static float _botRpcNormalTokens = 2.5f;
        private static float _botRpcNormalLastRefillTime;
        private static float _nextAllowedLowPriorityBotRpcTime;
        private static float _nextCoopNetHealthSampleTime;
        private static float _coopBaselineRttMs = -1f;
        private static int _lastSampledResentReliableCommands = -1;
        private static float _coopRecentResendsPerSec;
        private static Il2CppSystem.Object _propKeyPingObj;
        private static float _nextRoomCheckTime;
        private static int _cachedRoomPlayerCount = 1;
        private static IntPtr _lastPublishedRoomPtr;
        private static int _mpRoomStateFrame = -1;
        private static bool _mpInRoomCached;
        private static bool _mpIsMasterCached = true;

        private static void EnsureMpRoomStateCached()
        {
            int frame = FastFrameCount;
            if (_mpRoomStateFrame == frame)
                return;

            _mpRoomStateFrame = frame;
            try
            {
                bool inRoom = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode;
                _mpInRoomCached = inRoom;
                _mpIsMasterCached = !inRoom || PhotonNetwork.IsMasterClient;
            }
            catch
            {
                _mpInRoomCached = false;
                _mpIsMasterCached = true;
            }
        }

        public static bool IsInMultiplayerRoom()
        {
            EnsureMpRoomStateCached();
            return _mpInRoomCached;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static AiParams GetCachedAiParams(SoldierFastHandles h, Soldier s)
        {
            if (h != null)
            {
                if (!h.AiParamsChecked)
                {
                    h.AiParamsChecked = true;
                    AiParams p = s.Params;
                    if (!ReferenceEquals(p, null) && p != null)
                        h.CachedAiParams = p;
                }
                return h.CachedAiParams;
            }
            return s.Params;
        }

        public static bool CanBotMoveAutonomously(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || h.Ptr == IntPtr.Zero)
                return false;

            AiParams p = GetCachedAiParams(h, h.Ref);
            return p == null || p.canMove;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasForcedPoseFast(AiParams p)
        {
            if (ReferenceEquals(p, null))
                return false;
            IntPtr ptr = p.Pointer;
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetAiParamsForcedPoseHasValue > 0)
                return Marshal.ReadByte(ptr + _offsetAiParamsForcedPoseHasValue) != 0;
            return p.forcedPose.HasValue;
        }

        public static bool CanBotChangePoseAutonomously(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || h.Ptr == IntPtr.Zero)
                return false;

            AiParams p = GetCachedAiParams(h, h.Ref);
            return p == null || (p.changePoseAutomatically && !HasForcedPoseFast(p));
        }

        public static bool CanBotMoveAutonomously(Soldier s)
        {
            if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return false;

            if (TryGetSoldierHandles(s.Pointer, out SoldierFastHandles h))
                return CanBotMoveAutonomously(h);

            AiParams p = s.Params;
            return p == null || p.canMove;
        }

        public static bool CanBotChangePoseAutonomously(Soldier s)
        {
            if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return false;

            if (TryGetSoldierHandles(s.Pointer, out SoldierFastHandles h))
                return CanBotChangePoseAutonomously(h);

            AiParams p = s.Params;
            return p == null || (p.changePoseAutomatically && !HasForcedPoseFast(p));
        }

        public static bool IsMasterClient()
        {
            EnsureMpRoomStateCached();
            return _mpIsMasterCached;
        }

        public static bool IsLocalPlayerInSquad(Squad sq, out bool isLeader)
        {
            isLeader = false;
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (ReferenceEquals(localPlayer, null) || localPlayer == null || !localPlayer.IsAlive)
                return false;

            Squad playerSq = localPlayer.joinedSquad;
            if (playerSq == null || playerSq.Pointer != sq.Pointer)
                return false;

            Soldier leader = sq.Leader;
            isLeader = leader != null && leader.Pointer == localPlayer.Pointer;
            return true;
        }

        /// <summary>
        /// Co-op-safe check for whether <paramref name="h"/> is currently controlled by ANY human player
        /// using cached <see cref="SyncSoldier"/> handles with zero IL2CPP wrapper allocations.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAnyHumanPlayerSoldier(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || h.Ptr == IntPtr.Zero)
                return false;

            if (IsLocalPlayerFast(h.Ptr))
                return true;

            if (!IsInMultiplayerRoom())
                return false;

            SyncSoldier syn = GetCachedSoldierSyncher(h);
            return syn != null && syn.controlled_by_player;
        }

        /// <summary>
        /// Co-op-safe check for whether <paramref name="s"/> is currently controlled by ANY human player
        /// (local <c>PlayerController</c> OR remote Photon client via <c>SyncSoldier.controlled_by_player</c>).
        /// </summary>
        public static bool IsAnyHumanPlayerSoldier(Soldier s)
        {
            if (ReferenceEquals(s, null) || s == null)
                return false;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return false;

            if (IsLocalPlayerFast(sPtr))
                return true;

            if (!IsInMultiplayerRoom())
                return false;

            if (TryGetSoldierHandles(sPtr, out SoldierFastHandles h))
            {
                SyncSoldier cachedSyn = GetCachedSoldierSyncher(h);
                return cachedSyn != null && cachedSyn.controlled_by_player;
            }

            SyncSoldier syn = s.soldierSyncher;
            return syn != null && syn.controlled_by_player;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsLocalPlayerSoldier(Soldier s)
        {
            return !ReferenceEquals(s, null) && s != null && s.Pointer != IntPtr.Zero && s.IsPlayer();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsLocalPlayerDriving(Vehicle veh)
        {
            return !ReferenceEquals(veh, null) && veh != null && veh.Pointer != IntPtr.Zero && veh.PlayerIsDriving();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsLocalPlayerInsideVehicle(Vehicle veh)
        {
            return !ReferenceEquals(veh, null) && veh != null && veh.Pointer != IntPtr.Zero && veh.PlayerIsInside();
        }

        /// <summary>
        /// Co-op-safe equivalent of vanilla <c>Squad.IsPlayerInSquad()</c>, which only checks the
        /// local client's <c>PlayerController</c>. Returns true on Host or Client whenever ANY alive
        /// human player (<see cref="IsAnyHumanPlayerSoldier"/>) belongs to <paramref name="sq"/>.
        /// </summary>
        public static bool HasAnyHumanPlayerInSquad(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            if (sq.IsPlayerInSquad())
                return true;

            try
            {
                var units = sq.units;
                if (units != null)
                {
                    int c = units.Count;
                    for (int i = 0; i < c; i++)
                    {
                        Soldier u = units[i];
                        if (!ReferenceEquals(u, null) && u != null && u.IsAlive && IsAnyHumanPlayerSoldier(u))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Returns true in an online room when ANY non-dead member of <paramref name="sq"/> is owned by
        /// a remote Photon client (<c>!syn.OwnSyncher</c>) or actively controlled by a remote human player.
        /// Remains true even while a remote vehicle player is dead on the Squad Selection screen.
        /// </summary>
        public static bool IsSquadOwnedOrOccupiedByRemoteHuman(Squad sq)
        {
            if (!IsInMultiplayerRoom() || sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            try
            {
                var units = sq.units;
                if (units != null)
                {
                    int c = units.Count;
                    for (int i = 0; i < c; i++)
                    {
                        Soldier u = units[i];
                        if (ReferenceEquals(u, null) || u == null || u.Pointer == IntPtr.Zero || u.IsDead || (!u.IsAlive && !u.IsInjured))
                            continue;

                        SyncSoldier syn = TryGetSoldierHandles(u.Pointer, out SoldierFastHandles uh)
                            ? GetCachedSoldierSyncher(uh)
                            : u.soldierSyncher;
                        if (syn != null && (!syn.OwnSyncher || (!u.IsPlayer() && syn.controlled_by_player)))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsMovableNonAutoVehicle(Vehicle veh)
        {
            return veh.TryCast<MovableVehicle>() != null &&
                   veh.TryCast<AutoTransportVehicle>() == null;
        }

        /// <summary>
        /// Evaluates whether <paramref name="seatIndex"/> on <paramref name="veh"/> is the driver seat,
        /// handling prefabs whose <c>seats[0].isDriver</c> flag is unset.
        /// </summary>
        public static bool IsDriverSeatIndex(Vehicle veh, int seatIndex)
        {
            if (ReferenceEquals(veh, null) || veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            var seats = veh.seats;
            if (seats == null || seatIndex < 0 || seatIndex >= seats.Length)
                return false;

            Seats s = seats[seatIndex];
            if (s == null || s.Pointer == IntPtr.Zero)
                return false;

            if (s.isDriver)
                return true;

            bool isMovableNonAuto = seatIndex == 0 && IsMovableNonAutoVehicle(veh);
            return VehicleCrewSeatPolicy.EvaluateDriverSeatContract(false, seatIndex, isMovableNonAuto);
        }

        /// <summary>
        /// Evaluates whether <paramref name="seat"/> on <paramref name="veh"/> is the driver seat,
        /// falling back to <c>seats[0]</c> for movable non-auto vehicles when <c>isDriver</c> is unset.
        /// </summary>
        public static bool IsVehicleDriverSeat(Vehicle veh, Seats seat)
        {
            if (ReferenceEquals(seat, null) || seat == null || seat.Pointer == IntPtr.Zero)
                return false;

            if (seat.isDriver)
                return true;

            if (ReferenceEquals(veh, null) || veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            var seats = veh.seats;
            if (seats == null || seats.Length == 0)
                return false;

            Seats s0 = seats[0];
            if (s0 == null || s0.Pointer != seat.Pointer)
                return false;

            return VehicleCrewSeatPolicy.EvaluateDriverSeatContract(false, 0, IsMovableNonAutoVehicle(veh));
        }

        /// <summary>
        /// Co-op-safe check for whether ANY alive human player (local Host/Client or remote Photon client)
        /// is currently occupying a driver seat of <paramref name="veh"/>.
        /// </summary>
        public static bool IsAnyHumanPlayerDriving(Vehicle veh)
        {
            if (ReferenceEquals(veh, null) || veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            if (veh.PlayerIsDriving())
                return true;

            if (!IsInMultiplayerRoom() && !veh.PlayerIsInside())
                return false;

            try
            {
                var seats = veh.seats;
                if (seats != null)
                {
                    int len = seats.Length;
                    for (int i = 0; i < len; i++)
                    {
                        Seats s = seats[i];
                        if (s != null && IsDriverSeatIndex(veh, i) && s.hasUnitSet && IsAnyHumanPlayerSoldier(s.unitSet))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Co-op-safe check for whether ANY alive human player (local Host/Client or remote Photon client)
        /// is currently occupying any seat inside <paramref name="veh"/>.
        /// </summary>
        public static bool IsAnyHumanPlayerInsideVehicle(Vehicle veh)
        {
            if (ReferenceEquals(veh, null) || veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            if (veh.PlayerIsInside())
                return true;

            if (!IsInMultiplayerRoom())
                return false;

            try
            {
                var seats = veh.seats;
                if (seats != null)
                {
                    int len = seats.Length;
                    for (int i = 0; i < len; i++)
                    {
                        Seats s = seats[i];
                        if (s != null && s.hasUnitSet && IsAnyHumanPlayerSoldier(s.unitSet))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Returns ER2's remaining hull HP (`Vehicle.GetDamage()` returns `(short)life_total`, NOT damage taken).
        /// </summary>
        public static short GetVehicleRemainingHullLife(Vehicle veh)
        {
            if (!IsUnityAlive(veh))
                return 0;

            return veh.GetDamage();
        }

        /// <summary>
        /// Computes hull HP lost (`Maxlife - life_total`, falling back to serialized prefab `life`).
        /// </summary>
        public static int GetVehicleHullDamageTaken(Vehicle veh)
        {
            if (!IsUnityAlive(veh))
                return 0;

            return VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(veh.GetDamage(), veh.Maxlife, veh.life);
        }

        /// <summary>
        /// Computes normalized hull damage in `[0, 1]` where `0` is pristine and `1` is destroyed.
        /// </summary>
        public static float GetVehicleHullDamage01(Vehicle veh)
        {
            if (!IsUnityAlive(veh))
                return 0f;

            return VehicleAndTurretPolicy.ComputeVehicleHullDamage01(veh.GetDamage(), veh.Maxlife, veh.life);
        }

        /// <summary>
        /// Returns true when a vehicle is disabled, out of hull HP, at `>= 90%` hull damage, or fuel tank is ruined (`<= 5%`).
        /// </summary>
        public static bool IsVehicleHullDoomed(Vehicle veh, MovableVehicle mov = null, float doomDamageThreshold01 = 0.90f)
        {
            if (!IsUnityAlive(veh))
                return true;

            MovableVehicle m = !ReferenceEquals(mov, null) && mov != null && mov.Pointer != IntPtr.Zero ? mov : null;
            if (ReferenceEquals(m, null))
            {
                VehicleFastHandles vh = GetOrCreateVehicleHandles(veh);
                m = vh != null ? vh.Movable : veh.TryCast<MovableVehicle>();
            }
            float fuelHp = (!ReferenceEquals(m, null) && m != null && m.Pointer != IntPtr.Zero)
                ? m.GetPercentageDamageFor(VehicleInternalPart.fuelTank)
                : 1f;
            return VehicleAndTurretPolicy.IsVehicleHullDoomed(
                veh.IsDisabled(),
                veh.GetDamage(),
                veh.Maxlife,
                veh.life,
                fuelHp,
                doomDamageThreshold01);
        }

        /// <summary>
        /// Returns an accurate velocity vector for both locally simulated vehicles (<c>rb.velocity</c>)
        /// and remote Co-op client vehicles whose Rigidbodies are driven via network transform updates
        /// (<see cref="SyncVehicle.last_speed_update"/> / <see cref="VehicleFastHandles.RemotePlaneSyncVel"/>).
        /// </summary>
        public static Vector3 GetEffectiveVehicleVelocity(Vehicle veh)
        {
            if (!IsUnityAlive(veh))
                return VecZero;

            try
            {
                VehicleFastHandles vh = GetOrCreateVehicleHandles(veh);
                MovableVehicle mv = vh != null ? vh.Movable : veh.TryCast<MovableVehicle>();
                Rigidbody rb = vh != null ? vh.CachedRb : (mv != null ? mv.rb : null);
                if (!ReferenceEquals(rb, null) && IsUnityAlive(rb))
                {
                    Vector3 vel = rb.velocity;
                    if (VecSqrMag(in vel) > 0.04f)
                        return vel;
                }

                if (vh != null && vh.HasRemotePlaneSync && VecSqrMag(in vh.RemotePlaneSyncVel) > 0.04f)
                    return vh.RemotePlaneSyncVel;

                SyncVehicle sv = vh != null ? GetCachedVehicleSyncher(vh) : veh.vehicleSyncher;
                if (IsUnityAlive(sv))
                {
                    float spd = sv.last_speed_update;
                    if (Abs(spd) > 0.2f && IsUnityAlive(veh.transform))
                        return VecScale(FastGetForward(veh.transform), spd);
                }
            }
            catch { }
            return VecZero;
        }

        public static bool IsHumanSoldierAfk(Soldier player, float now, float afkSeconds = 25.0f)
        {
            if (ReferenceEquals(player, null) || player == null || !player.IsAlive || !player.IsPlayer())
                return false;

            if (!TryGetSoldierHandles(player.Pointer, out SoldierFastHandles h) || h.LastHumanActiveTime <= 0f)
                return false;

            if (now < h.LastHumanActiveTime)
                return false;

            return (now - h.LastHumanActiveTime) >= afkSeconds;
        }

        public static bool IsVehicleReservedByNearbyActiveHuman(Vehicle veh, float now)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            if (IsAnyHumanPlayerInsideVehicle(veh))
                return true;

            if (!_vehicleHandlesByPtr.TryGetValue(veh.Pointer, out VehicleFastHandles vh) || vh == null || vh.LastHumanInsideTime <= 0f)
                return false;

            if (now < vh.LastHumanInsideTime || (now - vh.LastHumanInsideTime) > 90.0f)
                return false;

            Soldier human = vh.LastHumanOccupant;
            if (ReferenceEquals(human, null) || human == null || !human.IsAlive || !human.IsPlayer() || human.IsOnVehicle() || human.transform == null || veh.transform == null)
                return false;

            if ((human.transform.position - veh.transform.position).sqrMagnitude > 25.0f * 25.0f)
                return false;

            return !IsHumanSoldierAfk(human, now, 25.0f);
        }

        private static readonly Dictionary<int, float> _nextTargetedPlayerChatTime = new Dictionary<int, float>(16);
        private static readonly HashSet<int> _reusableNotifiedActors = new HashSet<int>();

        public static void EnsureLocalModVersionPublished()
        {
            try
            {
                if (!PhotonNetwork.InRoom || PhotonNetwork.CurrentRoom == null || PhotonNetwork.LocalPlayer == null)
                    return;

                IntPtr roomPtr = PhotonNetwork.CurrentRoom.Pointer;
                if (roomPtr == IntPtr.Zero)
                    return;

                _lastPublishedRoomPtr = roomPtr;
                _playerModdedCache.Clear();
                var props = new ExitGames.Client.Photon.Hashtable();
                props[(Il2CppSystem.String)"bh_ver"] = (Il2CppSystem.String)Plugin.PluginVersion;
                PhotonNetwork.LocalPlayer.SetCustomProperties(props);
            }
            catch { }
        }

        public static void InvalidatePlayerModdedCache(int actorNum = -1)
        {
            if (actorNum < 0)
                _playerModdedCache.Clear();
            else
                _playerModdedCache.Remove(actorNum);
        }

        /// <summary>
        /// Strictly returns true ONLY when <paramref name="player"/> is the local player or has explicitly
        /// published <c>"bh_ver"</c> in Photon CustomProperties. Unmodded vanilla clients return false.
        /// </summary>
        public static bool IsPhotonPlayerConfirmedModded(Photon.Realtime.Player player)
        {
            if (player == null)
                return false;

            try
            {
                if (player.IsLocal)
                    return true;

                int actorNum = player.ActorNumber;
                float now = Time.unscaledTime;
                if (_playerModdedCache.TryGetValue(actorNum, out var cached) && now < cached.ExpireTime)
                    return cached.HasMod;

                bool hasMod = false;
                var props = player.CustomProperties;
                if (props != null && props.ContainsKey((Il2CppSystem.String)"bh_ver"))
                    hasMod = true;

                if (_playerModdedCache.Count > 32)
                    _playerModdedCache.Clear();
                _playerModdedCache[actorNum] = (hasMod, now + 5.0f);
                return hasMod;
            }
            catch
            {
                return false;
            }
        }

        public static bool SendTargetedVanillaChatMessage(
            Photon.Realtime.Player targetPlayer,
            string message,
            float minPlayerInterval = 10.0f,
            bool bypassRpcBudget = false)
        {
            if (!IsInMultiplayerRoom() ||
                !IsMasterClient() ||
                targetPlayer == null ||
                targetPlayer.IsLocal ||
                string.IsNullOrEmpty(message))
            {
                return false;
            }

            try
            {
                int actorNum = targetPlayer.ActorNumber;
                float now = Time.unscaledTime;
                if (minPlayerInterval > 0f &&
                    _nextTargetedPlayerChatTime.TryGetValue(actorNum, out float nextAllowed) &&
                    now < nextAllowed)
                {
                    return false;
                }

                BattleLoader bl = BattleLoader.instance;
                if (bl == null || bl.photonView == null || PhotonNetwork.LocalPlayer == null)
                    return false;

                if (!bypassRpcBudget && !TryConsumeBotRpcBudget(0.20f, BotRpcPriority.Low))
                    return false;

                if (_nextTargetedPlayerChatTime.Count > 32)
                    _nextTargetedPlayerChatTime.Clear();
                if (minPlayerInterval > 0f)
                    _nextTargetedPlayerChatTime[actorNum] = now + minPlayerInterval;

                var rpcArgs = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Object>(2);
                rpcArgs[0] = PhotonNetwork.LocalPlayer.Cast<Il2CppSystem.Object>();
                rpcArgs[1] = (Il2CppSystem.String)message;
                bl.photonView.RPC("Chat_NewMessage", targetPlayer, rpcArgs);
                return true;
            }
            catch
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsSoldierInVehicleOrTransition(Soldier s)
        {
            return ReferenceEquals(s, null) ||
                   s.Pointer == IntPtr.Zero ||
                   IsOnVehicleFast(s) ||
                   IsEnteringVehicleFast(s) ||
                   IsExitingFromVehicleFast(s);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SyncSoldier GetCachedSoldierSyncher(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null))
                return null;

            SyncSoldier syn = h.Syncher;
            if (!ReferenceEquals(syn, null))
                return syn != null ? syn : null;

            if (!h.SyncherChecked)
            {
                syn = h.Ref.soldierSyncher;
                if (!ReferenceEquals(syn, null) && syn != null)
                {
                    h.Syncher = syn;
                    h.SyncherChecked = true;
                    return syn;
                }
                if (Time.time - h.CreatedAtTime >= 1.5f)
                    h.SyncherChecked = true;
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SyncVehicle GetCachedVehicleSyncher(VehicleFastHandles vh)
        {
            if (vh == null || ReferenceEquals(vh.Ref, null))
                return null;

            SyncVehicle syn = vh.Syncher;
            if (!ReferenceEquals(syn, null))
                return syn != null ? syn : null;

            if (!vh.SyncherChecked)
            {
                syn = vh.Ref.vehicleSyncher;
                if (!ReferenceEquals(syn, null) && syn != null)
                {
                    vh.Syncher = syn;
                    vh.SyncherChecked = true;
                    return syn;
                }
                if (Time.time - vh.CreatedAtTime >= 1.5f)
                    vh.SyncherChecked = true;
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsLocallyOwnedBot(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null))
                return false;

            int frame = FastFrameCount;
            if (h.LastOwnershipFrame == frame)
                return h.CachedIsLocallyOwnedBot;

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
                h.LastOwnershipFrame = frame;
                h.CachedIsLocallyOwnedBot = false;
                return false;
            }

            bool owned = !IsLocalPlayerFast(h.Ptr);
            if (owned && IsInMultiplayerRoom())
            {
                SyncSoldier syn = GetCachedSoldierSyncher(h);
                owned = ReferenceEquals(syn, null) || !IsUnityAlive(syn) || (IsOwnSyncherFast(syn) && !syn.controlled_by_player);
            }
            h.CachedIsLocallyOwnedBot = owned;
            h.LastOwnershipFrame = frame;
            return owned;
        }

        public static bool IsLocallyOwnedBot(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
                return false;
            return IsLocallyOwnedBot(GetOrCreateSoldierHandles(s));
        }

        public static bool IsLocallyOwnedSoldier(Soldier s)
        {
            if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
                return false;
            SoldierFastHandles h = GetOrCreateSoldierHandles(s);
            if (h == null || !IsAliveFast(h))
                return false;

            if (!IsInMultiplayerRoom())
                return true;

            SyncSoldier syn = GetCachedSoldierSyncher(h);
            return syn == null || IsOwnSyncherFast(syn);
        }

        public static bool IsLocallyOwnedVehicleSyncher(Vehicle v)
        {
            if (ReferenceEquals(v, null) || v.Pointer == IntPtr.Zero)
                return false;

            if (!IsInMultiplayerRoom())
                return true;

            VehicleFastHandles vh = GetOrCreateVehicleHandles(v);
            if (vh == null)
                return false;
            SyncVehicle syn = GetCachedVehicleSyncher(vh);
            return syn == null || IsOwnSyncherFast(syn);
        }

        public static bool IsLocallyOwnedVehicle(Vehicle v)
        {
            if (ReferenceEquals(v, null) || v.Pointer == IntPtr.Zero)
                return false;

            if (!IsInMultiplayerRoom())
                return v != null;

            VehicleFastHandles vh = GetOrCreateVehicleHandles(v);
            if (vh == null)
                return false;

            if (HasDriverAliveFast(v))
                return IsVehicleOwnedFast(v);

            SyncVehicle syn = GetCachedVehicleSyncher(vh);
            return syn == null || IsOwnSyncherFast(syn);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool RequiresTrainedVehicleCrew(VehicleFastHandles vh, Vehicle veh)
        {
            if (vh != null)
                return vh.IsTank || vh.IsAir || vh.IsPlane;
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return false;
            return veh.IsAirVehicle() || veh.TryCast<VehicleTank>() != null;
        }

        public static AIVehicle GetOrCacheAIVehicle(Vehicle veh, VehicleFastHandles vh = null)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return null;
            if (vh == null)
                vh = GetOrCreateVehicleHandles(veh);
            if (vh == null)
                return null;
            if (!vh.AiVehChecked)
            {
                vh.AiVehChecked = true;
                vh.AiVeh = veh.GetComponent<AIVehicle>();
            }
            return vh.AiVeh;
        }

        /// <summary>
        /// Checks whether the human player controlling <paramref name="s"/> has published the
        /// <c>"bh_ver"</c> Photon custom property (cached for 5s per ActorNumber).
        /// Returns true for local players/bots or on error so Host-assist only activates for confirmed unmodded remote players.
        /// </summary>
        public static bool IsPlayerRunningBattleHardened(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero)
                return true;

            try
            {
                SyncSoldier syncher = TryGetSoldierHandles(s.Pointer, out SoldierFastHandles ph)
                    ? GetCachedSoldierSyncher(ph)
                    : s.soldierSyncher;
                if (syncher == null || syncher.OwnSyncher)
                    return true;

                Photon.Realtime.Player controller = syncher.Controller ?? syncher.Owner;
                if (controller == null)
                    return true;

                return IsPhotonPlayerConfirmedModded(controller);
            }
            catch
            {
                return true;
            }
        }

        public enum BotRpcPriority : byte
        {
            Normal = 0,
            Low = 1
        }

        public static int ActiveSoldierHandlesCount => _soldierHandlesByPtr.Count;
        public static int ActiveVehicleHandlesCount => _vehicleHandlesByPtr.Count;
        public static int MoveOverridePreemptionsCount { get; private set; }
        public static int BotRpcBudgetGrantedCount { get; private set; }
        public static int BotRpcBudgetThrottledCount { get; private set; }
        public static int CachedMaxRemotePingMs { get; private set; } = -1;
        public static int CachedEffectiveMaxRttMs { get; private set; }
        public static float CachedCoopRpcCongestionScale { get; private set; } = 1.0f;

        private static readonly Dictionary<string, int> _caughtExceptionCountsBySite = new Dictionary<string, int>(32, StringComparer.Ordinal);
        public static int TotalCaughtPatchExceptions;
        public static string FirstCaughtPatchExceptionSite = string.Empty;
        public static int AnomalyZombieCount;
        public static int AnomalyPrisonerCount;
        public static int AnomalyMeleeCount;
        public static int AnomalySurrenderCount;
        public static int AnomalyRetreatStallCount;
        public static int AnomalyVehicleStuckCount;
        public static int AnomalyCrewRoleCount;
        public static int AnomalyArtyZoneCount;
        public static int CoverReservationsBlockedCount;
        public static int CoverStackSameNodePeak;
        public static int CoverStackClosePairsPeak;
        public static int CoverStackCloseSamples;
        public static int CoverStackAuditTicks;
        private static float _matchStartUnscaledTime = -1f;
        private static bool _matchEndSummaryEmitted;

        public static void ResetMatchTelemetryAndExceptions()
        {
            _caughtExceptionCountsBySite.Clear();
            TotalCaughtPatchExceptions = 0;
            FirstCaughtPatchExceptionSite = string.Empty;
            AnomalyZombieCount = 0;
            AnomalyPrisonerCount = 0;
            AnomalyMeleeCount = 0;
            AnomalySurrenderCount = 0;
            AnomalyRetreatStallCount = 0;
            AnomalyVehicleStuckCount = 0;
            AnomalyCrewRoleCount = 0;
            AnomalyArtyZoneCount = 0;
            CoverReservationsBlockedCount = 0;
            CoverStackSameNodePeak = 0;
            CoverStackClosePairsPeak = 0;
            CoverStackCloseSamples = 0;
            CoverStackAuditTicks = 0;
            _matchStartUnscaledTime = Time.unscaledTime;
            _matchEndSummaryEmitted = false;
            _baselineFrameDt = 0.0167f;
            _lastBaselineFrame = -1;
            _consecutivePingSkips = 0;
            _lastPingSkipEvalFrame = -1;
            _lastPingSkipEvalResult = false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ReportPatchException(string site, Exception ex)
        {
            TotalCaughtPatchExceptions++;
            if (ex == null)
                return;
            if (string.IsNullOrEmpty(site))
                site = "Unknown";

            int count;
            if (_caughtExceptionCountsBySite.TryGetValue(site, out int prev))
            {
                count = prev + 1;
            }
            else
            {
                if (_caughtExceptionCountsBySite.Count >= 64)
                    return;
                count = 1;
            }
            _caughtExceptionCountsBySite[site] = count;

            if (count == 1)
            {
                if (string.IsNullOrEmpty(FirstCaughtPatchExceptionSite))
                    FirstCaughtPatchExceptionSite = site;
                string topFrame = "";
                string st = ex.StackTrace;
                if (!string.IsNullOrEmpty(st))
                {
                    int nl = st.IndexOf('\n');
                    string firstLine = (nl >= 0 ? st.Substring(0, nl) : st).Trim();
                    if (firstLine.Length > 120)
                        firstLine = firstLine.Substring(0, 120);
                    if (!string.IsNullOrEmpty(firstLine))
                        topFrame = $" @ {firstLine}";
                }
                EnqueueAsyncLog(true, $"[PatchErr:{site}] {ex.GetType().Name}: {ex.Message}{topFrame}");
            }
            else if (count == 10 || count == 100 || count == 1000)
            {
                EnqueueAsyncLog(true, $"[PatchErr:{site}] count={count} (last: {ex.GetType().Name}: {ex.Message})");
            }
        }

        public static void EmitMatchEndHealthSummary()
        {
            if (_matchEndSummaryEmitted || !VisionConfig.EnableMod.Value)
                return;

            _matchEndSummaryEmitted = true;
            float dur = _matchStartUnscaledTime >= 0f
                ? Mathf.Max(0f, Time.unscaledTime - _matchStartUnscaledTime)
                : Mathf.Max(0f, Time.time);

            string errSuffix = string.Empty;
            if (TotalCaughtPatchExceptions > 0 && _caughtExceptionCountsBySite.Count > 0)
            {
                string s1 = null, s2 = null, s3 = null;
                int c1 = 0, c2 = 0, c3 = 0;
                foreach (var kv in _caughtExceptionCountsBySite)
                {
                    int v = kv.Value;
                    if (v > c1) { c3 = c2; s3 = s2; c2 = c1; s2 = s1; c1 = v; s1 = kv.Key; }
                    else if (v > c2) { c3 = c2; s3 = s2; c2 = v; s2 = kv.Key; }
                    else if (v > c3) { c3 = v; s3 = kv.Key; }
                }
                errSuffix = c3 > 0 ? $" ({s1}={c1},{s2}={c2},{s3}={c3})"
                    : c2 > 0 ? $" ({s1}={c1},{s2}={c2})"
                    : $" ({s1}={c1})";
            }

            EnqueueAsyncLog(
                false,
                $"[MatchSummary] Dur:{dur:F0}s | MaxFrame:{RollingMaxFrameMs:F1}ms Hitches:{TotalHitchesOver28ms} | PatchErrs:{TotalCaughtPatchExceptions}{errSuffix} | CovResvBlk:{CoverReservationsBlockedCount} CovStk:{CoverStackSameNodePeak}/{CoverStackClosePairsPeak}({CoverStackCloseSamples}/{CoverStackAuditTicks}) | Stuck:{VeteranAndTacticsPatches.FootBotUnsticksCount}/{VeteranAndTacticsPatches.TankRockUnsticksCount} Vault:{VeteranAndTacticsPatches.WallsVaulted}(Rej:{VeteranAndTacticsPatches.SlopedVaultsRejectedCount}) | Anoms[Zombie:{AnomalyZombieCount} Pris:{AnomalyPrisonerCount} Melee:{AnomalyMeleeCount} Surr:{AnomalySurrenderCount} RetStall:{AnomalyRetreatStallCount} VehStuck:{AnomalyVehicleStuckCount} CrewRole:{AnomalyCrewRoleCount} Arty:{AnomalyArtyZoneCount}] | BotRPC:{BotRpcBudgetGrantedCount}/{BotRpcBudgetThrottledCount}{GetCoopRpcTelemetrySuffix()}");

            EmergentRuntimeBridge.EmitTelemetrySummary("match_end");
        }

        public static string GetCoopRpcTelemetrySuffix()
        {
            return GetConnectedPlayerCount() > 1
                ? $" (RTT:{CachedEffectiveMaxRttMs}ms/{CachedCoopRpcCongestionScale:F1}x)"
                : string.Empty;
        }

        private static readonly int[] _remoteRttSampleScratch = new int[32];

        private static void ResetCoopRpcNetworkState()
        {
            BotRpcBudgetGrantedCount = 0;
            BotRpcBudgetThrottledCount = 0;
            _botRpcNormalTokens = 3.0f;
            _botRpcNormalLastRefillTime = 0f;
            _nextAllowedLowPriorityBotRpcTime = 0f;
            _nextCoopNetHealthSampleTime = 0f;
            _coopBaselineRttMs = -1f;
            _lastSampledResentReliableCommands = -1;
            _coopRecentResendsPerSec = 0f;
            CachedMaxRemotePingMs = -1;
            CachedEffectiveMaxRttMs = 0;
            CachedCoopRpcCongestionScale = 1.0f;
        }

        private static bool TryReadPlayerPingMs(Photon.Realtime.Player player, out short pingMs)
        {
            pingMs = -1;
            if (player == null)
                return false;

            try
            {
                var props = player.CustomProperties;
                if (props == null)
                    return false;

                if (_propKeyPingObj == null)
                    _propKeyPingObj = ((Il2CppSystem.String)"ping").Cast<Il2CppSystem.Object>();

                if (!props.ContainsKey(_propKeyPingObj))
                    return false;

                Il2CppSystem.Object raw = props[_propKeyPingObj];
                if (raw == null)
                    return false;

                try
                {
                    pingMs = raw.Unbox<short>();
                    return true;
                }
                catch
                {
                    if (short.TryParse(raw.ToString(), out pingMs))
                        return true;
                }
            }
            catch { }

            return false;
        }

        private static void RefreshCoopNetworkHealthIfDue()
        {
            float nowUnscaled = FastUnscaledTime;
            if (nowUnscaled < _nextCoopNetHealthSampleTime && _nextCoopNetHealthSampleTime - nowUnscaled <= 5.0f)
                return;

            float elapsed = _nextCoopNetHealthSampleTime > 0f
                ? Clamp(nowUnscaled - (_nextCoopNetHealthSampleTime - 1.5f), 0.25f, 10.0f)
                : 1.5f;
            _nextCoopNetHealthSampleTime = nowUnscaled + 1.5f;

            try
            {
                int localRelayPing = MaxInt(0, PhotonNetwork.GetPing());
                int maxRemoteOneWayMs = -1;
                int remoteCount = 0;

                var room = PhotonNetwork.CurrentRoom;
                var playersMap = room != null ? room.Players : null;
                if (playersMap != null)
                {
                    foreach (var kv in playersMap)
                    {
                        Photon.Realtime.Player p = kv.Value;
                        if (p == null || p.IsLocal)
                            continue;

                        if (TryReadPlayerPingMs(p, out short pPing) && pPing >= 0 && pPing <= 5000)
                        {
                            if (pPing > maxRemoteOneWayMs)
                                maxRemoteOneWayMs = pPing;
                            if (remoteCount < _remoteRttSampleScratch.Length)
                                _remoteRttSampleScratch[remoteCount++] = pPing * 2;
                        }
                    }
                }

                for (int i = 1; i < remoteCount; i++)
                {
                    int key = _remoteRttSampleScratch[i];
                    int j = i - 1;
                    while (j >= 0 && _remoteRttSampleScratch[j] > key)
                    {
                        _remoteRttSampleScratch[j + 1] = _remoteRttSampleScratch[j];
                        j--;
                    }
                    _remoteRttSampleScratch[j + 1] = key;
                }
                int medianRemoteRtt = remoteCount > 0 ? _remoteRttSampleScratch[(remoteCount - 1) / 2] : -1;

                CachedMaxRemotePingMs = maxRemoteOneWayMs;
                int effectiveRtt = remoteCount > 0
                    ? MaxInt(medianRemoteRtt, localRelayPing)
                    : localRelayPing;
                CachedEffectiveMaxRttMs = effectiveRtt;

                if (effectiveRtt > 0)
                {
                    if (_coopBaselineRttMs <= 0f)
                        _coopBaselineRttMs = effectiveRtt;
                    else if (effectiveRtt < _coopBaselineRttMs)
                        _coopBaselineRttMs = Lerp(_coopBaselineRttMs, effectiveRtt, 0.30f);
                    else
                        _coopBaselineRttMs = Min(effectiveRtt, _coopBaselineRttMs + 4.0f);
                }

                int curResends = PhotonNetwork.ResentReliableCommands;
                if (_lastSampledResentReliableCommands >= 0 && curResends >= _lastSampledResentReliableCommands)
                {
                    float instantResendRate = (curResends - _lastSampledResentReliableCommands) / elapsed;
                    _coopRecentResendsPerSec = instantResendRate > _coopRecentResendsPerSec
                        ? instantResendRate
                        : (_coopRecentResendsPerSec * 0.55f);
                }
                else
                {
                    _coopRecentResendsPerSec *= 0.55f;
                }
                _lastSampledResentReliableCommands = curResends;

                float rttInflation = _coopBaselineRttMs > 0f ? Max(0f, effectiveRtt - _coopBaselineRttMs) : 0f;
                float inflationScale = rttInflation <= 80f
                    ? 1.0f
                    : (1.0f + Clamp01((rttInflation - 80f) / 200f) * 1.5f);

                float hostRelayScale;
                if (localRelayPing <= 140)
                    hostRelayScale = 1.0f;
                else if (localRelayPing <= 320)
                    hostRelayScale = 1.0f + ((localRelayPing - 140f) / 180f) * 1.0f;
                else
                    hostRelayScale = 2.0f + Clamp01((localRelayPing - 320f) / 220f) * 1.0f;

                float resendScale = _coopRecentResendsPerSec <= 1.0f
                    ? 1.0f
                    : (1.0f + Clamp01((_coopRecentResendsPerSec - 1.0f) / 4.0f) * 2.0f);

                CachedCoopRpcCongestionScale = Clamp(
                    Max(inflationScale, Max(hostRelayScale, resendScale)),
                    1.0f,
                    3.5f);
            }
            catch
            {
                CachedCoopRpcCongestionScale = Clamp(CachedCoopRpcCongestionScale, 1.0f, 3.5f);
            }
        }

        /// <summary>
        /// Two-lane Co-op RPC pacer scaled by Photon Cloud room fan-out, median RTT inflation,
        /// host relay latency, and reliable command resends. Guarantees a Normal-priority combat/order
        /// floor (&gt;= 2/s) while isolating Low-priority ambient doors/chat/voice to shed only on real congestion.
        /// </summary>
        public static bool TryConsumeBotRpcBudget(float minInterval = 0.35f, BotRpcPriority priority = BotRpcPriority.Normal)
        {
            int players = GetConnectedPlayerCount();
            if (players <= 1)
            {
                BotRpcBudgetGrantedCount++;
                return true;
            }

            if (ShouldSkipBotCycleForNetworkPing())
            {
                BotRpcBudgetThrottledCount++;
                return false;
            }

            RefreshCoopNetworkHealthIfDue();

            int remotePlayers = MaxInt(1, players - 1);
            float fanoutScale = 1.0f + MinInt(remotePlayers - 1, 8) * 0.15f;
            float congestion = Clamp(CachedCoopRpcCongestionScale, 1.0f, 3.5f);
            float now = FastUnscaledTime;

            if (priority == BotRpcPriority.Low)
            {
                if (congestion >= 2.25f)
                {
                    BotRpcBudgetThrottledCount++;
                    return false;
                }

                if (_nextAllowedLowPriorityBotRpcTime > now + 5.0f)
                    _nextAllowedLowPriorityBotRpcTime = 0f;

                if (now < _nextAllowedLowPriorityBotRpcTime)
                {
                    BotRpcBudgetThrottledCount++;
                    return false;
                }

                _nextAllowedLowPriorityBotRpcTime = now + Clamp(minInterval * 1.15f * fanoutScale * congestion, 0.20f, 4.0f);
                BotRpcBudgetGrantedCount++;
                return true;
            }

            float maxBurst = congestion <= 1.50f ? 3.0f : 1.5f;
            float tokensPerSec = Max(2.0f, 1.0f / (0.125f * fanoutScale * congestion));

            if (_botRpcNormalLastRefillTime <= 0f || now < _botRpcNormalLastRefillTime || (now - _botRpcNormalLastRefillTime) > 10.0f)
            {
                _botRpcNormalTokens = maxBurst;
                _botRpcNormalLastRefillTime = now;
            }
            else
            {
                float dt = now - _botRpcNormalLastRefillTime;
                if (dt > 0f)
                {
                    _botRpcNormalTokens = Min(maxBurst, _botRpcNormalTokens + dt * tokensPerSec);
                    _botRpcNormalLastRefillTime = now;
                }
            }

            float cost = Clamp(minInterval / 0.35f, 0.60f, 1.60f);
            if (_botRpcNormalTokens < cost)
            {
                BotRpcBudgetThrottledCount++;
                return false;
            }

            _botRpcNormalTokens -= cost;
            BotRpcBudgetGrantedCount++;
            return true;
        }

        /// <summary>
        /// Returns true if any remote multiplayer human client's controlled soldier is within
        /// <paramref name="maxRadius"/> of <paramref name="worldPos"/> (cached 2 Hz scan, O(1) per call).
        /// Used so <c>Soldier.SyncSay</c> Photon RPCs are only sent when a remote player can actually hear the bot.
        /// </summary>
        public static bool IsNearAnyRemotePlayer(Vector3 worldPos, float maxRadius)
        {
            if (!IsMultiplayerWithRemotePlayers())
                return false;

            float now = Time.unscaledTime;
            if (now >= _nextRemotePlayerPosScanTime)
            {
                _nextRemotePlayerPosScanTime = now + 0.50f;
                _cachedRemotePlayerPositions.Clear();
                try
                {
                    var list = Creature.allCreatures;
                    if (list != null)
                    {
                        int count = list.Count;
                        for (int i = 0; i < count; i++)
                        {
                            Creature c = list[i];
                            if (c == null || !c.IsAlive)
                                continue;

                            Soldier s = c.TryCast<Soldier>();
                            if (s == null || s.Pointer == IntPtr.Zero)
                                continue;

                            SoldierFastHandles rh = TryGetSoldierHandles(s.Pointer, out SoldierFastHandles cachedRh) ? cachedRh : null;
                            Transform sTr = (rh != null && rh.Tr != null) ? rh.Tr : s.transform;
                            if (sTr == null)
                                continue;

                            SyncSoldier syncher = rh != null ? GetCachedSoldierSyncher(rh) : s.soldierSyncher;
                            if (syncher != null && !syncher.OwnSyncher && (syncher.controlled_by_player || s.IsPlayer()))
                            {
                                _cachedRemotePlayerPositions.Add(sTr.position);
                            }
                        }
                    }
                }
                catch { }
            }

            float maxSq = maxRadius * maxRadius;
            for (int i = 0; i < _cachedRemotePlayerPositions.Count; i++)
            {
                if ((_cachedRemotePlayerPositions[i] - worldPos).sqrMagnitude <= maxSq)
                    return true;
            }
            return false;
        }

    }
}
