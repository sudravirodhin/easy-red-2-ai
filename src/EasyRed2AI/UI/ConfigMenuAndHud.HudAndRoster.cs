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
    public static partial class VeteranAndTacticsPatches
    {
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
                if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsHotEnabled(AiCore.HotFlag.EnableInWorldSquadMemberNames))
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
                    if (!AiCore.IsUnityAlive(s) || !AiCore.IsAliveFast(s) || s.Pointer == playerPtr || AiCore.IsLocalPlayerFast(s.Pointer))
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

                    bool occluded;
                    if (sh != null)
                    {
                        if (now >= sh.NextSquadNameOccCheckTime || now < sh.NextSquadNameOccCheckTime - 2.0f)
                        {
                            sh.CachedSquadNameOccluded = Marker3DGUI.IsOccluded(s, 2, uiPos);
                            sh.NextSquadNameOccCheckTime = now + 0.15f;
                        }
                        occluded = sh.CachedSquadNameOccluded;
                    }
                    else
                    {
                        occluded = Marker3DGUI.IsOccluded(s, 2, uiPos);
                    }
                    if (occluded)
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
                            if (__0.IsOnVehicle())
                            {
                                if (targetVeh == null || joinerVeh == null || targetVeh.Pointer != joinerVeh.Pointer)
                                    return false;
                            }
                            else
                            {
                                // Allow dismounted lone survivors (including ACM EnhancedSquadMerge and BH transport<->foot merge)
                                // to join dismounted transport infantry even when the transport's driver/gunner remains aboard.
                                if (targetVeh == null ||
                                    !targetVeh.IsTransportVehicle() ||
                                    AiCore.IsTrueVehicleCrewSquad(__instance) ||
                                    !VeteranAndTacticsPatches.HasDismountedMemberWithinDistance(__instance, __0.transform, 12.0f))
                                {
                                    return false;
                                }
                            }
                        }
                        else if (!__0.IsOnVehicle() &&
                                 __0.transform != null &&
                                 targetLeader.transform != null &&
                                 (targetLeader.transform.position - __0.transform.position).sqrMagnitude > 45.0f * 45.0f)
                        {
                            if (!VeteranAndTacticsPatches.HasDismountedMemberWithinDistance(__instance, __0.transform, 12.0f))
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
                        if (__state.OldSquadPtr != __instance.Pointer ||
                            (joinH.Veterancy.Record.Initialized && joinH.Veterancy.Record.RoleCategory >= 8))
                        {
                            VeteranAndTacticsPatches.RevalidateRoleOnSquadJoin(__instance, __0, joinH, Time.time);
                        }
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
                                !AiCore.IsAnyHumanPlayerSoldier(s) &&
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
                    bool isCurrentPlayerSoldier = !isSelecting && (AiCore.IsLocalPlayerFast(s.Pointer) || PlayerController.CharacterIsPlayer(s));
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
