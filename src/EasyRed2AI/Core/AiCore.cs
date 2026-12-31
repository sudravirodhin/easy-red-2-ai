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
using Il2CppInterop.Runtime.InteropTypes;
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

        public NativeDetourTargetAttribute()
        {
        }

        public NativeDetourTargetAttribute(Type targetType, string methodName, params Type[] argTypes)
        {
            TargetType = targetType;
            MethodName = methodName;
            ArgTypes = argTypes;
        }
    }

    /// <summary>
    /// Pure managed runtime type resolver for ER2 pathfinding types across Steam public (obfuscated <c>A.*</c>)
    /// and Steam publicbeta (de-obfuscated <c>CPath*</c>). Kept separate from <see cref="AiCore"/> so its type
    /// initializer never touches Unity/IL2CPP static state during offline <c>VerifyPatches</c> reflection.
    /// </summary>
    internal static class PathInteropTypes
    {
        private static bool _resolved;
        private static Type _pathDataType;
        private static Type _pathProfilesType;
        private static Type _pathGridType;
        private static Type _pathNodeType;

        private static void EnsureResolved()
        {
            if (_resolved)
                return;
            _resolved = true;
            Assembly gameAsm = typeof(SoldierAI).Assembly;
            _pathDataType = gameAsm.GetType("CPathData") ?? gameAsm.GetType("A.d");
            _pathProfilesType = gameAsm.GetType("CPathFindingProfiles") ?? gameAsm.GetType("A.F");
            _pathGridType = gameAsm.GetType("CPathGrid") ?? gameAsm.GetType("A.f");
            _pathNodeType = gameAsm.GetType("CPathNode") ?? gameAsm.GetType("A.G");
        }

        internal static Type PathDataType { get { EnsureResolved(); return _pathDataType; } }
        internal static Type PathProfilesType { get { EnsureResolved(); return _pathProfilesType; } }
        internal static Type PathGridType { get { EnsureResolved(); return _pathGridType; } }
        internal static Type PathNodeType { get { EnsureResolved(); return _pathNodeType; } }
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
                // Avoid double-detouring a native prologue already patched by an earlier plugin's Funchook/Dobby/HarmonyX jump.
                if (HasNativeJumpPrologueAt(fnPtr, out _))
                    return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool _il2CppUtilsResolved;
        private static MethodInfo _getMethodInfoPtrFieldMethod;

        private static bool HasNativeJumpPrologueAt(IntPtr fnPtr, out string prologueHex)
        {
            prologueHex = null;
            if (fnPtr == IntPtr.Zero)
                return false;
            try
            {
                byte b0 = Marshal.ReadByte(fnPtr);
                byte b1 = Marshal.ReadByte(fnPtr + 1);
                byte b10 = Marshal.ReadByte(fnPtr + 10);
                byte b11 = Marshal.ReadByte(fnPtr + 11);
                byte b12 = Marshal.ReadByte(fnPtr + 12);
                if (NativeDetourPolicy.HasExternalNativeJumpPrologue(b0, b1, b10, b11, b12))
                {
                    prologueHex = $"{b0:X2} {b1:X2}";
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool TryResolveIl2CppNativeMethodPtr(MethodBase method, out IntPtr fnPtr)
        {
            fnPtr = IntPtr.Zero;
            if (method == null)
                return false;
            try
            {
                if (!_il2CppUtilsResolved)
                {
                    _il2CppUtilsResolved = true;
                    Type utilsType = Type.GetType("Il2CppInterop.Common.Il2CppInteropUtils, Il2CppInterop.Common");
                    if (utilsType != null)
                    {
                        _getMethodInfoPtrFieldMethod = utilsType.GetMethod(
                            "GetIl2CppMethodInfoPointerFieldForGeneratedMethod",
                            BindingFlags.Public | BindingFlags.Static,
                            null,
                            new[] { typeof(MethodBase) },
                            null);
                    }
                }
                if (_getMethodInfoPtrFieldMethod == null)
                    return false;

                FieldInfo fi = _getMethodInfoPtrFieldMethod.Invoke(null, new object[] { method }) as FieldInfo;
                if (fi == null)
                    return false;
                if (fi.DeclaringType != null)
                    RuntimeHelpers.RunClassConstructor(fi.DeclaringType.TypeHandle);

                IntPtr methodInfoPtr = (IntPtr)fi.GetValue(null);
                if (methodInfoPtr == IntPtr.Zero)
                    return false;

                fnPtr = Marshal.ReadIntPtr(methodInfoPtr);
                return fnPtr != IntPtr.Zero;
            }
            catch
            {
                return false;
            }
        }

        private static bool CheckTargetForExternalRawDetour(MethodBase method, out string targetDesc, out string prologueHex)
        {
            targetDesc = null;
            prologueHex = null;
            if (method == null)
                return false;

            // If HarmonyX already owns a patch on this method, chaining onto the single Harmony detour is safe.
            Patches pInfo = HarmonyLib.Harmony.GetPatchInfo(method);
            if (pInfo != null && pInfo.Owners != null && pInfo.Owners.Count > 0)
                return false;

            if (TryResolveIl2CppNativeMethodPtr(method, out IntPtr fnPtr) &&
                HasNativeJumpPrologueAt(fnPtr, out prologueHex))
            {
                targetDesc = $"{method.DeclaringType?.Name}.{method.Name}";
                return true;
            }

            return false;
        }

        private static bool CheckHarmonyInfoForExternalRawDetour(HarmonyMethod hm, out string targetDesc, out string prologueHex)
        {
            targetDesc = null;
            prologueHex = null;
            if (hm == null || hm.declaringType == null || string.IsNullOrEmpty(hm.methodName))
                return false;

            const BindingFlags allMembers =
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            if (hm.methodType == MethodType.Getter)
            {
                PropertyInfo prop = hm.declaringType.GetProperty(hm.methodName, allMembers);
                return CheckTargetForExternalRawDetour(prop != null ? prop.GetGetMethod(true) : null, out targetDesc, out prologueHex);
            }

            if (hm.methodType == MethodType.Setter)
            {
                PropertyInfo prop = hm.declaringType.GetProperty(hm.methodName, allMembers);
                return CheckTargetForExternalRawDetour(prop != null ? prop.GetSetMethod(true) : null, out targetDesc, out prologueHex);
            }

            if (hm.argumentTypes != null && hm.argumentTypes.Length > 0)
            {
                MethodBase exact = hm.declaringType.GetMethod(hm.methodName, allMembers, null, hm.argumentTypes, null);
                return CheckTargetForExternalRawDetour(exact, out targetDesc, out prologueHex);
            }

            MethodInfo[] methods = hm.declaringType.GetMethods(allMembers);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (string.Equals(m.Name, hm.methodName, StringComparison.Ordinal) &&
                    CheckTargetForExternalRawDetour(m, out targetDesc, out prologueHex))
                {
                    return true;
                }
            }

            return false;
        }

        private static MethodBase ResolveDynamicHarmonyTargetMethod(Type patchClass)
        {
            if (patchClass == null)
                return null;
            MethodInfo[] methods = patchClass.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            for (int i = 0; i < methods.Length; i++)
            {
                if (Attribute.IsDefined(methods[i], typeof(HarmonyTargetMethod), false))
                    return methods[i].Invoke(null, null) as MethodBase;
            }
            return null;
        }

        public static bool HasExternalRawNativeDetour(Type patchClass, out string targetDesc, out string prologueHex)
        {
            targetDesc = null;
            prologueHex = null;
            if (!OperatingSystem.IsWindows() || IntPtr.Size != 8 || patchClass == null)
                return false;

            try
            {
                var hpAttr = (HarmonyPatch)Attribute.GetCustomAttribute(patchClass, typeof(HarmonyPatch), false);
                HarmonyMethod hm = hpAttr?.info;
                if (hm != null && hm.declaringType != null && !string.IsNullOrEmpty(hm.methodName))
                {
                    return CheckHarmonyInfoForExternalRawDetour(hm, out targetDesc, out prologueHex);
                }

                MethodBase dynTarget = ResolveDynamicHarmonyTargetMethod(patchClass);
                if (dynTarget != null)
                {
                    return CheckTargetForExternalRawDetour(dynTarget, out targetDesc, out prologueHex);
                }

                MethodInfo[] patchMethods = patchClass.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                for (int i = 0; i < patchMethods.Length; i++)
                {
                    var mAttr = (HarmonyPatch)Attribute.GetCustomAttribute(patchMethods[i], typeof(HarmonyPatch), false);
                    HarmonyMethod mHm = mAttr?.info;
                    if (mHm == null)
                        continue;
                    if (mHm.declaringType == null && hm != null)
                        mHm.declaringType = hm.declaringType;
                    if (CheckHarmonyInfoForExternalRawDetour(mHm, out targetDesc, out prologueHex))
                        return true;
                }
            }
            catch { }
            return false;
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
                {
                    MethodBase dynTarget = ResolveDynamicHarmonyTargetMethod(patchClass);
                    if (dynTarget != null)
                        return !IsMethodPatchedByOtherMod(dynTarget, out conflictOwner);
                    return true;
                }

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
        private static int _lastHeavyWorkFrame = -1;
        private static int _lastDirectorWorkFrame = -1;
        private static int _lastDebugLogWriteFrame = -1;
        [ThreadStatic]
        private static StringBuilder _sharedLogBuilder;
        private static readonly List<IntPtr> _sharedPruneBuffer = new List<IntPtr>(256);
        private static readonly Dictionary<long, bool> _ceilingCache = new Dictionary<long, bool>(512);
        private static readonly Dictionary<long, bool> _bridgeCellCache = new Dictionary<long, bool>(512);
        private static readonly Dictionary<IntPtr, bool> _terrainColliderCache = new Dictionary<IntPtr, bool>(64);
        private static Il2CppSystem.Collections.Generic.List<AiDestination> _sharedOctreeCoverResults;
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
        private static int _offsetPathDestination = -1;
        private static int _offsetPathIsOk = -1;
        private static int _offsetPathStackArray = -1;
        private static int _offsetPathStackSize = -1;
        private static int _pathNodeElemSize = -1;
        private static int _pathNodePointRelOffset = -1;
        private static PropertyInfo _soldierAiPathProp;
        private static PropertyInfo _aiVehiclePathProp;
        private static MethodInfo _pathNextNodeMethod;
        private static ConstructorInfo _pathDataPtrCtor;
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
        private static int _offsetSoldierBayonetCharge = -1;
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
        private static IntPtr _classLandingCraft;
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
        private static IntPtr _classDestinationWaypoint;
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

        internal static Type ResolvePathDataType() => PathInteropTypes.PathDataType;
        internal static Type ResolvePathProfilesType() => PathInteropTypes.PathProfilesType;
        internal static Type ResolvePathGridType() => PathInteropTypes.PathGridType;
        internal static Type ResolvePathNodeType() => PathInteropTypes.PathNodeType;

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
            _offsetSoldierBayonetCharge = ResolveIl2CppFieldOffset<Soldier>("bayonetCharge");
            _offsetSoldierAiPathRequest = ResolveIl2CppFieldOffset<SoldierAI>("pathRequest");
            _offsetSoldierAiMoveDestination = ResolveIl2CppFieldOffset<SoldierAI>("<MoveDestination>k__BackingField");
            Type pathDataType = ResolvePathDataType();
            PropertyInfo pathStackProp = pathDataType?.GetProperty("path", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo pathCurNodeProp = pathDataType?.GetProperty("CurrentNode", BindingFlags.Public | BindingFlags.Instance);
            Type pathStackType = pathStackProp?.PropertyType;
            Type pathNodeType = pathCurNodeProp?.PropertyType;

            _offsetPathStack = ResolveIl2CppFieldOffset(pathDataType, "path");
            _offsetPathDestination = ResolveIl2CppFieldOffset(pathDataType, "destination");
            _offsetPathIsOk = ResolveIl2CppFieldOffset(pathDataType, "isOk");
            _offsetPathStackArray = ResolveIl2CppFieldOffset(pathStackType, "_array");
            _offsetPathStackSize = ResolveIl2CppFieldOffset(pathStackType, "_size");
            _soldierAiPathProp = typeof(SoldierAI).GetProperty("path", BindingFlags.Public | BindingFlags.Instance);
            _aiVehiclePathProp = typeof(AIVehicle).GetProperty("path", BindingFlags.Public | BindingFlags.Instance);
            _pathDataPtrCtor = pathDataType?.GetConstructor(new[] { typeof(IntPtr) });
            _pathNextNodeMethod = pathDataType?.GetMethod("NextNode", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(AIUsingPath) }, null)
                                  ?? pathDataType?.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(AIUsingPath) }, null);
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
            _classLandingCraft = ResolveIl2CppClassPtr<LandingCraft>();
            _classCombatCover = ResolveIl2CppClassPtr<CombatCover>();
            _classVehicleRepairTask = ResolveIl2CppClassPtr<VehicleRepairTask>();
            _classMedicHealingDest = ResolveIl2CppClassPtr<MedicHealingDestination>();
            _classDestWithoutCover = ResolveIl2CppClassPtr<DestinationWithoutCover>();
            _classDestinationWaypoint = ResolveIl2CppClassPtr<DestinationWaypoint>();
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
        internal static bool IsLandingCraftPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            return _classLandingCraft != IntPtr.Zero && IsNativePtrAssignableTo(ptr, _classLandingCraft);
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetPathNodePointFast(IntPtr pathPtr, int index, out Vector3 point)
        {
            point = VecZero;
            if (pathPtr == IntPtr.Zero || index < 0)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetPathStack <= 0 || _offsetPathStackArray <= 0 || _offsetPathStackSize <= 0 || _pathNodeElemSize <= 0 || _pathNodePointRelOffset < 0)
                return false;

            IntPtr stackPtr = Marshal.ReadIntPtr(pathPtr + _offsetPathStack);
            if (stackPtr == IntPtr.Zero)
                return false;
            int size = Marshal.ReadInt32(stackPtr + _offsetPathStackSize);
            if (index >= size)
                return false;
            IntPtr arrPtr = Marshal.ReadIntPtr(stackPtr + _offsetPathStackArray);
            if (arrPtr == IntPtr.Zero)
                return false;
            uint stackIdx = (uint)(size - 1 - index);
            if (stackIdx >= IL2CPP.il2cpp_array_length(arrPtr))
                return false;

            IntPtr elemPtr = arrPtr + (4 * IntPtr.Size) + (int)stackIdx * _pathNodeElemSize + _pathNodePointRelOffset;
            float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr));
            float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr + 4));
            float z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(elemPtr + 8));
            point = new Vector3(x, y, z);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsPathOkFast(IntPtr pathPtr)
        {
            if (pathPtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetPathIsOk > 0)
                return Marshal.ReadByte(pathPtr + _offsetPathIsOk) != 0;
            return GetPathNodesCountFast(pathPtr) > 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetPathDestinationFast(IntPtr pathPtr, out Vector3 dest)
        {
            dest = VecZero;
            if (pathPtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_offsetPathDestination <= 0)
                return false;
            dest = ReadVector3Native(pathPtr, _offsetPathDestination);
            return true;
        }

        public static int CopyPathNodePointsFast(IntPtr pathPtr, Vector3[] dst, int maxNodes)
        {
            if (pathPtr == IntPtr.Zero || dst == null || maxNodes <= 0)
                return 0;
            int limit = Math.Min(maxNodes, dst.Length);
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            if (_offsetPathStack > 0 && _offsetPathStackArray > 0 && _offsetPathStackSize > 0 && _pathNodeElemSize > 0 && _pathNodePointRelOffset >= 0)
            {
                IntPtr stackPtr = Marshal.ReadIntPtr(pathPtr + _offsetPathStack);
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

            return 0;
        }

        public static bool TryAdvancePathNextNode(IntPtr pathPtr, AIUsingPath aiUsing)
        {
            if (pathPtr == IntPtr.Zero)
                return false;
            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();
            if (_pathDataPtrCtor == null || _pathNextNodeMethod == null)
                return false;
            try
            {
                object wrapper = _pathDataPtrCtor.Invoke(new object[] { pathPtr });
                _pathNextNodeMethod.Invoke(wrapper, new object[] { aiUsing });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Action<Soldier> _soldierMeleeNoArg;
        private static Action<Soldier, Collider> _soldierMeleeWithLock;
        private static bool _soldierMeleeResolved;

        /// <summary>
        /// Cross-branch wrapper for <c>Soldier.Melee()</c> (Steam Public) vs.
        /// <c>Soldier.Melee(Collider lockedOn = null)</c> (12/30 publicbeta melee lock-in update).
        /// </summary>
        internal static void InvokeSoldierMelee(Soldier soldier)
        {
            if (ReferenceEquals(soldier, null) || soldier == null || soldier.Pointer == IntPtr.Zero)
                return;

            if (!_soldierMeleeResolved)
            {
                _soldierMeleeResolved = true;
                try
                {
                    MethodInfo m0 = typeof(Soldier).GetMethod("Melee", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (m0 != null)
                    {
                        _soldierMeleeNoArg = (Action<Soldier>)Delegate.CreateDelegate(typeof(Action<Soldier>), m0);
                    }
                    else
                    {
                        MethodInfo m1 = typeof(Soldier).GetMethod("Melee", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Collider) }, null);
                        if (m1 != null)
                            _soldierMeleeWithLock = (Action<Soldier, Collider>)Delegate.CreateDelegate(typeof(Action<Soldier, Collider>), m1);
                    }
                }
                catch { }
            }

            if (_soldierMeleeNoArg != null)
                _soldierMeleeNoArg(soldier);
            else
                _soldierMeleeWithLock?.Invoke(soldier, null);
        }

        /// <summary>
        /// Cross-branch read-only check for 12/31 publicbeta <c>Soldier.bayonetCharge</c>
        /// (always returns <c>false</c> on Steam Public where the field does not exist).
        /// </summary>
        internal static bool IsBayonetChargingFast(Soldier soldier)
        {
            return _offsetSoldierBayonetCharge > 0 &&
                   !ReferenceEquals(soldier, null) &&
                   soldier.Pointer != IntPtr.Zero &&
                   Marshal.ReadByte(soldier.Pointer + _offsetSoldierBayonetCharge) != 0;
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
                    h.CachedWaypoint = null;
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
                    h.CachedWaypoint = null;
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
                h.CachedWaypoint = null;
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
                    h.CachedWaypoint = null;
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
                    h.CachedWaypoint = null;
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
                    h.CachedWaypoint = null;
                    h.DestKind = CachedDestKind.MedicHeal;
                    return CachedDestKind.MedicHeal;
                }
            }

            // Check DestinationWaypoint BEFORE DestinationWithoutCover (subclass relationship).
            if (_classDestinationWaypoint != IntPtr.Zero && IsNativePtrAssignableTo(destPtr, _classDestinationWaypoint))
            {
                DestinationWaypoint wp = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<DestinationWaypoint>(destPtr);
                if (!ReferenceEquals(wp, null))
                {
                    h.CachedDestPtr = destPtr;
                    h.CachedCover = null;
                    h.CachedRepairTask = null;
                    h.CachedHealDest = null;
                    h.CachedNoCoverDest = null;
                    h.CachedWaypoint = wp;
                    h.CachedDest = new AiDestination(destPtr);
                    h.DestKind = CachedDestKind.DestinationWaypoint;
                    return CachedDestKind.DestinationWaypoint;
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
                    h.CachedWaypoint = null;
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
                h.CachedWaypoint = null;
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
                h.CachedWaypoint = null;
                return CachedDestKind.None;
            }

            h.CachedDestPtr = destPtr;
            h.CachedDest = dest;
            h.CachedCover = null;
            h.CachedRepairTask = null;
            h.CachedHealDest = null;
            h.CachedNoCoverDest = null;
            h.CachedWaypoint = null;
            h.DestKind = CachedDestKind.Other;
            return CachedDestKind.Other;
        }

        internal static void ClearPendingFlankWaypoint(SoldierFastHandles h)
        {
            if (h == null)
                return;
            h.Stance.HasPendingFlankWaypoint = false;
            h.Stance.PendingFlankWaypointArrived = false;
            h.Stance.PendingFlankWaypointSqPtr = IntPtr.Zero;
            h.Stance.PendingFlankWaypointPos = VecZero;
            h.Stance.PendingFlankOrderPos = VecZero;
            h.Stance.PendingFlankNextCover = null;
            h.Stance.PendingFlankWaypointExpireTime = 0f;
            h.Stance.PendingFlankRallyStartedAt = 0f;
            h.Stance.PendingFlankEnRouteCoverEnteredAt = 0f;
        }

        internal static bool TrySyncAndGetActiveFlankWaypoint(
            SoldierFastHandles h,
            Soldier soldier,
            Squad sq,
            Vector3 myPos,
            float now,
            out Vector3 wpPos,
            out Vector3 finalOrderPos,
            out bool arrivedAtWaypoint)
        {
            wpPos = VecZero;
            finalOrderPos = VecZero;
            arrivedAtWaypoint = false;

            if (h == null ||
                ReferenceEquals(soldier, null) || soldier.Pointer == IntPtr.Zero ||
                ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero ||
                sq.order != Order.attackFromSide ||
                soldier.IsCharging() ||
                IsSoldierInVehicleOrTransition(soldier))
            {
                ClearPendingFlankWaypoint(h);
                return false;
            }

            Vector3 sqOrderPos = sq.moveOrderPosition;
            CachedDestKind dk = ResolveTargetDestination(h);
            if (dk == CachedDestKind.DestinationWaypoint &&
                !ReferenceEquals(h.CachedWaypoint, null) &&
                h.CachedWaypoint.Pointer != IntPtr.Zero)
            {
                DestinationWaypoint wp = h.CachedWaypoint;
                Vector3 liveWpPos = wp.GetCoverPosition();
                float liveExp = wp.expireTime;
                bool liveReached = wp.coverReached;
                AiDestination liveNext = wp.nextCover;

                if (liveExp > 0f && now >= liveExp)
                {
                    ClearPendingFlankWaypoint(h);
                    return false;
                }

                bool orderChanged =
                    VecSqrMag(in sqOrderPos) > 0.1f &&
                    VecSqrMag(in h.Stance.PendingFlankOrderPos) > 0.1f &&
                    CoverAndStancePolicy.IsDistinctFlankWaypointPosition(
                        h.Stance.PendingFlankOrderPos.x,
                        h.Stance.PendingFlankOrderPos.z,
                        sqOrderPos.x,
                        sqOrderPos.z,
                        10.0f);

                if (!h.Stance.HasPendingFlankWaypoint ||
                    h.Stance.PendingFlankWaypointSqPtr != sq.Pointer ||
                    CoverAndStancePolicy.IsDistinctFlankWaypointPosition(
                        h.Stance.PendingFlankWaypointPos.x,
                        h.Stance.PendingFlankWaypointPos.z,
                        liveWpPos.x,
                        liveWpPos.z,
                        8.0f) ||
                    orderChanged)
                {
                    h.Stance.HasPendingFlankWaypoint = true;
                    h.Stance.PendingFlankWaypointSqPtr = sq.Pointer;
                    h.Stance.PendingFlankWaypointPos = liveWpPos;
                    h.Stance.PendingFlankOrderPos = sqOrderPos;
                    h.Stance.PendingFlankNextCover = (!ReferenceEquals(liveNext, null) && liveNext.Pointer != IntPtr.Zero && !ReferenceEquals(liveNext, wp) && liveNext.Pointer != wp.Pointer)
                        ? liveNext
                        : null;
                    h.Stance.PendingFlankWaypointExpireTime = liveExp > 0f ? liveExp : (now + 95.0f);
                    h.Stance.PendingFlankWaypointArrived = liveReached;
                    h.Stance.PendingFlankRallyStartedAt = liveReached ? now : 0f;
                    h.Stance.PendingFlankEnRouteCoverEnteredAt = 0f;
                }
            }
            else
            {
                if (!h.Stance.HasPendingFlankWaypoint)
                    return false;

                bool orderChanged =
                    VecSqrMag(in sqOrderPos) > 0.1f &&
                    VecSqrMag(in h.Stance.PendingFlankOrderPos) > 0.1f &&
                    CoverAndStancePolicy.IsDistinctFlankWaypointPosition(
                        h.Stance.PendingFlankOrderPos.x,
                        h.Stance.PendingFlankOrderPos.z,
                        sqOrderPos.x,
                        sqOrderPos.z,
                        10.0f);

                if (h.Stance.PendingFlankWaypointSqPtr != sq.Pointer ||
                    (h.Stance.PendingFlankWaypointExpireTime > 0f && now >= h.Stance.PendingFlankWaypointExpireTime) ||
                    orderChanged)
                {
                    ClearPendingFlankWaypoint(h);
                    return false;
                }
            }

            bool hasFinal = VecSqrMag(in sqOrderPos) > 0.1f;
            Vector3 activeWp = h.Stance.PendingFlankWaypointPos;
            bool shouldDrop = CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(
                myPos.x,
                myPos.z,
                activeWp.x,
                activeWp.z,
                sqOrderPos.x,
                sqOrderPos.z,
                hasFinal,
                isHumanPlayer: false);
            if (!shouldDrop &&
                TryFindHumanPlayerInSquad(sq, out bool humanAlive, out Vector3 humanPos) &&
                humanAlive)
            {
                shouldDrop = CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(
                    humanPos.x,
                    humanPos.z,
                    activeWp.x,
                    activeWp.z,
                    sqOrderPos.x,
                    sqOrderPos.z,
                    hasFinal,
                    isHumanPlayer: true);
            }
            if (shouldDrop)
            {
                AiDestination nextCov = !ReferenceEquals(h.CachedWaypoint, null) && h.CachedWaypoint.Pointer != IntPtr.Zero
                    ? h.CachedWaypoint.nextCover
                    : h.Stance.PendingFlankNextCover;
                ClearPendingFlankWaypoint(h);
                if (soldier.IsAI() &&
                    IsLocallyOwnedBot(soldier) &&
                    ResolveTargetDestination(h) == CachedDestKind.DestinationWaypoint &&
                    !ReferenceEquals(h.CachedWaypoint, null))
                {
                    soldier.CoverPosition((!ReferenceEquals(nextCov, null) && nextCov.Pointer != IntPtr.Zero && !nextCov.IsCoverDestroyed()) ? nextCov : null);
                    InvalidateTargetDestinationCache(soldier);
                }
                return false;
            }

            if (VecSqrMag(in sqOrderPos) > 0.1f &&
                VecDistSq(in myPos, in sqOrderPos) <= 12.0f * 12.0f &&
                VecDistSq(in myPos, in h.Stance.PendingFlankWaypointPos) > 12.0f * 12.0f)
            {
                ClearPendingFlankWaypoint(h);
                return false;
            }

            if (!h.Stance.PendingFlankWaypointArrived &&
                VecDistSq(in myPos, in h.Stance.PendingFlankWaypointPos) <= 7.5f * 7.5f)
            {
                h.Stance.PendingFlankWaypointArrived = true;
                h.Stance.PendingFlankRallyStartedAt = now;
            }

            wpPos = h.Stance.PendingFlankWaypointPos;
            finalOrderPos = sqOrderPos;
            arrivedAtWaypoint = h.Stance.PendingFlankWaypointArrived;
            return true;
        }

        internal static bool TryFindHumanPlayerInSquad(Squad sq, out bool humanAlive, out Vector3 humanPos)
        {
            humanAlive = false;
            humanPos = VecZero;
            if (ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero)
                return false;

            var units = sq.units;
            if (units == null)
                return false;

            bool foundHuman = false;
            int count = units.Count;
            for (int i = 0; i < count; i++)
            {
                Soldier u = units[i];
                if (!IsUnityAlive(u))
                    continue;
                SoldierFastHandles uh = GetOrCreateSoldierHandles(u);
                if (uh == null || !IsAnyHumanPlayerSoldier(uh))
                    continue;

                foundHuman = true;
                if (IsAliveFast(uh))
                {
                    humanAlive = true;
                    if (IsUnityAlive(uh.Tr))
                        humanPos = FastGetPosition(uh.Tr);
                    else if (IsUnityAlive(u.transform))
                        humanPos = FastGetPosition(u.transform);
                    return true;
                }
            }

            return foundHuman;
        }

        // External compat: reflected by ER2.ReduxMinimap >= 0.6.9 (do not rename or alter signature).
        internal static bool TryResolveSquadActiveFlankWaypoint(
            Squad sq,
            float now,
            out Vector3 avgWpPos,
            out Vector3 finalOrderPos)
        {
            avgWpPos = VecZero;
            finalOrderPos = VecZero;
            if (ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero || sq.order != Order.attackFromSide)
                return false;

            var units = sq.units;
            if (units == null)
                return false;

            Vector3 sqOrderPos = sq.moveOrderPosition;
            float sumX = 0f;
            float sumY = 0f;
            float sumZ = 0f;
            int wpCount = 0;
            int count = units.Count;

            for (int i = 0; i < count; i++)
            {
                Soldier u = units[i];
                if (!IsUnityAlive(u))
                    continue;
                SoldierFastHandles uh = GetOrCreateSoldierHandles(u);
                if (uh == null || !IsAliveFast(uh) || IsSoldierInVehicleOrTransition(u))
                    continue;

                CachedDestKind dk = ResolveTargetDestination(uh);
                if (dk == CachedDestKind.DestinationWaypoint &&
                    !ReferenceEquals(uh.CachedWaypoint, null) &&
                    uh.CachedWaypoint.Pointer != IntPtr.Zero)
                {
                    DestinationWaypoint wp = uh.CachedWaypoint;
                    float liveExp = wp.expireTime;
                    if (!wp.coverReached && (liveExp <= 0f || now < liveExp))
                    {
                        Vector3 p = wp.GetCoverPosition();
                        sumX += p.x;
                        sumY += p.y;
                        sumZ += p.z;
                        wpCount++;
                        continue;
                    }
                }

                if (uh.Stance.HasPendingFlankWaypoint &&
                    !uh.Stance.PendingFlankWaypointArrived &&
                    uh.Stance.PendingFlankWaypointSqPtr == sq.Pointer &&
                    (uh.Stance.PendingFlankWaypointExpireTime <= 0f || now < uh.Stance.PendingFlankWaypointExpireTime))
                {
                    sumX += uh.Stance.PendingFlankWaypointPos.x;
                    sumY += uh.Stance.PendingFlankWaypointPos.y;
                    sumZ += uh.Stance.PendingFlankWaypointPos.z;
                    wpCount++;
                }
            }

            if (wpCount <= 0)
                return false;

            float inv = 1f / wpCount;
            Vector3 candidate = Vec3(sumX * inv, sumY * inv, sumZ * inv);
            bool hasFinal = VecSqrMag(in sqOrderPos) > 0.1f;
            if (hasFinal &&
                !CoverAndStancePolicy.IsDistinctFlankWaypointPosition(candidate.x, candidate.z, sqOrderPos.x, sqOrderPos.z, 8.0f))
            {
                return false;
            }

            bool hasRefPos = false;
            bool isHumanRef = false;
            Vector3 refPos = VecZero;
            if (TryFindHumanPlayerInSquad(sq, out bool hAlive, out Vector3 hPos) && hAlive)
            {
                hasRefPos = true;
                isHumanRef = true;
                refPos = hPos;
            }
            else if (IsUnityAlive(sq.Leader) && sq.Leader.IsAlive && IsUnityAlive(sq.Leader.transform))
            {
                hasRefPos = true;
                isHumanRef = false;
                refPos = FastGetPosition(sq.Leader.transform);
            }

            if (hasRefPos &&
                CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(
                    refPos.x,
                    refPos.z,
                    candidate.x,
                    candidate.z,
                    sqOrderPos.x,
                    sqOrderPos.z,
                    hasFinal,
                    isHumanRef))
            {
                return false;
            }

            avgWpPos = candidate;
            finalOrderPos = sqOrderPos;
            return true;
        }

        internal static bool IsBotActivelyReboardingOperationalVehicle(
            SoldierFastHandles h,
            float now,
            out bool vehicleDisabledOrRetreated)
        {
            vehicleDisabledOrRetreated = false;
            if (h == null || ReferenceEquals(h.Ref, null) || !IsUnityNativePtrAlive(h.Ptr))
                return false;

            if (!_nativeFieldOffsetsResolved)
                EnsureNativeFieldOffsetsResolved();

            IntPtr destPtr = GetRawTargetDestinationPtr(h.Ref);
            if (destPtr == IntPtr.Zero || _classVehicle == IntPtr.Zero || !IsNativePtrAssignableTo(destPtr, _classVehicle))
                return false;

            Vehicle veh = TryGetVehicleHandles(destPtr, out VehicleFastHandles vh) ? vh.Ref : null;
            if (ReferenceEquals(veh, null))
            {
                if (!IsUnityNativePtrAlive(destPtr))
                {
                    vehicleDisabledOrRetreated = true;
                    return false;
                }
                veh = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Vehicle>(destPtr);
                if (ReferenceEquals(veh, null))
                {
                    vehicleDisabledOrRetreated = true;
                    return false;
                }
                vh = GetOrCreateVehicleHandles(veh);
            }

            if (veh.IsDisabled() || veh.IsLocked() || !veh.HasSpace() || (vh != null && vh.CrewRetreatedFrom))
            {
                vehicleDisabledOrRetreated = true;
                return false;
            }

            string myFac = GetCachedFaction(h, now);
            string vehFac = veh.GetVehicleFaction();
            if (!string.IsNullOrEmpty(vehFac) && !string.IsNullOrEmpty(myFac) && AreEnemyFactions(myFac, vehFac))
                return false;

            return true;
        }

        internal static bool IsSoldierHoldingOperativeStaticEmplacement(Soldier soldier)
        {
            return IsSoldierHoldingOperativeStaticEmplacement(soldier, out _);
        }

        internal static bool IsSoldierHoldingOperativeStaticEmplacement(Soldier soldier, out Vehicle boundStaticVeh)
        {
            boundStaticVeh = null;
            if (ReferenceEquals(soldier, null) || soldier.Pointer == IntPtr.Zero || !soldier.dontLeaveVehicle)
                return false;

            Vehicle veh = soldier.IsOnVehicle() ? soldier.GetCurrentVehicle() : soldier.VehicleToOperate();
            if (!IsUnityAlive(veh))
                return false;

            bool isStatic = TryGetVehicleHandles(veh.Pointer, out VehicleFastHandles vh)
                ? vh.IsStaticEmplacement
                : veh.IsStatic();
            if (!isStatic)
                return false;

            if (veh.IsDisabled() || veh.IsCoverDestroyed() || veh.IsLocked())
                return false;

            Turret mt = veh.GetMainTurret(false);
            if (mt == null || mt.WeaponsCount() <= 0 || !VeteranAndTacticsPatches.HasAnyEmplacementTurretAmmo(veh, mt))
                return false;

            boundStaticVeh = veh;
            return true;
        }

        internal static bool ShouldBotYieldCoverForVehicleRepairOrReboard(
            SoldierFastHandles h,
            Soldier soldier,
            float now)
        {
            if (h == null || ReferenceEquals(soldier, null) || soldier.Pointer == IntPtr.Zero)
                return false;

            if (IsSoldierHoldingOperativeStaticEmplacement(soldier))
                return true;

            bool isReboarding = IsBotActivelyReboardingOperationalVehicle(h, now, out bool vehDeadOrRetreated);
            if (vehDeadOrRetreated)
                SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.VehicleRepairOrReboard);

            bool hasRepairLease =
                SoldierOrderArbiter.GetActivePriority(in h.OrderLease, now) == SoldierOrderPriority.VehicleRepairOrReboard;

            return VehicleAndTurretPolicy.ShouldYieldCoverSeekForVehicleReboard(
                isBleeding: soldier.isBleeding,
                hasRepairOrReboardLease: hasRepairLease,
                isTargetingOperationalFriendlyVehicleWithSpace: isReboarding,
                vehicleIsDisabledOrRetreated: vehDeadOrRetreated);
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
            float hitchThresholdMs = CommandAndHqPolicy.ComputeRelativeSpikeThreshold(_baselineFrameDt, 0.028f, 1.45f) * 1000.0f;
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
            return dt > CommandAndHqPolicy.ComputeRelativeSpikeThreshold(_baselineFrameDt, minFloor, spikeScale);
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
            float threshold = CommandAndHqPolicy.ComputeRelativeSpikeThreshold(_baselineFrameDt, minFloor, relScale);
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
            float clampedDt = CoverAndStancePolicy.ClampTurnDeltaForMaxRate(angleDeg, deltaTime, maxDegPerSec);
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
            float clampedDt = CoverAndStancePolicy.ClampTurnDeltaForMaxRate(angleDeg, deltaTime, maxDegPerSec);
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
        private static float _rollingSeqTickMs;

        internal static void ClearAliveCreaturesCache()
        {
            _cachedAliveCreaturesList = null;
            _nextAliveCreaturesListRefreshTime = 0f;
            _extraSeqTickCredit = 0f;
            _cachedTargetFrameRate = -1;
            _rollingSeqTickMs = 0f;
            _localPlayerCacheFrame = -1;
            _cachedLocalPlayerState = default;
        }

        [HarmonyPatch(typeof(Creature), nameof(Creature.ProcessSequentialUpdates))]
        [CompatDomain(CompatYieldFlags.AdaptiveAiTickScaling)]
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

                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsHotEnabled(AiCore.HotFlag.AdaptiveAiTickScaling) || FastTimeScale <= 0.01f)
                    return;

                // Prioritize multiplayer ping & frame-time stability: never add extra ticks on busy frames
                // or on frames where vanilla SquadLeaderRoutine / world snapshot rebuild already ran!
                if (IsHeavyWorkFrame() || ShouldSkipBotCycleForNetworkPing())
                    return;

                float dt = FastUnscaledDeltaTime;
                UpdateBaselineFrameDtIfNewFrame(FastFrameCount, dt);
                int players = GetConnectedPlayerCount();
                bool hasUrgentWake = VisionAcousticsPolicy.ShouldProcessUrgentWakeFrame(_urgentUnderFireWakeCount, players, dt);
                float hardCeiling = CommandAndHqPolicy.ComputeRelativeSpikeThreshold(_baselineFrameDt, 0.042f, 2.0f);
                float softCeiling = CommandAndHqPolicy.ComputeRelativeSpikeThreshold(_baselineFrameDt, 0.025f, 1.40f);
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

                    float desiredTotalHz = CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(count, players, dt, _baselineFrameDt, _cachedTargetFrameRate);
                    int maxScanSteps = players >= 4
                        ? MinInt(count - 1, 2)
                        : (players > 1 ? MinInt(count - 1, 3) : MinInt(count - 1, 4));

                    bool pauseBgExtraTicks = CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(dt, _rollingSeqTickMs, _cachedTargetFrameRate);
                    int targetBgFootTicks;
                    if (pauseBgExtraTicks)
                    {
                        _extraSeqTickCredit = 0f;
                        _rollingSeqTickMs = CommandAndHqPolicy.DecayRollingSeqTickMsWhilePaused(_rollingSeqTickMs, dt);
                        targetBgFootTicks = 1;
                    }
                    else
                    {
                        float vanillaHz = dt > 0.001f ? (1.0f / dt) : 1000f;
                        if (desiredTotalHz > vanillaHz)
                            _extraSeqTickCredit = Min(1.0f, _extraSeqTickCredit + (desiredTotalHz - vanillaHz) * dt);
                        else
                            _extraSeqTickCredit = Max(0f, _extraSeqTickCredit - 0.25f * dt);

                        targetBgFootTicks = _extraSeqTickCredit >= 1.0f ? 2 : 1;
                    }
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

                    int maxUrgentThisFrame = VisionAcousticsPolicy.ComputeMaxUrgentWakesThisFrame(_urgentUnderFireWakeCount, players, dt);
                    int urgentCap = hasUrgentWake ? activeFootSoldiersTicked + maxUrgentThisFrame : targetBgFootTicks;
                    if (activeFootSoldiersTicked >= urgentCap && activeFootSoldiersTicked >= targetBgFootTicks)
                        return;

                    _isRunningExtraTicks = true;
                    int scanned = 0;
                    long startStamp = Stopwatch.GetTimestamp();
                    double budgetSec = dt > 0.014f ? 0.00025 : 0.00045;
                    long budgetTicks = (long)(Stopwatch.Frequency * budgetSec); // Tighter 0.25ms cap on <71 FPS frames, 0.45ms otherwise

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

                            long tickStart = Stopwatch.GetTimestamp();
                            uh.Ref.SequentialUpdate();
                            SoldierAI uAi = uh.Ai;
                            if (!ReferenceEquals(uAi, null) && FastEnabled(uAi))
                                uAi.SequentialUpdate();
                            float tickMs = (float)((Stopwatch.GetTimestamp() - tickStart) * 1000.0 / Stopwatch.Frequency);
                            _rollingSeqTickMs = CommandAndHqPolicy.UpdateRollingSeqTickMs(_rollingSeqTickMs, tickMs);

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

                        long tickStart = Stopwatch.GetTimestamp();
                        s.SequentialUpdate();

                        SoldierAI ai = sHandles.Ai;
                        if (!ReferenceEquals(ai, null) && FastEnabled(ai))
                        {
                            ai.SequentialUpdate();
                        }
                        float tickMs = (float)((Stopwatch.GetTimestamp() - tickStart) * 1000.0 / Stopwatch.Frequency);
                        _rollingSeqTickMs = CommandAndHqPolicy.UpdateRollingSeqTickMs(_rollingSeqTickMs, tickMs);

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
                VisionAcousticsPolicy.EvaluateDisguiseStateStep(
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
                VisionAcousticsPolicy.EvaluateDisguiseStateStep(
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
