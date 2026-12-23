using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using Il2CppInterop.Runtime;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    /// <summary>
    /// Single authoritative registry for all Photon custom event codes (<c>1..199</c>) raised by Battle Hardened.
    /// Prevents event-code collisions across features and Co-op network handlers.
    /// </summary>
    public static class CoopProtocol
    {
        public const byte GrenadeKickEventCode = 198;
        public const byte DeathAttributionEventCode = 197;
        public const byte CoopVehicleOrderEventCode = 196;
        public const byte FieldStabilizationEventCode = 195; // Reserved for v1.1.12 field casualty stabilization

        /// <summary>
        /// Returns true when <paramref name="code"/> falls within Photon PUN's user-reserved event range (<c>1..199</c>).
        /// </summary>
        public static bool IsValidCustomEventCode(byte code) => code >= 1 && code <= 199;
    }

    /// <summary>
    /// Central scene/match reset callback registry invoked when BattleManager restarts or changes scenes.
    /// </summary>
    public static class BattleStateRegistry
    {
        private static readonly List<Action> _sceneResetCallbacks = new List<Action>(16);
        private static readonly HashSet<string> _registeredKeys = new HashSet<string>(StringComparer.Ordinal);

        public static int RegisteredCount => _sceneResetCallbacks.Count;

        /// <summary>
        /// Registers an idempotent scene/battle reset callback under a unique <paramref name="key"/>.
        /// </summary>
        public static void RegisterSceneReset(string key, Action resetAction)
        {
            if (string.IsNullOrWhiteSpace(key) || resetAction == null)
                return;

            if (_registeredKeys.Add(key))
                _sceneResetCallbacks.Add(resetAction);
        }

        /// <summary>
        /// Executes all registered scene reset callbacks with isolated error handling per subscriber.
        /// </summary>
        public static void InvokeAllSceneResets()
        {
            for (int i = 0; i < _sceneResetCallbacks.Count; i++)
            {
                Action cb = _sceneResetCallbacks[i];
                if (cb == null)
                    continue;

                try
                {
                    cb();
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[BattleStateRegistry] Scene reset callback failed: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Declares the <see cref="CompatYieldFlags"/> domain governing a patch class; verified at build time
    /// to ensure every handler checks <see cref="ModCompat.IsEnabled"/> or <see cref="ModCompat.IsYielded"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    internal sealed class CompatDomainAttribute : Attribute
    {
        public CompatYieldFlags Flag { get; }

        public CompatDomainAttribute(CompatYieldFlags flag)
        {
            Flag = flag;
        }
    }

    /// <summary>
    /// Documents a static cache or state field intentionally retained across scene/battle transitions.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
    internal sealed class PersistentAcrossScenesAttribute : Attribute
    {
        public string Reason { get; }

        public PersistentAcrossScenesAttribute(string reason)
        {
            Reason = reason;
        }
    }

    // =========================================================================
    // Promoted v1.1.12 Actuator Arbiters & Shared NativeDetourHelper
    // =========================================================================

    public enum SoldierOrderPriority : byte
    {
        Vanilla = 0,
        EmergentTactical = 1,
        CasualtyStabilizeOrDrag = 2,
        GrenadeEvade = 3,
        VehicleRepairOrReboard = 4,
        PlayerOrder = 5
    }

    public struct SoldierOrderLease
    {
        public SoldierOrderPriority Priority;
        public float ExpireTime;
        public string Tag;
    }

    /// <summary>
    /// Single-authority zero-allocation arbitration contract for soldier destination/movement orders
    /// so repairmen, grenade evasion, casualty stabilization, and emergent tactics cannot overwrite one another.
    /// </summary>
    public static class SoldierOrderArbiter
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SoldierOrderPriority GetActivePriority(in SoldierOrderLease lease, float now)
        {
            return (lease.Priority != SoldierOrderPriority.Vanilla && now < lease.ExpireTime)
                ? lease.Priority
                : SoldierOrderPriority.Vanilla;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBlockedByHigherPriority(in SoldierOrderLease lease, SoldierOrderPriority requester, float now)
        {
            return GetActivePriority(in lease, now) > requester;
        }

        public static bool TryAcquire(
            ref SoldierOrderLease lease,
            SoldierOrderPriority priority,
            string tag,
            float now,
            float durationSec)
        {
            SoldierOrderPriority active = GetActivePriority(in lease, now);
            if (active > priority)
                return false;

            lease.Priority = priority;
            lease.ExpireTime = now + (durationSec > 0.05f ? durationSec : 0.05f);
            lease.Tag = tag;
            return true;
        }

        public static void Release(ref SoldierOrderLease lease, SoldierOrderPriority priority)
        {
            if (lease.Priority == priority)
                lease = default;
        }

        public static bool TryIssueCoverOrder(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            AiDestination dest,
            SoldierOrderPriority priority,
            string tag,
            float now,
            float leaseSec)
        {
            if (ReferenceEquals(soldier, null) || soldier.Pointer == IntPtr.Zero || h == null)
                return false;

            if (!TryAcquire(ref h.OrderLease, priority, tag, now, leaseSec))
                return false;

            soldier.CoverPosition(dest);
            return true;
        }

        public static bool TryIssueDirectMove(
            SoldierAI ai,
            AiCore.SoldierFastHandles h,
            Vector3 dest,
            float moveDuration,
            SoldierOrderPriority priority,
            string tag,
            float now,
            float leaseSec)
        {
            if (ReferenceEquals(ai, null) || ai.Pointer == IntPtr.Zero || h == null)
                return false;

            if (!TryAcquire(ref h.OrderLease, priority, tag, now, leaseSec))
                return false;

            ai.MoveDirectlyToward(dest, moveDuration);
            return true;
        }
    }

    public enum SoldierStancePriority : byte
    {
        Vanilla = 0,
        OutOfCombatStand = 1,
        TacticalCoverOrCombat = 2,
        ArmorOrSuppressionDuck = 3,
        BandagingOrStabilize = 4,
        MovementOverrideOrVault = 5,
        EmergencyReflex = 6
    }

    public struct SoldierStanceLease
    {
        public SoldierStancePriority Priority;
        public SoldierPose Pose;
        public float ExpireTime;
    }

    /// <summary>
    /// Single-authority zero-allocation arbitration contract for soldier stance/pose writes
    /// so lower-priority lifts and tactical updates cannot clobber active emergency, movement, or bandaging poses.
    /// </summary>
    public static class SoldierStanceArbiter
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SoldierStancePriority GetActivePriority(in SoldierStanceLease lease, float now)
        {
            return (lease.Priority != SoldierStancePriority.Vanilla && now < lease.ExpireTime)
                ? lease.Priority
                : SoldierStancePriority.Vanilla;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBlockedByHigherPriority(in SoldierStanceLease lease, SoldierStancePriority requester, float now)
        {
            return GetActivePriority(in lease, now) > requester;
        }

        public static bool TryAcquire(
            ref SoldierStanceLease lease,
            SoldierStancePriority priority,
            SoldierPose pose,
            float now,
            float durationSec)
        {
            if (GetActivePriority(in lease, now) > priority)
                return false;

            lease.Priority = priority;
            lease.Pose = pose;
            lease.ExpireTime = CoverAndStancePolicy.ComputeMergedStanceLeaseExpire(lease.ExpireTime, now, durationSec);
            return true;
        }

        public static void Release(ref SoldierStanceLease lease, SoldierStancePriority priority)
        {
            if (lease.Priority == priority)
                lease = default;
        }
    }

    /// <summary>
    /// Single-authority coordination contract for vehicle crew seat assignments, player seat locks,
    /// human vehicle takeovers, and transport crew swaps.
    /// </summary>
    public static class VehicleSeatArbiter
    {
        private static int _autoSeatPromotionDepth;

        public static bool IsInAutoSeatPromotion => _autoSeatPromotionDepth > 0;

        public static void BeginAutoSeatPromotion()
        {
            _autoSeatPromotionDepth++;
        }

        public static void EndAutoSeatPromotion()
        {
            if (_autoSeatPromotionDepth > 0)
                _autoSeatPromotionDepth--;
        }

        public static void MarkPlayerSeatOrder(Soldier s, Vehicle v, int seatIdx, float now, float durationSec = 90.0f)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return;

            h.LockedSeatIndex = seatIdx;
            h.LockedSeatVehiclePtr = v != null ? v.Pointer : IntPtr.Zero;
            h.LockedSeatUntil = seatIdx >= 0 && h.LockedSeatVehiclePtr != IntPtr.Zero
                ? now + (durationSec > 1.0f ? durationSec : 90.0f)
                : 0f;
        }

        public static void ClearPlayerSeatOrder(Soldier s)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null)
                return;

            h.LockedSeatIndex = -1;
            h.LockedSeatVehiclePtr = IntPtr.Zero;
            h.LockedSeatUntil = 0f;
        }

        public static bool IsSeatLockedByPlayer(Soldier s, Vehicle v, float now)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h == null || v == null || v.Pointer == IntPtr.Zero)
                return false;

            if (h.LockedSeatVehiclePtr != v.Pointer || h.LockedSeatIndex < 0 || now >= h.LockedSeatUntil)
                return false;

            Seats assigned = s != null ? s.currentVehicleSeat : null;
            if (assigned == null || v.seats == null || h.LockedSeatIndex >= v.seats.Length)
                return false;

            return ReferenceEquals(v.seats[h.LockedSeatIndex], assigned) ||
                   (v.seats[h.LockedSeatIndex] != null && v.seats[h.LockedSeatIndex].Pointer == assigned.Pointer);
        }
    }

    public enum VehicleMotionPriority : byte
    {
        VanillaDrive = 0,
        StandoffHold = 1,
        ArmorFacingPivot = 2,
        BoardingWait = 3,
        RoadkillBrake = 4,
        Unstuck = 5
    }

    public struct VehicleMotionLease
    {
        public VehicleMotionPriority Priority;
        public float ExpireTime;
        public float PivotStartTime;
        public float PivotCooldownUntil;
    }

    /// <summary>
    /// Single-authority arbitration contract for tracked/wheeled vehicle movement overrides
    /// (unstuck, roadkill braking, crew boarding wait, hull armor pivot, and standoff holds) with a pivot timeout watchdog.
    /// </summary>
    public static class VehicleMotionArbiter
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static VehicleMotionPriority GetActivePriority(in VehicleMotionLease lease, float now)
        {
            return (lease.Priority != VehicleMotionPriority.VanillaDrive && now < lease.ExpireTime)
                ? lease.Priority
                : VehicleMotionPriority.VanillaDrive;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsBlockedByHigherPriority(in VehicleMotionLease lease, VehicleMotionPriority requester, float now)
        {
            return GetActivePriority(in lease, now) > requester;
        }

        public static bool TryAcquire(
            ref VehicleMotionLease lease,
            VehicleMotionPriority priority,
            float now,
            float durationSec)
        {
            VehicleMotionPriority active = GetActivePriority(in lease, now);
            if (active > priority)
                return false;

            lease.Priority = priority;
            lease.ExpireTime = now + (durationSec > 0.05f ? durationSec : 0.05f);
            return true;
        }

        public static void Release(ref VehicleMotionLease lease, VehicleMotionPriority priority)
        {
            if (lease.Priority == priority)
            {
                lease.Priority = VehicleMotionPriority.VanillaDrive;
                lease.ExpireTime = 0f;
            }
        }

        public static bool BeginOrCheckPivotWatchdog(
            ref VehicleMotionLease lease,
            float now,
            float maxPivotSec = Logic.ArmorFacingAndBailoutPolicy.DefaultPivotTimeoutSeconds,
            float yieldCooldownSec = Logic.ArmorFacingAndBailoutPolicy.DefaultPivotCooldownSeconds)
        {
            if (now < lease.PivotCooldownUntil)
                return false;

            if (lease.PivotStartTime <= 0f)
            {
                lease.PivotStartTime = now;
                return true;
            }

            if (Logic.ArmorFacingAndBailoutPolicy.ShouldTimeoutHullPivot(lease.PivotStartTime, now, maxPivotSec))
            {
                lease.PivotStartTime = 0f;
                lease.PivotCooldownUntil = now + (yieldCooldownSec > 0.5f ? yieldCooldownSec : 4.0f);
                Release(ref lease, VehicleMotionPriority.ArmorFacingPivot);
                return false;
            }

            return true;
        }

        public static void ResetPivotWatchdog(ref VehicleMotionLease lease)
        {
            lease.PivotStartTime = 0f;
        }
    }

    /// <summary>
    /// Shared Win64 IL2CPP <see cref="INativeDetour"/> resolver and installer eliminating duplicated
    /// reflection/method-pointer boilerplate across hot hook modules.
    /// </summary>
    internal static class NativeDetourHelper
    {
        internal static bool TryInstall<TTarget, TDelegate>(
            string nativeMethodInfoFieldName,
            string methodName,
            string returnTypeName,
            TDelegate callback,
            ref INativeDetour detourSlot,
            ref TDelegate delegateSlot,
            ref TDelegate origSlot,
            params string[] paramTypeNames)
            where TDelegate : Delegate
        {
            return TryInstall(
                typeof(TTarget),
                nativeMethodInfoFieldName,
                methodName,
                returnTypeName,
                callback,
                ref detourSlot,
                ref delegateSlot,
                ref origSlot,
                paramTypeNames);
        }

        internal static bool TryInstall<TDelegate>(
            Type targetType,
            string nativeMethodInfoFieldName,
            string methodName,
            string returnTypeName,
            TDelegate callback,
            ref INativeDetour detourSlot,
            ref TDelegate delegateSlot,
            ref TDelegate origSlot,
            params string[] paramTypeNames)
            where TDelegate : Delegate
        {
            if (detourSlot != null && origSlot != null)
                return true;

            try
            {
                if (targetType == null || !OperatingSystem.IsWindows() || IntPtr.Size != 8)
                    return false;

                RuntimeHelpers.RunClassConstructor(targetType.TypeHandle);
                FieldInfo fi = targetType.GetField(
                    nativeMethodInfoFieldName,
                    BindingFlags.NonPublic | BindingFlags.Static);
                IntPtr methodInfoPtr = fi != null ? (IntPtr)fi.GetValue(null) : IntPtr.Zero;
                if (methodInfoPtr == IntPtr.Zero)
                {
                    IntPtr cls = AiCore.ResolveIl2CppClassPtr(targetType);
                    if (cls != IntPtr.Zero)
                        methodInfoPtr = IL2CPP.GetIl2CppMethod(cls, false, methodName, returnTypeName, paramTypeNames ?? Array.Empty<string>());
                }
                if (methodInfoPtr == IntPtr.Zero)
                    return false;

                IntPtr fnPtr = Marshal.ReadIntPtr(methodInfoPtr);
                if (!AiCore.IsNativeDetourSafeToInstall(fnPtr))
                    return false;

                delegateSlot = callback;
                detourSlot = INativeDetour.CreateAndApply(fnPtr, delegateSlot, out TDelegate localOrig);
                origSlot = localOrig;
                return detourSlot != null && origSlot != null;
            }
            catch
            {
                return false;
            }
        }
    }
}
