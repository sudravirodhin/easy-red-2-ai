using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using UnityEngine.UI;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VisionPatches
    {
        private static string _toastMessage = "";
        private static float _toastExpireTime;
        private static bool _showConfigMenu;
        private static bool _showMapPicker;
        private static bool _showDogTagArchive;
        private static bool _showFieldGuideModal;
        private static bool _startupFieldGuideEvaluated;
        private enum HotkeyRebindTarget
        {
            None = 0,
            ConfigMenu = 1,
            MapPicker = 2,
            DogTagArchive = 3
        }
        private static HotkeyRebindTarget _rebindingTarget = HotkeyRebindTarget.None;
        private static int _isBenchOrHeadlessState = -1;
        private static int _lastModOverlayClosedFrame = -1;
        private static int _lastModOverlayOpenedFrame = -1000;
        private static int _lastModOverlayDrawnFrame = -1000;
        private static bool _wasInBattleForOverlays;
        private static bool _revealMapPickerSpoilers;
        private static int _activeConfigTab;
        private static Texture2D _cachedWhiteTex;
        private static readonly Color _colorWhite = new Color(1f, 1f, 1f, 1f);
        private static int _lastHotkeyPollFrame = -1;
        private static int _lastHotkeyActionFrame = -1;
        private static int _lastBattleOnGuiFrame = -1;
        private static bool _unityInputUnavailable;
        internal static MpTransitionBannerBehaviour _uiHostInstance;
        internal static StandaloneOnGuiHost _standaloneGuiHostInstance;
        private static bool _uiHostInitAttempted;

        internal static void EnsureModUiHostAlive()
        {
            if (AiCore.IsUnityAlive(_uiHostInstance) && AiCore.IsUnityAlive(_standaloneGuiHostInstance))
                return;

            try
            {
                if (!_uiHostInitAttempted)
                {
                    _uiHostInitAttempted = true;
                    if (!ClassInjector.IsTypeRegisteredInIl2Cpp<MpTransitionBannerBehaviour>())
                        ClassInjector.RegisterTypeInIl2Cpp<MpTransitionBannerBehaviour>();
                    if (!ClassInjector.IsTypeRegisteredInIl2Cpp<StandaloneOnGuiHost>())
                        ClassInjector.RegisterTypeInIl2Cpp<StandaloneOnGuiHost>();
                }

                GameObject hostGo = AiCore.IsUnityAlive(_uiHostInstance)
                    ? _uiHostInstance.gameObject
                    : new GameObject("BattleHardenedUiHost");
                UnityEngine.Object.DontDestroyOnLoad(hostGo);
                hostGo.hideFlags = HideFlags.HideAndDontSave;
                if (!AiCore.IsUnityAlive(_uiHostInstance))
                    _uiHostInstance = hostGo.AddComponent<MpTransitionBannerBehaviour>();
                if (!AiCore.IsUnityAlive(_standaloneGuiHostInstance))
                {
                    _standaloneGuiHostInstance = hostGo.AddComponent<StandaloneOnGuiHost>();
                    _standaloneGuiHostInstance.enabled = false;
                }
                SyncStandaloneOnGuiHostEnabled();
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning($"EnsureModUiHostAlive skipped: {ex.Message}");
            }
        }

        internal static void SyncStandaloneOnGuiHostEnabled(bool? inBattleOverride = null)
        {
            if (!AiCore.IsUnityAlive(_standaloneGuiHostInstance))
                return;

            bool inBattle = inBattleOverride ?? AiCore.IsUnityAlive(BattleManager.instance);
            bool menuOpen = _showConfigMenu || _showDogTagArchive || _showMapPicker || _showFieldGuideModal;
            bool hasToast = AiCore.FastUnscaledTime < _toastExpireTime && !string.IsNullOrEmpty(_toastMessage);
            bool battleOnGuiStale = !inBattle || (Time.frameCount - _lastBattleOnGuiFrame > 2);
            bool want = _mpTransitionBannerActive || menuOpen || !inBattle || (battleOnGuiStale && hasToast) || battleOnGuiStale;
            if (_standaloneGuiHostInstance.enabled != want)
                _standaloneGuiHostInstance.enabled = want;
        }

        public static bool IsAnyModOverlayOpen
        {
            get
            {
                bool anyFlag = _showConfigMenu || _showMapPicker || _showDogTagArchive || _showFieldGuideModal;
                if (anyFlag)
                {
                    if (DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(
                            true,
                            Time.frameCount,
                            _lastModOverlayOpenedFrame,
                            _lastModOverlayDrawnFrame))
                    {
                        return true;
                    }

                    _rebindingTarget = HotkeyRebindTarget.None;
                    _showConfigMenu = false;
                    _showMapPicker = false;
                    _showDogTagArchive = false;
                    _showFieldGuideModal = false;
                    return false;
                }
                return Time.frameCount == _lastModOverlayClosedFrame;
            }
        }

        internal static void MarkModOverlayOpened()
        {
            _lastModOverlayOpenedFrame = Time.frameCount;
            EnsureOverlayCursorUnlocked();
            SyncStandaloneOnGuiHostEnabled();
        }

        internal static void CloseAllModOverlaysForSpawnOrSceneTransition(bool persistFieldGuideDismissal = false)
        {
            if (!(_showConfigMenu || _showMapPicker || _showDogTagArchive || _showFieldGuideModal))
                return;

            _rebindingTarget = HotkeyRebindTarget.None;
            _showConfigMenu = false;
            _showMapPicker = false;
            _showDogTagArchive = false;
            if (_showFieldGuideModal)
            {
                if (persistFieldGuideDismissal)
                    DismissFieldGuideModal();
                else
                    _showFieldGuideModal = false;
            }
            SyncStandaloneOnGuiHostEnabled();
        }

        private static bool IsBenchOrHeadlessMode()
        {
            if (_isBenchOrHeadlessState >= 0)
                return _isBenchOrHeadlessState == 1;

            bool detected = false;
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                if (args != null)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        string a = args[i];
                        if (string.IsNullOrEmpty(a)) continue;
                        if (string.Equals(a, "-batchmode", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(a, "-nographics", StringComparison.OrdinalIgnoreCase) ||
                            a.IndexOf("er2-bench", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            detected = true;
                            break;
                        }
                    }
                }

                if (!detected)
                {
                    var plugins = BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance?.Plugins;
                    if (plugins != null)
                    {
                        if (plugins.ContainsKey("com.antigravity.easyred2.benchrunner") ||
                            plugins.ContainsKey("com.antigravity.easyred2.headless") ||
                            plugins.ContainsKey("EasyRed2BenchRunner") ||
                            plugins.ContainsKey("EasyRed2Headless"))
                        {
                            detected = true;
                        }
                    }
                }
            }
            catch { }

            _isBenchOrHeadlessState = detected ? 1 : 0;
            return detected;
        }

        private static void MaybeTriggerStartupFieldGuide(bool inBattle)
        {
            if (_startupFieldGuideEvaluated || inBattle)
                return;

            if (MainMenu.instance == null || !AiCore.IsUnityAlive(MainMenu.instance))
                return;

            if (!AiCore.IsUnityAlive(_uiHostInstance))
                return;

            _startupFieldGuideEvaluated = true;
            if (!VisionConfig.EnableMod.Value ||
                VisionConfig.ShowStartupFieldGuide == null ||
                !VisionConfig.ShowStartupFieldGuide.Value ||
                IsBenchOrHeadlessMode())
            {
                return;
            }

            _showFieldGuideModal = true;
            MarkModOverlayOpened();
        }

        private static void DismissFieldGuideModal(bool openConfigAfter = false)
        {
            _showFieldGuideModal = false;
            _rebindingTarget = HotkeyRebindTarget.None;
            bool cfgDirty = false;
            if (VisionConfig.ShowStartupFieldGuide != null && VisionConfig.ShowStartupFieldGuide.Value)
            {
                VisionConfig.ShowStartupFieldGuide.Value = false;
                cfgDirty = true;
            }
            if (VisionConfig.StartupFieldGuideRevision != null &&
                VisionConfig.StartupFieldGuideRevision.Value < VisionConfig.CurrentStartupFieldGuideRevision)
            {
                VisionConfig.StartupFieldGuideRevision.Value = VisionConfig.CurrentStartupFieldGuideRevision;
                cfgDirty = true;
            }
            if (cfgDirty)
            {
                try { Plugin.Instance.Config.Save(); } catch { }
            }

            if (openConfigAfter)
            {
                _showMapPicker = false;
                _showDogTagArchive = false;
                _showConfigMenu = true;
                MarkModOverlayOpened();
            }
            else
            {
                _lastModOverlayClosedFrame = Time.frameCount;
            }
        }

        private static void EnsureOverlayCursorUnlocked()
        {
            if (!Cursor.visible)
                Cursor.visible = true;
            if (Cursor.lockState != CursorLockMode.None)
                Cursor.lockState = CursorLockMode.None;
        }

        [HarmonyPatch(typeof(ResourcesManager), nameof(ResourcesManager.UsingGUI))]
        public static class ResourcesManager_UsingGUI_Patch
        {
            public static bool Prefix(ref bool __result)
            {
                if (IsAnyModOverlayOpen)
                {
                    __result = true;
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(ResourcesManager), nameof(ResourcesManager.UsingGUIExceptEndBattle))]
        public static class ResourcesManager_UsingGUIExceptEndBattle_Patch
        {
            public static bool Prefix(ref bool __result)
            {
                if (IsAnyModOverlayOpen)
                {
                    __result = true;
                    return false;
                }
                return true;
            }
        }

        public static void ShowToast(string msg, float duration = 4.0f)
        {
            _toastMessage = msg;
            _toastExpireTime = Time.unscaledTime + duration;
            SyncStandaloneOnGuiHostEnabled();
            AiCore.EnqueueAsyncLog(false, msg);
        }

        // =====================================================================
        // In-Game & Main-Menu Hotkeys (F5 Map Picker, F6 Menu, Shift+F6 Field Guide, F7 Dogtags, F8 Toggle, F9 Reload, F10 Stats)
        // =====================================================================
        private static bool _inputSysChecked;
        private static bool _inputSysAvailable;
        private static PropertyInfo _inputSysKbCurrentProp;
        private static PropertyInfo _inputSysKeyPressedThisFrameProp;
        private static PropertyInfo _inputSysKeyIsPressedProp;
        private static PropertyInfo _inputSysKbItemProp;
        private static MethodInfo _inputSysFindKeyMethod;
        private static Type _inputSysKeyEnumType;
        private static readonly Dictionary<KeyCode, object> _inputSysKeyBoxCache = new Dictionary<KeyCode, object>(16);

        private static bool EnsureInputSystemReflection()
        {
            if (_inputSysChecked)
                return _inputSysAvailable;
            _inputSysChecked = true;
            try
            {
                Type kbType = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
                Type btnType = Type.GetType("UnityEngine.InputSystem.Controls.ButtonControl, Unity.InputSystem");
                Type keyEnumType = Type.GetType("UnityEngine.InputSystem.Key, Unity.InputSystem");
                if (kbType == null || btnType == null || keyEnumType == null)
                    return false;

                _inputSysKbCurrentProp = kbType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                _inputSysKeyPressedThisFrameProp = btnType.GetProperty("wasPressedThisFrame", BindingFlags.Public | BindingFlags.Instance);
                _inputSysKeyIsPressedProp = btnType.GetProperty("isPressed", BindingFlags.Public | BindingFlags.Instance);
                _inputSysKbItemProp = kbType.GetProperty("Item", new[] { keyEnumType });
                _inputSysFindKeyMethod = kbType.GetMethod("FindKeyOnCurrentKeyboardLayout", new[] { typeof(string) });
                _inputSysKeyEnumType = keyEnumType;
                _inputSysAvailable = _inputSysKbCurrentProp != null &&
                                     _inputSysKeyPressedThisFrameProp != null &&
                                     _inputSysKeyIsPressedProp != null &&
                                     (_inputSysKbItemProp != null || _inputSysFindKeyMethod != null);
            }
            catch
            {
                _inputSysAvailable = false;
            }
            return _inputSysAvailable;
        }

        private static string MapKeyCodeToInputSystemName(KeyCode key)
        {
            if (key >= KeyCode.Alpha0 && key <= KeyCode.Alpha9)
                return "Digit" + (int)(key - KeyCode.Alpha0);
            if (key >= KeyCode.Keypad0 && key <= KeyCode.Keypad9)
                return "Numpad" + (int)(key - KeyCode.Keypad0);
            switch (key)
            {
                case KeyCode.Return: return "Enter";
                case KeyCode.BackQuote: return "Backquote";
                case KeyCode.LeftControl: return "LeftCtrl";
                case KeyCode.RightControl: return "RightCtrl";
                default: return key.ToString();
            }
        }

        private static bool TryIsInputSystemKey(KeyCode key, bool requireJustPressed)
        {
            if (key == KeyCode.None || !EnsureInputSystemReflection())
                return false;
            try
            {
                object kb = _inputSysKbCurrentProp.GetValue(null);
                if (kb == null)
                    return false;

                if (!_inputSysKeyBoxCache.TryGetValue(key, out object boxedEnum))
                {
                    string mapped = MapKeyCodeToInputSystemName(key);
                    if (!Enum.TryParse(_inputSysKeyEnumType, mapped, true, out boxedEnum))
                        boxedEnum = null;
                    _inputSysKeyBoxCache[key] = boxedEnum;
                }

                object keyCtrl = null;
                if (boxedEnum != null && _inputSysKbItemProp != null)
                    keyCtrl = _inputSysKbItemProp.GetValue(kb, new[] { boxedEnum });
                if (keyCtrl == null && _inputSysFindKeyMethod != null)
                    keyCtrl = _inputSysFindKeyMethod.Invoke(kb, new object[] { key.ToString() });
                if (keyCtrl == null)
                    return false;

                PropertyInfo stateProp = requireJustPressed ? _inputSysKeyPressedThisFrameProp : _inputSysKeyIsPressedProp;
                object val = stateProp.GetValue(keyCtrl);
                return val is bool b && b;
            }
            catch
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryUnityInputGetKeyDown(KeyCode key)
        {
            var input = UnityInput.Current;
            return input != null && input.GetKeyDown(key);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryUnityInputAnyShiftHeld()
        {
            var input = UnityInput.Current;
            return input != null && (input.GetKey(KeyCode.LeftShift) || input.GetKey(KeyCode.RightShift));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryUnityInputAnyCtrlHeld()
        {
            var input = UnityInput.Current;
            return input != null && (input.GetKey(KeyCode.LeftControl) || input.GetKey(KeyCode.RightControl));
        }

        private static bool IsAnyCtrlHeld()
        {
            if (!_unityInputUnavailable)
            {
                try
                {
                    if (TryUnityInputAnyCtrlHeld())
                        return true;
                }
                catch (TypeLoadException)
                {
                    _unityInputUnavailable = true;
                }
                catch (MissingMethodException)
                {
                    _unityInputUnavailable = true;
                }
                catch (MissingMemberException)
                {
                    _unityInputUnavailable = true;
                }
                catch { }
            }
            try
            {
                if (UnityEngine.Input.GetKey(KeyCode.LeftControl) || UnityEngine.Input.GetKey(KeyCode.RightControl))
                    return true;
            }
            catch { }
            return TryIsInputSystemKey(KeyCode.LeftControl, requireJustPressed: false) ||
                   TryIsInputSystemKey(KeyCode.RightControl, requireJustPressed: false);
        }

        internal static string FormatKeyLabel(KeyCode key)
            => key == KeyCode.None ? "None" : key.ToString();

        internal static string FormatDebugHotkeyLabel(KeyCode key)
            => ModCompat.RequiresCtrlModifierForDebugKey(key, out _) ? ("Ctrl+" + key) : key.ToString();

        private static bool IsValidRebindKey(KeyCode kc)
        {
            if (kc == KeyCode.None || kc == KeyCode.Escape)
                return false;
            if (kc >= KeyCode.Mouse0 && kc <= KeyCode.Mouse6)
                return false;
            switch (kc)
            {
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                case KeyCode.AltGr:
                case KeyCode.LeftCommand:
                case KeyCode.RightCommand:
                case KeyCode.LeftWindows:
                case KeyCode.RightWindows:
                case KeyCode.CapsLock:
                case KeyCode.Numlock:
                case KeyCode.ScrollLock:
                    return false;
                default:
                    return true;
            }
        }

        private static void ApplyReboundHotkey(HotkeyRebindTarget target, KeyCode newKey)
        {
            string label;
            switch (target)
            {
                case HotkeyRebindTarget.ConfigMenu:
                    if (VisionConfig.ConfigMenuHotkey != null) VisionConfig.ConfigMenuHotkey.Value = newKey;
                    label = "Feature Menu";
                    break;
                case HotkeyRebindTarget.MapPicker:
                    if (VisionConfig.MapPickerHotkey != null) VisionConfig.MapPickerHotkey.Value = newKey;
                    label = "Map Picker";
                    break;
                case HotkeyRebindTarget.DogTagArchive:
                    if (VisionConfig.DogTagArchiveHotkey != null) VisionConfig.DogTagArchiveHotkey.Value = newKey;
                    label = "Dogtag Archive";
                    break;
                default:
                    _rebindingTarget = HotkeyRebindTarget.None;
                    return;
            }

            _rebindingTarget = HotkeyRebindTarget.None;
            try { Plugin.Instance.Config.Save(); } catch { }
            ShowToast($"[Battle Hardened] {label} hotkey set to {FormatKeyLabel(newKey)}.", 2.8f);
        }

        private static void ApplySingleHotkeyMode()
        {
            _rebindingTarget = HotkeyRebindTarget.None;
            if (VisionConfig.MapPickerHotkey != null) VisionConfig.MapPickerHotkey.Value = KeyCode.None;
            if (VisionConfig.DogTagArchiveHotkey != null) VisionConfig.DogTagArchiveHotkey.Value = KeyCode.None;
            if (VisionConfig.EnableDebugHotkeys != null) VisionConfig.EnableDebugHotkeys.Value = false;
            try { Plugin.Instance.Config.Save(); } catch { }
            KeyCode menuKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
            ShowToast($"[Battle Hardened] Single-Hotkey Mode active: only {FormatKeyLabel(menuKey)} (Feature Menu) stays bound.", 3.6f);
        }

        private static void ResetHotkeysToDefaults()
        {
            _rebindingTarget = HotkeyRebindTarget.None;
            if (VisionConfig.MapPickerHotkey != null) VisionConfig.MapPickerHotkey.Value = KeyCode.F5;
            if (VisionConfig.ConfigMenuHotkey != null) VisionConfig.ConfigMenuHotkey.Value = KeyCode.F6;
            if (VisionConfig.DogTagArchiveHotkey != null) VisionConfig.DogTagArchiveHotkey.Value = KeyCode.F7;
            if (VisionConfig.EnableDebugHotkeys != null) VisionConfig.EnableDebugHotkeys.Value = true;
            try { Plugin.Instance.Config.Save(); } catch { }
            ShowToast("[Battle Hardened] Hotkeys reset to defaults (F5 / F6 / F7 + Debug keys).", 3.0f);
        }

        private static bool IsHotkeyDown(KeyCode key)
        {
            if (key == KeyCode.None)
                return false;
            if (!_unityInputUnavailable)
            {
                try
                {
                    if (TryUnityInputGetKeyDown(key))
                        return true;
                }
                catch (TypeLoadException)
                {
                    _unityInputUnavailable = true;
                }
                catch (MissingMethodException)
                {
                    _unityInputUnavailable = true;
                }
                catch (MissingMemberException)
                {
                    _unityInputUnavailable = true;
                }
                catch { }
            }
            try
            {
                if (UnityEngine.Input.GetKeyDown(key))
                    return true;
            }
            catch { }
            return TryIsInputSystemKey(key, requireJustPressed: true);
        }

        private static bool IsAnyShiftHeld()
        {
            if (!_unityInputUnavailable)
            {
                try
                {
                    if (TryUnityInputAnyShiftHeld())
                        return true;
                }
                catch (TypeLoadException)
                {
                    _unityInputUnavailable = true;
                }
                catch (MissingMethodException)
                {
                    _unityInputUnavailable = true;
                }
                catch (MissingMemberException)
                {
                    _unityInputUnavailable = true;
                }
                catch { }
            }
            try
            {
                if (UnityEngine.Input.GetKey(KeyCode.LeftShift) || UnityEngine.Input.GetKey(KeyCode.RightShift))
                    return true;
            }
            catch { }
            return TryIsInputSystemKey(KeyCode.LeftShift, requireJustPressed: false) ||
                   TryIsInputSystemKey(KeyCode.RightShift, requireJustPressed: false);
        }

        internal static bool ShouldAllowDebugHotkey(KeyCode key, bool enableDebugHotkeys)
        {
            if (key == KeyCode.F8 || key == KeyCode.F9 || key == KeyCode.F10)
                return enableDebugHotkeys;
            return true;
        }

        internal static bool ShouldAcceptHotkeyDispatch(int currentFrame, int lastHandledFrame)
        {
            return currentFrame != lastHandledFrame;
        }

        private static bool TryExecuteHotkeyAction(KeyCode pressedKey, bool shiftHeld, bool ctrlHeld, bool inBattle, int frame)
        {
            if (pressedKey == KeyCode.None || !ShouldAcceptHotkeyDispatch(frame, _lastHotkeyActionFrame))
                return false;

            KeyCode mapPickerKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
            KeyCode configMenuKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
            KeyCode dogTagKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;

            if (pressedKey == KeyCode.Escape)
            {
                if (!(_showConfigMenu || _showMapPicker || _showDogTagArchive || _showFieldGuideModal))
                    return false;
                _rebindingTarget = HotkeyRebindTarget.None;
                _showConfigMenu = false;
                _showMapPicker = false;
                _showDogTagArchive = false;
                if (_showFieldGuideModal)
                    DismissFieldGuideModal();
                _lastModOverlayClosedFrame = frame;
                _lastHotkeyActionFrame = frame;
                return true;
            }

            if (mapPickerKey != KeyCode.None && pressedKey == mapPickerKey)
            {
                if (_showFieldGuideModal)
                    DismissFieldGuideModal();
                if (!inBattle)
                {
                    ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Map Picker ({mapPickerKey}) is available once loaded into a battle.", 3.5f);
                }
                else
                {
                    _showMapPicker = !_showMapPicker;
                    if (_showMapPicker)
                    {
                        _showConfigMenu = false;
                        _showDogTagArchive = false;
                        BattleManager_OnGUI_Patch.EnsureMapPickerCatalog();
                        BattleManager_OnGUI_Patch.TryAutoSelectActiveMissionInPicker();
                        MarkModOverlayOpened();
                    }
                    else
                    {
                        _lastModOverlayClosedFrame = frame;
                    }
                }
                _lastHotkeyActionFrame = frame;
                return true;
            }

            if (dogTagKey != KeyCode.None && pressedKey == dogTagKey)
            {
                if (_showFieldGuideModal)
                    DismissFieldGuideModal();
                _showDogTagArchive = !_showDogTagArchive;
                if (_showDogTagArchive)
                {
                    _showConfigMenu = false;
                    _showMapPicker = false;
                    MarkModOverlayOpened();
                }
                else
                {
                    _lastModOverlayClosedFrame = frame;
                }
                _lastHotkeyActionFrame = frame;
                return true;
            }

            if (configMenuKey != KeyCode.None && pressedKey == configMenuKey)
            {
                if (shiftHeld)
                {
                    if (_showFieldGuideModal)
                    {
                        DismissFieldGuideModal();
                    }
                    else
                    {
                        _showConfigMenu = false;
                        _showMapPicker = false;
                        _showDogTagArchive = false;
                        _showFieldGuideModal = true;
                        MarkModOverlayOpened();
                    }
                }
                else if (_showFieldGuideModal)
                {
                    DismissFieldGuideModal(openConfigAfter: true);
                }
                else
                {
                    _showConfigMenu = !_showConfigMenu;
                    if (_showConfigMenu)
                    {
                        _showMapPicker = false;
                        _showDogTagArchive = false;
                        MarkModOverlayOpened();
                    }
                    else
                    {
                        _lastModOverlayClosedFrame = frame;
                    }
                }
                _lastHotkeyActionFrame = frame;
                return true;
            }

            bool debugHotkeysEnabled = VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value;
            bool isDebugKey = pressedKey == KeyCode.F8 || pressedKey == KeyCode.F9 || pressedKey == KeyCode.F10;
            bool requiresCtrl = isDebugKey && ModCompat.RequiresCtrlModifierForDebugKey(pressedKey, out _);
            if (!ShouldAllowDebugHotkey(pressedKey, debugHotkeysEnabled) ||
                !Logic.DeathScreenAndHotkeyPolicy.ShouldExecuteDebugHotkey(isDebugKey, debugHotkeysEnabled, requiresCtrl, ctrlHeld))
            {
                return false;
            }

            if (pressedKey == KeyCode.F8)
            {
                VisionConfig.EnableMod.Value = !VisionConfig.EnableMod.Value;
                AiCore.RefreshHotFlags();
                HitchProfiler.NotifyModToggled();
                BehaviorTelemetry.NotifyModToggled();
                Plugin.Instance.Config.Save();
                if (inBattle)
                    VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                string state = VisionConfig.EnableMod.Value
                    ? $"ENABLED (Stand:{VisionConfig.StandingSightRange.Value}m, Crouch:{VisionConfig.CrouchingSightRange.Value}m, Prone:{VisionConfig.ProneSightRange.Value}m)"
                    : "DISABLED (Vanilla AI — Spectator F-View stays active for A/B)";
                ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Mod {state}");
                _lastHotkeyActionFrame = frame;
                return true;
            }

            if (pressedKey == KeyCode.F9)
            {
                Plugin.Instance.Config.Reload();
                ModCompat.RefreshActiveMask();
                AiCore.RefreshHotFlags();
                HitchProfiler.RefreshConfigState();
                BotActionTrace.RefreshConfigState();
                BehaviorTelemetry.RefreshConfigState();
                if (inBattle)
                {
                    VeteranAndTacticsPatches.SyncPtfoRoomPropertyIfMaster();
                    VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                }
                ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Reloaded Config! Stand:{VisionConfig.StandingSightRange.Value}m | Crouch:{VisionConfig.CrouchingSightRange.Value}m | Prone:{VisionConfig.ProneSightRange.Value}m | Personalities:{VisionConfig.EnableRolePersonalities.Value}");
                _lastHotkeyActionFrame = frame;
                return true;
            }

            if (inBattle && pressedKey == KeyCode.F10)
            {
                VeteranAndTacticsPatches.CleanupDictionaries();
                string mpSbSummary = VeteranAndTacticsPatches.TryGetLiveScoreboardSnapshot(
                    out short sbScore, out short sbKills, out short sbDeaths, out bool ptfoOn)
                    ? $" | MPScore:{sbScore} (K:{sbKills} D:{sbDeaths} PTFO:{(ptfoOn ? "ON" : "OFF")} +{VeteranAndTacticsPatches.PtfoTotalPointsEarned}[ObjK:{VeteranAndTacticsPatches.PtfoObjKillBonusesCount} Tick:{VeteranAndTacticsPatches.PtfoActiveTicksCount} Cap:{VeteranAndTacticsPatches.PtfoCapturesCount} Rev:{VeteranAndTacticsPatches.PtfoRevivesCount} Veh:{VeteranAndTacticsPatches.PtfoVehicleDisablesCount}])"
                    : "";
                ShowToast(
                    $"[Battle Hardened v{Plugin.PluginVersion} Telemetry] MaxFrame:{AiCore.RollingMaxFrameMs:F1}ms (Hitches:{AiCore.TotalHitchesOver28ms}) | Vets:{VeteranAndTacticsPatches.ActiveVeteransCount} (Prom:{VeteranAndTacticsPatches.FieldPromotionsCount}) | ExtraTicks:{AiCore.TotalAdaptiveAiExtraTicks} (PingSkip:{AiCore.TotalPingGovernorSkippedCycles}) | UrgWake:{AiCore.TotalUrgentCqbWakes}(Sw:{AiCore.TotalCqbTargetSwitchWakes}) CqbNoTgt:{AiCore.TotalCqbNoTargetPairs}/{AiCore.TotalCqbClosePairs} | FFSaved:{VeteranAndTacticsPatches.FriendlyFirePrevented} (Yield:{VeteranAndTacticsPatches.PlayerCrosshairYieldsCount}) | MedRedirect:{VeteranAndTacticsPatches.MedicTriageRedirectsCount}\n" +
                    $"HARM:{EmergentRuntimeBridge.TotalT1DecisionsCount} (Flank:{VeteranAndTacticsPatches.GoapPinAndFlankCount} Balk:{VeteranAndTacticsPatches.SquadLeaderBalksCount} Retreat:{VeteranAndTacticsPatches.TacticalRetreatsCount} Smoke:{VeteranAndTacticsPatches.GoapSmokeScreensCount} RadioCut:{VeteranAndTacticsPatches.RadioNetCutoffsCount}) | WepUp:{VeteranAndTacticsPatches.RoleWeaponUpgradesCount} | BuddyResup:{VeteranAndTacticsPatches.BuddyResuppliesCount} | RadioLoot:{VeteranAndTacticsPatches.FieldRadiosInheritedCount} | Helmets:{VeteranAndTacticsPatches.HelmetsRecoveredCount} | Dragged:{VeteranAndTacticsPatches.CasualtiesDraggedCount} | Sap:{AiCore.SpecialMunitionsUsedCount}\n" +
                    $"Drops:{VeteranAndTacticsPatches.SelfPreservationDrops} | Peeks:{VeteranAndTacticsPatches.AutoPeeksTriggered} | Flip:{VeteranAndTacticsPatches.RapidStanceReversalsCount} | Int:{AiCore.GetTacticalIntensityShortLabel()} | MicroCov:{VeteranAndTacticsPatches.ProceduralMicroCoversFoundCount} | CovSettle:{VeteranAndTacticsPatches.CoverSettledHoldsCount} | CovResvBlk:{AiCore.CoverReservationsBlockedCount} | CovStk:{AiCore.CoverStackSameNodePeak}/{AiCore.CoverStackClosePairsPeak}({AiCore.CoverStackCloseSamples}/{AiCore.CoverStackAuditTicks}) | LoneBrk:{EmergentRuntimeBridge.LoneAdvanceBrakesCount} | HvtSwitch:{VeteranAndTacticsPatches.InfantryHvtSwitchesCount} | WkSw:{VeteranAndTacticsPatches.WitnessedKillerSwitchesCount} | FtRupt:{VeteranAndTacticsPatches.FlamethrowerTankRupturesCount} | SoloBanzaiBlk:{VeteranAndTacticsPatches.SoloBanzaisPreventedCount} | BndBlk:{VeteranAndTacticsPatches.UnsafeBandagesBlockedCount} | IndoorCrouch:{VeteranAndTacticsPatches.IndoorPronePreventedCount} | Pies:{VeteranAndTacticsPatches.CornerPiesExecutedCount} | TankCov:{VeteranAndTacticsPatches.TankHullCoverUsesCount} | Bounds:{VeteranAndTacticsPatches.BoundingOverwatchHoldsCount} | Doors:{VeteranAndTacticsPatches.DoorsStrategicallyClosedCount} | Bipods:{VeteranAndTacticsPatches.BipodsDeployed} | WallBlk:{VeteranAndTacticsPatches.WallsBlocked} | FragBlk:{VeteranAndTacticsPatches.UselessTankFragsBlockedCount} | Melee:{VeteranAndTacticsPatches.MeleeAttacksTriggered} (Sup:{VeteranAndTacticsPatches.CloseGunfireMeleeSuppressedCount}) | Vault:{VeteranAndTacticsPatches.WallsVaulted} (Rej:{VeteranAndTacticsPatches.SlopedVaultsRejectedCount}) | Surr:{VeteranAndTacticsPatches.ShellShockSurrendersCount}/LS:{VeteranAndTacticsPatches.SectorLastStandsTriggeredCount}/Lib:{VeteranAndTacticsPatches.ComradesLiberated}\n" +
                    $"Garrisons:{VeteranAndTacticsPatches.MacroGarrisonsAssignedCount} (Pivots:{VeteranAndTacticsPatches.MacroObjectivePivotsCount}) | BldgGarr:{VeteranAndTacticsPatches.BuildingStrongpointsClaimedCount} (BunkDn:{VeteranAndTacticsPatches.BuildingBunkerDownsCount}) | SpawnSaved:{VeteranAndTacticsPatches.UnderwaterSpawnsRescuedCount} | Emplace:{VeteranAndTacticsPatches.StaticGunsStaffedCount} | APC:{VeteranAndTacticsPatches.SmartApcDismountsCount} | TankStandoff:{VeteranAndTacticsPatches.ArmorObjectiveStandoffsCount} | SmartAmmo:{VeteranAndTacticsPatches.SmartAmmoSwitchesCount} | Unsticks:{VeteranAndTacticsPatches.TankRockUnsticksCount} (Unstk:{VeteranAndTacticsPatches.FootBotUnsticksCount}) | Repairs:{VeteranAndTacticsPatches.ShelteredRepairsCount} | RoadkillSaved:{VeteranAndTacticsPatches.FriendlyRoadkillsPreventedCount}\n" +
                    $"CombArms:{VeteranAndTacticsPatches.CombinedArmsPriorityAssistsCount} (Intercom:{VeteranAndTacticsPatches.TankIntercomHandoffsCount} Kamikaze:{VeteranAndTacticsPatches.KamikazeDivesTriggeredCount}) | Callouts:{VeteranAndTacticsPatches.LocalCalloutsSharedCount} | Supp:{VeteranAndTacticsPatches.SuppressiveEventsCount} | WoodPen:{VeteranAndTacticsPatches.ThinCoverPenetrationsCount} | BodyPen:{VeteranAndTacticsPatches.HumanOverPenetrationsCount} | TopAP:{VeteranAndTacticsPatches.AircraftTopAttackPenetrationsAssistedCount} (HostAssist:{VeteranAndTacticsPatches.HostVanillaClientApAssistsCount}) | CrewBlastBlk:{VeteranAndTacticsPatches.EnclosedCrewExplosionHitsBlockedCount} | CrewClipBlk:{VeteranAndTacticsPatches.EnclosedCrewBulletClipsBlockedCount} | AirMgBlk:{VeteranAndTacticsPatches.AirplanePilotMgHitsBlockedCount} | Chutes:{VeteranAndTacticsPatches.ParachutesDriftedCount} | BloodOcc:{VeteranAndTacticsPatches.BloodSmokeWaterOccludedCount}\n" +
                    $"Handles:{AiCore.ActiveSoldierHandlesCount}/{AiCore.ActiveVehicleHandlesCount} | MoveOvr:{AiCore.MoveOverridePreemptionsCount} | BotRPC:{AiCore.BotRpcBudgetGrantedCount}/{AiCore.BotRpcBudgetThrottledCount}{AiCore.GetCoopRpcTelemetrySuffix()} | NetFlush:{VeteranAndTacticsPatches.ScoreboardCoalescedFlushesCount} (Sup:{VeteranAndTacticsPatches.ScoreboardVanillaPacketsSuppressedCount}) | PatchErrs:{AiCore.TotalCaughtPatchExceptions} | Anoms[Z:{AiCore.AnomalyZombieCount} V:{AiCore.AnomalyVehicleStuckCount} P:{AiCore.AnomalyPrisonerCount} M:{AiCore.AnomalyMeleeCount} C:{AiCore.AnomalyCrewRoleCount} A:{AiCore.AnomalyArtyZoneCount}]{mpSbSummary}",
                    9.5f);
                _lastHotkeyActionFrame = frame;
                return true;
            }

            if (inBattle &&
                pressedKey == KeyCode.F &&
                !_showConfigMenu &&
                !_showMapPicker &&
                !_showDogTagArchive &&
                GUIUtility.keyboardControl == 0 &&
                VeteranAndTacticsPatches.IsSpectatorCameraModeActive(out _, out bool canCycleSpec) &&
                canCycleSpec)
            {
                ShowToast(VeteranAndTacticsPatches.CycleSpectatorTacticalHudMode(), 2.4f);
                _lastHotkeyActionFrame = frame;
                return true;
            }

            return false;
        }

        private static void TryPollOnGuiKeyDownEvent(Event curEv, bool inBattle)
        {
            if (curEv == null || curEv.type != EventType.KeyDown || curEv.keyCode == KeyCode.None)
                return;

            KeyCode kc = curEv.keyCode;
            if (_rebindingTarget != HotkeyRebindTarget.None)
            {
                if (kc == KeyCode.Escape)
                {
                    _rebindingTarget = HotkeyRebindTarget.None;
                    _lastHotkeyActionFrame = Time.frameCount;
                }
                else if (IsValidRebindKey(kc))
                {
                    ApplyReboundHotkey(_rebindingTarget, kc);
                    _lastHotkeyActionFrame = Time.frameCount;
                }
                try { curEv.Use(); } catch { }
                return;
            }

            if ((_showMapPicker || _showDogTagArchive) &&
                GUIUtility.keyboardControl != 0 &&
                kc >= KeyCode.A && kc <= KeyCode.Z)
            {
                return;
            }

            bool shiftHeld = curEv.shift || IsAnyShiftHeld();
            bool ctrlHeld = curEv.control || IsAnyCtrlHeld();
            if (TryExecuteHotkeyAction(kc, shiftHeld, ctrlHeld, inBattle, Time.frameCount))
            {
                try { curEv.Use(); } catch { }
            }
        }

        internal static void PollModHotkeys(bool inBattle)
        {
            int frame = Time.frameCount;
            if (frame == _lastHotkeyPollFrame)
                return;
            _lastHotkeyPollFrame = frame;

            if (!_wasInBattleForOverlays && inBattle)
                CloseAllModOverlaysForSpawnOrSceneTransition(persistFieldGuideDismissal: false);
            _wasInBattleForOverlays = inBattle;

            BattleManager_OnGUI_Patch.TrackMapPickerSessionLifecycle(inBattle);

            if (!inBattle && _showMapPicker)
            {
                _showMapPicker = false;
                _lastModOverlayClosedFrame = frame;
            }

            MaybeTriggerStartupFieldGuide(inBattle);

            if (_rebindingTarget != HotkeyRebindTarget.None)
                return;

            KeyCode mapPickerKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
            KeyCode configMenuKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
            KeyCode dogTagKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
            bool shiftHeld = IsAnyShiftHeld();
            bool ctrlHeld = IsAnyCtrlHeld();

            if (IsHotkeyDown(KeyCode.Escape) && (_showConfigMenu || _showMapPicker || _showDogTagArchive || _showFieldGuideModal))
            {
                TryExecuteHotkeyAction(KeyCode.Escape, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if (mapPickerKey != KeyCode.None && IsHotkeyDown(mapPickerKey))
            {
                TryExecuteHotkeyAction(mapPickerKey, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if (dogTagKey != KeyCode.None && IsHotkeyDown(dogTagKey))
            {
                TryExecuteHotkeyAction(dogTagKey, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if (configMenuKey != KeyCode.None && IsHotkeyDown(configMenuKey))
            {
                TryExecuteHotkeyAction(configMenuKey, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if ((VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value) && IsHotkeyDown(KeyCode.F8))
            {
                TryExecuteHotkeyAction(KeyCode.F8, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if ((VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value) && IsHotkeyDown(KeyCode.F9))
            {
                TryExecuteHotkeyAction(KeyCode.F9, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if (inBattle && (VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value) && IsHotkeyDown(KeyCode.F10))
            {
                TryExecuteHotkeyAction(KeyCode.F10, shiftHeld, ctrlHeld, inBattle, frame);
            }
            else if (inBattle &&
                     !_showConfigMenu &&
                     !_showMapPicker &&
                     !_showDogTagArchive &&
                     GUIUtility.keyboardControl == 0 &&
                     IsHotkeyDown(KeyCode.F))
            {
                TryExecuteHotkeyAction(KeyCode.F, shiftHeld, ctrlHeld, inBattle, frame);
            }
        }

        private static bool _emittedStartupHealthToast;

        private static void MaybeEmitStartupHealthToast()
        {
            if (_emittedStartupHealthToast)
                return;
            if (Plugin.Instance == null || !Plugin.Instance.PostChainloaderDone)
                return;
            _emittedStartupHealthToast = true;
            if (!string.IsNullOrEmpty(Plugin.StartupHealthWarning))
                ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] {Plugin.StartupHealthWarning}", 9.0f);
        }

        [HarmonyPatch(typeof(MainMenu), nameof(MainMenu.Update))]
        public static class MainMenu_Update_Patch
        {
            public static void Postfix()
            {
                EnsureModUiHostAlive();
                MaybeEmitStartupHealthToast();
                try { PollModHotkeys(false); } catch (Exception hkEx) { AiCore.ReportPatchException("MM.Hotkeys", hkEx); }
            }
        }

        [HarmonyPatch(typeof(BattleManager), nameof(BattleManager.Update))]
        public static class BattleManager_Update_Patch
        {
            public static void Prefix(out long __state)
            {
                __state = HitchProfiler.OnBattleManagerUpdatePrefix();
            }

            public static void Postfix(long __state)
            {
                long modProfStart = HitchProfiler.OnBattleManagerUpdatePostfixStart(__state);
                try
                {
                    if (Plugin.Instance != null && !Plugin.Instance.PostChainloaderDone)
                        Plugin.Instance.FinalizePostChainloaderSetup();
                    EnsureModUiHostAlive();
                    MaybeEmitStartupHealthToast();
                    AiCore.RecordFrameTiming();
                    AiCore.RefreshHotFlagsIfDue(AiCore.FastUnscaledTime);
                    try { PollModHotkeys(true); } catch (Exception hkEx) { AiCore.ReportPatchException("BM.Hotkeys", hkEx); }
                    AiCore.UpdateNightVisionSnapshotIfDue();
                    AiCore.WarmWorldSnapshotIfDue();
                    EmergentRuntimeBridge.TickPeriodicTelemetry(AiCore.FastTime);
                    BehaviorTelemetry.TickPeriodicPulse(AiCore.FastTime);
                    BugReportDumper.Tick(AiCore.FastUnscaledTime);
                    if (AiCore.FastTimeScale > 0.01f)
                    {
                        AiCore.RefreshActiveLandMinesIfDue();
                        VeteranAndTacticsPatches.RefreshActiveLiveGrenadesIfDue();
                    }
                    UpdatePendingMpMapSwitch();
                    CleanupExpiredFiringRecords();
                    VeteranAndTacticsPatches.TickExpiredVoiceFiltersIfDue();
                    try { VeteranAndTacticsPatches.RenderVeteran3DMarkersAndCleanup(); } catch { }
                    VeteranAndTacticsPatches.UpdateMacroObjectiveAndEmplacementDirector();
                    VeteranAndTacticsPatches.UpdateFriendlyPlayerCrosshairYield();
                    VeteranAndTacticsPatches.UpdateFriendlyVehicleCollisionRestores();
                    VeteranAndTacticsPatches.UpdatePlayerVehicleInfantryEvacuation();
                    VeteranAndTacticsPatches.UpdateGroundedCrewRetreatTasks();
                    VeteranAndTacticsPatches.UpdateMultiplayerBattleStatSync();
                    VeteranAndTacticsPatches.UpdateLobbyJoinMotdQueue();
                    VeteranAndTacticsPatches.UpdateBattleAtmosphereBroadcast();
                    VeteranAndTacticsPatches.UpdateLonePlayerSquadStatusAndRejoin();
                    VeteranAndTacticsPatches.UpdateSquadRosterHeaderAndFastSync();
                    VeteranAndTacticsPatches.UpdateQuickTapSpot(_showConfigMenu || _showMapPicker || _showDogTagArchive || _showFieldGuideModal);
                    VeteranAndTacticsPatches.UpdateRadioMapHqNetIfDue();
                    if (!AiCore.IsHeavyWorkFrame())
                        VeteranAndTacticsPatches.StepWarmMapIconTextures(1);
                    BattleManager_OnGUI_Patch.StepBackgroundPreloadCatalog();

                    // CRITICAL: Check CanEmitDebugLog("Heartbeat", 15.0f) BEFORE building the multi-line string so zero
                    // string concatenations or int.ToString() allocations occur on the 99.9% of frames while on cooldown!
                    if (AiCore.CanEmitDebugLog("Heartbeat", 15.0f))
                    {
                        float dtMs = AiCore.Max(AiCore.FastUnscaledDeltaTime, 0.0001f) * 1000f;
                        float fps = 1000f / dtMs;
                        string mpSbHb = VeteranAndTacticsPatches.TryGetLiveScoreboardSnapshot(
                            out short sbScore, out short sbKills, out short sbDeaths, out bool ptfoOn)
                            ? $" | MPScore:{sbScore}(K:{sbKills} D:{sbDeaths} PTFO:{(ptfoOn ? "ON" : "OFF")}+{VeteranAndTacticsPatches.PtfoTotalPointsEarned}[K:{VeteranAndTacticsPatches.PtfoObjKillBonusesCount} T:{VeteranAndTacticsPatches.PtfoActiveTicksCount} C:{VeteranAndTacticsPatches.PtfoCapturesCount} R:{VeteranAndTacticsPatches.PtfoRevivesCount} V:{VeteranAndTacticsPatches.PtfoVehicleDisablesCount}])"
                            : "";
                        AiCore.LogDebug(
                            "Heartbeat",
                            $"FPS:{fps:F0} ({dtMs:F1}ms, Max15s:{AiCore.RollingMaxFrameMs:F1}ms, Hitches:{AiCore.TotalHitchesOver28ms}) | Vets:{VeteranAndTacticsPatches.ActiveVeteransCount} (Prom:{VeteranAndTacticsPatches.FieldPromotionsCount}) | " +
                            $"HARM:{EmergentRuntimeBridge.TotalT1DecisionsCount} (PinFlank:{VeteranAndTacticsPatches.GoapPinAndFlankCount} Balk:{VeteranAndTacticsPatches.SquadLeaderBalksCount} Retreat:{VeteranAndTacticsPatches.TacticalRetreatsCount} Smoke:{VeteranAndTacticsPatches.GoapSmokeScreensCount} WepUp:{VeteranAndTacticsPatches.RoleWeaponUpgradesCount} BuddyResup:{VeteranAndTacticsPatches.BuddyResuppliesCount} RadioLoot:{VeteranAndTacticsPatches.FieldRadiosInheritedCount} Helmets:{VeteranAndTacticsPatches.HelmetsRecoveredCount} Dragged:{VeteranAndTacticsPatches.CasualtiesDraggedCount} Sap:{AiCore.SpecialMunitionsUsedCount} RadioCut:{VeteranAndTacticsPatches.RadioNetCutoffsCount}) | " +
                            $"Drops:{VeteranAndTacticsPatches.SelfPreservationDrops} | Peeks:{VeteranAndTacticsPatches.AutoPeeksTriggered} | Flip:{VeteranAndTacticsPatches.RapidStanceReversalsCount} | Int:{AiCore.GetTacticalIntensityShortLabel()} | MicroCov:{VeteranAndTacticsPatches.ProceduralMicroCoversFoundCount} | CovSettle:{VeteranAndTacticsPatches.CoverSettledHoldsCount} | CovResvBlk:{AiCore.CoverReservationsBlockedCount} | CovStk:{AiCore.CoverStackSameNodePeak}/{AiCore.CoverStackClosePairsPeak}({AiCore.CoverStackCloseSamples}/{AiCore.CoverStackAuditTicks}) | BldgGarr:{VeteranAndTacticsPatches.BuildingStrongpointsClaimedCount}(BunkDn:{VeteranAndTacticsPatches.BuildingBunkerDownsCount}) | LoneBrk:{EmergentRuntimeBridge.LoneAdvanceBrakesCount} | HvtSwitch:{VeteranAndTacticsPatches.InfantryHvtSwitchesCount} | WkSw:{VeteranAndTacticsPatches.WitnessedKillerSwitchesCount} | FtRupt:{VeteranAndTacticsPatches.FlamethrowerTankRupturesCount} | SoloBanzaiBlk:{VeteranAndTacticsPatches.SoloBanzaisPreventedCount} | BndBlk:{VeteranAndTacticsPatches.UnsafeBandagesBlockedCount} | IndoorCrouch:{VeteranAndTacticsPatches.IndoorPronePreventedCount} | Pies:{VeteranAndTacticsPatches.CornerPiesExecutedCount} | TankCov:{VeteranAndTacticsPatches.TankHullCoverUsesCount} | " +
                            $"Callouts:{VeteranAndTacticsPatches.LocalCalloutsSharedCount} (KillVoice:{VeteranAndTacticsPatches.BotKillCalloutsCount}) | Supp:{VeteranAndTacticsPatches.SuppressiveEventsCount} | " +
                            $"Bounds:{VeteranAndTacticsPatches.BoundingOverwatchHoldsCount} | Garrisons:{VeteranAndTacticsPatches.MacroGarrisonsAssignedCount} (Pivots:{VeteranAndTacticsPatches.MacroObjectivePivotsCount}) | SpawnSaved:{VeteranAndTacticsPatches.UnderwaterSpawnsRescuedCount} | " +
                            $"Emplace:{VeteranAndTacticsPatches.StaticGunsStaffedCount} | APC:{VeteranAndTacticsPatches.SmartApcDismountsCount} | TankStandoff:{VeteranAndTacticsPatches.ArmorObjectiveStandoffsCount} | " +
                            $"SmartAmmo:{VeteranAndTacticsPatches.SmartAmmoSwitchesCount} | Unsticks:{VeteranAndTacticsPatches.TankRockUnsticksCount} (Unstk:{VeteranAndTacticsPatches.FootBotUnsticksCount}) | MedRedirect:{VeteranAndTacticsPatches.MedicTriageRedirectsCount} | RoadkillSaved:{VeteranAndTacticsPatches.FriendlyRoadkillsPreventedCount} | CombArms:{VeteranAndTacticsPatches.CombinedArmsPriorityAssistsCount} (Intercom:{VeteranAndTacticsPatches.TankIntercomHandoffsCount} Kamikaze:{VeteranAndTacticsPatches.KamikazeDivesTriggeredCount}) | " +
                            $"Bridges:{VeteranAndTacticsPatches.BridgeCrossingsAssistedCount} | Fan:{VeteranAndTacticsPatches.LandingFanOutsCount}/{VeteranAndTacticsPatches.LaneReservationsShiftedCount} | Pivot:{VeteranAndTacticsPatches.SmoothOrderPivotsCount}/{VeteranAndTacticsPatches.MidStrideRefreshesCount} | Grenades:{VeteranAndTacticsPatches.GrenadesKickedCount}/{VeteranAndTacticsPatches.GrenadesEvadedCount} | Surr:{VeteranAndTacticsPatches.ShellShockSurrendersCount} (Lib:{VeteranAndTacticsPatches.ComradesLiberated}) | " +
                            $"WoodPen:{VeteranAndTacticsPatches.ThinCoverPenetrationsCount} | BodyPen:{VeteranAndTacticsPatches.HumanOverPenetrationsCount} | TopAP:{VeteranAndTacticsPatches.AircraftTopAttackPenetrationsAssistedCount} (HostAssist:{VeteranAndTacticsPatches.HostVanillaClientApAssistsCount}) | CrewBlastBlk:{VeteranAndTacticsPatches.EnclosedCrewExplosionHitsBlockedCount} | CrewClipBlk:{VeteranAndTacticsPatches.EnclosedCrewBulletClipsBlockedCount} | AirMgBlk:{VeteranAndTacticsPatches.AirplanePilotMgHitsBlockedCount} | PlaneAudio:{VeteranAndTacticsPatches.PlaneAudioLoopsDesyncedCount} | Chutes:{VeteranAndTacticsPatches.ParachutesDriftedCount} | BloodOcc:{VeteranAndTacticsPatches.BloodSmokeWaterOccludedCount} | " +
                            $"Doors:{VeteranAndTacticsPatches.DoorsStrategicallyClosedCount} | Bipods:{VeteranAndTacticsPatches.BipodsDeployed} | WallBlk:{VeteranAndTacticsPatches.WallsBlocked} | " +
                            $"Melee:{VeteranAndTacticsPatches.MeleeAttacksTriggered} (Sup:{VeteranAndTacticsPatches.CloseGunfireMeleeSuppressedCount}) | Vault:{VeteranAndTacticsPatches.WallsVaulted} (Rej:{VeteranAndTacticsPatches.SlopedVaultsRejectedCount}) | TankBlk:{VeteranAndTacticsPatches.UselessTankFirePrevented} (Crew:{VeteranAndTacticsPatches.ExposedCrewTargeted}, Frag:{VeteranAndTacticsPatches.UselessTankFragsBlockedCount}) | " +
                            $"Ticks:{AiCore.TotalAdaptiveAiExtraTicks} (PingSkip:{AiCore.TotalPingGovernorSkippedCycles}) | UrgWake:{AiCore.TotalUrgentCqbWakes}(Sw:{AiCore.TotalCqbTargetSwitchWakes}) CqbNoTgt:{AiCore.TotalCqbNoTargetPairs}/{AiCore.TotalCqbClosePairs} | FFSaved:{VeteranAndTacticsPatches.FriendlyFirePrevented} (Yield:{VeteranAndTacticsPatches.PlayerCrosshairYieldsCount}) | Repairs:{VeteranAndTacticsPatches.ShelteredRepairsCount} | Handles:{AiCore.ActiveSoldierHandlesCount}/{AiCore.ActiveVehicleHandlesCount} | MoveOvr:{AiCore.MoveOverridePreemptionsCount} | BotRPC:{AiCore.BotRpcBudgetGrantedCount}/{AiCore.BotRpcBudgetThrottledCount}{AiCore.GetCoopRpcTelemetrySuffix()} | NetFlush:{VeteranAndTacticsPatches.ScoreboardCoalescedFlushesCount}(Sup:{VeteranAndTacticsPatches.ScoreboardVanillaPacketsSuppressedCount}){mpSbHb}",
                            15.0f);
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("BM.Update", ex);
                }
                finally
                {
                    HitchProfiler.OnBattleManagerUpdatePostfixEnd(modProfStart);
                }
            }
        }

        internal static float GetEffectiveImGuiScale(out float virtualW, out float virtualH)
        {
            float sw = Mathf.Max(1f, Screen.width);
            float sh = Mathf.Max(1f, Screen.height);
            float autoScale = Mathf.Clamp(sh / 1080f, 1.0f, 2.5f);
            float userMult = VisionConfig.UiScaleMultiplier != null
                ? Mathf.Clamp(VisionConfig.UiScaleMultiplier.Value, 0.75f, 1.50f)
                : 1.0f;
            float scale = autoScale * userMult;

            float maxScaleW = sw / 1060f;
            float maxScaleH = sh / 756f;
            float maxAllowed = Mathf.Max(0.75f, Mathf.Min(maxScaleW, maxScaleH));
            if (scale > maxAllowed)
                scale = maxAllowed;
            if (scale < 0.75f)
                scale = 0.75f;

            virtualW = sw / scale;
            virtualH = sh / scale;
            return scale;
        }

        [HarmonyPatch(typeof(BattleManager), nameof(BattleManager.OnGUI))]
        public static partial class BattleManager_OnGUI_Patch
        {
            internal static void DrawStandaloneMenuAndToast()
            {
                long guiProfStart = HitchProfiler.BeginModScope(true);
                bool stateSaved = false;
                int oldDepth = 0;
                Matrix4x4 oldGuiMatrix = default;
                Color oldColor = default;
                try
                {
                    MaybeTriggerStartupFieldGuide(inBattle: false);

                    Event curEv = Event.current;
                    TryPollOnGuiKeyDownEvent(curEv, AiCore.IsUnityAlive(BattleManager.instance));

                    if (_showMapPicker && !AiCore.IsUnityAlive(BattleManager.instance))
                        _showMapPicker = false;

                    bool menuOpen = _showConfigMenu || _showDogTagArchive || _showMapPicker || _showFieldGuideModal;
                    if (!menuOpen && ModCompat.IsDeathScreenEffectActive())
                        return;

                    bool isRepaint = curEv != null && curEv.type == EventType.Repaint;
                    if (!menuOpen && !isRepaint)
                        return;

                    BugReportDumper.Tick(AiCore.FastUnscaledTime);
                    bool hasToast = AiCore.FastUnscaledTime < _toastExpireTime && !string.IsNullOrEmpty(_toastMessage);
                    if (!menuOpen && !hasToast)
                        return;

                    oldDepth = GUI.depth;
                    oldGuiMatrix = GUI.matrix;
                    oldColor = GUI.color;
                    stateSaved = true;

                    GUI.depth = -900;
                    float uiScale = GetEffectiveImGuiScale(out float virtualW, out float virtualH);
                    if (AiCore.Abs(uiScale - 1.0f) > 0.001f)
                        GUI.matrix = Matrix4x4.TRS(AiCore.VecZero, AiCore.QuatIdentity, AiCore.Vec3(uiScale, uiScale, 1f));

                    if (hasToast)
                        DrawToastBox(virtualW);
                    if (menuOpen)
                        DrawActiveMenuOverlay(virtualW, virtualH);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("Standalone.OnGUI", ex);
                }
                finally
                {
                    if (stateSaved)
                    {
                        GUI.color = oldColor;
                        GUI.matrix = oldGuiMatrix;
                        GUI.depth = oldDepth;
                    }
                    HitchProfiler.EndModScope(HitchBucket.OnGUI, guiProfStart);
                }
            }

            private static float DrawToastBox(float virtualW)
            {
                int lineCount = 1;
                for (int i = 0; i < _toastMessage.Length; i++)
                {
                    if (_toastMessage[i] == '\n')
                        lineCount++;
                }
                bool isMultiLine = lineCount > 1 || _toastMessage.Length > 120;
                float toastW = isMultiLine
                    ? AiCore.Min(virtualW - 40f, 1240f)
                    : AiCore.Clamp(_toastMessage.Length * 9.0f + 56f, 340f, AiCore.Min(virtualW - 40f, 540f));
                float toastH = isMultiLine ? AiCore.Max(46f, 18f + lineCount * 22f) : 42f;
                float toastBottomY = 20f + toastH;

                Texture2D whiteTex = _cachedWhiteTex ?? Texture2D.whiteTexture;
                GUI.color = new Color(0.05f, 0.06f, 0.08f, 0.94f);
                GUI.DrawTexture(new Rect(20f, 20f, toastW, toastH), whiteTex);

                // Subtle 1px warm-gold frame so manual F8/F9/F10/Save toasts stay crisp on bright sky/water
                GUI.color = new Color(0.95f, 0.84f, 0.42f, 0.85f);
                GUI.DrawTexture(new Rect(20f, 20f, toastW, 1f), whiteTex);
                GUI.DrawTexture(new Rect(20f, toastBottomY - 1f, toastW, 1f), whiteTex);
                GUI.DrawTexture(new Rect(20f, 20f, 1f, toastH), whiteTex);
                GUI.DrawTexture(new Rect(20f + toastW - 1f, 20f, 1f, toastH), whiteTex);

                GUIStyle lblStyle = GUI.skin != null ? GUI.skin.label : null;
                bool oldWrap = false;
                int oldSize = 0;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                if (lblStyle != null)
                {
                    oldWrap = lblStyle.wordWrap;
                    oldSize = lblStyle.fontSize;
                    oldAlign = lblStyle.alignment;
                    lblStyle.wordWrap = true;
                    lblStyle.fontSize = isMultiLine ? 14 : 15;
                    lblStyle.alignment = isMultiLine ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft;
                }

                GUI.color = new Color(1.0f, 0.949f, 0.360f, 1.0f);
                GUI.Label(new Rect(32f, 24f, toastW - 24f, toastH - 8f), _toastMessage);

                if (lblStyle != null)
                {
                    lblStyle.wordWrap = oldWrap;
                    lblStyle.fontSize = oldSize;
                    lblStyle.alignment = oldAlign;
                }
                GUI.color = _colorWhite;
                return toastBottomY;
            }

            private static bool DrawActiveMenuOverlay(float virtualW, float virtualH)
            {
                if (_showFieldGuideModal)
                {
                    EnsureOverlayCursorUnlocked();
                    DrawFieldGuideWindow(virtualW, virtualH);
                    _lastModOverlayDrawnFrame = Time.frameCount;
                    return true;
                }
                if (_showConfigMenu)
                {
                    EnsureOverlayCursorUnlocked();
                    DrawConfigMenu(virtualW, virtualH);
                    _lastModOverlayDrawnFrame = Time.frameCount;
                    return true;
                }
                if (_showDogTagArchive)
                {
                    EnsureOverlayCursorUnlocked();
                    VeteranAndTacticsPatches.DrawDogTagArchiveWindow(
                        virtualW,
                        virtualH,
                        onClose: () =>
                        {
                            _showDogTagArchive = false;
                            _lastModOverlayClosedFrame = Time.frameCount;
                        },
                        onOpenConfigMenu: () =>
                        {
                            _showDogTagArchive = false;
                            _showConfigMenu = true;
                            MarkModOverlayOpened();
                        });
                    _lastModOverlayDrawnFrame = Time.frameCount;
                    return true;
                }
                if (_showMapPicker && AiCore.IsUnityAlive(BattleManager.instance))
                {
                    EnsureOverlayCursorUnlocked();
                    DrawMapPickerWindow(virtualW, virtualH);
                    _lastModOverlayDrawnFrame = Time.frameCount;
                    return true;
                }
                return false;
            }

            public static void Postfix()
            {
                _lastBattleOnGuiFrame = AiCore.FastFrameCount;
                long guiProfStart = HitchProfiler.BeginModScope(true);
                bool matrixSaved = false;
                Matrix4x4 oldGuiMatrix = default;
                try
                {
                    Event curEv = Event.current;
                    bool menuOpen = _showConfigMenu || _showDogTagArchive || _showMapPicker || _showFieldGuideModal;
                    if (!menuOpen)
                    {
                        if (curEv == null)
                            return;
                        EventType evType = curEv.type;
                        if (evType == EventType.KeyDown)
                        {
                            TryPollOnGuiKeyDownEvent(curEv, inBattle: true);
                            return;
                        }
                        if (evType != EventType.Repaint)
                            return;
                    }
                    else
                    {
                        TryPollOnGuiKeyDownEvent(curEv, inBattle: true);
                    }

                    if (!menuOpen && ModCompat.IsDeathScreenEffectActive())
                        return;

                    bool isRepaint = curEv != null && curEv.type == EventType.Repaint;
                    float uNow = AiCore.FastUnscaledTime;
                    bool modOn = AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod);
                    bool hasToast = uNow < _toastExpireTime && !string.IsNullOrEmpty(_toastMessage);
                    bool hasDeathBanner = modOn &&
                                          AiCore.IsHotEnabled(AiCore.HotFlag.EnableDeathScreenAttribution) &&
                                          uNow < VeteranAndTacticsPatches.ActiveDeathAttributionExpireTime &&
                                          !string.IsNullOrEmpty(VeteranAndTacticsPatches.ActiveDeathAttributionText);
                    bool hasSpecHud = VeteranAndTacticsPatches.HasActiveSpectatorImGuiOverlay;
                    bool hasPerfOverlay = HitchProfiler.PerfOverlayActive;
                    bool hasHqMap = !menuOpen &&
                                    modOn &&
                                    AiCore.IsHotEnabled(AiCore.HotFlag.EnableRadioMapHqOverlay) &&
                                    (MiniMapGUI.MiniMapOpened ||
                                     ModCompat.IsImmersiveHudMapOpen() ||
                                     Corvostudio.GUI.RadioMenu.IsOpen());

                    if (!menuOpen && !hasToast && !hasDeathBanner && !hasSpecHud && !hasPerfOverlay && !hasHqMap)
                    {
                        VeteranAndTacticsPatches.DrawInWorldSquadMemberNames();
                        return;
                    }

                    // Draw 3D in-world squad member overhead names BEFORE applying the 1080p virtual UI matrix
                    // because GuiExtension.OutlinedLabel uses raw Screen.width / Screen.height pixel coordinates
                    // matching PlayerController.OnGUI (0x1807CBD20).
                    if (isRepaint)
                    {
                        try
                        {
                            VeteranAndTacticsPatches.DrawInWorldSquadMemberNames();
                            VeteranAndTacticsPatches.DrawSpectatorCommandNetWorldOverlay();
                        }
                        catch (Exception worldEx)
                        {
                            AiCore.ReportPatchException("BM.OnGUI.World", worldEx);
                        }
                    }

                    oldGuiMatrix = GUI.matrix;
                    matrixSaved = true;
                    float uiScale = GetEffectiveImGuiScale(out float virtualW, out float virtualH);
                    if (AiCore.Abs(uiScale - 1.0f) > 0.001f)
                    {
                        GUI.matrix = Matrix4x4.TRS(AiCore.VecZero, AiCore.QuatIdentity, AiCore.Vec3(uiScale, uiScale, 1f));
                    }

                    float toastBottomY = 0f;
                    if (hasToast)
                    {
                        try
                        {
                            toastBottomY = DrawToastBox(virtualW);
                        }
                        catch (Exception toastEx)
                        {
                            AiCore.ReportPatchException("BM.OnGUI.Toast", toastEx);
                        }
                    }

                    // Render Death Screen Kill Attribution fallback banner (if native DeathPanel is hidden)
                    if (modOn &&
                        VisionConfig.EnableDeathScreenAttribution.Value &&
                        uNow < VeteranAndTacticsPatches.ActiveDeathAttributionExpireTime &&
                        !string.IsNullOrEmpty(VeteranAndTacticsPatches.ActiveDeathAttributionText))
                    {
                        try
                        {
                            Soldier cur = Soldier.CurrentControlledSoldierOrNull();
                            bool respawnedIntoNewSoldier = AiCore.IsUnityAlive(cur) &&
                                                           AiCore.IsAliveFast(cur) &&
                                                           cur.Pointer != VeteranAndTacticsPatches.ActiveDeathAttributionVictimPtr;

                            if (respawnedIntoNewSoldier && uNow > VeteranAndTacticsPatches.ActiveDeathAttributionStartTime + 4.2f)
                            {
                                VeteranAndTacticsPatches.ActiveDeathAttributionExpireTime = 0f;
                            }
                            else
                            {
                                float boxW = AiCore.Min(virtualW - 40f, 920f);
                                float boxH = 58f;
                                float boxX = (virtualW - boxW) * 0.5f;
                                float boxY = virtualH * 0.78f;

                                GUI.color = new Color(0.04f, 0.04f, 0.05f, 0.90f);
                                GUI.Box(new Rect(boxX, boxY, boxW, boxH), "");
                                GUI.Box(new Rect(boxX + 2f, boxY + 2f, boxW - 4f, boxH - 4f), "");

                                GUIStyle labelStyle = GUI.skin != null ? GUI.skin.label : null;
                                int oldFontSize = 0;
                                TextAnchor oldAlign = TextAnchor.UpperLeft;
                                FontStyle oldFontStyle = FontStyle.Normal;
                                bool oldWordWrap = false;

                                if (labelStyle != null)
                                {
                                    oldFontSize = labelStyle.fontSize;
                                    oldAlign = labelStyle.alignment;
                                    oldFontStyle = labelStyle.fontStyle;
                                    oldWordWrap = labelStyle.wordWrap;

                                    labelStyle.fontSize = 19;
                                    labelStyle.alignment = TextAnchor.MiddleCenter;
                                    labelStyle.fontStyle = FontStyle.Bold;
                                    labelStyle.wordWrap = true;
                                }

                                Rect textRect = new Rect(boxX + 16f, boxY + 4f, boxW - 32f, boxH - 8f);
                                Rect shadowRect = new Rect(textRect.x + 1.5f, textRect.y + 1.5f, textRect.width, textRect.height);

                                GUI.color = new Color(0f, 0f, 0f, 0.92f);
                                GUI.Label(shadowRect, VeteranAndTacticsPatches.ActiveDeathAttributionText);

                                if (VeteranAndTacticsPatches.ActiveDeathAttributionIsFF)
                                    GUI.color = new Color(1.0f, 0.36f, 0.36f, 1.0f);
                                else if (VeteranAndTacticsPatches.ActiveDeathAttributionIsSelf)
                                    GUI.color = new Color(1.0f, 0.74f, 0.30f, 1.0f);
                                else
                                    GUI.color = new Color(0.96f, 0.93f, 0.85f, 1.0f);

                                GUI.Label(textRect, VeteranAndTacticsPatches.ActiveDeathAttributionText);

                                if (labelStyle != null)
                                {
                                    labelStyle.fontSize = oldFontSize;
                                    labelStyle.alignment = oldAlign;
                                    labelStyle.fontStyle = oldFontStyle;
                                    labelStyle.wordWrap = oldWordWrap;
                                }

                                GUI.color = _colorWhite;
                            }
                        }
                        catch (Exception deathEx)
                        {
                            AiCore.ReportPatchException("BM.OnGUI.DeathAttr", deathEx);
                            GUI.color = _colorWhite;
                        }
                    }

                    if (hasHqMap && isRepaint)
                    {
                        try
                        {
                            VeteranAndTacticsPatches.DrawRadioMapHqOverlay(virtualW, virtualH);
                        }
                        catch (Exception hqEx)
                        {
                            AiCore.ReportPatchException("BM.OnGUI.HqMap", hqEx);
                            GUI.color = _colorWhite;
                        }
                    }

                    if (!DrawActiveMenuOverlay(virtualW, virtualH))
                    {
                        VeteranAndTacticsPatches.DrawSpectatorBotInspectorGui(virtualW, virtualH, toastBottomY);
                    }
                    DrawPerformanceOverlayPill(virtualW);
                    DrawDisguiseStatusPill(virtualW);
                    DrawBehaviorTelemetryBadge(virtualW);
                    DrawBugReportRecordingBadge(virtualW);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("BM.OnGUI", ex);
                }
                finally
                {
                    if (matrixSaved)
                        GUI.matrix = oldGuiMatrix;
                    HitchProfiler.EndModScope(HitchBucket.OnGUI, guiProfStart);
                }
            }

            private static void DrawPerformanceOverlayPill(float virtualW)
            {
                if (!HitchProfiler.TryGetPerfOverlaySnapshot(out string line1, out string line2, out bool modEnabled, out double avgModMs))
                    return;

                float pillW = AiCore.Min(virtualW - 40f, 560f);
                float pillH = 44f;
                float pillX = virtualW - pillW - 14f;
                float pillY = 12f;

                GUI.color = new Color(0.03f, 0.04f, 0.06f, 0.88f);
                GUI.Box(new Rect(pillX, pillY, pillW, pillH), "");

                Color accentColor;
                if (!modEnabled)
                    accentColor = new Color(0.38f, 0.78f, 0.98f, 0.95f);
                else if (avgModMs < 1.5)
                    accentColor = new Color(0.30f, 0.92f, 0.48f, 0.95f);
                else if (avgModMs < 3.5)
                    accentColor = new Color(1.0f, 0.78f, 0.25f, 0.95f);
                else
                    accentColor = new Color(0.98f, 0.36f, 0.36f, 0.95f);

                GUI.color = accentColor;
                Texture2D whiteTex = _cachedWhiteTex;
                if (!AiCore.IsUnityAlive(whiteTex))
                {
                    whiteTex = Texture2D.whiteTexture;
                    _cachedWhiteTex = whiteTex;
                }
                GUI.DrawTexture(new Rect(pillX + 2f, pillY + 2f, 4f, pillH - 4f), whiteTex);

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                int oldSize = 0;
                FontStyle oldStyle = FontStyle.Normal;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                bool oldWrap = false;
                if (lbl != null)
                {
                    oldSize = lbl.fontSize;
                    oldStyle = lbl.fontStyle;
                    oldAlign = lbl.alignment;
                    oldWrap = lbl.wordWrap;
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.wordWrap = false;
                    lbl.fontSize = 13;
                    lbl.fontStyle = FontStyle.Bold;
                }

                GUI.color = modEnabled
                    ? new Color(0.98f, 0.92f, 0.56f, 1.0f)
                    : new Color(0.62f, 0.88f, 1.0f, 1.0f);
                GUI.Label(new Rect(pillX + 12f, pillY + 3f, pillW - 18f, 19f), line1);

                if (lbl != null)
                {
                    lbl.fontSize = 12;
                    lbl.fontStyle = FontStyle.Normal;
                }

                GUI.color = new Color(0.86f, 0.91f, 0.96f, 1.0f);
                GUI.Label(new Rect(pillX + 12f, pillY + 22f, pillW - 18f, 18f), line2);

                if (lbl != null)
                {
                    lbl.fontSize = oldSize;
                    lbl.fontStyle = oldStyle;
                    lbl.alignment = oldAlign;
                    lbl.wordWrap = oldWrap;
                }
                GUI.color = _colorWhite;
            }

            private static void DrawDisguiseStatusPill(float virtualW)
            {
                if (!VisionConfig.EnableMod.Value ||
                    VisionConfig.EnableEnemyUniformDisguise == null ||
                    !VisionConfig.EnableEnemyUniformDisguise.Value)
                {
                    return;
                }

                if (!AiCore.TryGetLocalPlayerDisguiseHudStatus(out bool isBlown, out float clearCountdown))
                    return;

                float pillW = AiCore.Min(virtualW - 40f, 490f);
                float pillH = 26f;
                float pillX = virtualW - pillW - 14f;
                float pillY = HitchProfiler.PerfOverlayActive ? 62f : 12f;

                GUI.color = new Color(0.04f, 0.045f, 0.06f, 0.90f);
                GUI.Box(new Rect(pillX, pillY, pillW, pillH), "");

                Texture2D whiteTex = _cachedWhiteTex;
                if (!AiCore.IsUnityAlive(whiteTex))
                {
                    whiteTex = Texture2D.whiteTexture;
                    _cachedWhiteTex = whiteTex;
                }

                Color accent = isBlown
                    ? new Color(0.98f, 0.32f, 0.28f, 0.96f)
                    : new Color(0.98f, 0.78f, 0.25f, 0.96f);
                GUI.color = accent;
                GUI.DrawTexture(new Rect(pillX + 2f, pillY + 2f, 4f, pillH - 4f), whiteTex);

                string text = isBlown
                    ? (clearCountdown >= 0f
                        ? $"DISGUISE BLOWN  •  Allies & Enemies Hostile (Reset in {clearCountdown:F0}s)"
                        : "DISGUISE BLOWN  •  Allies & Enemies Hostile (>35m clear 20s to reset)")
                    : "ENEMY UNIFORM DISGUISE  •  Enemies ignore you | Non-squad friendlies shoot!";

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                int oldSize = 0;
                FontStyle oldStyle = FontStyle.Normal;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                bool oldWrap = false;
                if (lbl != null)
                {
                    oldSize = lbl.fontSize;
                    oldStyle = lbl.fontStyle;
                    oldAlign = lbl.alignment;
                    oldWrap = lbl.wordWrap;
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.wordWrap = false;
                    lbl.fontSize = 12;
                    lbl.fontStyle = FontStyle.Bold;
                }

                GUI.color = isBlown
                    ? new Color(1.0f, 0.56f, 0.52f, 1.0f)
                    : new Color(1.0f, 0.88f, 0.45f, 1.0f);
                GUI.Label(new Rect(pillX + 12f, pillY + 2f, pillW - 18f, pillH - 4f), text);

                if (lbl != null)
                {
                    lbl.fontSize = oldSize;
                    lbl.fontStyle = oldStyle;
                    lbl.alignment = oldAlign;
                    lbl.wordWrap = oldWrap;
                }
                GUI.color = Color.white;
            }

            private static int _abBadgeLastKey = -1;
            private static string _abBadgeCachedText = string.Empty;

            private static void DrawBehaviorTelemetryBadge(float virtualW)
            {
                if (VeteranAndTacticsPatches.ActiveSpectatorHudMode == VeteranAndTacticsPatches.SpectatorTacticalHudMode.CleanCinema)
                    return;

                if (!BehaviorTelemetry.TryGetHudBadgeSnapshot(
                    out bool isBh,
                    out float elapsedSec,
                    out bool cleanStart,
                    out int bombs,
                    out int tankShots,
                    out int atSwaps,
                    out int seed))
                {
                    return;
                }

                int totalSec = Mathf.Max(0, Mathf.FloorToInt(elapsedSec));
                int cacheKey = ((isBh ? 1 : 0) << 30) | ((cleanStart ? 1 : 0) << 29) ^ (totalSec * 31) ^ (bombs * 97) ^ (tankShots * 193) ^ (atSwaps * 389) ^ (seed * 733);
                if (cacheKey != _abBadgeLastKey || string.IsNullOrEmpty(_abBadgeCachedText))
                {
                    _abBadgeLastKey = cacheKey;
                    int mins = totalSec / 60;
                    int secs = totalSec % 60;
                    string modeTag = isBh ? $"BH {Plugin.DisplayVersion}" : "VANILLA";
                    string midTag = cleanStart ? string.Empty : " [MID]";
                    string seedTag = seed > 0 ? $" | S:{seed}" : string.Empty;
                    _abBadgeCachedText = $"AB REC | {modeTag}{midTag} | {mins:00}:{secs:00} | B:{bombs}  T:{tankShots}  ATsw:{atSwaps}{seedTag}";
                }

                float pillW = Mathf.Min(430f, virtualW - 28f);
                float pillH = 26f;
                float pillX = virtualW - pillW - 14f;
                float pillY = HitchProfiler.PerfOverlayActive ? 62f : 12f;

                GUI.color = new Color(0.06f, 0.08f, 0.12f, 0.84f);
                Texture2D whiteTex = _cachedWhiteTex ?? Texture2D.whiteTexture;
                GUI.DrawTexture(new Rect(pillX, pillY, pillW, pillH), whiteTex);

                GUI.color = isBh ? new Color(0.32f, 0.78f, 1.0f, 0.90f) : new Color(0.96f, 0.76f, 0.28f, 0.90f);
                GUI.DrawTexture(new Rect(pillX, pillY, 4f, pillH), whiteTex);

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                int oldSize = 0;
                FontStyle oldStyle = FontStyle.Normal;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                bool oldWrap = false;
                if (lbl != null)
                {
                    oldSize = lbl.fontSize;
                    oldStyle = lbl.fontStyle;
                    oldAlign = lbl.alignment;
                    oldWrap = lbl.wordWrap;
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.wordWrap = false;
                    lbl.fontSize = 12;
                    lbl.fontStyle = FontStyle.Bold;
                }

                GUI.color = isBh ? new Color(0.84f, 0.95f, 1.0f, 1.0f) : new Color(1.0f, 0.92f, 0.68f, 1.0f);
                GUI.Label(new Rect(pillX + 10f, pillY + 1f, pillW - 14f, pillH - 2f), _abBadgeCachedText);

                if (lbl != null)
                {
                    lbl.fontSize = oldSize;
                    lbl.fontStyle = oldStyle;
                    lbl.alignment = oldAlign;
                    lbl.wordWrap = oldWrap;
                }
                GUI.color = Color.white;
            }

            private static int _bugRecLastSec = -1;
            private static string _bugRecCachedText = string.Empty;

            private static void DrawBugReportRecordingBadge(float virtualW)
            {
                if (!BugReportDumper.IsRecording ||
                    VeteranAndTacticsPatches.ActiveSpectatorHudMode == VeteranAndTacticsPatches.SpectatorTacticalHudMode.CleanCinema)
                {
                    return;
                }

                int remSec = Mathf.Max(0, Mathf.CeilToInt(BugReportDumper.RemainingSeconds));
                if (remSec != _bugRecLastSec || string.IsNullOrEmpty(_bugRecCachedText))
                {
                    _bugRecLastSec = remSec;
                    int mins = remSec / 60;
                    int secs = remSec % 60;
                    KeyCode cfgKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
                    _bugRecCachedText = $"BUG REC | {mins:00}:{secs:00} left ({FormatKeyLabel(cfgKey)} to Stop)";
                }

                float pillW = Mathf.Min(310f, virtualW - 28f);
                float pillH = 26f;
                float pillX = virtualW - pillW - 14f;
                float pillY = 12f;
                if (HitchProfiler.PerfOverlayActive) pillY += 50f;
                if (BehaviorTelemetry.TryGetHudBadgeSnapshot(out _, out _, out _, out _, out _, out _, out _)) pillY += 32f;

                GUI.color = new Color(0.08f, 0.06f, 0.04f, 0.88f);
                Texture2D whiteTex = _cachedWhiteTex ?? Texture2D.whiteTexture;
                GUI.DrawTexture(new Rect(pillX, pillY, pillW, pillH), whiteTex);
                GUI.color = new Color(1.0f, 0.72f, 0.22f, 0.96f);
                GUI.DrawTexture(new Rect(pillX, pillY, 4f, pillH), whiteTex);

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                int oldSize = 0;
                FontStyle oldStyle = FontStyle.Normal;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                bool oldWrap = false;
                if (lbl != null)
                {
                    oldSize = lbl.fontSize;
                    oldStyle = lbl.fontStyle;
                    oldAlign = lbl.alignment;
                    oldWrap = lbl.wordWrap;
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.wordWrap = false;
                    lbl.fontSize = 12;
                    lbl.fontStyle = FontStyle.Bold;
                }

                GUI.color = new Color(1.0f, 0.88f, 0.56f, 1.0f);
                GUI.Label(new Rect(pillX + 10f, pillY + 1f, pillW - 14f, pillH - 2f), _bugRecCachedText);

                if (lbl != null)
                {
                    lbl.fontSize = oldSize;
                    lbl.fontStyle = oldStyle;
                    lbl.alignment = oldAlign;
                    lbl.wordWrap = oldWrap;
                }
                GUI.color = Color.white;
            }

            private static KeyCode _cachedCfgHeaderKey = (KeyCode)(-999);
            private static string _cachedConfigHeaderTitle =
                $"Easy Red 2: Battle Hardened v{Plugin.DisplayVersion}  |  Feature Menu (F6)";
            private static string _cachedCloseBtnText = "Close Menu (F6)";
            private static KeyCode _cachedDtBtnKey = (KeyCode)(-999);
            private static string _cachedDtBtnText = "Dogtag Archive (F7)";
            private static KeyCode _cachedMpBtnKey = (KeyCode)(-999);
            private static string _cachedMpBtnText = "Open Map Picker (F5)";
            private static readonly string[] _configTabNames =
            {
                "1. H.A.R.M. & Tactics",
                "2. Vanilla Fixes",
                "3. Vision & Realism",
                "4. Vets & Roles",
                "5. Optimizations & QoL"
            };
            private static int _cachedUiScalePct = -1;
            private static int _cachedEffScaleX100 = -1;
            private static string _cachedUiScaleHeaderText = "=== 4K / High-DPI UI Scale: 100% (1.00x) ===";
            private static ConfigEntry<bool> _cachedDescriptorBindMarker;
            private static FeatureDescriptor[][] _cachedSectionRows;
            private static ConfigEntry<bool>[][] _cachedSectionBundles;
            private static int _cachedDynHotkeyMask = -1;
            private static KeyCode _cachedDynDogTagKey = (KeyCode)(-999);
            private static string _cachedPerfOverlayLabel = "Live Performance & Mod CPU Overlay (F8 A/B)";
            private static string _cachedMasterModLabel = "Master Mod Toggle (F8)";
            private static string _cachedDogTagArchiveLabel = "Dogtag Collection Archive (F7)";
            private static string _cachedDebugHotkeysLabel = "Debug Hotkeys (F8 Mod / F9 Reload / F10 Stats)";
            private static int _cachedDeathCapTenths = -1;
            private static string _cachedDeathCapLabel = "[SET] Death Screen Max Wait: 3.0s [Click to Cycle]";
            private static int _cachedBehaviorSeedVal = -1;
            private static string _cachedBehaviorSeedLabel = "[SET] A/B Telemetry Seed: Random (0) [Click to Cycle]";
            private static string _cachedT5ConflictRaw = string.Empty;
            private static GUIContent _cachedT5ConflictContent;
            private static readonly Dictionary<string, string> _toggleOnLabelCache = new Dictionary<string, string>(96, StringComparer.Ordinal);
            private static readonly Dictionary<string, string> _toggleOffLabelCache = new Dictionary<string, string>(96, StringComparer.Ordinal);
            private static readonly Dictionary<ConfigEntry<bool>, string> _toggleYieldedLabelCache = new Dictionary<ConfigEntry<bool>, string>(32);
            private static readonly Dictionary<ConfigEntry<bool>, string> _toggleOverrideLabelCache = new Dictionary<ConfigEntry<bool>, string>(32);

            private static void DrawFieldGuideWindow(float virtualW, float virtualH)
            {
                float panelW = Mathf.Min(virtualW - 60f, 800f);
                float panelH = Mathf.Min(virtualH - 40f, 616f);
                float panelX = (virtualW - panelW) * 0.5f;
                float panelY = (virtualH - panelH) * 0.5f;

                Texture2D whiteTex = _cachedWhiteTex;
                if (!AiCore.IsUnityAlive(whiteTex))
                {
                    whiteTex = Texture2D.whiteTexture;
                    _cachedWhiteTex = whiteTex;
                }
                GUI.color = new Color(0.03f, 0.04f, 0.055f, 0.94f);
                GUI.DrawTexture(new Rect(panelX, panelY, panelW, panelH), whiteTex);
                GUI.color = new Color(0.02f, 0.03f, 0.045f, 0.96f);
                GUI.Box(new Rect(panelX, panelY, panelW, panelH), "");
                GUI.color = new Color(0.98f, 0.82f, 0.34f, 0.95f);
                GUI.DrawTexture(new Rect(panelX + 2f, panelY + 2f, panelW - 4f, 3f), whiteTex);

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                int oldSize = 0;
                FontStyle oldStyle = FontStyle.Normal;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                bool oldWrap = false;
                if (lbl != null)
                {
                    oldSize = lbl.fontSize;
                    oldStyle = lbl.fontStyle;
                    oldAlign = lbl.alignment;
                    oldWrap = lbl.wordWrap;
                    lbl.wordWrap = true;
                }

                try
                {
                    if (lbl != null)
                    {
                        lbl.fontSize = 17;
                        lbl.fontStyle = FontStyle.Bold;
                        lbl.alignment = TextAnchor.MiddleLeft;
                    }
                    GUI.color = new Color(1.0f, 0.88f, 0.38f, 1.0f);
                    GUI.Label(new Rect(panelX + 20f, panelY + 12f, panelW - 76f, 26f),
                        $"Easy Red 2: Battle Hardened v{Plugin.PluginVersion}  |  Welcome & Field Guide");

                    GUI.color = new Color(0.95f, 0.45f, 0.45f, 1.0f);
                    if (GUI.Button(new Rect(panelX + panelW - 44f, panelY + 12f, 28f, 24f), "X"))
                    {
                        DismissFieldGuideModal();
                        return;
                    }

                    // Personal Thank-You Card from Sudra
                    float noteY = panelY + 44f;
                    float noteH = 90f;
                    GUI.color = new Color(0.14f, 0.11f, 0.04f, 0.92f);
                    GUI.Box(new Rect(panelX + 18f, noteY, panelW - 36f, noteH), "");
                    GUI.color = new Color(0.98f, 0.82f, 0.34f, 0.95f);
                    GUI.DrawTexture(new Rect(panelX + 20f, noteY + 2f, 4f, noteH - 4f), whiteTex);

                    if (lbl != null)
                    {
                        lbl.fontSize = 13;
                        lbl.fontStyle = FontStyle.Bold;
                        lbl.alignment = TextAnchor.UpperLeft;
                    }
                    GUI.color = new Color(1.0f, 0.90f, 0.48f, 1.0f);
                    GUI.Label(new Rect(panelX + 32f, noteY + 6f, panelW - 60f, 20f), "A Personal Thank You:");

                    if (lbl != null)
                    {
                        lbl.fontSize = 12;
                        lbl.fontStyle = FontStyle.Normal;
                    }
                    GUI.color = new Color(0.96f, 0.94f, 0.86f, 1.0f);
                    GUI.Label(new Rect(panelX + 32f, noteY + 26f, panelW - 60f, 58f),
                        "Thank you for downloading and playing Easy Red 2: Battle Hardened. Whether you're squadding up in Co-op, storming beaches, or sharing bug reports and historical ideas with us — your feedback directly shapes every update. See you on the line!\n— Sudra");

                    // Field Guide Pillars
                    float guideY = noteY + noteH + 8f;
                    float guideH = 196f;
                    GUI.color = new Color(0.05f, 0.07f, 0.10f, 0.88f);
                    GUI.Box(new Rect(panelX + 18f, guideY, panelW - 36f, guideH), "");

                    if (lbl != null)
                    {
                        lbl.fontSize = 13;
                        lbl.fontStyle = FontStyle.Bold;
                    }
                    GUI.color = new Color(0.55f, 0.92f, 1.0f, 1.0f);
                    GUI.Label(new Rect(panelX + 30f, guideY + 8f, panelW - 60f, 20f), "What Changes on the Battlefield:");

                    if (lbl != null)
                    {
                        lbl.fontSize = 12;
                        lbl.fontStyle = FontStyle.Normal;
                    }
                    float rowY = guideY + 32f;
                    float rowW = panelW - 60f;
                    GUI.color = new Color(0.90f, 0.94f, 0.98f, 1.0f);
                    GUI.Label(new Rect(panelX + 30f, rowY, rowW, 36f),
                        "\u2022 Tactical Infantry & Buildings: Bots hold settled cover longer, breach & clear rooms, occupy multi-floor buildings (Bunker-Down when shelled), yield friendly fire lines, and obey realistic sight/acoustic perception.");
                    rowY += 39f;
                    GUI.Label(new Rect(panelX + 30f, rowY, rowW, 36f),
                        "\u2022 21 Nation Doctrines & 9 Battle Atmospheres: Historical command styles (including Kuribayashi defense-in-depth on late-war Pacific maps, Order No. 227, Siege of Bastogne) with zero accuracy cheats.");
                    rowY += 39f;
                    GUI.Label(new Rect(panelX + 30f, rowY, rowW, 36f),
                        "\u2022 Radio-Gated HQ Net (M Map): While your squad has a live Radioman or vehicle radio, open the Tactical Map (M) to view Tier-3 HQ directives, flanking arrows, and squad roles.");
                    rowY += 39f;
                    GUI.Label(new Rect(panelX + 30f, rowY, rowW, 36f),
                        "\u2022 Co-op & Vanilla Parity: Host runs the tactical engine for unmodded vanilla / Steam Deck joiners, fixes [team] chat labels, and shows detailed remote PvP/Co-op kill attribution.");

                    // Interactive Hotkeys & Mod Conflicts Card
                    KeyCode cfgKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
                    KeyCode mpKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
                    KeyCode dtKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                    bool dbgOn = VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value;
                    string conflictSummary = ModCompat.BuildActiveHotkeyConflictsBanner(cfgKey, mpKey, dtKey, dbgOn);

                    float keysY = guideY + guideH + 8f;
                    float keysH = 168f;
                    GUI.color = string.IsNullOrEmpty(conflictSummary)
                        ? new Color(0.06f, 0.09f, 0.08f, 0.90f)
                        : new Color(0.13f, 0.10f, 0.04f, 0.92f);
                    GUI.Box(new Rect(panelX + 18f, keysY, panelW - 36f, keysH), "");
                    if (lbl != null)
                    {
                        lbl.fontSize = 13;
                        lbl.fontStyle = FontStyle.Bold;
                    }
                    GUI.color = new Color(0.55f, 0.98f, 0.68f, 1.0f);
                    GUI.Label(new Rect(panelX + 30f, keysY + 6f, panelW - 60f, 20f), "Hotkeys & Mod Conflicts (Click any key to rebind):");

                    if (lbl != null)
                    {
                        lbl.fontSize = 12;
                        lbl.fontStyle = FontStyle.Normal;
                    }
                    if (!string.IsNullOrEmpty(conflictSummary))
                    {
                        GUI.color = new Color(1.0f, 0.80f, 0.34f, 1.0f);
                        GUI.Label(new Rect(panelX + 30f, keysY + 26f, panelW - 60f, 20f),
                            $"Shared keys detected: {conflictSummary}  (F8/F9/F10 conflicts auto-require Ctrl+)");
                    }
                    else
                    {
                        GUI.color = new Color(0.64f, 0.95f, 0.72f, 1.0f);
                        GUI.Label(new Rect(panelX + 30f, keysY + 26f, panelW - 60f, 20f),
                            "No hotkey conflicts detected with installed mods. (All keys stay rebindable here or in Tab 5.)");
                    }

                    string dbgModSummary = dbgOn
                        ? $"Toggle ON/OFF: {FormatDebugHotkeyLabel(KeyCode.F8)} | Reload: {FormatDebugHotkeyLabel(KeyCode.F9)} | Perf HUD: {FormatDebugHotkeyLabel(KeyCode.F10)}"
                        : "Debug Hotkeys: OFF (no F8/F9/F10 binds active)";
                    GUI.color = new Color(0.88f, 0.95f, 0.90f, 1.0f);
                    GUI.Label(new Rect(panelX + 30f, keysY + 46f, panelW - 60f, 20f),
                        $"Menu: {FormatKeyLabel(cfgKey)} (Shift+{FormatKeyLabel(cfgKey)}: Guide) | Map: {FormatKeyLabel(mpKey)} | Dogtags: {FormatKeyLabel(dtKey)} | {dbgModSummary}");

                    float kx = panelX + 30f;
                    float ky = keysY + 70f;
                    float kBtnW = (panelW - 60f - 24f) / 4f;
                    DrawQuickRebindButton(kx, ky, kBtnW, 25f, "Menu", cfgKey, HotkeyRebindTarget.ConfigMenu);
                    DrawQuickRebindButton(kx + (kBtnW + 8f), ky, kBtnW, 25f, "Map", mpKey, HotkeyRebindTarget.MapPicker);
                    DrawQuickRebindButton(kx + (kBtnW + 8f) * 2f, ky, kBtnW, 25f, "Dogtags", dtKey, HotkeyRebindTarget.DogTagArchive);

                    GUI.color = dbgOn ? new Color(0.55f, 0.96f, 0.65f, 1.0f) : new Color(0.82f, 0.86f, 0.92f, 0.92f);
                    if (GUI.Button(new Rect(kx + (kBtnW + 8f) * 3f, ky, kBtnW, 25f), dbgOn ? "Debug Keys: ON" : "Debug Keys: OFF") &&
                        VisionConfig.EnableDebugHotkeys != null)
                    {
                        VisionConfig.EnableDebugHotkeys.Value = !dbgOn;
                        try { Plugin.Instance.Config.Save(); } catch { }
                    }

                    float ky2 = keysY + 100f;
                    GUI.color = new Color(0.95f, 0.78f, 0.45f, 0.96f);
                    if (GUI.Button(new Rect(kx, ky2, kBtnW, 24f), "Clear Map Key") && VisionConfig.MapPickerHotkey != null)
                    {
                        _rebindingTarget = HotkeyRebindTarget.None;
                        VisionConfig.MapPickerHotkey.Value = KeyCode.None;
                        try { Plugin.Instance.Config.Save(); } catch { }
                    }
                    if (GUI.Button(new Rect(kx + (kBtnW + 8f), ky2, kBtnW, 24f), "Clear Dogtags Key") && VisionConfig.DogTagArchiveHotkey != null)
                    {
                        _rebindingTarget = HotkeyRebindTarget.None;
                        VisionConfig.DogTagArchiveHotkey.Value = KeyCode.None;
                        try { Plugin.Instance.Config.Save(); } catch { }
                    }
                    GUI.color = new Color(0.58f, 0.90f, 1.0f, 1.0f);
                    if (GUI.Button(new Rect(kx + (kBtnW + 8f) * 2f, ky2, kBtnW, 24f), "Single-Hotkey Mode"))
                    {
                        ApplySingleHotkeyMode();
                    }
                    GUI.color = new Color(0.84f, 0.88f, 0.94f, 0.96f);
                    if (GUI.Button(new Rect(kx + (kBtnW + 8f) * 3f, ky2, kBtnW, 24f), "Reset Defaults"))
                    {
                        ResetHotkeysToDefaults();
                    }

                    GUI.color = new Color(0.76f, 0.84f, 0.90f, 0.95f);
                    GUI.Label(new Rect(panelX + 30f, keysY + 130f, panelW - 60f, 34f),
                        _rebindingTarget != HotkeyRebindTarget.None
                            ? "Listening... Press any new key to bind (Esc cancels). Modifier-only keys are ignored."
                            : "Single-Hotkey Mode keeps only the Feature Menu key bound; Map Picker, Dogtags & Mod ON/OFF stay 1 click inside the menu.");

                    // Footer note & buttons
                    float footerY = panelY + panelH - 76f;
                    GUI.color = new Color(0.76f, 0.80f, 0.86f, 1.0f);
                    GUI.Label(new Rect(panelX + 20f, footerY, panelW - 40f, 20f),
                        $"Displays once per update. Reopen anytime with Shift+{FormatKeyLabel(cfgKey)} or {FormatKeyLabel(cfgKey)} -> Field Guide.");

                    float btnY = panelY + panelH - 48f;
                    GUI.color = new Color(0.58f, 0.90f, 1.0f, 1.0f);
                    if (GUI.Button(new Rect(panelX + 20f, btnY, 250f, 32f), $"Open Feature Menu ({FormatKeyLabel(cfgKey)})"))
                    {
                        DismissFieldGuideModal(openConfigAfter: true);
                        return;
                    }

                    GUI.color = new Color(0.55f, 0.96f, 0.65f, 1.0f);
                    if (GUI.Button(new Rect(panelX + panelW - 270f, btnY, 250f, 32f), "Dismiss & Deploy (Esc)"))
                    {
                        DismissFieldGuideModal();
                        return;
                    }
                }
                finally
                {
                    if (lbl != null)
                    {
                        lbl.fontSize = oldSize;
                        lbl.fontStyle = oldStyle;
                        lbl.alignment = oldAlign;
                        lbl.wordWrap = oldWrap;
                    }
                    GUI.color = Color.white;
                }
            }

            private static void DrawQuickRebindButton(float x, float y, float w, float h, string label, KeyCode curKey, HotkeyRebindTarget target)
            {
                bool active = _rebindingTarget == target;
                GUI.color = active ? new Color(1.0f, 0.84f, 0.30f, 1.0f) : new Color(0.84f, 0.92f, 1.0f, 1.0f);
                string txt = active ? $"{label}: [Press Key...]" : $"{label}: {FormatKeyLabel(curKey)}";
                if (GUI.Button(new Rect(x, y, w, h), txt))
                {
                    _rebindingTarget = active ? HotkeyRebindTarget.None : target;
                }
            }

            private static void DrawHotkeyRebindRow(
                float x,
                ref float y,
                float w,
                string label,
                KeyCode curKey,
                HotkeyRebindTarget target,
                ConfigEntry<KeyCode> clearEntry)
            {
                bool active = _rebindingTarget == target;
                bool hasConflict = ModCompat.TryGetHotkeyConflictOwners(curKey, out string owners);
                GUI.color = active
                    ? new Color(1.0f, 0.84f, 0.30f, 1.0f)
                    : (hasConflict ? new Color(1.0f, 0.74f, 0.36f, 1.0f) : new Color(0.86f, 0.92f, 0.98f, 1.0f));
                string conflictTag = hasConflict ? $" [Shared: {owners}]" : "";
                GUI.Label(new Rect(x, y + 1f, w - 166f, 20f), $"{label}: {FormatKeyLabel(curKey)}{conflictTag}");

                float btnW = clearEntry != null ? 104f : 160f;
                GUI.color = active ? new Color(1.0f, 0.84f, 0.30f, 1.0f) : new Color(0.68f, 0.90f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(x + w - 162f, y, btnW, 20f), active ? "Press a key..." : "Rebind"))
                {
                    _rebindingTarget = active ? HotkeyRebindTarget.None : target;
                }

                if (clearEntry != null)
                {
                    GUI.color = new Color(0.95f, 0.68f, 0.45f, 0.95f);
                    if (GUI.Button(new Rect(x + w - 54f, y, 54f, 20f), "Clear"))
                    {
                        _rebindingTarget = HotkeyRebindTarget.None;
                        clearEntry.Value = KeyCode.None;
                        try { Plugin.Instance.Config.Save(); } catch { }
                    }
                }
                y += 22f;
            }

            private static float MeasureTab4ConflictHeight(string t5Conflict, float colW, GUIStyle lblStyle)
            {
                if (string.IsNullOrEmpty(t5Conflict))
                    return 0f;

                if (!string.Equals(_cachedT5ConflictRaw, t5Conflict, StringComparison.Ordinal) || _cachedT5ConflictContent == null)
                {
                    _cachedT5ConflictRaw = t5Conflict;
                    _cachedT5ConflictContent = new GUIContent($"Shared: {t5Conflict}");
                }

                if (lblStyle == null)
                    return Mathf.Max(18f, ((_cachedT5ConflictContent.text.Length + 59) / 60) * 16f + 4f);

                int oldSize = lblStyle.fontSize;
                FontStyle oldStyle = lblStyle.fontStyle;
                TextAnchor oldAlign = lblStyle.alignment;
                bool oldWrap = lblStyle.wordWrap;
                try
                {
                    lblStyle.wordWrap = true;
                    lblStyle.fontSize = 11;
                    lblStyle.fontStyle = FontStyle.Normal;
                    lblStyle.alignment = TextAnchor.UpperLeft;
                    return Mathf.Max(18f, lblStyle.CalcHeight(_cachedT5ConflictContent, colW) + 2f);
                }
                finally
                {
                    lblStyle.wordWrap = oldWrap;
                    lblStyle.fontSize = oldSize;
                    lblStyle.fontStyle = oldStyle;
                    lblStyle.alignment = oldAlign;
                }
            }

            private static float ComputeConfigPanelHeight(bool showAdvanced, int tabIndex, float rowH, float headerTopOffset, float conflictH)
            {
                if (!showAdvanced)
                    return Mathf.Max(500f, headerTopOffset + 24f + 22f + 12f * rowH + 56f);

                float leftH = 0f;
                float rightH = 0f;
                FeatureSectionDescriptor[] sections = FeatureRegistry.Sections;
                for (int s = 0; s < sections.Length; s++)
                {
                    FeatureSectionDescriptor sec = sections[s];
                    if (sec.TabIndex != tabIndex)
                        continue;

                    FeatureDescriptor[] rows = _cachedSectionRows[sec.Id];
                    float secH = (sec.TopGap > 0f ? sec.TopGap : 0f) + 20f + rows.Length * rowH;
                    if (sec.RightColumn)
                        rightH += secH;
                    else
                        leftH += secH;
                }

                if (tabIndex == 4)
                {
                    leftH += 82f;
                    rightH += 168f + (conflictH > 0f ? conflictH + 4f : 0f);
                }

                return Mathf.Max(684f, headerTopOffset + Mathf.Max(leftH, rightH) + 48f);
            }

            private static void DrawConfigMenu(float virtualW, float virtualH)
            {
                BugReportDumper.Tick(AiCore.FastUnscaledTime);
                EnsureDescriptorUiCache();
                EnsureDynamicUiLabels();

                bool showAdvanced = VisionConfig.F6ShowAdvancedTabs != null && VisionConfig.F6ShowAdvancedTabs.Value;
                bool hasHealthWarn = !string.IsNullOrEmpty(Plugin.StartupHealthWarning);
                float warnBarOffset = hasHealthWarn ? 26f : 0f;
                float panelW = 1020f;
                float colW = 482f;
                float rowH = showAdvanced ? 23f : 26f;
                float headerTopOffset = (showAdvanced
                    ? (ModCompat.DetectedOtherModCount > 0 ? 126f : 102f)
                    : (ModCompat.DetectedOtherModCount > 0 ? 96f : 74f)) + warnBarOffset;

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                GUIStyle btn = GUI.skin != null ? GUI.skin.button : null;

                string t5Conflict = string.Empty;
                float conflictH = 0f;
                if (showAdvanced && _activeConfigTab == 4)
                {
                    KeyCode t5CfgKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
                    KeyCode t5MpKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
                    KeyCode tab5DtKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                    bool t5DbgOn = VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value;
                    t5Conflict = ModCompat.BuildActiveHotkeyConflictsBanner(t5CfgKey, t5MpKey, tab5DtKey, t5DbgOn);
                    conflictH = MeasureTab4ConflictHeight(t5Conflict, colW, lbl);
                }

                float panelH = ComputeConfigPanelHeight(showAdvanced, _activeConfigTab, rowH, headerTopOffset, conflictH);
                if (panelH > virtualH - 16f)
                {
                    rowH = showAdvanced ? 21f : 23f;
                    panelH = ComputeConfigPanelHeight(showAdvanced, _activeConfigTab, rowH, headerTopOffset, conflictH);
                    if (panelH > virtualH - 16f)
                    {
                        rowH = showAdvanced ? 19f : 21f;
                        panelH = Mathf.Min(virtualH - 16f, ComputeConfigPanelHeight(showAdvanced, _activeConfigTab, rowH, headerTopOffset, conflictH));
                    }
                }

                float panelX = (virtualW - panelW) * 0.5f;
                float panelY = Mathf.Max(8f, (virtualH - panelH) * 0.5f);

                int oldLblSize = 0;
                FontStyle oldLblStyle = FontStyle.Normal;
                TextAnchor oldLblAlign = TextAnchor.UpperLeft;
                bool oldLblWrap = false;
                if (lbl != null)
                {
                    oldLblSize = lbl.fontSize;
                    oldLblStyle = lbl.fontStyle;
                    oldLblAlign = lbl.alignment;
                    oldLblWrap = lbl.wordWrap;
                }

                int oldBtnSize = 0;
                FontStyle oldBtnStyle = FontStyle.Normal;
                TextAnchor oldBtnAlign = TextAnchor.UpperLeft;
                bool oldBtnWrap = false;
                if (btn != null)
                {
                    oldBtnSize = btn.fontSize;
                    oldBtnStyle = btn.fontStyle;
                    oldBtnAlign = btn.alignment;
                    oldBtnWrap = btn.wordWrap;
                }

                try
                {
                    if (lbl != null)
                    {
                        lbl.alignment = TextAnchor.MiddleLeft;
                        lbl.wordWrap = false;
                        lbl.fontSize = 12;
                        lbl.fontStyle = FontStyle.Normal;
                    }
                    if (btn != null)
                    {
                        btn.alignment = TextAnchor.MiddleCenter;
                        btn.wordWrap = false;
                        btn.fontSize = 12;
                        btn.fontStyle = FontStyle.Normal;
                    }

                    Texture2D whiteTex = _cachedWhiteTex;
                    if (!AiCore.IsUnityAlive(whiteTex))
                    {
                        whiteTex = Texture2D.whiteTexture;
                        _cachedWhiteTex = whiteTex;
                    }
                    GUI.color = new Color(0.05f, 0.06f, 0.09f, 0.92f);
                    GUI.DrawTexture(new Rect(panelX, panelY, panelW, panelH), whiteTex);
                    GUI.color = new Color(0.32f, 0.40f, 0.52f, 0.65f);
                    GUI.DrawTexture(new Rect(panelX, panelY, panelW, 1f), whiteTex);
                    GUI.DrawTexture(new Rect(panelX, panelY + panelH - 1f, panelW, 1f), whiteTex);
                    GUI.DrawTexture(new Rect(panelX, panelY, 1f, panelH), whiteTex);
                    GUI.DrawTexture(new Rect(panelX + panelW - 1f, panelY, 1f, panelH), whiteTex);

                    KeyCode cfgKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : UnityEngine.KeyCode.F6;
                    if (cfgKey != _cachedCfgHeaderKey)
                    {
                        _cachedCfgHeaderKey = cfgKey;
                        _cachedConfigHeaderTitle = $"Easy Red 2: Battle Hardened v{Plugin.DisplayVersion}  |  Feature Menu ({cfgKey})";
                        _cachedCloseBtnText = $"Close Menu ({cfgKey})";
                    }
                    GUI.color = new Color(1.0f, 0.88f, 0.35f, 1.0f);
                    if (lbl != null) lbl.fontStyle = FontStyle.Bold;
                    GUI.Label(new Rect(panelX + 20f, panelY + 10f, panelW - 550f, 22f), _cachedConfigHeaderTitle);
                    if (lbl != null) lbl.fontStyle = FontStyle.Normal;

                    GUI.color = new Color(0.98f, 0.84f, 0.42f, 1.0f);
                    if (GUI.Button(new Rect(panelX + panelW - 526f, panelY + 8f, 128f, 24f), "Field Guide"))
                    {
                        _showConfigMenu = false;
                        _showMapPicker = false;
                        _showDogTagArchive = false;
                        _showFieldGuideModal = true;
                        MarkModOverlayOpened();
                    }

                    KeyCode dtKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                    if (dtKey != _cachedDtBtnKey)
                    {
                        _cachedDtBtnKey = dtKey;
                        _cachedDtBtnText = $"Dogtag Archive ({dtKey})";
                    }
                    GUI.color = new Color(0.55f, 0.96f, 0.72f, 1.0f);
                    if (GUI.Button(new Rect(panelX + panelW - 392f, panelY + 8f, 184f, 24f), _cachedDtBtnText))
                    {
                        _showConfigMenu = false;
                        _showMapPicker = false;
                        _showDogTagArchive = true;
                        MarkModOverlayOpened();
                    }

                    KeyCode mpKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
                    if (mpKey != _cachedMpBtnKey)
                    {
                        _cachedMpBtnKey = mpKey;
                        _cachedMpBtnText = $"Open Map Picker ({mpKey})";
                    }
                    GUI.color = new Color(0.55f, 0.90f, 1.0f, 1.0f);
                    if (GUI.Button(new Rect(panelX + panelW - 202f, panelY + 8f, 182f, 24f), _cachedMpBtnText))
                    {
                        if (!AiCore.IsUnityAlive(BattleManager.instance))
                        {
                            ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Map Picker ({mpKey}) is available once loaded into a battle.", 3.5f);
                        }
                        else
                        {
                            _showConfigMenu = false;
                            _showDogTagArchive = false;
                            _showMapPicker = true;
                            MarkModOverlayOpened();
                            EnsureMapPickerCatalog();
                            TryAutoSelectActiveMissionInPicker();
                        }
                    }

                    if (hasHealthWarn)
                    {
                        GUI.color = new Color(0.42f, 0.10f, 0.08f, 0.94f);
                        GUI.DrawTexture(new Rect(panelX + 20f, panelY + 36f, panelW - 40f, 22f), whiteTex);
                        GUI.color = new Color(1.0f, 0.72f, 0.45f, 1.0f);
                        GUI.Label(new Rect(panelX + 28f, panelY + 37f, panelW - 56f, 20f), Plugin.StartupHealthWarning);
                    }

                    float modeBarY = panelY + 38f + warnBarOffset;
                    GUI.color = !showAdvanced
                        ? new Color(1.0f, 0.86f, 0.32f, 1.0f)
                        : new Color(0.68f, 0.74f, 0.82f, 0.92f);
                    if (GUI.Button(new Rect(panelX + 20f, modeBarY, 354f, 26f), "Quick Setup"))
                    {
                        if (VisionConfig.F6ShowAdvancedTabs != null)
                        {
                            VisionConfig.F6ShowAdvancedTabs.Value = false;
                            Plugin.Instance.Config.Save();
                        }
                        showAdvanced = false;
                        _resetDefaultsConfirmUntil = 0f;
                    }

                    GUI.color = showAdvanced
                        ? new Color(1.0f, 0.86f, 0.32f, 1.0f)
                        : new Color(0.68f, 0.74f, 0.82f, 0.92f);
                    if (GUI.Button(new Rect(panelX + 380f, modeBarY, 354f, 26f), "Advanced: All 5 Tabs"))
                    {
                        if (VisionConfig.F6ShowAdvancedTabs != null)
                        {
                            VisionConfig.F6ShowAdvancedTabs.Value = true;
                            Plugin.Instance.Config.Save();
                        }
                        showAdvanced = true;
                        _resetDefaultsConfirmUntil = 0f;
                    }

                    float uNowReset = AiCore.FastUnscaledTime;
                    if (_resetDefaultsConfirmUntil > 0f && uNowReset >= _resetDefaultsConfirmUntil)
                        _resetDefaultsConfirmUntil = 0f;
                    bool resetArmed = _resetDefaultsConfirmUntil > 0f && uNowReset < _resetDefaultsConfirmUntil;
                    GUI.color = resetArmed
                        ? new Color(1.0f, 0.50f, 0.32f, 1.0f)
                        : new Color(0.88f, 0.72f, 0.72f, 0.94f);
                    string resetLabel = resetArmed
                        ? $"Confirm Reset? ({Mathf.Max(1, Mathf.CeilToInt(_resetDefaultsConfirmUntil - uNowReset))}s)"
                        : "Reset All Defaults";
                    if (GUI.Button(new Rect(panelX + 740f, modeBarY, 260f, 26f), resetLabel))
                    {
                        if (DeathScreenAndHotkeyPolicy.EvaluateTwoClickConfirm(_resetDefaultsConfirmUntil, uNowReset, 5.0f, out _resetDefaultsConfirmUntil))
                        {
                            ResetAllDefaultsAndRefresh();
                            showAdvanced = VisionConfig.F6ShowAdvancedTabs != null && VisionConfig.F6ShowAdvancedTabs.Value;
                        }
                    }

                    float bannerBaseY = modeBarY + 30f;
                    if (showAdvanced)
                    {
                        float tabY = modeBarY + 30f;
                        float tabW = (panelW - 40f - 16f) / 5f;
                        for (int t = 0; t < _configTabNames.Length; t++)
                        {
                            bool active = _activeConfigTab == t;
                            GUI.color = active
                                ? new Color(1.0f, 0.86f, 0.32f, 1.0f)
                                : new Color(0.68f, 0.74f, 0.82f, 0.92f);
                            if (GUI.Button(new Rect(panelX + 20f + t * (tabW + 4f), tabY, tabW, 26f), _configTabNames[t]))
                            {
                                _activeConfigTab = t;
                            }
                        }
                        bannerBaseY = tabY + 30f;
                    }

                    float colLeftX = panelX + 20f;
                    float colRightX = panelX + 518f;
                    float startY = bannerBaseY + 4f;
                    if (ModCompat.DetectedOtherModCount > 0)
                    {
                        float bannerY = bannerBaseY;
                        float bannerH = 22f;
                        Color bannerColor = ModCompat.HasHeavyOverhaul
                            ? new Color(1.0f, 0.78f, 0.32f, 0.96f)
                            : (ModCompat.ActiveYieldedHookCount > 0
                                ? new Color(0.55f, 0.88f, 0.96f, 0.96f)
                                : new Color(0.55f, 0.90f, 0.62f, 0.92f));
                        GUI.color = new Color(0.10f, 0.13f, 0.18f, 0.96f);
                        GUI.DrawTexture(new Rect(panelX + 20f, bannerY, panelW - 40f, bannerH), whiteTex);

                        bool hasOverrides = ModCompat.HasSessionOverrides;
                        float textW = hasOverrides ? (panelW - 172f) : (panelW - 52f);
                        if (lbl != null)
                        {
                            lbl.fontStyle = FontStyle.Bold;
                            lbl.alignment = TextAnchor.MiddleCenter;
                        }
                        GUI.color = bannerColor;
                        GUI.Label(new Rect(panelX + 26f, bannerY + 1f, textW, 20f), ModCompat.BannerText);
                        if (lbl != null)
                        {
                            lbl.fontStyle = FontStyle.Normal;
                            lbl.alignment = TextAnchor.MiddleLeft;
                        }

                        if (hasOverrides)
                        {
                            GUI.color = new Color(1.0f, 0.82f, 0.38f, 1.0f);
                            if (GUI.Button(new Rect(panelX + panelW - 140f, bannerY + 1f, 118f, 20f), "Reset Overrides"))
                            {
                                ModCompat.ResetSessionOverrides();
                                ShowToast("Restored & cleared persisted Auto-Yield compatibility overrides.");
                            }
                        }

                        startY = bannerBaseY + 28f;
                    }
                    float yL = startY;
                    float yR = startY;

                    if (showAdvanced)
                    {
                        DrawTabSections(_activeConfigTab, colLeftX, colRightX, colW, rowH, ref yL, ref yR);
                        if (_activeConfigTab == 4)
                        {
                            DrawTab4LeftFooter(colLeftX, ref yL, colW);
                            DrawTab4RightFooter(colRightX, ref yR, colW, t5Conflict, conflictH);
                        }
                    }
                    else
                    {
                        DrawQuickSetupView(panelX, panelW, colLeftX, colRightX, colW, rowH, startY, lbl);
                    }

                    // Bottom Action Buttons (4 balanced buttons across panelW = 1020f)
                    float bottomY = panelY + panelH - 38f;
                    GUI.color = new Color(0.75f, 0.90f, 1.0f, 1.0f);
                    if (GUI.Button(new Rect(panelX + 20f, bottomY, 236f, 26f), $"Reload .cfg ({FormatDebugHotkeyLabel(KeyCode.F9)})"))
                    {
                        Plugin.Instance.Config.Reload();
                        ModCompat.RefreshActiveMask();
                        AiCore.RefreshHotFlags();
                        HitchProfiler.RefreshConfigState();
                        BotActionTrace.RefreshConfigState();
                        BehaviorTelemetry.RefreshConfigState();
                        VeteranAndTacticsPatches.SyncPtfoRoomPropertyIfMaster();
                        VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                        ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Reloaded configuration from disk!");
                    }

                    GUI.color = new Color(0.85f, 1.0f, 0.85f, 1.0f);
                    if (GUI.Button(new Rect(panelX + 268f, bottomY, 236f, 26f), "Save to .cfg File"))
                    {
                        Plugin.Instance.Config.Save();
                        ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Saved configuration to com.antigravity.easyred2.humanai.cfg!");
                    }

                    if (BugReportDumper.IsRecording)
                    {
                        int remSec = Mathf.Max(0, Mathf.CeilToInt(BugReportDumper.RemainingSeconds));
                        GUI.color = new Color(1.0f, 0.78f, 0.28f, 1.0f);
                        if (GUI.Button(new Rect(panelX + 516f, bottomY, 236f, 26f), $"Stop Report ({remSec}s)"))
                            BugReportDumper.FinalizeIfRecording("manual_stop");
                    }
                    else
                    {
                        GUI.color = new Color(0.62f, 0.94f, 1.0f, 1.0f);
                        if (GUI.Button(new Rect(panelX + 516f, bottomY, 236f, 26f), "Bug Snapshot (Copy)"))
                            BugReportDumper.DumpInstantSnapshot(copyToClipboard: true);
                    }

                    GUI.color = new Color(1.0f, 0.80f, 0.80f, 1.0f);
                    if (GUI.Button(new Rect(panelX + 764f, bottomY, 236f, 26f), _cachedCloseBtnText))
                    {
                        _rebindingTarget = HotkeyRebindTarget.None;
                        _resetDefaultsConfirmUntil = 0f;
                        _showConfigMenu = false;
                        _lastModOverlayClosedFrame = Time.frameCount;
                    }
                }
                finally
                {
                    if (lbl != null)
                    {
                        lbl.fontSize = oldLblSize;
                        lbl.fontStyle = oldLblStyle;
                        lbl.alignment = oldLblAlign;
                        lbl.wordWrap = oldLblWrap;
                    }
                    if (btn != null)
                    {
                        btn.fontSize = oldBtnSize;
                        btn.fontStyle = oldBtnStyle;
                        btn.alignment = oldBtnAlign;
                        btn.wordWrap = oldBtnWrap;
                    }
                    GUI.color = Color.white;
                }
            }

            internal static float _resetDefaultsConfirmUntil;
            private static Dictionary<string, FeatureDescriptor> _descriptorByKey;

            private static void EnsureDescriptorUiCache()
            {
                if (_cachedSectionRows != null && _descriptorByKey != null && ReferenceEquals(_cachedDescriptorBindMarker, VisionConfig.EnableMod))
                    return;

                _cachedDescriptorBindMarker = VisionConfig.EnableMod;
                _cachedSectionRows = FeatureRegistry.BuildSectionRows();
                _cachedSectionBundles = FeatureRegistry.BuildSectionBundles(_cachedSectionRows);
                var byKey = new Dictionary<string, FeatureDescriptor>(FeatureRegistry.All.Length, StringComparer.Ordinal);
                for (int i = 0; i < FeatureRegistry.All.Length; i++)
                {
                    FeatureDescriptor d = FeatureRegistry.All[i];
                    if (d != null && !string.IsNullOrEmpty(d.ConfigKey))
                        byKey[d.ConfigKey] = d;
                }
                _descriptorByKey = byKey;
            }

            private static void ResetAllDefaultsAndRefresh()
            {
                FeatureRegistry.ResetAllToDefaults();
                VisionConfig.ClearVanillaPvpSnapshot();
                Plugin.Instance.Config.Save();
                ModCompat.RefreshActiveMask();
                AiCore.RefreshHotFlags();
                HitchProfiler.RefreshConfigState();
                BotActionTrace.RefreshConfigState();
                BehaviorTelemetry.RefreshConfigState();
                VeteranAndTacticsPatches.SyncPtfoRoomPropertyIfMaster();
                VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                ShowToast($"[Battle Hardened v{Plugin.PluginVersion}] Restored all {FeatureRegistry.All.Length} settings to defaults!");
            }

            private static void DrawQuickFeatureByKey(string key, float colX, ref float y, float colW, float rowH)
            {
                if (_descriptorByKey == null || !_descriptorByKey.TryGetValue(key, out FeatureDescriptor d))
                    return;
                if (d.UiWidget == FeatureUiWidget.Toggle)
                    DrawToggleFeatureRow(colX, ref y, colW, rowH, d);
                else if (d.UiWidget == FeatureUiWidget.CustomCycle)
                    DrawCustomFeatureRow(colX, ref y, colW, rowH, d);
            }

            private static void DrawQuickSetupView(float panelX, float panelW, float colLeftX, float colRightX, float colW, float rowH, float startY, GUIStyle lbl)
            {
                if (lbl != null)
                {
                    lbl.alignment = TextAnchor.MiddleCenter;
                    lbl.fontStyle = FontStyle.Normal;
                }
                GUI.color = new Color(0.72f, 0.84f, 0.96f, 0.92f);
                GUI.Label(new Rect(panelX + 20f, startY, panelW - 40f, 20f), $"Quick Setup \u2014 Everyday dials & toggles. Switch to 'Advanced: All 5 Tabs' anytime for all {FeatureRegistry.All.Length} settings.");

                float yL = startY + 24f;
                float yR = startY + 24f;

                if (lbl != null)
                {
                    lbl.alignment = TextAnchor.MiddleLeft;
                    lbl.fontStyle = FontStyle.Bold;
                }
                GUI.color = new Color(0.95f, 0.86f, 0.45f, 1.0f);
                GUI.Label(new Rect(colLeftX, yL, colW, 20f), "=== Combat, AI Pacing & Intensity ===");
                GUI.Label(new Rect(colRightX, yR, colW, 20f), "=== Realism, Co-op & Player QoL ===");
                if (lbl != null)
                {
                    lbl.fontStyle = FontStyle.Normal;
                }
                yL += 22f;
                yR += 22f;

                // Left Column — 7 core AI/Combat dials
                DrawQuickFeatureByKey("EnableMod", colLeftX, ref yL, colW, rowH);
                DrawQuickFeatureByKey("TacticalIntensityPreset", colLeftX, ref yL, colW, rowH);
                DrawQuickFeatureByKey("CoverDisciplinePreset", colLeftX, ref yL, colW, rowH);
                DrawQuickFeatureByKey("AiIndividualismScale", colLeftX, ref yL, colW, rowH);
                DrawQuickFeatureByKey("TransportDismountDistanceScale", colLeftX, ref yL, colW, rowH);
                DrawQuickFeatureByKey("AiArtilleryFactionCooldownSeconds", colLeftX, ref yL, colW, rowH);
                DrawQuickFeatureByKey("InvaderFlagGarrisonMode", colLeftX, ref yL, colW, rowH);

                // Subtle hotkey reference card in Left lower space
                yL += 14f;
                GUI.color = new Color(0.66f, 0.78f, 0.90f, 0.88f);
                KeyCode qCfg = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
                KeyCode qMp = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
                KeyCode qDt = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                GUI.Label(new Rect(colLeftX + 4f, yL, colW - 8f, 20f), $"Hotkeys: {FormatKeyLabel(qMp)} Map Picker  \u2022  {FormatKeyLabel(qCfg)} Menu  \u2022  Shift+{FormatKeyLabel(qCfg)} Guide  \u2022  {FormatKeyLabel(qDt)} Dogtags");
                yL += 20f;
                GUI.Label(new Rect(colLeftX + 4f, yL, colW - 8f, 20f), $"Debug: {FormatDebugHotkeyLabel(KeyCode.F8)} Toggle Mod  \u2022  {FormatDebugHotkeyLabel(KeyCode.F9)} Reload .cfg  \u2022  {FormatDebugHotkeyLabel(KeyCode.F10)} Live Stats");

                // Right Column — 7 Realism / Co-op / QoL groups
                DrawQuickFeatureByKey("EnableRealisticNightDarkness", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableFlamethrowerTankRupture", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableVanillaPvpMode", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableObjectiveTeamplayScoring", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableDeathScreenAttribution", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("DeathScreenMaxSeconds", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableDynamicSoldierVoicePitch", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("VoicePitchSpread", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableAlwaysShowSquadNames", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("EnableInWorldSquadMemberNames", colRightX, ref yR, colW, rowH);
                DrawQuickFeatureByKey("OrderNotificationMode", colRightX, ref yR, colW, rowH);

                // Inline 1-row UI Scale stepper
                float curMult = VisionConfig.UiScaleMultiplier != null
                    ? Mathf.Clamp(VisionConfig.UiScaleMultiplier.Value, 0.75f, 1.50f)
                    : 1.0f;
                int curPct = Mathf.RoundToInt(curMult * 100f);
                GUI.color = new Color(0.68f, 0.88f, 1.0f, 1.0f);
                GUI.Label(new Rect(colRightX + 2f, yR, 198f, rowH - 2f), $"UI Scale: {curPct}% (4K / High-DPI)");
                float sBtnW = 90f;
                float sStartX = colRightX + 200f;
                GUI.color = new Color(0.82f, 0.90f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(sStartX, yR, sBtnW, rowH - 2f), "- 10%") && VisionConfig.UiScaleMultiplier != null)
                {
                    VisionConfig.UiScaleMultiplier.Value = Mathf.Clamp(Mathf.Round((curMult - 0.10f) * 20f) / 20f, 0.75f, 1.50f);
                    Plugin.Instance.Config.Save();
                }
                GUI.color = new Color(1.0f, 0.88f, 0.42f, 1.0f);
                if (GUI.Button(new Rect(sStartX + sBtnW + 6f, yR, sBtnW, rowH - 2f), "100%") && VisionConfig.UiScaleMultiplier != null)
                {
                    VisionConfig.UiScaleMultiplier.Value = 1.0f;
                    Plugin.Instance.Config.Save();
                }
                GUI.color = new Color(0.82f, 0.90f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(sStartX + (sBtnW + 6f) * 2f, yR, sBtnW, rowH - 2f), "+ 10%") && VisionConfig.UiScaleMultiplier != null)
                {
                    VisionConfig.UiScaleMultiplier.Value = Mathf.Clamp(Mathf.Round((curMult + 0.10f) * 20f) / 20f, 0.75f, 1.50f);
                    Plugin.Instance.Config.Save();
                }
            }

            private static void EnsureDynamicUiLabels()
            {
                int mask = (ModCompat.RequiresCtrlModifierForDebugKey(KeyCode.F8, out _) ? 1 : 0) |
                           (ModCompat.RequiresCtrlModifierForDebugKey(KeyCode.F9, out _) ? 2 : 0) |
                           (ModCompat.RequiresCtrlModifierForDebugKey(KeyCode.F10, out _) ? 4 : 0);
                KeyCode dtKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                if (mask != _cachedDynHotkeyMask || dtKey != _cachedDynDogTagKey)
                {
                    _cachedDynHotkeyMask = mask;
                    _cachedDynDogTagKey = dtKey;
                    string dbg8Lbl = FormatDebugHotkeyLabel(KeyCode.F8);
                    string dbg9Lbl = FormatDebugHotkeyLabel(KeyCode.F9);
                    string dbg10Lbl = FormatDebugHotkeyLabel(KeyCode.F10);
                    _cachedPerfOverlayLabel = $"Live Performance & Mod CPU Overlay ({dbg8Lbl} A/B)";
                    _cachedMasterModLabel = $"Master Mod Toggle ({dbg8Lbl})";
                    _cachedDogTagArchiveLabel = $"Dogtag Collection Archive ({FormatKeyLabel(dtKey)})";
                    _cachedDebugHotkeysLabel = $"Debug Hotkeys ({dbg8Lbl} Mod / {dbg9Lbl} Reload / {dbg10Lbl} Stats)";
                }

                float deathCap = VisionConfig.DeathScreenMaxSeconds != null ? VisionConfig.DeathScreenMaxSeconds.Value : 3.0f;
                int tenths = deathCap <= 0.05f ? 0 : Mathf.RoundToInt(deathCap * 10f);
                if (tenths != _cachedDeathCapTenths)
                {
                    _cachedDeathCapTenths = tenths;
                    _cachedDeathCapLabel = tenths == 0
                        ? "[SET] Death Screen Max Wait: Off (Vanilla) [Click to Cycle]"
                        : $"[SET] Death Screen Max Wait: {deathCap:F1}s [Click to Cycle]";
                }
            }

            private static string ResolveFeatureDynamicLabel(FeatureDescriptor d)
            {
                switch (d.DynamicLabel)
                {
                    case FeatureUiDynamicLabel.PerformanceOverlayF8:
                        return _cachedPerfOverlayLabel;
                    case FeatureUiDynamicLabel.PtfoHostSynced:
                        if (VeteranAndTacticsPatches.IsPtfoControlledByRemoteHost(out bool ptfoHostOn, out bool ptfoHostKnown))
                        {
                            return ptfoHostKnown
                                ? (ptfoHostOn
                                    ? "Objective & Teamplay Scoring (PTFO) [Host: ON]"
                                    : "Objective & Teamplay Scoring (PTFO) [Host: OFF]")
                                : "Objective & Teamplay Scoring (PTFO) [Host: Vanilla/OFF]";
                        }
                        return d.UiLabel;
                    case FeatureUiDynamicLabel.MasterModF8:
                        return _cachedMasterModLabel;
                    case FeatureUiDynamicLabel.DogTagArchiveKey:
                        return _cachedDogTagArchiveLabel;
                    case FeatureUiDynamicLabel.DebugHotkeys:
                        return _cachedDebugHotkeysLabel;
                    default:
                        return d.UiLabel;
                }
            }

            private static void DrawTabSections(int tabIndex, float colLeftX, float colRightX, float colW, float rowH, ref float yL, ref float yR)
            {
                FeatureSectionDescriptor[] sections = FeatureRegistry.Sections;
                for (int s = 0; s < sections.Length; s++)
                {
                    FeatureSectionDescriptor sec = sections[s];
                    if (sec.TabIndex != tabIndex)
                        continue;

                    FeatureDescriptor[] rows = _cachedSectionRows[sec.Id];
                    ConfigEntry<bool>[] bundle = _cachedSectionBundles[sec.Id];
                    if (sec.RightColumn)
                    {
                        if (sec.TopGap > 0f) yR += sec.TopGap;
                        DrawSectionHeaderWithBundle(colRightX, ref yR, colW, sec.Title, bundle);
                        for (int r = 0; r < rows.Length; r++)
                        {
                            FeatureDescriptor row = rows[r];
                            if (row.UiWidget == FeatureUiWidget.Toggle)
                                DrawToggleFeatureRow(colRightX, ref yR, colW, rowH, row);
                            else if (row.UiWidget == FeatureUiWidget.CustomCycle)
                                DrawCustomFeatureRow(colRightX, ref yR, colW, rowH, row);
                        }
                    }
                    else
                    {
                        if (sec.TopGap > 0f) yL += sec.TopGap;
                        DrawSectionHeaderWithBundle(colLeftX, ref yL, colW, sec.Title, bundle);
                        for (int r = 0; r < rows.Length; r++)
                        {
                            FeatureDescriptor row = rows[r];
                            if (row.UiWidget == FeatureUiWidget.Toggle)
                                DrawToggleFeatureRow(colLeftX, ref yL, colW, rowH, row);
                            else if (row.UiWidget == FeatureUiWidget.CustomCycle)
                                DrawCustomFeatureRow(colLeftX, ref yL, colW, rowH, row);
                        }
                    }
                }
            }

            private static void DrawToggleFeatureRow(float colX, ref float y, float colW, float rowH, FeatureDescriptor d)
            {
                ConfigEntry<bool> entry = d.BoolEntryGetter();
                string label = d.DynamicLabel == FeatureUiDynamicLabel.None ? d.UiLabel : ResolveFeatureDynamicLabel(d);
                if (d.ToggleHook == FeatureToggleHook.None)
                {
                    DrawToggleButton(colX, ref y, colW, rowH, label, entry);
                    return;
                }

                if (d.ToggleHook == FeatureToggleHook.NativeDetoursToast)
                {
                    bool prev = entry != null && entry.Value;
                    DrawToggleButton(colX, ref y, colW, rowH, label, entry);
                    if (entry != null && entry.Value != prev)
                        ShowToast("Win64 Native AI Detours updated \u2014 restart Easy Red 2 to apply.");
                }
                else if (d.ToggleHook == FeatureToggleHook.AutoCompatRefreshToast)
                {
                    bool prevAutoCompat = ModCompat.IsAutoCompatEnabled;
                    DrawToggleButton(colX, ref y, colW, rowH, label, entry);
                    if (ModCompat.IsAutoCompatEnabled != prevAutoCompat)
                    {
                        ModCompat.RefreshActiveMask();
                        string extra = ModCompat.HasHeavyOverhaul ? " Restart Easy Red 2 to apply startup hook changes." : "";
                        ShowToast(ModCompat.IsAutoCompatEnabled
                            ? $"Auto-Mod Compatibility ON ({ModCompat.ActiveYieldedHookCount} hooks yielded).{extra}"
                            : $"Auto-Mod Compatibility OFF (all toggles under manual control).{extra}");
                    }
                }
                else if (d.ToggleHook == FeatureToggleHook.VanillaPvpModeApply)
                {
                    bool prevPvpMode = entry != null && entry.Value;
                    DrawToggleButton(colX, ref y, colW, rowH, label, entry);
                    if (entry != null && entry.Value != prevPvpMode)
                    {
                        VisionConfig.ApplyVanillaPvpMode(entry.Value);
                        ShowToast(entry.Value
                            ? "Vanilla PvP Mode ON: local ballistics/HUD advantages disabled."
                            : "Vanilla PvP Mode OFF: previous settings restored.");
                    }
                }
            }

            private static void DrawCustomFeatureRow(float colX, ref float y, float colW, float rowH, FeatureDescriptor d)
            {
                switch (d.ConfigKey)
                {
                    case "CoverSeekRadiusMeters":
                    {
                        float radVal = VisionConfig.CoverSeekRadiusMeters != null ? VisionConfig.CoverSeekRadiusMeters.Value : 14f;
                        string radText = radVal >= 23f
                            ? "[SET] Cover Seek Radius: 26m [Click to Cycle]"
                            : (radVal >= 17f ? "[SET] Cover Seek Radius: 20m [Click to Cycle]" : "[SET] Cover Seek Radius: 14m [Click to Cycle]");
                        DrawCycleButton(colX, ref y, colW, rowH, radText, new Color(0.55f, 0.88f, 1.0f, 1.0f), () =>
                        {
                            if (VisionConfig.CoverSeekRadiusMeters == null) return;
                            float cur = VisionConfig.CoverSeekRadiusMeters.Value;
                            VisionConfig.CoverSeekRadiusMeters.Value = cur < 17f ? 20f : (cur < 23f ? 26f : 14f);
                        });
                        break;
                    }
                    case "CoverDisciplinePreset":
                    {
                        int discPreset = VisionConfig.CoverDisciplinePreset != null ? Mathf.Clamp(VisionConfig.CoverDisciplinePreset.Value, 0, 2) : 1;
                        string discText = discPreset == 0
                            ? "[SET] Cover Discipline: Aggressive [Click to Cycle]"
                            : (discPreset == 2 ? "[SET] Cover Discipline: Cautious [Click to Cycle]" : "[SET] Cover Discipline: Balanced [Click to Cycle]");
                        Color discTint = discPreset == 0
                            ? new Color(1.0f, 0.72f, 0.42f, 1.0f)
                            : (discPreset == 2 ? new Color(0.55f, 0.96f, 0.72f, 1.0f) : new Color(0.55f, 0.88f, 1.0f, 1.0f));
                        DrawCycleButton(colX, ref y, colW, rowH, discText, discTint, () =>
                        {
                            if (VisionConfig.CoverDisciplinePreset == null) return;
                            int cur = Mathf.Clamp(VisionConfig.CoverDisciplinePreset.Value, 0, 2);
                            VisionConfig.CoverDisciplinePreset.Value = cur == 1 ? 2 : (cur == 2 ? 0 : 1);
                        });
                        break;
                    }
                    case "TacticalIntensityPreset":
                    {
                        int tiPreset = VisionConfig.TacticalIntensityPreset != null ? Mathf.Clamp(VisionConfig.TacticalIntensityPreset.Value, 0, 3) : 0;
                        string tiText = tiPreset == 0
                            ? "[SET] Tactical Intensity: Standard (Default) [Click to Cycle]"
                            : (tiPreset == 1
                                ? "[SET] Tactical Intensity: Hardened (Both Sides) [Click to Cycle]"
                                : (tiPreset == 2
                                    ? "[SET] Tactical Intensity: Ruthless (Both Sides) [Click to Cycle]"
                                    : "[SET] Tactical Intensity: Elite Enemy [Click to Cycle]"));
                        Color tiTint = tiPreset == 0
                            ? new Color(0.55f, 0.88f, 1.0f, 1.0f)
                            : (tiPreset == 1
                                ? new Color(1.0f, 0.88f, 0.45f, 1.0f)
                                : (tiPreset == 2
                                    ? new Color(1.0f, 0.52f, 0.42f, 1.0f)
                                    : new Color(0.95f, 0.62f, 1.0f, 1.0f)));
                        DrawCycleButton(colX, ref y, colW, rowH, tiText, tiTint, () =>
                        {
                            if (VisionConfig.TacticalIntensityPreset == null) return;
                            int cur = Mathf.Clamp(VisionConfig.TacticalIntensityPreset.Value, 0, 3);
                            VisionConfig.TacticalIntensityPreset.Value = (cur + 1) & 3;
                        });
                        break;
                    }
                    case "TransportDismountDistanceScale":
                    {
                        float dScale = VisionConfig.TransportDismountDistanceScale != null
                            ? VehicleAndTurretPolicy.ClampTransportDismountDistanceScale(VisionConfig.TransportDismountDistanceScale.Value)
                            : 1.0f;
                        string dText = Mathf.Abs(dScale - 0.75f) <= 0.02f
                            ? "[SET] Transport Dismount Range: Close (0.75x) [Click to Cycle]"
                            : (Mathf.Abs(dScale - 1.00f) <= 0.02f
                                ? "[SET] Transport Dismount Range: Balanced (1.0x) [Click to Cycle]"
                                : (Mathf.Abs(dScale - 1.30f) <= 0.02f
                                    ? "[SET] Transport Dismount Range: Cautious (1.3x) [Click to Cycle]"
                                    : $"[SET] Transport Dismount Range: Custom ({dScale:F2}x) [Click to Cycle]"));
                        Color dTint = dScale < 0.90f
                            ? new Color(1.0f, 0.72f, 0.42f, 1.0f)
                            : (dScale > 1.15f ? new Color(0.55f, 0.96f, 0.72f, 1.0f) : new Color(0.55f, 0.88f, 1.0f, 1.0f));
                        Action cycleDismountScale = () =>
                        {
                            if (VisionConfig.TransportDismountDistanceScale == null) return;
                            float cur = VehicleAndTurretPolicy.ClampTransportDismountDistanceScale(VisionConfig.TransportDismountDistanceScale.Value);
                            VisionConfig.TransportDismountDistanceScale.Value = cur < 0.90f ? 1.0f : (cur < 1.15f ? 1.3f : 0.75f);
                        };
                        if (ModCompat.TryGetFlagYieldStatus(CompatYieldFlags.SmartApcDismount, out string apcOwner, out bool apcOverridden, out _))
                        {
                            if (!apcOverridden)
                            {
                                DrawCycleButton(colX, ref y, colW, rowH, "[YIELDED: " + apcOwner + "] Transport Dismount Range", new Color(0.68f, 0.68f, 0.60f, 0.86f), () =>
                                {
                                    if (ModCompat.ToggleFlagSessionOverride(CompatYieldFlags.SmartApcDismount, out string ovOwner, out _))
                                        ShowToast("Override ON: 'Transport Dismount Range' forced active alongside " + ovOwner + " (session only; Shift-click to restore Auto-Yield).");
                                });
                            }
                            else
                            {
                                DrawCycleButton(colX, ref y, colW, rowH, "[OVERRIDE] " + dText, new Color(1.0f, 0.78f, 0.30f, 1.0f), () =>
                                {
                                    if (IsAnyShiftHeld())
                                    {
                                        if (ModCompat.ToggleFlagSessionOverride(CompatYieldFlags.SmartApcDismount, out string ovOwner, out _))
                                            ShowToast("Restored Auto-Yield to " + ovOwner + " for 'Transport Dismount Range'.");
                                        return;
                                    }
                                    cycleDismountScale();
                                });
                            }
                        }
                        else
                        {
                            DrawCycleButton(colX, ref y, colW, rowH, dText, dTint, cycleDismountScale);
                        }
                        break;
                    }
                    case "AiArtilleryFactionCooldownSeconds":
                    {
                        float artyCd = VisionConfig.AiArtilleryFactionCooldownSeconds != null ? VisionConfig.AiArtilleryFactionCooldownSeconds.Value : 75f;
                        string artyCdText = artyCd <= 0.5f
                            ? "[SET] AI Artillery Faction Cooldown: Off (Vanilla) [Click to Cycle]"
                            : (artyCd < 60f
                                ? "[SET] AI Artillery Faction Cooldown: 45s (Brisk) [Click to Cycle]"
                                : (artyCd < 100f
                                    ? "[SET] AI Artillery Faction Cooldown: 75s (Balanced) [Click to Cycle]"
                                    : "[SET] AI Artillery Faction Cooldown: 120s (Scarce) [Click to Cycle]"));
                        Action cycleArtyCooldown = () =>
                        {
                            if (VisionConfig.AiArtilleryFactionCooldownSeconds == null) return;
                            float cur = VisionConfig.AiArtilleryFactionCooldownSeconds.Value;
                            VisionConfig.AiArtilleryFactionCooldownSeconds.Value = cur <= 0.5f ? 45f : (cur < 60f ? 75f : (cur < 100f ? 120f : 0f));
                        };
                        if (ModCompat.TryGetFlagYieldStatus(CompatYieldFlags.AiArtilleryFactionCooldown, out string artyOwner, out bool artyOverridden, out _))
                        {
                            if (!artyOverridden)
                            {
                                DrawCycleButton(colX, ref y, colW, rowH, "[YIELDED: " + artyOwner + "] AI Artillery Faction Cooldown", new Color(0.68f, 0.68f, 0.60f, 0.86f), () =>
                                {
                                    if (ModCompat.ToggleFlagSessionOverride(CompatYieldFlags.AiArtilleryFactionCooldown, out string ovOwner, out _))
                                        ShowToast("Override ON: 'AI Artillery Faction Cooldown' forced active alongside " + ovOwner + " (session only; Shift-click to restore Auto-Yield).");
                                });
                            }
                            else
                            {
                                DrawCycleButton(colX, ref y, colW, rowH, "[OVERRIDE] " + artyCdText, new Color(1.0f, 0.78f, 0.30f, 1.0f), () =>
                                {
                                    if (IsAnyShiftHeld())
                                    {
                                        if (ModCompat.ToggleFlagSessionOverride(CompatYieldFlags.AiArtilleryFactionCooldown, out string ovOwner, out _))
                                            ShowToast("Restored Auto-Yield to " + ovOwner + " for 'AI Artillery Faction Cooldown'.");
                                        return;
                                    }
                                    cycleArtyCooldown();
                                });
                            }
                        }
                        else
                        {
                            DrawCycleButton(colX, ref y, colW, rowH, artyCdText, new Color(0.55f, 0.88f, 1.0f, 1.0f), cycleArtyCooldown);
                        }
                        break;
                    }
                    case "VoicePitchSpread":
                    {
                        float spread = VisionConfig.VoicePitchSpread != null
                            ? VisionAcousticsPolicy.ClampVoicePitchSpread(VisionConfig.VoicePitchSpread.Value)
                            : 0.035f;
                        string spreadText = spread <= 0.002f
                            ? "[SET] Voice Pitch Spread: Off (0%) [Click to Cycle]"
                            : (Mathf.Abs(spread - 0.025f) <= 0.002f
                                ? "[SET] Voice Pitch Spread: Subtle (+-2.5%) [Click to Cycle]"
                                : (Mathf.Abs(spread - 0.035f) <= 0.002f
                                    ? "[SET] Voice Pitch Spread: Natural (+-3.5%) [Click to Cycle]"
                                    : (Mathf.Abs(spread - 0.050f) <= 0.002f
                                        ? "[SET] Voice Pitch Spread: Wide (+-5.0%) [Click to Cycle]"
                                        : $"[SET] Voice Pitch Spread: Custom (+-{spread * 100f:F1}%) [Click to Cycle]")));
                        DrawCycleButton(colX, ref y, colW, rowH, spreadText, new Color(0.55f, 0.88f, 1.0f, 1.0f), () =>
                        {
                            if (VisionConfig.VoicePitchSpread == null) return;
                            float cur = VisionAcousticsPolicy.ClampVoicePitchSpread(VisionConfig.VoicePitchSpread.Value);
                            VisionConfig.VoicePitchSpread.Value = cur <= 0.002f ? 0.025f : (cur < 0.030f ? 0.035f : (cur < 0.042f ? 0.050f : 0.0f));
                        });
                        break;
                    }
                    case "RadioMapOverlayMode":
                    {
                        int mapMode = VisionConfig.RadioMapOverlayMode != null ? Mathf.Clamp(VisionConfig.RadioMapOverlayMode.Value, 0, 1) : 0;
                        string mapModeLabel = mapMode == 1
                            ? "[SET] M-Map HQ Overlay: Minimal (My Squad + Arty) [Click]"
                            : "[SET] M-Map HQ Overlay: Full Tactical Net [Click]";
                        Color mapModeTint = mapMode == 1
                            ? new Color(0.55f, 0.88f, 1.0f, 1.0f)
                            : new Color(0.55f, 0.96f, 0.72f, 1.0f);
                        DrawCycleButton(colX, ref y, colW, rowH, mapModeLabel, mapModeTint, () =>
                        {
                            if (VisionConfig.RadioMapOverlayMode == null) return;
                            int cur = Mathf.Clamp(VisionConfig.RadioMapOverlayMode.Value, 0, 1);
                            VisionConfig.RadioMapOverlayMode.Value = (cur + 1) % 2;
                        });
                        break;
                    }
                    case "OrderNotificationMode":
                    {
                        int notifMode = VisionConfig.OrderNotificationMode != null ? Mathf.Clamp(VisionConfig.OrderNotificationMode.Value, 0, 2) : 0;
                        string notifLabel = notifMode == 1
                            ? "[SET] HQ & Order Banners: Minimal (Urgent Only) [Click]"
                            : (notifMode == 2
                                ? "[SET] HQ & Order Banners: Full Radio Feed (All) [Click]"
                                : "[SET] HQ & Order Banners: Balanced (Key Orders) [Click]");
                        Color notifTint = notifMode == 0
                            ? new Color(0.55f, 0.96f, 0.72f, 1.0f)
                            : (notifMode == 1 ? new Color(0.55f, 0.88f, 1.0f, 1.0f) : new Color(1.0f, 0.78f, 0.42f, 1.0f));
                        DrawCycleButton(colX, ref y, colW, rowH, notifLabel, notifTint, () =>
                        {
                            if (VisionConfig.OrderNotificationMode == null) return;
                            int cur = Mathf.Clamp(VisionConfig.OrderNotificationMode.Value, 0, 2);
                            VisionConfig.OrderNotificationMode.Value = (cur + 1) % 3;
                        });
                        break;
                    }
                    case "DeathScreenMaxSeconds":
                    {
                        DrawCycleButton(colX, ref y, colW, rowH, _cachedDeathCapLabel, new Color(0.55f, 0.88f, 1.0f, 1.0f), () =>
                        {
                            if (VisionConfig.DeathScreenMaxSeconds == null) return;
                            float cur = VisionConfig.DeathScreenMaxSeconds.Value;
                            VisionConfig.DeathScreenMaxSeconds.Value = cur <= 0.05f ? 2.0f : (cur < 2.5f ? 3.0f : (cur < 4.5f ? 5.0f : (cur < 7.5f ? 8.0f : 0f)));
                        });
                        break;
                    }
                    case "BehaviorTelemetrySeed":
                    {
                        int curSeed = VisionConfig.BehaviorTelemetrySeed != null ? VisionConfig.BehaviorTelemetrySeed.Value : 0;
                        if (_cachedBehaviorSeedVal != curSeed)
                        {
                            _cachedBehaviorSeedVal = curSeed;
                            _cachedBehaviorSeedLabel = curSeed <= 0
                                ? "[SET] A/B Telemetry Seed: Random (0) [Click to Cycle]"
                                : $"[SET] A/B Telemetry Seed: Fixed ({curSeed}) [Click to Cycle]";
                        }
                        DrawCycleButton(colX, ref y, colW, rowH, _cachedBehaviorSeedLabel, new Color(0.55f, 0.88f, 1.0f, 1.0f), () =>
                        {
                            if (VisionConfig.BehaviorTelemetrySeed == null) return;
                            int c = VisionConfig.BehaviorTelemetrySeed.Value;
                            VisionConfig.BehaviorTelemetrySeed.Value = c <= 0 ? 1337 : (c == 1337 ? 4242 : (c == 4242 ? 9001 : 0));
                        });
                        break;
                    }
                    case "InvaderFlagGarrisonMode":
                    {
                        int garMode = VisionConfig.InvaderFlagGarrisonMode != null ? VisionConfig.InvaderFlagGarrisonMode.Value : -1;
                        string garText = garMode == 0
                            ? "[SET] Invader Flag Garrison: Off [Click to Cycle]"
                            : (garMode == 1
                                ? "[SET] Invader Flag Garrison: 1 Squad [Click to Cycle]"
                                : (garMode == 2
                                    ? "[SET] Invader Flag Garrison: 2 Squads [Click to Cycle]"
                                    : "[SET] Invader Flag Garrison: Auto (Doctrine) [Click to Cycle]"));
                        Color garTint = garMode == 0
                            ? new Color(1.0f, 0.72f, 0.42f, 1.0f)
                            : new Color(0.55f, 0.88f, 1.0f, 1.0f);
                        Action cycleGarrison = () =>
                        {
                            if (VisionConfig.InvaderFlagGarrisonMode == null) return;
                            int cur = VisionConfig.InvaderFlagGarrisonMode.Value;
                            VisionConfig.InvaderFlagGarrisonMode.Value = cur < 0 ? 1 : (cur == 1 ? 2 : (cur == 2 ? 0 : -1));
                        };
                        if (ModCompat.TryGetFlagYieldStatus(CompatYieldFlags.MacroObjectiveDirector, out string garOwner, out bool garOverridden, out _))
                        {
                            if (!garOverridden)
                            {
                                DrawCycleButton(colX, ref y, colW, rowH, "[YIELDED: " + garOwner + "] Invader Flag Garrison", new Color(0.68f, 0.68f, 0.60f, 0.86f), () =>
                                {
                                    if (ModCompat.ToggleFlagSessionOverride(CompatYieldFlags.MacroObjectiveDirector, out string ovOwner, out _))
                                        ShowToast("Override ON: 'Invader Flag Garrison' forced active alongside " + ovOwner + " (session only; Shift-click to restore Auto-Yield).");
                                });
                            }
                            else
                            {
                                DrawCycleButton(colX, ref y, colW, rowH, "[OVERRIDE] " + garText, new Color(1.0f, 0.78f, 0.30f, 1.0f), () =>
                                {
                                    if (IsAnyShiftHeld())
                                    {
                                        if (ModCompat.ToggleFlagSessionOverride(CompatYieldFlags.MacroObjectiveDirector, out string ovOwner, out _))
                                            ShowToast("Restored Auto-Yield to " + ovOwner + " for 'Invader Flag Garrison'.");
                                        return;
                                    }
                                    cycleGarrison();
                                });
                            }
                        }
                        else
                        {
                            DrawCycleButton(colX, ref y, colW, rowH, garText, garTint, cycleGarrison);
                        }
                        break;
                    }
                    case "AiIndividualismScale":
                    {
                        float indVal = VisionConfig.AiIndividualismScale != null ? Mathf.Clamp01(VisionConfig.AiIndividualismScale.Value) : 1.0f;
                        string indText = indVal <= 0.05f
                            ? "[SET] AI Individualism: Off (Strict Squad 0%) [Click to Cycle]"
                            : (indVal <= 0.75f
                                ? "[SET] AI Individualism: Disciplined (50%) [Click to Cycle]"
                                : "[SET] AI Individualism: Balanced (100%) [Click to Cycle]");
                        Color indTint = indVal <= 0.05f
                            ? new Color(0.55f, 0.96f, 0.72f, 1.0f)
                            : (indVal <= 0.75f ? new Color(0.55f, 0.88f, 1.0f, 1.0f) : new Color(1.0f, 0.78f, 0.42f, 1.0f));
                        DrawCycleButton(colX, ref y, colW, rowH, indText, indTint, () =>
                        {
                            if (VisionConfig.AiIndividualismScale == null) return;
                            float cur = Mathf.Clamp01(VisionConfig.AiIndividualismScale.Value);
                            VisionConfig.AiIndividualismScale.Value = cur > 0.75f ? 0.5f : (cur > 0.05f ? 0.0f : 1.0f);
                        });
                        break;
                    }
                }
            }

            private static void DrawTab4LeftFooter(float colLeftX, ref float yL, float colW)
            {
                yL += 8f;
                GUIStyle lblStyle = GUI.skin != null ? GUI.skin.label : null;
                TextAnchor oldAlign = lblStyle != null ? lblStyle.alignment : TextAnchor.MiddleLeft;
                FontStyle oldFontStyle = lblStyle != null ? lblStyle.fontStyle : FontStyle.Normal;
                if (lblStyle != null)
                {
                    lblStyle.alignment = TextAnchor.MiddleCenter;
                    lblStyle.fontStyle = FontStyle.Bold;
                }
                GUI.color = new Color(0.62f, 0.94f, 1.0f, 1.0f);
                GUI.Label(new Rect(colLeftX, yL, colW, 20f), "=== One-Click Bug Report Dumper (BepInEx\\BugReports) ===");
                if (lblStyle != null)
                {
                    lblStyle.alignment = oldAlign;
                    lblStyle.fontStyle = oldFontStyle;
                }
                yL += 22f;

                float halfW = (colW - 6f) * 0.5f;
                GUI.color = new Color(0.62f, 0.94f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(colLeftX, yL, halfW, 23f), "Dump Instant Snapshot (Copy .txt)"))
                    BugReportDumper.DumpInstantSnapshot(copyToClipboard: true);

                GUI.color = new Color(0.84f, 0.90f, 0.96f, 1.0f);
                if (GUI.Button(new Rect(colLeftX + halfW + 6f, yL, halfW, 23f), "Open BugReports Folder"))
                    BugReportDumper.OpenReportsFolder();
                yL += 25f;

                string durLabel = CommandAndHqPolicy.FormatBugReportDurationLabel(BugReportDumper.SelectedDurationSeconds);
                GUI.color = new Color(0.76f, 0.88f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(colLeftX, yL, halfW, 23f), $"Duration: {durLabel} [30s/60s/90s/5m]"))
                    BugReportDumper.CycleDuration();

                if (BugReportDumper.IsRecording)
                {
                    int remSec = Mathf.Max(0, Mathf.CeilToInt(BugReportDumper.RemainingSeconds));
                    GUI.color = new Color(1.0f, 0.78f, 0.28f, 1.0f);
                    if (GUI.Button(new Rect(colLeftX + halfW + 6f, yL, halfW, 23f), $"Stop & Save Now ({remSec}s)"))
                        BugReportDumper.FinalizeIfRecording("manual_stop");
                }
                else
                {
                    GUI.color = new Color(0.58f, 0.96f, 0.70f, 1.0f);
                    if (GUI.Button(new Rect(colLeftX + halfW + 6f, yL, halfW, 23f), $"Record {durLabel} Report (.zip)"))
                        BugReportDumper.StartTimedCapture();
                }
                yL += 25f;
            }

            private static void DrawTab4RightFooter(float colRightX, ref float yR, float colW, string t5Conflict, float conflictH)
            {
                yR += 6f;
                float curMult = VisionConfig.UiScaleMultiplier != null
                    ? Mathf.Clamp(VisionConfig.UiScaleMultiplier.Value, 0.75f, 1.50f)
                    : 1.0f;
                float effScale = GetEffectiveImGuiScale(out _, out _);
                int curScalePct = Mathf.RoundToInt(curMult * 100f);
                int effScaleX100 = Mathf.RoundToInt(effScale * 100f);
                if (curScalePct != _cachedUiScalePct || effScaleX100 != _cachedEffScaleX100)
                {
                    _cachedUiScalePct = curScalePct;
                    _cachedEffScaleX100 = effScaleX100;
                    _cachedUiScaleHeaderText = $"=== 4K / High-DPI UI Scale: {curScalePct}% ({effScale:F2}x) ===";
                }
                GUIStyle lblStyle = GUI.skin != null ? GUI.skin.label : null;
                TextAnchor oldAlign = lblStyle != null ? lblStyle.alignment : TextAnchor.MiddleLeft;
                FontStyle oldFontStyle = lblStyle != null ? lblStyle.fontStyle : FontStyle.Normal;
                if (lblStyle != null)
                {
                    lblStyle.alignment = TextAnchor.MiddleCenter;
                    lblStyle.fontStyle = FontStyle.Bold;
                }
                GUI.color = new Color(0.55f, 0.82f, 1.0f, 1.0f);
                GUI.Label(new Rect(colRightX, yR, colW, 20f), _cachedUiScaleHeaderText);
                if (lblStyle != null)
                {
                    lblStyle.alignment = oldAlign;
                    lblStyle.fontStyle = oldFontStyle;
                }
                yR += 21f;

                float btnW = (colW - 12f) / 3f;
                GUI.color = new Color(0.82f, 0.90f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(colRightX, yR, btnW, 23f), "- 10% Smaller") && VisionConfig.UiScaleMultiplier != null)
                {
                    VisionConfig.UiScaleMultiplier.Value = Mathf.Clamp(Mathf.Round((curMult - 0.10f) * 20f) / 20f, 0.75f, 1.50f);
                    Plugin.Instance.Config.Save();
                }
                GUI.color = new Color(1.0f, 0.88f, 0.42f, 1.0f);
                if (GUI.Button(new Rect(colRightX + btnW + 6f, yR, btnW, 23f), "Auto (100%)") && VisionConfig.UiScaleMultiplier != null)
                {
                    VisionConfig.UiScaleMultiplier.Value = 1.0f;
                    Plugin.Instance.Config.Save();
                }
                GUI.color = new Color(0.82f, 0.90f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(colRightX + (btnW + 6f) * 2f, yR, btnW, 23f), "+ 10% Larger") && VisionConfig.UiScaleMultiplier != null)
                {
                    VisionConfig.UiScaleMultiplier.Value = Mathf.Clamp(Mathf.Round((curMult + 0.10f) * 20f) / 20f, 0.75f, 1.50f);
                    Plugin.Instance.Config.Save();
                }
                yR += 25f;

                yR += 6f;
                KeyCode t5CfgKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
                KeyCode t5MpKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
                KeyCode tab5DtKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                if (lblStyle != null)
                {
                    lblStyle.alignment = TextAnchor.MiddleCenter;
                    lblStyle.fontStyle = FontStyle.Bold;
                }
                GUI.color = new Color(0.55f, 0.82f, 1.0f, 1.0f);
                GUI.Label(new Rect(colRightX, yR, colW, 20f), "=== Hotkeys & Mod Conflicts (Click to Rebind) ===");
                if (lblStyle != null)
                {
                    lblStyle.alignment = oldAlign;
                    lblStyle.fontStyle = oldFontStyle;
                }
                yR += 20f;
                if (!string.IsNullOrEmpty(t5Conflict))
                {
                    int cOldSize = 0;
                    bool cOldWrap = false;
                    if (lblStyle != null)
                    {
                        cOldSize = lblStyle.fontSize;
                        cOldWrap = lblStyle.wordWrap;
                        lblStyle.wordWrap = true;
                        lblStyle.fontSize = 11;
                        lblStyle.alignment = TextAnchor.UpperLeft;
                        lblStyle.fontStyle = FontStyle.Normal;
                    }
                    float drawH = conflictH > 0f ? conflictH : MeasureTab4ConflictHeight(t5Conflict, colW, lblStyle);
                    GUI.color = new Color(1.0f, 0.78f, 0.32f, 1.0f);
                    GUI.Label(new Rect(colRightX, yR, colW, drawH), _cachedT5ConflictContent ?? new GUIContent($"Shared: {t5Conflict}"));
                    if (lblStyle != null)
                    {
                        lblStyle.wordWrap = cOldWrap;
                        lblStyle.fontSize = cOldSize;
                        lblStyle.alignment = oldAlign;
                        lblStyle.fontStyle = oldFontStyle;
                    }
                    yR += drawH + 4f;
                }
                DrawHotkeyRebindRow(colRightX, ref yR, colW, "Feature Menu", t5CfgKey, HotkeyRebindTarget.ConfigMenu, null);
                DrawHotkeyRebindRow(colRightX, ref yR, colW, "Map Picker", t5MpKey, HotkeyRebindTarget.MapPicker, VisionConfig.MapPickerHotkey);
                DrawHotkeyRebindRow(colRightX, ref yR, colW, "Dogtag Archive", tab5DtKey, HotkeyRebindTarget.DogTagArchive, VisionConfig.DogTagArchiveHotkey);

                float halfBtnW = (colW - 6f) * 0.5f;
                GUI.color = new Color(0.58f, 0.90f, 1.0f, 1.0f);
                if (GUI.Button(new Rect(colRightX, yR, halfBtnW, 22f), "Single-Hotkey Mode (Menu Only)"))
                    ApplySingleHotkeyMode();
                GUI.color = new Color(0.84f, 0.88f, 0.94f, 0.96f);
                if (GUI.Button(new Rect(colRightX + halfBtnW + 6f, yR, halfBtnW, 22f), "Reset Hotkeys to Defaults"))
                    ResetHotkeysToDefaults();
                yR += 24f;
            }

            private static void DrawSectionHeaderWithBundle(float x, ref float y, float width, string title, params ConfigEntry<bool>[] bundleEntries)
            {
                GUIStyle lblStyle = GUI.skin != null ? GUI.skin.label : null;
                bool oldWrap = false;
                FontStyle oldFontStyle = FontStyle.Normal;
                if (lblStyle != null)
                {
                    oldWrap = lblStyle.wordWrap;
                    oldFontStyle = lblStyle.fontStyle;
                    lblStyle.wordWrap = false;
                    lblStyle.fontStyle = FontStyle.Bold;
                }

                GUI.color = new Color(0.55f, 0.82f, 1.0f, 1.0f);
                GUI.Label(new Rect(x, y, width - 96f, 20f), title);

                if (lblStyle != null)
                {
                    lblStyle.wordWrap = oldWrap;
                    lblStyle.fontStyle = oldFontStyle;
                }

                GUI.color = new Color(0.45f, 0.95f, 0.52f, 0.92f);
                if (GUI.Button(new Rect(x + width - 92f, y - 1f, 44f, 19f), "ALL"))
                {
                    VisionConfig.SetBundleEntries(true, bundleEntries);
                    HitchProfiler.RefreshConfigState();
                    BotActionTrace.RefreshConfigState();
                    BehaviorTelemetry.RefreshConfigState();
                    VeteranAndTacticsPatches.SyncPtfoRoomPropertyIfMaster();
                    VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                    Plugin.Instance.Config.Save();
                }

                GUI.color = new Color(0.95f, 0.45f, 0.45f, 0.92f);
                if (GUI.Button(new Rect(x + width - 45f, y - 1f, 45f, 19f), "OFF"))
                {
                    VisionConfig.SetBundleEntries(false, bundleEntries);
                    HitchProfiler.RefreshConfigState();
                    BotActionTrace.RefreshConfigState();
                    BehaviorTelemetry.RefreshConfigState();
                    VeteranAndTacticsPatches.SyncPtfoRoomPropertyIfMaster();
                    VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                    Plugin.Instance.Config.Save();
                }

                y += 20f;
            }

            private static void DrawToggleButton(float x, ref float y, float width, float height, string label, ConfigEntry<bool> entry)
            {
                if (entry == null) return;

                if (ModCompat.TryGetYieldStatus(entry, out string ownerShort, out bool isOverridden, out bool isStartupOnly))
                {
                    GUI.color = isOverridden
                        ? new Color(1.0f, 0.78f, 0.30f, 1.0f)
                        : new Color(0.68f, 0.68f, 0.60f, 0.86f);

                    string yieldLabel;
                    if (isOverridden)
                    {
                        if (!_toggleOverrideLabelCache.TryGetValue(entry, out yieldLabel))
                        {
                            if (_toggleOverrideLabelCache.Count > 64) _toggleOverrideLabelCache.Clear();
                            string raw = "[OVERRIDE] " + label;
                            yieldLabel = raw.Length > 64 ? raw.Substring(0, 61) + "..." : raw;
                            _toggleOverrideLabelCache[entry] = yieldLabel;
                        }
                    }
                    else
                    {
                        if (!_toggleYieldedLabelCache.TryGetValue(entry, out yieldLabel))
                        {
                            if (_toggleYieldedLabelCache.Count > 64) _toggleYieldedLabelCache.Clear();
                            string raw = "[YIELDED: " + ownerShort + "] " + label;
                            yieldLabel = raw.Length > 64 ? raw.Substring(0, 61) + "..." : raw;
                            _toggleYieldedLabelCache[entry] = yieldLabel;
                        }
                    }

                    if (GUI.Button(new Rect(x, y, width, height - 2f), yieldLabel))
                    {
                        if (isStartupOnly)
                        {
                            ShowToast(ModCompat.LegacyBepInExBlockedNativeDetours
                                ? "Win64 Native AI Detours disabled on legacy BepInEx (<= be.755) for crash safety. Upgrade to BepInEx 6.0.0-be.791+ to re-enable."
                                : $"Win64 Native AI Detours auto-disabled for {ownerShort} crash safety. Turn OFF Auto-Mod Compatibility and restart to force NativeDetours.");
                        }
                        else if (ModCompat.ToggleSessionOverride(entry, out string toggledOwner, out bool nowOverridden))
                        {
                            if (nowOverridden && !entry.Value)
                            {
                                entry.Value = true;
                                Plugin.Instance.Config.Save();
                            }
                            ShowToast(nowOverridden
                                ? $"Override ON: '{label}' forced active alongside {toggledOwner} (session only; click again to restore Auto-Yield)."
                                : $"Restored Auto-Yield to {toggledOwner} for '{label}'.");
                        }
                    }
                    y += height;
                    return;
                }

                bool val = entry.Value;
                GUI.color = val
                    ? new Color(0.45f, 0.95f, 0.52f, 1.0f)
                    : new Color(0.95f, 0.45f, 0.45f, 1.0f);

                string fullLabel;
                if (val)
                {
                    if (!_toggleOnLabelCache.TryGetValue(label, out fullLabel))
                    {
                        if (_toggleOnLabelCache.Count > 128) _toggleOnLabelCache.Clear();
                        fullLabel = "[ON]  " + label;
                        _toggleOnLabelCache[label] = fullLabel;
                    }
                }
                else
                {
                    if (!_toggleOffLabelCache.TryGetValue(label, out fullLabel))
                    {
                        if (_toggleOffLabelCache.Count > 128) _toggleOffLabelCache.Clear();
                        fullLabel = "[OFF] " + label;
                        _toggleOffLabelCache[label] = fullLabel;
                    }
                }

                if (GUI.Button(new Rect(x, y, width, height - 2f), fullLabel))
                {
                    entry.Value = !val;
                    AiCore.RefreshHotFlags();
                    Plugin.Instance.Config.Save();
                    if (entry == VisionConfig.EnableExtendedRoomNames && entry.Value)
                    {
                        VeteranAndTacticsPatches.ApplyExtendedRoomNameLimits();
                    }
                    else if (entry == VisionConfig.EnableHitchFlightRecorder ||
                             entry == VisionConfig.EnablePerformanceOverlay)
                    {
                        HitchProfiler.RefreshConfigState();
                    }
                    else if (entry == VisionConfig.EnableBotActionTrace)
                    {
                        BotActionTrace.RefreshConfigState();
                    }
                    else if (entry == VisionConfig.EnableBehaviorTelemetry)
                    {
                        BehaviorTelemetry.RefreshConfigState();
                    }
                    else if (entry == VisionConfig.EnableObjectiveTeamplayScoring ||
                             entry == VisionConfig.EnableMultiplayerBattleStatSyncFix ||
                             entry == VisionConfig.EnableMod)
                    {
                        if (entry == VisionConfig.EnableMod)
                        {
                            HitchProfiler.NotifyModToggled();
                            BehaviorTelemetry.NotifyModToggled();
                        }
                        VeteranAndTacticsPatches.SyncPtfoRoomPropertyIfMaster();
                    }
                    VeteranAndTacticsPatches.RefreshBottomLeftSquadRosterVisuals();
                }
                y += height;
            }

            private static void DrawCycleButton(float x, ref float y, float width, float height, string text, Color tint, Action onClick)
            {
                GUI.color = tint;
                if (GUI.Button(new Rect(x, y, width, height - 2f), text))
                {
                    onClick?.Invoke();
                    AiCore.RefreshHotFlags();
                    Plugin.Instance.Config.Save();
                }
                y += height;
            }
        }
    }
}
