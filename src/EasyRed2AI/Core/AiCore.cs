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
    /// <summary>
    /// Marks a patch class that installs a direct IL2CPP <c>INativeDetour</c> (via <c>InstallNativeDetour</c>)
    /// while optionally retaining a Harmony fallback when <c>shared &gt; 1</c> native folding applies.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    internal sealed class NativeDetourTargetAttribute : Attribute
    {
        public Type TargetType { get; }
        public string MethodName { get; }
        public Type[] ArgTypes { get; }

        public NativeDetourTargetAttribute(Type targetType, string methodName, params Type[] argTypes)
        {
            TargetType = targetType;
            MethodName = methodName;
            ArgTypes = argTypes;
        }
    }

    /// <summary>
    /// Shared core dependency layer for EasyRed2HumanAI.
    /// Centralizes Photon Co-op ownership checks, global bot RPC rate-limiting,
    /// solid-environment raycasts (ResourcesManager.groundMask), overhead ceiling caching,
    /// deterministic hashing, and dictionary/hashset memory hygiene.
    /// </summary>
    public static partial class AiCore
    {
        public const float Rad2Deg = 57.2957795f;
        public const float Deg2Rad = 0.0174532924f;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate float IcallGetFloatDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int IcallGetIntDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate byte IcallGetBoolObjDelegate(IntPtr objPtr);

        private static bool _unityICallsResolved;
        private static IcallGetFloatDelegate _icallDeltaTime;
        private static IcallGetFloatDelegate _icallUnscaledDeltaTime;
        private static IcallGetFloatDelegate _icallTimeScale;
        private static IcallGetIntDelegate _icallFrameCount;
        private static IcallGetIntDelegate _icallScreenWidth;
        private static IcallGetIntDelegate _icallScreenHeight;
        private static IcallGetBoolObjDelegate _icallGameObjectActiveSelf;
        private static IcallGetBoolObjDelegate _icallBehaviourEnabled;
        private static IcallGetBoolObjDelegate _icallBehaviourIsActiveAndEnabled;

        private static T ResolveIcallDelegate<T>(string name) where T : Delegate
        {
            try
            {
                IntPtr fn = IL2CPP.il2cpp_resolve_icall(name);
                if (fn != IntPtr.Zero)
                    return Marshal.GetDelegateForFunctionPointer<T>(fn);
            }
            catch { }
            return null;
        }

        internal static void EnsureUnityICallsResolved()
        {
            if (_unityICallsResolved)
                return;
            _unityICallsResolved = true;

            _icallDeltaTime = ResolveIcallDelegate<IcallGetFloatDelegate>("UnityEngine.Time::get_deltaTime");
            _icallUnscaledDeltaTime = ResolveIcallDelegate<IcallGetFloatDelegate>("UnityEngine.Time::get_unscaledDeltaTime");
            _icallTimeScale = ResolveIcallDelegate<IcallGetFloatDelegate>("UnityEngine.Time::get_timeScale");
            _icallFrameCount = ResolveIcallDelegate<IcallGetIntDelegate>("UnityEngine.Time::get_frameCount");
            _icallScreenWidth = ResolveIcallDelegate<IcallGetIntDelegate>("UnityEngine.Screen::get_width");
            _icallScreenHeight = ResolveIcallDelegate<IcallGetIntDelegate>("UnityEngine.Screen::get_height");
            _icallGameObjectActiveSelf = ResolveIcallDelegate<IcallGetBoolObjDelegate>("UnityEngine.GameObject::get_activeSelf");
            _icallBehaviourEnabled = ResolveIcallDelegate<IcallGetBoolObjDelegate>("UnityEngine.Behaviour::get_enabled");
            _icallBehaviourIsActiveAndEnabled = ResolveIcallDelegate<IcallGetBoolObjDelegate>("UnityEngine.Behaviour::get_isActiveAndEnabled");
        }

        public static float FastTime
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (float)Time.timeAsDouble;
        }

        public static float FastUnscaledTime
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (float)Time.unscaledTimeAsDouble;
        }

        public static float FastTimeSinceLevelLoad
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Time.timeSinceLevelLoad;
        }

        public static float FastDeltaTime
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (!_unityICallsResolved) EnsureUnityICallsResolved();
                return _icallDeltaTime != null ? _icallDeltaTime() : Time.deltaTime;
            }
        }

        public static float FastUnscaledDeltaTime
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (!_unityICallsResolved) EnsureUnityICallsResolved();
                return _icallUnscaledDeltaTime != null ? _icallUnscaledDeltaTime() : Time.unscaledDeltaTime;
            }
        }

        public static float FastTimeScale
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (!_unityICallsResolved) EnsureUnityICallsResolved();
                return _icallTimeScale != null ? _icallTimeScale() : Time.timeScale;
            }
        }

        public static int FastFrameCount
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (!_unityICallsResolved) EnsureUnityICallsResolved();
                return _icallFrameCount != null ? _icallFrameCount() : Time.frameCount;
            }
        }

        public static int FastScreenWidth
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (!_unityICallsResolved) EnsureUnityICallsResolved();
                return _icallScreenWidth != null ? _icallScreenWidth() : Screen.width;
            }
        }

        public static int FastScreenHeight
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if (!_unityICallsResolved) EnsureUnityICallsResolved();
                return _icallScreenHeight != null ? _icallScreenHeight() : Screen.height;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool FastActiveSelf(GameObject go)
        {
            if (ReferenceEquals(go, null))
                return false;
            IntPtr ptr = go.Pointer;
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetObjectCachedPtr <= 0)
                return go != null && go.activeSelf;
            if (Marshal.ReadIntPtr(ptr + _offsetObjectCachedPtr) == IntPtr.Zero)
                return false;
            if (!_unityICallsResolved)
                EnsureUnityICallsResolved();
            return _icallGameObjectActiveSelf != null ? _icallGameObjectActiveSelf(ptr) != 0 : go.activeSelf;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool FastEnabled(Behaviour b)
        {
            if (ReferenceEquals(b, null))
                return false;
            IntPtr ptr = b.Pointer;
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetObjectCachedPtr <= 0)
                return b != null && b.enabled;
            if (Marshal.ReadIntPtr(ptr + _offsetObjectCachedPtr) == IntPtr.Zero)
                return false;
            if (!_unityICallsResolved)
                EnsureUnityICallsResolved();
            return _icallBehaviourEnabled != null ? _icallBehaviourEnabled(ptr) != 0 : b.enabled;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool FastActiveAndEnabled(Behaviour b)
        {
            if (ReferenceEquals(b, null))
                return false;
            IntPtr ptr = b.Pointer;
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetObjectCachedPtr <= 0)
                return b != null && b.isActiveAndEnabled;
            if (Marshal.ReadIntPtr(ptr + _offsetObjectCachedPtr) == IntPtr.Zero)
                return false;
            if (!_unityICallsResolved)
                EnsureUnityICallsResolved();
            return _icallBehaviourIsActiveAndEnabled != null ? _icallBehaviourIsActiveAndEnabled(ptr) != 0 : b.isActiveAndEnabled;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 FastGetPosition(Transform tr)
        {
            if (!IsUnityAlive(tr))
                return VecZero;
            tr.GetPositionAndRotation(out Vector3 pos, out _);
            return pos;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion FastGetRotation(Transform tr)
        {
            if (!IsUnityAlive(tr))
                return QuatIdentity;
            tr.GetPositionAndRotation(out _, out Quaternion rot);
            return rot;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 QuaternionForward(in Quaternion q)
        {
            float fx = 2f * (q.x * q.z + q.w * q.y);
            float fy = 2f * (q.y * q.z - q.w * q.x);
            float fz = 1f - 2f * (q.x * q.x + q.y * q.y);
            return Vec3(fx, fy, fz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 QuaternionRight(in Quaternion q)
        {
            float rx = 1f - 2f * (q.y * q.y + q.z * q.z);
            float ry = 2f * (q.x * q.y + q.w * q.z);
            float rz = 2f * (q.x * q.z - q.w * q.y);
            return Vec3(rx, ry, rz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 QuaternionUp(in Quaternion q)
        {
            float ux = 2f * (q.x * q.y - q.w * q.z);
            float uy = 1f - 2f * (q.x * q.x + q.z * q.z);
            float uz = 2f * (q.y * q.z + q.w * q.x);
            return Vec3(ux, uy, uz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 FastGetForward(Transform tr)
        {
            if (!IsUnityAlive(tr))
                return VecForward;
            tr.GetPositionAndRotation(out _, out Quaternion rot);
            return QuaternionForward(in rot);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 FastGetRight(Transform tr)
        {
            if (!IsUnityAlive(tr))
                return VecRight;
            tr.GetPositionAndRotation(out _, out Quaternion rot);
            return QuaternionRight(in rot);
        }

        public static readonly Vector3 VecZero = default;
        public static readonly Vector3 VecUp = Vec3(0f, 1f, 0f);
        public static readonly Vector3 VecDown = Vec3(0f, -1f, 0f);
        public static readonly Vector3 VecForward = Vec3(0f, 0f, 1f);
        public static readonly Vector3 VecRight = Vec3(1f, 0f, 0f);
        public static readonly Quaternion QuatIdentity = Quat(0f, 0f, 0f, 1f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Vec3(float x, float y, float z)
        {
            Vector3 v = default;
            v.x = x;
            v.y = y;
            v.z = z;
            return v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 ReadVector3Native(IntPtr basePtr, int offset)
        {
            if (basePtr == IntPtr.Zero)
                return VecZero;
            IntPtr addr = basePtr + offset;
            return Vec3(
                BitConverter.Int32BitsToSingle(Marshal.ReadInt32(addr)),
                BitConverter.Int32BitsToSingle(Marshal.ReadInt32(addr + 4)),
                BitConverter.Int32BitsToSingle(Marshal.ReadInt32(addr + 8)));
        }

        public static bool TryResolveFieldOffset(Type type, string nativeFieldInfoPtrName, out int offset)
        {
            offset = -1;
            if (type == null || string.IsNullOrEmpty(nativeFieldInfoPtrName))
                return false;
            try
            {
                RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                FieldInfo fi = type.GetField(nativeFieldInfoPtrName, BindingFlags.NonPublic | BindingFlags.Static);
                if (fi == null)
                    return false;
                IntPtr fieldPtr = (IntPtr)fi.GetValue(null);
                if (fieldPtr == IntPtr.Zero)
                    return false;
                long rawOff = IL2CPP.il2cpp_field_get_offset(fieldPtr);
                if (rawOff > 0 && rawOff < 0x10000)
                {
                    offset = (int)rawOff;
                    return true;
                }
            }
            catch { }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsNativeDetourSafeToInstall(IntPtr fnPtr)
        {
            if (VisionConfig.EnableNativeDetours != null && !VisionConfig.EnableNativeDetours.Value)
                return false;
            if (!ModCompat.IsEnabled(VisionConfig.EnableNativeDetours, CompatYieldFlags.NativeDetours))
                return false;
            if (!OperatingSystem.IsWindows() || IntPtr.Size != 8 || fnPtr == IntPtr.Zero)
                return false;
            try
            {
                byte b0 = Marshal.ReadByte(fnPtr);
                // Avoid double-detouring a native prologue already patched by an earlier plugin's Funchook/HarmonyX jump.
                if (b0 == 0xE9 || (b0 == 0xFF && Marshal.ReadByte(fnPtr + 1) == 0x25))
                    return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsMethodPatchedByOtherMod(MethodBase method, out string conflictOwner)
        {
            conflictOwner = null;
            if (method == null)
                return false;

            try
            {
                Patches pInfo = HarmonyLib.Harmony.GetPatchInfo(method);
                if (pInfo == null || pInfo.Owners == null || pInfo.Owners.Count == 0)
                    return false;

                for (int i = 0; i < pInfo.Owners.Count; i++)
                {
                    string owner = pInfo.Owners[i];
                    if (!string.IsNullOrEmpty(owner) &&
                        !string.Equals(owner, Plugin.PluginGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        conflictOwner = owner;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool CanInstallSmartNativeDetour(Type patchClass, out string conflictOwner)
        {
            conflictOwner = null;
            if (patchClass == null)
                return false;

            try
            {
                var hpAttr = (HarmonyPatch)Attribute.GetCustomAttribute(patchClass, typeof(HarmonyPatch), false);
                HarmonyMethod hm = hpAttr?.info;
                if (hm == null || hm.declaringType == null || string.IsNullOrEmpty(hm.methodName))
                    return true;

                const BindingFlags allMembers =
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

                if (hm.methodType == MethodType.Getter)
                {
                    PropertyInfo prop = hm.declaringType.GetProperty(hm.methodName, allMembers);
                    MethodBase getter = prop != null ? prop.GetGetMethod(true) : null;
                    return !IsMethodPatchedByOtherMod(getter, out conflictOwner);
                }

                if (hm.argumentTypes != null && hm.argumentTypes.Length > 0)
                {
                    MethodBase exact = hm.declaringType.GetMethod(hm.methodName, allMembers, null, hm.argumentTypes, null);
                    return !IsMethodPatchedByOtherMod(exact, out conflictOwner);
                }

                MethodInfo[] methods = hm.declaringType.GetMethods(allMembers);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (string.Equals(m.Name, hm.methodName, StringComparison.Ordinal) &&
                        IsMethodPatchedByOtherMod(m, out conflictOwner))
                    {
                        return false;
                    }
                }
            }
            catch { }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion Quat(float x, float y, float z, float w)
        {
            Quaternion q = default;
            q.x = x;
            q.y = y;
            q.z = z;
            q.w = w;
            return q;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecAdd(in Vector3 a, in Vector3 b) => Vec3(a.x + b.x, a.y + b.y, a.z + b.z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecSub(in Vector3 a, in Vector3 b) => Vec3(a.x - b.x, a.y - b.y, a.z - b.z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecScale(in Vector3 a, float s) => Vec3(a.x * s, a.y * s, a.z * s);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecAddScaled(in Vector3 a, in Vector3 dir, float s) => Vec3(a.x + dir.x * s, a.y + dir.y * s, a.z + dir.z * s);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecSqrMag(in Vector3 v) => v.x * v.x + v.y * v.y + v.z * v.z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecMag(in Vector3 v) => MathF.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecDistSq(in Vector3 a, in Vector3 b)
        {
            float dx = a.x - b.x;
            float dy = a.y - b.y;
            float dz = a.z - b.z;
            return dx * dx + dy * dy + dz * dz;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecDist(in Vector3 a, in Vector3 b) => MathF.Sqrt(VecDistSq(in a, in b));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecHorizDistSq(in Vector3 a, in Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecDot(in Vector3 a, in Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecNorm(in Vector3 v)
        {
            float mSq = v.x * v.x + v.y * v.y + v.z * v.z;
            if (mSq <= 1e-10f)
                return VecZero;
            float inv = 1f / MathF.Sqrt(mSq);
            return Vec3(v.x * inv, v.y * inv, v.z * inv);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecLerp(in Vector3 a, in Vector3 b, float t)
        {
            t = Clamp01(t);
            return Vec3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecAngle(in Vector3 a, in Vector3 b)
        {
            float denom = MathF.Sqrt((a.x * a.x + a.y * a.y + a.z * a.z) * (b.x * b.x + b.y * b.y + b.z * b.z));
            if (denom < 1e-15f)
                return 0f;
            float cos = Clamp((a.x * b.x + a.y * b.y + a.z * b.z) / denom, -1f, 1f);
            return MathF.Acos(cos) * Rad2Deg;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float VecHorizAngle(in Vector3 a, in Vector3 b)
        {
            float lenSq = (a.x * a.x + a.z * a.z) * (b.x * b.x + b.z * b.z);
            if (lenSq < 1e-8f)
                return 0f;
            float cos = Clamp((a.x * b.x + a.z * b.z) / MathF.Sqrt(lenSq), -1f, 1f);
            return MathF.Acos(cos) * Rad2Deg;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float DeltaAngle(float current, float target)
        {
            float d = (target - current) % 360f;
            if (d < 0f) d += 360f;
            if (d > 180f) d -= 360f;
            return d;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 VecRotateY(in Vector3 v, float degrees)
        {
            float rad = degrees * Deg2Rad;
            float sin = MathF.Sin(rad);
            float cos = MathF.Cos(rad);
            return Vec3(v.x * cos + v.z * sin, v.y, -v.x * sin + v.z * cos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InverseLerp(float a, float b, float v)
        {
            float d = b - a;
            if (MathF.Abs(d) < 1e-12f)
                return 0f;
            return Clamp01((v - a) / d);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int RoundToInt(float v) => (int)MathF.Round(v);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Abs(float v) => v < 0f ? -v : v;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Min(float a, float b) => a < b ? a : b;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int MinInt(int a, int b) => a < b ? a : b;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Max(float a, float b) => a > b ? a : b;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int MaxInt(int a, int b) => a > b ? a : b;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Sqrt(float v) => MathF.Sqrt(v);
        private static int _cachedSolidEnvMask;
        private static int _cachedMovementObstacleMask;
        private static int _cachedSmokeOcclusionMask;
        private static IntPtr _cachedWaterInstancePtr;
        private static Renderer _cachedWaterRenderer;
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
        private static int _lastHeavyWorkFrame = -1;
        private static int _lastDirectorWorkFrame = -1;
        private static int _lastDebugLogWriteFrame = -1;
        [ThreadStatic]
        private static StringBuilder _sharedLogBuilder;
        private static readonly List<IntPtr> _sharedPruneBuffer = new List<IntPtr>(256);
        private static readonly Dictionary<IntPtr, Vehicle> _turretVehicleCache = new Dictionary<IntPtr, Vehicle>(64);
        private static readonly Dictionary<IntPtr, (IntPtr TurretPtr, Turret Obj)> _turretByAiPtr = new Dictionary<IntPtr, (IntPtr TurretPtr, Turret Obj)>(64);
        private static readonly Dictionary<IntPtr, TurretAI> _turretAiByPtr = new Dictionary<IntPtr, TurretAI>(64);
        private static readonly Dictionary<IntPtr, TurretFastTraits> _turretTraitsCache = new Dictionary<IntPtr, TurretFastTraits>(96);
        private static readonly Dictionary<long, bool> _ceilingCache = new Dictionary<long, bool>(512);
        private static readonly Dictionary<long, bool> _bridgeCellCache = new Dictionary<long, bool>(512);
        private static readonly Dictionary<IntPtr, bool> _terrainColliderCache = new Dictionary<IntPtr, bool>(64);
        internal struct ColliderEnvMeta
        {
            public bool IsVehicle;
            public IntPtr RootPtr;
        }
        private static readonly Dictionary<IntPtr, ColliderEnvMeta> _vehicleColliderCache = new Dictionary<IntPtr, ColliderEnvMeta>(256);
        private static readonly Dictionary<int, ColliderEnvMeta> _vehicleColliderCacheById = new Dictionary<int, ColliderEnvMeta>(256);
        private static Il2CppSystem.Collections.Generic.List<AiDestination> _sharedOctreeCoverResults;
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
            public Vector3 WatchdogAnchorPos;
            public float WatchdogStationarySince;
            public float NextAnomalyAlertTime;
            public Vector3 LastHumanActivePos;
            public float LastHumanActiveYaw;
            public float LastHumanActiveTime;
            public float NextWitnessReactTime;
            public bool InSmokeCached;
            public float NextInSmokeCheckTime;
            public float CachedVoiceBasePitch;
            public uint VoiceLineCounter;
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

            internal BotMoveOverrideState MoveOverride;
            internal SoldierVeterancyState Veterancy;
            internal SoldierVisionState Vision;
            internal SoldierStanceState Stance;
            internal SoldierCombatState Combat;
            internal SoldierGoapState Goap;
            internal EmergentEngine.SoldierEmergentState Emergent;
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
        }

        internal struct SoldierStanceState
        {
            public float StanceDropHoldFireUntil;
            public float NextStanceDropAllowed;
            public float CombatStanceHoldUntil;
            public float CombatCrouchLockUntil;
            public float NoProneUntil;
            public float NextWallCheckTime;
            public float WallBlockedUntil;
            public float PeekRestoreTime;
            public float NextPeekAllowedTime;
            public float PoseLockUntil;
            public float BipodStandUntil;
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
        }

        internal struct SoldierCombatState
        {
            public float NextFFCheckTime;
            public float FFBlockedUntil;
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
            public IntPtr LastBayonetCheckedGunPtr;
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
                h.MoveOverride = default;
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

            public int UnstickLastFrame = -1;
            public bool UnstickApplyForce;
            public Vector3 UnstickForceVec;
            public float HighCenteredDuration;
            public float NextUnstickCountTime;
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

        private static readonly Dictionary<string, string> _internedFactions = new Dictionary<string, string>(16, StringComparer.Ordinal);
        private static readonly Dictionary<(string, string), bool> _sameSideFactionCache = new Dictionary<(string, string), bool>(32);
        private static readonly Dictionary<(string, string), bool> _enemyFactionCache = new Dictionary<(string, string), bool>(32);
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
        private static int _mpRoomStateFrame = -1;
        private static bool _mpInRoomCached;
        private static bool _mpIsMasterCached = true;

        private static float _nextLocalPlayerRadioHintTime;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string InternFaction(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;
            if (_internedFactions.TryGetValue(raw, out string canonical))
                return canonical;
            _internedFactions[raw] = raw;
            return raw;
        }

        public static bool IsAsymmetricDefender(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;
            return IsAsymmetricDefender(GetCachedFaction(soldier));
        }

        public static bool IsAsymmetricDefender(string faction)
        {
            if (string.IsNullOrEmpty(faction))
                return false;
            BattleData bd = BattleManager.GetCurrentBattleData();
            return bd != null &&
                   bd.invadersTickets > 0 &&
                   !bd.IsInvaderFaction(faction);
        }

        /// <summary>
        /// Returns true when <paramref name="faction"/> is null/empty or the non-combatant <c>Civilian</c> sentinel.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsNeutralFaction(string faction)
        {
            return string.IsNullOrEmpty(faction) || string.Equals(faction, "Civilian", StringComparison.OrdinalIgnoreCase);
        }

        public static bool AreSameSideFactions(string fA, string fB)
        {
            if (string.IsNullOrEmpty(fA) || string.IsNullOrEmpty(fB))
                return false;
            if (ReferenceEquals(fA, fB) || fA == fB)
                return true;

            var key = (fA, fB);
            if (_sameSideFactionCache.TryGetValue(key, out bool same))
                return same;

            same = ResourcesManager.IsSameFaction(fA, fB);
            if (_sameSideFactionCache.Count > 128)
                _sameSideFactionCache.Clear();
            _sameSideFactionCache[key] = same;
            _sameSideFactionCache[(fB, fA)] = same;
            return same;
        }

        public static bool AreEnemyFactions(string fA, string fB)
        {
            if (string.IsNullOrEmpty(fA) || string.IsNullOrEmpty(fB))
                return false;
            if (ReferenceEquals(fA, fB) || fA == fB)
                return false;

            var key = (fA, fB);
            if (_enemyFactionCache.TryGetValue(key, out bool enemy))
                return enemy;

            enemy = ResourcesManager.IsEnemyFaction(fA, fB);
            if (_enemyFactionCache.Count > 128)
                _enemyFactionCache.Clear();
            _enemyFactionCache[key] = enemy;
            _enemyFactionCache[(fB, fA)] = enemy;
            return enemy;
        }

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

        private static int _nextSoldierDiagId;
        private static int _nextSquadDiagId;
        private static readonly Dictionary<IntPtr, int> _squadDiagIds = new Dictionary<IntPtr, int>(96);
        private static readonly Dictionary<string, string> _formattedFactionDisplayCache = new Dictionary<string, string>(32, StringComparer.Ordinal);
        public static string FormatFactionWithAlliance(string rawFaction)
        {
            if (string.IsNullOrWhiteSpace(rawFaction))
                return string.Empty;

            if (_formattedFactionDisplayCache.TryGetValue(rawFaction, out string cached))
                return cached;

            string trimmed = rawFaction.Trim();
            string alliance = null;
            string core = trimmed;

            if (core.EndsWith("_axis", StringComparison.OrdinalIgnoreCase))
            {
                alliance = "Axis";
                core = core.Substring(0, core.Length - 5);
            }
            else if (core.EndsWith("_allies", StringComparison.OrdinalIgnoreCase))
            {
                alliance = "Allies";
                core = core.Substring(0, core.Length - 7);
            }
            else
            {
                try
                {
                    if (AreSameSideFactions(trimmed, "Germany_axis") && !AreSameSideFactions(trimmed, "UnitedStates_allies"))
                        alliance = "Axis";
                    else if (AreSameSideFactions(trimmed, "UnitedStates_allies") && !AreSameSideFactions(trimmed, "Germany_axis"))
                        alliance = "Allies";
                }
                catch { }
            }

            string prettyNation;
            if (core.StartsWith("UnitedStates_Afrikan", StringComparison.OrdinalIgnoreCase) ||
                core.Equals("UnitedStates", StringComparison.OrdinalIgnoreCase) ||
                core.Equals("USA", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "United States";
            }
            else if (core.StartsWith("Germany", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "Germany";
            }
            else if (core.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("SovietUnion", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "USSR";
            }
            else if (core.StartsWith("England", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("UK", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("GreatBritain", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("Britain", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "Britain";
            }
            else if (core.StartsWith("NewZealand", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "New Zealand";
            }
            else if (core.StartsWith("SouthAfrica", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "South Africa";
            }
            else
            {
                // Humanize underscores and PascalCase / camelCase for all other vanilla & Workshop nations
                var sb = new System.Text.StringBuilder(core.Length + 8);
                bool prevWasSpace = true;
                for (int i = 0; i < core.Length; i++)
                {
                    char c = core[i];
                    if (c == '_' || c == '-')
                    {
                        if (!prevWasSpace && sb.Length > 0)
                        {
                            sb.Append(' ');
                            prevWasSpace = true;
                        }
                        continue;
                    }

                    if (i > 0 &&
                        !prevWasSpace &&
                        char.IsUpper(c) &&
                        (char.IsLower(core[i - 1]) || (i + 1 < core.Length && char.IsLower(core[i + 1]))))
                    {
                        sb.Append(' ');
                        prevWasSpace = true;
                    }

                    sb.Append(prevWasSpace ? char.ToUpperInvariant(c) : c);
                    prevWasSpace = (c == ' ');
                }
                prettyNation = sb.ToString().Trim();
            }

            if (string.IsNullOrEmpty(prettyNation))
                prettyNation = trimmed;

            string result = !string.IsNullOrEmpty(alliance)
                ? $"{prettyNation} ({alliance})"
                : prettyNation;

            if (_formattedFactionDisplayCache.Count > 64)
                _formattedFactionDisplayCache.Clear();
            _formattedFactionDisplayCache[rawFaction] = result;
            return result;
        }

        public static int GetSquadDiagId(IntPtr sqPtr)
        {
            if (sqPtr == IntPtr.Zero)
                return 0;
            if (_squadDiagIds.TryGetValue(sqPtr, out int id))
                return id;
            if (_squadDiagIds.Count > 512)
                _squadDiagIds.Clear();
            id = ++_nextSquadDiagId;
            _squadDiagIds[sqPtr] = id;
            return id;
        }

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

        private static bool _nativeFieldOffsetsResolved;
        private static int _offsetObjectCachedPtr = -1;
        private static int _offsetCreatureLifeTotal = -1;
        private static int _offsetSoldierTargetDest = -1;
        private static int _offsetSoldierAiVisibleTarget = -1;
        private static int _offsetSoldierAiPath = -1;
        private static int _offsetAiVehiclePath = -1;
        private static int _offsetAiVehicleVeh = -1;
        private static int _offsetAiPlaneVeh = -1;
        private static int _offsetAiPlaneTargetToAttack = -1;
        private static int _offsetTurretAiCurrentVisibleTarget = -1;
        private static int _offsetTurretAiTurret = -1;
        private static int _offsetSoldierCurrentVehicleSeat = -1;
        private static int _offsetSoldierSetOnVehicleCr = -1;
        private static int _offsetSoldierExitVehAnim = -1;
        private static int _offsetSoldierBipodHandsAnimCr = -1;
        private static int _offsetSoldierCarryData = -1;
        private static int _offsetSoldierIsAiming = -1;
        private static int _offsetSoldierIsReloading = -1;
        private static int _offsetSoldierAiPathRequest = -1;
        private static int _offsetSoldierAiMoveDestination = -1;
        private static int _offsetPathStack = -1;
        private static int _offsetPathStackArray = -1;
        private static int _offsetPathStackSize = -1;
        private static int _pathNodeElemSize = -1;
        private static int _pathNodePointRelOffset = -1;
        private static PropertyInfo _pathCurrentNodeProp;
        private static PropertyInfo _pathNodePointProp;
        internal const int FastOffsetsExpectedCount = 16;
        internal static int FastOffsetsResolvedCount { get; private set; }
        private static int _offsetPhotonViewIsMine = -1;
        private static int _offsetVehicleHasDriverAlive = -1;
        private static int _offsetSquadCurrentTask = -1;
        private static int _offsetObjectiveGuiCurrentTask = -1;
        private static int _offsetHighlightTaskRemoved = -1;
        private static int _offsetCameraDirectorSubject = -1;
        private static int _offsetCameraDirectorTwoShotEnemy = -1;
        private static int _offsetAiParamsForcedPose = -1;
        private static int _offsetAiParamsForcedPoseHasValue = -1;
        private static int _offsetIl2CppStringLength = -1;
        private static int _offsetIl2CppStringFirstChar = -1;

        private struct CachedIl2CppStringEntry
        {
            public int Length;
            public int FirstInt;
            public string Value;
        }
        private static readonly Dictionary<IntPtr, CachedIl2CppStringEntry> _il2cppStringCache =
            new Dictionary<IntPtr, CachedIl2CppStringEntry>(64);
        private static bool _cachedSysEnableGui = true;
        private static bool _cachedSysDisable3DMarkers;
        private static float _nextSysUiSettingsRefreshUnscaledTime;

        private static IntPtr _classUnityObject;
        private static IntPtr _classComponent;
        private static IntPtr _classCreature;
        private static IntPtr _classSoldier;
        private static IntPtr _classVehicle;
        private static IntPtr _classVehicleTank;
        private static IntPtr _classVehicleWithWheels;
        private static IntPtr _classVehiclePlane;
        private static IntPtr _classMovableVehicle;
        private static IntPtr _classVehicleParachute;
        private static IntPtr _classAutoTransportVehicle;
        private static IntPtr _classCombatCover;
        internal static IntPtr CombatCoverClassPtr
        {
            get
            {
                if (!_nativeFieldOffsetsResolved)
                    EnsureNativeFieldOffsetsResolved();
                return _classCombatCover;
            }
        }
        private static IntPtr _classVehicleRepairTask;
        private static IntPtr _classMedicHealingDest;
        private static IntPtr _classDestWithoutCover;
        private static IntPtr _classMissionTaskHighlightPosition;
        private static IntPtr _classMissionTaskRetreat;
        private static IntPtr _classTurretCommander;
        private static IntPtr _classTurretGun;
        private static IntPtr _classSquad;

        internal static MethodInfo ResolveCoroutineMoveNext(Type declaringType, string nestedNamePrefix, out Type stateMachineType)
        {
            stateMachineType = null;
            if (declaringType == null || string.IsNullOrEmpty(nestedNamePrefix))
                return null;

            foreach (Type nt in declaringType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                string name = nt.Name;
                if (name.StartsWith(nestedNamePrefix, StringComparison.Ordinal) &&
                    name.Length > nestedNamePrefix.Length &&
                    char.IsDigit(name[nestedNamePrefix.Length]))
                {
                    MethodInfo moveNext = nt.GetMethod("MoveNext", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (moveNext != null)
                    {
                        stateMachineType = nt;
                        return moveNext;
                    }
                }
            }
            return null;
        }

        internal static IntPtr ResolveIl2CppClassPtr(Type t)
        {
            if (t == null)
                return IntPtr.Zero;
            try
            {
                RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                Type storeType = typeof(Il2CppClassPointerStore<>).MakeGenericType(t);
                FieldInfo ptrField = storeType.GetField("NativeClassPtr", BindingFlags.Public | BindingFlags.Static);
                return ptrField != null ? (IntPtr)ptrField.GetValue(null) : IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        internal static int ResolveIl2CppFieldOffset(Type t, string fieldName)
        {
            if (t == null || string.IsNullOrEmpty(fieldName))
                return -1;
            try
            {
                IntPtr classPtr = ResolveIl2CppClassPtr(t);
                if (classPtr == IntPtr.Zero)
                    return -1;
                IntPtr fieldPtr = IL2CPP.GetIl2CppField(classPtr, fieldName);
                if (fieldPtr == IntPtr.Zero)
                    return -1;
                long rawOff = IL2CPP.il2cpp_field_get_offset(fieldPtr);
                return (rawOff > 0 && rawOff < 0x10000) ? (int)rawOff : -1;
            }
            catch
            {
                return -1;
            }
        }

        private static IntPtr ResolveIl2CppClassPtr<T>()
        {
            try
            {
                RuntimeHelpers.RunClassConstructor(typeof(T).TypeHandle);
                return Il2CppClassPointerStore<T>.NativeClassPtr;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private static int ResolveIl2CppFieldOffset<T>(string fieldName)
        {
            try
            {
                RuntimeHelpers.RunClassConstructor(typeof(T).TypeHandle);
                IntPtr classPtr = Il2CppClassPointerStore<T>.NativeClassPtr;
                if (classPtr == IntPtr.Zero)
                    return -1;
                IntPtr fieldPtr = IL2CPP.GetIl2CppField(classPtr, fieldName);
                if (fieldPtr == IntPtr.Zero)
                    return -1;
                long rawOff = IL2CPP.il2cpp_field_get_offset(fieldPtr);
                return (rawOff > 0 && rawOff < 0x10000) ? (int)rawOff : -1;
            }
            catch
            {
                return -1;
            }
        }

        internal static void EnsureNativeFieldOffsetsResolved()
        {
            if (_nativeFieldOffsetsResolved)
                return;

            _nativeFieldOffsetsResolved = true;
            _offsetObjectCachedPtr = ResolveIl2CppFieldOffset<UnityEngine.Object>("m_CachedPtr");
            _offsetCreatureLifeTotal = ResolveIl2CppFieldOffset<Creature>("life_total");
            _offsetSoldierTargetDest = ResolveIl2CppFieldOffset<Soldier>("targetDestination");
            _offsetSoldierAiVisibleTarget = ResolveIl2CppFieldOffset<SoldierAI>("visibleTarget");
            _offsetSoldierAiPath = ResolveIl2CppFieldOffset<SoldierAI>("path");
            _offsetAiVehiclePath = ResolveIl2CppFieldOffset<AIVehicle>("path");
            _offsetAiVehicleVeh = ResolveIl2CppFieldOffset<AIVehicle>("veh");
            _offsetAiPlaneVeh = ResolveIl2CppFieldOffset<AIPlane>("veh");
            _offsetAiPlaneTargetToAttack = ResolveIl2CppFieldOffset<AIPlane>("targetToAttack");
            _offsetTurretAiCurrentVisibleTarget = ResolveIl2CppFieldOffset<TurretAI>("<CurrentVisibleTarget>k__BackingField");
            _offsetTurretAiTurret = ResolveIl2CppFieldOffset<TurretAI>("turret");
            _offsetSoldierCurrentVehicleSeat = ResolveIl2CppFieldOffset<Soldier>("currentVehicleSeat");
            _offsetSoldierSetOnVehicleCr = ResolveIl2CppFieldOffset<Soldier>("setOnvehicleCr");
            _offsetSoldierExitVehAnim = ResolveIl2CppFieldOffset<Soldier>("is_in_exit_veh_animation");
            _offsetSoldierBipodHandsAnimCr = ResolveIl2CppFieldOffset<Soldier>("bipodHandsAnimCR");
            _offsetSoldierCarryData = ResolveIl2CppFieldOffset<Soldier>("carryData");
            _offsetSoldierIsAiming = ResolveIl2CppFieldOffset<Soldier>("<IsAiming>k__BackingField");
            _offsetSoldierIsReloading = ResolveIl2CppFieldOffset<Soldier>("<IsReloading>k__BackingField");
            _offsetSoldierAiPathRequest = ResolveIl2CppFieldOffset<SoldierAI>("pathRequest");
            _offsetSoldierAiMoveDestination = ResolveIl2CppFieldOffset<SoldierAI>("<MoveDestination>k__BackingField");
            PropertyInfo pathStackProp = typeof(global::A.d).GetProperty("path", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo pathCurNodeProp = typeof(global::A.d).GetProperty("CurrentNode", BindingFlags.Public | BindingFlags.Instance);
            Type pathStackType = pathStackProp?.PropertyType;
            Type pathNodeType = pathCurNodeProp?.PropertyType;
            _pathCurrentNodeProp = pathCurNodeProp;
            _pathNodePointProp = pathNodeType?.GetProperty("point", BindingFlags.Public | BindingFlags.Instance);

            _offsetPathStack = ResolveIl2CppFieldOffset<global::A.d>("path");
            _offsetPathStackArray = ResolveIl2CppFieldOffset(pathStackType, "_array");
            _offsetPathStackSize = ResolveIl2CppFieldOffset(pathStackType, "_size");
            _offsetPhotonViewIsMine = ResolveIl2CppFieldOffset<Photon.Pun.PhotonView>("<IsMine>k__BackingField");
            _offsetVehicleHasDriverAlive = ResolveIl2CppFieldOffset<Vehicle>("<HasDriverAlive>k__BackingField");
            _offsetSquadCurrentTask = ResolveIl2CppFieldOffset<Squad>("currentTask");
            _offsetObjectiveGuiCurrentTask = ResolveIl2CppFieldOffset<ObjectiveGUI>("currentTask");
            _offsetHighlightTaskRemoved = ResolveIl2CppFieldOffset<MissionTaskHighlightPosition>("removed");
            _offsetCameraDirectorSubject = ResolveIl2CppFieldOffset<CameraDirector>("_subject");
            _offsetCameraDirectorTwoShotEnemy = ResolveIl2CppFieldOffset<CameraDirector>("_twoShotEnemy");
            _offsetAiParamsForcedPose = ResolveIl2CppFieldOffset<AiParams>("forcedPose");
            int strLenOff = ResolveIl2CppFieldOffset<Il2CppSystem.String>("_stringLength");
            _offsetIl2CppStringLength = strLenOff > 0 ? strLenOff : (IntPtr.Size == 8 ? 0x10 : 0x8);
            int strFirstCharOff = ResolveIl2CppFieldOffset<Il2CppSystem.String>("_firstChar");
            _offsetIl2CppStringFirstChar = strFirstCharOff > 0 ? strFirstCharOff : (_offsetIl2CppStringLength + 4);
            try
            {
                if (_offsetAiParamsForcedPose > 0)
                {
                    IntPtr nullableCls = ResolveIl2CppClassPtr<Il2CppSystem.Nullable<SoldierPose>>();
                    if (nullableCls != IntPtr.Zero)
                    {
                        IntPtr hasValFld = IL2CPP.GetIl2CppField(nullableCls, "hasValue");
                        if (hasValFld != IntPtr.Zero)
                        {
                            uint rawHasVal = IL2CPP.il2cpp_field_get_offset(hasValFld);
                            int objHdr = IntPtr.Size * 2;
                            int relHasVal = rawHasVal >= (uint)objHdr ? (int)rawHasVal - objHdr : (int)rawHasVal;
                            if (relHasVal >= 0 && relHasVal < 8)
                                _offsetAiParamsForcedPoseHasValue = _offsetAiParamsForcedPose + relHasVal;
                        }
                    }
                }
            }
            catch { }

            _classUnityObject = ResolveIl2CppClassPtr<UnityEngine.Object>();
            _classComponent = ResolveIl2CppClassPtr<Component>();
            _classCreature = ResolveIl2CppClassPtr<Creature>();
            _classSoldier = ResolveIl2CppClassPtr<Soldier>();
            _classVehicle = ResolveIl2CppClassPtr<Vehicle>();
            _classVehicleTank = ResolveIl2CppClassPtr<VehicleTank>();
            _classVehicleWithWheels = ResolveIl2CppClassPtr<VehicleWithWheels>();
            _classVehiclePlane = ResolveIl2CppClassPtr<VehiclePlane>();
            _classMovableVehicle = ResolveIl2CppClassPtr<MovableVehicle>();
            _classVehicleParachute = ResolveIl2CppClassPtr<VehicleParachute>();
            _classAutoTransportVehicle = ResolveIl2CppClassPtr<AutoTransportVehicle>();
            _classCombatCover = ResolveIl2CppClassPtr<CombatCover>();
            _classVehicleRepairTask = ResolveIl2CppClassPtr<VehicleRepairTask>();
            _classMedicHealingDest = ResolveIl2CppClassPtr<MedicHealingDestination>();
            _classDestWithoutCover = ResolveIl2CppClassPtr<DestinationWithoutCover>();
            _classMissionTaskHighlightPosition = ResolveIl2CppClassPtr<MissionTaskHighlightPosition>();
            _classMissionTaskRetreat = ResolveIl2CppClassPtr<MissionTaskRetreat>();
            _classTurretCommander = ResolveIl2CppClassPtr<TurretCommander>();
            _classTurretGun = ResolveIl2CppClassPtr<TurretGun>();
            _classSquad = ResolveIl2CppClassPtr<Squad>();

            try
            {
                IntPtr agClass = ResolveIl2CppClassPtr(pathNodeType);
                if (agClass != IntPtr.Zero)
                {
                    uint align = 0;
                    int valSize = IL2CPP.il2cpp_class_value_size(agClass, ref align);
                    IntPtr ptField = IL2CPP.GetIl2CppField(agClass, "point");
                    if (ptField != IntPtr.Zero && valSize >= 12 && valSize <= 32)
                    {
                        uint ptOff = IL2CPP.il2cpp_field_get_offset(ptField);
                        int objHdr = IntPtr.Size * 2;
                        int relOff = ptOff >= (uint)objHdr ? (int)ptOff - objHdr : (int)ptOff;
                        if (relOff >= 0 && relOff + 12 <= valSize)
                        {
                            _pathNodeElemSize = valSize;
                            _pathNodePointRelOffset = relOff;
                        }
                    }
                }
            }
            catch { }

            EnsureUnityICallsResolved();
        }

        internal static string FormatNativeFieldOffsetsSummary()
        {
            EnsureNativeFieldOffsetsResolved();
            string Fmt(int off) => off > 0 ? $"+0x{off:X}" : "fallback";
            int fastCount = 0;
            if (_offsetSoldierCurrentVehicleSeat > 0) fastCount++;
            if (_offsetSoldierSetOnVehicleCr > 0) fastCount++;
            if (_offsetSoldierExitVehAnim > 0) fastCount++;
            if (_offsetSoldierBipodHandsAnimCr > 0) fastCount++;
            if (_offsetSoldierCarryData > 0) fastCount++;
            if (_offsetSoldierIsAiming > 0) fastCount++;
            if (_offsetSoldierIsReloading > 0) fastCount++;
            if (_offsetSoldierAiPathRequest > 0) fastCount++;
            if (_offsetSoldierAiMoveDestination > 0) fastCount++;
            if (_offsetPathStack > 0) fastCount++;
            if (_offsetPathStackSize > 0) fastCount++;
            if (_offsetPhotonViewIsMine > 0) fastCount++;
            if (_offsetVehicleHasDriverAlive > 0) fastCount++;
            if (_offsetObjectCachedPtr > 0) fastCount++;
            if (_offsetCreatureLifeTotal > 0) fastCount++;
            if (_offsetPathStackArray > 0 && _pathNodeElemSize > 0) fastCount++;
            FastOffsetsResolvedCount = fastCount;
            return $"targetDest={Fmt(_offsetSoldierTargetDest)}, visibleTarget={Fmt(_offsetSoldierAiVisibleTarget)}, path={Fmt(_offsetSoldierAiPath)}, vehPath={Fmt(_offsetAiVehiclePath)}, aiVeh={Fmt(_offsetAiVehicleVeh)}, aiPlane={Fmt(_offsetAiPlaneVeh)}, planeTgt={Fmt(_offsetAiPlaneTargetToAttack)}, cachedPtr={Fmt(_offsetObjectCachedPtr)}, life={Fmt(_offsetCreatureLifeTotal)}, fastOffsets={fastCount}/{FastOffsetsExpectedCount}";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsUnityNativePtrAlive(IntPtr objPtr)
        {
            if (objPtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetObjectCachedPtr > 0)
                return Marshal.ReadIntPtr(objPtr + _offsetObjectCachedPtr) != IntPtr.Zero;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsUnityAlive(UnityEngine.Object obj)
        {
            if (ReferenceEquals(obj, null))
                return false;
            IntPtr ptr = obj.Pointer;
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetObjectCachedPtr > 0)
                return Marshal.ReadIntPtr(ptr + _offsetObjectCachedPtr) != IntPtr.Zero;
            return obj != null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsNativePtrAssignableTo(IntPtr objPtr, IntPtr targetClassPtr)
        {
            if (objPtr == IntPtr.Zero || targetClassPtr == IntPtr.Zero)
                return false;
            IntPtr objClass = IL2CPP.il2cpp_object_get_class(objPtr);
            return objClass != IntPtr.Zero && IL2CPP.il2cpp_class_is_assignable_from(targetClassPtr, objClass);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsMissionTaskHighlightPositionPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return _classMissionTaskHighlightPosition != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classMissionTaskHighlightPosition);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsMissionTaskRetreatPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return _classMissionTaskRetreat != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classMissionTaskRetreat);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsSquadPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return _classSquad != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classSquad);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsTurretGunPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return _classTurretGun != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classTurretGun);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsVehicleRepairOrMedicHealDestPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return (_classVehicleRepairTask != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classVehicleRepairTask)) ||
                   (_classMedicHealingDest != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classMedicHealingDest));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetCreatureLifeTotalFast(IntPtr creaturePtr, out int life)
        {
            life = 0;
            if (creaturePtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetCreatureLifeTotal <= 0)
                return false;

            int hidden = Marshal.ReadInt32(creaturePtr + _offsetCreatureLifeTotal);
            int key = Marshal.ReadInt32(creaturePtr + _offsetCreatureLifeTotal + 4);
            int fake = Marshal.ReadInt32(creaturePtr + _offsetCreatureLifeTotal + 8);
            int decoded = hidden ^ key;
            if (decoded != fake)
                return false;
            life = decoded;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAliveFast(Creature c)
        {
            if (ReferenceEquals(c, null))
                return false;
            IntPtr ptr = c.Pointer;
            if (ptr == IntPtr.Zero || !IsUnityNativePtrAlive(ptr))
                return false;
            if (TryGetCreatureLifeTotalFast(ptr, out int life))
                return life > 0;
            return c.IsAlive;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsInjuredFast(Creature c)
        {
            if (ReferenceEquals(c, null))
                return false;
            IntPtr ptr = c.Pointer;
            if (ptr == IntPtr.Zero || !IsUnityNativePtrAlive(ptr))
                return false;
            if (TryGetCreatureLifeTotalFast(ptr, out int life))
                return life == 0;
            return c.IsInjured;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsDeadFast(Creature c)
        {
            if (ReferenceEquals(c, null))
                return true;
            IntPtr ptr = c.Pointer;
            if (ptr == IntPtr.Zero || !IsUnityNativePtrAlive(ptr))
                return true;
            if (TryGetCreatureLifeTotalFast(ptr, out int life))
                return life == -1;
            return c.IsDead;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsInBodyAnimationFast(Soldier s, float now)
        {
            return !ReferenceEquals(s, null) && s.stopBodyAnim_end >= now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsInHandsAnimationFast(Soldier s, float now)
        {
            return !ReferenceEquals(s, null) && s.stopHandsAnim_end >= now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsJumpingFast(Soldier s, float now)
        {
            return !ReferenceEquals(s, null) && s.jumpTimeEnd > now;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsMedicFast(Soldier s) => !ReferenceEquals(s, null) && s.hasSyringe;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAmmoBoxCarrierFast(Soldier s) => !ReferenceEquals(s, null) && s.hasAmmoBox;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsGunnerFast(Soldier s) => !ReferenceEquals(s, null) && s.hasMg;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetCurrentPathNodePointFast(IntPtr pathPtr, out Vector3 point)
        {
            point = VecZero;
            if (pathPtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetPathStack <= 0 || _offsetPathStackArray <= 0 || _offsetPathStackSize <= 0 || _pathNodeElemSize <= 0 || _pathNodePointRelOffset < 0)
                return false;

            IntPtr stackPtr = Marshal.ReadIntPtr(pathPtr + _offsetPathStack);
            if (stackPtr == IntPtr.Zero)
                return false;
            int size = Marshal.ReadInt32(stackPtr + _offsetPathStackSize);
            if (size <= 0)
                return false;
            IntPtr arrPtr = Marshal.ReadIntPtr(stackPtr + _offsetPathStackArray);
            if (arrPtr == IntPtr.Zero)
                return false;
            uint topIdx = (uint)(size - 1);
            if (topIdx >= IL2CPP.il2cpp_array_length(arrPtr))
                return false;

            IntPtr elemPtr = arrPtr + (4 * IntPtr.Size) + (int)topIdx * _pathNodeElemSize + _pathNodePointRelOffset;
            float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr));
            float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr + 4));
            float z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr + 8));
            point = new Vector3(x, y, z);
            return true;
        }

        public static bool TryGetCurrentPathNodePoint(global::A.d path, out Vector3 point)
        {
            point = VecZero;
            if (ReferenceEquals(path, null) || path.Pointer == IntPtr.Zero)
                return false;
            if (TryGetCurrentPathNodePointFast(path.Pointer, out point))
                return true;
            if (_pathCurrentNodeProp != null && _pathNodePointProp != null)
            {
                object curNode = _pathCurrentNodeProp.GetValue(path);
                if (curNode != null)
                {
                    point = (Vector3)_pathNodePointProp.GetValue(curNode);
                    return true;
                }
            }
            return false;
        }

        public static int CopyPathNodePoints(global::A.d path, Vector3[] dst, int maxNodes)
        {
            if (ReferenceEquals(path, null) || path.Pointer == IntPtr.Zero || dst == null || maxNodes <= 0)
                return 0;
            int limit = Math.Min(maxNodes, dst.Length);
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetPathStack > 0 && _offsetPathStackArray > 0 && _offsetPathStackSize > 0 && _pathNodeElemSize > 0 && _pathNodePointRelOffset >= 0)
            {
                IntPtr stackPtr = Marshal.ReadIntPtr(path.Pointer + _offsetPathStack);
                if (stackPtr == IntPtr.Zero)
                    return 0;
                int size = Marshal.ReadInt32(stackPtr + _offsetPathStackSize);
                if (size <= 0)
                    return 0;
                IntPtr arrPtr = Marshal.ReadIntPtr(stackPtr + _offsetPathStackArray);
                if (arrPtr == IntPtr.Zero)
                    return 0;
                uint arrLen = IL2CPP.il2cpp_array_length(arrPtr);
                int count = Math.Min(limit, Math.Min(size, (int)arrLen));
                int hdr = 4 * IntPtr.Size;
                for (int k = 0; k < count; k++)
                {
                    uint idx = (uint)(size - 1 - k);
                    if (idx >= arrLen)
                        break;
                    IntPtr elemPtr = arrPtr + hdr + (int)idx * _pathNodeElemSize + _pathNodePointRelOffset;
                    dst[k] = new Vector3(
                        BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr)),
                        BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr + 4)),
                        BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr + 8)));
                }
                return count;
            }

            int fallbackCount = Math.Min(limit, path.NodesCount);
            for (int k = 0; k < fallbackCount; k++)
                dst[k] = path.A(k);
            return fallbackCount;
        }

        /// <summary>
        /// Zero-allocation raw <c>IntPtr</c> read for <c>Soldier.targetDestination</c> using the
        /// runtime-resolved IL2CPP field offset (falling back to managed property access if unavailable).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawTargetDestinationPtr(Soldier s)
        {
            if (ReferenceEquals(s, null))
                return IntPtr.Zero;
            IntPtr sPtr = s.Pointer;
            if (sPtr == IntPtr.Zero)
                return IntPtr.Zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierTargetDest > 0)
                return Marshal.ReadIntPtr(sPtr + _offsetSoldierTargetDest);

            AiDestination d = s.targetDestination;
            return (!ReferenceEquals(d, null) && d != null) ? d.Pointer : IntPtr.Zero;
        }

        public static CachedDestKind ResolveTargetDestination(SoldierFastHandles h)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return CachedDestKind.None;

            Soldier s = h.Ref;
            IntPtr destPtr = GetRawTargetDestinationPtr(s);
            if (destPtr == IntPtr.Zero)
            {
                if (h.CachedDestPtr != IntPtr.Zero || !ReferenceEquals(h.CachedDest, null))
                {
                    h.CachedDestPtr = IntPtr.Zero;
                    h.DestKind = CachedDestKind.None;
                    h.CachedDest = null;
                    h.CachedCover = null;
                    h.CachedRepairTask = null;
                    h.CachedHealDest = null;
                    h.CachedNoCoverDest = null;
                }
                return CachedDestKind.None;
            }

            float now = FastTime;
            if (now < h.NextDestCheckTime && destPtr == h.CachedDestPtr && !ReferenceEquals(h.CachedDest, null))
                return h.DestKind;

            h.NextDestCheckTime = now + 0.16f;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            bool destIsUnityObj = IsNativePtrAssignableTo(destPtr, _classUnityObject);
            if (destPtr == h.CachedDestPtr && !ReferenceEquals(h.CachedDest, null) &&
                (destIsUnityObj ? IsUnityNativePtrAlive(destPtr) : h.CachedDest != null))
            {
                return h.DestKind;
            }

            if (destIsUnityObj)
            {
                if (!IsUnityNativePtrAlive(destPtr))
                {
                    h.CachedDestPtr = IntPtr.Zero;
                    h.DestKind = CachedDestKind.None;
                    h.CachedDest = null;
                    h.CachedCover = null;
                    h.CachedRepairTask = null;
                    h.CachedHealDest = null;
                    h.CachedNoCoverDest = null;
                    return CachedDestKind.None;
                }
            }
            else if (_classUnityObject == IntPtr.Zero && !s.HasDestinationAssigned)
            {
                h.CachedDestPtr = IntPtr.Zero;
                h.DestKind = CachedDestKind.None;
                h.CachedDest = null;
                h.CachedCover = null;
                h.CachedRepairTask = null;
                h.CachedHealDest = null;
                h.CachedNoCoverDest = null;
                return CachedDestKind.None;
            }

            if (IsNativePtrAssignableTo(destPtr, _classCombatCover))
            {
                CombatCover cc = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<CombatCover>(destPtr);
                if (!ReferenceEquals(cc, null))
                {
                    h.CachedDestPtr = destPtr;
                    h.CachedCover = cc;
                    h.CachedDest = new AiDestination(destPtr);
                    h.CachedRepairTask = null;
                    h.CachedHealDest = null;
                    h.CachedNoCoverDest = null;
                    h.DestKind = CachedDestKind.CombatCover;
                    return CachedDestKind.CombatCover;
                }
            }

            if (IsNativePtrAssignableTo(destPtr, _classVehicleRepairTask))
            {
                VehicleRepairTask rep = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<VehicleRepairTask>(destPtr);
                if (!ReferenceEquals(rep, null))
                {
                    h.CachedDestPtr = destPtr;
                    h.CachedCover = null;
                    h.CachedRepairTask = rep;
                    h.CachedDest = new AiDestination(destPtr);
                    h.CachedHealDest = null;
                    h.CachedNoCoverDest = null;
                    h.DestKind = CachedDestKind.VehicleRepair;
                    return CachedDestKind.VehicleRepair;
                }
            }

            if (IsNativePtrAssignableTo(destPtr, _classMedicHealingDest))
            {
                MedicHealingDestination heal = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<MedicHealingDestination>(destPtr);
                if (!ReferenceEquals(heal, null))
                {
                    h.CachedDestPtr = destPtr;
                    h.CachedCover = null;
                    h.CachedRepairTask = null;
                    h.CachedHealDest = heal;
                    h.CachedDest = new AiDestination(destPtr);
                    h.CachedNoCoverDest = null;
                    h.DestKind = CachedDestKind.MedicHeal;
                    return CachedDestKind.MedicHeal;
                }
            }

            if (IsNativePtrAssignableTo(destPtr, _classDestWithoutCover))
            {
                DestinationWithoutCover noCov = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<DestinationWithoutCover>(destPtr);
                if (!ReferenceEquals(noCov, null))
                {
                    h.CachedDestPtr = destPtr;
                    h.CachedCover = null;
                    h.CachedRepairTask = null;
                    h.CachedHealDest = null;
                    h.CachedNoCoverDest = noCov;
                    h.CachedDest = new AiDestination(destPtr);
                    h.DestKind = CachedDestKind.DestinationWithoutCover;
                    return CachedDestKind.DestinationWithoutCover;
                }
            }

            if (_classVehicle != IntPtr.Zero && IsNativePtrAssignableTo(destPtr, _classVehicle))
            {
                h.CachedDestPtr = destPtr;
                h.CachedCover = null;
                h.CachedRepairTask = null;
                h.CachedHealDest = null;
                h.CachedNoCoverDest = null;
                h.CachedDest = new AiDestination(destPtr);
                h.DestKind = CachedDestKind.Other;
                return CachedDestKind.Other;
            }

            AiDestination dest = s.targetDestination;
            if (ReferenceEquals(dest, null) || dest.Pointer == IntPtr.Zero)
            {
                h.CachedDestPtr = IntPtr.Zero;
                h.DestKind = CachedDestKind.None;
                h.CachedDest = null;
                h.CachedCover = null;
                h.CachedRepairTask = null;
                h.CachedHealDest = null;
                h.CachedNoCoverDest = null;
                return CachedDestKind.None;
            }

            h.CachedDestPtr = destPtr;
            h.CachedDest = dest;
            h.CachedCover = null;
            h.CachedRepairTask = null;
            h.CachedHealDest = null;
            h.CachedNoCoverDest = null;
            h.DestKind = CachedDestKind.Other;
            return CachedDestKind.Other;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Spottable GetCachedSpottable(SoldierFastHandles h)
        {
            if (h == null || h.Ptr == IntPtr.Zero)
                return null;
            if (ReferenceEquals(h.CachedSpottable, null))
                h.CachedSpottable = new Spottable(h.Ptr);
            return h.CachedSpottable;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Spottable GetCachedSpottable(VehicleFastHandles vh)
        {
            if (vh == null || vh.Ptr == IntPtr.Zero)
                return null;
            if (ReferenceEquals(vh.CachedSpottable, null))
                vh.CachedSpottable = new Spottable(vh.Ptr);
            return vh.CachedSpottable;
        }

        public static Spottable GetCachedSpottableByPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return null;
            if (_soldierHandlesByPtr.TryGetValue(ptr, out SoldierFastHandles sh) &&
                sh != null &&
                !ReferenceEquals(sh.Ref, null) &&
                IsUnityNativePtrAlive(ptr))
            {
                return GetCachedSpottable(sh);
            }
            if (_vehicleHandlesByPtr.TryGetValue(ptr, out VehicleFastHandles vh) &&
                vh != null &&
                !ReferenceEquals(vh.Ref, null) &&
                IsUnityNativePtrAlive(ptr))
            {
                return GetCachedSpottable(vh);
            }
            if (TryResolveSpottableByPtr(ptr, out sh, out vh, out bool isNonUnitAlive))
            {
                if (sh != null)
                    return GetCachedSpottable(sh);
                if (vh != null)
                    return GetCachedSpottable(vh);
                if (isNonUnitAlive)
                    return new Spottable(ptr);
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryResolveVisibleTargetFast(
            SoldierAI ai,
            out IntPtr visPtr,
            out SoldierFastHandles solH,
            out VehicleFastHandles vehH,
            out bool isNonUnitAlive)
        {
            visPtr = GetRawVisibleTargetPtr(ai);
            if (visPtr == IntPtr.Zero)
            {
                solH = null;
                vehH = null;
                isNonUnitAlive = false;
                return false;
            }
            return TryResolveSpottableByPtr(visPtr, out solH, out vehH, out isNonUnitAlive);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawSquadCurrentTaskPtr(Squad sq)
        {
            if (ReferenceEquals(sq, null))
                return IntPtr.Zero;
            IntPtr sqPtr = sq.Pointer;
            if (sqPtr == IntPtr.Zero)
                return IntPtr.Zero;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetSquadCurrentTask > 0)
                return Marshal.ReadIntPtr(sqPtr + _offsetSquadCurrentTask);
            SquadTask t = sq.currentTask;
            return (!ReferenceEquals(t, null) && t != null) ? t.Pointer : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawObjectiveGuiCurrentTaskPtr(ObjectiveGUI gui)
        {
            if (ReferenceEquals(gui, null))
                return IntPtr.Zero;
            IntPtr guiPtr = gui.Pointer;
            if (guiPtr == IntPtr.Zero)
                return IntPtr.Zero;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetObjectiveGuiCurrentTask > 0)
                return Marshal.ReadIntPtr(guiPtr + _offsetObjectiveGuiCurrentTask);
            SquadTask t = gui.currentTask;
            return (!ReferenceEquals(t, null) && t != null) ? t.Pointer : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsMissionTaskHighlightRemovedFast(IntPtr taskPtr)
        {
            if (taskPtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetHighlightTaskRemoved > 0)
                return Marshal.ReadByte(taskPtr + _offsetHighlightTaskRemoved) != 0;
            try { return new MissionTaskHighlightPosition(taskPtr).removed; }
            catch { return false; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawCameraDirectorSubjectPtr(CameraDirector dir)
        {
            if (ReferenceEquals(dir, null))
                return IntPtr.Zero;
            IntPtr dirPtr = dir.Pointer;
            if (dirPtr == IntPtr.Zero)
                return IntPtr.Zero;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetCameraDirectorSubject > 0)
                return Marshal.ReadIntPtr(dirPtr + _offsetCameraDirectorSubject);
            IShotTarget s = dir._subject;
            return !ReferenceEquals(s, null) ? s.Pointer : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawCameraDirectorTwoShotEnemyPtr(CameraDirector dir)
        {
            if (ReferenceEquals(dir, null))
                return IntPtr.Zero;
            IntPtr dirPtr = dir.Pointer;
            if (dirPtr == IntPtr.Zero)
                return IntPtr.Zero;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetCameraDirectorTwoShotEnemy > 0)
                return Marshal.ReadIntPtr(dirPtr + _offsetCameraDirectorTwoShotEnemy);
            Spottable e = dir._twoShotEnemy;
            return !ReferenceEquals(e, null) ? e.Pointer : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsIl2CppStringNullOrEmptyFast(IntPtr strPtr)
        {
            if (strPtr == IntPtr.Zero)
                return true;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return Marshal.ReadInt32(strPtr + _offsetIl2CppStringLength) <= 0;
        }

        public static bool TryGetIl2CppStringCached(IntPtr strPtr, out string managed)
        {
            if (strPtr == IntPtr.Zero)
            {
                managed = null;
                return false;
            }
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            int len = Marshal.ReadInt32(strPtr + _offsetIl2CppStringLength);
            if (len <= 0)
            {
                managed = string.Empty;
                return false;
            }
            int firstInt = Marshal.ReadInt32(strPtr + _offsetIl2CppStringFirstChar);
            if (_il2cppStringCache.TryGetValue(strPtr, out CachedIl2CppStringEntry cached) &&
                cached.Length == len &&
                cached.FirstInt == firstInt)
            {
                managed = cached.Value;
                return !string.IsNullOrEmpty(managed);
            }

            managed = IL2CPP.Il2CppStringToManaged(strPtr);
            if (_il2cppStringCache.Count >= 64)
                _il2cppStringCache.Clear();
            if (managed != null)
            {
                _il2cppStringCache[strPtr] = new CachedIl2CppStringEntry
                {
                    Length = len,
                    FirstInt = firstInt,
                    Value = managed
                };
            }
            return !string.IsNullOrEmpty(managed);
        }

        public static void GetCachedSystemUiSettings(out bool enableGui, out bool disable3DMarkers)
        {
            float uNow = FastUnscaledTime;
            if (uNow >= _nextSysUiSettingsRefreshUnscaledTime || uNow < _nextSysUiSettingsRefreshUnscaledTime - 2.0f)
            {
                _nextSysUiSettingsRefreshUnscaledTime = uNow + 0.25f;
                bool eg = true;
                bool d3d = false;
                try
                {
                    var settings = SavableData.Settings;
                    var sys = settings != null ? settings.system : null;
                    if (sys != null)
                    {
                        eg = sys.enableGUI;
                        d3d = sys.disable3DMarkers;
                    }
                }
                catch { }
                _cachedSysEnableGui = eg;
                _cachedSysDisable3DMarkers = d3d;
            }
            enableGui = _cachedSysEnableGui;
            disable3DMarkers = _cachedSysDisable3DMarkers;
        }

        /// <summary>
        /// Zero-allocation raw <c>IntPtr</c> read for <c>SoldierAI.visibleTarget</c>,
        /// avoiding per-frame <c>Spottable</c> wrapper allocations in <c>MovementRoutine</c>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawVisibleTargetPtr(SoldierAI ai)
        {
            if (ReferenceEquals(ai, null))
                return IntPtr.Zero;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return IntPtr.Zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetSoldierAiVisibleTarget > 0)
                return Marshal.ReadIntPtr(aiPtr + _offsetSoldierAiVisibleTarget);

            Spottable vt = ai.visibleTarget;
            return (!ReferenceEquals(vt, null) && vt != null) ? vt.Pointer : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawTurretVisibleTargetPtr(TurretAI ai)
        {
            if (ReferenceEquals(ai, null))
                return IntPtr.Zero;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return IntPtr.Zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetTurretAiCurrentVisibleTarget > 0)
                return Marshal.ReadIntPtr(aiPtr + _offsetTurretAiCurrentVisibleTarget);

            Spottable vt = ai.CurrentVisibleTarget;
            return (!ReferenceEquals(vt, null) && vt != null) ? vt.Pointer : IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Turret GetCachedTurretForAi(TurretAI ai)
        {
            if (ReferenceEquals(ai, null))
                return null;
            IntPtr aiPtr = ai.Pointer;
            if (aiPtr == IntPtr.Zero)
                return null;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetTurretAiTurret <= 0)
                return ai.turret;

            IntPtr rawTurretPtr = Marshal.ReadIntPtr(aiPtr + _offsetTurretAiTurret);
            if (rawTurretPtr == IntPtr.Zero)
                return null;

            if (_turretByAiPtr.TryGetValue(aiPtr, out var cached) &&
                cached.TurretPtr == rawTurretPtr &&
                !ReferenceEquals(cached.Obj, null) &&
                cached.Obj.Pointer == rawTurretPtr)
            {
                return cached.Obj;
            }

            Turret resolved = ai.turret;
            _turretByAiPtr[aiPtr] = (rawTurretPtr, resolved);
            return resolved;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr GetRawPlaneTargetToAttackPtr(AIPlane plane)
        {
            if (ReferenceEquals(plane, null))
                return IntPtr.Zero;
            IntPtr planePtr = plane.Pointer;
            if (planePtr == IntPtr.Zero)
                return IntPtr.Zero;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetAiPlaneTargetToAttack > 0)
                return Marshal.ReadIntPtr(planePtr + _offsetAiPlaneTargetToAttack);

            Spottable tgt = plane.targetToAttack;
            return (!ReferenceEquals(tgt, null) && tgt != null) ? tgt.Pointer : IntPtr.Zero;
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
        public static bool IsSquadInChargeTimeFast(Squad sq, float now)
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 GetCachedFireDir(SoldierFastHandles h, int frame)
        {
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return VecForward;

            if (h.LastFireDirFrame == frame)
                return h.CachedFireDir;

            Vector3 dir = h.Ref.GetFireDir();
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

        // Rolling 15s Frame-Time & Hitch Telemetry
        private static float _currentWindowMaxFrameMs;
        private static float _previousWindowMaxFrameMs;
        private static float _nextFrameWindowRolloverTime;
        public static float RollingMaxFrameMs => Mathf.Max(_currentWindowMaxFrameMs, _previousWindowMaxFrameMs);
        public static int TotalHitchesOver28ms;

        public static int TotalPingGovernorSkippedCycles;
        private static float _baselineFrameDt = 0.0167f;
        internal static float BaselineFrameDt => _baselineFrameDt;
        private static int _lastBaselineFrame = -1;
        private static int _consecutivePingSkips;
        private static int _lastPingSkipEvalFrame = -1;
        private static bool _lastPingSkipEvalResult;

        // Alt-Tab Background FPS Cap & Two-Stage .NET 6 Nursery GC Pacing
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        private static uint _currentProcessId;
        private static IntPtr _lastForegroundHwnd;
        private static float _nextWindowFocusPollUnscaledTime;
        private static bool _isGameWindowFocused = true;
        private static bool _backgroundFpsCapActive;
        private static int _backgroundFpsCapTarget = 30;
        private static int _savedVSyncCountBeforeUnfocus = 1;
        private static int _savedTargetFpsBeforeUnfocus = -1;

        public static bool IsGameWindowFocused => _isGameWindowFocused;

        public static void RestoreForegroundFpsIfCapped()
        {
            if (!_backgroundFpsCapActive)
                return;

            _backgroundFpsCapActive = false;
            try
            {
                var graphic = SavableData.Settings?.graphic;
                if (graphic != null)
                {
                    graphic.ApplyTargetFrameRate();
                    return;
                }
            }
            catch { }

            try
            {
                QualitySettings.vSyncCount = _savedVSyncCountBeforeUnfocus;
                Application.targetFrameRate = _savedTargetFpsBeforeUnfocus;
            }
            catch { }
        }

        private static void UpdateWindowFocusAndBackgroundFpsCap(float unscaledNow)
        {
            try
            {
                if (unscaledNow >= _nextWindowFocusPollUnscaledTime || unscaledNow < _nextWindowFocusPollUnscaledTime - 2.0f)
                {
                    _nextWindowFocusPollUnscaledTime = unscaledNow + 0.20f;
                    if (OperatingSystem.IsWindows())
                    {
                        if (_currentProcessId == 0u)
                            _currentProcessId = GetCurrentProcessId();

                        IntPtr hwnd = GetForegroundWindow();
                        if (hwnd != _lastForegroundHwnd)
                        {
                            _lastForegroundHwnd = hwnd;
                            if (hwnd == IntPtr.Zero)
                            {
                                _isGameWindowFocused = false;
                            }
                            else
                            {
                                GetWindowThreadProcessId(hwnd, out uint fgPid);
                                _isGameWindowFocused = fgPid == _currentProcessId;
                            }
                        }
                    }
                    else
                    {
                        _isGameWindowFocused = Application.isFocused;
                    }
                }

                if (!_isGameWindowFocused)
                {
                    int desiredBgFps = IsMultiplayerWithRemotePlayers() ? 45 : 30;
                    if (!_backgroundFpsCapActive)
                    {
                        _savedVSyncCountBeforeUnfocus = QualitySettings.vSyncCount;
                        _savedTargetFpsBeforeUnfocus = Application.targetFrameRate;
                        QualitySettings.vSyncCount = 0;
                        Application.targetFrameRate = desiredBgFps;
                        _backgroundFpsCapTarget = desiredBgFps;
                        _backgroundFpsCapActive = true;
                    }
                    else if (_backgroundFpsCapTarget != desiredBgFps)
                    {
                        Application.targetFrameRate = desiredBgFps;
                        _backgroundFpsCapTarget = desiredBgFps;
                    }
                }
                else
                {
                    RestoreForegroundFpsIfCapped();
                }
            }
            catch { }
        }

        public static void RecordFrameTiming()
        {
            float now = FastUnscaledTime;
            UpdateWindowFocusAndBackgroundFpsCap(now);

            if (now >= _nextFrameWindowRolloverTime)
            {
                _previousWindowMaxFrameMs = _currentWindowMaxFrameMs;
                _currentWindowMaxFrameMs = 0f;
                _nextFrameWindowRolloverTime = now + 15.0f;
            }

            // Ignore scene load / alt-tab / pause frames so telemetry reflects true gameplay frame pacing
            if (FastTimeSinceLevelLoad < 3.0f || FastTimeScale <= 0.01f)
                return;

            float dt = FastUnscaledDeltaTime;
            if (dt <= 0f || dt > 0.50f)
                return;

            float dtMs = dt * 1000.0f;
            if (!_isGameWindowFocused)
                return;

            UpdateBaselineFrameDtIfNewFrame(FastFrameCount, dt);

            if (dtMs > _currentWindowMaxFrameMs)
                _currentWindowMaxFrameMs = dtMs;
            float hitchThresholdMs = ComputeRelativeSpikeThreshold(_baselineFrameDt, 0.028f, 1.45f) * 1000.0f;
            if (dtMs > hitchThresholdMs)
                TotalHitchesOver28ms++;
        }

        public static bool CanEmitDebugLog(string category, float minInterval = 4.0f)
        {
            if (!VisionConfig.DebugLogging.Value || Plugin.Log == null)
                return false;

            if (_lastDebugLogWriteFrame == FastFrameCount && category != "Heartbeat")
                return false;

            float now = FastUnscaledTime;
            if (_debugLogCooldowns.TryGetValue(category, out float nextAllowed) && now < nextAllowed)
                return false;

            return true;
        }

        [InterpolatedStringHandler]
        public ref struct DebugLogInterpolatedStringHandler
        {
            private StringBuilder _builder;

            public DebugLogInterpolatedStringHandler(
                int literalLength,
                int formattedCount,
                string category,
                out bool shouldAppend)
            {
                if (!CanEmitDebugLog(category))
                {
                    _builder = null;
                    shouldAppend = false;
                    return;
                }
                StringBuilder sb = _sharedLogBuilder;
                if (sb == null)
                {
                    sb = new StringBuilder(Math.Max(256, literalLength + formattedCount * 12));
                    _sharedLogBuilder = sb;
                }
                else
                {
                    sb.Clear();
                }
                _builder = sb;
                shouldAppend = true;
            }

            public void AppendLiteral(string s) => _builder?.Append(s);
            public void AppendFormatted<T>(T value) => _builder?.Append(value);
            public void AppendFormatted<T>(T value, string format)
            {
                if (_builder == null)
                    return;
                if (value is IFormattable formattable)
                    _builder.Append(formattable.ToString(format, null));
                else
                    _builder.Append(value);
            }

            internal bool IsActive => _builder != null;
            internal string GetFormattedText() => _builder != null ? _builder.ToString() : string.Empty;
        }

        private const int AsyncLogRingCapacity = 512;
        private const int AsyncLogRingMask = AsyncLogRingCapacity - 1;

        private struct AsyncLogEntry
        {
            public int Ready;
            public bool IsWarning;
            public string Message;
        }

        private static readonly AsyncLogEntry[] _asyncLogRing = new AsyncLogEntry[AsyncLogRingCapacity];
        private static int _asyncLogWriteSeq;
        private static int _asyncLogReadSeq;
        private static AutoResetEvent _asyncLogWake;
        private static Thread _asyncLogThread;
        private static volatile bool _asyncLogThreadStarted;
        private static readonly object _asyncLogInitLock = new object();

        private static void EnsureAsyncLoggerStarted()
        {
            if (_asyncLogThreadStarted)
                return;

            lock (_asyncLogInitLock)
            {
                if (_asyncLogThreadStarted)
                    return;

                _asyncLogWake = new AutoResetEvent(false);
                _asyncLogThread = new Thread(AsyncLoggerThreadLoop)
                {
                    Name = "ER2AI_AsyncLogger",
                    IsBackground = true,
                    Priority = System.Threading.ThreadPriority.BelowNormal
                };
                _asyncLogThreadStarted = true;
                _asyncLogThread.Start();
            }
        }

        public static void EnqueueAsyncLog(bool isWarning, string message)
        {
            if (string.IsNullOrEmpty(message) || Plugin.Log == null)
                return;

            EnsureAsyncLoggerStarted();

            int pending = Volatile.Read(ref _asyncLogWriteSeq) - Volatile.Read(ref _asyncLogReadSeq);
            if (pending >= AsyncLogRingCapacity - 1)
                return;

            int seq = Interlocked.Increment(ref _asyncLogWriteSeq) - 1;
            int slot = seq & AsyncLogRingMask;
            Volatile.Write(ref _asyncLogRing[slot].Ready, 0);
            _asyncLogRing[slot].IsWarning = isWarning;
            _asyncLogRing[slot].Message = message;
            Volatile.Write(ref _asyncLogRing[slot].Ready, 1);
            _asyncLogWake?.Set();
        }

        private static void AsyncLoggerThreadLoop()
        {
            while (true)
            {
                try
                {
                    _asyncLogWake.WaitOne(200);
                    while (true)
                    {
                        int r = Volatile.Read(ref _asyncLogReadSeq);
                        int w = Volatile.Read(ref _asyncLogWriteSeq);
                        if (r == w)
                            break;

                        int slot = r & AsyncLogRingMask;
                        if (Volatile.Read(ref _asyncLogRing[slot].Ready) == 0)
                        {
                            Thread.Yield();
                            if (Volatile.Read(ref _asyncLogRing[slot].Ready) == 0)
                                break;
                        }

                        bool isWarn = _asyncLogRing[slot].IsWarning;
                        string msg = _asyncLogRing[slot].Message;
                        _asyncLogRing[slot].Message = null;
                        Volatile.Write(ref _asyncLogRing[slot].Ready, 0);
                        Volatile.Write(ref _asyncLogReadSeq, r + 1);

                        if (!string.IsNullOrEmpty(msg) && Plugin.Log != null)
                        {
                            if (isWarn)
                                Plugin.Log.LogWarning(msg);
                            else
                                Plugin.Log.LogInfo(msg);
                        }
                    }
                }
                catch
                {
                    Thread.Sleep(250);
                }
            }
        }

        public static void LogDebug(
            string category,
            [InterpolatedStringHandlerArgument("category")] DebugLogInterpolatedStringHandler message,
            float minInterval = 4.0f)
        {
            if (!message.IsActive || !CanEmitDebugLog(category, minInterval))
                return;

            _debugLogCooldowns[category] = Time.unscaledTime + minInterval;
            _lastDebugLogWriteFrame = Time.frameCount;
            EnqueueAsyncLog(false, $"[Diag:{category}] {message.GetFormattedText()}");
        }

        public static void LogDebug(string category, string message, float minInterval = 4.0f)
        {
            if (!CanEmitDebugLog(category, minInterval))
                return;

            _debugLogCooldowns[category] = Time.unscaledTime + minInterval;
            _lastDebugLogWriteFrame = Time.frameCount;
            EnqueueAsyncLog(false, $"[Diag:{category}] {message}");
        }

        public static int GetConnectedPlayerCount()
        {
            float now = FastUnscaledTime;
            if (now < _nextRoomCheckTime)
                return _cachedRoomPlayerCount;

            _nextRoomCheckTime = now + 1.0f;
            try
            {
                if (PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null)
                {
                    _cachedRoomPlayerCount = MaxInt(1, (int)PhotonNetwork.CurrentRoom.PlayerCount);

                    IntPtr roomPtr = PhotonNetwork.CurrentRoom.Pointer;
                    if (roomPtr != IntPtr.Zero && roomPtr != _lastPublishedRoomPtr && PhotonNetwork.LocalPlayer != null)
                    {
                        ResetCoopRpcNetworkState();
                        EnsureLocalModVersionPublished();
                    }
                }
                else
                {
                    _cachedRoomPlayerCount = 1;
                    if (_lastPublishedRoomPtr != IntPtr.Zero)
                    {
                        _lastPublishedRoomPtr = IntPtr.Zero;
                        _playerModdedCache.Clear();
                        _nextTargetedPlayerChatTime.Clear();
                        ResetCoopRpcNetworkState();
                    }
                }
            }
            catch
            {
                _cachedRoomPlayerCount = 1;
            }
            return _cachedRoomPlayerCount;
        }

        public static bool IsMultiplayerWithRemotePlayers()
        {
            return GetConnectedPlayerCount() > 1;
        }

        internal static float ComputeRelativeSpikeThreshold(float baselineDt, float minFloor, float spikeScale)
        {
            float safeBase = baselineDt > 0.004f ? baselineDt : 0.0167f;
            float scaled = safeBase * spikeScale;
            return scaled > minFloor ? scaled : minFloor;
        }

        internal static float ComputeDesiredSeqUpdateHz(
            int aliveCount,
            int playerCount,
            float dt,
            float baselineDt,
            int targetFrameRate)
        {
            if (playerCount >= 4 || aliveCount <= 75)
                return 0f;

            if (playerCount > 1)
            {
                if (dt < 0.0185f)
                    return Min(120f, aliveCount * 1.15f);
                if (targetFrameRate > 0 && targetFrameRate <= 45 &&
                    baselineDt > 0.020f && dt <= 0.0365f && dt <= baselineDt * 1.12f)
                    return Min(50f, aliveCount * 0.50f);
                return 0f;
            }

            if (dt < 0.0175f)
                return Min(145f, aliveCount * 1.35f);
            if (targetFrameRate > 0 && targetFrameRate <= 45 &&
                baselineDt > 0.020f && dt <= 0.0365f && dt <= baselineDt * 1.12f)
                return Min(60f, aliveCount * 0.60f);
            return 0f;
        }

        private static void UpdateBaselineFrameDtIfNewFrame(int frame, float rawDt)
        {
            if (frame == _lastBaselineFrame || rawDt <= 0.001f || rawDt > 0.50f)
                return;

            _lastBaselineFrame = frame;
            float clamped = rawDt < 0.004f ? 0.004f : (rawDt > 0.055f ? 0.055f : rawDt);
            _baselineFrameDt += (clamped - _baselineFrameDt) * 0.06f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsFrameSpike(float minFloor, float rawDt = -1f)
        {
            float dt = rawDt > 0f ? rawDt : FastUnscaledDeltaTime;
            UpdateBaselineFrameDtIfNewFrame(FastFrameCount, dt);
            float spikeScale = minFloor <= 0.022f ? 1.32f : (minFloor >= 0.035f ? 1.65f : 1.45f);
            return dt > ComputeRelativeSpikeThreshold(_baselineFrameDt, minFloor, spikeScale);
        }

        /// <summary>
        /// Returns true when the current frame time spikes well above the rolling frame-time baseline
        /// and bot brain cycles should briefly coast so human player ping stays low — without starving
        /// steady 30-45 FPS setups. Caps consecutive skips at 3 frames.
        /// </summary>
        public static bool ShouldSkipBotCycleForNetworkPing()
        {
            int frame = FastFrameCount;
            if (frame == _lastPingSkipEvalFrame)
                return _lastPingSkipEvalResult;

            float dt = FastUnscaledDeltaTime;
            UpdateBaselineFrameDtIfNewFrame(frame, dt);

            int players = GetConnectedPlayerCount();
            float minFloor = players >= 6 ? 0.0208f : (players > 1 ? 0.0222f : 0.0265f);
            float relScale = players >= 6 ? 1.25f : (players > 1 ? 1.32f : 1.48f);
            float threshold = ComputeRelativeSpikeThreshold(_baselineFrameDt, minFloor, relScale);
            if (_backgroundFpsCapActive)
            {
                float bgFrameBudget = (1.0f / MaxInt(20, _backgroundFpsCapTarget)) + 0.008f;
                if (threshold < bgFrameBudget)
                    threshold = bgFrameBudget;
            }

            bool shouldSkip = false;
            if (dt > threshold)
            {
                if (_consecutivePingSkips < 3)
                {
                    _consecutivePingSkips++;
                    TotalPingGovernorSkippedCycles++;
                    shouldSkip = true;
                }
                else
                {
                    _consecutivePingSkips = 0;
                }
            }
            else
            {
                _consecutivePingSkips = 0;
            }

            _lastPingSkipEvalFrame = frame;
            _lastPingSkipEvalResult = shouldSkip;
            return shouldSkip;
        }

        /// <summary>
        /// Marks the current frame as having executed heavy spatial/octree/snapshot work
        /// (e.g., vanilla <c>Squad.SquadLeaderRoutine</c> or a full world snapshot rebuild)
        /// so secondary octree sweeps shift to subsequent frames.
        /// </summary>
        public static void NotifyHeavyWorkThisFrame()
        {
            _lastHeavyWorkFrame = FastFrameCount;
        }

        public static void NotifyDirectorWorkThisFrame()
        {
            int frame = FastFrameCount;
            _lastHeavyWorkFrame = frame;
            _lastDirectorWorkFrame = frame;
        }

        public static bool IsHeavyWorkFrame()
        {
            return _lastHeavyWorkFrame == FastFrameCount;
        }

        /// <summary>
        /// Ensures at most ONE global mod director pass (Macro Director, TeamNet GOAP Coordinator,
        /// Snapshot Rebuild, or Dictionary Pruning) executes on any single frame, without allowing
        /// frequent vanilla <c>Squad.SquadLeaderRoutine</c> coroutines (80+/s across 20 squads) to starve directors.
        /// </summary>
        public static bool TryClaimHeavyFrameWorkSlot(bool allowOnModerateFrame = false)
        {
            if (!allowOnModerateFrame && ShouldSkipBotCycleForNetworkPing())
                return false;

            int frame = FastFrameCount;
            if (_lastDirectorWorkFrame == frame)
                return false;

            _lastDirectorWorkFrame = frame;
            _lastHeavyWorkFrame = frame;
            return true;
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
        /// Returns an accurate velocity vector for both locally simulated vehicles (<c>rb.velocity</c>)
        /// and remote Co-op client vehicles whose Rigidbodies are driven via network transform updates
        /// (<see cref="SyncVehicle.last_speed_update"/> / <see cref="SyncVehiclePlane.synchedSpeed"/>).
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

                SyncVehicle sv = vh != null ? GetCachedVehicleSyncher(vh) : veh.vehicleSyncher;
                if (IsUnityAlive(sv))
                {
                    SyncVehiclePlane svp = sv.TryCast<SyncVehiclePlane>();
                    if (!ReferenceEquals(svp, null) && IsUnityAlive(svp))
                    {
                        Vector3 synVel = svp.synchedSpeed;
                        if (VecSqrMag(in synVel) > 0.04f)
                            return synVel;
                    }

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

        private static readonly List<MissionObjective> _reusableFallbackObjectives = new List<MissionObjective>(12);

        public static bool TryFindFallbackObjectiveOrFriendlyPos(string faction, Vector3 fromPos, out Vector3 fallbackPos)
        {
            fallbackPos = Vector3.zero;
            float bestDistSq = float.MaxValue;
            bool found = false;

            try
            {
                BattleManager bm = BattleManager.instance;
                BattlePhase phase = (bm != null && bm.phases != null && bm.currentPhaseNum >= 0 && bm.currentPhaseNum < bm.phases.Length)
                    ? bm.phases[bm.currentPhaseNum]
                    : null;
                if (phase != null)
                {
                    CollectActiveMissionObjectives(phase, _reusableFallbackObjectives);
                    for (int i = 0; i < _reusableFallbackObjectives.Count; i++)
                    {
                        MissionObjective obj = _reusableFallbackObjectives[i];
                        if (obj == null || obj.transform == null)
                            continue;
                        Vector3 oPos = obj.transform.position;
                        float dSq = (oPos - fromPos).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            fallbackPos = oPos;
                            found = true;
                        }
                    }
                    _reusableFallbackObjectives.Clear();
                }

                if (!found && !string.IsNullOrEmpty(faction))
                {
                    EnsureWorldSnapshot();
                    for (int s = 0; s < WorldSquadCount; s++)
                    {
                        ref SquadSnapshot sqSnap = ref WorldSquads[s];
                        if (!sqSnap.LeaderIsAlive || sqSnap.RefOnPlane || sqSnap.IsPlayerInSquad || !AreSameSideFactions(faction, sqSnap.Faction))
                            continue;
                        float dSq = (sqSnap.RefPos - fromPos).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            fallbackPos = sqSnap.RefPos;
                            found = true;
                        }
                    }
                }
            }
            catch { }
            return found;
        }

        private static readonly Dictionary<int, float> _nextTargetedPlayerChatTime = new Dictionary<int, float>(16);
        private static readonly Dictionary<string, string> _vehicleShortNameCache = new Dictionary<string, string>(64, StringComparer.Ordinal);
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

        /// <summary>
        /// Routes local HQ/squad order notifications according to <see cref="VisionConfig.OrderNotificationMode"/>
        /// while keeping urgent artillery/friendly-blast warnings clearly visible.
        /// </summary>
        public static void ShowPlayerOrderOrRadioNotification(string message, bool isUrgentDanger = false)
        {
            if (string.IsNullOrEmpty(message))
                return;

            if (isUrgentDanger)
            {
                try { PlayerController.HintToPlayer(message, false); } catch { }
                return;
            }

            int mode = VisionConfig.OrderNotificationMode != null ? VisionConfig.OrderNotificationMode.Value : 0;
            if (mode <= 0)
            {
                VisionPatches.ShowRadioDispatch(message, 5.5f);
            }
            else if (mode >= 2)
            {
                try { PlayerController.HintToPlayer(message, false); } catch { }
            }
        }

        public static void TryShowLocalPlayerRadioHint(
            Squad targetSquad,
            string message,
            bool requireLeader = false,
            float minInterval = 14.0f,
            bool notifyRemoteVanillaSquadmates = true,
            bool bypassCooldown = false)
        {
            if (string.IsNullOrEmpty(message))
                return;

            float now = Time.time;
            if ((bypassCooldown || now >= _nextLocalPlayerRadioHintTime) &&
                IsLocalPlayerInSquad(targetSquad, out bool isLeader) &&
                (!requireLeader || isLeader))
            {
                _nextLocalPlayerRadioHintTime = bypassCooldown
                    ? Mathf.Max(_nextLocalPlayerRadioHintTime, now + minInterval)
                    : (now + minInterval);
                ShowPlayerOrderOrRadioNotification(message, isUrgentDanger: false);
            }

            if (!notifyRemoteVanillaSquadmates ||
                !IsInMultiplayerRoom() ||
                !IsMasterClient() ||
                targetSquad == null ||
                targetSquad.Pointer == IntPtr.Zero ||
                !targetSquad.IsPlayerInSquad())
            {
                return;
            }

            try
            {
                var units = targetSquad.units;
                if (units == null)
                    return;

                Soldier sqLeader = targetSquad.Leader;
                IntPtr leaderPtr = sqLeader != null ? sqLeader.Pointer : IntPtr.Zero;
                _reusableNotifiedActors.Clear();

                int count = units.Count;
                for (int i = 0; i < count; i++)
                {
                    Soldier u = units[i];
                    if (u == null || !u.IsAlive || !u.IsPlayer())
                        continue;
                    if (requireLeader && u.Pointer != leaderPtr)
                        continue;

                    SyncSoldier syncher = u.soldierSyncher;
                    if (syncher == null || syncher.OwnSyncher)
                        continue;

                    Photon.Realtime.Player remotePlayer = syncher.Controller ?? syncher.Owner;
                    if (remotePlayer == null || remotePlayer.IsLocal || IsPhotonPlayerConfirmedModded(remotePlayer))
                        continue;

                    if (_reusableNotifiedActors.Add(remotePlayer.ActorNumber))
                    {
                        SendTargetedVanillaChatMessage(remotePlayer, message, minInterval);
                    }
                }
                _reusableNotifiedActors.Clear();
            }
            catch { }
        }

        private static readonly string[] WwiiPhoneticAlphabet =
        {
            "Able", "Baker", "Charlie", "Dog", "Easy", "Fox", "George", "How", "Item",
            "Jig", "King", "Love", "Mike", "Nan", "Oboe", "Peter", "Queen", "Roger",
            "Sugar", "Tare", "Uncle", "Victor", "William", "X-Ray", "Yoke", "Zebra"
        };

        /// <summary>
        /// Formats single-letter ER2 squad codes (<c>"A"</c>..<c>"Z"</c>) as authentic WWII Phonetic
        /// callsigns (<c>"Able Squad"</c>, <c>"Baker Squad"</c>, <c>"Easy Squad"</c>) so radio calls
        /// never collide mentally with Objective letters (<c>Point A-E</c>) or keybinds (<c>[E]</c>).
        /// </summary>
        public static string FormatSquadPhoneticCallsign(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return "Allied Squad";

            string raw = null;
            try { raw = sq.squadName; } catch { }
            if (string.IsNullOrWhiteSpace(raw))
                return "Allied Squad";

            string trimmed = raw.Trim();
            if (trimmed.Length == 1)
            {
                char ch = char.ToUpperInvariant(trimmed[0]);
                if (ch >= 'A' && ch <= 'Z')
                    return $"{WwiiPhoneticAlphabet[ch - 'A']} Squad";
            }
            else if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && char.IsDigit(trimmed[1]))
            {
                char ch = char.ToUpperInvariant(trimmed[0]);
                if (ch >= 'A' && ch <= 'Z')
                    return $"{WwiiPhoneticAlphabet[ch - 'A']}-{trimmed[1]} Squad";
            }

            if (trimmed.IndexOf("Squad", StringComparison.OrdinalIgnoreCase) >= 0)
                return trimmed;

            return $"Squad {trimmed}";
        }

        public static string GetSoldierClassLabel(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero)
                return "Soldier";

            try
            {
                if (s.IsAmmoBoxCarrier() &&
                    !s.hasMg &&
                    !s.IsSquadLeader() &&
                    !s.IsRadioman() &&
                    !s.hasSyringe &&
                    !s.isAtUnit &&
                    !s.isSapper &&
                    !s.isMarksMan)
                {
                    return "Ammo Carrier";
                }
            }
            catch { }

            string raw = null;
            try { raw = s.GetClassName(); } catch { }
            if (!string.IsNullOrWhiteSpace(raw) &&
                !raw.StartsWith("Missing", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("loadout_", StringComparison.OrdinalIgnoreCase))
            {
                string trimmed = raw.Trim();
                return trimmed.Length > 24 ? trimmed.Substring(0, 24) : trimmed;
            }

            try
            {
                if (s.IsSquadLeader()) return "Squad Leader";
                if (s.IsRadioman()) return "Radioman";
                if (s.hasSyringe || s.IsMedic()) return "Medic";
                if (s.isAtUnit) return "Anti-Tank";
                if (s.hasGrenadeLauncher) return "Grenadier";
                if (s.isSapper) return "Sapper";
                if (s.isMarksMan) return "Marksman";
                if (s.hasMg) return "Machine Gunner";
                if (s.IsAmmoBoxCarrier()) return "Ammo Carrier";
            }
            catch { }

            return "Rifleman";
        }

        public static string GetVehicleDisplayNameShort(Vehicle veh)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return "Allied Armor";

            string nid = null;
            try { nid = veh.name_id; } catch { }
            if (!string.IsNullOrWhiteSpace(nid) && _vehicleShortNameCache.TryGetValue(nid, out string cached))
                return cached;

            string resolved = null;
            if (!string.IsNullOrWhiteSpace(nid))
            {
                try
                {
                    string loc = Language.GetText(nid);
                    if (!string.IsNullOrWhiteSpace(loc) && !loc.StartsWith("Missing", StringComparison.OrdinalIgnoreCase))
                        resolved = loc.Trim();
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(resolved))
            {
                try
                {
                    string rawName = veh.name;
                    if (!string.IsNullOrWhiteSpace(rawName))
                        resolved = rawName.Replace("(Clone)", "").Replace('_', ' ').Trim();
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(resolved))
                resolved = "Allied Armor";

            if (!string.IsNullOrWhiteSpace(nid))
            {
                if (_vehicleShortNameCache.Count > 96)
                    _vehicleShortNameCache.Clear();
                _vehicleShortNameCache[nid] = resolved;
            }
            return resolved;
        }

        public static string FormatVehicleSupportCallsign(Vehicle veh, Squad crewSq, Vector3? listenerPos = null)
        {
            string vehName = GetVehicleDisplayNameShort(veh);
            string sqCall = crewSq != null && crewSq.Pointer != IntPtr.Zero ? FormatSquadPhoneticCallsign(crewSq) : null;
            string bearing = null;
            if (listenerPos.HasValue && veh != null && veh.Pointer != IntPtr.Zero)
            {
                try
                {
                    Transform tr = veh.transform;
                    if (tr != null)
                        bearing = FormatRelativeBearingAndDistance(listenerPos.Value, tr.position);
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(sqCall) && !string.IsNullOrEmpty(bearing))
                return $"{vehName} ({sqCall}, {bearing})";
            if (!string.IsNullOrEmpty(bearing))
                return $"{vehName} ({bearing})";
            if (!string.IsNullOrEmpty(sqCall))
                return $"{vehName} ({sqCall})";
            return vehName;
        }

        public static string FormatInfantrySupportCallsign(Squad sq, Vector3? listenerPos = null)
        {
            string sqCall = FormatSquadPhoneticCallsign(sq);
            if (listenerPos.HasValue && sq != null && sq.Pointer != IntPtr.Zero)
            {
                try
                {
                    Soldier leader = sq.Leader;
                    if (leader != null && leader.transform != null)
                        return $"{sqCall} ({FormatRelativeBearingAndDistance(listenerPos.Value, leader.transform.position)})";
                }
                catch { }
            }
            return sqCall;
        }

        // =====================================================================
        // Global 0.45s Cached DayNightCycle Darkness / Rain Snapshot & Match Theater
        // =====================================================================
        private static float _nextNightSnapshotTime;
        public static float NightDarkness01 { get; private set; }
        public static float VanillaNightFactor { get; private set; } = 1.0f;
        public static float NightLightSliderMultiplier { get; private set; } = 1.0f;
        public static float NightSilentSightFloorMult { get; private set; } = 0.30f;
        public static float RainIntensity01 { get; private set; }

        internal static void ComputeNightDarknessAndSightFloor(
            float dayMult,
            float nvMult,
            float clouds,
            float lightning,
            float nightSliderMult,
            out float darkness01,
            out float silentFloorMult)
        {
            float clampedSlider = Clamp(nightSliderMult > 0.01f ? nightSliderMult : 1.0f, 0.35f, 2.0f);
            float clampedDay = Clamp01(dayMult);
            float clampedNv = Clamp(nvMult, 0.10f, 1.0f);

            // Scale silent-stealth night sight floor directly from vanilla's Night Light difficulty slider:
            // 0.5x (Realistic pitch dark) -> ~0.18x (floor 0.17x), 1.0x (Normal) -> 0.30x, 1.3x+ (Bright/Easy) -> up to 0.42x.
            if (clampedSlider < 1.0f)
                silentFloorMult = Clamp(Lerp(0.17f, 0.30f, InverseLerp(0.35f, 1.0f, clampedSlider)), 0.17f, 0.30f);
            else
                silentFloorMult = Clamp(Lerp(0.30f, 0.42f, InverseLerp(1.0f, 1.50f, clampedSlider)), 0.30f, 0.42f);

            if (clampedDay >= 0.78f && clampedNv >= 0.92f)
            {
                darkness01 = 0f;
                return;
            }

            float darkFromDay = 1.0f - InverseLerp(0.05f, 0.78f, clampedDay);
            float darkFromNv = 1.0f - InverseLerp(0.16f, 0.92f, clampedNv);
            float darkness = Clamp01(darkFromDay * 0.68f + darkFromNv * 0.32f);
            darkness = Clamp01(darkness * (1.0f + 0.18f * Clamp01(clouds)));

            if (clampedSlider < 1.0f)
            {
                // Darker night slider boosts effective darkness slightly without washing out bright clearings.
                float deepen = 1.0f + 0.25f * InverseLerp(1.0f, 0.35f, clampedSlider);
                darkness = Clamp01(darkness * deepen);
            }
            else if (clampedSlider > 1.0f)
            {
                float ease = 1.0f - 0.28f * InverseLerp(1.0f, 1.60f, clampedSlider);
                darkness = Clamp01(darkness * ease);
            }

            float clampedLightning = Clamp01(lightning);
            if (clampedLightning > 0.12f)
                darkness *= Clamp01(1.0f - 0.75f * clampedLightning);

            darkness01 = darkness;
        }

        public static void UpdateNightVisionSnapshotIfDue()
        {
            float now = FastUnscaledTime;
            if (now < _nextNightSnapshotTime)
                return;

            _nextNightSnapshotTime = now + 0.45f;
            try
            {
                var dnc = Corvostudio.SuperDayNightCycle.DayNightCycle.instance;
                if (!IsUnityAlive(dnc))
                {
                    NightDarkness01 = 0f;
                    VanillaNightFactor = 1.0f;
                    NightLightSliderMultiplier = 1.0f;
                    NightSilentSightFloorMult = 0.30f;
                    RainIntensity01 = 0f;
                    return;
                }

                float rain = Clamp01(Corvostudio.SuperDayNightCycle.DayNightCycle.currentRainIntensity);
                if (rain < 0.01f && Corvostudio.SuperDayNightCycle.DayNightCycle.lastSetWeather == WeatherType.Raining)
                    rain = 1.0f;
                RainIntensity01 = rain;

                float nv = Clamp(Corvostudio.SuperDayNightCycle.DayNightCycle.NightVisionMultiplier, 0.10f, 1.0f);
                VanillaNightFactor = 0.20f + 0.80f * nv;

                float sliderMult = dnc.nightIntensityMultiplier;
                if (sliderMult <= 0.01f)
                {
                    MatchDifficultySettings diff = MatchData.Difficulty;
                    sliderMult = diff != null && diff.nighLightMultiplier > 0.01f ? diff.nighLightMultiplier : 1.0f;
                }
                sliderMult = Clamp(sliderMult, 0.35f, 2.0f);
                NightLightSliderMultiplier = sliderMult;

                ComputeNightDarknessAndSightFloor(
                    dnc.currentDayMultiplier,
                    nv,
                    dnc.cloudsAmount,
                    Corvostudio.SuperDayNightCycle.DayNightCycle.lightningStrength,
                    sliderMult,
                    out float darkness,
                    out float silentFloorMult);

                NightDarkness01 = darkness;
                NightSilentSightFloorMult = silentFloorMult;
            }
            catch
            {
                NightDarkness01 = 0f;
                VanillaNightFactor = 1.0f;
                NightLightSliderMultiplier = 1.0f;
                NightSilentSightFloorMult = 0.30f;
                RainIntensity01 = 0f;
            }
        }

        public enum BattleAtmosphereArchetype : byte
        {
            None = 0,
            Order227NotOneStepBack = 1,
            KesselEncircledPocket = 2,
            UrbanFortress = 3,
            AmphibiousBeachhead = 4,
            SiegeOfBastogne = 5,
            PacificBunkerAndNightGyokusai = 6,
            MountainRidgeGrind = 7,
            BlitzkriegSchwerpunkt = 8,
            NightAirborneCoupDeMain = 9
        }

        public struct BattleTheaterSnapshot
        {
            public IntPtr BattleDataPtr;
            public Gamemap Map;
            public int Year;
            public string InvadersFactionId;
            public string DefendersFactionId;
            public string InvadersBattalionLower;
            public string DefendersBattalionLower;
            public string LocationLower;
            public bool IsNightStart;
            public BattleAtmosphereArchetype Atmosphere;
            public bool IsAmphibiousBeachMap;
            public bool IsOpenDesertOrSteppeMap;
            public bool IsDenseUrbanMap;
            public bool IsJungleOrAtollMap;

            public string GetBattalionLowerForFaction(string faction)
            {
                if (string.IsNullOrEmpty(faction))
                    return string.Empty;
                if (!string.IsNullOrEmpty(InvadersFactionId) && AreSameSideFactions(faction, InvadersFactionId))
                    return InvadersBattalionLower ?? string.Empty;
                if (!string.IsNullOrEmpty(DefendersFactionId) && AreSameSideFactions(faction, DefendersFactionId))
                    return DefendersBattalionLower ?? string.Empty;
                return string.Empty;
            }
        }

        private static BattleTheaterSnapshot _cachedTheaterSnapshot;
        public static int BattleTheaterGeneration { get; private set; } = 1;

        public struct MissionAiOverrides
        {
            public bool HasOverride;
            public string SourcePath;
            public bool HasAtmosphereOverride;
            public BattleAtmosphereArchetype AtmosphereOverride;
            public bool NoRadiomanHqFallback;
            public bool AllowRadioCommandNet;
            public float DefenderFrontlineBias;
            public bool DefenderCounterPush;
            public float InvaderObjectiveGuardRatio;
            public bool InvaderCounterFlank;
            public float FlankRatio;
            public float Aggression;
            public float CoverDiscipline;
            public float TankStandoffMeters;
            public float ArtilleryStandoffMeters;

            public static MissionAiOverrides Default => new MissionAiOverrides
            {
                HasOverride = false,
                SourcePath = string.Empty,
                HasAtmosphereOverride = false,
                AtmosphereOverride = BattleAtmosphereArchetype.None,
                NoRadiomanHqFallback = true,
                AllowRadioCommandNet = true,
                DefenderFrontlineBias = 1.0f,
                DefenderCounterPush = true,
                InvaderObjectiveGuardRatio = -1.0f,
                InvaderCounterFlank = true,
                FlankRatio = 1.0f,
                Aggression = 1.0f,
                CoverDiscipline = 1.0f,
                TankStandoffMeters = 0f,
                ArtilleryStandoffMeters = 0f
            };
        }

        public static MissionAiOverrides ActiveMissionOverrides { get; private set; } = MissionAiOverrides.Default;
        private static bool _missionOverridesExampleChecked;

        private static string StripJsonComments(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;
            var sb = new StringBuilder(raw.Length);
            bool inStr = false;
            bool esc = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"')
                {
                    inStr = true;
                    sb.Append(c);
                    continue;
                }
                if (c == '/' && i + 1 < raw.Length)
                {
                    char next = raw[i + 1];
                    if (next == '/')
                    {
                        i += 2;
                        while (i < raw.Length && raw[i] != '\n' && raw[i] != '\r')
                            i++;
                        i--;
                        continue;
                    }
                    if (next == '*')
                    {
                        i += 2;
                        while (i + 1 < raw.Length && !(raw[i] == '*' && raw[i + 1] == '/'))
                            i++;
                        i++;
                        continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string NormalizeJsonKey(string rawKey)
        {
            if (string.IsNullOrEmpty(rawKey))
                return string.Empty;
            var sb = new StringBuilder(rawKey.Length);
            for (int i = 0; i < rawKey.Length; i++)
            {
                char c = rawKey[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static bool TryParseJsonAtmosphere(string val, out BattleAtmosphereArchetype atmo)
        {
            atmo = BattleAtmosphereArchetype.None;
            if (string.IsNullOrWhiteSpace(val))
                return false;
            string s = val.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) &&
                num >= 0 && num <= (int)BattleAtmosphereArchetype.NightAirborneCoupDeMain)
            {
                atmo = (BattleAtmosphereArchetype)num;
                return true;
            }
            switch (NormalizeJsonKey(s))
            {
                case "none":
                case "default":
                    atmo = BattleAtmosphereArchetype.None;
                    return true;
                case "order227":
                case "order227notonestepback":
                    atmo = BattleAtmosphereArchetype.Order227NotOneStepBack;
                    return true;
                case "kessel":
                case "kesselencircledpocket":
                case "encircledpocket":
                    atmo = BattleAtmosphereArchetype.KesselEncircledPocket;
                    return true;
                case "urban":
                case "urbanfortress":
                    atmo = BattleAtmosphereArchetype.UrbanFortress;
                    return true;
                case "amphibious":
                case "amphibiousbeachhead":
                case "beachhead":
                    atmo = BattleAtmosphereArchetype.AmphibiousBeachhead;
                    return true;
                case "bastogne":
                case "siegeofbastogne":
                    atmo = BattleAtmosphereArchetype.SiegeOfBastogne;
                    return true;
                case "pacific":
                case "pacificbunker":
                case "pacificbunkerandnightgyokusai":
                    atmo = BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai;
                    return true;
                case "mountain":
                case "mountainridgegrind":
                case "ridge":
                    atmo = BattleAtmosphereArchetype.MountainRidgeGrind;
                    return true;
                case "blitzkrieg":
                case "blitzkriegschwerpunkt":
                case "schwerpunkt":
                    atmo = BattleAtmosphereArchetype.BlitzkriegSchwerpunkt;
                    return true;
                case "nightairborne":
                case "nightairbornecoupdemain":
                    atmo = BattleAtmosphereArchetype.NightAirborneCoupDeMain;
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryParseJsonBool(string rawVal, out bool bVal)
        {
            bVal = false;
            if (string.IsNullOrWhiteSpace(rawVal))
                return false;
            string t = rawVal.Trim();
            if (bool.TryParse(t, out bVal))
                return true;
            if (t == "1") { bVal = true; return true; }
            if (t == "0") { bVal = false; return true; }
            return false;
        }

        private static bool TryParseJsonFloat(string rawVal, out float fVal)
        {
            fVal = 0f;
            if (string.IsNullOrWhiteSpace(rawVal))
                return false;
            return float.TryParse(rawVal.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out fVal) &&
                   !float.IsNaN(fVal) && !float.IsInfinity(fVal);
        }

        public static MissionAiOverrides ParseMissionOverridesJson(string json, MissionAiOverrides? baseOverrides = null)
        {
            MissionAiOverrides ov = baseOverrides ?? MissionAiOverrides.Default;
            if (string.IsNullOrWhiteSpace(json))
                return ov;

            string clean = StripJsonComments(json);
            int idx = 0;
            int len = clean.Length;
            while (idx < len && char.IsWhiteSpace(clean[idx]))
                idx++;
            if (idx >= len || clean[idx] != '{')
                return ov;
            idx++;

            bool parsedAnyValidField = false;
            while (idx < len)
            {
                while (idx < len && (char.IsWhiteSpace(clean[idx]) || clean[idx] == ','))
                    idx++;
                if (idx >= len || clean[idx] == '}')
                    break;

                if (clean[idx] != '"')
                    return baseOverrides ?? MissionAiOverrides.Default;

                idx++;
                var keySb = new StringBuilder(32);
                while (idx < len)
                {
                    char kc = clean[idx++];
                    if (kc == '\\' && idx < len)
                    {
                        keySb.Append(clean[idx++]);
                        continue;
                    }
                    if (kc == '"')
                        break;
                    keySb.Append(kc);
                }

                while (idx < len && char.IsWhiteSpace(clean[idx]))
                    idx++;
                if (idx >= len || clean[idx] != ':')
                    return baseOverrides ?? MissionAiOverrides.Default;
                idx++;

                while (idx < len && char.IsWhiteSpace(clean[idx]))
                    idx++;
                if (idx >= len)
                    break;

                string rawVal;
                if (clean[idx] == '"')
                {
                    idx++;
                    var valSb = new StringBuilder(32);
                    while (idx < len)
                    {
                        char vc = clean[idx++];
                        if (vc == '\\' && idx < len)
                        {
                            valSb.Append(clean[idx++]);
                            continue;
                        }
                        if (vc == '"')
                            break;
                        valSb.Append(vc);
                    }
                    rawVal = valSb.ToString();
                }
                else
                {
                    int vStart = idx;
                    int depth = 0;
                    while (idx < len)
                    {
                        char vc = clean[idx];
                        if (vc == '{' || vc == '[') depth++;
                        else if ((vc == '}' || vc == ']') && depth > 0) depth--;
                        else if (depth == 0 && (vc == ',' || vc == '}')) break;
                        idx++;
                    }
                    rawVal = clean.Substring(vStart, idx - vStart).Trim();
                }

                switch (NormalizeJsonKey(keySb.ToString()))
                {
                    case "atmosphere":
                    case "atmosphereoverride":
                        parsedAnyValidField = true;
                        if (TryParseJsonAtmosphere(rawVal, out BattleAtmosphereArchetype atmo))
                        {
                            ov.HasAtmosphereOverride = true;
                            ov.AtmosphereOverride = atmo;
                        }
                        break;
                    case "noradiomanhqfallback":
                    case "noradiomanfallback":
                        if (TryParseJsonBool(rawVal, out bool nr))
                        {
                            ov.NoRadiomanHqFallback = nr;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "allowradiocommandnet":
                    case "radionet":
                        if (TryParseJsonBool(rawVal, out bool ar))
                        {
                            ov.AllowRadioCommandNet = ar;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "defenderfrontlinebias":
                    case "frontlinebias":
                        if (TryParseJsonFloat(rawVal, out float dfb))
                        {
                            ov.DefenderFrontlineBias = Math.Min(2.0f, Math.Max(0.5f, dfb));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "defendercounterpush":
                    case "counterpush":
                        if (TryParseJsonBool(rawVal, out bool dcp))
                        {
                            ov.DefenderCounterPush = dcp;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "invaderobjectiveguardratio":
                    case "objectiveguardratio":
                        if (TryParseJsonFloat(rawVal, out float iog))
                        {
                            ov.InvaderObjectiveGuardRatio = iog < 0f ? -1.0f : Math.Min(0.65f, Math.Max(0f, iog));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "invadercounterflank":
                    case "counterflank":
                        if (TryParseJsonBool(rawVal, out bool icf))
                        {
                            ov.InvaderCounterFlank = icf;
                            parsedAnyValidField = true;
                        }
                        break;
                    case "flankratio":
                    case "flanking":
                        if (TryParseJsonFloat(rawVal, out float fr))
                        {
                            ov.FlankRatio = Math.Min(1.8f, Math.Max(0.4f, fr));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "aggression":
                        if (TryParseJsonFloat(rawVal, out float ag))
                        {
                            ov.Aggression = Math.Min(1.6f, Math.Max(0.5f, ag));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "coverdiscipline":
                    case "coverhold":
                        if (TryParseJsonFloat(rawVal, out float cd))
                        {
                            ov.CoverDiscipline = Math.Min(1.6f, Math.Max(0.5f, cd));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "tankstandoffmeters":
                    case "tankstandoff":
                        if (TryParseJsonFloat(rawVal, out float ts))
                        {
                            ov.TankStandoffMeters = ts <= 0f ? 0f : Math.Min(130.0f, Math.Max(45.0f, ts));
                            parsedAnyValidField = true;
                        }
                        break;
                    case "artillerystandoffmeters":
                    case "artillerystandoff":
                    case "spastandoffmeters":
                        if (TryParseJsonFloat(rawVal, out float ars))
                        {
                            ov.ArtilleryStandoffMeters = ars <= 0f ? 0f : Math.Min(320.0f, Math.Max(110.0f, ars));
                            parsedAnyValidField = true;
                        }
                        break;
                }
            }

            if (parsedAnyValidField)
                ov.HasOverride = true;
            return ov;
        }

        private static string SanitizeOverrideFileStem(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            string trimmed = raw.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool bad = false;
                for (int k = 0; k < invalid.Length; k++)
                {
                    if (c == invalid[k]) { bad = true; break; }
                }
                sb.Append(bad ? '_' : c);
            }
            return sb.ToString();
        }

        private static MissionAiOverrides LoadActiveMissionOverridesForBattle(BattleData bd)
        {
            MissionAiOverrides ov = MissionAiOverrides.Default;
            try
            {
                string missionsDir = Path.Combine(BepInEx.Paths.ConfigPath, "BattleHardened_Missions");
                if (!_missionOverridesExampleChecked)
                {
                    _missionOverridesExampleChecked = true;
                    try
                    {
                        Directory.CreateDirectory(missionsDir);
                        string examplePath = Path.Combine(missionsDir, "_EXAMPLE.json");
                        if (!File.Exists(examplePath))
                        {
                            File.WriteAllText(examplePath,
                                "{\n" +
                                "  \"_comment\": \"Copy to <battle_id>.json (or place battle_hardened.json in your mission folder). Values shown are defaults.\",\n" +
                                "  \"atmosphere\": \"\",\n" +
                                "  \"noRadiomanHqFallback\": true,\n" +
                                "  \"allowRadioCommandNet\": true,\n" +
                                "  \"defenderFrontlineBias\": 1.0,\n" +
                                "  \"defenderCounterPush\": true,\n" +
                                "  \"invaderObjectiveGuardRatio\": -1.0,\n" +
                                "  \"invaderCounterFlank\": true,\n" +
                                "  \"flankRatio\": 1.0,\n" +
                                "  \"aggression\": 1.0,\n" +
                                "  \"coverDiscipline\": 1.0,\n" +
                                "  \"tankStandoffMeters\": 0.0,\n" +
                                "  \"artilleryStandoffMeters\": 0.0\n" +
                                "}\n",
                                new UTF8Encoding(false));
                        }
                    }
                    catch { }
                }

                string folderPath = bd != null ? bd.battle_folder : null;
                if (!string.IsNullOrEmpty(folderPath))
                {
                    string localMissionJson = Path.Combine(folderPath, "battle_hardened.json");
                    if (File.Exists(localMissionJson))
                    {
                        MissionAiOverrides parsedLocal = ParseMissionOverridesJson(File.ReadAllText(localMissionJson), ov);
                        if (parsedLocal.HasOverride)
                        {
                            parsedLocal.SourcePath = localMissionJson;
                            ov = parsedLocal;
                        }
                    }
                }

                if (bd != null && Directory.Exists(missionsDir))
                {
                    string[] stems =
                    {
                        SanitizeOverrideFileStem(bd.battle_id),
                        SanitizeOverrideFileStem(bd.location_name),
                        SanitizeOverrideFileStem(bd.map.ToString())
                    };
                    for (int s = stems.Length - 1; s >= 0; s--)
                    {
                        string stem = stems[s];
                        if (string.IsNullOrEmpty(stem) || string.Equals(stem, "_EXAMPLE", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string cfgPath = Path.Combine(missionsDir, stem + ".json");
                        if (!File.Exists(cfgPath))
                            continue;
                        MissionAiOverrides parsedCfg = ParseMissionOverridesJson(File.ReadAllText(cfgPath), ov);
                        if (parsedCfg.HasOverride)
                        {
                            parsedCfg.SourcePath = cfgPath;
                            ov = parsedCfg;
                        }
                    }
                }

                if (ov.HasOverride && Plugin.Log != null)
                {
                    Plugin.Log.LogInfo(
                        $"[MissionOverride] Loaded '{ov.SourcePath}' | Atmo={(ov.HasAtmosphereOverride ? ov.AtmosphereOverride.ToString() : "auto")} | " +
                        $"DefFrontBias={ov.DefenderFrontlineBias:F2} CounterPush={ov.DefenderCounterPush} InvGuard={ov.InvaderObjectiveGuardRatio:F2} " +
                        $"InvCounterFlank={ov.InvaderCounterFlank} Flank={ov.FlankRatio:F2} Aggr={ov.Aggression:F2} CovDisc={ov.CoverDiscipline:F2} " +
                        $"NoRadHQ={ov.NoRadiomanHqFallback}");
                }
            }
            catch { }

            return ov;
        }

        public static BattleAtmosphereArchetype ResolveBattleAtmosphere(
            string mapLower,
            string locationLower,
            string invFac,
            string defFac,
            string invBatLower,
            string defBatLower,
            int year,
            bool isNightStart,
            bool isBeach,
            bool isUrban,
            bool isJungleAtoll,
            bool isSteepRidge)
        {
            mapLower ??= string.Empty;
            locationLower ??= string.Empty;
            invFac ??= string.Empty;
            defFac ??= string.Empty;
            invBatLower ??= string.Empty;
            defBatLower ??= string.Empty;

            // 1. Kessel / Encircled Pocket
            if (locationLower.Contains("gumrak") ||
                locationLower.Contains("pocket") ||
                locationLower.Contains("noose") ||
                locationLower.Contains("kessel") ||
                locationLower.Contains("budapest has fallen") ||
                locationLower.Contains("encircl") ||
                locationLower.Contains("trapped") ||
                (mapLower.Contains("stalingrad") && year >= 1943 && defFac.StartsWith("Germany", StringComparison.OrdinalIgnoreCase)))
            {
                return BattleAtmosphereArchetype.KesselEncircledPocket;
            }

            // 2. Order No. 227 ("Not One Step Back")
            if ((mapLower.Contains("stalingrad") ||
                 locationLower.Contains("volga") ||
                 locationLower.Contains("mamayev") ||
                 locationLower.Contains("red october") ||
                 locationLower.Contains("pavlov") ||
                 locationLower.Contains("univermag") ||
                 locationLower.Contains("barrikady") ||
                 locationLower.Contains("tractor") ||
                 locationLower.Contains("grain elevator")) &&
                (defFac.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase) ||
                 invFac.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase)))
            {
                return BattleAtmosphereArchetype.Order227NotOneStepBack;
            }

            // 3. Siege of Bastogne ("NUTS!")
            if (locationLower.Contains("bastogne") ||
                locationLower.Contains("foy") ||
                locationLower.Contains("noville") ||
                locationLower.Contains("marvie") ||
                locationLower.Contains("nuts") ||
                ((mapLower.Contains("bulge") || mapLower.Contains("ardennes")) &&
                 (defBatLower.Contains("101") || defBatLower.Contains("airborne") || locationLower.Contains("siege"))))
            {
                return BattleAtmosphereArchetype.SiegeOfBastogne;
            }

            // 4. Night Coup de Main / Airborne
            if (locationLower.Contains("pegasus") ||
                locationLower.Contains("sainte-m") ||
                locationLower.Contains("sainte m") ||
                locationLower.Contains("st mere") ||
                locationLower.Contains("advance by darkness") ||
                locationLower.Contains("airfield drop") ||
                locationLower.Contains("paradrop") ||
                locationLower.Contains("drop zone") ||
                (isNightStart && !isJungleAtoll &&
                 (invBatLower.Contains("airborne") ||
                  invBatLower.Contains("parachut") ||
                  invBatLower.Contains("fallschirm") ||
                  invBatLower.Contains("glider"))))
            {
                return BattleAtmosphereArchetype.NightAirborneCoupDeMain;
            }

            // 5. Pacific Bunker & Night Gyokusai (night/bunker Pacific island phases beat generic beach tag)
            bool hasJapan = defFac.StartsWith("Japan", StringComparison.OrdinalIgnoreCase) ||
                            invFac.StartsWith("Japan", StringComparison.OrdinalIgnoreCase);
            bool pacificIsland = isJungleAtoll ||
                                 mapLower.Contains("kwajalein") ||
                                 mapLower.Contains("makin") ||
                                 mapLower.Contains("roinamur") ||
                                 mapLower.Contains("iwo") ||
                                 locationLower.Contains("iwo") ||
                                 locationLower.Contains("suribachi") ||
                                 locationLower.Contains("motoyama") ||
                                 locationLower.Contains("blackest sands") ||
                                 locationLower.Contains("hill 362");
            if (pacificIsland && hasJapan &&
                (isNightStart ||
                 locationLower.Contains("midnight") ||
                 locationLower.Contains("last of") ||
                 locationLower.Contains("bunker") ||
                 locationLower.Contains("pillbox")))
            {
                return BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai;
            }

            // 6. Amphibious Beachhead Assault
            if (locationLower.Contains("omaha") ||
                locationLower.Contains("utah") ||
                locationLower.Contains("gold") ||
                locationLower.Contains("juno") ||
                locationLower.Contains("sword") ||
                (locationLower.Contains("pointe du hoc") && !locationLower.Contains("counterattack")) ||
                locationLower.Contains("beach") ||
                locationLower.Contains("landing") ||
                locationLower.Contains("amphib") ||
                locationLower.Contains("shore") ||
                locationLower.Contains("anzio") ||
                locationLower.Contains("d-day") ||
                locationLower.Contains("red 1") ||
                locationLower.Contains("red 2") ||
                locationLower.Contains("blue 1") ||
                locationLower.Contains("blackest sands") ||
                (isBeach && (locationLower.Contains("invasion") || locationLower.Contains("harbor") || locationLower.Contains("harbour"))))
            {
                return BattleAtmosphereArchetype.AmphibiousBeachhead;
            }

            // 5b. Inland Pacific Bunker & Night Gyokusai fallback
            if (pacificIsland && hasJapan)
            {
                return BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai;
            }

            // 7. Mountain / Ridge Grind
            if ((locationLower.Contains("cassino") && !locationLower.Contains("streets") && !locationLower.Contains("town")) ||
                locationLower.Contains("snakeshead") ||
                locationLower.Contains("castle hill") ||
                locationLower.Contains("takrouna") ||
                locationLower.Contains("longstop") ||
                locationLower.Contains("monte") ||
                locationLower.Contains("ridge") ||
                locationLower.Contains("summit") ||
                locationLower.Contains("monastery") ||
                locationLower.Contains("abbey") ||
                (isSteepRidge && !isUrban))
            {
                return BattleAtmosphereArchetype.MountainRidgeGrind;
            }

            // 8. Blitzkrieg / Schwerpunkt
            if (mapLower.Contains("stonne") ||
                mapLower.Contains("balaton") ||
                locationLower.Contains("sedan") ||
                locationLower.Contains("stonne") ||
                locationLower.Contains("kasserine") ||
                locationLower.Contains("sidi-bou-zid") ||
                locationLower.Contains("sidi bou zid") ||
                locationLower.Contains("frühlingswind") ||
                locationLower.Contains("fruhlingswind") ||
                locationLower.Contains("wiking") ||
                locationLower.Contains("blitz") ||
                locationLower.Contains("spearhead") ||
                locationLower.Contains("breakthrough"))
            {
                return BattleAtmosphereArchetype.BlitzkriegSchwerpunkt;
            }

            // 9. Urban Fortress / House-to-House
            if (isUrban ||
                locationLower.Contains("sihang") ||
                locationLower.Contains("warehouse") ||
                locationLower.Contains("guanghua") ||
                locationLower.Contains("house to house") ||
                locationLower.Contains("house-to-house") ||
                locationLower.Contains("streets") ||
                locationLower.Contains("block by block") ||
                locationLower.Contains("factory") ||
                locationLower.Contains("citadel") ||
                locationLower.Contains("fortress"))
            {
                return BattleAtmosphereArchetype.UrbanFortress;
            }

            return BattleAtmosphereArchetype.None;
        }

        public static string GetBattleAtmosphereDispatchText(BattleAtmosphereArchetype arch)
        {
            switch (arch)
            {
                case BattleAtmosphereArchetype.Order227NotOneStepBack:
                    return "[HQ Dispatch] ORDER NO. 227: 'Not one step back!' - Soviet squads hold firm around officers; storm-group CQB active.";
                case BattleAtmosphereArchetype.KesselEncircledPocket:
                    return "[HQ Dispatch] ENCIRCLED POCKET: Supply lines severed - defenders scavenge aggressively and hold fortified strongpoints.";
                case BattleAtmosphereArchetype.UrbanFortress:
                    return "[HQ Dispatch] URBAN FORTRESS: House-to-house doctrine - heavy grenade clearing and dogged strongpoint defense.";
                case BattleAtmosphereArchetype.AmphibiousBeachhead:
                    return "[HQ Dispatch] AMPHIBIOUS ASSAULT: Push off the beach under smoke - coastal strongpoints heavily manned.";
                case BattleAtmosphereArchetype.SiegeOfBastogne:
                    return "[HQ Dispatch] SIEGE OF BASTOGNE ('NUTS!'): Perimeter hold - defenders dig in tight with heightened squad cohesion.";
                case BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai:
                    return "[HQ Dispatch] ISLAND GARRISON: Defenders dug deep into bunkers - stay alert for close-quarters night counterattacks.";
                case BattleAtmosphereArchetype.MountainRidgeGrind:
                    return "[HQ Dispatch] RIDGE ASSAULT: Uphill fire lanes covered - smoke screens and fire-base suppression emphasized.";
                case BattleAtmosphereArchetype.BlitzkriegSchwerpunkt:
                    return "[HQ Dispatch] SCHWERPUNKT: Rapid armored spearhead - attackers press aggressive breakthroughs; AT strongpoints on alert.";
                case BattleAtmosphereArchetype.NightAirborneCoupDeMain:
                    return "[HQ Dispatch] NIGHT AIRBORNE OP: Low visibility - autonomous small-unit flanking and close-quarters shock active.";
                default:
                    return string.Empty;
            }
        }

        public static BattleTheaterSnapshot GetBattleTheaterSnapshot()
        {
            try
            {
                BattleData bd = BattleManager.GetCurrentBattleData();
                IntPtr bdPtr = (bd != null && bd.Pointer != IntPtr.Zero) ? bd.Pointer : IntPtr.Zero;
                if (bdPtr == _cachedTheaterSnapshot.BattleDataPtr)
                    return _cachedTheaterSnapshot;

                if (bdPtr == IntPtr.Zero)
                {
                    _cachedTheaterSnapshot = default;
                    ActiveMissionOverrides = MissionAiOverrides.Default;
                    BattleTheaterGeneration++;
                    return _cachedTheaterSnapshot;
                }

                MissionAiOverrides loadedOverrides = LoadActiveMissionOverridesForBattle(bd);
                ActiveMissionOverrides = loadedOverrides;

                Gamemap map = bd.map;
                int year = bd.year;
                string invFac = InternFaction(bd.invadersFaction_id ?? string.Empty);
                string defFac = InternFaction(bd.defendersFaction_id ?? string.Empty);
                string invBat = ((bd.invadersBatalion_id ?? string.Empty) + " " + (bd.invadersBatalion ?? string.Empty)).Trim().ToLowerInvariant();
                string defBat = ((bd.defendersBatalion_id ?? string.Empty) + " " + (bd.defendersBatalion ?? string.Empty)).Trim().ToLowerInvariant();
                string locDisplay = string.Empty;
                try { locDisplay = bd.GetLocationName() ?? string.Empty; } catch { }
                string safeSaveId = string.Empty;
                try { safeSaveId = bd.SaveDataId ?? string.Empty; } catch { }
                string safeFolder = string.Empty;
                try { safeFolder = bd.battle_folder ?? string.Empty; } catch { }
                string battleIdLower = ((bd.battle_id ?? string.Empty) + " " + safeSaveId + " " + safeFolder).Trim().ToLowerInvariant();
                string locLower = (locDisplay + " " + (bd.location_name ?? string.Empty) + " " + (bd.location_name_id ?? string.Empty) + " " + battleIdLower).Trim().ToLowerInvariant();
                string mapLower = map.ToString().ToLowerInvariant();
                bool isNightStart = bd.TimeHH >= 20 || bd.TimeHH <= 5;

                bool isIwoJima = mapLower.Contains("iwo") ||
                                 locLower.Contains("iwo") ||
                                 locLower.Contains("suribachi") ||
                                 locLower.Contains("motoyama") ||
                                 locLower.Contains("blackest sands") ||
                                 locLower.Contains("hill 362");
                bool isIwoBeach = isIwoJima &&
                                  (locLower.Contains("blackest sands") ||
                                   locLower.Contains("beach") ||
                                   locLower.Contains("landing"));

                bool isBeach = map == Gamemap.Normandy ||
                               map == Gamemap.Kwajalein ||
                               map == Gamemap.RoiNamur ||
                               map == Gamemap.Makin ||
                               map == Gamemap.Anzio ||
                               map == Gamemap.Kos ||
                               isIwoBeach;

                bool isDesert = map == Gamemap.TunisiaNorth ||
                                map == Gamemap.TunisiaSouth ||
                                map == Gamemap.Balaton ||
                                mapLower.Contains("nomonhan") ||
                                mapLower.Contains("khalkhin") ||
                                mapLower.Contains("aberdeen");

                bool isUrban = map == Gamemap.Stalingrad ||
                               map == Gamemap.Shanghai ||
                               map == Gamemap.Nanking ||
                               map == Gamemap.Budapest ||
                               map == Gamemap.Cassino;

                bool isJungleAtoll = map == Gamemap.Kwajalein ||
                                     map == Gamemap.RoiNamur ||
                                     map == Gamemap.Makin;

                bool isSteepRidge = map == Gamemap.Cassino ||
                                    locLower.Contains("ridge") ||
                                    locLower.Contains("summit") ||
                                    locLower.Contains("hill") ||
                                    locLower.Contains("takrouna") ||
                                    locLower.Contains("snakeshead") ||
                                    (isIwoJima && !isIwoBeach &&
                                     (locLower.Contains("suribachi") ||
                                      locLower.Contains("362") ||
                                      locLower.Contains("hills") ||
                                      locLower.Contains("quarry")));

                BattleAtmosphereArchetype atmosphere = ResolveBattleAtmosphere(
                    mapLower,
                    locLower,
                    invFac,
                    defFac,
                    invBat,
                    defBat,
                    year,
                    isNightStart,
                    isBeach,
                    isUrban,
                    isJungleAtoll,
                    isSteepRidge);
                if (loadedOverrides.HasOverride && loadedOverrides.HasAtmosphereOverride)
                    atmosphere = loadedOverrides.AtmosphereOverride;

                _cachedTheaterSnapshot = new BattleTheaterSnapshot
                {
                    BattleDataPtr = bdPtr,
                    Map = map,
                    Year = year,
                    InvadersFactionId = invFac,
                    DefendersFactionId = defFac,
                    InvadersBattalionLower = invBat,
                    DefendersBattalionLower = defBat,
                    LocationLower = locLower,
                    IsNightStart = isNightStart,
                    Atmosphere = atmosphere,
                    IsAmphibiousBeachMap = isBeach,
                    IsOpenDesertOrSteppeMap = isDesert,
                    IsDenseUrbanMap = isUrban,
                    IsJungleOrAtollMap = isJungleAtoll
                };
                BattleTheaterGeneration++;
            }
            catch { }

            return _cachedTheaterSnapshot;
        }

        private static readonly string[] CompassPoints8 = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        /// <summary>
        /// Formats a relative tactical distance (rounded to 5m) and 8-wind compass bearing
        /// so player-facing radio messages never display raw <c>(x, z)</c> world coordinates.
        /// </summary>
        public static string FormatRelativeBearingAndDistance(Vector3 fromPos, Vector3 targetPos)
        {
            float dx = targetPos.x - fromPos.x;
            float dz = targetPos.z - fromPos.z;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);
            int roundedDist = dist < 5f ? 5 : Mathf.RoundToInt(dist / 5f) * 5;
            if (dist <= 0.1f)
                return $"{roundedDist}m";

            float deg = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
            if (deg < 0f)
                deg += 360f;
            int idx = Mathf.RoundToInt(deg / 45f) & 7;
            return $"{roundedDist}m {CompassPoints8[idx]}";
        }

        /// <summary>
        /// Resolves a vanilla-style objective label matching <c>ObjectiveGUI.RefreshLetterOrIcon</c>
        /// (<c>Point A</c>, <c>Point B</c>, etc. over <c>BattleManager.ActiveObjectives(true)</c> order)
        /// combined with <see cref="MissionObjective.GetDisplayName"/> when set.
        /// </summary>
        public static string GetVanillaObjectiveDisplayName(MissionObjective obj, Vector3? listenerPos, out string shortLetter)
        {
            shortLetter = string.Empty;
            if (obj == null || obj.Pointer == IntPtr.Zero)
                return "Objective";

            IntPtr targetPtr = obj.Pointer;
            int objIndex = -1;
            try
            {
                int runningIdx = 0;
                BattlePhase phase = TryGetCurrentBattlePhase(BattleManager.instance);
                MissionObjective[] phaseObjs = phase != null ? phase.objectives : null;
                if (phaseObjs != null)
                {
                    for (int i = 0; i < phaseObjs.Length; i++)
                    {
                        MissionObjective cand = phaseObjs[i];
                        if (cand == null || cand.Pointer == IntPtr.Zero)
                            continue;
                        if (cand.Pointer == targetPtr)
                        {
                            objIndex = runningIdx;
                            break;
                        }
                        runningIdx++;
                    }
                }

                if (objIndex < 0)
                {
                    var scriptedList = MissionObjectiveScripted.scriptedMissionObjectives;
                    if (scriptedList != null)
                    {
                        int sCount = scriptedList.Count;
                        for (int i = 0; i < sCount; i++)
                        {
                            MissionObjectiveScripted cand = scriptedList[i];
                            if (cand == null || cand.Pointer == IntPtr.Zero)
                                continue;
                            if (cand.Pointer == targetPtr)
                            {
                                objIndex = runningIdx;
                                break;
                            }
                            runningIdx++;
                        }
                    }
                }
            }
            catch { }

            if (objIndex >= 0 && objIndex < 26)
                shortLetter = $"Point {(char)('A' + objIndex)}";
            else if (objIndex >= 26)
                shortLetter = $"Point #{objIndex + 1}";

            string displayName = string.Empty;
            try { displayName = obj.GetDisplayName(); } catch { }
            if (!string.IsNullOrEmpty(displayName))
                displayName = displayName.Trim();

            if (!string.IsNullOrEmpty(shortLetter))
            {
                if (string.IsNullOrEmpty(displayName))
                    return shortLetter;

                string letterOnly = objIndex < 26 ? ((char)('A' + objIndex)).ToString() : string.Empty;
                if (string.Equals(displayName, shortLetter, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(letterOnly) && string.Equals(displayName, letterOnly, StringComparison.OrdinalIgnoreCase)))
                {
                    return shortLetter;
                }

                return $"{shortLetter} ({displayName})";
            }

            if (!string.IsNullOrEmpty(displayName))
                return displayName;

            if (listenerPos.HasValue)
            {
                try { return FormatRelativeBearingAndDistance(listenerPos.Value, obj.GetTaskPosition()); }
                catch { }
            }

            return "Assigned Objective";
        }

        public static string GetVanillaObjectiveDisplayName(MissionObjective obj, Vector3? listenerPos = null)
        {
            return GetVanillaObjectiveDisplayName(obj, listenerPos, out _);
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
                if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero || s.IsPlayer() || !IsLocallyOwnedSoldier(s))
                    continue;

                GameObject go = s.gameObject;
                if (go == null)
                    continue;

                if (s.joinedSquad != null)
                    s.joinedSquad.Leave(s, true);

                ResourcesManager.CleanupNow(go);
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
                EnqueueAsyncLog(true, $"[PatchErr:{site}] {ex.GetType().Name}: {ex.Message}");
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
                $"[MatchSummary] Dur:{dur:F0}s | MaxFrame:{RollingMaxFrameMs:F1}ms Hitches:{TotalHitchesOver28ms} | PatchErrs:{TotalCaughtPatchExceptions}{errSuffix} | CovResvBlk:{CoverReservationsBlockedCount} CovStk:{CoverStackSameNodePeak}/{CoverStackClosePairsPeak}({CoverStackCloseSamples}/{CoverStackAuditTicks}) | Stuck:{VeteranAndTacticsPatches.FootBotUnsticksCount}/{VeteranAndTacticsPatches.TankRockUnsticksCount} Vault:{VeteranAndTacticsPatches.WallsVaulted}(Rej:{VeteranAndTacticsPatches.SlopedVaultsRejectedCount}) | Anoms[Zombie:{AnomalyZombieCount} Pris:{AnomalyPrisonerCount} Melee:{AnomalyMeleeCount} Surr:{AnomalySurrenderCount} RetStall:{AnomalyRetreatStallCount} VehStuck:{AnomalyVehicleStuckCount}] | BotRPC:{BotRpcBudgetGrantedCount}/{BotRpcBudgetThrottledCount}{GetCoopRpcTelemetrySuffix()}");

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

            traits = new TurretFastTraits
            {
                RootVehicle = rootVeh,
                VehHandles = vh,
                IsCommanderTurret = _classTurretCommander != IntPtr.Zero
                    ? IsNativePtrAssignableTo(ptr, _classTurretCommander)
                    : !ReferenceEquals(turret.TryCast<TurretCommander>(), null),
                IsExposedCrewSeat = seat != null && seat.showUnitSet,
                IsAA = turret.isAA,
                IsIndirectOrArty = turret.IsUpIndirectFire() || turret.IsArtillery(),
                CanShoot360 = can360,
                IsSecondaryTurret = isSecondary,
                YawBondDeg = yawBondDeg,
                AimFov = turret.GetAimingFOV()
            };

            _turretTraitsCache[ptr] = traits;
            return traits;
        }

        /// <summary>
        /// Continuous human distance "squint" FOV curve: wide peripheral/ear awareness up close,
        /// tapering smoothly with distance so observers neither freeze blind at 21m nor keep 160-degree vision at 75m.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateHumanSquintHalfFov(float dist, float closeOmniRange, float midMaxDist, float midHalfFov, float longHalfFov)
        {
            float omniRadius = Clamp(closeOmniRange, 6.0f, 14.0f);
            if (dist <= omniRadius)
                return 180.0f;

            float nearBandEnd = Max(omniRadius + 14.0f, 34.0f);
            if (dist <= nearBandEnd)
            {
                float tNear = (dist - omniRadius) / (nearBandEnd - omniRadius);
                return Lerp(136.0f, Max(midHalfFov, 90.0f), tNear);
            }

            float midEnd = Max(nearBandEnd + 25.0f, midMaxDist);
            if (dist <= midEnd)
            {
                float tMid = (dist - nearBandEnd) / (midEnd - nearBandEnd);
                return Lerp(Max(midHalfFov, 90.0f), Min(midHalfFov, 64.0f), tMid);
            }

            float farEnd = Max(midEnd + 95.0f, 210.0f);
            float tFar = Clamp01((dist - midEnd) / (farEnd - midEnd));
            return Lerp(Min(midHalfFov, 64.0f), Clamp(longHalfFov, 26.0f, 52.0f), tFar);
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

        /// <summary>
        /// Extends a soldier's alertness window (<see cref="Soldier.SetAlertedFor"/>) without forcing
        /// <c>pointGunEndTime = Time.time + 3.0f</c> when the soldier does not currently have an
        /// engageable visible target (<c>HasEnemyAndCanFireAtHim</c>). This prevents stationary
        /// defenders behind cover/walls/windows from raising their rifle into the shooting posture
        /// every 250ms and oscillating against <c>CheckTowardWallTps(1.0f)</c>.
        /// </summary>
        public static void RefreshAlertnessWithoutRaisingGun(Soldier soldier, float duration)
        {
            SoldierFastHandles h = GetOrCreateSoldierHandles(soldier);
            if (h == null || h.Ref == null)
                return;

            float now = Time.time;
            float prevPointGunEnd = h.Ref.pointGunEndTime;
            h.Ref.SetAlertedFor(duration);

            SoldierAI ai = h.Ai;
            bool canFireAtVisibleEnemy = !ReferenceEquals(ai, null) && ai != null && ai.HasEnemyAndCanFireAtHim;
            if (!canFireAtVisibleEnemy)
            {
                h.Ref.pointGunEndTime = h.Ref.isTowardWallTps
                    ? Mathf.Min(prevPointGunEnd, now)
                    : prevPointGunEnd;
            }
        }

        /// <summary>
        /// Bounds a <see cref="Soldier.RotateToward"/> delta-time input so native
        /// <c>signedAngle * 5.0f * dt</c> never exceeds <paramref name="maxDegPerSec"/> or snaps on FPS dips.
        /// </summary>
        internal static float ClampTurnDeltaForMaxRate(float angleDeg, float rawDt, float maxDegPerSec)
        {
            if (rawDt <= 0f || maxDegPerSec <= 0f || angleDeg <= 0.01f)
                return 0f;

            float dt = rawDt > 0.05f ? 0.05f : rawDt;
            float maxStepDeg = maxDegPerSec * dt;
            float maxDtForCap = maxStepDeg / Max(1.0f, angleDeg * 5.0f);
            return dt < maxDtForCap ? dt : maxDtForCap;
        }

        /// <summary>
        /// Rotates a soldier smoothly toward horizontal <paramref name="flatDir"/> using a bounded turn rate.
        /// </summary>
        public static void RotateSoldierClamped(Soldier soldier, Vector3 flatDir, float deltaTime, float maxDegPerSec = 360f)
        {
            SoldierFastHandles h = GetOrCreateSoldierHandles(soldier);
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr) || deltaTime <= 0f)
                return;

            flatDir.y = 0f;
            float sq = VecSqrMag(in flatDir);
            if (sq < 0.001f)
                return;

            Vector3 normDir = VecScale(in flatDir, 1f / MathF.Sqrt(sq));
            Soldier s = h.Ref;
            float angleDeg = HorizontalAngleToDirection(s, normDir);
            float clampedDt = ClampTurnDeltaForMaxRate(angleDeg, deltaTime, maxDegPerSec);
            if (clampedDt > 0f)
                s.RotateToward(normDir, clampedDt);
        }

        /// <summary>
        /// Rotates a soldier's body horizontally toward <paramref name="flatDir"/> via
        /// <see cref="Soldier.RotateToward"/> while clamping angular turn speed and preventing native
        /// <c>RotateToward</c> (<c>0x18076060C</c>) from forcing <c>pointGunEndTime = Time.time + 1.5f</c>
        /// or twisting <c>lookRotation.leftRight</c> when the soldier is not actively aiming at an enemy.
        /// </summary>
        public static void RotateBodyWithoutRaisingGun(Soldier soldier, Vector3 flatDir, float deltaTime, float maxDegPerSec = 260f, bool unwindTorsoTwist = false)
        {
            SoldierFastHandles h = GetOrCreateSoldierHandles(soldier);
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr) || deltaTime <= 0f)
                return;

            flatDir.y = 0f;
            float sq = VecSqrMag(in flatDir);
            if (sq < 0.001f)
                return;

            Vector3 normDir = VecScale(in flatDir, 1f / MathF.Sqrt(sq));
            Soldier s = h.Ref;
            float angleDeg = HorizontalAngleToDirection(s, normDir);
            float clampedDt = ClampTurnDeltaForMaxRate(angleDeg, deltaTime, maxDegPerSec);
            if (clampedDt <= 0f)
                return;

            float now = FastTime;
            float prevPointGunEnd = s.pointGunEndTime;
            SoldierAI ai = h.Ai;
            bool isActivelyAiming = now < prevPointGunEnd &&
                                    !s.isTowardWallTps &&
                                    !ReferenceEquals(ai, null) &&
                                    IsUnityNativePtrAlive(h.AiPtr) &&
                                    HasEnemyAndCanFireAtHimFast(ai);

            if (isActivelyAiming && !unwindTorsoTwist)
            {
                s.RotateToward(normDir, clampedDt);
                return;
            }

            LookParameters lookRot = h.CachedLookRot;
            if (!h.LookRotChecked)
            {
                lookRot = s.lookRotation;
                h.CachedLookRot = lookRot;
                h.LookRotChecked = true;
            }

            float prevLeftRight = lookRot != null ? lookRot.leftRight : 0f;
            float prevUpDown = lookRot != null ? lookRot.upDown : 0f;

            s.RotateToward(normDir, clampedDt);

            if (!isActivelyAiming)
            {
                s.pointGunEndTime = s.isTowardWallTps
                    ? Min(prevPointGunEnd, now)
                    : prevPointGunEnd;
            }

            if (lookRot != null)
            {
                lookRot.leftRight = unwindTorsoTwist
                    ? Mathf.MoveTowards(prevLeftRight, 0f, maxDegPerSec * deltaTime)
                    : prevLeftRight;
                lookRot.upDown = prevUpDown;
            }
        }

        /// <summary>
        /// Moves an AI bot smoothly toward <paramref name="targetPos"/> while stopping at
        /// <paramref name="standoffDist"/> meters so bots never body-hug squadmates/corpses.
        /// Uses vanilla async <c>CPathFinding</c> (<see cref="SoldierAI.MoveDestination"/> +
        /// <see cref="SoldierAI.UpdatePath"/>) for longer, sloped, or obstructed routes, and
        /// reserves <see cref="SoldierAI.MoveDirectlyToward"/> strictly for unobstructed level
        /// micro-steps (&lt;= 2.5m).
        /// </summary>
        public static VoiceManager.VoiceClip ResolveSafeVoiceClip(
            Soldier s,
            VoiceManager.VoiceClip clip,
            bool allowYesVariation = true)
        {
            if (ReferenceEquals(s, null) || s == null || s.Pointer == IntPtr.Zero)
                return clip;

            if (clip == VoiceManager.VoiceClip.keepYourHeadDown)
            {
                try
                {
                    VoiceManager vm = s._voice;
                    if (vm == null || vm.keepYourHeadDown == null || vm.keepYourHeadDown.Length == 0)
                        return VoiceManager.VoiceClip.imUnderFire;
                }
                catch
                {
                    return VoiceManager.VoiceClip.imUnderFire;
                }
            }
            else if (allowYesVariation && clip == VoiceManager.VoiceClip.yesSir && s.IsAI())
            {
                if ((GetDeterministicHash(s.Pointer, (int)(Time.time * 2.0f)) & 15) < 7)
                    return VoiceManager.VoiceClip.yes;
            }

            return clip;
        }

        public static void MoveBotTowardPosition(
            SoldierAI ai,
            Soldier soldier,
            Vector3 targetPos,
            float standoffDist = 0f,
            float minDirectDuration = 1.2f)
        {
            if (ai == null || soldier == null || soldier.transform == null)
                return;

            Vector3 myPos = soldier.transform.position;
            Vector3 flatDelta = targetPos - myPos;
            flatDelta.y = 0f;
            float flatDistSq = flatDelta.sqrMagnitude;
            float stopThreshold = Mathf.Max(0f, standoffDist) + 0.25f;
            if (flatDistSq <= stopThreshold * stopThreshold)
                return;

            float flatDist = Mathf.Sqrt(flatDistSq);
            Vector3 dir = flatDelta / flatDist;
            Vector3 dest = standoffDist > 0.05f ? (targetPos - dir * standoffDist) : targetPos;
            dest.y = targetPos.y;
            float moveDist = Mathf.Max(0.25f, flatDist - standoffDist);

            // Player-style locomotion: use MoveDirectlyToward ONLY for unobstructed, floor-snapped micro-steps (<= 2.5m).
            // Anything farther, sloped, slab-blocked, or obstructed uses vanilla async CPathFinding (MoveDestination + UpdatePath).
            if (moveDist <= 2.5f &&
                TryValidateAndSnapDirectMicroStep(myPos, dest, out Vector3 snappedDest, out _, 2.5f, 0.75f))
            {
                float duration = Mathf.Clamp(moveDist / 2.6f + 0.55f, Mathf.Min(minDirectDuration, 1.4f), 2.0f);
                ai.MoveDirectlyToward(snappedDest, duration);
                return;
            }

            if (ai.moveDirectlyToward_end > Time.time)
            {
                ai.moveDirectlyToward_end = 0f;
                ai.Stop(true);
            }

            if ((ai.MoveDestination - dest).sqrMagnitude > 1.44f ||
                (!ai.HasPath && !ai.HasPathRequest) ||
                ai.mustTeleport ||
                ai.PathCalculationLocked)
            {
                ResetBotPathLockout(ai);
                ai.MoveDestination = dest;
                ai.UpdatePath();
            }
        }

        /// <summary>
        /// Computes true horizontal (XZ-plane) unsigned angle in degrees between <paramref name="soldier"/>'s
        /// forward vector and <paramref name="direction"/>. Replaces vanilla <c>Soldier.AngleToDirection</c>
        /// (<c>0x18073D4E0</c>), which accidentally casts <see cref="Vector3"/> to <see cref="Vector2"/>
        /// and drops the North/South (<c>Z</c>) component completely!
        /// </summary>
        public static float HorizontalAngleToDirection(Soldier soldier, Vector3 direction)
        {
            SoldierFastHandles h = GetOrCreateSoldierHandles(soldier);
            if (h == null || !IsUnityAlive(h.Tr))
                return 180f;

            Vector3 fwd = GetCachedForward(h, FastFrameCount);
            float fx = fwd.x, fz = fwd.z;
            float dx = direction.x, dz = direction.z;
            float lenSq = (fx * fx + fz * fz) * (dx * dx + dz * dz);
            if (lenSq < 1e-8f)
                return 0f;

            float cos = Clamp((fx * dx + fz * dz) / MathF.Sqrt(lenSq), -1f, 1f);
            return MathF.Acos(cos) * Rad2Deg;
        }

        public static float HorizontalSignedAngleToDirection(Soldier soldier, Vector3 direction)
        {
            SoldierFastHandles h = GetOrCreateSoldierHandles(soldier);
            if (h == null || !IsUnityAlive(h.Tr))
                return 0f;

            Vector3 fwd = GetCachedForward(h, FastFrameCount);
            float fx = fwd.x, fz = fwd.z;
            float dx = direction.x, dz = direction.z;
            float lenSq = (fx * fx + fz * fz) * (dx * dx + dz * dz);
            if (lenSq < 1e-8f)
                return 0f;

            float cos = Clamp((fx * dx + fz * dz) / MathF.Sqrt(lenSq), -1f, 1f);
            float angle = MathF.Acos(cos) * Rad2Deg;
            // Match vanilla SignedAngleToDirection's intended 2D (x, z) cross sign: fx*dz - dx*fz
            return (fx * dz - dx * fz) < 0f ? -angle : angle;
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

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.AngleToDirection))]
        public static class Soldier_AngleToDirection_Patch
        {
            public static bool Prefix(Soldier __instance, Vector3 __0, ref float __result)
            {
                if (!VisionConfig.EnableMod.Value || __instance == null)
                    return true;

                __result = HorizontalAngleToDirection(__instance, __0);
                return false;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SignedAngleToDirection))]
        public static class Soldier_SignedAngleToDirection_Patch
        {
            public static bool Prefix(Soldier __instance, Vector3 __0, ref float __result)
            {
                if (!VisionConfig.EnableMod.Value || __instance == null)
                    return true;

                __result = HorizontalSignedAngleToDirection(__instance, __0);
                return false;
            }
        }

        public static int GetDeterministicHash(IntPtr ptr, int seed)
        {
            unchecked
            {
                long val = ptr.ToInt64();
                int h = (int)(val ^ (val >> 32)) ^ (seed * 397);
                h ^= (h >> 16);
                h *= 0x7feb352d;
                h ^= (h >> 15);
                return h & 0x7FFFFFFF;
            }
        }

        public static void PruneDict<T>(Dictionary<IntPtr, T> dict, HashSet<IntPtr> alive)
        {
            if (dict == null || dict.Count == 0)
                return;

            _sharedPruneBuffer.Clear();
            foreach (var k in dict.Keys)
            {
                if (!alive.Contains(k))
                    _sharedPruneBuffer.Add(k);
            }
            for (int i = 0; i < _sharedPruneBuffer.Count; i++)
            {
                dict.Remove(_sharedPruneBuffer[i]);
            }
            _sharedPruneBuffer.Clear();
        }

        public static void PruneSet(HashSet<IntPtr> set, HashSet<IntPtr> alive)
        {
            if (set == null || set.Count == 0)
                return;

            _sharedPruneBuffer.Clear();
            foreach (var k in set)
            {
                if (!alive.Contains(k))
                    _sharedPruneBuffer.Add(k);
            }
            for (int i = 0; i < _sharedPruneBuffer.Count; i++)
            {
                set.Remove(_sharedPruneBuffer[i]);
            }
            _sharedPruneBuffer.Clear();
        }

        public static int TotalAdaptiveAiExtraTicks;
        public static int TotalUrgentCqbWakes;
        public static int TotalCqbTargetSwitchWakes;
        public static int TotalCqbClosePairs;
        public static int TotalCqbNoTargetPairs;
        private static int _proxWakeScanCursor;

        // =====================================================================
        // Adaptive AI Brain Tick Scheduler (Creature.ProcessSequentialUpdates)
        // =====================================================================
        // Vanilla Creature.ProcessSequentialUpdates (0x180A53760) hardcodes `cmp ebp, 1`,
        // updating only 1 slot in Creature.aliveCreatures per frame. In a 120-140 bot match,
        // each soldier waits 2.0-2.5+ seconds between SoldierAI.SequentialUpdate brain ticks,
        // and any frame that lands on a Vehicle, dead soldier, or seated passenger wastes
        // the entire frame's AI budget.
        private static SoldierFastHandles[] _urgentUnderFireWakeQueue = new SoldierFastHandles[64];
        private static int _urgentUnderFireWakeCount;

        internal static bool TryEnsureArrayCapacity<T>(ref T[] array, int neededLength, int maxLength)
        {
            if (neededLength <= array.Length)
                return true;
            if (array.Length >= maxLength)
                return false;

            int newSize = Math.Max(1, array.Length) * 2;
            while (newSize < neededLength && newSize < maxLength)
                newSize *= 2;
            Array.Resize(ref array, Math.Min(maxLength, newSize));
            return neededLength <= array.Length;
        }

        public static void ClearUrgentUnderFireWakeQueue()
        {
            if (_urgentUnderFireWakeCount > 0)
            {
                Array.Clear(_urgentUnderFireWakeQueue, 0, _urgentUnderFireWakeCount);
                _urgentUnderFireWakeCount = 0;
            }
        }

        private static bool IsStaleUrgentWakeEntry(SoldierFastHandles uh, float now)
        {
            return uh == null ||
                   uh.Ref == null ||
                   uh.Ptr == IntPtr.Zero ||
                   !uh.Ref.IsAlive ||
                   uh.Ref.IsOnVehicle() ||
                   uh.Vision.UnderFireWakeAt <= 0f ||
                   now < uh.Vision.UnderFireWakeAt - 10.0f ||
                   now > uh.Vision.UnderFireWakeAt + 4.0f;
        }

        public static void EnqueueUrgentUnderFireWake(SoldierFastHandles h, float wakeAt)
        {
            if (h == null || h.Ref == null || h.Ptr == IntPtr.Zero)
                return;

            if (h.Vision.UnderFireWakeAt > 0f && h.Vision.UnderFireWakeAt <= wakeAt)
                return;

            h.Vision.UnderFireWakeAt = wakeAt;
            for (int i = 0; i < _urgentUnderFireWakeCount; i++)
            {
                if (ReferenceEquals(_urgentUnderFireWakeQueue[i], h))
                    return;
            }

            if (_urgentUnderFireWakeCount >= _urgentUnderFireWakeQueue.Length)
            {
                float now = Time.time;
                int writeIdx = 0;
                for (int i = 0; i < _urgentUnderFireWakeCount; i++)
                {
                    SoldierFastHandles uh = _urgentUnderFireWakeQueue[i];
                    if (IsStaleUrgentWakeEntry(uh, now))
                    {
                        if (uh != null)
                            uh.Vision.UnderFireWakeAt = 0f;
                        continue;
                    }

                    _urgentUnderFireWakeQueue[writeIdx++] = uh;
                }
                if (_urgentUnderFireWakeCount > writeIdx)
                    Array.Clear(_urgentUnderFireWakeQueue, writeIdx, _urgentUnderFireWakeCount - writeIdx);
                _urgentUnderFireWakeCount = writeIdx;

                if (!TryEnsureArrayCapacity(ref _urgentUnderFireWakeQueue, _urgentUnderFireWakeCount + 1, 256))
                    return;
            }

            _urgentUnderFireWakeQueue[_urgentUnderFireWakeCount++] = h;
        }

        private static Il2CppSystem.Collections.Generic.List<Creature> _cachedAliveCreaturesList;
        private static float _nextAliveCreaturesListRefreshTime;
        private static float _extraSeqTickCredit;
        private static int _cachedTargetFrameRate = -1;

        internal static void ClearAliveCreaturesCache()
        {
            _cachedAliveCreaturesList = null;
            _nextAliveCreaturesListRefreshTime = 0f;
            _extraSeqTickCredit = 0f;
            _cachedTargetFrameRate = -1;
            _localPlayerCacheFrame = -1;
            _cachedLocalPlayerState = default;
        }

        [HarmonyPatch(typeof(Creature), nameof(Creature.ProcessSequentialUpdates))]
        public static class Creature_ProcessSequentialUpdates_Patch
        {
            private static bool _isRunningExtraTicks;

            public static void Prefix(out long __state)
            {
                __state = _isRunningExtraTicks ? 0L : HitchProfiler.BeginTopLevel();
            }

            public static void Postfix(long __state)
            {
                if (__state > 0L)
                    HitchProfiler.End(HitchBucket.VanSeqTick, __state);

                if (_isRunningExtraTicks)
                    return;

                if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableAdaptiveAiTickScaling, CompatYieldFlags.AdaptiveAiTickScaling) || FastTimeScale <= 0.01f)
                    return;

                // Prioritize multiplayer ping & frame-time stability: never add extra ticks on busy frames
                // or on frames where vanilla SquadLeaderRoutine / world snapshot rebuild already ran!
                if (IsHeavyWorkFrame() || ShouldSkipBotCycleForNetworkPing())
                    return;

                float dt = FastUnscaledDeltaTime;
                UpdateBaselineFrameDtIfNewFrame(FastFrameCount, dt);
                int players = GetConnectedPlayerCount();
                bool hasUrgentWake = ShouldProcessUrgentWakeFrame(_urgentUnderFireWakeCount, players, dt);
                float hardCeiling = ComputeRelativeSpikeThreshold(_baselineFrameDt, 0.042f, 2.0f);
                float softCeiling = ComputeRelativeSpikeThreshold(_baselineFrameDt, 0.025f, 1.40f);
                if (dt > hardCeiling || (dt > softCeiling && !hasUrgentWake))
                    return;

                long extraProfStart = HitchProfiler.BeginModScope();
                try
                {
                    float uNow = FastUnscaledTime;
                    if (_cachedAliveCreaturesList == null ||
                        uNow >= _nextAliveCreaturesListRefreshTime ||
                        uNow < _nextAliveCreaturesListRefreshTime - 2.0f)
                    {
                        _cachedAliveCreaturesList = Creature.aliveCreatures;
                        _cachedTargetFrameRate = Application.targetFrameRate;
                        _nextAliveCreaturesListRefreshTime = uNow + 0.50f;
                    }

                    var list = _cachedAliveCreaturesList;
                    if (list == null)
                        return;

                    int count = list.Count;
                    if (count <= 1)
                        return;

                    float desiredTotalHz = ComputeDesiredSeqUpdateHz(count, players, dt, _baselineFrameDt, _cachedTargetFrameRate);
                    int maxScanSteps = players >= 4
                        ? MinInt(count - 1, 2)
                        : (players > 1 ? MinInt(count - 1, 3) : MinInt(count - 1, 4));

                    float vanillaHz = dt > 0.001f ? (1.0f / dt) : 1000f;
                    if (desiredTotalHz > vanillaHz)
                        _extraSeqTickCredit = Min(1.0f, _extraSeqTickCredit + (desiredTotalHz - vanillaHz) * dt);
                    else
                        _extraSeqTickCredit = Max(0f, _extraSeqTickCredit - 0.25f * dt);

                    int targetBgFootTicks = _extraSeqTickCredit >= 1.0f ? 2 : 1;
                    if (!hasUrgentWake && targetBgFootTicks <= 1)
                        return;

                    int lastIdx = Creature.sequentialUpdateIndex - 1;
                    if (lastIdx < 0 || lastIdx >= count)
                        lastIdx = count - 1;

                    int activeFootSoldiersTicked = 0;
                    bool squadLeaderTicked = false;
                    Creature lastCreature = list[lastIdx];
                    if (!ReferenceEquals(lastCreature, null) && IsUnityAlive(lastCreature) && IsAliveFast(lastCreature) &&
                        TryGetSoldierHandlesFromCreature(lastCreature, out SoldierFastHandles lastHandles))
                    {
                        Soldier lastSoldier = lastHandles.Ref;
                        if (FastActiveAndEnabled(lastSoldier) && !IsOnVehicleFast(lastSoldier))
                        {
                            activeFootSoldiersTicked = 1;
                            if (lastSoldier.IsSquadLeader())
                                squadLeaderTicked = true;
                        }
                    }

                    int maxUrgentThisFrame = ComputeMaxUrgentWakesThisFrame(_urgentUnderFireWakeCount, players, dt);
                    int urgentCap = hasUrgentWake ? activeFootSoldiersTicked + maxUrgentThisFrame : targetBgFootTicks;
                    if (activeFootSoldiersTicked >= urgentCap && activeFootSoldiersTicked >= targetBgFootTicks)
                        return;

                    _isRunningExtraTicks = true;
                    int scanned = 0;
                    long startStamp = Stopwatch.GetTimestamp();
                    long budgetTicks = (long)(Stopwatch.Frequency * 0.00045); // Strict 0.45ms ceiling for extra AI ticks

                    float nowWake = FastTime;
                    if (hasUrgentWake)
                    {
                        for (int wi = _urgentUnderFireWakeCount - 1; wi >= 0 && activeFootSoldiersTicked < urgentCap; wi--)
                        {
                            if ((Stopwatch.GetTimestamp() - startStamp) >= budgetTicks)
                                break;

                            SoldierFastHandles uh = _urgentUnderFireWakeQueue[wi];
                            if (IsStaleUrgentWakeEntry(uh, nowWake))
                            {
                                if (uh != null)
                                    uh.Vision.UnderFireWakeAt = 0f;
                                int last = --_urgentUnderFireWakeCount;
                                _urgentUnderFireWakeQueue[wi] = _urgentUnderFireWakeQueue[last];
                                _urgentUnderFireWakeQueue[last] = null;
                                continue;
                            }

                            if (nowWake < uh.Vision.UnderFireWakeAt || !FastActiveAndEnabled(uh.Ref))
                                continue;

                            bool isUrgentLeader = uh.Ref.IsSquadLeader();
                            if (isUrgentLeader && squadLeaderTicked)
                                continue;

                            uh.Vision.UnderFireWakeAt = 0f;
                            int lastIdxWake = --_urgentUnderFireWakeCount;
                            _urgentUnderFireWakeQueue[wi] = _urgentUnderFireWakeQueue[lastIdxWake];
                            _urgentUnderFireWakeQueue[lastIdxWake] = null;

                            uh.Ref.SequentialUpdate();
                            SoldierAI uAi = uh.Ai;
                            if (!ReferenceEquals(uAi, null) && FastEnabled(uAi))
                                uAi.SequentialUpdate();

                            activeFootSoldiersTicked++;
                            TotalAdaptiveAiExtraTicks++;
                            TotalUrgentCqbWakes++;
                            if (isUrgentLeader)
                                squadLeaderTicked = true;
                        }
                    }

                    while (activeFootSoldiersTicked < targetBgFootTicks && scanned < maxScanSteps)
                    {
                        if ((Stopwatch.GetTimestamp() - startStamp) >= budgetTicks)
                            break;

                        count = list.Count;
                        if (count <= 1)
                            break;

                        int idx = Creature.sequentialUpdateIndex;
                        if (idx < 0 || idx >= count)
                            idx = 0;

                        Creature c = list[idx];
                        if (ReferenceEquals(c, null) || !IsUnityAlive(c))
                        {
                            Creature.sequentialUpdateIndex = idx + 1;
                            scanned++;
                            continue;
                        }

                        if (!TryGetSoldierHandlesFromCreature(c, out SoldierFastHandles sHandles) || !FastActiveAndEnabled(sHandles.Ref))
                        {
                            Creature.sequentialUpdateIndex = idx + 1;
                            scanned++;
                            continue;
                        }

                        Soldier s = sHandles.Ref;
                        // Never run two Squad Leaders (SquadOrdersRoutine -> 8x CoverManager octree searches) in the same frame!
                        bool isLeader = IsAliveFast(sHandles) && !IsOnVehicleFast(s) && s.IsSquadLeader();
                        if (isLeader && squadLeaderTicked)
                            break;

                        Creature.sequentialUpdateIndex = idx + 1;
                        scanned++;

                        s.SequentialUpdate();

                        SoldierAI ai = sHandles.Ai;
                        if (!ReferenceEquals(ai, null) && FastEnabled(ai))
                        {
                            ai.SequentialUpdate();
                        }

                        if (IsAliveFast(sHandles) && !IsOnVehicleFast(s))
                        {
                            activeFootSoldiersTicked++;
                            TotalAdaptiveAiExtraTicks++;
                            _extraSeqTickCredit = Max(0f, _extraSeqTickCredit - 1.0f);
                            if (isLeader)
                                squadLeaderTicked = true;
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    _isRunningExtraTicks = false;
                    HitchProfiler.EndModScope(HitchBucket.ModExtraSeqTicks, extraProfStart);
                }
            }
        }

        // =====================================================================
        // Enemy Uniform Disguise & Blue-on-Blue Stealth (Player Only)
        // =====================================================================
        private static readonly Dictionary<string, byte> _learnedUniformSideMask =
            new Dictionary<string, byte>(64, StringComparer.OrdinalIgnoreCase);
        private static readonly List<SoldierFastHandles> _disguisedHumanHandles = new List<SoldierFastHandles>(4);
        public static bool HasAnyDisguisedHuman { get; private set; }
        public static int DisguisedHumanCount => _disguisedHumanHandles.Count;
        public static SoldierFastHandles GetDisguisedHumanHandlesAt(int index) => _disguisedHumanHandles[index];
        public static bool SuppressDisguiseInCanSeeProbe;
        public static bool AllowDisguisedFriendlyFireDamage;

        public static void ClearDisguiseCaches()
        {
            _learnedUniformSideMask.Clear();
            _disguisedHumanHandles.Clear();
            HasAnyDisguisedHuman = false;
            SuppressDisguiseInCanSeeProbe = false;
            AllowDisguisedFriendlyFireDamage = false;
        }

        public static void RecordBotUniformForSide(string itemId, string faction)
        {
            if (string.IsNullOrEmpty(itemId) || string.IsNullOrEmpty(faction))
                return;
            int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(faction);
            if (sideIdx != 0 && sideIdx != 1)
                return;
            byte bit = (byte)(1 << sideIdx);
            if (_learnedUniformSideMask.TryGetValue(itemId, out byte curMask))
                _learnedUniformSideMask[itemId] = (byte)(curMask | bit);
            else
                _learnedUniformSideMask[itemId] = bit;
        }

        public static bool EvaluateDisguiseStateStep(
            bool wearingEnemyUniform,
            bool harmedEnemyThisTick,
            bool anyEnemyWithin35m,
            bool anyEnemyHasLos,
            float now,
            float clearSince,
            bool prevBlown,
            out bool newBlown,
            out float newClearSince,
            out float clearProgressSec)
        {
            if (!wearingEnemyUniform)
            {
                newBlown = false;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return false;
            }

            if (harmedEnemyThisTick)
            {
                newBlown = true;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            if (!prevBlown)
            {
                newBlown = false;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            if (anyEnemyWithin35m || anyEnemyHasLos)
            {
                newBlown = true;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            float start = clearSince > 0f ? clearSince : now;
            float elapsed = now >= start ? (now - start) : 0f;
            if (elapsed >= 20.0f)
            {
                newBlown = false;
                newClearSince = -1f;
                clearProgressSec = 0f;
                return true;
            }

            newBlown = true;
            newClearSince = start;
            clearProgressSec = elapsed;
            return true;
        }

        public static bool IsWearingLearnedEnemyUniform(Soldier s, out int enemySide)
        {
            enemySide = -1;
            if (!IsUnityAlive(s) || !IsAnyHumanPlayerSoldier(s))
                return false;

            VirtualClothing uni = s.uniform_ref;
            if (uni == null || uni.Pointer == IntPtr.Zero)
                return false;

            string itemId = uni.item_id;
            if (string.IsNullOrEmpty(itemId))
                return false;

            if (!_learnedUniformSideMask.TryGetValue(itemId, out byte mask) || mask == 0)
                return false;

            string myFaction = GetCachedFaction(s);
            if (string.IsNullOrEmpty(myFaction))
                return false;

            int mySide = EmergentRuntimeBridge.ResolveSideIndex(myFaction);
            if (mySide != 0 && mySide != 1)
                return false;

            int oppSide = 1 - mySide;
            byte enemyExclusiveBit = (byte)(1 << oppSide);
            if (mask == enemyExclusiveBit)
            {
                enemySide = oppSide;
                return true;
            }

            return false;
        }

        private static void CheckEnemyPresenceAndLosAroundPlayer(
            Soldier player,
            SoldierFastHandles h,
            float now,
            out bool anyEnemyWithin35m,
            out bool anyEnemyHasLos)
        {
            anyEnemyWithin35m = false;
            anyEnemyHasLos = false;
            if (player == null || h == null || h.Tr == null)
                return;

            string myFac = GetCachedFaction(h, now);
            if (string.IsNullOrEmpty(myFac))
                return;

            Vector3 pPos = h.Tr.position;
            const float NearRangeSq = 35.0f * 35.0f;
            const float LosProbeRangeSq = 180.0f * 180.0f;

            for (int i = 0; i < WorldSoldierCount; i++)
            {
                ref SoldierSnapshot ws = ref WorldSoldiers[i];
                if (ws.Ref == null || ws.IsInjured || ws.HasSurrendered || string.IsNullOrEmpty(ws.Faction))
                    continue;
                if (AreSameSideFactions(myFac, ws.Faction))
                    continue;

                Vector3 d = ws.Pos - pPos;
                float horizSq = d.x * d.x + d.z * d.z;
                if (horizSq <= NearRangeSq && Mathf.Abs(d.y) <= 18.0f)
                {
                    anyEnemyWithin35m = true;
                    return;
                }
            }

            bool prevSuppress = SuppressDisguiseInCanSeeProbe;
            try
            {
                SuppressDisguiseInCanSeeProbe = true;
                for (int i = 0; i < WorldSoldierCount; i++)
                {
                    ref SoldierSnapshot ws = ref WorldSoldiers[i];
                    if (ws.Ref == null || ws.IsPlayer || ws.IsInjured || ws.HasSurrendered || string.IsNullOrEmpty(ws.Faction))
                        continue;
                    if (AreSameSideFactions(myFac, ws.Faction))
                        continue;

                    Vector3 d = ws.Pos - pPos;
                    if (d.x * d.x + d.z * d.z > LosProbeRangeSq)
                        continue;

                    if (ws.Ref.IsAlive && ws.Ref.CanSee(player.Cast<Spottable>()))
                    {
                        anyEnemyHasLos = true;
                        return;
                    }
                }
            }
            catch { }
            finally
            {
                SuppressDisguiseInCanSeeProbe = prevSuppress;
            }
        }

        private static void UpdateHumanHandleDisguise(SoldierFastHandles h, float now, bool forceProbe)
        {
            if (h == null || h.Ref == null || !IsUnityNativePtrAlive(h.Ptr) || !h.Ref.IsAlive || !IsAnyHumanPlayerSoldier(h))
            {
                if (h != null)
                {
                    h.Vision.IsDisguisedInEnemyUniform = false;
                    h.Vision.DisguisedAsSide = -1;
                    h.Vision.DisguiseBlown = false;
                    h.Vision.DisguiseClearSince = -1f;
                }
                return;
            }

            bool enabled = VisionConfig.EnableEnemyUniformDisguise != null && VisionConfig.EnableEnemyUniformDisguise.Value;
            int enemySide = -1;
            bool wearingEnemy = enabled && IsWearingLearnedEnemyUniform(h.Ref, out enemySide);
            if (!wearingEnemy)
            {
                EvaluateDisguiseStateStep(
                    wearingEnemyUniform: false,
                    harmedEnemyThisTick: false,
                    anyEnemyWithin35m: false,
                    anyEnemyHasLos: false,
                    now: now,
                    clearSince: -1f,
                    prevBlown: false,
                    out bool blown,
                    out float clearSince,
                    out _);
                h.Vision.IsDisguisedInEnemyUniform = false;
                h.Vision.DisguisedAsSide = -1;
                h.Vision.DisguiseBlown = blown;
                h.Vision.DisguiseClearSince = clearSince;
                return;
            }

            h.Vision.IsDisguisedInEnemyUniform = true;
            h.Vision.DisguisedAsSide = enemySide;

            if (h.Vision.DisguiseBlown && (forceProbe || now >= h.Vision.NextDisguiseResetProbeTime))
            {
                h.Vision.NextDisguiseResetProbeTime = now + 0.50f;
                CheckEnemyPresenceAndLosAroundPlayer(h.Ref, h, now, out bool near35m, out bool hasLos);
                EvaluateDisguiseStateStep(
                    wearingEnemyUniform: true,
                    harmedEnemyThisTick: false,
                    anyEnemyWithin35m: near35m,
                    anyEnemyHasLos: hasLos,
                    now: now,
                    clearSince: h.Vision.DisguiseClearSince,
                    prevBlown: true,
                    out bool newBlown,
                    out float newClearSince,
                    out _);
                h.Vision.DisguiseBlown = newBlown;
                h.Vision.DisguiseClearSince = newClearSince;
            }
        }

        public static void RefreshHumanDisguiseStates(float now)
        {
            _disguisedHumanHandles.Clear();
            HasAnyDisguisedHuman = false;

            if (VisionConfig.EnableEnemyUniformDisguise == null || !VisionConfig.EnableEnemyUniformDisguise.Value)
                return;

            for (int i = 0; i < WorldSoldierCount; i++)
            {
                ref SoldierSnapshot ws = ref WorldSoldiers[i];
                if (!ws.IsPlayer || ws.Handles == null || ws.Ref == null)
                    continue;

                UpdateHumanHandleDisguise(ws.Handles, now, forceProbe: false);
                if (ws.Handles.Vision.IsDisguisedInEnemyUniform)
                    _disguisedHumanHandles.Add(ws.Handles);
            }

            HasAnyDisguisedHuman = _disguisedHumanHandles.Count > 0;
        }

        public static void RefreshSingleHumanDisguiseNow(Soldier s, float now)
        {
            if (!IsUnityAlive(s) || !TryGetSoldierHandlesByPtr(s.Pointer, out SoldierFastHandles h))
                return;

            UpdateHumanHandleDisguise(h, now, forceProbe: false);
            bool present = false;
            for (int i = _disguisedHumanHandles.Count - 1; i >= 0; i--)
            {
                SoldierFastHandles cur = _disguisedHumanHandles[i];
                if (cur == null || !IsUnityNativePtrAlive(cur.Ptr) || !cur.Vision.IsDisguisedInEnemyUniform)
                {
                    _disguisedHumanHandles.RemoveAt(i);
                    continue;
                }
                if (cur.Ptr == h.Ptr)
                    present = true;
            }
            if (h.Vision.IsDisguisedInEnemyUniform && !present)
                _disguisedHumanHandles.Add(h);
            HasAnyDisguisedHuman = _disguisedHumanHandles.Count > 0;
        }

        public static bool ShouldEnemyIgnoreDisguisedTarget(Soldier observer, SoldierFastHandles obsH, Soldier target, float now)
        {
            if (!HasAnyDisguisedHuman || observer == null || obsH == null || target == null || !observer.IsAI())
                return false;
            if (!TryGetSoldierHandlesByPtr(target.Pointer, out SoldierFastHandles tgtH) ||
                !tgtH.Vision.IsDisguisedInEnemyUniform ||
                tgtH.Vision.DisguiseBlown)
            {
                return false;
            }

            string obsFac = GetCachedFaction(obsH, now);
            string tgtFac = GetCachedFaction(tgtH, now);
            return !string.IsNullOrEmpty(obsFac) && !string.IsNullOrEmpty(tgtFac) && !AreSameSideFactions(obsFac, tgtFac);
        }

        public static bool IsDisguisedHumanSoldier(Soldier s)
        {
            if (!HasAnyDisguisedHuman || s == null || s.Pointer == IntPtr.Zero)
                return false;
            return TryGetSoldierHandlesByPtr(s.Pointer, out SoldierFastHandles h) && h.Vision.IsDisguisedInEnemyUniform;
        }

        public static bool IsNonSquadSameFactionAttackingDisguisedHuman(Soldier attacker, Soldier victim)
        {
            if (!HasAnyDisguisedHuman || attacker == null || victim == null || attacker.Pointer == victim.Pointer)
                return false;
            if (!IsDisguisedHumanSoldier(victim))
                return false;

            string attFac = GetCachedFaction(attacker);
            string vicFac = GetCachedFaction(victim);
            if (string.IsNullOrEmpty(attFac) || string.IsNullOrEmpty(vicFac) || !AreSameSideFactions(attFac, vicFac))
                return false;

            Squad aSq = attacker.joinedSquad;
            Squad vSq = victim.joinedSquad;
            return aSq == null || vSq == null || aSq.Pointer != vSq.Pointer;
        }

        public static void NotifyDisguisedPlayerHarmedEnemy(Soldier attacker, float now)
        {
            if (!HasAnyDisguisedHuman || attacker == null || attacker.Pointer == IntPtr.Zero)
                return;
            if (!TryGetSoldierHandlesByPtr(attacker.Pointer, out SoldierFastHandles h) || !h.Vision.IsDisguisedInEnemyUniform)
                return;

            h.Vision.DisguiseBlown = true;
            h.Vision.DisguiseClearSince = -1f;
            h.Vision.NextDisguiseResetProbeTime = now + 0.50f;
        }

        public static void NotifyDisguisedMeleeHitOnEnemy(Soldier victim, float now)
        {
            if (!HasAnyDisguisedHuman || !IsUnityAlive(victim) || victim.transform == null)
                return;

            Vector3 vPos = victim.transform.position;
            string vicFac = GetCachedFaction(victim);
            for (int i = 0; i < _disguisedHumanHandles.Count; i++)
            {
                SoldierFastHandles h = _disguisedHumanHandles[i];
                if (h == null || h.Ref == null || h.Tr == null || !h.Vision.IsDisguisedInEnemyUniform)
                    continue;
                string pFac = GetCachedFaction(h, now);
                if (!string.IsNullOrEmpty(pFac) && !string.IsNullOrEmpty(vicFac) && !AreSameSideFactions(pFac, vicFac))
                {
                    if ((h.Tr.position - vPos).sqrMagnitude <= 3.5f * 3.5f && h.Ref.DoingMelee())
                        NotifyDisguisedPlayerHarmedEnemy(h.Ref, now);
                }
            }
        }

        public static bool TryGetLocalPlayerDisguiseHudStatus(out bool isBlown, out float clearCountdownSec)
        {
            isBlown = false;
            clearCountdownSec = -1f;
            if (!HasAnyDisguisedHuman)
                return false;

            LocalPlayerFastHandles lp = GetCachedLocalPlayerHandles();
            SoldierFastHandles h = lp.SoldierHandles;
            if (h == null || !h.Vision.IsDisguisedInEnemyUniform)
                return false;

            isBlown = h.Vision.DisguiseBlown;
            if (isBlown && h.Vision.DisguiseClearSince > 0f)
            {
                float elapsed = FastTime - h.Vision.DisguiseClearSince;
                if (elapsed >= 0f && elapsed < 20.0f)
                    clearCountdownSec = 20.0f - elapsed;
            }
            return true;
        }
    }
}
