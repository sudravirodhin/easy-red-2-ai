using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Corvostudio.CinematicCamera;
using Corvostudio.CorvoDecals;
using Corvostudio.Weapons;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Photon.Pun;
using UnityEngine;
using UnityEngine.UI;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        // ============================================================================
        // 4. SPECTATOR / FREE-CAMERA HUD, 'F' VIEW CYCLE & OBJECTIVE BAR FACTION NAMES
        //  - Decouples tactical overlays from CinematicCameraGUI.GUIVisible() so hiding
        //    the Free Camera UI banner does not wipe out Bot Stats or Objectives.
        //  - Pressing 'F' in Free Camera / Auto-Spectator cycles:
        //      Full Tactical -> Objectives Only -> Clean Cinema -> Command Net Overhead
        //  - Keeps both MissionStatusGUI (top bar) and ObjectiveGUI (3D A/B/C markers)
        //    live in Spectator Mode while filtering out private MissionTaskRetreat tasks.
        //  - Displays human-readable Faction + Side labels (e.g. "Germany (Axis)",
        //    "USSR (Allies)") flanking the Left and Right flags on the Objective Bar.
        // ============================================================================
        internal enum SpectatorTacticalHudMode : byte
        {
            FullTactical = 0,
            ObjectivesOnly = 1,
            CleanCinema = 2,
            CommandNetOverview = 3
        }

        internal static SpectatorTacticalHudMode ActiveSpectatorHudMode = SpectatorTacticalHudMode.FullTactical;
        private static float _nextSpectatorMissionRefreshTime;

        private static IntPtr _cachedMissionStatusGuiPtr;
        private static bool _lastMissionStatusFlagsMirrored;
        private static bool _lastAppliedLabelsMirrored;
        private static float _nextMissionStatusLabelCheckTime;
        private static GameObject _leftFactionTextGo;
        private static GameObject _rightFactionTextGo;
        private static Text _leftFactionText;
        private static Text _rightFactionText;
        private static LayoutElement _leftFactionLayout;
        private static LayoutElement _rightFactionLayout;
        private static float _leftAppliedPrefW;
        private static float _rightAppliedPrefW;
        private static string _lastLeftFacStr;
        private static string _lastRightFacStr;

        private static int _spectatorModeCacheFrame = -1;
        private static bool _cachedSpectatorActive;
        private static bool _cachedSpectatorFreeCamera;
        private static bool _cachedSpectatorCanShowOverlays;

        private static void ResetObjectiveBarFactionState()
        {
            _spectatorModeCacheFrame = -1;
            _cachedMissionStatusGuiPtr = IntPtr.Zero;
            _lastAppliedLabelsMirrored = false;
            _nextMissionStatusLabelCheckTime = 0f;
            _leftFactionTextGo = null;
            _rightFactionTextGo = null;
            _leftFactionText = null;
            _rightFactionText = null;
            _leftFactionLayout = null;
            _rightFactionLayout = null;
            _leftAppliedPrefW = 0f;
            _rightAppliedPrefW = 0f;
            _lastLeftFacStr = null;
            _lastRightFacStr = null;
        }

        internal static bool IsCommandNetOverviewAllowed()
        {
            if (!IsSpectatorCameraModeActive(out _, out bool canShowOverlays) || !canShowOverlays)
                return false;

            // Anti-ESP guard in Multiplayer: only allow Command Net Overhead when not controlling a living soldier
            if (PhotonNetwork.InRoom)
            {
                Soldier controlled = Soldier.CurrentControlledSoldierOrNull();
                if (controlled != null && controlled.IsAlive)
                    return false;
            }

            return true;
        }

        internal static string CycleSpectatorTacticalHudMode()
        {
            ActiveSpectatorHudMode = (SpectatorTacticalHudMode)(((int)ActiveSpectatorHudMode + 1) % 4);
            if (ActiveSpectatorHudMode == SpectatorTacticalHudMode.CommandNetOverview && !IsCommandNetOverviewAllowed())
                ActiveSpectatorHudMode = SpectatorTacticalHudMode.FullTactical;

            MaintainSpectatorHudVisibility();
            switch (ActiveSpectatorHudMode)
            {
                case SpectatorTacticalHudMode.FullTactical:
                    return "[Battle Hardened] Spectator View (F): FULL TACTICAL (Objectives + Bot H.A.R.M./GOAP Inspector)";
                case SpectatorTacticalHudMode.ObjectivesOnly:
                    return "[Battle Hardened] Spectator View (F): OBJECTIVES ONLY (Objective Bar + 3D Markers)";
                case SpectatorTacticalHudMode.CommandNetOverview:
                    return "[Battle Hardened] Spectator View (F): COMMAND NET OVERHEAD (Yellow/Red Meshes + Cyan Routes + Net/SL Readout)";
                default:
                    return "[Battle Hardened] Spectator View (F): CLEAN CINEMA (All Tactical Overlays Hidden)";
            }
        }

        internal static bool IsSpectatorCameraModeActive(out bool isFreeCamera, out bool canShowOverlays)
        {
            int frame = AiCore.FastFrameCount;
            if (frame == _spectatorModeCacheFrame)
            {
                isFreeCamera = _cachedSpectatorFreeCamera;
                canShowOverlays = _cachedSpectatorCanShowOverlays;
                return _cachedSpectatorActive;
            }

            isFreeCamera = false;
            canShowOverlays = false;
            bool active = false;

            try
            {
                AiCore.GetCachedSystemUiSettings(out bool enableGui, out _);
                if (enableGui)
                {
                    if (AiCore.IsUnityAlive(CinematicCameraGUI.instance) && CinematicCameraGUI.cinematicCameraEnabled)
                    {
                        isFreeCamera = true;
                        canShowOverlays = !RespawnPanel.GUIenabled;
                        active = true;
                    }
                    else
                    {
                        AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
                        if (!lp.HasPlayer &&
                            AiCore.FastActiveAndEnabled(CameraDirector.Instance))
                        {
                            isFreeCamera = false;
                            canShowOverlays = !RespawnPanel.GUIenabled;
                            active = true;
                        }
                    }
                }
            }
            catch { }

            _spectatorModeCacheFrame = frame;
            _cachedSpectatorActive = active;
            _cachedSpectatorFreeCamera = isFreeCamera;
            _cachedSpectatorCanShowOverlays = canShowOverlays;
            return active;
        }

        public static void MaintainSpectatorHudVisibility()
        {
            if (!ModCompat.IsEnabled(VisionConfig.EnableSpectatorHudRetention, CompatYieldFlags.SpectatorHudRetention))
                return;

            if (CinematicCameraGUI.instance == null || !CinematicCameraGUI.cinematicCameraEnabled)
                return;

            // Only retain PlayerGUI (weapon/ammo/stance widgets) when a live controlled character exists
            // and the Cinematic Camera's own GUI is visible outside Clean Cinema mode!
            Soldier controlled = Soldier.CurrentControlledSoldierOrNull();
            bool hasLiveControlledSoldier = controlled != null && controlled.IsAlive;
            bool wantPlayerHud = CinematicCameraGUI.GUIVisible() &&
                                 hasLiveControlledSoldier &&
                                 !RespawnPanel.GUIenabled &&
                                 ActiveSpectatorHudMode != SpectatorTacticalHudMode.CleanCinema;

            PlayerGUI playerGui = PlayerGUI.instance;
            if (playerGui != null && playerGui.gui_obj != null)
            {
                if (playerGui.gui_obj.activeSelf != wantPlayerHud)
                    playerGui.gui_obj.SetActive(wantPlayerHud);
            }
        }

        private static Text CreateObjectiveBarFactionLabel(
            string objectName,
            Transform mainRowTransform,
            Text templateText,
            bool isLeftSide,
            out GameObject createdGo,
            out LayoutElement createdLayout)
        {
            createdGo = new GameObject(objectName);
            RectTransform rt = createdGo.AddComponent<RectTransform>();
            rt.SetParent(mainRowTransform, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(100f, 22f);
            rt.localScale = Vector3.one;

            // Participate directly in mainRow's HorizontalLayoutGroup (padding=8,8,3,3, spacing=6) so
            // panel's ContentSizeFitter(PreferredSize) and mainRow's stretched 'bg' (+ left/right 'l'/'r'
            // pointed arrow caps) automatically expand around both faction names!
            createdLayout = createdGo.AddComponent<LayoutElement>();
            createdLayout.ignoreLayout = false;
            createdLayout.preferredHeight = 22f;
            createdLayout.preferredWidth = -1f;

            Text txt = createdGo.AddComponent<Text>();
            if (templateText != null)
            {
                txt.font = templateText.font;
                txt.fontSize = Mathf.Clamp(templateText.fontSize - 1, 13, 18);
            }
            else
            {
                txt.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                txt.fontSize = 14;
            }
            txt.fontStyle = FontStyle.Bold;
            // Align toward the inner flag so the +6px outer LayoutElement width cushions the pointed arrow cap
            txt.alignment = isLeftSide ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.raycastTarget = false;
            txt.color = new Color(0.96f, 0.94f, 0.88f, 0.96f);

            Shadow shadow = createdGo.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.88f);
            shadow.effectDistance = new Vector2(1.25f, -1.25f);

            return txt;
        }

        private static void RebuildObjectiveBarLayout(MissionStatusGUI gui)
        {
            if (!AiCore.IsUnityAlive(gui))
                return;

            if (AiCore.IsUnityAlive(gui.mainRow))
            {
                RectTransform mainRowRt = gui.mainRow.GetComponent<RectTransform>();
                if (AiCore.IsUnityAlive(mainRowRt))
                    LayoutRebuilder.ForceRebuildLayoutImmediate(mainRowRt);
            }
            if (AiCore.IsUnityAlive(gui.panel))
            {
                RectTransform panelRt = gui.panel.GetComponent<RectTransform>();
                if (AiCore.IsUnityAlive(panelRt))
                    LayoutRebuilder.ForceRebuildLayoutImmediate(panelRt);
            }
        }

        private static bool ShouldSkipMissionStatusFactionLabelUpdate(MissionStatusGUI gui, bool mirroredNow, float unscaledNow)
        {
            return _cachedMissionStatusGuiPtr == gui.Pointer &&
                   _lastAppliedLabelsMirrored == mirroredNow &&
                   AiCore.IsUnityAlive(_leftFactionText) &&
                   AiCore.IsUnityAlive(_rightFactionText) &&
                   AiCore.IsUnityAlive(_leftFactionTextGo) &&
                   AiCore.IsUnityAlive(_rightFactionTextGo) &&
                   !string.IsNullOrEmpty(_lastLeftFacStr) &&
                   !string.IsNullOrEmpty(_lastRightFacStr) &&
                   unscaledNow < _nextMissionStatusLabelCheckTime &&
                   unscaledNow >= _nextMissionStatusLabelCheckTime - 2.0f;
        }

        private static void UpdateMissionStatusFactionLabels(MissionStatusGUI gui)
        {
            if (!AiCore.IsUnityAlive(gui) || !AiCore.IsUnityAlive(gui.mainRow))
                return;

            if (!VisionConfig.EnableObjectiveBarFactionNames.Value)
            {
                bool changedOff = false;
                if (AiCore.FastActiveSelf(_leftFactionTextGo))
                {
                    _leftFactionTextGo.SetActive(false);
                    changedOff = true;
                }
                if (AiCore.FastActiveSelf(_rightFactionTextGo))
                {
                    _rightFactionTextGo.SetActive(false);
                    changedOff = true;
                }
                if (changedOff)
                    RebuildObjectiveBarLayout(gui);
                return;
            }

            float unscaledNow = AiCore.FastUnscaledTime;
            bool mirroredNow = _lastMissionStatusFlagsMirrored;
            if (ShouldSkipMissionStatusFactionLabelUpdate(gui, mirroredNow, unscaledNow))
            {
                return;
            }
            _nextMissionStatusLabelCheckTime = unscaledNow + 0.50f;
            _lastAppliedLabelsMirrored = mirroredNow;

            if (!AiCore.IsUnityAlive(gui.flagInvaders) || !AiCore.IsUnityAlive(gui.flagDefenders))
                return;

            BattleData bd = BattleManager.GetCurrentBattleData();
            string invFac = bd != null ? bd.GetInvadersFaction() : null;
            string defFac = bd != null ? bd.GetDefendersFaction() : null;

            if ((string.IsNullOrEmpty(invFac) || string.IsNullOrEmpty(defFac)) && bd != null)
            {
                AiCore.EnsureWorldSnapshot();
                int sqCount = AiCore.WorldSquadCount;
                var squads = AiCore.WorldSquads;
                for (int i = 0; i < sqCount; i++)
                {
                    string f = squads[i].Faction;
                    if (string.IsNullOrEmpty(f))
                        continue;
                    if (bd.IsInvaderFaction(f))
                    {
                        if (string.IsNullOrEmpty(invFac))
                            invFac = f;
                    }
                    else if (string.IsNullOrEmpty(defFac))
                    {
                        defFac = f;
                    }
                    if (!string.IsNullOrEmpty(invFac) && !string.IsNullOrEmpty(defFac))
                        break;
                }
            }

            string leftFormatted = AiCore.FormatFactionWithAlliance(mirroredNow ? defFac : invFac);
            string rightFormatted = AiCore.FormatFactionWithAlliance(mirroredNow ? invFac : defFac);

            Transform mainRowTr = gui.mainRow.transform;
            bool layoutDirty = false;

            if (_cachedMissionStatusGuiPtr != gui.Pointer ||
                !AiCore.IsUnityAlive(_leftFactionText) ||
                !AiCore.IsUnityAlive(_rightFactionText) ||
                !AiCore.IsUnityAlive(_leftFactionTextGo) ||
                !AiCore.IsUnityAlive(_rightFactionTextGo))
            {
                _cachedMissionStatusGuiPtr = gui.Pointer;
                _lastLeftFacStr = null;
                _lastRightFacStr = null;
                _leftAppliedPrefW = 0f;
                _rightAppliedPrefW = 0f;
                _leftFactionText = CreateObjectiveBarFactionLabel(
                    "BH_FactionLeft",
                    mainRowTr,
                    gui.ticketsText,
                    isLeftSide: true,
                    out _leftFactionTextGo,
                    out _leftFactionLayout);
                _rightFactionText = CreateObjectiveBarFactionLabel(
                    "BH_FactionRight",
                    mainRowTr,
                    gui.ticketsText,
                    isLeftSide: false,
                    out _rightFactionTextGo,
                    out _rightFactionLayout);
                layoutDirty = true;
            }

            // Keep BH_FactionLeft immediately before flag_invaders (and after sibling 0 'bg' so it renders above the bar)
            int flagInvIdx = gui.flagInvaders.transform.GetSiblingIndex();
            Transform leftTr = _leftFactionTextGo.transform;
            int leftIdx = leftTr.GetSiblingIndex();
            int desiredLeftIdx = leftIdx < flagInvIdx ? flagInvIdx - 1 : flagInvIdx;
            if (mainRowTr.childCount > 0)
            {
                Transform child0 = mainRowTr.GetChild(0);
                if (!AiCore.IsUnityAlive(child0) || child0.Pointer != leftTr.Pointer)
                {
                    if (flagInvIdx > 0 && desiredLeftIdx < 1)
                        desiredLeftIdx = 1;
                }
            }
            if (leftIdx != desiredLeftIdx)
            {
                leftTr.SetSiblingIndex(desiredLeftIdx);
                layoutDirty = true;
            }

            // Keep BH_FactionRight as the last child in mainRow (immediately after flag_defenders)
            int lastIdx = mainRowTr.childCount - 1;
            Transform rightTr = _rightFactionTextGo.transform;
            if (rightTr.GetSiblingIndex() != lastIdx)
            {
                rightTr.SetAsLastSibling();
                layoutDirty = true;
            }

            if (_lastLeftFacStr != leftFormatted)
            {
                _lastLeftFacStr = leftFormatted;
                _leftFactionText.text = leftFormatted;
                _leftAppliedPrefW = 0f;
                layoutDirty = true;
            }
            if (_lastRightFacStr != rightFormatted)
            {
                _lastRightFacStr = rightFormatted;
                _rightFactionText.text = rightFormatted;
                _rightAppliedPrefW = 0f;
                layoutDirty = true;
            }

            bool showLeft = !string.IsNullOrEmpty(leftFormatted);
            bool showRight = !string.IsNullOrEmpty(rightFormatted);
            if (AiCore.FastActiveSelf(_leftFactionTextGo) != showLeft)
            {
                _leftFactionTextGo.SetActive(showLeft);
                layoutDirty = true;
            }
            if (AiCore.FastActiveSelf(_rightFactionTextGo) != showRight)
            {
                _rightFactionTextGo.SetActive(showRight);
                layoutDirty = true;
            }

            if (showLeft && _leftAppliedPrefW <= 0f && AiCore.IsUnityAlive(_leftFactionLayout))
            {
                float w = _leftFactionText.preferredWidth;
                if (w > 1f)
                {
                    _leftAppliedPrefW = MathF.Ceiling(w) + 6f;
                    _leftFactionLayout.preferredWidth = _leftAppliedPrefW;
                    layoutDirty = true;
                }
                else
                {
                    _leftFactionLayout.preferredWidth = -1f;
                }
            }
            if (showRight && _rightAppliedPrefW <= 0f && AiCore.IsUnityAlive(_rightFactionLayout))
            {
                float w = _rightFactionText.preferredWidth;
                if (w > 1f)
                {
                    _rightAppliedPrefW = MathF.Ceiling(w) + 6f;
                    _rightFactionLayout.preferredWidth = _rightAppliedPrefW;
                    layoutDirty = true;
                }
                else
                {
                    _rightFactionLayout.preferredWidth = -1f;
                }
            }

            if (layoutDirty)
            {
                RebuildObjectiveBarLayout(gui);
            }
        }

        private static IntPtr _lastNormalizedFreeCamLockonPtr;

        [HarmonyPatch(typeof(CinematicCameraGUI), nameof(CinematicCameraGUI.EnableCinematicCamera))]
        public static class CinematicCameraGUI_EnableCinematicCamera_Patch
        {
            public static void Postfix()
            {
                try
                {
                    _spectatorModeCacheFrame = -1;
                    _lastNormalizedFreeCamLockonPtr = IntPtr.Zero;
                    MaintainSpectatorHudVisibility();
                    if (!VisionConfig.EnableMod.Value)
                        return;

                    Camera cam = ResourcesManager.mainCamera;
                    if (cam == null || cam.transform == null)
                        return;

                    if (cam.transform.parent != null)
                        cam.transform.SetParent(null, true);

                    Vector3 eul = cam.transform.eulerAngles;
                    if (Mathf.Abs(Mathf.DeltaAngle(0f, eul.z)) > 0.5f)
                    {
                        eul.z = 0f;
                        cam.transform.eulerAngles = eul;
                    }

                    CinematicCameraController ctrl = cam.GetComponent<CinematicCameraController>();
                    if (ctrl != null)
                    {
                        ctrl.targetPosition = cam.transform.position;
                        Vector3 tr = cam.transform.eulerAngles;
                        if (tr.x > 180f) tr.x -= 360f;
                        tr.z = 0f;
                        ctrl.targetRotation = tr;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(CinematicCameraGUI), nameof(CinematicCameraGUI.Close))]
        public static class CinematicCameraGUI_Close_Patch
        {
            public static void Postfix()
            {
                try
                {
                    _spectatorModeCacheFrame = -1;
                    _lastNormalizedFreeCamLockonPtr = IntPtr.Zero;
                    if (!VisionConfig.EnableMod.Value)
                        return;

                    PlayerController pc = PlayerController.currentController;
                    if (pc != null && pc.ControlledCharacter != null && pc.ControlledCharacter.IsAlive)
                    {
                        PlayerController.UpdateCameraParent();
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.LateUpdate))]
        public static class PlayerController_LateUpdate_Patch
        {
            public static bool Prefix()
            {
                return !VisionConfig.EnableMod.Value || !CinematicCameraGUI.cinematicCameraEnabled;
            }
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.ShakeCameraRoutine))]
        public static class PlayerController_ShakeCameraRoutine_Patch
        {
            public static bool Prefix()
            {
                return !VisionConfig.EnableMod.Value || !CinematicCameraGUI.cinematicCameraEnabled;
            }
        }

        [HarmonyPatch(typeof(CinematicCameraController), nameof(CinematicCameraController.TrackingRigidbody))]
        public static class CinematicCameraController_TrackingRigidbody_Patch
        {
            public static bool Prefix(ref bool __result)
            {
                if (!VisionConfig.EnableMod.Value)
                    return true;

                __result = false;
                return false;
            }
        }

        [HarmonyPatch(typeof(CinematicCameraController), nameof(CinematicCameraController.MoveAndRotateCamera))]
        public static class CinematicCameraController_MoveAndRotateCamera_Patch
        {
            public static void Prefix(CinematicCameraController __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value)
                        return;

                    Transform curLock = CinematicCameraController.lockonTarget;
                    if (curLock == null || curLock.Pointer == IntPtr.Zero)
                    {
                        _spectatorModeCacheFrame = -1;
                    _lastNormalizedFreeCamLockonPtr = IntPtr.Zero;
                        return;
                    }

                    if (curLock.Pointer != _lastNormalizedFreeCamLockonPtr)
                    {
                        Vehicle veh = null;
                        Transform rootTr = curLock.root;
                        if (!ReferenceEquals(rootTr, null) && rootTr.Pointer != IntPtr.Zero &&
                            AiCore.TryGetVehicleHandles(rootTr.Pointer, out AiCore.VehicleFastHandles rootVehH))
                        {
                            veh = rootVehH.Ref;
                        }
                        if (veh == null)
                            veh = curLock.GetComponent<Vehicle>();
                        if (veh == null && !ReferenceEquals(rootTr, null))
                            veh = rootTr.GetComponent<Vehicle>();
                        if (veh == null)
                        {
                            Transform walk = curLock.parent;
                            for (int hop = 0; hop < 4 && AiCore.IsUnityAlive(walk); hop++)
                            {
                                veh = walk.GetComponent<Vehicle>();
                                if (veh != null)
                                    break;
                                walk = walk.parent;
                            }
                        }
                        if (veh != null && veh.transform != null && veh.transform.Pointer != curLock.Pointer)
                        {
                            Vector3 worldLockPt = curLock.TransformPoint(CinematicCameraController.lockonLocalPosition);
                            CinematicCameraController.lockonTarget = veh.transform;
                            CinematicCameraController.lockonLocalPosition = veh.transform.InverseTransformPoint(worldLockPt);
                            curLock = veh.transform;
                        }
                        _lastNormalizedFreeCamLockonPtr = curLock.Pointer;
                    }
                }
                catch { }
            }

            public static void Postfix(CinematicCameraController __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || CinematicCameraController.lockonTarget == null)
                        return;

                    Vector3 tr = __instance.targetRotation;
                    if (Mathf.Abs(tr.z) > 0.01f)
                    {
                        tr.z = 0f;
                        __instance.targetRotation = tr;
                    }
                }
                catch { }
            }
        }

        // ============================================================================
        // 4b. CALM AUTO BATTLE CAMERA (CameraDirector ANTI-THRASH & SMOOTHING)
        //  - Enforces a 3.5s minimum shot hold & 1.5s cut cooldown on reactive cuts.
        //  - Bypasses vanilla's 0-grace 0.8s lookahead raycast and instant TwoShot
        //    enemy-drop aborts while letting TwoShot linger ~2s on the victor.
        //  - Extends shotDurationRange (10-16s), blockedGraceSeconds (1.35s), and
        //    too-close grace (1.0s), while softening damping & handheld jitter.
        //  - Drives vehicle/plane Auto Camera smoothly on every LateUpdate render frame.
        // ============================================================================
        private const float CalmAutoCamMinHoldSeconds = 3.5f;
        private const float CalmAutoCamCutCooldownSeconds = 1.5f;
        private const float CalmAutoCamTooCloseGraceSeconds = 1.0f;
        private const float CalmAutoCamHoverSuppressSeconds = 4.5f;

        private static IntPtr _calmAutoCamDirectorPtr;
        private static bool _calmAutoCamApplied;
        private static bool _calmAutoCamAppliedIsAir;
        private static float _calmAutoCamTooCloseHold;
        private static float _calmAutoCamNextCutAllowedT;

        private static bool IsCalmAutoCameraEnabled()
        {
            return VisionConfig.EnableMod.Value &&
                   VisionConfig.EnableCalmAutoCamera != null &&
                   VisionConfig.EnableCalmAutoCamera.Value;
        }

        private static void SyncCalmAutoCameraSettings(CameraDirector dir, bool forceResetTracker = false)
        {
            if (dir == null || dir.Pointer == IntPtr.Zero)
                return;

            if (forceResetTracker || dir.Pointer != _calmAutoCamDirectorPtr)
            {
                _calmAutoCamDirectorPtr = dir.Pointer;
                _calmAutoCamApplied = false;
                _calmAutoCamAppliedIsAir = false;
                _calmAutoCamTooCloseHold = 0f;
                _calmAutoCamNextCutAllowedT = 0f;
            }

            if (IsCalmAutoCameraEnabled())
            {
                IntPtr subjPtr = AiCore.GetRawCameraDirectorSubjectPtr(dir);
                bool isAir = false;
                if (subjPtr != IntPtr.Zero)
                {
                    AiCore.TryResolveSpottableByPtr(subjPtr, out AiCore.SoldierFastHandles subjSolH, out AiCore.VehicleFastHandles subjVehH, out bool subjNonUnit);
                    if (subjVehH != null)
                        isAir = subjVehH.IsAir;
                    else if (subjSolH == null && subjNonUnit)
                    {
                        IShotTarget subj = dir._subject;
                        isAir = subj != null && subj.IsAirTarget();
                    }
                }

                if (_calmAutoCamApplied && _calmAutoCamAppliedIsAir == isAir)
                    return;

                dir.shotDurationRange = new Vector2(10.0f, 16.0f);
                dir.deathHoldSeconds = 2.6f;
                dir.blockedGraceSeconds = 1.35f;
                dir.cameraProbeRadius = 0.25f;
                dir.handheldPosAmp = 0.012f;
                dir.handheldRotAmpDeg = 0.20f;
                dir.handheldFrequency = 0.55f;
                dir.firingKickBoost = 1.10f;
                dir.posSmooth = isAir ? 6.0f : 4.2f;
                dir.rotSmooth = isAir ? 5.5f : 4.2f;
                _calmAutoCamApplied = true;
                _calmAutoCamAppliedIsAir = isAir;
            }
            else if (_calmAutoCamApplied)
            {
                dir.shotDurationRange = new Vector2(5.0f, 9.0f);
                dir.deathHoldSeconds = 2.2f;
                dir.blockedGraceSeconds = 0.30f;
                dir.cameraProbeRadius = 0.30f;
                dir.handheldPosAmp = 0.035f;
                dir.handheldRotAmpDeg = 0.60f;
                dir.handheldFrequency = 1.10f;
                dir.firingKickBoost = 1.35f;
                dir.posSmooth = 8.0f;
                dir.rotSmooth = 9.0f;
                _calmAutoCamApplied = false;
                _calmAutoCamAppliedIsAir = false;
                _calmAutoCamTooCloseHold = 0f;
                _calmAutoCamNextCutAllowedT = 0f;
            }
        }

        [HarmonyPatch(typeof(CameraDirector), nameof(CameraDirector.Awake))]
        public static class CameraDirector_Awake_Patch
        {
            public static void Prefix(CameraDirector __instance)
            {
                try
                {
                    SyncCalmAutoCameraSettings(__instance, forceResetTracker: true);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(CameraDirector), nameof(CameraDirector.Update))]
        public static class CameraDirector_Update_Patch
        {
            public static void Prefix(CameraDirector __instance)
            {
                try
                {
                    SyncCalmAutoCameraSettings(__instance);
                    if (!IsCalmAutoCameraEnabled() || !AiCore.IsUnityAlive(__instance))
                        return;

                    float now = AiCore.FastTime;
                    IntPtr subjPtr = AiCore.GetRawCameraDirectorSubjectPtr(__instance);
                    bool validSubj = false;
                    if (subjPtr != IntPtr.Zero)
                    {
                        if (AiCore.TryResolveSpottableByPtr(subjPtr, out AiCore.SoldierFastHandles subjSolH, out AiCore.VehicleFastHandles subjVehH, out bool subjNonUnit))
                        {
                            validSubj = subjSolH != null || subjVehH != null || (subjNonUnit && __instance._subject != null && __instance._subject.IsValidSubject());
                        }
                        else
                        {
                            IShotTarget subj = __instance._subject;
                            validSubj = subj != null && subj.IsValidSubject();
                        }
                    }
                    if (validSubj)
                    {
                        // Gate off 0-grace 0.8s lookahead cuts and 0-grace TwoShot enemy-drop aborts;
                        // live LOS occlusion still accumulates under blockedGraceSeconds (1.35s).
                        if (__instance._nextRetryT < now + 0.25f)
                            __instance._nextRetryT = now + 0.25f;

                        if (__instance._collisionTooClose)
                            _calmAutoCamTooCloseHold += AiCore.FastDeltaTime;
                        else
                            _calmAutoCamTooCloseHold = 0f;

                        if (_calmAutoCamTooCloseHold < CalmAutoCamTooCloseGraceSeconds)
                            __instance._tooCloseT = 0f;

                        if (__instance._shot.type == CameraDirector.ShotType.TwoShot)
                        {
                            IntPtr twoShotPtr = AiCore.GetRawCameraDirectorTwoShotEnemyPtr(__instance);
                            if (twoShotPtr == IntPtr.Zero || !AiCore.TryResolveSpottableByPtr(twoShotPtr, out _, out _, out _))
                            {
                                CameraDirector.Shot s = __instance._shot;
                                float targetEnd = AiCore.Max(s.startTime + CalmAutoCamMinHoldSeconds, now + 2.0f);
                                if (s.endTime > targetEnd)
                                {
                                    s.endTime = targetEnd;
                                    __instance._shot = s;
                                }
                            }
                        }
                    }
                    else
                    {
                        _calmAutoCamTooCloseHold = 0f;
                        if (__instance._nextRetryT > now + 1.0f)
                            __instance._nextRetryT = now;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(CameraDirector), nameof(CameraDirector.CutOrRetryLater))]
        public static class CameraDirector_CutOrRetryLater_Patch
        {
            public static bool Prefix(CameraDirector __instance)
            {
                try
                {
                    if (!IsCalmAutoCameraEnabled() || !AiCore.IsUnityAlive(__instance))
                        return true;

                    float now = AiCore.FastTime;
                    float elapsed = now - __instance._shot.startTime;
                    if (elapsed < CalmAutoCamMinHoldSeconds || now < _calmAutoCamNextCutAllowedT)
                        return false;

                    _calmAutoCamNextCutAllowedT = now + CalmAutoCamCutCooldownSeconds;
                    _calmAutoCamTooCloseHold = 0f;
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(CameraDirector), nameof(CameraDirector.FixedUpdate))]
        public static class CameraDirector_FixedUpdate_Patch
        {
            public static bool Prefix()
            {
                return !IsCalmAutoCameraEnabled();
            }
        }

        [HarmonyPatch(typeof(CameraDirector), nameof(CameraDirector.LateUpdate))]
        public static class CameraDirector_LateUpdate_Patch
        {
            public static bool Prefix(CameraDirector __instance)
            {
                if (!IsCalmAutoCameraEnabled() || __instance == null)
                    return true;

                try
                {
                    __instance._appliedInFixed = false;
                    __instance.ApplyShotPose();
                    return false;
                }
                catch
                {
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(CameraDirector), nameof(CameraDirector.RefreshBrowsingSuppression))]
        public static class CameraDirector_RefreshBrowsingSuppression_Patch
        {
            public static void Prefix(out float __state)
            {
                __state = CameraDirector._hoverSuppressedUntil;
            }

            public static void Postfix(float __state)
            {
                try
                {
                    if (!IsCalmAutoCameraEnabled())
                        return;

                    // Only extend when vanilla mutated _hoverSuppressedUntil on this frame (pointer over UI).
                    if (AiCore.Abs(CameraDirector._hoverSuppressedUntil - __state) > 0.0001f)
                    {
                        float targetUntil = AiCore.FastTime + CalmAutoCamHoverSuppressSeconds;
                        if (CameraDirector._hoverSuppressedUntil < targetUntil)
                            CameraDirector._hoverSuppressedUntil = targetUntil;
                    }
                }
                catch { }
            }
        }

        // Native MissionStatusGUI.LateUpdate (0x1804AB520) sets guiEnabled = false (skipping RefreshData) whenever
        // ControlledCharacter == null, and unconditionally calls panel.SetActive(false) whenever cinematicCameraEnabled
        // is true! In Spectator/Free-Cam, handle the Objective Bar directly in Prefix and return false so vanilla
        // cannot toggle panel.SetActive(false) every frame (eliminates 250 Hz Unity Canvas rebuild thrashing).
        [HarmonyPatch(typeof(MissionStatusGUI), nameof(MissionStatusGUI.LateUpdate))]
        [CompatDomain(CompatYieldFlags.SpectatorHudRetention)]
        public static class MissionStatusGUI_LateUpdate_Patch
        {
            public static bool Prefix(MissionStatusGUI __instance)
            {
                if (!IsSpectatorCameraModeActive(out _, out bool canShowOverlays) ||
                    Pause.isPaused ||
                    InventoryPanel.isOpen)
                {
                    return true;
                }

                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (!AiCore.IsUnityAlive(__instance) || !AiCore.IsUnityAlive(__instance.panel))
                        return false;

                    bool mirroredNow = __instance.flagsMirrored;
                    _lastMissionStatusFlagsMirrored = mirroredNow;

                    bool showSpecBar = canShowOverlays &&
                                       ModCompat.IsEnabled(VisionConfig.EnableSpectatorHudRetention, CompatYieldFlags.SpectatorHudRetention) &&
                                       ActiveSpectatorHudMode != SpectatorTacticalHudMode.CleanCinema;
                    if (!showSpecBar)
                    {
                        if (AiCore.FastActiveSelf(__instance.panel))
                            __instance.panel.SetActive(false);
                        return false;
                    }

                    bool panelWasActivated = false;
                    if (!AiCore.FastActiveSelf(__instance.panel))
                    {
                        __instance.panel.SetActive(true);
                        panelWasActivated = true;
                    }

                    float now = AiCore.FastUnscaledTime;
                    bool didRefresh = false;
                    if (now >= _nextSpectatorMissionRefreshTime || now + 5.0f < _nextSpectatorMissionRefreshTime)
                    {
                        _nextSpectatorMissionRefreshTime = now + 0.25f;
                        __instance.RefreshData();
                        didRefresh = true;
                    }

                    bool luaMaster = MissionStatusGUI.lua_masterEnabled;
                    bool luaVersionChanged = luaMaster && __instance.appliedLuaVersion != MissionStatusGUI.lua_version;
                    if (didRefresh || panelWasActivated || luaVersionChanged)
                    {
                        bool showMainRow = !luaMaster || MissionStatusGUI.lua_vanillaBar;
                        if (AiCore.IsUnityAlive(__instance.mainRow) && AiCore.FastActiveSelf(__instance.mainRow) != showMainRow)
                            __instance.mainRow.SetActive(showMainRow);

                        bool hasLuaFields = luaMaster && MissionStatusGUI.lua_fields != null && MissionStatusGUI.lua_fields.Count > 0;
                        if (AiCore.IsUnityAlive(__instance.fieldsRow) && AiCore.FastActiveSelf(__instance.fieldsRow) != hasLuaFields)
                            __instance.fieldsRow.SetActive(hasLuaFields);
                        if (AiCore.IsUnityAlive(__instance.fieldsRowRight) && AiCore.FastActiveSelf(__instance.fieldsRowRight) != hasLuaFields)
                            __instance.fieldsRowRight.SetActive(hasLuaFields);

                        if (luaVersionChanged)
                        {
                            __instance.appliedLuaVersion = MissionStatusGUI.lua_version;
                            __instance.ApplyLuaFields();
                        }
                    }

                    var slots = __instance.objSlots;
                    if (slots != null)
                    {
                        float step = AiCore.Max(0.005f, AiCore.FastUnscaledDeltaTime * 2.5f);
                        int sLen = slots.Count;
                        for (int i = 0; i < sLen; i++)
                        {
                            var slot = slots[i];
                            if (slot != null && AiCore.FastActiveSelf(slot.go) && AiCore.IsUnityAlive(slot.fill))
                            {
                                float curFill = slot.fill.fillAmount;
                                float tgtFill = slot.targetFill;
                                float diff = tgtFill - curFill;
                                if (AiCore.Abs(diff) > 0.0005f)
                                {
                                    slot.fill.fillAmount = AiCore.Abs(diff) <= step
                                        ? tgtFill
                                        : curFill + (diff > 0f ? step : -step);
                                }
                            }
                        }
                    }

                    if (panelWasActivated || didRefresh)
                    {
                        if (AiCore.IsUnityAlive(__instance.panelGroup) && __instance.panelGroup.alpha < 0.90f)
                            __instance.panelGroup.alpha = 0.95f;
                    }

                    bool needSpecLabels = VisionConfig.EnableObjectiveBarFactionNames.Value
                        ? !ShouldSkipMissionStatusFactionLabelUpdate(__instance, mirroredNow, now)
                        : (AiCore.FastActiveSelf(_leftFactionTextGo) || AiCore.FastActiveSelf(_rightFactionTextGo));
                    if (needSpecLabels)
                        UpdateMissionStatusFactionLabels(__instance);

                    return false;
                }
                catch
                {
                    return true;
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UiMarkers, profStart);
                }
            }

            public static void Postfix(MissionStatusGUI __instance)
            {
                if (!VisionConfig.EnableMod.Value || IsSpectatorCameraModeActive(out _, out _))
                    return;

                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (!AiCore.IsUnityAlive(__instance))
                        return;

                    bool mirroredNow = __instance.flagsMirrored;
                    _lastMissionStatusFlagsMirrored = mirroredNow;

                    if (AiCore.FastActiveSelf(__instance.panel))
                    {
                        bool needLabels = VisionConfig.EnableObjectiveBarFactionNames.Value
                            ? !ShouldSkipMissionStatusFactionLabelUpdate(__instance, mirroredNow, AiCore.FastUnscaledTime)
                            : (AiCore.FastActiveSelf(_leftFactionTextGo) || AiCore.FastActiveSelf(_rightFactionTextGo));
                        if (needLabels)
                            UpdateMissionStatusFactionLabels(__instance);
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UiMarkers, profStart);
                }
            }
        }

        // Native ObjectiveGUI.LateUpdate (0x1804BA6B0) hides 3D world objective markers (guiPanel.SetActive(false))
        // whenever cinematicCameraEnabled is true OR ControlledCharacter == null. Handle spectator markers directly
        // in Prefix and return false so vanilla cannot toggle guiPanel.SetActive(false) every frame!
        [HarmonyPatch(typeof(ObjectiveGUI), nameof(ObjectiveGUI.LateUpdate))]
        [CompatDomain(CompatYieldFlags.SpectatorHudRetention)]
        public static class ObjectiveGUI_LateUpdate_Patch
        {
            public static bool Prefix(ObjectiveGUI __instance)
            {
                if (!IsSpectatorCameraModeActive(out _, out bool canShowOverlays) ||
                    Pause.isPaused ||
                    InventoryPanel.isOpen)
                {
                    return true;
                }

                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (!AiCore.IsUnityAlive(__instance) || !AiCore.IsUnityAlive(__instance.guiPanel))
                        return false;

                    AiCore.GetCachedSystemUiSettings(out _, out bool disable3DMarkers);
                    bool allow3DMarkers = !disable3DMarkers;
                    IntPtr taskPtr = AiCore.GetRawObjectiveGuiCurrentTaskPtr(__instance);
                    bool isRetreatTask = AiCore.IsMissionTaskRetreatPtr(taskPtr);
                    bool isHighlightTask = !isRetreatTask && AiCore.IsMissionTaskHighlightPositionPtr(taskPtr);
                    bool isPublicObjective = taskPtr != IntPtr.Zero &&
                                             !isRetreatTask &&
                                             (!isHighlightTask || !AiCore.IsMissionTaskHighlightRemovedFast(taskPtr));
                    bool wantWorldMarker = canShowOverlays &&
                                           allow3DMarkers &&
                                           isPublicObjective &&
                                           ModCompat.IsEnabled(VisionConfig.EnableSpectatorHudRetention, CompatYieldFlags.SpectatorHudRetention) &&
                                           ActiveSpectatorHudMode != SpectatorTacticalHudMode.CleanCinema;

                    if (!wantWorldMarker)
                    {
                        if (AiCore.FastActiveSelf(__instance.guiPanel))
                            __instance.guiPanel.SetActive(false);
                        return false;
                    }

                    float now = AiCore.FastUnscaledTime;
                    if (now >= __instance.nextUpdateTime || __instance.nextUpdateTime - now > 5.0f)
                    {
                        __instance.nextUpdateTime = now + 0.25f;
                        __instance.RefreshData();
                    }

                    if (__instance.currentBaseAlpha <= 0.05f)
                    {
                        __instance.currentBaseAlpha = 0.85f;
                        __instance.slowTargetAlpha = 0.85f;
                        if (__instance.currentAlpha < 0.15f)
                            __instance.currentAlpha = 0.85f;
                    }

                    if (!AiCore.FastActiveSelf(__instance.guiPanel))
                        __instance.guiPanel.SetActive(true);

                    __instance.UpdateGUI();
                    __instance.UpdateSmoothing();
                    return false;
                }
                catch
                {
                    return true;
                }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UiMarkers, profStart);
                }
            }
        }

        private static string ResolveSpectatorRefFaction(BattleData bd)
        {
            string playerFaction = BattleManager.PlayerFaction;
            if (!string.IsNullOrEmpty(playerFaction))
                return playerFaction;

            if (bd == null)
                return null;

            return _lastMissionStatusFlagsMirrored
                ? bd.GetDefendersFaction()
                : bd.GetInvadersFaction();
        }

        // Vanilla MissionTaskScripted.GetTaskCompletationColor (0x180583E60) only checks
        // ResourcesManager.IsEnemyFaction when ControlledCharacter != null, so in Spectator Mode
        // both Invader-held and Defender-held Conquest objectives fall through to BLUE_MISSION_TEXT.
        [HarmonyPatch(typeof(MissionTaskScripted), nameof(MissionTaskScripted.GetTaskCompletationColor))]
        public static class MissionTaskScripted_GetTaskCompletationColor_Patch
        {
            public static void Postfix(MissionTaskScripted __instance, ref Color __result)
            {
                if (__instance == null)
                    return;

                if (AiCore.GetCachedLocalPlayerHandles().HasControlledCharacter)
                    return;

                string secured = __instance.securedFaction;
                if (secured != null && secured.Length == 0)
                {
                    __result = MissionTask.GRAY_MISSION_TEXT;
                    return;
                }

                BattleData bd = BattleManager.GetCurrentBattleData();
                if (bd == null)
                    return;

                string refFaction = ResolveSpectatorRefFaction(bd);
                if (string.IsNullOrEmpty(refFaction))
                    return;

                string ownerFaction = !string.IsNullOrEmpty(secured)
                    ? secured
                    : bd.GetInvadersFaction();
                if (string.IsNullOrEmpty(ownerFaction))
                    return;

                __result = AiCore.AreEnemyFactions(refFaction, ownerFaction)
                    ? MissionTask.RED_MISSION_TEXT
                    : MissionTask.BLUE_MISSION_TEXT;
            }
        }

        // Standard Attack/Defend Operations use MissionTaskConquerArea.GetTaskCompletationColor,
        // which also falls back to BLUE_MISSION_TEXT in Spectator Mode when ControlledCharacter == null.
        [HarmonyPatch(typeof(MissionTaskConquerArea), nameof(MissionTaskConquerArea.GetTaskCompletationColor))]
        public static class MissionTaskConquerArea_GetTaskCompletationColor_Patch
        {
            public static void Postfix(MissionTaskConquerArea __instance, ref Color __result)
            {
                if (__instance == null)
                    return;

                if (AiCore.GetCachedLocalPlayerHandles().HasControlledCharacter)
                    return;

                BattleData bd = BattleManager.GetCurrentBattleData();
                if (bd == null)
                    return;

                string refFaction = ResolveSpectatorRefFaction(bd);
                string invaders = bd.GetInvadersFaction();
                if (string.IsNullOrEmpty(refFaction) || string.IsNullOrEmpty(invaders))
                    return;

                __result = AiCore.AreEnemyFactions(refFaction, invaders)
                    ? MissionTask.RED_MISSION_TEXT
                    : MissionTask.BLUE_MISSION_TEXT;
            }
        }

        // Guards native ObjectiveGUI.SetPhase (0x1804BB9F0) -> ObjectiveGUI.UpdateGUI (0x1804BBD80) against infinite
        // recursion (0xC00000FD STATUS_STACK_OVERFLOW): in UpdateGUI, Around phase tests localPos.x/canvasPos.x signs
        // and EllipseFrac < 0.96 without checking localPos.z > 0f, ping-ponging InFront <-> Around when an objective
        // behind the camera crosses the vertical centerline.
        [HarmonyPatch(typeof(ObjectiveGUI), nameof(ObjectiveGUI.SetPhase))]
        public static class ObjectiveGUI_SetPhase_Patch
        {
            [ThreadStatic]
            private static int _objectiveGuiSetPhaseDepth;

            public static bool Prefix(ObjectiveGUI __instance, ObjectiveGuiPhase __0, out bool __state)
            {
                __state = false;
                try
                {
                    if (_objectiveGuiSetPhaseDepth >= 2)
                        return false;

                    if (__0 == ObjectiveGuiPhase.InFront &&
                        __instance != null &&
                        __instance.currentTask != null)
                    {
                        Camera cam = ResourcesManager.mainCamera;
                        if (cam != null && cam.transform != null)
                        {
                            Vector3 localPos = cam.transform.InverseTransformPoint(__instance.GetTaskDestination());
                            if (localPos.z <= 0.01f)
                                return false;
                        }
                    }

                    _objectiveGuiSetPhaseDepth++;
                    __state = true;
                }
                catch { }
                return true;
            }

            public static void Finalizer(Exception __exception, bool __state)
            {
                if (__state && _objectiveGuiSetPhaseDepth > 0)
                    _objectiveGuiSetPhaseDepth--;
            }
        }
        // ============================================================================
        // 5. VANILLA VISUAL FIX: SMOKE & WATER BLOOD SPRAY OCCLUSION FIX
        // Eliminates disembodied "ghost" blood sprays floating on top of smoke or water:
        //  1) Underwater & Cross-Water Hits: BulletInstance.OnHit sets onWater = true
        //     only when hitting Layer 4 (Water), so bullets hitting submerged/wading
        //     Soldier BodyPart colliders spawn airborne "ImpactFX_flesh" underwater.
        //  2) Tactical Smoke Volumes: ResourcesManager.PlayImpactEffect checks camera
        //     frustum (PointInCameraView) without checking smoke-collider LOS, causing
        //     red blood clouds to pop over opaque smoke screens. Swapping to vanilla's
        //     pooled "ImpactFX_flesh_noBlood" preserves 100% of bullet-flesh impact audio.
        //  3) Ambient Map, Burning Vehicle & Explosion Smoke Depth Sorting: Normalizes
        //     pooled ImpactFX_flesh ParticleSystemRenderers once per pooled instance
        //     (renderQueue = 2950 [Transparent-50], sortingOrder = -20, sortingFudge = +50m)
        //     so blood still renders in the Transparent pass after all opaque/cutout world
        //     geometry (<= 2450), while every Queue=3000 smoke/fire/dust/water particle
        //     system is guaranteed to draw AFTER (over) blood mist regardless of emitter distance.
        //  4) Corpse Dismemberment Decals & Ground Blood Puddles: Normalizes vanilla
        //     LimbLeftoverManager blood decals (KriptoFX/FPS_Pack/Decal at Queue=3000,
        //     ZTest=Always, Cull=Front, DstColor*Zero blend -> renderQueue = 2910,
        //     sortingOrder = -20) and CorvoDecal blood_puddle_* pools (2990 -> 2940,
        //     sortingOrder = -20) so corpse blood renders after opaque depth copy (<= 2500)
        //     but strictly before Queue=3000 smoke particles, preventing X-ray blood over smoke.
        // ============================================================================
        private struct OriginalBloodRendererState
        {
            public Renderer Renderer;
            public int SortingOrder;
            public ParticleSystemRenderer PsRenderer;
            public float SortingFudge;
        }

        private struct OriginalBloodMaterialState
        {
            public Material Mat;
            public int RenderQueue;
        }

        private static readonly HashSet<IntPtr> _inspectedBloodFxRoots = new HashSet<IntPtr>(64);
        private static readonly HashSet<IntPtr> _inspectedBloodMatPtrs = new HashSet<IntPtr>(32);
        private static readonly HashSet<IntPtr> _suppressedBloodFxRoots = new HashSet<IntPtr>(64);
        private static readonly List<OriginalBloodRendererState> _modifiedBloodRenderers = new List<OriginalBloodRendererState>(32);
        private static readonly List<OriginalBloodMaterialState> _modifiedBloodMaterials = new List<OriginalBloodMaterialState>(32);
        private static Il2CppSystem.Action<GameObject> _cachedBloodFxShowCallback;
        private static Il2CppSystem.Action<GameObject> _cachedBloodFxSuppressCallback;
        private static bool _loggedBloodRendererNormalization;
        private static bool _loggedBloodDecalNormalization;

        internal static void NormalizeSingleBloodMaterial(Material mat, int targetQueue = 2950, bool trackForRestore = true)
        {
            if (mat == null || mat.Pointer == IntPtr.Zero)
                return;

            int origQueue = mat.renderQueue;
            if (origQueue > targetQueue && origQueue <= 4000)
            {
                if (trackForRestore && _inspectedBloodMatPtrs.Add(mat.Pointer) && _modifiedBloodMaterials.Count < 256)
                {
                    _modifiedBloodMaterials.Add(new OriginalBloodMaterialState
                    {
                        Mat = mat,
                        RenderQueue = origQueue
                    });
                }
                mat.renderQueue = targetQueue;
            }
        }

        private static bool IsTempMaterialInstance(Material mat)
        {
            return mat != null &&
                   !string.IsNullOrEmpty(mat.name) &&
                   mat.name.IndexOf("(Instance)", StringComparison.Ordinal) >= 0;
        }

        private static bool IsBloodLeftoverDecalMaterial(Material mat)
        {
            if (mat == null || mat.Pointer == IntPtr.Zero)
                return false;

            if (!string.IsNullOrEmpty(mat.name) &&
                mat.name.IndexOf("BloodLeftover", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            Shader sh = mat.shader;
            if (sh == null || string.IsNullOrEmpty(sh.name))
                return false;

            return string.Equals(sh.name, "KriptoFX/FPS_Pack/Decal", StringComparison.Ordinal) ||
                   string.Equals(sh.name, "KriptoFX/BFX/BFX_Decal", StringComparison.Ordinal) ||
                   string.Equals(sh.name, "ER2/BloodSprayPatch", StringComparison.Ordinal);
        }

        private static void TryNormalizeTransparentBloodMaterial(
            Material mat,
            string rendererName,
            bool forceDecalQueue,
            ref bool hasTransparentMat,
            ref int loweredCount)
        {
            if (mat == null || mat.Pointer == IntPtr.Zero)
                return;

            int origQ = mat.renderQueue;
            if (origQ > 2500 && origQ <= 4000)
            {
                hasTransparentMat = true;
                int targetQ = CombatAndSupportPolicy.SelectBloodMaterialTargetQueue(
                    mat.name ?? rendererName,
                    mat.shader != null ? mat.shader.name : null,
                    forceDecalQueue);
                NormalizeSingleBloodMaterial(mat, targetQ, trackForRestore: false);
                if (mat.renderQueue < origQ)
                    loweredCount++;
            }
        }

        internal static int NormalizeBloodPrefabRenderers(GameObject prefabOrRoot, int defaultTargetQueue, bool boostSortingFudge = true)
        {
            if (prefabOrRoot == null || prefabOrRoot.Pointer == IntPtr.Zero)
                return 0;

            var renderers = prefabOrRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers == null || renderers.Length == 0)
                return 0;

            int loweredCount = 0;
            bool forceDecalQueue = defaultTargetQueue <= 2910;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.Pointer == IntPtr.Zero)
                    continue;

                string rName = r.name;
                ParticleSystemRenderer psr = r.TryCast<ParticleSystemRenderer>();
                bool hasPsr = psr != null && psr.Pointer != IntPtr.Zero;
                bool hasTransparentMat = false;

                TryNormalizeTransparentBloodMaterial(r.sharedMaterial, rName, forceDecalQueue, ref hasTransparentMat, ref loweredCount);

                var mats = r.sharedMaterials;
                if (mats != null)
                {
                    for (int m = 0; m < mats.Length; m++)
                        TryNormalizeTransparentBloodMaterial(mats[m], rName, forceDecalQueue, ref hasTransparentMat, ref loweredCount);
                }

                if (hasPsr)
                    TryNormalizeTransparentBloodMaterial(psr.trailMaterial, rName, forceDecalQueue, ref hasTransparentMat, ref loweredCount);

                if (hasTransparentMat)
                {
                    if (r.sortingOrder > -20)
                        r.sortingOrder = -20;
                    if (boostSortingFudge && hasPsr && psr.sortingFudge < 50.0f)
                        psr.sortingFudge = 50.0f;
                }
            }

            return loweredCount;
        }

        private static void NormalizeBloodDecalRenderer(Renderer r, int targetQueue)
        {
            if (r == null || r.Pointer == IntPtr.Zero)
                return;

            Material sm = r.sharedMaterial;
            var mats = r.sharedMaterials;
            bool matched = IsBloodLeftoverDecalMaterial(sm);
            if (!matched && mats != null)
            {
                for (int m = 0; m < mats.Length; m++)
                {
                    if (IsBloodLeftoverDecalMaterial(mats[m]))
                    {
                        matched = true;
                        break;
                    }
                }
            }

            if (!matched)
                return;

            if (r.sortingOrder > -20)
                r.sortingOrder = -20;

            NormalizeSingleBloodMaterial(sm, targetQueue, trackForRestore: !IsTempMaterialInstance(sm));
            if (mats != null)
            {
                for (int m = 0; m < mats.Length; m++)
                    NormalizeSingleBloodMaterial(mats[m], targetQueue, trackForRestore: !IsTempMaterialInstance(mats[m]));
            }

            if (!_loggedBloodDecalNormalization)
            {
                _loggedBloodDecalNormalization = true;
                AiCore.LogDebug(
                    "BloodVfx",
                    $"Normalized corpse blood decal renderer '{r.name}' -> queue {targetQueue}, order -20",
                    10.0f);
            }
        }

        private static void NormalizeBloodImpactRenderers(GameObject go, Renderer[] preFetchedRenderers = null)
        {
            if (go == null || go.Pointer == IntPtr.Zero || !_inspectedBloodFxRoots.Add(go.Pointer))
                return;

            var renderers = preFetchedRenderers ?? go.GetComponentsInChildren<Renderer>(true);
            if (renderers == null)
                return;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.Pointer == IntPtr.Zero)
                    continue;

                int origOrder = r.sortingOrder;
                int targetOrder = origOrder > -20 ? -20 : origOrder;
                ParticleSystemRenderer psr = r.TryCast<ParticleSystemRenderer>();
                bool hasPsr = psr != null && psr.Pointer != IntPtr.Zero;
                float origFudge = hasPsr ? psr.sortingFudge : 0f;
                float targetFudge = (hasPsr && origFudge < 50.0f) ? 50.0f : origFudge;

                if (targetOrder != origOrder || (hasPsr && !Mathf.Approximately(targetFudge, origFudge)))
                {
                    if (_modifiedBloodRenderers.Count < 256)
                    {
                        _modifiedBloodRenderers.Add(new OriginalBloodRendererState
                        {
                            Renderer = r,
                            SortingOrder = origOrder,
                            PsRenderer = hasPsr ? psr : null,
                            SortingFudge = origFudge
                        });
                    }

                    r.sortingOrder = targetOrder;
                    if (hasPsr)
                        psr.sortingFudge = targetFudge;

                    if (!_loggedBloodRendererNormalization)
                    {
                        _loggedBloodRendererNormalization = true;
                        AiCore.LogDebug(
                            "BloodVfx",
                            $"Normalized pooled blood renderer '{r.name}': order {origOrder}->{targetOrder}, fudge {origFudge:F1}->{targetFudge:F1}",
                            10.0f);
                    }
                }

                NormalizeSingleBloodMaterial(r.sharedMaterial);
                var mats = r.sharedMaterials;
                if (mats != null)
                {
                    for (int m = 0; m < mats.Length; m++)
                        NormalizeSingleBloodMaterial(mats[m]);
                }
                if (hasPsr)
                    NormalizeSingleBloodMaterial(psr.trailMaterial);
            }
        }

        private static void OnBloodFxSpawned(GameObject go, bool suppressParticles)
        {
            try
            {
                if (go == null || go.Pointer == IntPtr.Zero)
                    return;

                bool needsInspect = !_inspectedBloodFxRoots.Contains(go.Pointer);
                Renderer[] renderers = null;
                if (needsInspect)
                {
                    renderers = go.GetComponentsInChildren<Renderer>(true);
                    NormalizeBloodImpactRenderers(go, renderers);
                }

                if (suppressParticles)
                {
                    _suppressedBloodFxRoots.Add(go.Pointer);
                    Transform graft = go.transform != null ? go.transform.Find("BloodSprayGraft") : null;
                    if (graft != null && graft.gameObject.activeSelf)
                        graft.gameObject.SetActive(false);

                    renderers ??= go.GetComponentsInChildren<Renderer>(true);
                    if (renderers != null)
                    {
                        for (int i = 0; i < renderers.Length; i++)
                        {
                            Renderer r = renderers[i];
                            if (r != null && r.Pointer != IntPtr.Zero && r.enabled)
                                r.enabled = false;
                        }
                    }

                    var systems = go.GetComponentsInChildren<ParticleSystem>(true);
                    if (systems != null)
                    {
                        for (int i = 0; i < systems.Length; i++)
                        {
                            ParticleSystem ps = systems[i];
                            if (ps != null && ps.Pointer != IntPtr.Zero)
                            {
                                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                                ps.Clear(true);
                            }
                        }
                    }
                }
                else if (_suppressedBloodFxRoots.Remove(go.Pointer))
                {
                    Transform graft = go.transform != null ? go.transform.Find("BloodSprayGraft") : null;
                    if (graft != null && !graft.gameObject.activeSelf)
                        graft.gameObject.SetActive(true);

                    renderers ??= go.GetComponentsInChildren<Renderer>(true);
                    if (renderers != null)
                    {
                        for (int i = 0; i < renderers.Length; i++)
                        {
                            Renderer r = renderers[i];
                            if (r != null && r.Pointer != IntPtr.Zero && !r.enabled)
                                r.enabled = true;
                        }
                    }

                    var systems = go.GetComponentsInChildren<ParticleSystem>(true);
                    if (systems != null)
                    {
                        for (int i = 0; i < systems.Length; i++)
                        {
                            ParticleSystem ps = systems[i];
                            if (ps != null && ps.Pointer != IntPtr.Zero)
                            {
                                ps.Clear(true);
                                ps.Play(true);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static void OnBloodFxSpawnedShow(GameObject go) => OnBloodFxSpawned(go, false);
        private static void OnBloodFxSpawnedSuppress(GameObject go) => OnBloodFxSpawned(go, true);

        private static Il2CppSystem.Action<GameObject> ChainBloodFxCallback(
            Il2CppSystem.Action<GameObject> existing,
            bool suppress)
        {
            if (suppress)
            {
                if (_cachedBloodFxSuppressCallback == null)
                {
                    _cachedBloodFxSuppressCallback = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<GameObject>>(
                        new Action<GameObject>(OnBloodFxSpawnedSuppress));
                }
                if (existing == null || existing.Pointer == IntPtr.Zero)
                    return _cachedBloodFxSuppressCallback;
            }
            else
            {
                if (_cachedBloodFxShowCallback == null)
                {
                    _cachedBloodFxShowCallback = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<GameObject>>(
                        new Action<GameObject>(OnBloodFxSpawnedShow));
                }
                if (existing == null || existing.Pointer == IntPtr.Zero)
                    return _cachedBloodFxShowCallback;
            }

            Il2CppSystem.Action<GameObject> prev = existing;
            return Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<GameObject>>(
                new Action<GameObject>(go =>
                {
                    try { prev?.Invoke(go); } catch { }
                    OnBloodFxSpawned(go, suppress);
                }));
        }

        private static void RestoreBloodRendererDefaults()
        {
            for (int i = 0; i < _modifiedBloodRenderers.Count; i++)
            {
                OriginalBloodRendererState st = _modifiedBloodRenderers[i];
                try
                {
                    if (st.Renderer != null && st.Renderer.Pointer != IntPtr.Zero)
                        st.Renderer.sortingOrder = st.SortingOrder;
                    if (st.PsRenderer != null && st.PsRenderer.Pointer != IntPtr.Zero)
                        st.PsRenderer.sortingFudge = st.SortingFudge;
                }
                catch { }
            }
            for (int i = 0; i < _modifiedBloodMaterials.Count; i++)
            {
                OriginalBloodMaterialState mst = _modifiedBloodMaterials[i];
                try
                {
                    if (mst.Mat != null && mst.Mat.Pointer != IntPtr.Zero && mst.RenderQueue > 0)
                        mst.Mat.renderQueue = mst.RenderQueue;
                }
                catch { }
            }
            _modifiedBloodRenderers.Clear();
            _modifiedBloodMaterials.Clear();
            _inspectedBloodFxRoots.Clear();
            _inspectedBloodMatPtrs.Clear();
            _suppressedBloodFxRoots.Clear();
        }

        [HarmonyPatch(typeof(ResourcesManager), nameof(ResourcesManager.PlayImpactEffect))]
        public static class ResourcesManager_PlayImpactEffect_Patch
        {
            public static void Prefix(
                Vector3 pos,
                ref string impact_prefab_name,
                bool isExplosion,
                string bundle,
                int maxSpawnDistance,
                bool forceSpawnIfNotLooking,
                ref Il2CppSystem.Action<GameObject> gameObjectFx,
                out long __state)
            {
                __state = HitchProfiler.Begin();
                try
                {
                    if (!VisionConfig.EnableMod.Value)
                        return;

                    if (isExplosion &&
                        !string.IsNullOrEmpty(impact_prefab_name) &&
                        (IsIncendiaryString(impact_prefab_name) ||
                         impact_prefab_name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        _lastFireExplosionFxFrame = AiCore.FastFrameCount;
                        _lastFireExplosionFxPos = pos;
                        CachedVanillaFireImpactPrefabName = impact_prefab_name;
                        if (!string.IsNullOrEmpty(bundle))
                            CachedVanillaFireImpactBundleName = bundle;
                    }

                    if (string.IsNullOrEmpty(impact_prefab_name) ||
                        (!string.Equals(impact_prefab_name, "ImpactFX_flesh", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(impact_prefab_name, "ImpactFX_flesh_noBlood", StringComparison.OrdinalIgnoreCase)))
                    {
                        return;
                    }

                    if (!VisionConfig.EnableBloodSmokeWaterOcclusion.Value)
                    {
                        if (_modifiedBloodRenderers.Count > 0 || _modifiedBloodMaterials.Count > 0)
                            RestoreBloodRendererDefaults();
                        return;
                    }

                    if (!AiCore.TryGetActiveCameraPosition(out Vector3 camPos))
                        return;

                    if (!forceSpawnIfNotLooking && maxSpawnDistance > 0)
                    {
                        float maxDistSq = (float)maxSpawnDistance * (float)maxSpawnDistance;
                        if (AiCore.VecDistSq(in pos, in camPos) > maxDistSq)
                            return;
                    }

                    if (AiCore.IsPointOccludedByWaterOrSmoke(camPos, pos))
                    {
                        impact_prefab_name = "ImpactFX_flesh_noBlood";
                        BloodSmokeWaterOccludedCount++;
                        gameObjectFx = ChainBloodFxCallback(gameObjectFx, suppress: true);
                        return;
                    }

                    gameObjectFx = ChainBloodFxCallback(gameObjectFx, suppress: false);
                }
                catch { }
            }

            public static void Postfix(long __state)
            {
                HitchProfiler.End(HitchBucket.BloodImpactFx, __state);
            }
        }

        internal static void NormalizeLimbLeftoverBloodRenderers(LimbLeftoverManager leftover)
        {
            if (leftover == null || leftover.Pointer == IntPtr.Zero)
                return;

            if (leftover.blood_decal != null && leftover.blood_decal.Pointer != IntPtr.Zero)
            {
                NormalizeSingleBloodMaterial(
                    leftover.blood_decal,
                    targetQueue: 2910,
                    trackForRestore: !IsTempMaterialInstance(leftover.blood_decal));
            }

            if (leftover.materialToClone != null && leftover.materialToClone.Pointer != IntPtr.Zero)
            {
                NormalizeBloodDecalRenderer(leftover.materialToClone, 2910);
            }

            var renderers = leftover.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                    NormalizeBloodDecalRenderer(renderers[i], 2910);
            }
        }

        [HarmonyPatch(typeof(LimbLeftoverManager), nameof(LimbLeftoverManager.Start))]
        public static class LimbLeftoverManager_Start_Patch
        {
            public static void Postfix(LimbLeftoverManager __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableBloodSmokeWaterOcclusion.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    NormalizeLimbLeftoverBloodRenderers(__instance);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(CorvoDecal), nameof(CorvoDecal.ApplyMeshData))]
        public static class CorvoDecal_ApplyMeshData_Patch
        {
            public static void Postfix(CorvoDecal __instance, Material assignedMaterial)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableBloodSmokeWaterOcclusion.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        assignedMaterial == null ||
                        assignedMaterial.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    bool isBloodPuddle = _inspectedBloodMatPtrs.Contains(assignedMaterial.Pointer);
                    if (!isBloodPuddle)
                    {
                        string matName = assignedMaterial.name;
                        if (string.IsNullOrEmpty(matName) ||
                            matName.IndexOf("blood", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            return;
                        }
                        isBloodPuddle = true;
                    }

                    if (isBloodPuddle)
                    {
                        NormalizeSingleBloodMaterial(
                            assignedMaterial,
                            targetQueue: 2910,
                            trackForRestore: !IsTempMaterialInstance(assignedMaterial));

                        MeshRenderer mr = __instance.GetComponent<MeshRenderer>();
                        if (mr != null && mr.Pointer != IntPtr.Zero && mr.sortingOrder > -20)
                            mr.sortingOrder = -20;
                    }
                }
                catch { }
            }
        }

        // ============================================================================
        // 7. TACTICAL RELOAD & BIPOD ANIMATION CANCEL (LOCAL HUMAN PLAYER ONLY)
        // Allows emergency interrupting reloads or mounted bipod states via weapon switch,
        // melee, knife pullout, grenade throw, vault, single-bullet fire interrupt, or a brief
        // held sprint, while preserving ammo/magazine state with zero fast-reload exploits.
        // ============================================================================
        public static int TacticalReloadCancelsCount;

        private static GenericGun._ReloadCR_d__159 _activeLocalReloadEnum;
        private static IntPtr _activeLocalReloadSoldierPtr;
        private static IntPtr _canceledReloadEnumPtr;
        private static GenericGun._SingleBulletReload_d__158 _activeLocalSingleBulletEnum;
        private static IntPtr _activeLocalSingleBulletSoldierPtr;
        private static IntPtr _canceledSingleBulletEnumPtr;
        private static Type11LmgGun._SingleBulletReload_d__5 _activeLocalType11SingleBulletEnum;
        private static IntPtr _activeLocalType11SingleBulletSoldierPtr;
        private static IntPtr _canceledType11SingleBulletEnumPtr;
        private static float _localSprintCancelHoldSeconds;
        private static IntPtr _sprintTrackReloadKey;
        private static bool _reloadSawSprintReleased;
        private static GenericGun._ChangeBarrell_d__176 _activeLocalBarrelChangeEnum;
        private static IntPtr _activeLocalBarrelChangeSoldierPtr;
        private static bool _capturingLocalReloadSound;
        private static readonly AudioSource[] _localReloadAudioSources = new AudioSource[4];
        private static int _localReloadAudioCursor;
        private static Il2CppSystem.Action<AudioSource> _cachedTrackReloadAudioCallback;

        private static void ResetTacticalReloadCancelState()
        {
            _activeLocalReloadEnum = null;
            _activeLocalReloadSoldierPtr = IntPtr.Zero;
            _canceledReloadEnumPtr = IntPtr.Zero;
            _activeLocalSingleBulletEnum = null;
            _activeLocalSingleBulletSoldierPtr = IntPtr.Zero;
            _canceledSingleBulletEnumPtr = IntPtr.Zero;
            _activeLocalType11SingleBulletEnum = null;
            _activeLocalType11SingleBulletSoldierPtr = IntPtr.Zero;
            _canceledType11SingleBulletEnumPtr = IntPtr.Zero;
            _localSprintCancelHoldSeconds = 0f;
            _sprintTrackReloadKey = IntPtr.Zero;
            _reloadSawSprintReleased = false;
            _activeLocalBarrelChangeEnum = null;
            _activeLocalBarrelChangeSoldierPtr = IntPtr.Zero;
            _capturingLocalReloadSound = false;
            _localReloadAudioCursor = 0;
            Array.Clear(_localReloadAudioSources, 0, _localReloadAudioSources.Length);
        }

        private static bool IsSoldierChangingBarrel(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero ||
                _activeLocalBarrelChangeEnum == null || _activeLocalBarrelChangeEnum.Pointer == IntPtr.Zero)
                return false;

            if (_activeLocalBarrelChangeSoldierPtr != s.Pointer)
                return false;

            if (_activeLocalBarrelChangeEnum.__1__state >= 0)
                return true;

            _activeLocalBarrelChangeEnum = null;
            _activeLocalBarrelChangeSoldierPtr = IntPtr.Zero;
            return false;
        }

        private static void TrackLocalReloadAudioSource(AudioSource src)
        {
            if (src == null || src.Pointer == IntPtr.Zero)
                return;
            _localReloadAudioSources[_localReloadAudioCursor] = src;
            _localReloadAudioCursor = (_localReloadAudioCursor + 1) & 3;
        }

        private static Il2CppSystem.Action<AudioSource> GetCachedTrackReloadAudioCallback()
        {
            if (_cachedTrackReloadAudioCallback == null)
            {
                _cachedTrackReloadAudioCallback = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<AudioSource>>(
                    new Action<AudioSource>(TrackLocalReloadAudioSource));
            }
            return _cachedTrackReloadAudioCallback;
        }

        private static void StopTrackedLocalReloadAudio()
        {
            for (int i = 0; i < _localReloadAudioSources.Length; i++)
            {
                AudioSource src = _localReloadAudioSources[i];
                _localReloadAudioSources[i] = null;
                try
                {
                    if (src != null && src.Pointer != IntPtr.Zero && src.isPlaying)
                        src.Stop();
                }
                catch { }
            }
        }

        private static bool IsLocalControlledHumanSoldier(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero || !s.IsAlive)
                return false;

            Soldier current = Soldier.CurrentControlledSoldierOrNull();
            return current != null &&
                   current.Pointer == s.Pointer &&
                   AiCore.IsLocallyOwnedSoldier(s);
        }

        private static bool IsSoldierCurrentlyReloading(Soldier s, out GenericGun heldGun)
        {
            if (IsSoldierChangingBarrel(s))
            {
                heldGun = null;
                return false;
            }
            bool hasActiveEnum =
                (_activeLocalReloadEnum != null &&
                 _activeLocalReloadSoldierPtr == s.Pointer &&
                 _activeLocalReloadEnum.__1__state >= 0) ||
                (_activeLocalSingleBulletEnum != null &&
                 _activeLocalSingleBulletSoldierPtr == s.Pointer &&
                 _activeLocalSingleBulletEnum.__1__state >= 0) ||
                (_activeLocalType11SingleBulletEnum != null &&
                 _activeLocalType11SingleBulletSoldierPtr == s.Pointer &&
                 _activeLocalType11SingleBulletEnum.__1__state >= 0);
            if (!s.IsReloading && !hasActiveEnum)
            {
                heldGun = null;
                return false;
            }
            heldGun = s.GetHeldGun(0);
            return s.IsReloading || (heldGun != null && heldGun.IsReloading);
        }

        private static bool TryCancelLocalPlayerReload(Soldier player, bool undeployBipodIfMounted, bool restoreHoldPose)
        {
            if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableTacticalReloadAndBipodCancel, CompatYieldFlags.TacticalReloadAndBipodCancel))
                return false;

            if (!IsLocalControlledHumanSoldier(player))
                return false;

            if (IsSoldierChangingBarrel(player))
                return false;

            if (!IsSoldierCurrentlyReloading(player, out GenericGun heldGun))
                return false;

            GenericGun targetGun = heldGun;
            GenericGun._ReloadCR_d__159 activeEnum = _activeLocalReloadEnum;
            if (activeEnum != null &&
                activeEnum.Pointer != IntPtr.Zero &&
                _activeLocalReloadSoldierPtr == player.Pointer)
            {
                GenericGun enumGun = activeEnum.__4__this;
                if (enumGun != null && (targetGun == null || enumGun.Pointer == targetGun.Pointer))
                {
                    if (targetGun == null)
                        targetGun = enumGun;

                    int st = activeEnum.__1__state;
                    // States 7 & 8 occur after ReplaceWithMagazineOrAmmo already swapped the magazine in inventory.
                    // Finish moving magazine rounds into the gun and apply remaining tail cooldown to nextAvailableShot
                    // so neither the swapped magazine is lost nor LMB can fast-reload exploit.
                    if (st == 7 || st == 8)
                    {
                        try
                        {
                            targetGun.MoveAmmosFromMagazineToWeapon();
                            float remTail = Mathf.Clamp(activeEnum._len_5__13 - activeEnum._firstHalfLenght_5__15, 0.25f, 1.75f);
                            targetGun.nextAvailableShot = Mathf.Max(targetGun.nextAvailableShot, Time.time + remTail);
                            if (activeEnum._is_completly_empty_5__7 && targetGun.isManualBoltOperated && targetGun.boltActionBeforeFiring)
                                targetGun.bolt_required = true;
                        }
                        catch { }
                    }

                    _canceledReloadEnumPtr = activeEnum.Pointer;
                    activeEnum.__1__state = -1;
                }
            }

            _activeLocalReloadEnum = null;
            _activeLocalReloadSoldierPtr = IntPtr.Zero;

            // Cancel any nested single-bullet / stripper-clip child coroutine so a follow-up 'R'
            // can never run two SingleBulletReload coroutines in parallel and double-load (e.g. 20/10 rounds).
            GenericGun._SingleBulletReload_d__158 activeSingle = _activeLocalSingleBulletEnum;
            if (activeSingle != null &&
                activeSingle.Pointer != IntPtr.Zero &&
                _activeLocalSingleBulletSoldierPtr == player.Pointer)
            {
                _canceledSingleBulletEnumPtr = activeSingle.Pointer;
                activeSingle.__1__state = -1;
            }
            _activeLocalSingleBulletEnum = null;
            _activeLocalSingleBulletSoldierPtr = IntPtr.Zero;

            Type11LmgGun._SingleBulletReload_d__5 activeType11Single = _activeLocalType11SingleBulletEnum;
            if (activeType11Single != null &&
                activeType11Single.Pointer != IntPtr.Zero &&
                _activeLocalType11SingleBulletSoldierPtr == player.Pointer)
            {
                _canceledType11SingleBulletEnumPtr = activeType11Single.Pointer;
                activeType11Single.__1__state = -1;
            }
            _activeLocalType11SingleBulletEnum = null;
            _activeLocalType11SingleBulletSoldierPtr = IntPtr.Zero;

            _localSprintCancelHoldSeconds = 0f;
            _sprintTrackReloadKey = IntPtr.Zero;
            _reloadSawSprintReleased = false;

            try { if (targetGun != null) targetGun.TryInterruptReload(); } catch { }
            try { player.TryInterruptReload(); } catch { }

            StopTrackedLocalReloadAudio();
            if (targetGun != null)
            {
                try
                {
                    targetGun.IsReloading = false;
                    targetGun.usingBolt = false;
                    targetGun.OnBipodUndeployed();
                    if (targetGun.audioSource != null && targetGun.audioSource.isPlaying)
                        targetGun.audioSource.Stop();
                }
                catch { }
            }

            try
            {
                player.IsReloading = false;
                player.stopHandsAnim_end = 0f;
                player.RemovePreviouslyAttached();
                player.FixMagazinePosition();
            }
            catch { }

            if (undeployBipodIfMounted && player.usingBipod)
            {
                try { player.PutAwayBipod(0.25f, false, false, false); } catch { }
            }

            if (restoreHoldPose && targetGun != null)
            {
                try
                {
                    FPSGunManager fg = player.fpsGun != null ? player.fpsGun : player.GetFPSGunManager();
                    if (fg != null)
                        fg.FixOnGunHoldPose(targetGun, player.usingBipod);
                }
                catch { }
            }

            try { PlayerGUI.OnPlayerUiStatsChanged(); } catch { }
            TacticalReloadCancelsCount++;
            return true;
        }

        [HarmonyPatch(typeof(GenericGun), nameof(GenericGun.ReloadCR))]
        public static class GenericGun_ReloadCR_Patch
        {
            public static void Postfix(Soldier soldier, Il2CppSystem.Collections.IEnumerator __result)
            {
                try
                {
                    if (__result == null || !IsLocalControlledHumanSoldier(soldier))
                        return;

                    var cr = __result.TryCast<GenericGun._ReloadCR_d__159>();
                    if (cr != null && cr.Pointer != IntPtr.Zero)
                    {
                        _activeLocalReloadEnum = cr;
                        _activeLocalReloadSoldierPtr = soldier.Pointer;
                        _canceledReloadEnumPtr = IntPtr.Zero;
                        _activeLocalSingleBulletEnum = null;
                        _activeLocalSingleBulletSoldierPtr = IntPtr.Zero;
                        _canceledSingleBulletEnumPtr = IntPtr.Zero;
                        _activeLocalType11SingleBulletEnum = null;
                        _activeLocalType11SingleBulletSoldierPtr = IntPtr.Zero;
                        _canceledType11SingleBulletEnumPtr = IntPtr.Zero;
                        _localSprintCancelHoldSeconds = 0f;
                        _sprintTrackReloadKey = cr.Pointer;
                        _reloadSawSprintReleased = false;
                        _activeLocalBarrelChangeEnum = null;
                        _activeLocalBarrelChangeSoldierPtr = IntPtr.Zero;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(GenericGun), nameof(GenericGun.SingleBulletReload))]
        public static class GenericGun_SingleBulletReload_Patch
        {
            public static void Postfix(Soldier soldier, Il2CppSystem.Collections.IEnumerator __result)
            {
                try
                {
                    if (__result == null || !IsLocalControlledHumanSoldier(soldier))
                        return;

                    var cr = __result.TryCast<GenericGun._SingleBulletReload_d__158>();
                    if (cr != null && cr.Pointer != IntPtr.Zero)
                    {
                        _activeLocalSingleBulletEnum = cr;
                        _activeLocalSingleBulletSoldierPtr = soldier.Pointer;
                        _canceledSingleBulletEnumPtr = IntPtr.Zero;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(GenericGun._SingleBulletReload_d__158), nameof(GenericGun._SingleBulletReload_d__158.MoveNext))]
        public static class GenericGun_SingleBulletReloadMoveNext_Patch
        {
            public static bool Prefix(GenericGun._SingleBulletReload_d__158 __instance, ref bool __result)
            {
                try
                {
                    if (__instance != null && __instance.Pointer == _canceledSingleBulletEnumPtr)
                    {
                        __instance.__1__state = -1;
                        __result = false;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Type11LmgGun), nameof(Type11LmgGun.SingleBulletReload))]
        public static class Type11LmgGun_SingleBulletReload_Patch
        {
            public static void Postfix(Soldier soldier, Il2CppSystem.Collections.IEnumerator __result)
            {
                try
                {
                    if (__result == null || !IsLocalControlledHumanSoldier(soldier))
                        return;

                    var cr = __result.TryCast<Type11LmgGun._SingleBulletReload_d__5>();
                    if (cr != null && cr.Pointer != IntPtr.Zero)
                    {
                        _activeLocalType11SingleBulletEnum = cr;
                        _activeLocalType11SingleBulletSoldierPtr = soldier.Pointer;
                        _canceledType11SingleBulletEnumPtr = IntPtr.Zero;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Type11LmgGun._SingleBulletReload_d__5), nameof(Type11LmgGun._SingleBulletReload_d__5.MoveNext))]
        public static class Type11LmgGun_SingleBulletReloadMoveNext_Patch
        {
            public static bool Prefix(Type11LmgGun._SingleBulletReload_d__5 __instance, ref bool __result)
            {
                try
                {
                    if (__instance != null && __instance.Pointer == _canceledType11SingleBulletEnumPtr)
                    {
                        __instance.__1__state = -1;
                        __result = false;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(GenericGun), nameof(GenericGun.ReplaceWithMagazineOrAmmo))]
        public static class GenericGun_ReplaceWithMagazineOrAmmo_Patch
        {
            public static void Prefix(GenericGun __instance, VirtualItem newMagazineOrAmmo, ref int overrideLoadedAmmo)
            {
                try
                {
                    if (overrideLoadedAmmo <= 0 || __instance == null || __instance.Pointer == IntPtr.Zero || newMagazineOrAmmo == null)
                        return;

                    if (newMagazineOrAmmo.TryCast<VirtualAmmo>() == null)
                        return;

                    if (__instance.CanTopLoadIntoInstalledMagazine(newMagazineOrAmmo, out _))
                        return;

                    overrideLoadedAmmo = CombatAndSupportPolicy.ClampOverrideReloadAmmo(
                        overrideLoadedAmmo,
                        __instance.chamber_capacity.Value,
                        __instance.GetCurrentChamberedAmmoCount());
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(GenericGun), nameof(GenericGun.ChangeBarrell))]
        public static class GenericGun_ChangeBarrell_Patch
        {
            public static void Postfix(Soldier soldier, Il2CppSystem.Collections.IEnumerator __result)
            {
                try
                {
                    if (__result == null || !IsLocalControlledHumanSoldier(soldier))
                        return;

                    var cr = __result.TryCast<GenericGun._ChangeBarrell_d__176>();
                    if (cr != null && cr.Pointer != IntPtr.Zero)
                    {
                        _activeLocalBarrelChangeEnum = cr;
                        _activeLocalBarrelChangeSoldierPtr = soldier.Pointer;
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(GenericGun), nameof(GenericGun.PlayMechanicalSound))]
        public static class GenericGun_PlayMechanicalSound_Patch
        {
            public static void Prefix(Soldier user)
            {
                try
                {
                    _capturingLocalReloadSound =
                        user != null &&
                        IsLocalControlledHumanSoldier(user) &&
                        IsSoldierCurrentlyReloading(user, out _);
                }
                catch
                {
                    _capturingLocalReloadSound = false;
                }
            }

            public static void Postfix()
            {
                _capturingLocalReloadSound = false;
            }
        }

        [HarmonyPatch(typeof(SoundManager), nameof(SoundManager.SpawnAndPlay))]
        public static class SoundManager_SpawnAndPlay_ReloadAudio_Patch
        {
            public static void Prefix(ref Il2CppSystem.Action<AudioSource> callback)
            {
                if (!_capturingLocalReloadSound)
                    return;

                try
                {
                    if (callback == null || callback.Pointer == IntPtr.Zero)
                    {
                        callback = GetCachedTrackReloadAudioCallback();
                    }
                    else
                    {
                        Il2CppSystem.Action<AudioSource> prev = callback;
                        callback = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<AudioSource>>(
                            new Action<AudioSource>(src =>
                            {
                                TrackLocalReloadAudioSource(src);
                                try { prev.Invoke(src); } catch { }
                            }));
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(GenericGun._ReloadCR_d__159), nameof(GenericGun._ReloadCR_d__159.MoveNext))]
        public static class GenericGun_ReloadCRMoveNext_Patch
        {
            public static bool Prefix(GenericGun._ReloadCR_d__159 __instance, ref bool __result)
            {
                try
                {
                    if (__instance != null && __instance.Pointer == _canceledReloadEnumPtr)
                    {
                        __instance.__1__state = -1;
                        __result = false;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SwitchTo))]
        public static class Soldier_SwitchTo_ReloadCancel_Patch
        {
            public struct SwitchToPatchState
            {
                public bool WasAt;
                public bool Allowed;
            }

            public static bool Prefix(Soldier __instance, int wearedItemIndex, out SwitchToPatchState __state)
            {
                __state = default;
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                    {
                        __state.Allowed = true;
                        return true;
                    }

                    GenericGun curGun = __instance.GetHeldGun(0);
                    bool curIsAt = curGun != null && curGun.Pointer != IntPtr.Zero && curGun.IsAtWeapon();
                    __state.WasAt = curIsAt;

                    if (wearedItemIndex == 0 || !__instance.HasHeldItem(wearedItemIndex))
                    {
                        __state.Allowed = true;
                        return true;
                    }

                    bool curHasAmmo = curGun != null && curGun.Pointer != IntPtr.Zero &&
                                      (curGun.GetCurrentAmmoCount() > 0 || !__instance.IsOutOfAmmosFor(curGun));

                    if (VisionConfig.EnableMod.Value && AiCore.IsLocallyOwnedBot(__instance))
                    {
                        AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(__instance);
                        if (sh != null)
                        {
                            float now = AiCore.FastTime;
                            GenericGun targetGun = __instance.GetHeldGun(wearedItemIndex);
                            bool targetIsAt = targetGun != null && targetGun.Pointer != IntPtr.Zero && targetGun.IsAtWeapon();

                            if (sh.Combat.PendingWeaponSwitchUntil > now && curIsAt != sh.Combat.PendingSwitchToAt)
                                return false;

                            if (VehicleAndTurretPolicy.ShouldBlockAtSwapLoop(
                                    now,
                                    sh.Combat.AtWeaponSwapCooldownUntil,
                                    curIsAt,
                                    targetIsAt,
                                    curHasAmmo,
                                    VeteranAndTacticsPatches.AllowEmergencyAtSwapBypass))
                            {
                                return false;
                            }

                            sh.Combat.PendingWeaponSwitchUntil = Mathf.Max(sh.Combat.PendingWeaponSwitchUntil, now + 1.50f);
                            sh.Combat.PendingWeaponSwitchSlot = wearedItemIndex;
                            sh.Combat.PendingSwitchToAt = targetIsAt;
                            if (curIsAt != targetIsAt)
                                sh.Combat.AtWeaponSwapCooldownUntil = Mathf.Max(sh.Combat.AtWeaponSwapCooldownUntil, now + 3.8f);
                        }
                    }

                    if (IsSoldierCurrentlyReloading(__instance, out _))
                        TryCancelLocalPlayerReload(__instance, undeployBipodIfMounted: true, restoreHoldPose: false);

                    __state.Allowed = true;
                }
                catch { __state.Allowed = true; }
                return true;
            }

            public static void Postfix(Soldier __instance, int wearedItemIndex, SwitchToPatchState __state)
            {
                if (__state.Allowed && BehaviorTelemetry.IsEnabled)
                    BehaviorTelemetry.RecordWeaponSwitch(__instance, __state.WasAt, wearedItemIndex);
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.Melee))]
        public static class Soldier_Melee_ReloadCancel_Patch
        {
            public static bool Prefix(Soldier __instance)
            {
                try
                {
                    if (VisionConfig.EnableMod.Value &&
                        SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(
                            BattleManager.isBattleEnded,
                            __instance != null && __instance.IsAI(),
                            __instance != null && AiCore.IsAnyHumanPlayerSoldier(__instance)))
                    {
                        return false;
                    }

                    if (__instance != null && IsSoldierCurrentlyReloading(__instance, out _))
                        TryCancelLocalPlayerReload(__instance, undeployBipodIfMounted: true, restoreHoldPose: true);
                }
                catch { }
                return true;
            }

            public static void Postfix(Soldier __instance)
            {
                if (BehaviorTelemetry.IsEnabled)
                    BehaviorTelemetry.RecordMelee(__instance);
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.ToggleInventoryKnife))]
        public static class Soldier_ToggleInventoryKnife_ReloadCancel_Patch
        {
            public static void Prefix(Soldier __instance)
            {
                try
                {
                    if (__instance != null &&
                        (__instance.HoldsInventoryItem || __instance.InventoryKnife != null) &&
                        IsSoldierCurrentlyReloading(__instance, out _))
                    {
                        TryCancelLocalPlayerReload(__instance, undeployBipodIfMounted: true, restoreHoldPose: false);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.CycleInventoryKnife))]
        public static class Soldier_CycleInventoryKnife_ReloadCancel_Patch
        {
            public static void Prefix(Soldier __instance)
            {
                try
                {
                    if (__instance != null &&
                        __instance.InventoryKnife != null &&
                        IsSoldierCurrentlyReloading(__instance, out _))
                    {
                        TryCancelLocalPlayerReload(__instance, undeployBipodIfMounted: true, restoreHoldPose: false);
                    }
                }
                catch { }
            }
        }

        internal static void TryCancelLocalPlayerReloadOnThrow(Soldier soldier, VirtualItem item)
        {
            try
            {
                if (soldier != null && item != null && IsSoldierCurrentlyReloading(soldier, out _))
                    TryCancelLocalPlayerReload(soldier, undeployBipodIfMounted: true, restoreHoldPose: false);
            }
            catch { }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.Vault))]
        public static class Soldier_Vault_ReloadCancel_Patch
        {
            public static void Prefix(Soldier __instance)
            {
                try
                {
                    if (__instance != null && IsSoldierCurrentlyReloading(__instance, out _))
                        TryCancelLocalPlayerReload(__instance, undeployBipodIfMounted: true, restoreHoldPose: true);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.Update))]
        [CompatDomain(CompatYieldFlags.TacticalReloadAndBipodCancel)]
        public static class PlayerController_Update_ReloadAndBipodCancel_Patch
        {
            private static Func<VirtualGamepad, GameInput, StickPressCondition, bool> _vgpGetButton;
            private static Func<VirtualGamepad, GameInput, StickPressCondition, bool> _vgpGetButtonDown;
            private static bool _vgpDelegatesInitialized;

            private static void EnsureGamepadDelegates()
            {
                if (_vgpDelegatesInitialized)
                    return;
                _vgpDelegatesInitialized = true;
                try
                {
                    Type vgpType = typeof(VirtualGamepad);
                    Type[] args = { typeof(GameInput), typeof(StickPressCondition) };
                    var mGet = vgpType.GetMethod(
                        "GetButton",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                        null, args, null);
                    if (mGet != null)
                        _vgpGetButton = (Func<VirtualGamepad, GameInput, StickPressCondition, bool>)Delegate.CreateDelegate(
                            typeof(Func<VirtualGamepad, GameInput, StickPressCondition, bool>), mGet);

                    var mDown = vgpType.GetMethod(
                        "GetButtonDown",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                        null, args, null);
                    if (mDown != null)
                        _vgpGetButtonDown = (Func<VirtualGamepad, GameInput, StickPressCondition, bool>)Delegate.CreateDelegate(
                            typeof(Func<VirtualGamepad, GameInput, StickPressCondition, bool>), mDown);
                }
                catch { }
            }

            public static void Prefix(PlayerController __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableTacticalReloadAndBipodCancel, CompatYieldFlags.TacticalReloadAndBipodCancel))
                    {
                        _localSprintCancelHoldSeconds = 0f;
                        _reloadSawSprintReleased = false;
                        _sprintTrackReloadKey = IntPtr.Zero;
                        return;
                    }

                    if (__instance == null || Time.timeScale <= 0.01f || __instance.lockRotationAndFiring)
                    {
                        _localSprintCancelHoldSeconds = 0f;
                        _reloadSawSprintReleased = false;
                        _sprintTrackReloadKey = IntPtr.Zero;
                        return;
                    }

                    AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
                    Soldier player = lp.HasPlayer ? lp.Soldier : null;
                    if (player == null || player.IsOnVehicle() || !AiCore.IsLocallyOwnedSoldier(player))
                    {
                        _localSprintCancelHoldSeconds = 0f;
                        _reloadSawSprintReleased = false;
                        _sprintTrackReloadKey = IntPtr.Zero;
                        return;
                    }

                    if (!IsSoldierCurrentlyReloading(player, out GenericGun heldGun))
                    {
                        _localSprintCancelHoldSeconds = 0f;
                        _reloadSawSprintReleased = false;
                        _sprintTrackReloadKey = IntPtr.Zero;
                        return;
                    }

                    VirtualGamepad gpad = GamepadsAPI.GetGamepad(0);
                    if (gpad == null)
                    {
                        _localSprintCancelHoldSeconds = 0f;
                        return;
                    }

                    EnsureGamepadDelegates();
                    if (_vgpGetButton == null || _vgpGetButtonDown == null)
                    {
                        _localSprintCancelHoldSeconds = 0f;
                        return;
                    }

                    // 1) Mounted bipod escape while reloading (never pin player onto bipod until reload ends)
                    if (player.usingBipod)
                    {
                        bool wantsDismount =
                            _vgpGetButtonDown(gpad, GameInput.Crouch, StickPressCondition.All) ||
                            _vgpGetButtonDown(gpad, GameInput.Prone, StickPressCondition.All) ||
                            _vgpGetButtonDown(gpad, GameInput.Jump, StickPressCondition.All) ||
                            (_vgpGetButton(gpad, GameInput.MoveBack, StickPressCondition.All) &&
                             _vgpGetButton(gpad, GameInput.Sprint, StickPressCondition.All));
                        if (wantsDismount)
                        {
                            TryCancelLocalPlayerReload(player, undeployBipodIfMounted: true, restoreHoldPose: true);
                            return;
                        }
                    }

                    // 2) Fire-key interrupt strictly for single-bullet / clip top-off reloads once >= 1 round is chambered/loaded
                    bool inSingleBullet =
                        (_activeLocalSingleBulletEnum != null &&
                         _activeLocalSingleBulletSoldierPtr == player.Pointer &&
                         _activeLocalSingleBulletEnum.__1__state >= 0) ||
                        (_activeLocalType11SingleBulletEnum != null &&
                         _activeLocalType11SingleBulletSoldierPtr == player.Pointer &&
                         _activeLocalType11SingleBulletEnum.__1__state >= 0);

                    if (_vgpGetButtonDown(gpad, GameInput.Fire, StickPressCondition.All) &&
                        inSingleBullet &&
                        heldGun != null &&
                        !heldGun.interrupt_single_bullet_reload &&
                        heldGun.GetCurrentAmmoCount() > 0)
                    {
                        try { heldGun.TryInterruptReload(); } catch { }
                        try { player.TryInterruptReload(); } catch { }
                        StopTrackedLocalReloadAudio();
                        _localSprintCancelHoldSeconds = 0f;
                        _reloadSawSprintReleased = false;
                        _sprintTrackReloadKey = IntPtr.Zero;
                        return;
                    }

                    // 3) Require a fresh Sprint press AFTER reload starts, and exclude single-bullet/manual bolt-action reloads
                    //    from sprint-cancel so sprinting while chambering/loading bolt-action rifles never accidentally aborts.
                    IntPtr reloadKey = _activeLocalReloadEnum != null
                        ? _activeLocalReloadEnum.Pointer
                        : (heldGun != null ? heldGun.Pointer : player.Pointer);
                    if (reloadKey != _sprintTrackReloadKey)
                    {
                        _sprintTrackReloadKey = reloadKey;
                        _reloadSawSprintReleased = false;
                        _localSprintCancelHoldSeconds = 0f;
                    }

                    bool sprintHeld = _vgpGetButton(gpad, GameInput.Sprint, StickPressCondition.All);
                    if (!sprintHeld)
                    {
                        _reloadSawSprintReleased = true;
                        _localSprintCancelHoldSeconds = 0f;
                    }

                    bool allowSprintCancel =
                        _activeLocalReloadEnum != null &&
                        (heldGun == null || !heldGun.isManualBoltOperated);

                    if (allowSprintCancel &&
                        _reloadSawSprintReleased &&
                        !player.IsCrawling &&
                        sprintHeld &&
                        _vgpGetButton(gpad, GameInput.MoveForward, StickPressCondition.All))
                    {
                        _localSprintCancelHoldSeconds += Time.unscaledDeltaTime;
                        if (_localSprintCancelHoldSeconds >= 0.22f)
                        {
                            _localSprintCancelHoldSeconds = 0f;
                            _reloadSawSprintReleased = false;
                            _sprintTrackReloadKey = IntPtr.Zero;
                            TryCancelLocalPlayerReload(player, undeployBipodIfMounted: true, restoreHoldPose: true);
                        }
                    }
                        else
                    {
                        _localSprintCancelHoldSeconds = 0f;
                    }
                }
                catch { }
            }
        }

        // ============================================================================
        // 8. ENEMY UNIFORM DISGUISE: "Take off uniform" INVENTORY ACTION & LOD GUARD
        // ============================================================================
        private static Il2CppSystem.Reflection.MethodInfo _cachedSoldierSetWerableMethod;

        [HarmonyPatch(typeof(VirtualClothing), nameof(VirtualClothing.GetInventoryInteractions))]
        public static class VirtualClothing_GetInventoryInteractions_Patch
        {
            public static void Postfix(
                VirtualClothing __instance,
                InventoryManager __0,
                InventoryManager __1,
                ref Il2CppSystem.Collections.Generic.List<Interaction> __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        VisionConfig.EnableEnemyUniformDisguise == null ||
                        !VisionConfig.EnableEnemyUniformDisguise.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        __result == null)
                    {
                        return;
                    }

                    if (__1 != null && __1.Pointer != IntPtr.Zero && __1.Pointer != __0.Pointer)
                        return;

                    ItemObject prefab = __instance.GetItemPrefab();
                    ItemClothing clothing = prefab != null ? prefab.TryCast<ItemClothing>() : null;
                    if (clothing == null || clothing.type != WearableType.uniform)
                        return;

                    Soldier owner = __0.GetComponent(Il2CppType.Of<Soldier>())?.TryCast<Soldier>();
                    if (!AiCore.IsUnityAlive(owner) || !owner.IsAlive || !AiCore.IsAnyHumanPlayerSoldier(owner))
                        return;

                    if (owner.uniform_ref == null || owner.uniform_ref.Pointer != __instance.Pointer)
                        return;

                    if (_cachedSoldierSetWerableMethod == null || _cachedSoldierSetWerableMethod.Pointer == IntPtr.Zero)
                        _cachedSoldierSetWerableMethod = Il2CppType.Of<Soldier>().GetMethod("SetWerable");
                    if (_cachedSoldierSetWerableMethod == null)
                        return;

                    var boolArr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<bool>(1);
                    boolArr[0] = true;
                    var args = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Object>(2);
                    args[0] = null;
                    args[1] = boolArr.Cast<Il2CppSystem.Array>().GetValue(0);
                    Interaction takeOff = new Interaction(
                        _cachedSoldierSetWerableMethod,
                        owner.Cast<MonoBehaviour>(),
                        args,
                        "Take off uniform");
                    __result.Add(takeOff);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SetWerable))]
        public static class Soldier_SetWerable_Patch
        {
            public static bool Prefix(Soldier __instance, VirtualItem __0, bool __1)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        VisionConfig.EnableEnemyUniformDisguise == null ||
                        !VisionConfig.EnableEnemyUniformDisguise.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return true;
                    }

                    if ((__0 == null || __0.Pointer == IntPtr.Zero) && __1 && AiCore.IsAnyHumanPlayerSoldier(__instance))
                    {
                        __instance.uniform_ref = null;
                        __instance.uniform_Obj = null;
                        if (AiCore.IsUnityAlive(__instance.lodManager))
                            __instance.lodManager.RefreshUniformLod(__instance);
                        AiCore.RefreshSingleHumanDisguiseNow(__instance, AiCore.FastTime);
                        try
                        {
                            if (AiCore.IsLocalPlayerSoldier(__instance) && AiCore.IsUnityAlive(ResourcesManager.instance))
                            {
                                var snd = ResourcesManager.LoadAndPlaySound(
                                    ResourcesManager.instance.gameObject,
                                    "ui_sounds_clothing_unequip-01",
                                    30f,
                                    1f,
                                    0f,
                                    false,
                                    "er2sounds");
                                if (snd != null)
                                    __instance.StartCoroutine(snd);
                            }
                        }
                        catch { }
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Soldier __instance, VirtualItem __0)
            {
                try
                {
                    if (VisionConfig.EnableMod.Value &&
                        VisionConfig.EnableEnemyUniformDisguise != null &&
                        VisionConfig.EnableEnemyUniformDisguise.Value &&
                        __0 != null &&
                        __0.Pointer != IntPtr.Zero &&
                        AiCore.IsUnityAlive(__instance) &&
                        AiCore.IsAnyHumanPlayerSoldier(__instance))
                    {
                        AiCore.RefreshSingleHumanDisguiseNow(__instance, AiCore.FastTime);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(SoldierLodManager), nameof(SoldierLodManager.RefreshUniformLod))]
        public static class SoldierLodManager_RefreshUniformLod_Patch
        {
            public static bool Prefix(SoldierLodManager __instance, Soldier __0)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero || __0 == null || __0.Pointer == IntPtr.Zero)
                        return true;

                    bool hasUni = AiCore.IsUnityAlive(__0.GetUniform);
                    if (!hasUni)
                    {
                        if (AiCore.IsUnityAlive(__instance.uniformMesh))
                            __instance.uniformMesh.enabled = false;
                        if (AiCore.IsUnityAlive(__instance.uniformMesh_LOD))
                            __instance.uniformMesh_LOD.enabled = false;
                        return false;
                    }

                    if (AiCore.IsUnityAlive(__instance.uniformMesh))
                        __instance.uniformMesh.enabled = true;
                    if (AiCore.IsUnityAlive(__instance.uniformMesh_LOD))
                        __instance.uniformMesh_LOD.enabled = true;
                }
                catch { }
                return true;
            }
        }
    }
}
