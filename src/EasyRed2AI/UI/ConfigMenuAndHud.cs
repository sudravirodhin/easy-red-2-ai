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
        private static bool _uiHostInitAttempted;

        internal static void EnsureModUiHostAlive()
        {
            if (AiCore.IsUnityAlive(_uiHostInstance))
                return;

            try
            {
                if (!_uiHostInitAttempted)
                {
                    _uiHostInitAttempted = true;
                    if (!ClassInjector.IsTypeRegisteredInIl2Cpp<MpTransitionBannerBehaviour>())
                        ClassInjector.RegisterTypeInIl2Cpp<MpTransitionBannerBehaviour>();
                }

                var hostGo = new GameObject("BattleHardenedUiHost");
                UnityEngine.Object.DontDestroyOnLoad(hostGo);
                hostGo.hideFlags = HideFlags.HideAndDontSave;
                _uiHostInstance = hostGo.AddComponent<MpTransitionBannerBehaviour>();
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning($"EnsureModUiHostAlive skipped: {ex.Message}");
            }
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
                    $"Handles:{AiCore.ActiveSoldierHandlesCount}/{AiCore.ActiveVehicleHandlesCount} | MoveOvr:{AiCore.MoveOverridePreemptionsCount} | BotRPC:{AiCore.BotRpcBudgetGrantedCount}/{AiCore.BotRpcBudgetThrottledCount}{AiCore.GetCoopRpcTelemetrySuffix()} | NetFlush:{VeteranAndTacticsPatches.ScoreboardCoalescedFlushesCount} (Sup:{VeteranAndTacticsPatches.ScoreboardVanillaPacketsSuppressedCount}) | PatchErrs:{AiCore.TotalCaughtPatchExceptions} | Anoms[Z:{AiCore.AnomalyZombieCount} V:{AiCore.AnomalyVehicleStuckCount} P:{AiCore.AnomalyPrisonerCount} M:{AiCore.AnomalyMeleeCount}]{mpSbSummary}",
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
                    TryPollOnGuiKeyDownEvent(curEv, inBattle: true);

                    bool menuOpen = _showConfigMenu || _showDogTagArchive || _showMapPicker || _showFieldGuideModal;
                    if (!menuOpen && ModCompat.IsDeathScreenEffectActive())
                        return;

                    bool isRepaint = curEv != null && curEv.type == EventType.Repaint;
                    if (!menuOpen && !isRepaint)
                        return;

                    float uNow = AiCore.FastUnscaledTime;
                    bool modOn = VisionConfig.EnableMod.Value;
                    bool hasToast = uNow < _toastExpireTime && !string.IsNullOrEmpty(_toastMessage);
                    bool hasDeathBanner = modOn &&
                                          VisionConfig.EnableDeathScreenAttribution.Value &&
                                          uNow < VeteranAndTacticsPatches.ActiveDeathAttributionExpireTime &&
                                          !string.IsNullOrEmpty(VeteranAndTacticsPatches.ActiveDeathAttributionText);
                    bool hasSpecHud = VeteranAndTacticsPatches.HasActiveSpectatorImGuiOverlay;
                    bool hasPerfOverlay = HitchProfiler.PerfOverlayActive;
                    bool hasHqMap = !menuOpen &&
                                    modOn &&
                                    VisionConfig.EnableRadioMapHqOverlay.Value &&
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

            private static float ComputeConfigPanelHeight(int tabIndex, float rowH, float headerTopOffset, float conflictH)
            {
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

                bool hasHealthWarn = !string.IsNullOrEmpty(Plugin.StartupHealthWarning);
                float warnBarOffset = hasHealthWarn ? 26f : 0f;
                float panelW = 1020f;
                float colW = 482f;
                float rowH = 23f;
                float headerTopOffset = (ModCompat.DetectedOtherModCount > 0 ? 96f : 74f) + warnBarOffset;

                GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                GUIStyle btn = GUI.skin != null ? GUI.skin.button : null;

                string t5Conflict = string.Empty;
                float conflictH = 0f;
                if (_activeConfigTab == 4)
                {
                    KeyCode t5CfgKey = VisionConfig.ConfigMenuHotkey != null ? VisionConfig.ConfigMenuHotkey.Value : KeyCode.F6;
                    KeyCode t5MpKey = VisionConfig.MapPickerHotkey != null ? VisionConfig.MapPickerHotkey.Value : KeyCode.F5;
                    KeyCode tab5DtKey = VisionConfig.DogTagArchiveHotkey != null ? VisionConfig.DogTagArchiveHotkey.Value : KeyCode.F7;
                    bool t5DbgOn = VisionConfig.EnableDebugHotkeys == null || VisionConfig.EnableDebugHotkeys.Value;
                    t5Conflict = ModCompat.BuildActiveHotkeyConflictsBanner(t5CfgKey, t5MpKey, tab5DtKey, t5DbgOn);
                    conflictH = MeasureTab4ConflictHeight(t5Conflict, colW, lbl);
                }

                float panelH = ComputeConfigPanelHeight(_activeConfigTab, rowH, headerTopOffset, conflictH);
                if (panelH > virtualH - 16f)
                {
                    rowH = 21f;
                    panelH = ComputeConfigPanelHeight(_activeConfigTab, rowH, headerTopOffset, conflictH);
                    if (panelH > virtualH - 16f)
                    {
                        rowH = 19f;
                        panelH = Mathf.Min(virtualH - 16f, ComputeConfigPanelHeight(_activeConfigTab, rowH, headerTopOffset, conflictH));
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

                    float tabY = panelY + 38f + warnBarOffset;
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

                    float colLeftX = panelX + 20f;
                    float colRightX = panelX + 518f;
                    float startY = panelY + 74f + warnBarOffset;
                    if (ModCompat.DetectedOtherModCount > 0)
                    {
                        float bannerY = panelY + 68f + warnBarOffset;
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

                        startY = panelY + 96f + warnBarOffset;
                    }
                    float yL = startY;
                    float yR = startY;

                    DrawTabSections(_activeConfigTab, colLeftX, colRightX, colW, rowH, ref yL, ref yR);
                    if (_activeConfigTab == 4)
                    {
                        DrawTab4LeftFooter(colLeftX, ref yL, colW);
                        DrawTab4RightFooter(colRightX, ref yR, colW, t5Conflict, conflictH);
                    }

                    // Bottom Action Buttons (4 balanced buttons across panelW = 1020f)
                    float bottomY = panelY + panelH - 38f;
                    GUI.color = new Color(0.75f, 0.90f, 1.0f, 1.0f);
                    if (GUI.Button(new Rect(panelX + 20f, bottomY, 236f, 26f), $"Reload .cfg ({FormatDebugHotkeyLabel(KeyCode.F9)})"))
                    {
                        Plugin.Instance.Config.Reload();
                        ModCompat.RefreshActiveMask();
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

            private static void EnsureDescriptorUiCache()
            {
                if (_cachedSectionRows != null && ReferenceEquals(_cachedDescriptorBindMarker, VisionConfig.EnableMod))
                    return;

                _cachedDescriptorBindMarker = VisionConfig.EnableMod;
                _cachedSectionRows = FeatureRegistry.BuildSectionRows();
                _cachedSectionBundles = FeatureRegistry.BuildSectionBundles(_cachedSectionRows);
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
                    Plugin.Instance.Config.Save();
                }
                y += height;
            }
        }
    }

    public static partial class VeteranAndTacticsPatches
    {
        private static float _nextStateCleanupTime;

        // Procedural 32x32 chevron textures for Tier 1 (^), Tier 2 (^^), Tier 3 (^^^ â˜…)
        private static Texture2D _texVet1;
        private static Texture2D _texVet2;
        private static Texture2D _texVet3;

        private static void EnsureBadgeTextures()
        {
            if (_texVet1 != null && _texVet2 != null && _texVet3 != null)
                return;

            _texVet1 = CreateChevronTexture(1, new Color(0.90f, 0.72f, 0.38f, 0.95f), false);
            _texVet2 = CreateChevronTexture(2, new Color(0.88f, 0.93f, 1.00f, 0.95f), false);
            _texVet3 = CreateChevronTexture(3, new Color(1.00f, 0.84f, 0.15f, 1.00f), true);
        }

        private static Texture2D CreateChevronTexture(int chevrons, Color mainColor, bool drawStar)
        {
            const int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            Color clear = new Color(0f, 0f, 0f, 0f);
            Color outline = new Color(0.08f, 0.08f, 0.08f, 0.88f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    tex.SetPixel(x, y, clear);
                }
            }

            for (int c = 0; c < chevrons; c++)
            {
                int apexY = 26 - (c * 7);
                for (int dx = -10; dx <= 10; dx++)
                {
                    int x = 16 + dx;
                    int yCenter = apexY - (Mathf.Abs(dx) * 6) / 10;

                    for (int dy = -2; dy <= 2; dy++)
                    {
                        int y = yCenter + dy;
                        if (x >= 1 && x < size - 1 && y >= 1 && y < size - 1)
                        {
                            if (Mathf.Abs(dy) == 2 || Mathf.Abs(dx) == 10)
                            {
                                if (tex.GetPixel(x, y).a < 0.5f)
                                    tex.SetPixel(x, y, outline);
                            }
                            else
                            {
                                tex.SetPixel(x, y, mainColor);
                            }
                        }
                    }
                }
            }

            if (drawStar)
            {
                int cx = 16;
                int cy = 5;
                for (int dy = -3; dy <= 3; dy++)
                {
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        int manhattan = Mathf.Abs(dx) + Mathf.Abs(dy);
                        if (manhattan <= 2)
                            tex.SetPixel(cx + dx, cy + dy, mainColor);
                        else if (manhattan == 3)
                            tex.SetPixel(cx + dx, cy + dy, outline);
                    }
                }
            }

            tex.Apply();
            return tex;
        }

        private static readonly StringBuilder _specSb = new StringBuilder(384);
        private static Soldier _specTargetSoldier;
        private static IntPtr _specTargetPtr;
        private static IntPtr _lastFormattedSpecPtr;
        private static float _specTargetHoldUntil;
        private static float _nextSpecFormatTime;
        private static bool _specHasValidTarget;
        private static bool _specIsFreeCamera;
        private static bool _specTargetInDistress;
        private static bool _specTargetIsFriendly = true;
        private static string _specHeaderLine = "";
        private static string _specGoapLine = "";
        private static string _specVitalsLine = "";

        internal static bool HasActiveSpectatorImGuiOverlay =>
            _specCommandNetActive ||
            (VisionConfig.EnableSpectatorBotInspector.Value &&
             _specIsFreeCamera &&
             ActiveSpectatorHudMode == SpectatorTacticalHudMode.FullTactical);

        internal static void DrawSpectatorBotInspectorGui(float virtualW, float virtualH, float toastBottomY)
        {
            if (ActiveSpectatorHudMode == SpectatorTacticalHudMode.CommandNetOverview)
            {
                DrawSpectatorCommandNetHudCard(virtualW, virtualH, toastBottomY);
                return;
            }

            if (!VisionConfig.EnableSpectatorBotInspector.Value ||
                !_specIsFreeCamera ||
                (MiniMapGUI.MiniMapOpened || ModCompat.IsImmersiveHudMapOpen()) ||
                ActiveSpectatorHudMode != SpectatorTacticalHudMode.FullTactical)
            {
                return;
            }

            // Subtle minimal reticle pip in Free Camera so hovering a specific bot is effortless
            DrawSpectatorCenterReticle(
                virtualW * 0.5f,
                virtualH * 0.5f,
                _specHasValidTarget
                    ? new Color(1.0f, 0.22f, 0.88f, 0.92f)
                    : new Color(0.92f, 0.96f, 1.0f, 0.45f),
                _specHasValidTarget);

            if (!_specHasValidTarget || string.IsNullOrEmpty(_specHeaderLine))
            {
                GUI.color = Color.white;
                return;
            }

            // Anchor at Top-Center right beneath the Objective Bar so it NEVER overlaps bottom-center "Free Camera"!
            float cardW = Mathf.Min(virtualW - 48f, 960f);
            float cardH = 74f;
            float cardX = (virtualW - cardW) * 0.5f;
            float cardY = toastBottomY > 0f ? Mathf.Max(68f, toastBottomY + 8f) : 68f;

            GUI.color = new Color(0.04f, 0.05f, 0.07f, 0.90f);
            GUI.Box(new Rect(cardX, cardY, cardW, cardH), "");
            GUI.Box(new Rect(cardX + 2f, cardY + 2f, cardW - 4f, cardH - 4f), "");

            Color specTeamCol = _specTargetIsFriendly ? MissionTask.BLUE_MISSION_TEXT : MissionTask.RED_MISSION_TEXT;
            specTeamCol.a = 1.0f;
            GUI.color = specTeamCol;
            GUI.DrawTexture(new Rect(cardX + 2f, cardY + 2f, cardW - 4f, 3f), Texture2D.whiteTexture);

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
            }

            if (lbl != null)
            {
                lbl.fontSize = 14;
                lbl.fontStyle = FontStyle.Bold;
            }
            Color specHdrCol = Color.Lerp(specTeamCol, Color.white, 0.25f);
            specHdrCol.a = 1.0f;
            GUI.color = specHdrCol;
            GUI.Label(new Rect(cardX + 14f, cardY + 5f, cardW - 28f, 21f), _specHeaderLine);

            if (lbl != null)
            {
                lbl.fontSize = 13;
                lbl.fontStyle = FontStyle.Normal;
            }
            GUI.color = new Color(1.0f, 0.90f, 0.42f, 1.0f);
            GUI.Label(new Rect(cardX + 14f, cardY + 27f, cardW - 28f, 20f), _specGoapLine);

            GUI.color = _specTargetInDistress
                ? new Color(1.0f, 0.78f, 0.56f, 0.98f)
                : new Color(0.88f, 0.91f, 0.95f, 0.98f);
            GUI.Label(new Rect(cardX + 14f, cardY + 48f, cardW - 28f, 20f), _specVitalsLine);

            if (lbl != null)
            {
                lbl.fontSize = oldSize;
                lbl.fontStyle = oldStyle;
                lbl.alignment = oldAlign;
                lbl.wordWrap = oldWrap;
            }
            GUI.color = Color.white;
        }

        private static void UpdateSpectatorMarkersAndInspector(bool isFreeCamera, bool canShowOverlays)
        {
            bool allowFullTacticalOverlays = canShowOverlays &&
                                             ActiveSpectatorHudMode == SpectatorTacticalHudMode.FullTactical;
            _specIsFreeCamera = isFreeCamera && allowFullTacticalOverlays;
            if (!allowFullTacticalOverlays)
            {
                _specHasValidTarget = false;
                return;
            }

            AiCore.GetCachedSystemUiSettings(out _, out bool disable3DMarkers);
            bool wantVetIcons = VisionConfig.EnableMod.Value &&
                                VisionConfig.EnableVeteranSystem.Value &&
                                VisionConfig.ShowVeteran3DIcons.Value &&
                                !disable3DMarkers;
            bool wantInspector = VisionConfig.EnableSpectatorBotInspector.Value && isFreeCamera;
            if (!wantVetIcons && !wantInspector)
            {
                _specHasValidTarget = false;
                return;
            }

            Camera cam = ResourcesManager.mainCamera;
            if (cam == null)
                cam = Camera.main;
            if (cam == null || cam.transform == null)
            {
                _specHasValidTarget = false;
                return;
            }

            AiCore.EnsureWorldSnapshot();
            var wSoldiers = AiCore.WorldSoldiers;
            int wCount = AiCore.WorldSoldierCount;

            Vector3 camPos = cam.transform.position;
            Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            float maxHoverPx = Mathf.Max(28f, Screen.height * 0.13f);
            float stickyHoverPx = maxHoverPx * 1.35f;

            Soldier bestSoldier = null;
            float bestScorePx = float.MaxValue;
            float bestRawScreenDist = maxHoverPx;

            for (int i = 0; i < wCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref wSoldiers[i];
                if (sSnap.Ptr == IntPtr.Zero || sSnap.Ref == null)
                    continue;

                float worldDistSq = (sSnap.Pos - camPos).sqrMagnitude;
                if (worldDistSq > 145f * 145f)
                    continue;

                Vector3 chestPos = sSnap.Pos + new Vector3(0f, 1.35f, 0f);
                Vector3 sp = cam.WorldToScreenPoint(chestPos);
                if (sp.z <= 0.4f || sp.z > 145f)
                    continue;

                float dPx = Vector2.Distance(new Vector2(sp.x, sp.y), screenCenter);
                bool isCurrentTarget = _specTargetPtr != IntPtr.Zero && sSnap.Ptr == _specTargetPtr;
                float limitPx = isCurrentTarget ? stickyHoverPx : maxHoverPx;
                if (dPx > limitPx)
                    continue;

                float scorePx = (isCurrentTarget ? dPx * 0.76f : dPx) + sp.z * 0.18f;
                if (scorePx < bestScorePx)
                {
                    bestScorePx = scorePx;
                    bestRawScreenDist = dPx;
                    bestSoldier = sSnap.Ref;
                }
            }

            if (wantVetIcons && bestSoldier != null && bestSoldier.IsAlive)
            {
                int tier = GetVeteranTier(bestSoldier);
                if (tier > 0)
                {
                    Vector3 uiPos = bestSoldier.UINamePos();
                    if (!Marker3DGUI.IsOccluded(bestSoldier, 2, uiPos))
                    {
                        EnsureBadgeTextures();
                        Texture2D tex = tier == 1 ? _texVet1 : (tier == 2 ? _texVet2 : _texVet3);
                        if (tex != null)
                        {
                            float alpha = Mathf.Clamp01((1.0f - (bestRawScreenDist / stickyHoverPx)) * 1.6f) * 0.92f;
                            Marker3DGUI.Draw(bestSoldier, 77, tex, uiPos + new Vector3(0f, 0.26f, 0f), tier == 3 ? 18f : 15f, alpha);
                        }
                    }
                }
            }

            if (!wantInspector)
            {
                _specHasValidTarget = false;
                return;
            }

            float unscaledNow = Time.unscaledTime;
            if (bestSoldier != null && bestSoldier.IsAlive)
            {
                _specTargetSoldier = bestSoldier;
                _specTargetPtr = bestSoldier.Pointer;
                _specTargetHoldUntil = unscaledNow + 0.55f;
            }
            else if (_specTargetSoldier != null &&
                     _specTargetSoldier.Pointer != IntPtr.Zero &&
                     unscaledNow < _specTargetHoldUntil &&
                     !_specTargetSoldier.IsDead &&
                     _specTargetSoldier.IsAlive)
            {
                bestSoldier = _specTargetSoldier;
            }
            else
            {
                _specHasValidTarget = false;
                _specTargetSoldier = null;
                _specTargetPtr = IntPtr.Zero;
                _lastFormattedSpecPtr = IntPtr.Zero;
                return;
            }

            _specHasValidTarget = true;
            if (_lastFormattedSpecPtr == bestSoldier.Pointer &&
                unscaledNow < _nextSpecFormatTime &&
                _nextSpecFormatTime - unscaledNow <= 2.0f)
            {
                return;
            }

            _lastFormattedSpecPtr = bestSoldier.Pointer;
            _nextSpecFormatTime = unscaledNow + 0.12f;
            FormatSpectatorBotCardStrings(bestSoldier);
        }

        private static void FormatSpectatorBotCardStrings(Soldier s)
        {
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            int botId = h != null ? h.DiagId : 0;
            Squad sq = s.joinedSquad;
            int sqId = sq != null ? AiCore.GetSquadDiagId(sq.Pointer) : 0;

            string rawName = s.name_surname ?? "Soldier";
            int bIdx = rawName.IndexOf(" [", StringComparison.Ordinal);
            if (bIdx > 0)
                rawName = rawName.Substring(0, bIdx);

            string fac = AiCore.GetCachedFaction(s);
            string displayFac = AiCore.FormatFactionWithAlliance(fac);
            SoldierPersonality pers = GetPersonality(s);
            string roleStr = GetPersonalityShortLabel(pers);
            string classLabel = AiCore.GetSoldierClassLabel(s);
            string sqName = (sq != null && !string.IsNullOrEmpty(sq.squadName)) ? sq.squadName.Trim() : null;
            int vetTier = GetVeteranTier(s);
            int vetPct = Mathf.RoundToInt(GetVeterancy01(s) * 100f);
            string vetLabel = vetTier == 0 ? "Recruit" : (vetTier == 1 ? "Vet I" : (vetTier == 2 ? "Vet II" : "Vet III \u2605"));

            // Line 1: Header (Bot# matching BotActionTrace.jsonl, Squad#, Name, Faction, Class (Personality), Veterancy)
            _specSb.Length = 0;
            _specSb.Append("[Bot #").Append(botId);
            if (sqId > 0)
            {
                _specSb.Append(" | Sq#").Append(sqId);
                if (!string.IsNullOrEmpty(sqName))
                    _specSb.Append(" '").Append(sqName.Length > 10 ? sqName.Substring(0, 10) : sqName).Append('\'');
            }
            _specSb.Append("]  ").Append(rawName)
                   .Append("  \u2022  ").Append(string.IsNullOrEmpty(displayFac) ? "Unknown" : displayFac)
                   .Append("  \u2022  ").Append(classLabel).Append(" (").Append(roleStr).Append(')')
                   .Append("  \u2022  ").Append(vetLabel).Append(" (").Append(vetPct).Append("%)");
            if (s.IsPlayer())
                _specSb.Append("  [PLAYER]");
            if (!s.IsPlayer() && s.IsSquadLeader() && classLabel.IndexOf("Leader", StringComparison.OrdinalIgnoreCase) < 0)
                _specSb.Append("  [SL]");
            if (s.IsRadioman() && classLabel.IndexOf("Radio", StringComparison.OrdinalIgnoreCase) < 0)
                _specSb.Append("  [RADIO]");
            if (HasSoldierRisenToOccasion(s))
                _specSb.Append("  [RALLIED SL]");
            if (sq != null &&
                sq.Pointer != IntPtr.Zero &&
                _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard spB) &&
                Time.time < spB.LeaderShockUntil)
            {
                _specSb.Append("  [SL SHOCK]");
            }
            _specHeaderLine = _specSb.ToString();

            // Line 2: 3-Tier GOAP Plan / Vehicle State
            _specSb.Length = 0;
            if (s.IsOnVehicle())
            {
                Vehicle veh = s.GetCurrentVehicle();
                string vName = (veh != null && !string.IsNullOrEmpty(veh.name)) ? veh.name : "Vehicle";
                int cloneIdx = vName.IndexOf("(Clone)", StringComparison.Ordinal);
                if (cloneIdx > 0)
                    vName = vName.Substring(0, cloneIdx);
                _specSb.Append("Mounted: ").Append(vName);
                if (sq != null)
                    _specSb.Append("  |  Squad Order: ").Append(sq.order.ToString());
                if (veh != null && veh.IsDisabled())
                    _specSb.Append("  [VEHICLE DISABLED]");
            }
            else if (h != null && h.IsRetreatDespawning)
            {
                _specSb.Append("State: RETREATED TO REAR (Despawning)");
            }
            else if (AiCore.IsTrueSurrenderedPrisoner(s, h))
            {
                _specSb.Append("State: SURRENDERED (Awaiting Comrade Liberation)");
            }
            else if (!VisionConfig.EnableMod.Value)
            {
                if (sq != null)
                    _specSb.Append("Squad: ").Append(sq.order.ToString()).Append("  |  ");
                _specSb.Append("GOAP: [VANILLA ER2 AI \u2014 Mod Disabled via F8]");
            }
            else if (VisionConfig.EnableEmergentDecisionEngine.Value && h != null && h.Emergent.HasDecision)
            {
                ref var ed = ref h.Emergent.CurrentDecision;
                EmergentRuntimeBridge.GetSquadDirectiveForSpectator(sq, out var sqDir, out var balkReason, out _);
                _specSb.Append("[Emergent] T2:").Append(sqDir.ToString());
                if (balkReason != EmergentEngine.Tier2BalkReason.None)
                    _specSb.Append('(').Append(balkReason.ToString()).Append(')');
                _specSb.Append("  |  H:").Append(ed.TotalHarm.ToString("0.00"))
                       .Append("(n:").Append(ed.HarmNow.ToString("0.00"))
                       .Append(",p:").Append(ed.HarmProj.ToString("0.00")).Append(')')
                       .Append(" W:").Append(ed.WinUrgency.ToString("0.00"))
                       .Append(" CanH:").Append(ed.CanHarm.ToString("0.00"))
                       .Append("  |  Act:").Append(EmergentEngine.GetActionShortName(ed.Step0))
                       .Append('(').Append(ed.Score >= 0f ? "+" : "").Append(ed.Score.ToString("0.00")).Append(')');
                if (ed.Step1 != EmergentEngine.EmergentActionId.None)
                    _specSb.Append(" -> ").Append(EmergentEngine.GetActionShortName(ed.Step1));
                else if (ed.RunnerUp != EmergentEngine.EmergentActionId.None)
                    _specSb.Append(" > ").Append(EmergentEngine.GetActionShortName(ed.RunnerUp)).Append('(').Append(ed.RunnerUpScore.ToString("0.00")).Append(')');
                if (ed.Reflex != EmergentEngine.EmergentReflexKind.None)
                    _specSb.Append("  [REFLEX:").Append(EmergentEngine.GetReflexShortName(ed.Reflex)).Append(']');
                if (Time.time < h.Goap.Plan.PlanExpireTime && h.Goap.Plan.IsEvacuatingBailedCrew)
                    _specSb.Append("  [EVAC CREW]");
                else if (s.IsCharging())
                    _specSb.Append("  [CHARGE!]");
                if (h.MoveOverride.Kind > AiCore.BotMoveOverrideKind.GoapAction &&
                    Time.time < h.MoveOverride.ExpireTime)
                {
                    _specSb.Append("  [OVR:").Append(AiCore.GetMoveOverrideShortLabel(h.MoveOverride.Kind)).Append(']');
                }
            }
            else
            {
                if (sq != null)
                    _specSb.Append("Squad: ").Append(sq.order.ToString()).Append("  |  ");
                _specSb.Append(s.IsCharging() ? "[Emergent] SquadChargeAssault" : "[Emergent] Pending / NativeSquadCombat");
                if (h != null && Time.time < h.Goap.Plan.PlanExpireTime && h.Goap.Plan.IsEvacuatingBailedCrew)
                    _specSb.Append("  [EVAC CREW]");
                if (h != null &&
                    h.MoveOverride.Kind > AiCore.BotMoveOverrideKind.GoapAction &&
                    Time.time < h.MoveOverride.ExpireTime)
                {
                    _specSb.Append("  [OVR:").Append(AiCore.GetMoveOverrideShortLabel(h.MoveOverride.Kind)).Append(']');
                }
            }
            _specGoapLine = _specSb.ToString();

            // Line 3: Live Vitals, Cover, Suppression, Bleed/Bandage, Weapon & Threat Distances
            float supp = s.GetSuppressionValue();
            bool bleeding = s.isBleeding || s.GetBleedValue() > 0.01f;
            _specTargetInDistress = bleeding || supp >= 35f;
            BattleData specBd = BattleManager.GetCurrentBattleData();
            string specRefFac = ResolveYellowSideFaction(specBd, out _);
            _specTargetIsFriendly = string.IsNullOrEmpty(specRefFac) || AiCore.AreSameSideFactions(fac, specRefFac);
            bool hasBandage = s.inventory != null && s.inventory.FindItemOfType<VirtualBandages>() != null;

            GenericGun heldGun = s.GetHeldGun();
            string wepName = "Unarmed";
            int ammoCount = -1;
            if (heldGun != null)
            {
                wepName = !string.IsNullOrEmpty(heldGun.name) ? heldGun.name : "Firearm";
                int cIdx = wepName.IndexOf("(Clone)", StringComparison.Ordinal);
                if (cIdx > 0)
                    wepName = wepName.Substring(0, cIdx);
                if (wepName.Length > 18)
                    wepName = wepName.Substring(0, 18);
                ammoCount = heldGun.GetCurrentAmmoCount();
            }

            SoldierAI ai = h != null && h.Ai != null ? h.Ai : s.aiController;
            float enemyDist = (ai != null && AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero) ? ai.distFromTarget : -1f;
            Vector3 myPos = (h != null && h.Tr != null) ? h.Tr.position : Vector3.zero;
            if (!VisionPatches.TryGetNearestEnemyGunfire(myPos, fac, 35.0f, 3.0f, out float gfDist))
                gfDist = -1f;

            _specSb.Length = 0;
            _specSb.Append("Pose: ").Append(s.m_pose.ToString())
                   .Append("  |  Cover: ").Append(s.IsOnCover() ? "YES" : "NO")
                   .Append("  |  Supp: ").Append(Mathf.RoundToInt(supp))
                   .Append("  |  Bleed: ").Append(bleeding ? "YES" : "NO")
                   .Append(hasBandage ? " (Bnd:Y)" : " (Bnd:N)")
                   .Append("  |  Wep: ").Append(wepName);
            if (ammoCount >= 0)
                _specSb.Append(" (").Append(ammoCount).Append(')');

            _specSb.Append("  |  Enemy: ");
            if (enemyDist >= 0f)
                _specSb.Append(Mathf.RoundToInt(enemyDist)).Append('m');
            else
                _specSb.Append("--");

            _specSb.Append("  |  Gunfire: ");
            if (gfDist >= 0f)
                _specSb.Append(Mathf.RoundToInt(gfDist)).Append('m');
            else
                _specSb.Append("--");

            if (VisionConfig.EnableEmergentDecisionEngine.Value && h != null && h.Emergent.WeightsInitialized)
            {
                _specSb.Append("  |  Ind:").Append(h.Emergent.Weights.Individualism.ToString("0.00"))
                       .Append(" Risk:").Append(h.Emergent.Weights.RiskThreshold.ToString("0.00"));
            }

            _specVitalsLine = _specSb.ToString();
        }

        private static Soldier _cachedVetHoverFriendly;
        private static float _cachedVetHoverAlpha;
        private static float _nextVetHoverScanTime;

        private struct SquadNameDrawCandidate
        {
            public IntPtr Ptr;
            public Soldier Ref;
            public string DisplayName;
            public Vector3 ScreenPos;
            public float DistAlpha;
        }
        private static readonly SquadNameDrawCandidate[] _squadNameDrawScratch = new SquadNameDrawCandidate[16];

        public static void RenderVeteran3DMarkersAndCleanup()
        {
            bool modEnabled = VisionConfig.EnableMod.Value;
            if (modEnabled)
            {
                if (VisionConfig.EnableDeathScreenAttribution.Value)
                    MaintainInstantDeathPanel();

                float cleanupNow = AiCore.FastTime;
                if ((cleanupNow > _nextStateCleanupTime || cleanupNow + 2.0f < _nextStateCleanupTime) && AiCore.TryClaimHeavyFrameWorkSlot())
                {
                    _nextStateCleanupTime = cleanupNow + 2.0f;
                    CleanupDictionaries(false);
                }
            }

            MaintainSpectatorHudVisibility();

            if (IsSpectatorCameraModeActive(out bool isFreeCamera, out bool specGuiVisible))
            {
                UpdateAndRenderSpectatorCommandNet3D(isFreeCamera, specGuiVisible);
                UpdateSpectatorMarkersAndInspector(isFreeCamera, specGuiVisible);
                return;
            }

            _specHasValidTarget = false;
            _specIsFreeCamera = false;
            _specCommandNetActive = false;
            _cmdNetHasHoveredSquad = false;

            if (!modEnabled || !VisionConfig.EnableVeteranSystem.Value || !VisionConfig.ShowVeteran3DIcons.Value)
            {
                _cachedVetHoverFriendly = null;
                _cachedVetHoverAlpha = 0f;
                return;
            }

            PlayerController pc = PlayerController.currentController;
            if (!AiCore.IsUnityAlive(pc))
            {
                _cachedVetHoverFriendly = null;
                _cachedVetHoverAlpha = 0f;
                return;
            }
            Soldier player = pc.ControlledCharacter;
            if (!AiCore.IsUnityAlive(player) || !AiCore.IsAliveFast(player))
            {
                _cachedVetHoverFriendly = null;
                _cachedVetHoverAlpha = 0f;
                return;
            }

            AiCore.GetCachedSystemUiSettings(out bool enableGui, out bool disable3DMarkers);
            if (!enableGui || disable3DMarkers)
            {
                return;
            }

            if (pc.IsAiming && !pc.IsLimitedAiming)
            {
                _cachedVetHoverFriendly = null;
                _cachedVetHoverAlpha = 0f;
                return;
            }

            float unscaledNow = AiCore.FastUnscaledTime;
            if (unscaledNow >= _nextVetHoverScanTime || unscaledNow < _nextVetHoverScanTime - 2.0f)
            {
                _nextVetHoverScanTime = unscaledNow + 0.066f;
                _cachedVetHoverFriendly = null;
                _cachedVetHoverAlpha = 0f;

                var cursorSoldiers = pc.cursorSoldiers;
                if (cursorSoldiers != null && cursorSoldiers.Count > 0)
                {
                    Camera cam = ResourcesManager.mainCamera;
                    float maxHoverRadius = AiCore.FastScreenHeight * 0.20f;
                    if (AiCore.IsUnityAlive(cam) && maxHoverRadius > 1f)
                    {
                        Vector2 screenCenter = pc.screenCenter;
                        Soldier bestHoveredFriendly = null;
                        float bestAlpha = 0f;
                        string playerFac = AiCore.GetCachedFaction(player);
                        bool playerOnVeh = AiCore.IsOnVehicleFast(player);

                        int count = cursorSoldiers.Count;
                        for (int i = 0; i < count; i++)
                        {
                            CursorSoldierData csd = cursorSoldiers[i];
                            if (csd == null) continue;
                            Soldier s = csd.soldier;
                            if (!AiCore.IsUnityAlive(s) || !AiCore.IsAliveFast(s) || s.Pointer == player.Pointer) continue;

                            if (!AiCore.AreSameSideFactions(playerFac, AiCore.GetCachedFaction(s)))
                                continue;

                            if (playerOnVeh && AiCore.IsOnVehicleFast(s))
                                continue;

                            Vector3 uiPos = s.UINamePos();
                            if (Marker3DGUI.IsOccluded(s, 2, uiPos))
                                continue;

                            Vector3 screenPos3 = cam.WorldToScreenPoint(uiPos);
                            if (screenPos3.z <= 0f)
                                continue;

                            float dx = screenPos3.x - screenCenter.x;
                            float dy = screenPos3.y - screenCenter.y;
                            float distToCursor = AiCore.Sqrt(dx * dx + dy * dy);
                            float alpha = (1.0f - (distToCursor / maxHoverRadius)) * 2.0f;
                            if (alpha > bestAlpha)
                            {
                                bestAlpha = alpha;
                                bestHoveredFriendly = s;
                            }
                        }

                        _cachedVetHoverFriendly = bestHoveredFriendly;
                        _cachedVetHoverAlpha = bestAlpha;
                    }
                }
            }

            Soldier hoveredFriendly = _cachedVetHoverFriendly;
            if (!ReferenceEquals(hoveredFriendly, null) &&
                AiCore.IsUnityAlive(hoveredFriendly) &&
                AiCore.IsAliveFast(hoveredFriendly) &&
                _cachedVetHoverAlpha > 0.05f)
            {
                int tier = GetVeteranTier(hoveredFriendly);
                if (tier > 0)
                {
                    EnsureBadgeTextures();
                    Texture2D tex = tier == 1 ? _texVet1 : (tier == 2 ? _texVet2 : _texVet3);
                    if (AiCore.IsUnityAlive(tex))
                    {
                        Vector3 uiNamePos = hoveredFriendly.UINamePos();
                        Vector3 badgeWorldPos = AiCore.Vec3(uiNamePos.x, uiNamePos.y + 0.26f, uiNamePos.z);
                        float clampedAlpha = AiCore.Clamp01(_cachedVetHoverAlpha) * 0.92f;
                        float iconSize = tier == 3 ? 18f : 15f;
                        Marker3DGUI.Draw(hoveredFriendly, 77, tex, badgeWorldPos, iconSize, clampedAlpha);
                    }
                }
            }
        }

        private static bool IsSoldierInSameControlledVehicle(AiCore.SoldierFastHandles sh, bool isOnVehicle, IntPtr controlledVehPtr, float now)
        {
            if (controlledVehPtr == IntPtr.Zero || !isOnVehicle || sh == null)
                return false;
            AiCore.VehicleFastHandles svh = AiCore.GetCachedCurrentVehicleHandles(sh, now);
            return svh != null && svh.Ptr == controlledVehPtr;
        }

        public static void DrawInWorldSquadMemberNames()
        {
            int candCount = 0;
            try
            {
                if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableInWorldSquadMemberNames.Value)
                    return;

                Event ev = Event.current;
                if (ev == null || ev.type != EventType.Repaint)
                    return;

                AiCore.GetCachedSystemUiSettings(out bool enableGui, out bool disable3DMarkers);
                if (IsSpectatorCameraModeActive(out _, out _) || !enableGui || disable3DMarkers)
                {
                    return;
                }

                AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
                PlayerController pc = lp.Controller;
                if (!AiCore.IsUnityAlive(pc))
                    return;

                if (Pause.isPaused || InventoryPanel.isOpen || MiniMapGUI.MiniMapOpened || ModCompat.IsImmersiveHudMapOpen() || Corvostudio.GUI.RadioMenu.isOpened)
                    return;

                if (pc.IsAiming || pc.IsLimitedAiming)
                    return;

                Soldier player = lp.HasPlayer ? lp.Soldier : null;
                if (!AiCore.IsUnityAlive(player))
                    return;

                float now = AiCore.FastTime;
                AiCore.SoldierFastHandles playerH = lp.SoldierHandles;
                Squad playerSquad = lp.Squad;
                if (playerSquad == null || lp.SquadPtr == IntPtr.Zero)
                    return;

                var cursorSoldiers = pc.cursorSoldiers;
                if (cursorSoldiers == null || cursorSoldiers.Count == 0)
                    return;

                Camera cam = ResourcesManager.mainCamera;
                if (!AiCore.IsUnityAlive(cam))
                    return;

                IntPtr playerPtr = player.Pointer;
                IntPtr playerSquadPtr = lp.SquadPtr;
                bool playerOnVehicle = AiCore.IsOnVehicleFast(player);
                Vehicle controlledVeh = lp.ControlledVehicle;
                IntPtr controlledVehPtr = AiCore.IsUnityAlive(controlledVeh) ? controlledVeh.Pointer : IntPtr.Zero;
                Vector2 screenCenter = pc.screenCenter;
                float screenW = AiCore.FastScreenWidth;
                float screenH = AiCore.FastScreenHeight;
                float maxHoverRadius = screenH * 0.40f;

                // Pass 1: Screen only eligible local squadmates and frustum/distance-cull BEFORE Marker3DGUI.IsOccluded.
                IntPtr vanillaHoveredPtr = IntPtr.Zero;
                float bestVanillaDist = maxHoverRadius;
                int count = cursorSoldiers.Count;

                for (int i = 0; i < count && candCount < _squadNameDrawScratch.Length; i++)
                {
                    CursorSoldierData csd = cursorSoldiers[i];
                    if (csd == null) continue;
                    Soldier s = csd.soldier;
                    if (!AiCore.IsUnityAlive(s) || !AiCore.IsAliveFast(s) || s.Pointer == playerPtr || s.IsPlayer())
                        continue;

                    IntPtr sPtr = s.Pointer;
                    AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(s);
                    bool sOnVehicle = AiCore.IsOnVehicleFast(s);
                    if (playerOnVehicle && sOnVehicle)
                        continue;

                    Squad sq = sh != null ? AiCore.GetCachedSquad(sh, now) : s.joinedSquad;
                    if (sq == null || sq.Pointer != playerSquadPtr)
                        continue;

                    Vector3 uiPos = s.UINamePos();
                    Vector3 sp = cam.WorldToScreenPoint(uiPos);
                    if (sp.z <= 0.5f || sp.z > 65.0f)
                        continue;
                    if (sp.x < -160f || sp.x > screenW + 160f || sp.y < -60f || sp.y > screenH + 60f)
                        continue;

                    float distAlpha = AiCore.Clamp01((65.0f - sp.z) / 20.0f) * 0.88f;
                    if (distAlpha <= 0.05f)
                        continue;

                    if (Marker3DGUI.IsOccluded(s, 2, uiPos))
                        continue;

                    string dispName = sh != null ? sh.CachedFullName : null;
                    if (string.IsNullOrEmpty(dispName))
                    {
                        dispName = s.name_surname;
                        if (sh != null && !string.IsNullOrEmpty(dispName))
                            sh.CachedFullName = dispName;
                    }
                    if (string.IsNullOrEmpty(dispName))
                        continue;

                    _squadNameDrawScratch[candCount++] = new SquadNameDrawCandidate
                    {
                        Ptr = sPtr,
                        Ref = s,
                        DisplayName = dispName,
                        ScreenPos = sp,
                        DistAlpha = distAlpha
                    };

                    if (maxHoverRadius > 1f && !IsSoldierInSameControlledVehicle(sh, sOnVehicle, controlledVehPtr, now))
                    {
                        float dx = sp.x - screenCenter.x;
                        float dy = sp.y - screenCenter.y;
                        float distToCursor = AiCore.Sqrt(dx * dx + dy * dy);
                        if (distToCursor < bestVanillaDist)
                        {
                            bestVanillaDist = distToCursor;
                            vanillaHoveredPtr = sPtr;
                        }
                    }
                }

                if (candCount == 0)
                    return;

                // Pass 2: Only if one of our drawn squadmates sits inside vanilla's hover cone, check whether any
                // non-candidate soldier is closer to screenCenter (frustum + distance culled BEFORE IsOccluded).
                if (vanillaHoveredPtr != IntPtr.Zero && maxHoverRadius > 1f)
                {
                    for (int i = 0; i < count; i++)
                    {
                        CursorSoldierData csd = cursorSoldiers[i];
                        if (csd == null) continue;
                        Soldier s = csd.soldier;
                        if (!AiCore.IsUnityAlive(s) || !AiCore.IsAliveFast(s) || s.Pointer == playerPtr)
                            continue;

                        IntPtr sPtr = s.Pointer;
                        bool alreadyCandidate = false;
                        for (int c = 0; c < candCount; c++)
                        {
                            if (_squadNameDrawScratch[c].Ptr == sPtr)
                            {
                                alreadyCandidate = true;
                                break;
                            }
                        }
                        if (alreadyCandidate)
                            continue;

                        AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(s);
                        if (controlledVehPtr != IntPtr.Zero && AiCore.IsOnVehicleFast(s) &&
                            IsSoldierInSameControlledVehicle(sh, true, controlledVehPtr, now))
                        {
                            continue;
                        }

                        Vector3 uiPos = s.UINamePos();
                        Vector3 sp = cam.WorldToScreenPoint(uiPos);
                        if (sp.z <= 0f)
                            continue;

                        float dx = sp.x - screenCenter.x;
                        float dy = sp.y - screenCenter.y;
                        float distToCursor = AiCore.Sqrt(dx * dx + dy * dy);
                        if (distToCursor >= bestVanillaDist)
                            continue;

                        if (Marker3DGUI.IsOccluded(s, 2, uiPos))
                            continue;

                        vanillaHoveredPtr = IntPtr.Zero;
                        break;
                    }
                }

                GUIStyle lblStyle = GUI.skin != null ? GUI.skin.label : null;
                TextAnchor oldAlign = TextAnchor.UpperLeft;
                Color oldColor = GUI.color;
                bool restoredStyle = false;

                try
                {
                    for (int i = 0; i < candCount; i++)
                    {
                        ref readonly SquadNameDrawCandidate cand = ref _squadNameDrawScratch[i];
                        if (cand.Ptr == vanillaHoveredPtr)
                            continue;

                        if (!restoredStyle && lblStyle != null)
                        {
                            oldAlign = lblStyle.alignment;
                            lblStyle.alignment = TextAnchor.MiddleCenter;
                            restoredStyle = true;
                        }

                        if (AiCore.IsInjuredFast(cand.Ref) || cand.Ref.isBleeding)
                            GUI.color = new Color(1.0f, 0.42f, 0.42f, cand.DistAlpha);
                        else
                            GUI.color = new Color(0.58f, 1.0f, 0.64f, cand.DistAlpha);

                        Rect rect = new Rect(cand.ScreenPos.x - 150f, (screenH - cand.ScreenPos.y) - 25f, 300f, 50f);
                        GuiExtension.OutlinedLabel(rect, cand.DisplayName, 1);
                    }
                }
                finally
                {
                    if (restoredStyle && lblStyle != null)
                        lblStyle.alignment = oldAlign;
                    GUI.color = oldColor;
                }
            }
            catch { }
            finally
            {
                if (candCount > 0)
                    Array.Clear(_squadNameDrawScratch, 0, candCount);
            }
        }

        private static GameObject _squadHeaderGo;
        private static RectTransform _squadHeaderRect;
        private static Text _squadHeaderText;
        private static float _nextSquadRosterSyncCheckTime;

        public static void DetachSquadHeaderBeforeClear()
        {
            try
            {
                if (_squadHeaderRect != null)
                {
                    _squadHeaderRect.SetParent(null, false);
                }
                if (_squadHeaderGo != null && _squadHeaderGo.activeSelf)
                {
                    _squadHeaderGo.SetActive(false);
                }
            }
            catch { }
        }

        private static float _suppressSquadLayoutSnapUntil;

        private static bool AreSquadRowsDrifted(Transform panel, float rowHeight, float labelStartY)
        {
            if (panel == null)
                return false;

            float safeRowH = rowHeight > 1f ? rowHeight : 25.0f;
            int childCount = panel.childCount;
            int totalLabelCount = 0;
            int activeCount = 0;
            for (int i = 0; i < childCount; i++)
            {
                Transform child = panel.GetChild(i);
                if (child == null) continue;
                if (child.GetComponent<SquadSoldierLabel>() != null)
                {
                    totalLabelCount++;
                    if (child.gameObject.activeSelf)
                        activeCount++;
                }
            }
            if (activeCount <= 0 || totalLabelCount != activeCount)
                return false;

            int idx = 0;
            for (int i = 0; i < childCount; i++)
            {
                Transform child = panel.GetChild(i);
                if (child == null || !child.gameObject.activeSelf) continue;
                if (child.GetComponent<SquadSoldierLabel>() == null) continue;

                RectTransform rt = child.GetComponent<RectTransform>();
                float expectedY = (activeCount - idx) * safeRowH + labelStartY;
                if (rt != null && Mathf.Abs(rt.anchoredPosition.y - expectedY) > 1.5f)
                    return true;
                idx++;
            }
            return false;
        }

        public static void RefreshSquadHeaderLabel()
        {
            try
            {
                if (!VisionConfig.EnableMod.Value)
                {
                    if (_squadHeaderGo != null && _squadHeaderGo.activeSelf)
                        _squadHeaderGo.SetActive(false);
                    return;
                }

                PlayerGUI pgui = PlayerGUI.instance;
                if (pgui == null || pgui.squadGUI_Panel == null || pgui.squadLabelPrefab == null)
                    return;

                Transform panel = pgui.squadGUI_Panel;
                int childCount = panel.childCount;
                int memberLabelCount = 0;
                bool hasMeasuredTopRow = false;
                float maxActiveRowY = float.MinValue;
                for (int i = 0; i < childCount; i++)
                {
                    Transform child = panel.GetChild(i);
                    if (child == null || !child.gameObject.activeSelf) continue;
                    SquadSoldierLabel lbl = child.GetComponent<SquadSoldierLabel>();
                    if (lbl != null)
                    {
                        memberLabelCount++;
                        RectTransform rowRt = child.GetComponent<RectTransform>();
                        if (rowRt != null)
                        {
                            float rowY = rowRt.anchoredPosition.y;
                            if (lbl.name_surname != null && lbl.name_surname.enabled && lbl.name_surname.rectTransform != null)
                            {
                                float textOffY = lbl.name_surname.rectTransform.anchoredPosition.y;
                                if (textOffY > 0f)
                                    rowY += textOffY;
                            }
                            if (!hasMeasuredTopRow || rowY > maxActiveRowY)
                            {
                                maxActiveRowY = rowY;
                                hasMeasuredTopRow = true;
                            }
                        }
                    }
                }

                Squad guiSquad = PlayerGUI.GUISquad;
                if (guiSquad == null || guiSquad.Pointer == IntPtr.Zero)
                {
                    Soldier localSol = Soldier.CurrentControlledSoldierOrNull();
                    if (localSol != null)
                        guiSquad = localSol.joinedSquad;
                }

                if (memberLabelCount <= 0 || guiSquad == null || guiSquad.Pointer == IntPtr.Zero)
                {
                    if (_squadHeaderGo != null && _squadHeaderGo.activeSelf)
                        _squadHeaderGo.SetActive(false);
                    return;
                }

                RectTransform prefabRect = pgui.squadLabelPrefab.GetComponent<RectTransform>();
                if (prefabRect == null)
                    return;

                if (_squadHeaderGo == null || _squadHeaderRect == null || _squadHeaderText == null)
                {
                    SquadSoldierLabel prefabLbl = pgui.squadLabelPrefab.GetComponent<SquadSoldierLabel>();
                    Text templateText = prefabLbl != null ? prefabLbl.name_surname : null;
                    if (templateText == null || templateText.gameObject == null)
                        return;

                    _squadHeaderGo = UnityEngine.Object.Instantiate(templateText.gameObject, panel);
                    _squadHeaderGo.name = "BH_SquadHeaderLabel";
                    _squadHeaderRect = _squadHeaderGo.GetComponent<RectTransform>();
                    _squadHeaderText = _squadHeaderGo.GetComponent<Text>();
                    if (_squadHeaderRect == null || _squadHeaderText == null)
                        return;

                    _squadHeaderText.fontStyle = FontStyle.Bold;
                    _squadHeaderText.alignment = TextAnchor.MiddleLeft;
                    _squadHeaderText.horizontalOverflow = HorizontalWrapMode.Overflow;
                    _squadHeaderText.verticalOverflow = VerticalWrapMode.Overflow;
                    _squadHeaderText.raycastTarget = false;
                }

                if (_squadHeaderRect.parent != panel)
                {
                    _squadHeaderRect.SetParent(panel, false);
                }

                _squadHeaderRect.anchorMin = prefabRect.anchorMin;
                _squadHeaderRect.anchorMax = prefabRect.anchorMax;
                _squadHeaderRect.pivot = prefabRect.pivot;
                _squadHeaderRect.localScale = Vector3.one;
                float rowHeight = prefabRect.sizeDelta.y > 1f ? prefabRect.sizeDelta.y : 25.0f;
                _squadHeaderRect.sizeDelta = new Vector2(Mathf.Max(prefabRect.sizeDelta.x, 280.0f), rowHeight);

                float headerY = CommandAndHqPolicy.ComputeSquadHeaderAnchoredY(
                    memberLabelCount,
                    rowHeight,
                    PlayerGUI.labelStartY,
                    hasMeasuredTopRow,
                    maxActiveRowY);
                _squadHeaderRect.anchoredPosition = new Vector2(4.0f, headerY);

                string callsign = AiCore.FormatSquadPhoneticCallsign(guiSquad);
                string headerStr = !string.IsNullOrEmpty(callsign) ? callsign.ToUpperInvariant() : "SQUAD";
                bool hasPendingHq = TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState pendingHq) &&
                                    pendingHq.SquadPtr == guiSquad.Pointer;
                if (hasPendingHq)
                {
                    headerStr = $"{headerStr}  [HQ: {pendingHq.ShortActionLabel} \u2022 Radial]";
                }
                if (_squadHeaderText.text != headerStr)
                    _squadHeaderText.text = headerStr;

                _squadHeaderText.color = hasPendingHq
                    ? new Color(0.68f, 1.00f, 0.58f, 0.98f)
                    : new Color(1.00f, 0.88f, 0.45f, 0.96f);
                _squadHeaderText.enabled = true;
                if (!_squadHeaderGo.activeSelf)
                    _squadHeaderGo.SetActive(true);
            }
            catch { }
        }

        public static void UpdateSquadRosterHeaderAndFastSync()
        {
            if (!VisionConfig.EnableMod.Value || Time.timeScale <= 0.01f)
                return;

            float now = Time.unscaledTime;
            if (now < _nextSquadRosterSyncCheckTime && (_nextSquadRosterSyncCheckTime - now) <= 2.0f)
                return;
            _nextSquadRosterSyncCheckTime = now + 0.20f;

            try
            {
                PlayerGUI pgui = PlayerGUI.instance;
                if (pgui == null || pgui.squadGUI_Panel == null)
                    return;

                if (!PlayerGUI.IsSelectingSquad())
                {
                    AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
                    Soldier localPlayer = lp.HasPlayer ? lp.Soldier : null;
                    if (localPlayer != null)
                    {
                        GetOrCreateRecord(localPlayer);
                        Squad pSq = lp.Squad;
                        IntPtr curLpPtr = localPlayer.Pointer;
                        IntPtr curSqPtr = lp.SquadPtr;
                        bool curIsSl = curSqPtr != IntPtr.Zero && localPlayer.IsSquadLeader();
                        bool becameActingSl = curLpPtr == _lastTrackedLocalPlayerPtr &&
                                              curSqPtr == _lastTrackedLocalSquadPtr &&
                                              curSqPtr != IntPtr.Zero &&
                                              !_lastTrackedLocalPlayerWasSl &&
                                              curIsSl &&
                                              !localPlayer.IsInjured &&
                                              !localPlayer.HasSurrended() &&
                                              pSq.CountMembers >= 2;
                        _lastTrackedLocalPlayerPtr = curLpPtr;
                        _lastTrackedLocalSquadPtr = curSqPtr;
                        _lastTrackedLocalPlayerWasSl = curIsSl;

                        if (pSq != null && pSq.Pointer != IntPtr.Zero && (pSq.CountMembers > 1 || pSq.isOpenForJoiners))
                        {
                            Squad guiSq = PlayerGUI.GUISquad;
                            int panelMemberLabels = 0;
                            Transform panel = pgui.squadGUI_Panel;
                            int childCount = panel.childCount;
                            for (int i = 0; i < childCount; i++)
                            {
                                Transform child = panel.GetChild(i);
                                if (child == null) continue;
                                SquadSoldierLabel lbl = child.GetComponent<SquadSoldierLabel>();
                                if (lbl != null && !lbl.isRespawnAction)
                                    panelMemberLabels++;
                            }

                            if (guiSq == null ||
                                guiSq.Pointer != pSq.Pointer ||
                                panelMemberLabels != pSq.CountMembers)
                            {
                                PlayerGUI.ShowSquadList(pSq, 0.15f);
                                PlayerGUI.UpdateSquadGUI();
                            }
                        }

                        if (becameActingSl)
                        {
                            SquadBlackboard lpBoard = default;
                            bool hasLpBoard = _squadBlackboards.TryGetValue(curSqPtr, out lpBoard);
                            float curTime = Time.time;
                            bool prevSlMissingOrLost = false;
                            if (hasLpBoard)
                            {
                                if (lpBoard.PendingLeaderSuccession)
                                {
                                    prevSlMissingOrLost = true;
                                }
                                else if (lpBoard.LastAliveLeaderPtr != IntPtr.Zero && lpBoard.LastAliveLeaderPtr != curLpPtr)
                                {
                                    prevSlMissingOrLost = !AiCore.TryGetSoldierHandles(lpBoard.LastAliveLeaderPtr, out AiCore.SoldierFastHandles prevSlH) ||
                                                          prevSlH == null ||
                                                          prevSlH.Ref == null ||
                                                          !prevSlH.Ref.IsAlive ||
                                                          prevSlH.Ref.IsInjured ||
                                                          prevSlH.Ref.HasSurrended();
                                    if (prevSlMissingOrLost)
                                        TriggerSquadLeaderLossShock(pSq, ref lpBoard, lpBoard.LastAliveLeaderPtr, curTime);
                                }
                            }

                            bool playerRose = false;
                            if (prevSlMissingOrLost)
                            {
                                playerRose = TryEvaluateRiseToTheOccasion(localPlayer, pSq, ref lpBoard, curTime, hasLpBoard);
                                lpBoard.PendingLeaderSuccession = false;
                            }

                            if (hasLpBoard)
                            {
                                lpBoard.LastAliveLeaderPtr = curLpPtr;
                                lpBoard.LeaderBraveryAura = ComputeLeaderBraveryAura(localPlayer);
                                lpBoard.LeaderRoseToOccasion = HasSoldierRisenToOccasion(localPlayer);
                                _squadBlackboards[curSqPtr] = lpBoard;
                            }

                            if (!playerRose && !HasSoldierRisenToOccasion(localPlayer))
                            {
                                AiCore.ShowPlayerOrderOrRadioNotification("Chain of Command: You are now Acting Squad Leader!");
                            }
                            RefreshBottomLeftSquadRosterVisuals();
                        }
                    }
                    else
                    {
                        _lastTrackedLocalPlayerPtr = IntPtr.Zero;
                        _lastTrackedLocalSquadPtr = IntPtr.Zero;
                        _lastTrackedLocalPlayerWasSl = false;
                    }
                }

                if (!PlayerGUI.IsSelectingSquad() &&
                    PlayerGUI.respawnSquadEntry == null &&
                    Time.unscaledTime >= _suppressSquadLayoutSnapUntil &&
                    pgui.squadLabelPrefab != null)
                {
                    RectTransform prefabRt = pgui.squadLabelPrefab.GetComponent<RectTransform>();
                    float rowH = (prefabRt != null && prefabRt.sizeDelta.y > 1f) ? prefabRt.sizeDelta.y : 25.0f;
                    if (AreSquadRowsDrifted(pgui.squadGUI_Panel, rowH, PlayerGUI.labelStartY))
                    {
                        PlayerGUI.LayoutSquadEntries(0f);
                        _suppressSquadLayoutSnapUntil = Time.unscaledTime + 0.50f;
                    }
                }

                RefreshSquadHeaderLabel();
            }
            catch { }
        }

        public static void RefreshBottomLeftSquadRosterVisuals()
        {
            try
            {
                PlayerGUI pgui = PlayerGUI.instance;
                if (pgui == null || pgui.squadGUI_Panel == null)
                    return;

                Transform panel = pgui.squadGUI_Panel;
                int childCount = panel.childCount;
                for (int i = 0; i < childCount; i++)
                {
                    Transform child = panel.GetChild(i);
                    if (child == null) continue;
                    SquadSoldierLabel lbl = child.GetComponent<SquadSoldierLabel>();
                    if (lbl != null && !lbl.isRespawnAction)
                    {
                        lbl.RefreshVisual();
                    }
                }

                RefreshSquadHeaderLabel();
            }
            catch { }
        }

        private static readonly HashSet<IntPtr> _reusableAlivePtrs = new HashSet<IntPtr>(256);
        private static readonly HashSet<IntPtr> _reusableVehiclePtrs = new HashSet<IntPtr>(64);
        private static readonly List<IntPtr> _reusableExpiredTasks = new List<IntPtr>(32);
        private static IntPtr _lastObservedBattleManagerPtr;
        private static float _lastSceneTimeObserved;
        private static int _cleanupSlice;
        private static IntPtr _lastTrackedLocalPlayerPtr;
        private static IntPtr _lastTrackedLocalSquadPtr;
        private static bool _lastTrackedLocalPlayerWasSl;

        public static void CleanupDictionaries(bool forceFull = true)
        {
            long profCleanupStart = HitchProfiler.Begin();
            float now = Time.time;
            BattleManager bm = BattleManager.instance;
            IntPtr curBmPtr = bm != null ? bm.Pointer : IntPtr.Zero;
            bool bmChanged = curBmPtr != IntPtr.Zero &&
                             _lastObservedBattleManagerPtr != IntPtr.Zero &&
                             curBmPtr != _lastObservedBattleManagerPtr;
            if (curBmPtr != IntPtr.Zero)
                _lastObservedBattleManagerPtr = curBmPtr;

            // Detect match/scene restart (BattleManager instance swap or Time.time reset) and perform a full cache reset
            bool sceneRestarted = bmChanged || (now < _lastSceneTimeObserved - 2.0f);
            _lastSceneTimeObserved = now;

            if (sceneRestarted)
            {
                forceFull = true;
                _specHasValidTarget = false;
                _specTargetSoldier = null;
                _specTargetPtr = IntPtr.Zero;
                _lastFormattedSpecPtr = IntPtr.Zero;
                _lastTrackedLocalPlayerPtr = IntPtr.Zero;
                _lastTrackedLocalSquadPtr = IntPtr.Zero;
                _lastTrackedLocalPlayerWasSl = false;
                _suppressSquadLayoutSnapUntil = 0f;
                _cachedVetHoverFriendly = null;
                _cachedVetHoverAlpha = 0f;
                _nextVetHoverScanTime = 0f;
                BattleStateRegistry.InvokeAllSceneResets();
            }

            AiCore.EnsureWorldSnapshot();
            _reusableAlivePtrs.Clear();
            int vetCount = 0;
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < solCount; i++)
            {
                ref AiCore.SoldierSnapshot sol = ref soldiers[i];
                if (sol.Ptr != IntPtr.Zero)
                {
                    _reusableAlivePtrs.Add(sol.Ptr);
                    if (!sol.IsPlayer && GetVeteranTierByPtr(sol.Ptr) > 0)
                        vetCount++;
                }
            }
            // CRITICAL: Include incapacitated (!IsDead && IsInjured) soldiers in _reusableAlivePtrs so downed veterans
            // keep their XP/rank while awaiting a Medic revive, active _medicPatientClaims aren't wiped mid-rescue,
            // and incapacitated players keep _lastDamageByVictim attribution until the Death Screen!
            int injCount = AiCore.WorldInjuredSoldierCount;
            var injured = AiCore.WorldInjuredSoldiers;
            for (int i = 0; i < injCount; i++)
            {
                ref AiCore.SoldierSnapshot inj = ref injured[i];
                if (inj.Ptr != IntPtr.Zero)
                {
                    _reusableAlivePtrs.Add(inj.Ptr);
                }
            }
            Soldier controlled = Soldier.CurrentControlledSoldierOrNull();
            if (controlled != null && !controlled.IsDead && controlled.Pointer != IntPtr.Zero)
                _reusableAlivePtrs.Add(controlled.Pointer);

            ActiveVeteransCount = vetCount;

            int slice = _cleanupSlice;
            _cleanupSlice = (slice + 1) & 7;
            HitchProfiler.RecordCleanupSlice(slice, forceFull);

            if (forceFull || slice == 3)
            {
                AiCore.PruneDict(_meleeTargetSlots, _reusableAlivePtrs);
            }

            if (forceFull || slice == 5)
            {
                AiCore.PruneDict(_assignedEmplacementUntil, _reusableAlivePtrs);
                AiCore.PruneDict(_assignedEmplacementVehicle, _reusableAlivePtrs);
            }

            if (forceFull || slice == 6)
            {
                AiCore.PruneDict(_medicPatientClaims, _reusableAlivePtrs);
                VeteranAndTacticsPatches.PruneExpiredDamageAttributions(Time.time);
                BotActionTrace.PruneAliveBots(_reusableAlivePtrs);
            }

            if (forceFull || slice == 7)
            {
                _reusableVehiclePtrs.Clear();
                var allVehicles = Vehicle.allVehicles;
                if (allVehicles != null)
                {
                    int vCount = allVehicles.Count;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vehicle v = allVehicles[i];
                        if (!ReferenceEquals(v, null) && v != null && v.Pointer != IntPtr.Zero)
                            _reusableVehiclePtrs.Add(v.Pointer);
                    }
                }

                AiCore.PruneFastHandleCaches(_reusableAlivePtrs, _reusableVehiclePtrs);
                AiCore.PruneDict(_cachedVehicleSolidColliders, _reusableVehiclePtrs);
                _reusableVehiclePtrs.Clear();

                if (_cachedInventoryOwners.Count > 2048)
                    _cachedInventoryOwners.Clear();

                // Reuse _reusableAlivePtrs to prune per-squad dictionaries against active squads in zero extra allocations
                _reusableAlivePtrs.Clear();
                int sqCount = AiCore.WorldSquadCount;
                var squads = AiCore.WorldSquads;
                for (int i = 0; i < sqCount; i++)
                {
                    if (squads[i].Ptr != IntPtr.Zero)
                        _reusableAlivePtrs.Add(squads[i].Ptr);
                }
                AiCore.PruneDict(_squadBlackboards, _reusableAlivePtrs);
                AiCore.PruneDict(_nextSquadVoiceTime, _reusableAlivePtrs);
                AiCore.PruneDict(_garrisonAssignedObjectiveBySquad, _reusableAlivePtrs);
                AiCore.PruneDict(_squadTaskCommittedUntil, _reusableAlivePtrs);
                AiCore.PruneDict(_nextSquadAttritionPivotTime, _reusableAlivePtrs);
                AiCore.PruneDict(_squadOrderedToVehicle, _reusableAlivePtrs);
                AiCore.PruneDict(_nextSquadRadioScavengeTime, _reusableAlivePtrs);
                AiCore.PruneSet(_initialHqSpawnBriefingConsumed, _reusableAlivePtrs);
                AiCore.PruneSquadClassificationCaches(_reusableAlivePtrs);

                if (_coverExposureCache.Count > 4096)
                    _coverExposureCache.Clear();
                if (_turretAiByTurretPtr.Count > 256)
                    _turretAiByTurretPtr.Clear();
                if (_turretSightReaction.Count > 256)
                    _turretSightReaction.Clear();
                if (_pendingTurretIntercom.Count > 128)
                    _pendingTurretIntercom.Clear();
                if (_planeAttackReaction.Count > 128)
                    _planeAttackReaction.Clear();
                AiCore.PruneSpatialCachesIfOversized();

                if (_repairTaskStartTime.Count > 0)
                {
                    _reusableExpiredTasks.Clear();
                    foreach (var kvp in _repairTaskStartTime)
                    {
                        if (now - kvp.Value > 60f)
                            _reusableExpiredTasks.Add(kvp.Key);
                    }
                    for (int i = 0; i < _reusableExpiredTasks.Count; i++)
                    {
                        _repairTaskStartTime.Remove(_reusableExpiredTasks[i]);
                        _countedRepairTasks.Remove(_reusableExpiredTasks[i]);
                    }
                    _reusableExpiredTasks.Clear();
                }
            }

            _reusableAlivePtrs.Clear();
            HitchProfiler.End(HitchBucket.DictCleanup, profCleanupStart);
        }

        // =====================================================================
        // Squad Roster UI Always-Show Names, Active Soldier Marker, Squad Header & Fast Link-Up Sync
        // =====================================================================
        [HarmonyPatch(typeof(PlayerGUI), nameof(PlayerGUI.ClearSquadList))]
        public static class PlayerGUI_ClearSquadList_Patch
        {
            public static void Prefix()
            {
                DetachSquadHeaderBeforeClear();
            }
        }

        [HarmonyPatch(typeof(PlayerGUI), nameof(PlayerGUI.ShowSquadList))]
        public static class PlayerGUI_ShowSquadList_Patch
        {
            public static bool Prefix(ref Squad __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value)
                        return true;

                    bool selectingSquad = PlayerGUI.IsSelectingSquad();
                    if (!selectingSquad)
                    {
                        Soldier lp = Soldier.CurrentControlledSoldierOrNull();
                        if (lp != null &&
                            lp.IsAlive &&
                            lp.joinedSquad != null &&
                            lp.joinedSquad.Pointer != IntPtr.Zero &&
                            __0 != null &&
                            __0.Pointer != lp.joinedSquad.Pointer)
                        {
                            __0 = lp.joinedSquad;
                        }
                    }

                    PlayerGUI pgui = PlayerGUI.instance;
                    if (!selectingSquad &&
                        pgui != null &&
                        pgui.squadGUI_Panel != null &&
                        pgui.squadGUI_Panel.gameObject.activeInHierarchy &&
                        PlayerGUI.GUISquad != null &&
                        __0 != null &&
                        PlayerGUI.GUISquad.Pointer == __0.Pointer &&
                        __0.units != null &&
                        __0.units.Count > 0)
                    {
                        var units = __0.units;
                        int unitCount = units.Count;
                        Transform panel = pgui.squadGUI_Panel;
                        int childCount = panel.childCount;
                        int labelCount = 0;
                        bool allMatch = true;
                        ulong matchedUnitBits = 0UL;

                        for (int i = 0; i < childCount; i++)
                        {
                            Transform child = panel.GetChild(i);
                            if (child == null)
                                continue;

                            SquadSoldierLabel lbl = child.GetComponent<SquadSoldierLabel>();
                            if (lbl == null || lbl.isRespawnAction)
                                continue;

                            labelCount++;
                            Soldier lblSoldier = lbl.assignedSoldier;
                            if (lblSoldier == null || lblSoldier.Pointer == IntPtr.Zero)
                            {
                                allMatch = false;
                                break;
                            }

                            IntPtr lblPtr = lblSoldier.Pointer;
                            bool foundInUnits = false;
                            for (int j = 0; j < unitCount; j++)
                            {
                                Soldier u = units[j];
                                if (u == null || u.Pointer != lblPtr)
                                    continue;

                                if (j < 64)
                                {
                                    ulong bit = 1UL << j;
                                    if ((matchedUnitBits & bit) != 0UL)
                                        continue;
                                    matchedUnitBits |= bit;
                                }

                                foundInUnits = true;
                                break;
                            }

                            if (!foundInUnits)
                            {
                                allMatch = false;
                                break;
                            }
                        }

                        if (allMatch && labelCount == unitCount)
                        {
                            for (int i = 0; i < childCount; i++)
                            {
                                Transform child = panel.GetChild(i);
                                if (child == null)
                                    continue;

                                SquadSoldierLabel lbl = child.GetComponent<SquadSoldierLabel>();
                                if (lbl != null && !lbl.isRespawnAction)
                                {
                                    lbl.RefreshVisual();
                                }
                            }
                            PlayerGUI.UpdateSquadGUI();
                            if (PlayerGUI.respawnSquadEntry == null && pgui.squadLabelPrefab != null)
                            {
                                RectTransform prefabRt = pgui.squadLabelPrefab.GetComponent<RectTransform>();
                                float rowH = (prefabRt != null && prefabRt.sizeDelta.y > 1f) ? prefabRt.sizeDelta.y : 25.0f;
                                if (AreSquadRowsDrifted(panel, rowH, PlayerGUI.labelStartY))
                                {
                                    PlayerGUI.LayoutSquadEntries(0f);
                                }
                            }
                            RefreshSquadHeaderLabel();
                            return false;
                        }
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix()
            {
                _suppressSquadLayoutSnapUntil = Time.unscaledTime + 0.30f;
                RefreshSquadHeaderLabel();
            }
        }

        internal static void RefreshSquadSoldierLabelIfShown(Soldier s)
        {
            try
            {
                if (s == null || s.Pointer == IntPtr.Zero)
                    return;

                PlayerGUI pgui = PlayerGUI.instance;
                if (pgui == null || pgui.squadGUI_Panel == null || !pgui.squadGUI_Panel.gameObject.activeInHierarchy)
                    return;

                Squad guiSq = PlayerGUI.GUISquad;
                if (guiSq == null || s.joinedSquad == null || guiSq.Pointer != s.joinedSquad.Pointer)
                    return;

                Transform panel = pgui.squadGUI_Panel;
                int childCount = panel.childCount;
                IntPtr soldierPtr = s.Pointer;
                for (int i = 0; i < childCount; i++)
                {
                    Transform child = panel.GetChild(i);
                    if (child == null)
                        continue;

                    SquadSoldierLabel lbl = child.GetComponent<SquadSoldierLabel>();
                    if (lbl != null &&
                        !lbl.isRespawnAction &&
                        lbl.assignedSoldier != null &&
                        lbl.assignedSoldier.Pointer == soldierPtr)
                    {
                        lbl.RefreshVisual();
                    }
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(PlayerGUI), nameof(PlayerGUI.LayoutSquadEntries))]
        public static class PlayerGUI_LayoutSquadEntries_Patch
        {
            public static void Postfix(float __0)
            {
                if (__0 > 0.01f)
                {
                    float until = Time.unscaledTime + Mathf.Clamp(__0 + 0.12f, 0.20f, 0.60f);
                    if (until > _suppressSquadLayoutSnapUntil)
                        _suppressSquadLayoutSnapUntil = until;
                }
                RefreshSquadHeaderLabel();
            }
        }

        [ThreadStatic]
        internal static bool InsideIncomingSyncSquadRpc;

        [HarmonyPatch(typeof(SyncSoldier), nameof(SyncSoldier.SyncSquad))]
        public static class SyncSoldier_SyncSquad_Patch
        {
            public static void Prefix() => InsideIncomingSyncSquadRpc = true;
            public static void Finalizer() => InsideIncomingSyncSquadRpc = false;
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.Join))]
        public static class Squad_Join_Patch
        {
            public struct JoinState
            {
                public bool IsSurvivorMerge;
                public IntPtr OldSquadPtr;
                public bool WasSurrendered;
            }

            public static bool Prefix(Squad __instance, Soldier __0, ref JoinState __state)
            {
                __state = default;
                try
                {
                    if (__0 != null && __0.Pointer != IntPtr.Zero)
                    {
                        Squad prevSq = __0.joinedSquad;
                        __state.OldSquadPtr = (prevSq != null && prevSq.Pointer != IntPtr.Zero) ? prevSq.Pointer : IntPtr.Zero;
                        __state.WasSurrendered = __0.HasSurrended();
                    }

                    if (InsideIncomingSyncSquadRpc)
                        return true;

                    if (__instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        __instance.units == null)
                    {
                        return true;
                    }

                    Squad oldSq = __0.joinedSquad;
                    bool isSurvivorMerge = __instance.units.Count >= 1 &&
                                           oldSq != null &&
                                           oldSq.Pointer != IntPtr.Zero &&
                                           oldSq.Pointer != __instance.Pointer &&
                                           (oldSq.units == null || oldSq.units.Count <= 1 || AiCore.IsTrueVehicleCrewSquad(oldSq));
                    if (!isSurvivorMerge)
                        return true;

                    if (VisionConfig.EnableMod.Value)
                    {
                        Soldier targetLeader = __instance.Leader;
                        if (targetLeader == null ||
                            !targetLeader.IsAlive ||
                            targetLeader.IsInjured ||
                            targetLeader.HasSurrended())
                        {
                            return false;
                        }

                        if (targetLeader.IsOnVehicle())
                        {
                            Vehicle targetVeh = targetLeader.GetCurrentVehicle();
                            Vehicle joinerVeh = __0.GetCurrentVehicle();
                            if (!__0.IsOnVehicle() || targetVeh == null || joinerVeh == null || targetVeh.Pointer != joinerVeh.Pointer)
                                return false;
                        }

                        if (!__0.IsOnVehicle() &&
                            !targetLeader.IsOnVehicle() &&
                            __0.transform != null &&
                            targetLeader.transform != null &&
                            (targetLeader.transform.position - __0.transform.position).sqrMagnitude > 45.0f * 45.0f)
                        {
                            return false;
                        }
                    }

                    __state.IsSurvivorMerge = true;
                }
                catch { }
                return true;
            }

            public static void Postfix(Squad __instance, Soldier __0, JoinState __state)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    bool joinedNewSquad = __0.joinedSquad != null && __0.joinedSquad.Pointer == __instance.Pointer;
                    if (joinedNewSquad && AiCore.TryGetSoldierHandles(__0.Pointer, out AiCore.SoldierFastHandles joinH))
                    {
                        joinH.CachedSquad = __instance;
                        joinH.NextSquadRefreshTime = Time.time + 0.5f;
                    }

                    if (joinedNewSquad &&
                        (__state.IsSurvivorMerge ||
                         (__state.OldSquadPtr != IntPtr.Zero && __state.OldSquadPtr != __instance.Pointer) ||
                         (__state.WasSurrendered && __instance.units != null && __instance.units.Count >= 2)))
                    {
                        VeteranAndTacticsPatches.SyncBotOrdersOnSquadJoin(__instance, __0);
                    }

                    Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
                    if (PlayerGUI.instance != null &&
                        !PlayerGUI.IsSelectingSquad() &&
                        joinedNewSquad &&
                        localPlayer != null &&
                        localPlayer.Pointer != IntPtr.Zero &&
                        localPlayer.IsAlive &&
                        localPlayer.joinedSquad != null &&
                        localPlayer.joinedSquad.Pointer == __instance.Pointer)
                    {
                        PlayerGUI.ShowSquadList(__instance, 0.15f);
                        PlayerGUI.UpdateSquadGUI();
                        RefreshSquadHeaderLabel();
                    }

                    if (!__state.IsSurvivorMerge ||
                        !joinedNewSquad ||
                        __instance.units == null ||
                        __instance.units.Count < 2)
                    {
                        return;
                    }

                    string callsign = AiCore.FormatSquadPhoneticCallsign(__instance);
                    if (localPlayer != null && __0.Pointer == localPlayer.Pointer)
                    {
                        _warnedWipedSquadByPlayerSoldier.Remove(__0.Pointer);
                        AiCore.ShowPlayerOrderOrRadioNotification($"Linked up \u2014 joined {callsign}!");
                    }
                    else if (AiCore.IsAnyHumanPlayerSoldier(__0) && AiCore.IsInMultiplayerRoom() && AiCore.IsMasterClient())
                    {
                        SyncSoldier syn = AiCore.TryGetSoldierHandles(__0.Pointer, out AiCore.SoldierFastHandles sh)
                            ? AiCore.GetCachedSoldierSyncher(sh)
                            : __0.soldierSyncher;
                        Photon.Realtime.Player owner = syn != null ? (syn.Controller ?? syn.Owner) : null;
                        if (owner != null && !owner.IsLocal && !AiCore.IsPhotonPlayerConfirmedModded(owner))
                        {
                            AiCore.SendTargetedVanillaChatMessage(owner, $"Linked up \u2014 joined {callsign}!", minPlayerInterval: 8.0f);
                        }
                    }
                    else if (__instance.IsPlayerInSquad())
                    {
                        AiCore.TryShowLocalPlayerRadioHint(
                            __instance,
                            $"Straggler linked up \u2014 reinforced {callsign}",
                            requireLeader: false,
                            minInterval: 12.0f);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(SquadSoldierLabel), nameof(SquadSoldierLabel.RefreshVisual))]
        public static class SquadSoldierLabel_RefreshVisual_Patch
        {
            private const string ActiveSoldierPrefix = "\u25ba ";

            public static void Prefix(SquadSoldierLabel __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __instance.isRespawnAction)
                        return;

                    if (AiCore.IsInMultiplayerRoom() && PlayerGUI.IsSelectingSquad())
                    {
                        Soldier s = __instance.assignedSoldier;
                        if (s != null && s.Pointer != IntPtr.Zero)
                        {
                            SyncSoldier syn = s.soldierSyncher;
                            if (syn != null &&
                                syn.OwnSyncher &&
                                !s.IsPlayer() &&
                                !PlayerController.CharacterIsPlayer(s) &&
                                s.IsAlive &&
                                !s.IsInjured &&
                                !s.HasSurrended() &&
                                syn.controlled_by_player)
                            {
                                syn.UnsetAsControlledByPlayer();
                            }
                        }
                    }
                }
                catch { }
            }

            public static void Postfix(SquadSoldierLabel __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.isRespawnAction)
                        return;

                    Soldier s = __instance.assignedSoldier;
                    Text nameLabel = __instance.name_surname;
                    if (s == null || nameLabel == null)
                        return;

                    if (VisionConfig.EnableAlwaysShowSquadNames.Value)
                    {
                        nameLabel.enabled = true;
                    }

                    bool isSelecting = PlayerGUI.IsSelectingSquad();
                    if (isSelecting)
                    {
                        Button btn = __instance.GetComponent<Button>();
                        if (btn != null)
                        {
                            bool canSelect = PlayerGUI.CanSelectSquadMember(s);
                            if (btn.interactable != canSelect)
                            {
                                btn.interactable = canSelect;
                            }
                        }
                    }
                    bool isHighlightedInSelect = isSelecting &&
                        ((PlayerGUI.highLightedUnit != null && PlayerGUI.highLightedUnit.Pointer == s.Pointer) ||
                         (SquadSoldierLabel.currentHighlighted != null && SquadSoldierLabel.currentHighlighted.Pointer == __instance.Pointer));
                    bool isCurrentPlayerSoldier = !isSelecting && (s.IsPlayer() || PlayerController.CharacterIsPlayer(s));
                    bool isActiveMarkerRow = isHighlightedInSelect || isCurrentPlayerSoldier;

                    bool showVet = VisionConfig.EnableVeteranSystem.Value && VisionConfig.ShowVeteranSquadRosterTags.Value;
                    bool showPers = VisionConfig.EnableRolePersonalities.Value && VisionConfig.ShowPersonalityInSquadRoster.Value;

                    string curText = nameLabel.text ?? "";
                    if (curText.StartsWith(ActiveSoldierPrefix, StringComparison.Ordinal))
                    {
                        curText = curText.Substring(ActiveSoldierPrefix.Length);
                    }
                    int bracketIdx = curText.IndexOf(" [", StringComparison.Ordinal);
                    string baseText = bracketIdx >= 0 ? curText.Substring(0, bracketIdx) : curText;

                    bool showSl = !isSelecting && s.IsAlive && !s.IsInjured && s.IsSquadLeader();
                    string inner = showSl ? "SL" : "";
                    if (showVet || showPers)
                    {
                        string rawTag = BuildSoldierBracketTag(s, showVet, showPers, true);
                        if (!string.IsNullOrEmpty(rawTag) &&
                            rawTag.StartsWith(" [", StringComparison.Ordinal) &&
                            rawTag.EndsWith("]", StringComparison.Ordinal))
                        {
                            string rawInner = rawTag.Substring(2, rawTag.Length - 3);
                            inner = string.IsNullOrEmpty(inner) ? rawInner : $"{inner} \u2022 {rawInner}";
                        }
                    }
                    string tag = string.IsNullOrEmpty(inner) ? "" : $" [{inner}]";
                    string desiredText = (isActiveMarkerRow ? ActiveSoldierPrefix : "") + baseText + tag;
                    if (nameLabel.text != desiredText)
                    {
                        nameLabel.text = desiredText;
                    }

                    // Preserve vanilla's urgent red injuredNameColor when a squadmate is incapacitated or surrendered
                    if (!s.IsInjured && !s.HasSurrended())
                    {
                        bool isOtherHumanPlayer = __instance.EvaluateState() == SquadSoldierLabel.LabelState.OtherPlayer;

                        if (isActiveMarkerRow)
                        {
                            Color activeHighlight = isSelecting
                                ? __instance.highlightColor
                                : Color.white;
                            nameLabel.color = activeHighlight;
                            if (!isSelecting && __instance.role != null)
                            {
                                __instance.role.color = activeHighlight;
                            }
                        }
                        else if (!isOtherHumanPlayer)
                        {
                            int tier = showVet ? GetVeteranTier(s) : 0;
                            if (tier == 1)
                                nameLabel.color = new Color(0.84f, 0.72f, 0.50f, 0.90f);
                            else if (tier == 2)
                                nameLabel.color = new Color(0.74f, 0.84f, 0.92f, 0.90f);
                            else if (tier >= 3)
                                nameLabel.color = new Color(0.95f, 0.80f, 0.24f, 0.92f);
                            else
                                nameLabel.color = new Color(0.68f, 0.70f, 0.73f, 0.88f);
                        }
                    }
                }
                catch { }
            }
        }
    }
}
