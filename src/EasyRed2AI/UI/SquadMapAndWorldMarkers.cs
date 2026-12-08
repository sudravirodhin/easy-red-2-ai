using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        private const string HqAcceptRadialSentinel = "__BH_HQ_ACCEPT__";
        private const string HqBalkRadialSentinel = "__BH_HQ_BALK__";

        /// <summary>
        /// Renders a pooled native <c>[HQ]</c> preview marker on the <c>M</c> tactical map whenever the local
        /// Player Squad Leader has an active unaccepted HQ / Radio Net order.
        /// </summary>
        internal struct MiniMapMarkerTextCache
        {
            public UnityEngine.UI.Text Txt;
            public GameObject Go;
        }

        internal sealed class ActiveSquad3DLabel
        {
            public IntPtr OwnerKeyPtr;
            public Marker3DGUI.Entry Entry;
            public UnityEngine.UI.RawImage Img;
            public GameObject ImgGo;
            public UnityEngine.UI.Text Txt;
            public GameObject TxtGo;
            public string CachedLetter;
            public Color BaseColor;
            public float LastAlpha;
            public float NextRefreshTime;
            public bool LastActive;
            public bool IsNonSquadKey;
            public bool IsSuppressedSquad;
        }

        internal static readonly Dictionary<IntPtr, MiniMapMarkerTextCache> _minimapMarkerTextByImgPtr =
            new Dictionary<IntPtr, MiniMapMarkerTextCache>(64);
        internal static UnityEngine.UI.Text _lastUnitMarkerTextComp;
        private static GameObject _lastUnitMarkerTextGo;
        internal static int _lastUsedUnitMarkerIndex = -1;
        internal static bool _insideMiniMapUpdate;
        private static Sprite _cachedMkrTankBlue;
        private static Sprite _cachedMkrTankRed;
        private static Sprite _cachedMkrPlaneBlue;
        private static Sprite _cachedMkrPlaneRed;
        private static Sprite _cachedMkrMechBlue;
        private static Sprite _cachedMkrMechRed;

        internal static void ResetVehicleMarkerSpriteCache()
        {
            _cachedMkrTankBlue = null;
            _cachedMkrTankRed = null;
            _cachedMkrPlaneBlue = null;
            _cachedMkrPlaneRed = null;
            _cachedMkrMechBlue = null;
            _cachedMkrMechRed = null;
        }

        [HarmonyPatch(typeof(MiniMapGUI), nameof(MiniMapGUI.GetNextUnitMarker))]
        public static class MiniMapGUI_GetNextUnitMarker_Patch
        {
            public static void Postfix(MiniMapGUI __instance, string __0, bool __1, UnityEngine.UI.Image __result)
            {
                try
                {
                    _lastUnitMarkerTextComp = null;
                    _lastUnitMarkerTextGo = null;
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __result == null ||
                        __result.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    _lastUsedUnitMarkerIndex = __instance.usedMarker_index;

                    // Fix vanilla pooled marker reuse bug (0x1804A1D20 in MiniMapGUI.asm): when reusing a pooled
                    // child marker, vanilla returns early without updating img.enabled or child(0) Text state!
                    if (__result.enabled != __1)
                        __result.enabled = __1;

                    IntPtr imgPtr = __result.Pointer;
                    if (!_minimapMarkerTextByImgPtr.TryGetValue(imgPtr, out MiniMapMarkerTextCache txtCache) ||
                        ReferenceEquals(txtCache.Txt, null) ||
                        txtCache.Txt == null)
                    {
                        UnityEngine.UI.Text txtResolved = null;
                        GameObject goResolved = null;
                        Transform tr = __result.transform;
                        if (tr != null && tr.childCount > 0)
                        {
                            Transform child0 = tr.GetChild(0);
                            if (child0 != null)
                            {
                                txtResolved = child0.GetComponent<UnityEngine.UI.Text>();
                                if (txtResolved != null)
                                    goResolved = txtResolved.gameObject;
                            }
                        }
                        if (_minimapMarkerTextByImgPtr.Count > 256)
                            _minimapMarkerTextByImgPtr.Clear();
                        txtCache = new MiniMapMarkerTextCache { Txt = txtResolved, Go = goResolved };
                        _minimapMarkerTextByImgPtr[imgPtr] = txtCache;
                    }

                    UnityEngine.UI.Text txt = txtCache.Txt;
                    GameObject txtGo = txtCache.Go;
                    _lastUnitMarkerTextComp = txt;
                    _lastUnitMarkerTextGo = txtGo;
                    if (txt != null && !ReferenceEquals(txtGo, null) && txtGo != null)
                    {
                        bool hasText = !string.IsNullOrEmpty(__0);
                        if (txtGo.activeSelf != hasText)
                            txtGo.SetActive(hasText);
                        if (hasText && txt.text != __0)
                            txt.text = __0;
                        txt.color = Color.white;
                    }
                }
                catch { }
            }
        }

        private static byte ResolveLiveVehicleMarkerKind(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return AiCore.VehicleMarkerKindNone;

            if (AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot sqSnap))
                return sqSnap.ActiveVehicleMarkerKind;

            Soldier ldr = sq.Leader;
            if (ldr != null && ldr.IsAlive && ldr.IsOnVehicle())
            {
                Vehicle v = ldr.GetCurrentVehicle();
                if (v != null && v.Pointer != IntPtr.Zero && !v.IsDisabled())
                    return AiCore.GetVehicleMarkerKind(v);
            }
            return AiCore.VehicleMarkerKindNone;
        }

        private static Sprite GetOrLoadSquadIcon(ref Sprite cached, string squadCode, bool isFriendly)
        {
            if (!ReferenceEquals(cached, null) && cached != null)
                return cached;
            cached = SquadEditorScene.GetSquadIcon(squadCode, isFriendly);
            return cached;
        }

        private static Sprite GetCachedVehicleOverrideMarkerSprite(byte vehicleMarkerKind, bool isFriendly)
        {
            switch (vehicleMarkerKind)
            {
                case AiCore.VehicleMarkerKindPlane:
                    return isFriendly
                        ? GetOrLoadSquadIcon(ref _cachedMkrPlaneBlue, "pilot_crew", true)
                        : GetOrLoadSquadIcon(ref _cachedMkrPlaneRed, "pilot_crew", false);

                case AiCore.VehicleMarkerKindTank:
                    return isFriendly
                        ? GetOrLoadSquadIcon(ref _cachedMkrTankBlue, "tank_crew", true)
                        : GetOrLoadSquadIcon(ref _cachedMkrTankRed, "tank_crew", false);

                case AiCore.VehicleMarkerKindMechanized:
                    return isFriendly
                        ? GetOrLoadSquadIcon(ref _cachedMkrMechBlue, "mechanized_section", true)
                        : GetOrLoadSquadIcon(ref _cachedMkrMechRed, "mechanized_section", false);

                default:
                    return null;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.GetMarkerIcon))]
        public static class Squad_GetMarkerIcon_Patch
        {
            public static void Postfix(Squad __instance, bool __0, ref Sprite __result)
            {
                try
                {
                    UnityEngine.UI.Text txt = _lastUnitMarkerTextComp;
                    GameObject txtGo = _lastUnitMarkerTextGo;
                    _lastUnitMarkerTextComp = null;
                    _lastUnitMarkerTextGo = null;

                    if (VisionConfig.EnableMod.Value && __instance != null && __instance.Pointer != IntPtr.Zero)
                    {
                        byte liveVehKind = ResolveLiveVehicleMarkerKind(__instance);
                        if (liveVehKind != AiCore.VehicleMarkerKindNone)
                        {
                            string overrideCode = null;
                            if (liveVehKind == AiCore.VehicleMarkerKindPlane)
                                overrideCode = "pilot_crew";
                            else if (liveVehKind == AiCore.VehicleMarkerKindTank)
                                overrideCode = "tank_crew";
                            else if (liveVehKind == AiCore.VehicleMarkerKindMechanized)
                                overrideCode = "mechanized_section";

                            if (overrideCode != null && !string.Equals(__instance.squadCode, overrideCode, StringComparison.Ordinal))
                            {
                                Sprite vehSprite = GetCachedVehicleOverrideMarkerSprite(liveVehKind, __0);
                                if (!ReferenceEquals(vehSprite, null) && vehSprite != null)
                                    __result = vehSprite;
                            }
                        }
                    }

                    if (!_insideMiniMapUpdate ||
                        !__0 ||
                        !VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableMapSquadLabels.Value ||
                        __instance == null ||
                        !IsFriendlySquadToLocalPlayer(__instance) ||
                        txt == null ||
                        ReferenceEquals(txtGo, null) ||
                        txtGo == null)
                    {
                        return;
                    }

                    string sqName = __instance.squadName;
                    if (string.IsNullOrEmpty(sqName))
                        return;

                    string letter = sqName.Length == 1 ? sqName : sqName.Substring(0, 1);
                    if (!txtGo.activeSelf)
                        txtGo.SetActive(true);
                    if (txt.text != letter)
                        txt.text = letter;
                    txt.color = GetSquadLetterColor(__instance, 0.96f);
                }
                catch { }
            }
        }

        internal static bool IsFriendlySquadToLocalPlayer(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
            if (!lp.HasPlayer || string.IsNullOrEmpty(lp.Faction))
                return true;

            string sqFac = null;
            if (AiCore.WorldSquadCount > 0 &&
                AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot sqSnap) &&
                !string.IsNullOrEmpty(sqSnap.Faction))
            {
                sqFac = sqSnap.Faction;
            }
            else
            {
                Soldier leader = sq.Leader;
                if (leader != null && !string.IsNullOrEmpty(leader.faction))
                {
                    sqFac = leader.faction;
                }
                else if (sq.units != null)
                {
                    var units = sq.units;
                    int cnt = units.Count;
                    for (int i = 0; i < cnt; i++)
                    {
                        Soldier u = units[i];
                        if (u != null && !string.IsNullOrEmpty(u.faction))
                        {
                            sqFac = u.faction;
                            break;
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(sqFac))
                return false;

            return AiCore.AreSameSideFactions(lp.Faction, sqFac);
        }

        internal static Color GetSquadLetterColor(Squad sq, float alpha = 0.96f)
        {
            AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
            bool isMySquad = lp.HasPlayer &&
                             lp.SquadPtr != IntPtr.Zero &&
                             sq != null &&
                             sq.Pointer != IntPtr.Zero &&
                             lp.SquadPtr == sq.Pointer;
            return isMySquad
                ? new Color(1.0f, 0.88f, 0.25f, alpha)
                : new Color(1.0f, 1.0f, 1.0f, alpha);
        }

        internal static Marker3DGUI.Entry _lastPooledMarker3DEntry;
        internal static readonly Dictionary<IntPtr, Marker3DGUI.Entry> _squad3DMarkerEntries =
            new Dictionary<IntPtr, Marker3DGUI.Entry>(32);
        internal static readonly Dictionary<IntPtr, IntPtr> _marker3DEntryOwnerByEntryPtr =
            new Dictionary<IntPtr, IntPtr>(64);
        internal static readonly Dictionary<IntPtr, MiniMapMarkerTextCache> _marker3DEntryTexts =
            new Dictionary<IntPtr, MiniMapMarkerTextCache>(64);
        internal static readonly Dictionary<IntPtr, ActiveSquad3DLabel> _activeSquad3DLabels =
            new Dictionary<IntPtr, ActiveSquad3DLabel>(32);
        private static Font _cachedSquad3DFont;
        private static IntPtr _lastLocalHudVehiclePtr;
        private static IntPtr _lastLocalHudVehicleTaskPtr;
        private static float _nextLocalHudVehicleCheckTime;

        private static bool HasActiveVehicleSquadObjectiveTask(Squad sq)
        {
            return sq != null &&
                   sq.currentTask != null &&
                   sq.currentTask.Pointer != IntPtr.Zero &&
                   sq.currentTask.TryCast<MissionTaskRetreat>() == null;
        }

        private static void RefreshVehicleSquadOrderIcon()
        {
            if (!VisionConfig.EnableMod.Value)
                return;

            PlayerGUI gui = PlayerGUI.instance;
            PlayerController pc = PlayerController.currentController;
            Squad sq = PlayerGUI.squad;
            if (gui == null ||
                gui.squadOrderPosIcon == null ||
                pc == null ||
                pc.ControlledCharacter == null ||
                pc.ControlledVehicle == null ||
                sq == null ||
                sq.Leader == null)
            {
                return;
            }

            if (sq.order == Order.follow && !sq.InChargeTime())
            {
                if (HasActiveVehicleSquadObjectiveTask(sq))
                {
                    if (!gui.squadOrderPosIcon.enabled)
                        gui.squadOrderPosIcon.enabled = true;

                    Sprite taskSprite = null;
                    try { taskSprite = sq.currentTask.GetTaskIcon(); } catch { }
                    if (taskSprite == null)
                    {
                        try { taskSprite = ItemsDatabase.LoadAndCacheSprite("order_move", "er2gui", null); } catch { }
                    }
                    if (taskSprite != null)
                        gui.squadOrderPosIcon.sprite = taskSprite;
                }
                else
                {
                    if (gui.squadOrderPosIcon.enabled)
                        gui.squadOrderPosIcon.enabled = false;
                }
            }
        }

        [HarmonyPatch(typeof(PlayerGUI), nameof(PlayerGUI.UpdateSquadGUI))]
        public static class PlayerGUI_UpdateSquadGUI_Patch
        {
            public static void Postfix()
            {
                try
                {
                    RefreshVehicleSquadOrderIcon();
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(PlayerGUI), nameof(PlayerGUI.GetSquadOrderPosition))]
        public static class PlayerGUI_GetSquadOrderPosition_Patch
        {
            public static void Postfix(ref Vector2 __0, ref bool __result)
            {
                try
                {
                    if (__result || !VisionConfig.EnableMod.Value)
                        return;

                    AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
                    if (!lp.HasControlledCharacter || lp.ControlledVehicle == null)
                        return;

                    Squad sq = lp.Squad ?? PlayerGUI.squad;
                    if (sq == null || sq.Leader == null)
                        return;

                    Vector3 worldPos;
                    if (sq.order != Order.follow)
                    {
                        Soldier cc = lp.Soldier;
                        if (cc.HasDestinationAssigned &&
                            AiCore.GetRawTargetDestinationPtr(cc) != IntPtr.Zero &&
                            (!sq.Leader.IsPlayer() || cc.targetDestination.TryCast<DestinationWaypoint>() != null))
                        {
                            worldPos = cc.targetDestination.GetCoverPosition() + Vector3.up;
                        }
                        else
                        {
                            worldPos = sq.moveOrderPosition + (Vector3.up * 0.7f);
                        }
                    }
                    else if (HasActiveVehicleSquadObjectiveTask(sq))
                    {
                        worldPos = sq.currentTask.GetTaskDestination() + (Vector3.up * 1.5f);
                    }
                    else
                    {
                        return;
                    }

                    Camera cam = ResourcesManager.mainCamera;
                    if (cam == null || cam.transform == null)
                        return;

                    Vector3 localPos = cam.transform.InverseTransformPoint(worldPos);
                    if (localPos.z <= 0f)
                    {
                        __0 = new Vector2(-2000f, -2000f);
                        __result = true;
                        return;
                    }

                    __0 = ResourcesManager.GetCanvasPosition(worldPos);
                    __result = true;
                }
                catch { }
            }
        }

        private static Font GetSquad3DLabelFont()
        {
            if (_cachedSquad3DFont != null)
                return _cachedSquad3DFont;

            try
            {
                PlayerGUI pgui = PlayerGUI.instance;
                if (pgui != null && pgui.squadLabelPrefab != null)
                {
                    SquadSoldierLabel lbl = pgui.squadLabelPrefab.GetComponent<SquadSoldierLabel>();
                    if (lbl != null && lbl.name_surname != null && lbl.name_surname.font != null)
                    {
                        _cachedSquad3DFont = lbl.name_surname.font;
                        return _cachedSquad3DFont;
                    }
                }
            }
            catch { }

            try
            {
                _cachedSquad3DFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            catch { }
            return _cachedSquad3DFont;
        }

        private static UnityEngine.UI.Text GetOrCreateMarker3DSquadText(
            Marker3DGUI.Entry entry,
            UnityEngine.UI.RawImage entryImg,
            out GameObject txtGo)
        {
            txtGo = null;
            if (entry == null || ReferenceEquals(entryImg, null) || entryImg == null)
                return null;

            IntPtr entryPtr = entry.Pointer;
            if (_marker3DEntryTexts.TryGetValue(entryPtr, out MiniMapMarkerTextCache cached) &&
                !ReferenceEquals(cached.Txt, null) &&
                cached.Txt != null &&
                !ReferenceEquals(cached.Go, null) &&
                cached.Go != null)
            {
                txtGo = cached.Go;
                return cached.Txt;
            }

            Transform parentTr = entryImg.transform;
            if (parentTr == null)
                return null;

            Transform existing = parentTr.Find("ER2AI_Squad3DLetter");
            UnityEngine.UI.Text txt = existing != null ? existing.GetComponent<UnityEngine.UI.Text>() : null;
            if (txt == null)
            {
                GameObject go = new GameObject("ER2AI_Squad3DLetter");
                RectTransform rt = go.AddComponent<RectTransform>();
                rt.SetParent(parentTr, false);
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = new Vector2(36f, 24f);
                rt.localScale = Vector3.one;

                txt = go.AddComponent<UnityEngine.UI.Text>();
                Font f = GetSquad3DLabelFont();
                if (f != null)
                    txt.font = f;
                txt.fontSize = 13;
                txt.fontStyle = FontStyle.Bold;
                txt.alignment = TextAnchor.MiddleCenter;
                txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
                txt.raycastTarget = false;
                txt.color = Color.white;

                UnityEngine.UI.Outline outline = go.AddComponent<UnityEngine.UI.Outline>();
                outline.effectColor = new Color(0f, 0f, 0f, 0.92f);
                outline.effectDistance = new Vector2(1.0f, -1.0f);
                txtGo = go;
            }
            else
            {
                txtGo = txt.gameObject;
            }

            if (_marker3DEntryTexts.Count > 128)
                _marker3DEntryTexts.Clear();
            _marker3DEntryTexts[entryPtr] = new MiniMapMarkerTextCache { Txt = txt, Go = txtGo };
            return txt;
        }

        [HarmonyPatch(typeof(Marker3DGUI), nameof(Marker3DGUI.GetPooled))]
        public static class Marker3DGUI_GetPooled_Patch
        {
            public static void Postfix(Marker3DGUI.Entry __result)
            {
                try
                {
                    _lastPooledMarker3DEntry = __result;
                    if (!ReferenceEquals(__result, null))
                    {
                        IntPtr entryPtr = __result.Pointer;
                        if (_marker3DEntryTexts.TryGetValue(entryPtr, out MiniMapMarkerTextCache existing) &&
                            AiCore.IsUnityAlive(existing.Txt) &&
                            AiCore.FastActiveSelf(existing.Go))
                        {
                            existing.Go.SetActive(false);
                        }
                        if (_marker3DEntryOwnerByEntryPtr.TryGetValue(entryPtr, out IntPtr prevOwner))
                        {
                            _marker3DEntryOwnerByEntryPtr.Remove(entryPtr);
                            if (_squad3DMarkerEntries.TryGetValue(prevOwner, out Marker3DGUI.Entry prevEntry) &&
                                prevEntry != null &&
                                prevEntry.Pointer == entryPtr)
                            {
                                _squad3DMarkerEntries.Remove(prevOwner);
                            }
                        }
                        _activeSquad3DLabels.Remove(entryPtr);
                    }
                }
                catch { }
            }
        }

        private static void ProcessDrawOccludedSlot0(IntPtr keyPtr, Il2CppSystem.Object keyObj)
        {
            try
            {
                if (keyPtr == IntPtr.Zero)
                    return;

                if (_lastPooledMarker3DEntry != null)
                {
                    if (_squad3DMarkerEntries.Count > 128)
                    {
                        _squad3DMarkerEntries.Clear();
                        _marker3DEntryOwnerByEntryPtr.Clear();
                    }
                    IntPtr pooledPtr = _lastPooledMarker3DEntry.Pointer;
                    if (_marker3DEntryOwnerByEntryPtr.TryGetValue(pooledPtr, out IntPtr oldOwner) &&
                        oldOwner != keyPtr &&
                        _squad3DMarkerEntries.TryGetValue(oldOwner, out Marker3DGUI.Entry oldEntry) &&
                        oldEntry != null &&
                        oldEntry.Pointer == pooledPtr)
                    {
                        _squad3DMarkerEntries.Remove(oldOwner);
                    }
                    _squad3DMarkerEntries[keyPtr] = _lastPooledMarker3DEntry;
                    _marker3DEntryOwnerByEntryPtr[pooledPtr] = keyPtr;
                    _lastPooledMarker3DEntry = null;
                }

                if (!_squad3DMarkerEntries.TryGetValue(keyPtr, out Marker3DGUI.Entry entry) ||
                    entry == null ||
                    entry.lastFrame != AiCore.FastFrameCount)
                {
                    return;
                }

                IntPtr entryPtr = entry.Pointer;
                if (!_marker3DEntryOwnerByEntryPtr.TryGetValue(entryPtr, out IntPtr ownerPtr) ||
                    ownerPtr != keyPtr)
                {
                    return;
                }

                bool labelsEnabled = VisionConfig.EnableMod.Value && VisionConfig.EnableMapSquadLabels.Value;
                float uNow = AiCore.FastUnscaledTime;
                if (_activeSquad3DLabels.TryGetValue(entryPtr, out ActiveSquad3DLabel cachedLbl) &&
                    cachedLbl != null &&
                    cachedLbl.OwnerKeyPtr == keyPtr)
                {
                    if (cachedLbl.IsNonSquadKey)
                        return;

                    if (!labelsEnabled)
                    {
                        if (cachedLbl.LastActive)
                        {
                            cachedLbl.LastActive = false;
                            if (AiCore.FastActiveSelf(cachedLbl.TxtGo))
                                cachedLbl.TxtGo.SetActive(false);
                        }
                        return;
                    }

                    if (uNow < cachedLbl.NextRefreshTime && uNow >= cachedLbl.NextRefreshTime - 2.0f)
                    {
                        if (cachedLbl.IsSuppressedSquad)
                            return;

                        if (AiCore.IsUnityAlive(cachedLbl.ImgGo) && cachedLbl.ImgGo.activeInHierarchy &&
                            AiCore.IsUnityAlive(cachedLbl.Txt) &&
                            AiCore.IsUnityAlive(cachedLbl.TxtGo))
                        {
                            if (!cachedLbl.LastActive)
                            {
                                cachedLbl.LastActive = true;
                                if (!AiCore.FastActiveSelf(cachedLbl.TxtGo))
                                    cachedLbl.TxtGo.SetActive(true);
                            }

                            float fastAlpha = AiCore.Clamp01(entry.alpha * 1.15f);
                            if (AiCore.Abs(cachedLbl.LastAlpha - fastAlpha) > 0.01f)
                            {
                                cachedLbl.LastAlpha = fastAlpha;
                                Color fc = cachedLbl.BaseColor;
                                fc.a = fastAlpha;
                                cachedLbl.Txt.color = fc;
                            }
                            return;
                        }
                    }
                }

                Squad sq = null;
                if (AiCore.IsSquadPtr(keyPtr))
                {
                    sq = AiCore.TryGetSquadSnapshot(keyPtr, out AiCore.SquadSnapshot sqSnap) && !ReferenceEquals(sqSnap.Ref, null)
                        ? sqSnap.Ref
                        : (!ReferenceEquals(keyObj, null) ? keyObj.TryCast<Squad>() : Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Squad>(keyPtr));
                }
                if (sq == null)
                {
                    if (_marker3DEntryTexts.TryGetValue(entryPtr, out MiniMapMarkerTextCache nonSqTxt) &&
                        AiCore.IsUnityAlive(nonSqTxt.Txt) &&
                        AiCore.FastActiveSelf(nonSqTxt.Go))
                    {
                        nonSqTxt.Go.SetActive(false);
                    }
                    if (cachedLbl == null)
                    {
                        cachedLbl = new ActiveSquad3DLabel();
                        _activeSquad3DLabels[entryPtr] = cachedLbl;
                    }
                    cachedLbl.OwnerKeyPtr = keyPtr;
                    cachedLbl.IsNonSquadKey = true;
                    cachedLbl.IsSuppressedSquad = false;
                    cachedLbl.LastActive = false;
                    return;
                }

                if (!labelsEnabled || !IsFriendlySquadToLocalPlayer(sq))
                {
                    if (_marker3DEntryTexts.TryGetValue(entryPtr, out MiniMapMarkerTextCache existing) &&
                        AiCore.IsUnityAlive(existing.Txt) &&
                        AiCore.FastActiveSelf(existing.Go))
                    {
                        existing.Go.SetActive(false);
                    }
                    if (!labelsEnabled)
                    {
                        _activeSquad3DLabels.Remove(entryPtr);
                    }
                    else
                    {
                        if (cachedLbl == null)
                        {
                            cachedLbl = new ActiveSquad3DLabel();
                            _activeSquad3DLabels[entryPtr] = cachedLbl;
                        }
                        cachedLbl.OwnerKeyPtr = keyPtr;
                        cachedLbl.IsNonSquadKey = false;
                        cachedLbl.IsSuppressedSquad = true;
                        cachedLbl.NextRefreshTime = uNow + 0.50f;
                        cachedLbl.LastActive = false;
                    }
                    return;
                }

                UnityEngine.UI.RawImage entryImg = entry.img;
                GameObject entryImgGo = AiCore.IsUnityAlive(entryImg) ? entryImg.gameObject : null;
                if (!AiCore.IsUnityAlive(entryImgGo) || !entryImgGo.activeInHierarchy)
                    return;

                string sqName = sq.squadName;
                if (string.IsNullOrEmpty(sqName))
                {
                    _activeSquad3DLabels.Remove(entryPtr);
                    return;
                }

                UnityEngine.UI.Text txt = GetOrCreateMarker3DSquadText(entry, entryImg, out GameObject txtGo);
                if (txt == null || ReferenceEquals(txtGo, null) || txtGo == null)
                    return;

                if (cachedLbl == null)
                {
                    cachedLbl = new ActiveSquad3DLabel();
                    _activeSquad3DLabels[entryPtr] = cachedLbl;
                }

                string letter = sqName.Length == 1 ? sqName : sqName.Substring(0, 1);
                if (cachedLbl.CachedLetter != letter)
                {
                    cachedLbl.CachedLetter = letter;
                    if (txt.text != letter)
                        txt.text = letter;
                }

                float alpha = AiCore.Clamp01(entry.alpha * 1.15f);
                Color baseColor = GetSquadLetterColor(sq, 1.0f);
                Color finalColor = baseColor;
                finalColor.a = alpha;
                txt.color = finalColor;
                if (!AiCore.FastActiveSelf(txtGo))
                    txtGo.SetActive(true);

                cachedLbl.OwnerKeyPtr = keyPtr;
                cachedLbl.Entry = entry;
                cachedLbl.Img = entryImg;
                cachedLbl.ImgGo = entryImgGo;
                cachedLbl.Txt = txt;
                cachedLbl.TxtGo = txtGo;
                cachedLbl.BaseColor = baseColor;
                cachedLbl.LastAlpha = alpha;
                cachedLbl.NextRefreshTime = uNow + 0.50f;
                cachedLbl.LastActive = true;
                cachedLbl.IsNonSquadKey = false;
                cachedLbl.IsSuppressedSquad = false;
            }
            catch { }
        }

        [HarmonyPatch(typeof(Marker3DGUI), nameof(Marker3DGUI.DrawOccluded))]
        public static class Marker3DGUI_DrawOccluded_Patch
        {
            public static void Prefix(int __1)
            {
                if (__1 == 0)
                    _lastPooledMarker3DEntry = null;
            }

            public static void Postfix(Il2CppSystem.Object __0, int __1)
            {
                if (__1 == 0 && __0 != null && __0.Pointer != IntPtr.Zero)
                    ProcessDrawOccludedSlot0(__0.Pointer, __0);
            }
        }

        [HarmonyPatch(typeof(Marker3DGUI), nameof(Marker3DGUI.LateUpdate))]
        public static class Marker3DGUI_LateUpdate_Patch
        {
            public static void Postfix()
            {
                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (VisionConfig.EnableMod.Value)
                    {
                        float uNow = AiCore.FastUnscaledTime;
                        if (uNow >= _nextLocalHudVehicleCheckTime || uNow < _nextLocalHudVehicleCheckTime - 2.0f)
                        {
                            _nextLocalHudVehicleCheckTime = uNow + 0.15f;
                            PlayerController pcHud = PlayerController.currentController;
                            Vehicle ctrlVeh = AiCore.IsUnityAlive(pcHud) ? pcHud.ControlledVehicle : null;
                            IntPtr curVehPtr = AiCore.IsUnityAlive(ctrlVeh) ? ctrlVeh.Pointer : IntPtr.Zero;
                            Squad hudSq = curVehPtr != IntPtr.Zero ? PlayerGUI.squad : null;
                            IntPtr curTaskPtr = AiCore.GetRawSquadCurrentTaskPtr(hudSq);

                            if (curVehPtr != _lastLocalHudVehiclePtr ||
                                (curVehPtr != IntPtr.Zero && curTaskPtr != _lastLocalHudVehicleTaskPtr))
                            {
                                _lastLocalHudVehiclePtr = curVehPtr;
                                _lastLocalHudVehicleTaskPtr = curTaskPtr;
                                if (AiCore.IsUnityAlive(PlayerGUI.instance))
                                    PlayerGUI.UpdateSquadGUI();
                            }
                        }
                    }

                    if (_activeSquad3DLabels.Count == 0 || (AiCore.FastFrameCount & 1) != 0)
                        return;

                    bool show = VisionConfig.EnableMod.Value && VisionConfig.EnableMapSquadLabels.Value;
                    foreach (var kv in _activeSquad3DLabels)
                    {
                        ActiveSquad3DLabel lbl = kv.Value;
                        if (lbl == null || lbl.IsNonSquadKey || lbl.IsSuppressedSquad)
                            continue;

                        Marker3DGUI.Entry entry = lbl.Entry;
                        UnityEngine.UI.Text txt = lbl.Txt;
                        GameObject txtGo = lbl.TxtGo;
                        if (!AiCore.IsUnityAlive(txt) || !AiCore.IsUnityAlive(txtGo))
                            continue;

                        GameObject imgGo = lbl.ImgGo;
                        bool entryVisible = show &&
                                            entry != null &&
                                            AiCore.IsUnityAlive(lbl.Img) &&
                                            AiCore.FastActiveSelf(imgGo) &&
                                            entry.alpha > 0.01f;
                        if (!entryVisible)
                        {
                            if (lbl.LastActive)
                            {
                                lbl.LastActive = false;
                                if (AiCore.FastActiveSelf(txtGo))
                                    txtGo.SetActive(false);
                            }
                            continue;
                        }

                        if (!lbl.LastActive)
                        {
                            lbl.LastActive = true;
                            if (!AiCore.FastActiveSelf(txtGo))
                                txtGo.SetActive(true);
                        }

                        float targetAlpha = AiCore.Clamp01(entry.alpha * 1.15f);
                        if (AiCore.Abs(lbl.LastAlpha - targetAlpha) > 0.01f)
                        {
                            lbl.LastAlpha = targetAlpha;
                            Color c = txt.color;
                            c.a = targetAlpha;
                            txt.color = c;
                        }
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UiMarkers, profStart);
                }
            }
        }

        [HarmonyPatch(typeof(MiniMapGUI), nameof(MiniMapGUI.Update))]
        public static class MiniMapGUI_Update_Patch
        {
            public static void Prefix()
            {
                _insideMiniMapUpdate = true;
                _lastUsedUnitMarkerIndex = -1;
                _lastUnitMarkerTextComp = null;
                _lastUnitMarkerTextGo = null;
            }

            public static void Postfix(MiniMapGUI __instance)
            {
                _insideMiniMapUpdate = false;
                _lastUnitMarkerTextComp = null;
                _lastUnitMarkerTextGo = null;
                long profStart = HitchProfiler.BeginModScope();
                try
                {
                    if (!VisionConfig.EnableMod.Value || !AiCore.IsUnityAlive(__instance) || !MiniMapGUI.MiniMapOpened)
                        return;

                    if (!TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState pending))
                        return;

                    // Note: MiniMapGUI.DisableRemainingUnitMarkers (0x1804A0820) is inlined at the end of
                    // MiniMapGUI.Update (0x1804A8BAC). Restore usedMarker_index to _lastUsedUnitMarkerIndex
                    // so GetNextUnitMarker claims the first unused slot while higher slots remain disabled!
                    __instance.usedMarker_index = _lastUsedUnitMarkerIndex;

                    string badge = string.IsNullOrEmpty(pending.MapBadgeText) ? "HQ" : pending.MapBadgeText;
                    UnityEngine.UI.Image img = __instance.GetNextUnitMarker(badge, true);
                    UnityEngine.UI.Text badgeTxt = _lastUnitMarkerTextComp;
                    _lastUnitMarkerTextComp = null;
                    _lastUnitMarkerTextGo = null;
                    if (!AiCore.IsUnityAlive(img) || !AiCore.IsUnityAlive(img.rectTransform))
                        return;

                    Sprite orderSprite = null;
                    if (pending.TargetTask != null)
                    {
                        try { orderSprite = pending.TargetTask.GetTaskIcon(); } catch { }
                    }
                    if (!AiCore.IsUnityAlive(orderSprite) && AiCore.IsUnityAlive(PlayerGUI.instance) && AiCore.IsUnityAlive(PlayerGUI.instance.squadOrderPosIcon))
                    {
                        orderSprite = PlayerGUI.instance.squadOrderPosIcon.sprite;
                    }
                    if (AiCore.IsUnityAlive(orderSprite))
                    {
                        img.sprite = orderSprite;
                    }

                    RectTransform rt = img.rectTransform;
                    rt.anchoredPosition = __instance.GetPositionInContainer(pending.WorldPos, true);
                    img.color = new Color(1.0f, 0.85f, 0.28f, 0.52f);
                    if (AiCore.IsUnityAlive(badgeTxt))
                    {
                        badgeTxt.color = new Color(1.0f, 0.92f, 0.55f, 0.72f);
                    }
                    rt.localEulerAngles = new Vector3(0f, 0f, -__instance.northShift);

                    // Match vanilla MiniMapGUI.Update (0x1804A6CBD / 0x1804A819D): actual map zoom divisor is
                    // miniMap.localScale (1 + 30 * zoomValue^2, or rectZoom scale), NOT raw zoomValue (which is 0 when unzoomed!).
                    float z = MiniMapGUI.zoomValue;
                    float mapScale = 1.0f + 30.0f * z * z;
                    if (AiCore.IsUnityAlive(__instance.miniMap))
                    {
                        Vector3 mScale = __instance.miniMap.localScale;
                        float liveMapScale = AiCore.Max(mScale.x, mScale.y);
                        if (liveMapScale > 0.1f)
                            mapScale = liveMapScale;
                    }

                    float uiInv = 0.78f / AiCore.Max(1.0f, mapScale);
                    rt.localScale = new Vector3(uiInv, uiInv, uiInv);
                }
                catch { }
                finally
                {
                    HitchProfiler.EndModScope(HitchBucket.UiMarkers, profStart);
                }
            }
        }

        /// <summary>
        /// Injects <c>Accept HQ: ...</c> and <c>Balk HQ Order</c> wedges into the root <c>Q</c> Orders radial
        /// (<see cref="PlayerController"/> <c>OpenOrdersMenu</c>) while leaving sub-menus untouched.
        /// </summary>
        [HarmonyPatch(typeof(CircularMenuSelection.CircularMenu2), nameof(CircularMenuSelection.CircularMenu2.ShowCircle))]
        public static class CircularMenu2_ShowCircle_Patch
        {
            public static void Prefix(
                ref Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<CircularMenuSelection.CircularMenuData> __0,
                GameInput __1,
                ref Il2CppSystem.Action<CircularMenuSelection.CircularMenuData> __2,
                string __3)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __1 != GameInput.OrdersMenu ||
                        !string.IsNullOrEmpty(__3) ||
                        __0 == null ||
                        __0.Length == 0)
                    {
                        return;
                    }

                    CircularMenuSelection.CircularMenuData firstItem = __0[0];
                    if (firstItem == null || firstItem.returnData == null || firstItem.returnData.TryCast<Soldier>() != null)
                        return;

                    CircularMenuSelection.CircularMenuData lastItem = __0[__0.Length - 1];
                    if (lastItem != null &&
                        (string.Equals(lastItem.text, "Balk HQ Order", StringComparison.Ordinal) ||
                         (lastItem.returnData != null && string.Equals(lastItem.returnData.ToString(), HqBalkRadialSentinel, StringComparison.Ordinal))))
                    {
                        return;
                    }

                    Soldier lp = Soldier.CurrentControlledSoldierOrNull();
                    if (lp == null || !lp.IsAlive || lp.IsInjured || lp.HasSurrended() || !lp.IsSquadLeader())
                        return;

                    if (!TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState pending))
                        return;

                    Sprite acceptSprite = null;
                    if (pending.TargetTask != null)
                    {
                        try { acceptSprite = pending.TargetTask.GetTaskIcon(); } catch { }
                    }
                    if (acceptSprite == null)
                        acceptSprite = firstItem.image;

                    int origLen = __0.Length;
                    var expanded = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<CircularMenuSelection.CircularMenuData>(origLen + 2);
                    for (int i = 0; i < origLen; i++)
                        expanded[i] = __0[i];

                    expanded[origLen] = new CircularMenuSelection.CircularMenuData(
                        acceptSprite,
                        $"Accept HQ: {pending.ShortActionLabel}",
                        new Color(0.55f, 0.95f, 0.55f, 1.0f),
                        (Il2CppSystem.String)HqAcceptRadialSentinel);

                    expanded[origLen + 1] = new CircularMenuSelection.CircularMenuData(
                        firstItem.image,
                        "Balk HQ Order",
                        new Color(0.95f, 0.55f, 0.45f, 1.0f),
                        (Il2CppSystem.String)HqBalkRadialSentinel);

                    Il2CppSystem.Action<CircularMenuSelection.CircularMenuData> origCallback = __2;
                    __2 = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<CircularMenuSelection.CircularMenuData>>(
                        (Action<CircularMenuSelection.CircularMenuData>)(selected =>
                        {
                            try
                            {
                                string marker = selected != null && selected.returnData != null
                                    ? selected.returnData.ToString()
                                    : null;
                                string itemText = selected != null ? selected.text : null;
                                if (string.Equals(marker, HqAcceptRadialSentinel, StringComparison.Ordinal) ||
                                    (!string.IsNullOrEmpty(itemText) && itemText.StartsWith("Accept HQ:", StringComparison.Ordinal)))
                                {
                                    AcceptPendingPlayerHqOrder();
                                    return;
                                }
                                if (string.Equals(marker, HqBalkRadialSentinel, StringComparison.Ordinal) ||
                                    string.Equals(itemText, "Balk HQ Order", StringComparison.Ordinal))
                                {
                                    BalkPendingPlayerHqOrder();
                                    return;
                                }
                            }
                            catch { }

                            origCallback?.Invoke(selected);
                        }));

                    __0 = expanded;
                }
                catch { }
            }
        }

        // =====================================================================
        // PILLAR 2 (#8): RADIO-GATED M-MAP HQ COMMAND NET OVERLAY
        // =====================================================================
        internal const int HqMapNetMaxSquads = 12;

        internal enum HqMapNetRoleCode : byte
        {
            Advance = 0,
            Anvil = 1,
            Flank = 2,
            Garrison = 3,
            Building = 4,
            Withdraw = 5
        }

        internal struct HqMapNetSquadEntry
        {
            public string Callsign;
            public HqMapNetRoleCode Role;
            public float X;
            public float Z;
            public float TargetX;
            public float TargetZ;
        }

        internal struct HqMapNetSnapshot
        {
            public bool HasData;
            public int SideIdx;
            public EmergentEngine.Tier3NetLever ActiveLever;
            public float UpdatedAt;
            public int SquadCount;
            public HqMapNetSquadEntry[] Squads;
        }

        private static HqMapNetSnapshot _hqNetSide0;
        private static HqMapNetSnapshot _hqNetSide1;
        private static readonly StringBuilder _hqNetSb = new StringBuilder(512);
        private static readonly string[] _hqCardCache = new string[3];
        private static string _hqNetLastPublished0 = string.Empty;
        private static string _hqNetLastPublished1 = string.Empty;
        private static string _hqNetLastReceived0 = string.Empty;
        private static string _hqNetLastReceived1 = string.Empty;
        private static float _nextHqNetUpdateTime;
        private static float _nextHqNetPhotonPublishTime;
        private static Il2CppSystem.Object _propKeyHq0Obj;
        private static Il2CppSystem.Object _propKeyHq1Obj;
        private static IntPtr _hqMapCanvasCheckedPtr;
        private static Camera _hqMapCanvasCam;
        private static IntPtr _hqMapUnitsRectPtr;
        private static RectTransform _hqMapUnitsRect;
        private static IntPtr _hqMapViewportCheckedMiniPtr;
        private static RectTransform _hqMapViewportRect;
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3> _hqMapCorners;
        private static Texture2D[] _mapIconTextures;
        private static bool _mapIconAtlasLoadAttempted;
        private static readonly HqMacroCluster[] _hqMacroClusters = new HqMacroCluster[HqMapNetMaxSquads];
        private static float _hqCardLastBuildTime = -99f;
        private static int _hqCardLastSide = -1;
        private static EmergentEngine.Tier3NetLever _hqCardLastLever = EmergentEngine.Tier3NetLever.None;
        private static int _hqCardLastSquadCount = -1;
        private static bool _hqCardLastSpectator;
        private static bool _hqCardLastZoomedIn;
        private static string _hqCardLastCallsign = string.Empty;
        private static AiCore.BattleAtmosphereArchetype _hqCardLastAtmo = AiCore.BattleAtmosphereArchetype.None;

        // WWII grease-pencil tactical map inks (navy, ochre, crimson, slate, olive, charcoal) + soft backing halo
        private static readonly Color HqColAdvance = new Color(0.08f, 0.24f, 0.58f, 0.96f);
        private static readonly Color HqColAnvil = new Color(0.64f, 0.32f, 0.05f, 0.96f);
        private static readonly Color HqColFlank = new Color(0.68f, 0.11f, 0.16f, 0.96f);
        private static readonly Color HqColGarrison = new Color(0.11f, 0.36f, 0.44f, 0.96f);
        private static readonly Color HqColBuilding = new Color(0.13f, 0.42f, 0.21f, 0.96f);
        private static readonly Color HqColWithdraw = new Color(0.24f, 0.22f, 0.21f, 0.94f);
        private static readonly Color HqColHalo = new Color(0.97f, 0.95f, 0.89f, 0.78f);

        private const int HqAtlasW = 512;
        private const int HqAtlasH = 768;
        private const int HqAtlasIconSize = 128;
        private const int TexIdxArrowSolid = 0;
        private const int TexIdxArrowDotted = 1;
        private const int TexIdxGarrison = 2;
        private const int TexIdxInfantryBox = 3;
        private const int TexIdxBuilding = 4;
        private const int TexIdxAnvilArch = 5;
        internal const float HqMapZoomInScaleThreshold = 1.65f;

        internal static string CleanHqCallsign(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "SQ";

            string s = raw.Trim();
            string[] suffixes = { " Squad", " Platoon", " Section", " Team" };
            for (int i = 0; i < suffixes.Length; i++)
            {
                if (s.Length > suffixes[i].Length && s.EndsWith(suffixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - suffixes[i].Length).TrimEnd();
                    break;
                }
            }

            if (s.Length == 0)
                return "SQ";
            return s.Length > 10 ? s.Substring(0, 10) : s;
        }

        internal struct HqMacroCluster
        {
            public HqMapNetRoleCode Role;
            public int MemberCount;
            public string Callsign;
            public float AvgX;
            public float AvgZ;
            public float AvgTargetX;
            public float AvgTargetZ;
        }

        internal static void ClearHqMapNetCache()
        {
            _hqNetSide0.HasData = false;
            _hqNetSide0.SquadCount = 0;
            _hqNetSide1.HasData = false;
            _hqNetSide1.SquadCount = 0;
            _hqNetLastPublished0 = string.Empty;
            _hqNetLastPublished1 = string.Empty;
            _hqNetLastReceived0 = string.Empty;
            _hqNetLastReceived1 = string.Empty;
            _nextHqNetUpdateTime = 0f;
            _nextHqNetPhotonPublishTime = 0f;
            _hqMapCanvasCheckedPtr = IntPtr.Zero;
            _hqMapCanvasCam = null;
            _hqMapUnitsRectPtr = IntPtr.Zero;
            _hqMapUnitsRect = null;
            _hqMapViewportCheckedMiniPtr = IntPtr.Zero;
            _hqMapViewportRect = null;
            _hqCardLastBuildTime = -99f;
            _hqCardLastSide = -1;
            _hqCardLastSquadCount = -1;
            _hqCardLastZoomedIn = false;
            _hqCardCache[0] = null;
            _hqCardCache[1] = null;
            _hqCardCache[2] = null;
        }

        private static void EnsureHqSnapshotBuffer(ref HqMapNetSnapshot snap, int sideIdx)
        {
            snap.SideIdx = sideIdx;
            if (snap.Squads == null || snap.Squads.Length < HqMapNetMaxSquads)
                snap.Squads = new HqMapNetSquadEntry[HqMapNetMaxSquads];
        }

        internal static string SerializeHqSnapshotPayload(in HqMapNetSnapshot snap)
        {
            _hqNetSb.Length = 0;
            int count = snap.Squads != null ? Math.Min(snap.SquadCount, Math.Min(snap.Squads.Length, HqMapNetMaxSquads)) : 0;
            _hqNetSb.Append("v1|")
                    .Append(snap.SideIdx)
                    .Append('|')
                    .Append((int)snap.ActiveLever)
                    .Append('|')
                    .Append(count)
                    .Append('|');

            for (int i = 0; i < count; i++)
            {
                ref readonly HqMapNetSquadEntry e = ref snap.Squads[i];
                if (i > 0)
                    _hqNetSb.Append(';');

                string cs = string.IsNullOrEmpty(e.Callsign) ? "?" : e.Callsign;
                for (int c = 0; c < cs.Length; c++)
                {
                    char ch = cs[c];
                    _hqNetSb.Append((ch == '|' || ch == ',' || ch == ';') ? ' ' : ch);
                }

                _hqNetSb.Append(',')
                        .Append((int)e.Role)
                        .Append(',')
                        .Append(Mathf.RoundToInt(e.X).ToString(CultureInfo.InvariantCulture))
                        .Append(',')
                        .Append(Mathf.RoundToInt(e.Z).ToString(CultureInfo.InvariantCulture))
                        .Append(',')
                        .Append(Mathf.RoundToInt(e.TargetX).ToString(CultureInfo.InvariantCulture))
                        .Append(',')
                        .Append(Mathf.RoundToInt(e.TargetZ).ToString(CultureInfo.InvariantCulture));
            }
            return _hqNetSb.ToString();
        }

        internal static bool TryParseHqSnapshotPayload(string raw, out HqMapNetSnapshot snap)
        {
            snap = default;
            if (string.IsNullOrEmpty(raw) || !raw.StartsWith("v1|", StringComparison.Ordinal))
                return false;

            string[] header = raw.Split('|');
            if (header.Length < 5)
                return false;

            if (!int.TryParse(header[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sideIdx) ||
                !int.TryParse(header[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int leverInt) ||
                !int.TryParse(header[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int declaredCount))
            {
                return false;
            }

            snap.SideIdx = sideIdx;
            snap.ActiveLever = (leverInt >= 0 && leverInt <= (int)EmergentEngine.Tier3NetLever.AnvilAssign)
                ? (EmergentEngine.Tier3NetLever)(byte)leverInt
                : EmergentEngine.Tier3NetLever.None;
            snap.Squads = new HqMapNetSquadEntry[HqMapNetMaxSquads];

            int parsedCount = 0;
            string body = header[4];
            if (!string.IsNullOrEmpty(body) && declaredCount > 0)
            {
                string[] rows = body.Split(';');
                int limit = Math.Min(rows.Length, Math.Min(declaredCount, HqMapNetMaxSquads));
                for (int i = 0; i < limit; i++)
                {
                    string[] cols = rows[i].Split(',');
                    if (cols.Length < 6)
                        continue;
                    if (!int.TryParse(cols[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int roleInt) ||
                        !float.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                        !float.TryParse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
                        !float.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float tx) ||
                        !float.TryParse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float tz))
                    {
                        continue;
                    }

                    snap.Squads[parsedCount++] = new HqMapNetSquadEntry
                    {
                        Callsign = CleanHqCallsign(cols[0]),
                        Role = (roleInt >= 0 && roleInt <= (int)HqMapNetRoleCode.Withdraw)
                            ? (HqMapNetRoleCode)(byte)roleInt
                            : HqMapNetRoleCode.Advance,
                        X = x,
                        Z = z,
                        TargetX = tx,
                        TargetZ = tz
                    };
                }
            }

            snap.SquadCount = parsedCount;
            snap.HasData = true;
            return true;
        }

        private static bool TryParseIntoExistingHqSnapshot(string raw, ref HqMapNetSnapshot target, float now)
        {
            if (!TryParseHqSnapshotPayload(raw, out HqMapNetSnapshot parsed))
                return false;

            EnsureHqSnapshotBuffer(ref target, parsed.SideIdx);
            target.HasData = true;
            target.ActiveLever = parsed.ActiveLever;
            target.UpdatedAt = now;
            target.SquadCount = parsed.SquadCount;
            if (parsed.Squads != null)
            {
                for (int i = 0; i < parsed.SquadCount; i++)
                    target.Squads[i] = parsed.Squads[i];
            }
            return true;
        }

        private static void PopulateLocalSideHqSnapshot(ref HqMapNetSnapshot snap, int sideIdx, float now)
        {
            EnsureHqSnapshotBuffer(ref snap, sideIdx);
            snap.HasData = true;
            snap.ActiveLever = EmergentRuntimeBridge.GetActiveTier3LeverForSide(sideIdx);
            snap.UpdatedAt = now;
            snap.SquadCount = 0;

            AiCore.EnsureWorldSnapshot();
            int sqTotal = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            for (int i = 0; i < sqTotal && snap.SquadCount < HqMapNetMaxSquads; i++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref worldSquads[i];
                if (sqSnap.UnitCount <= 0 ||
                    sqSnap.Ref == null ||
                    sqSnap.RefOnPlane ||
                    sqSnap.ActiveVehicleMarkerKind == AiCore.VehicleMarkerKindPlane)
                {
                    continue;
                }
                if (EmergentRuntimeBridge.ResolveSideIndex(sqSnap.Faction) != sideIdx)
                    continue;

                HqMapNetRoleCode role = HqMapNetRoleCode.Advance;
                if ((sqSnap.RefPos.x * sqSnap.RefPos.x + sqSnap.RefPos.z * sqSnap.RefPos.z) <= 1f ||
                    float.IsNaN(sqSnap.RefPos.x) || float.IsNaN(sqSnap.RefPos.z))
                {
                    continue;
                }

                Vector3 tgt = sqSnap.RefPos;
                bool hasBoard = _squadBlackboards.TryGetValue(sqSnap.Ptr, out SquadBlackboard b);

                if (_garrisonAssignedObjectiveBySquad.ContainsKey(sqSnap.Ptr))
                    role = HqMapNetRoleCode.Garrison;
                else if (hasBoard && b.NetDirective != SquadNetDirective.Disconnected_Autonomous && now < b.NetDirectiveExpireTime)
                {
                    if (b.NetDirective == SquadNetDirective.Anvil_PinAndCallSupport)
                        role = HqMapNetRoleCode.Anvil;
                    else if (b.NetDirective == SquadNetDirective.Hammer_WideFlankEnvelopment)
                        role = HqMapNetRoleCode.Flank;
                    else if (b.NetDirective == SquadNetDirective.Regroup_SectorWithdrawal)
                        role = HqMapNetRoleCode.Withdraw;
                }
                else if (hasBoard && b.HasBuildingStrongpoint && now < b.BuildingHoldUntil)
                {
                    role = HqMapNetRoleCode.Building;
                }

                Vector3 candTgt = Vector3.zero;
                if (hasBoard &&
                    b.NetDirective != SquadNetDirective.Disconnected_Autonomous &&
                    b.NetDirective != SquadNetDirective.Connected_StandardObjective &&
                    now < b.NetDirectiveExpireTime &&
                    (b.NetDirectiveTargetPos.x * b.NetDirectiveTargetPos.x + b.NetDirectiveTargetPos.z * b.NetDirectiveTargetPos.z) > 1f)
                {
                    candTgt = b.NetDirectiveTargetPos;
                }
                else if (hasBoard &&
                         b.HasBuildingStrongpoint &&
                         now < b.BuildingHoldUntil &&
                         (b.BuildingAnchorPos.x * b.BuildingAnchorPos.x + b.BuildingAnchorPos.z * b.BuildingAnchorPos.z) > 1f)
                {
                    candTgt = b.BuildingAnchorPos;
                }
                else if (sqSnap.Ref.currentTask != null && sqSnap.Ref.currentTask.Pointer != IntPtr.Zero)
                {
                    candTgt = sqSnap.Ref.currentTask.GetTaskDestination();
                }

                if ((candTgt.x * candTgt.x + candTgt.z * candTgt.z) > 1f &&
                    !float.IsNaN(candTgt.x) && !float.IsNaN(candTgt.z))
                {
                    tgt = candTgt;
                }

                string cs = CleanHqCallsign(AiCore.FormatSquadPhoneticCallsign(sqSnap.Ref));

                snap.Squads[snap.SquadCount++] = new HqMapNetSquadEntry
                {
                    Callsign = cs,
                    Role = role,
                    X = sqSnap.RefPos.x,
                    Z = sqSnap.RefPos.z,
                    TargetX = tgt.x,
                    TargetZ = tgt.z
                };
            }
        }

        private static string TryReadRoomStringProp(ExitGames.Client.Photon.Hashtable props, Il2CppSystem.Object key)
        {
            if (props == null || key == null || !props.ContainsKey(key))
                return null;
            Il2CppSystem.Object valObj = props[key];
            if (valObj == null)
                return null;
            var strObj = valObj.TryCast<Il2CppSystem.String>();
            if (strObj != null)
                return (string)strObj;
            return valObj.ToString();
        }

        internal static void UpdateRadioMapHqNetIfDue()
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableRadioMapHqOverlay.Value ||
                    !AiCore.IsUnityAlive(BattleManager.instance))
                {
                    return;
                }

                float uNow = AiCore.FastUnscaledTime;
                if (uNow < _nextHqNetUpdateTime)
                    return;

                bool mapOpen = MiniMapGUI.MiniMapOpened;
                _nextHqNetUpdateTime = uNow + (mapOpen ? 0.85f : 1.50f);

                bool inOnlineRoom = Photon.Pun.PhotonNetwork.InRoom &&
                                    !Photon.Pun.PhotonNetwork.OfflineMode &&
                                    Photon.Pun.PhotonNetwork.CurrentRoom != null;
                bool isClientOnly = inOnlineRoom && !Photon.Pun.PhotonNetwork.IsMasterClient;

                if (_propKeyHq0Obj == null)
                    _propKeyHq0Obj = ((Il2CppSystem.String)"bh_hq0").Cast<Il2CppSystem.Object>();
                if (_propKeyHq1Obj == null)
                    _propKeyHq1Obj = ((Il2CppSystem.String)"bh_hq1").Cast<Il2CppSystem.Object>();

                float now = Time.time;
                if (isClientOnly)
                {
                    ExitGames.Client.Photon.Hashtable props = Photon.Pun.PhotonNetwork.CurrentRoom.CustomProperties;
                    string r0 = TryReadRoomStringProp(props, _propKeyHq0Obj);
                    if (!string.IsNullOrEmpty(r0) && !string.Equals(r0, _hqNetLastReceived0, StringComparison.Ordinal))
                    {
                        _hqNetLastReceived0 = r0;
                        TryParseIntoExistingHqSnapshot(r0, ref _hqNetSide0, now);
                    }
                    string r1 = TryReadRoomStringProp(props, _propKeyHq1Obj);
                    if (!string.IsNullOrEmpty(r1) && !string.Equals(r1, _hqNetLastReceived1, StringComparison.Ordinal))
                    {
                        _hqNetLastReceived1 = r1;
                        TryParseIntoExistingHqSnapshot(r1, ref _hqNetSide1, now);
                    }
                    return;
                }

                PopulateLocalSideHqSnapshot(ref _hqNetSide0, 0, now);
                PopulateLocalSideHqSnapshot(ref _hqNetSide1, 1, now);

                if (inOnlineRoom && Photon.Pun.PhotonNetwork.IsMasterClient && uNow >= _nextHqNetPhotonPublishTime)
                {
                    string p0 = SerializeHqSnapshotPayload(in _hqNetSide0);
                    string p1 = SerializeHqSnapshotPayload(in _hqNetSide1);
                    bool ch0 = !string.Equals(p0, _hqNetLastPublished0, StringComparison.Ordinal);
                    bool ch1 = !string.Equals(p1, _hqNetLastPublished1, StringComparison.Ordinal);
                    if (ch0 || ch1)
                    {
                        var roomProps = new ExitGames.Client.Photon.Hashtable();
                        if (ch0)
                        {
                            roomProps[_propKeyHq0Obj] = (Il2CppSystem.String)p0;
                            _hqNetLastPublished0 = p0;
                        }
                        if (ch1)
                        {
                            roomProps[_propKeyHq1Obj] = (Il2CppSystem.String)p1;
                            _hqNetLastPublished1 = p1;
                        }
                        Photon.Pun.PhotonNetwork.CurrentRoom.SetCustomProperties(roomProps);
                        _nextHqNetPhotonPublishTime = uNow + 2.0f;
                    }
                }
            }
            catch { }
        }

        private static string GetHqAtmosphereShortName(AiCore.BattleAtmosphereArchetype atmo)
        {
            switch (atmo)
            {
                case AiCore.BattleAtmosphereArchetype.Order227NotOneStepBack: return "Order No. 227";
                case AiCore.BattleAtmosphereArchetype.KesselEncircledPocket: return "Kessel Pocket";
                case AiCore.BattleAtmosphereArchetype.UrbanFortress: return "Urban Fortress";
                case AiCore.BattleAtmosphereArchetype.AmphibiousBeachhead: return "Beachhead Assault";
                case AiCore.BattleAtmosphereArchetype.SiegeOfBastogne: return "Siege of Bastogne";
                case AiCore.BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai: return "Pacific Defense";
                case AiCore.BattleAtmosphereArchetype.MountainRidgeGrind: return "Mountain Grind";
                case AiCore.BattleAtmosphereArchetype.BlitzkriegSchwerpunkt: return "Schwerpunkt";
                case AiCore.BattleAtmosphereArchetype.NightAirborneCoupDeMain: return "Night Airborne";
                default: return "Standard Theater";
            }
        }

        private static Color GetHqRoleColor(HqMapNetRoleCode role)
        {
            switch (role)
            {
                case HqMapNetRoleCode.Anvil: return HqColAnvil;
                case HqMapNetRoleCode.Flank: return HqColFlank;
                case HqMapNetRoleCode.Garrison: return HqColGarrison;
                case HqMapNetRoleCode.Building: return HqColBuilding;
                case HqMapNetRoleCode.Withdraw: return HqColWithdraw;
                default: return HqColAdvance;
            }
        }

        private static string GetHqRoleBadge(HqMapNetRoleCode role)
        {
            switch (role)
            {
                case HqMapNetRoleCode.Anvil: return "ANVIL";
                case HqMapNetRoleCode.Flank: return "FLANK";
                case HqMapNetRoleCode.Garrison: return "GARR";
                case HqMapNetRoleCode.Building: return "BLDG";
                case HqMapNetRoleCode.Withdraw: return "WDRW";
                default: return "PUSH";
            }
        }

        private static bool TryProjectWorldPosToMinimapGui(
            MiniMapGUI mm,
            Vector3 worldPos,
            float uiScale,
            out Vector2 guiPos)
        {
            guiPos = default;
            if (mm == null || !AiCore.IsUnityAlive(mm.unitsContainer))
                return false;

            if (mm.unitsContainer.Pointer != _hqMapUnitsRectPtr)
            {
                _hqMapUnitsRectPtr = mm.unitsContainer.Pointer;
                _hqMapUnitsRect = mm.unitsContainer.TryCast<RectTransform>();
            }

            Vector2 local2d = mm.GetPositionInContainer(worldPos, false);
            Vector3 local3d = _hqMapUnitsRect != null
                ? new Vector3(_hqMapUnitsRect.rect.center.x + local2d.x, _hqMapUnitsRect.rect.center.y + local2d.y, 0f)
                : new Vector3(local2d.x, local2d.y, 0f);

            Vector3 worldUiPt = mm.unitsContainer.TransformPoint(local3d);
            Vector2 screenPt = RectTransformUtility.WorldToScreenPoint(_hqMapCanvasCam, worldUiPt);
            float invScale = uiScale > 0.001f ? (1f / uiScale) : 1f;
            guiPos = new Vector2(screenPt.x * invScale, (Screen.height - screenPt.y) * invScale);
            return !float.IsNaN(guiPos.x) && !float.IsNaN(guiPos.y);
        }

        internal static bool IsOffensiveMapRole(HqMapNetRoleCode role)
            => role == HqMapNetRoleCode.Advance || role == HqMapNetRoleCode.Flank;

        internal static int BuildMacroCommanderClusters(
            HqMapNetSquadEntry[] squads,
            int squadCount,
            HqMacroCluster[] outClusters,
            float targetRadius = 55f,
            float originRadius = 120f)
        {
            if (squads == null || outClusters == null || squadCount <= 0)
                return 0;

            int maxOut = outClusters.Length;
            int count = Math.Min(squadCount, squads.Length);
            int outCount = 0;
            float tgtRadSq = targetRadius * targetRadius;
            float orgRadSq = originRadius * originRadius;

            for (int i = 0; i < count; i++)
            {
                ref readonly HqMapNetSquadEntry e = ref squads[i];
                bool offRole = IsOffensiveMapRole(e.Role);
                int bestCluster = -1;
                float bestScore = float.MaxValue;

                for (int c = 0; c < outCount; c++)
                {
                    ref readonly HqMacroCluster mc = ref outClusters[c];
                    if (mc.Role != e.Role)
                        continue;

                    float odx = e.X - mc.AvgX;
                    float odz = e.Z - mc.AvgZ;
                    float origDistSq = odx * odx + odz * odz;
                    if (origDistSq > orgRadSq)
                        continue;

                    if (offRole)
                    {
                        float tdx = e.TargetX - mc.AvgTargetX;
                        float tdz = e.TargetZ - mc.AvgTargetZ;
                        float tgtDistSq = tdx * tdx + tdz * tdz;
                        if (tgtDistSq > tgtRadSq)
                            continue;
                        if (tgtDistSq + origDistSq * 0.25f < bestScore)
                        {
                            bestScore = tgtDistSq + origDistSq * 0.25f;
                            bestCluster = c;
                        }
                    }
                    else
                    {
                        if (origDistSq <= tgtRadSq && origDistSq < bestScore)
                        {
                            bestScore = origDistSq;
                            bestCluster = c;
                        }
                    }
                }

                if (bestCluster >= 0)
                {
                    ref HqMacroCluster mc = ref outClusters[bestCluster];
                    int prevN = mc.MemberCount;
                    int nextN = prevN + 1;
                    float invN = 1f / nextN;
                    mc.AvgX = (mc.AvgX * prevN + e.X) * invN;
                    mc.AvgZ = (mc.AvgZ * prevN + e.Z) * invN;
                    mc.AvgTargetX = (mc.AvgTargetX * prevN + e.TargetX) * invN;
                    mc.AvgTargetZ = (mc.AvgTargetZ * prevN + e.TargetZ) * invN;
                    mc.MemberCount = nextN;
                }
                else if (outCount < maxOut)
                {
                    outClusters[outCount++] = new HqMacroCluster
                    {
                        Role = e.Role,
                        MemberCount = 1,
                        Callsign = e.Callsign,
                        AvgX = e.X,
                        AvgZ = e.Z,
                        AvgTargetX = e.TargetX,
                        AvgTargetZ = e.TargetZ
                    };
                }
            }

            return outCount;
        }

        internal static bool ClipSegmentToRect(ref Vector2 a, ref Vector2 b, Rect rect)
        {
            const int INSIDE = 0;
            const int LEFT = 1;
            const int RIGHT = 2;
            const int BOTTOM = 4;
            const int TOP = 8;

            float xmin = rect.xMin;
            float xmax = rect.xMax;
            float ymin = rect.yMin;
            float ymax = rect.yMax;

            int OutCode(Vector2 p)
            {
                int code = INSIDE;
                if (p.x < xmin) code |= LEFT;
                else if (p.x > xmax) code |= RIGHT;
                if (p.y < ymin) code |= BOTTOM;
                else if (p.y > ymax) code |= TOP;
                return code;
            }

            int c0 = OutCode(a);
            int c1 = OutCode(b);

            for (int iter = 0; iter < 8; iter++)
            {
                if ((c0 | c1) == 0)
                    return true;
                if ((c0 & c1) != 0)
                    return false;

                int cOut = c0 != 0 ? c0 : c1;
                float x = 0f;
                float y = 0f;
                float dx = b.x - a.x;
                float dy = b.y - a.y;

                if ((cOut & TOP) != 0)
                {
                    if (Mathf.Abs(dy) < 1e-5f) return false;
                    x = a.x + dx * (ymax - a.y) / dy;
                    y = ymax;
                }
                else if ((cOut & BOTTOM) != 0)
                {
                    if (Mathf.Abs(dy) < 1e-5f) return false;
                    x = a.x + dx * (ymin - a.y) / dy;
                    y = ymin;
                }
                else if ((cOut & RIGHT) != 0)
                {
                    if (Mathf.Abs(dx) < 1e-5f) return false;
                    y = a.y + dy * (xmax - a.x) / dx;
                    x = xmax;
                }
                else
                {
                    if (Mathf.Abs(dx) < 1e-5f) return false;
                    y = a.y + dy * (xmin - a.x) / dx;
                    x = xmin;
                }

                if (cOut == c0)
                {
                    a = new Vector2(x, y);
                    c0 = OutCode(a);
                }
                else
                {
                    b = new Vector2(x, y);
                    c1 = OutCode(b);
                }
            }

            return false;
        }

        private static Texture2D SliceAlphaTexture(byte[] atlasRaw, int srcX, int srcUnityY, int w, int h)
        {
            var pixels = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32>(w * h);
            int dst = 0;
            for (int y = 0; y < h; y++)
            {
                int rowBase = (srcUnityY + y) * HqAtlasW + srcX;
                for (int x = 0; x < w; x++)
                    pixels[dst++] = new Color32(255, 255, 255, atlasRaw[rowBase + x]);
            }

            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(pixels);
            tex.Apply();
            tex.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(tex);
            return tex;
        }

        private static Texture2D[] EnsureMapIconTextures()
        {
            if (_mapIconTextures != null)
                return _mapIconTextures;
            if (_mapIconAtlasLoadAttempted)
                return null;
            _mapIconAtlasLoadAttempted = true;

            try
            {
                using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("EasyRed2HumanAI.MapIconsAtlas.bin"))
                {
                    if (res == null)
                        return null;

                    int total = HqAtlasW * HqAtlasH;
                    byte[] raw = new byte[total];
                    using (var df = new DeflateStream(res, CompressionMode.Decompress))
                    {
                        int offset = 0;
                        while (offset < total)
                        {
                            int n = df.Read(raw, offset, total - offset);
                            if (n <= 0) break;
                            offset += n;
                        }
                        if (offset < total)
                            return null;
                    }

                    var textures = new Texture2D[6];
                    // Top 4x4 grid (row 0 = top-down, converted to Unity bottom-up Y)
                    textures[TexIdxArrowSolid] = SliceAlphaTexture(raw, 0 * HqAtlasIconSize, HqAtlasH - 1 * HqAtlasIconSize, HqAtlasIconSize, HqAtlasIconSize);
                    textures[TexIdxArrowDotted] = SliceAlphaTexture(raw, 1 * HqAtlasIconSize, HqAtlasH - 1 * HqAtlasIconSize, HqAtlasIconSize, HqAtlasIconSize);
                    textures[TexIdxGarrison] = SliceAlphaTexture(raw, 0 * HqAtlasIconSize, HqAtlasH - 2 * HqAtlasIconSize, HqAtlasIconSize, HqAtlasIconSize);
                    textures[TexIdxInfantryBox] = SliceAlphaTexture(raw, 1 * HqAtlasIconSize, HqAtlasH - 2 * HqAtlasIconSize, HqAtlasIconSize, HqAtlasIconSize);
                    textures[TexIdxBuilding] = SliceAlphaTexture(raw, 2 * HqAtlasIconSize, HqAtlasH - 2 * HqAtlasIconSize, HqAtlasIconSize, HqAtlasIconSize);
                    textures[TexIdxAnvilArch] = SliceAlphaTexture(raw, 3 * HqAtlasIconSize, HqAtlasH - 2 * HqAtlasIconSize, HqAtlasIconSize, HqAtlasIconSize);
                    _mapIconTextures = textures;
                }
            }
            catch (Exception ex)
            {
                _mapIconTextures = null;
                AiCore.ReportPatchException("HqMapAtlasInit", ex);
            }
            return _mapIconTextures;
        }

        private static void DrawMapAtlasSprite(
            Texture2D[] iconTexs,
            Vector2 centerLocal,
            float sizePx,
            float angleDeg,
            int texIdx,
            Color tint)
        {
            if (iconTexs == null || (uint)texIdx >= (uint)iconTexs.Length)
                return;
            Texture2D tex = iconTexs[texIdx];
            if (tex == null)
                return;

            Rect r = new Rect(centerLocal.x - sizePx * 0.5f, centerLocal.y - sizePx * 0.5f, sizePx, sizePx);
            Matrix4x4 prevMatrix = GUI.matrix;
            Color prevCol = GUI.color;
            try
            {
                if (Mathf.Abs(angleDeg) > 0.2f)
                    GUIUtility.RotateAroundPivot(angleDeg, centerLocal);

                // Subtle parchment/cream halo underneath so dark grease-pencil ink remains clear over map contour shading
                GUI.color = new Color(HqColHalo.r, HqColHalo.g, HqColHalo.b, HqColHalo.a * tint.a * 0.72f);
                GUI.DrawTexture(new Rect(r.x + 1.0f, r.y + 1.0f, r.width, r.height), tex);

                GUI.color = tint;
                GUI.DrawTexture(r, tex);
            }
            finally
            {
                GUI.matrix = prevMatrix;
                GUI.color = prevCol;
            }
        }

        private static void DrawClippedGreaseLine(
            Vector2 localA,
            Vector2 localB,
            Rect localBounds,
            float width,
            Color color,
            bool dashed)
        {
            Vector2 p0 = localA;
            Vector2 p1 = localB;
            if (!ClipSegmentToRect(ref p0, ref p1, localBounds))
                return;

            Vector2 d = p1 - p0;
            float totalLen = d.magnitude;
            if (totalLen < 2.0f)
                return;

            Color haloCol = new Color(HqColHalo.r, HqColHalo.g, HqColHalo.b, HqColHalo.a * color.a);
            if (!dashed || totalLen <= 14.0f)
            {
                DrawScreenLine(p0, p1, width + 1.8f, haloCol);
                DrawScreenLine(p0, p1, width, color);
                return;
            }

            Vector2 dir = d / totalLen;
            const float dashLen = 11.0f;
            const float gapLen = 6.5f;
            float dist = 0f;
            while (dist < totalLen)
            {
                float segEnd = Mathf.Min(dist + dashLen, totalLen);
                Vector2 s0 = p0 + dir * dist;
                Vector2 s1 = p0 + dir * segEnd;
                if ((s1 - s0).sqrMagnitude >= 4.0f)
                {
                    DrawScreenLine(s0, s1, width + 1.6f, haloCol);
                    DrawScreenLine(s0, s1, width, color);
                }
                dist += dashLen + gapLen;
            }
        }

        private static void DrawMapArrowHead(Vector2 tip, Vector2 dir, Rect localBounds, float width, float headLen, Color color)
        {
            Vector2 back = -dir * headLen;
            Vector2 perp = new Vector2(-dir.y, dir.x) * (headLen * 0.52f);
            Vector2 wingA = tip + back + perp;
            Vector2 wingB = tip + back - perp;
            Color haloCol = new Color(HqColHalo.r, HqColHalo.g, HqColHalo.b, HqColHalo.a * color.a);

            Vector2 hA0 = tip; Vector2 hA1 = wingA;
            if (ClipSegmentToRect(ref hA0, ref hA1, localBounds))
            {
                DrawScreenLine(hA0, hA1, width + 1.7f, haloCol);
                DrawScreenLine(hA0, hA1, width + 0.2f, color);
            }

            Vector2 hB0 = tip; Vector2 hB1 = wingB;
            if (ClipSegmentToRect(ref hB0, ref hB1, localBounds))
            {
                DrawScreenLine(hB0, hB1, width + 1.7f, haloCol);
                DrawScreenLine(hB0, hB1, width + 0.2f, color);
            }
        }

        private static void DrawMapRouteGraphic(
            Vector2 localFrom,
            Vector2 localTo,
            Rect localBounds,
            float width,
            HqMapNetRoleCode role,
            Color roleCol,
            Texture2D[] iconTexs,
            float arrowSpriteSize)
        {
            Vector2 cp0 = localFrom;
            Vector2 cp1 = localTo;
            if (!ClipSegmentToRect(ref cp0, ref cp1, localBounds))
                return;

            Vector2 cDelta = cp1 - cp0;
            float cLen = cDelta.magnitude;
            if (cLen < 6.0f)
                return;

            bool isDashed = role == HqMapNetRoleCode.Withdraw || role == HqMapNetRoleCode.Anvil;
            bool tipInside = localBounds.Contains(localTo);

            // Very short on-screen stubs inside bounds can use the crisp unstretched atlas glyph when available.
            if (iconTexs != null && tipInside && cLen < 24.0f)
            {
                Vector2 mid = (cp0 + cp1) * 0.5f;
                float ang = Mathf.Atan2(cDelta.y, cDelta.x) * Mathf.Rad2Deg;
                float spriteSz = Mathf.Clamp(Mathf.Min(cLen + 4f, arrowSpriteSize), 15f, 24f);
                DrawMapAtlasSprite(iconTexs, mid, spriteSz, ang, isDashed ? TexIdxArrowDotted : TexIdxArrowSolid, roleCol);
                return;
            }

            Vector2 cDir = cDelta / cLen;
            Vector2 tipDir = cDir;

            if (role == HqMapNetRoleCode.Flank && cLen >= 28.0f)
            {
                // Draw a subtle modular 3-segment curved arc cleanly clipped within localBounds.
                Vector2 center = localBounds.center;
                Vector2 midPt = (cp0 + cp1) * 0.5f;
                Vector2 perp = new Vector2(-cDir.y, cDir.x);
                if (Vector2.Dot(perp, midPt - center) < 0f)
                    perp = -perp;

                float bow = Mathf.Clamp(cLen * 0.14f, 6.0f, 18.0f);
                Vector2 ctrl = new Vector2(
                    Mathf.Clamp(midPt.x + perp.x * bow, localBounds.xMin + 3f, localBounds.xMax - 3f),
                    Mathf.Clamp(midPt.y + perp.y * bow, localBounds.yMin + 3f, localBounds.yMax - 3f));

                Vector2 prev = cp0;
                for (int seg = 1; seg <= 3; seg++)
                {
                    float t = seg / 3.0f;
                    float omt = 1.0f - t;
                    Vector2 pt = (omt * omt) * cp0 + (2.0f * omt * t) * ctrl + (t * t) * cp1;
                    DrawClippedGreaseLine(prev, pt, localBounds, width, roleCol, dashed: false);
                    if (seg == 3)
                    {
                        Vector2 lastSeg = pt - prev;
                        if (lastSeg.sqrMagnitude > 4.0f)
                            tipDir = lastSeg.normalized;
                    }
                    prev = pt;
                }
            }
            else
            {
                DrawClippedGreaseLine(cp0, cp1, localBounds, width, roleCol, dashed: isDashed);
            }

            if (tipInside && cLen >= 10.0f)
            {
                float headLen = Mathf.Clamp(cLen * 0.22f, 7.5f, 13.0f);
                DrawMapArrowHead(cp1, tipDir, localBounds, width, headLen, roleCol);
            }
        }

        private static RectTransform ResolveMinimapViewportRectTransform(MiniMapGUI mm)
        {
            if (mm == null)
                return null;
            if (AiCore.IsUnityAlive(mm.mapViewportForRectZoom))
                return mm.mapViewportForRectZoom;
            if (!AiCore.IsUnityAlive(mm.miniMap))
                return null;

            if (mm.miniMap.Pointer == _hqMapViewportCheckedMiniPtr && AiCore.IsUnityAlive(_hqMapViewportRect))
                return _hqMapViewportRect;

            _hqMapViewportCheckedMiniPtr = mm.miniMap.Pointer;
            _hqMapViewportRect = null;

            Transform cur = mm.miniMap.parent;
            RectTransform fallbackParent = cur != null ? cur.TryCast<RectTransform>() : null;
            for (int depth = 0; depth < 4 && AiCore.IsUnityAlive(cur); depth++)
            {
                if (cur.GetComponent(Il2CppType.Of<UnityEngine.UI.Mask>()) != null ||
                    cur.GetComponent(Il2CppType.Of<UnityEngine.UI.RectMask2D>()) != null)
                {
                    _hqMapViewportRect = cur.TryCast<RectTransform>();
                    break;
                }
                cur = cur.parent;
            }

            if (_hqMapViewportRect == null)
                _hqMapViewportRect = fallbackParent != null ? fallbackParent : mm.miniMap;

            return _hqMapViewportRect;
        }

        private static void DrawMapBadge(Vector2 centerLocal, Rect localBounds, string text, Color textColor, float pillW = 54f)
        {
            if (string.IsNullOrEmpty(text) || !localBounds.Contains(centerLocal))
                return;

            float w = Mathf.Clamp(Mathf.Max(pillW, text.Length * 6.3f + 10f), 42f, Mathf.Max(46f, localBounds.width - 8f));
            float x = Mathf.Clamp(centerLocal.x - w * 0.5f, localBounds.xMin + 2f, localBounds.xMax - w - 2f);
            float y = Mathf.Clamp(centerLocal.y, localBounds.yMin + 2f, localBounds.yMax - 18f);
            Rect pill = new Rect(x, y, w, 15f);
            GUI.color = new Color(0.95f, 0.92f, 0.84f, 0.88f);
            GUI.DrawTexture(pill, Texture2D.whiteTexture);
            GUI.color = new Color(textColor.r, textColor.g, textColor.b, 0.82f);
            GUI.Box(pill, "");
            GUI.color = textColor;
            GUI.Label(new Rect(x - 2f, y - 2f, w + 4f, 19f), text);
        }

        internal static void DrawRadioMapHqOverlay(float virtualW, float virtualH)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableRadioMapHqOverlay.Value ||
                    !MiniMapGUI.MiniMapOpened)
                {
                    return;
                }

                MiniMapGUI mm = MiniMapGUI.Instance;
                if (!AiCore.IsUnityAlive(mm) || MiniMapGUI.ShowingPlayerList())
                    return;

                Soldier lpSol = Soldier.CurrentControlledSoldierOrNull();
                Squad lpSq = (lpSol != null && lpSol.IsAlive) ? lpSol.joinedSquad : null;
                bool isSpectator = lpSq == null || lpSq.Pointer == IntPtr.Zero;

                if (!isSpectator && !HasLiveRadioOrRelayLink(lpSq))
                {
                    float noSigW = Mathf.Min(virtualW - 36f, 470f);
                    Rect noSigRect = new Rect(18f, 18f, noSigW, 36f);
                    GUI.color = new Color(0.03f, 0.04f, 0.055f, 0.90f);
                    GUI.DrawTexture(noSigRect, Texture2D.whiteTexture);
                    GUI.color = new Color(0.05f, 0.05f, 0.06f, 0.92f);
                    GUI.Box(noSigRect, "");
                    GUI.color = new Color(1.0f, 0.45f, 0.40f, 1.0f);
                    GUI.Label(new Rect(28f, 25f, noSigW - 20f, 22f), "HQ RADIO NET: NO SIGNAL — Radioman down / out of range");
                    GUI.color = Color.white;
                    return;
                }

                int sideIdx = 0;
                if (!isSpectator)
                {
                    string lpFac = (AiCore.TryGetSquadSnapshot(lpSq.Pointer, out AiCore.SquadSnapshot lpSqSnap) && !string.IsNullOrEmpty(lpSqSnap.Faction))
                        ? lpSqSnap.Faction
                        : AiCore.GetCachedFaction(AiCore.GetOrCreateSoldierHandles(lpSol), Time.time);
                    if (!string.IsNullOrEmpty(lpFac))
                        sideIdx = EmergentRuntimeBridge.ResolveSideIndex(lpFac);
                }
                else if (!_hqNetSide0.HasData && _hqNetSide1.HasData)
                {
                    sideIdx = 1;
                }

                ref HqMapNetSnapshot snap = ref (sideIdx == 0 ? ref _hqNetSide0 : ref _hqNetSide1);
                if (!snap.HasData && sideIdx == 0 && _hqNetSide1.HasData)
                    snap = ref _hqNetSide1;

                float mapZoom = AiCore.IsUnityAlive(mm.miniMap) ? Mathf.Max(1f, mm.miniMap.localScale.x) : 1f;
                bool isZoomedIn = mapZoom >= HqMapZoomInScaleThreshold;

                float uiScale = virtualW > 1f ? (Screen.width / virtualW) : 1f;
                float uNow = AiCore.FastUnscaledTime;
                string callsign = !isSpectator ? (AiCore.FormatSquadPhoneticCallsign(lpSq) ?? "Squad") : "Spectator";
                AiCore.BattleTheaterSnapshot theater = AiCore.GetBattleTheaterSnapshot();

                if (uNow >= _hqCardLastBuildTime + 0.5f ||
                    _hqCardLastSide != sideIdx ||
                    _hqCardLastLever != snap.ActiveLever ||
                    _hqCardLastSquadCount != snap.SquadCount ||
                    _hqCardLastSpectator != isSpectator ||
                    _hqCardLastZoomedIn != isZoomedIn ||
                    _hqCardLastAtmo != theater.Atmosphere ||
                    !string.Equals(_hqCardLastCallsign, callsign, StringComparison.Ordinal))
                {
                    _hqCardLastBuildTime = uNow;
                    _hqCardLastSide = sideIdx;
                    _hqCardLastLever = snap.ActiveLever;
                    _hqCardLastSquadCount = snap.SquadCount;
                    _hqCardLastSpectator = isSpectator;
                    _hqCardLastZoomedIn = isZoomedIn;
                    _hqCardLastAtmo = theater.Atmosphere;
                    _hqCardLastCallsign = callsign;

                    string signalTag = isSpectator ? "SPECTATOR NET" : $"LINKED ({callsign})";
                    string viewTag = isZoomedIn ? "SQUAD VIEW" : "CMD VIEW (Zoom in)";
                    _hqCardCache[0] = $"HQ RADIO NET  •  {signalTag}  •  {GetHqAtmosphereShortName(theater.Atmosphere)}";
                    _hqCardCache[1] = $"Tier-3 Directive: {DescribeTier3LeverForRadio(snap.ActiveLever)}";
                    _hqCardCache[2] = $"{viewTag} ({snap.SquadCount})  |  Navy=Push  Ochre=Anvil  Crim=Flank  Slate=Garr  Olive=Bldg";
                }

                float cardW = Mathf.Min(virtualW - 36f, 560f);
                Rect cardRect = new Rect(18f, 18f, cardW, 74f);
                GUI.color = new Color(0.03f, 0.04f, 0.06f, 0.90f);
                GUI.DrawTexture(cardRect, Texture2D.whiteTexture);
                GUI.color = new Color(0.03f, 0.05f, 0.07f, 0.92f);
                GUI.Box(cardRect, "");
                GUI.color = new Color(0.98f, 0.88f, 0.42f, 1.0f);
                GUI.Label(new Rect(28f, 23f, cardW - 20f, 20f), _hqCardCache[0]);
                GUI.color = new Color(0.55f, 0.94f, 1.0f, 1.0f);
                GUI.Label(new Rect(28f, 43f, cardW - 20f, 20f), _hqCardCache[1]);
                GUI.color = new Color(0.84f, 0.88f, 0.92f, 1.0f);
                GUI.Label(new Rect(28f, 63f, cardW - 20f, 20f), _hqCardCache[2]);

                if (!snap.HasData || snap.SquadCount <= 0 || snap.Squads == null || !AiCore.IsUnityAlive(mm.unitsContainer))
                {
                    GUI.color = Color.white;
                    return;
                }

                if (mm.Pointer != _hqMapCanvasCheckedPtr)
                {
                    _hqMapCanvasCheckedPtr = mm.Pointer;
                    Canvas c = mm.GetComponentInParent(Il2CppType.Of<Canvas>())?.TryCast<Canvas>();
                    _hqMapCanvasCam = (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay) ? c.worldCamera : null;
                }

                Rect clipRect = new Rect(0f, 0f, virtualW, virtualH);
                RectTransform viewportRt = ResolveMinimapViewportRectTransform(mm);
                if (AiCore.IsUnityAlive(viewportRt))
                {
                    if (_hqMapCorners == null || _hqMapCorners.Length < 4)
                        _hqMapCorners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                    viewportRt.GetWorldCorners(_hqMapCorners);
                    float invS = uiScale > 0.001f ? (1f / uiScale) : 1f;
                    Vector2 s0 = RectTransformUtility.WorldToScreenPoint(_hqMapCanvasCam, _hqMapCorners[0]);
                    Vector2 s2 = RectTransformUtility.WorldToScreenPoint(_hqMapCanvasCam, _hqMapCorners[2]);
                    float gx0 = s0.x * invS;
                    float gy0 = (Screen.height - s2.y) * invS;
                    float gx1 = s2.x * invS;
                    float gy1 = (Screen.height - s0.y) * invS;
                    float minX = Mathf.Max(0f, Mathf.Min(gx0, gx1) + 4f);
                    float maxX = Mathf.Min(virtualW, Mathf.Max(gx0, gx1) - 4f);
                    float minY = Mathf.Max(0f, Mathf.Min(gy0, gy1) + 4f);
                    float maxY = Mathf.Min(virtualH, Mathf.Max(gy0, gy1) - 4f);
                    if ((maxX - minX) >= 40f && (maxY - minY) >= 40f)
                        clipRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
                }

                Texture2D[] iconTexs = EnsureMapIconTextures();
                Rect localBounds = new Rect(0f, 0f, clipRect.width, clipRect.height);
                Vector2 clipOrigin = new Vector2(clipRect.x, clipRect.y);

                Matrix4x4 outerMatrix = GUI.matrix;
                Color outerColor = GUI.color;
                GUI.BeginClip(clipRect);
                try
                {
                    GUIStyle lbl = GUI.skin != null ? GUI.skin.label : null;
                    int oldSize = 0;
                    TextAnchor oldAlign = TextAnchor.UpperLeft;
                    FontStyle oldStyle = FontStyle.Normal;
                    bool oldWrap = true;
                    if (lbl != null)
                    {
                        oldSize = lbl.fontSize;
                        oldAlign = lbl.alignment;
                        oldStyle = lbl.fontStyle;
                        oldWrap = lbl.wordWrap;
                        lbl.fontSize = 10;
                        lbl.alignment = TextAnchor.MiddleCenter;
                        lbl.fontStyle = FontStyle.Bold;
                        lbl.wordWrap = false;
                    }

                    if (!isZoomedIn)
                    {
                        int clusterCount = BuildMacroCommanderClusters(snap.Squads, snap.SquadCount, _hqMacroClusters);
                        for (int i = 0; i < clusterCount; i++)
                        {
                            ref readonly HqMacroCluster mc = ref _hqMacroClusters[i];
                            if (!TryProjectWorldPosToMinimapGui(mm, new Vector3(mc.AvgX, 0f, mc.AvgZ), uiScale, out Vector2 fromGui))
                                continue;

                            Vector2 localFrom = fromGui - clipOrigin;
                            Color roleCol = GetHqRoleColor(mc.Role);
                            float dx = mc.AvgTargetX - mc.AvgX;
                            float dz = mc.AvgTargetZ - mc.AvgZ;
                            Vector2 toGui = default;
                            bool hasRoute = (dx * dx + dz * dz) >= 100f &&
                                TryProjectWorldPosToMinimapGui(mm, new Vector3(mc.AvgTargetX, 0f, mc.AvgTargetZ), uiScale, out toGui);

                            if (hasRoute)
                            {
                                Vector2 localTo = toGui - clipOrigin;
                                DrawMapRouteGraphic(localFrom, localTo, localBounds, mc.MemberCount >= 2 ? 2.6f : 2.1f, mc.Role, roleCol, iconTexs, 24f);
                            }

                            if (localBounds.Contains(localFrom))
                            {
                                if (iconTexs != null)
                                {
                                    float faceAng = 0f;
                                    if (hasRoute)
                                    {
                                        Vector2 d = toGui - fromGui;
                                        if (d.sqrMagnitude > 4f)
                                            faceAng = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg + 90f;
                                    }

                                    if (mc.Role == HqMapNetRoleCode.Garrison)
                                        DrawMapAtlasSprite(iconTexs, localFrom, 22f, faceAng, TexIdxGarrison, roleCol);
                                    else if (mc.Role == HqMapNetRoleCode.Building)
                                        DrawMapAtlasSprite(iconTexs, localFrom, 22f, 0f, TexIdxBuilding, roleCol);
                                    else if (mc.Role == HqMapNetRoleCode.Anvil)
                                        DrawMapAtlasSprite(iconTexs, localFrom, 20f, faceAng, TexIdxAnvilArch, roleCol);
                                    else
                                        DrawMapAtlasSprite(iconTexs, localFrom, 18f, 0f, TexIdxInfantryBox, roleCol);
                                }

                                string roleWord = GetHqRoleBadge(mc.Role);
                                string badge = mc.MemberCount >= 2
                                    ? $"{mc.MemberCount}x {roleWord}"
                                    : roleWord;
                                DrawMapBadge(new Vector2(localFrom.x, localFrom.y + 11f), localBounds, badge, roleCol, mc.MemberCount >= 2 ? 58f : 48f);
                            }
                        }
                    }
                    else
                    {
                        int drawCount = Math.Min(snap.SquadCount, snap.Squads.Length);
                        for (int i = 0; i < drawCount; i++)
                        {
                            ref readonly HqMapNetSquadEntry e = ref snap.Squads[i];
                            if (!TryProjectWorldPosToMinimapGui(mm, new Vector3(e.X, 0f, e.Z), uiScale, out Vector2 fromGui))
                                continue;

                            Vector2 localFrom = fromGui - clipOrigin;
                            Color roleCol = GetHqRoleColor(e.Role);
                            float dx = e.TargetX - e.X;
                            float dz = e.TargetZ - e.Z;
                            Vector2 toGui = default;
                            bool hasRoute = (dx * dx + dz * dz) >= 100f &&
                                TryProjectWorldPosToMinimapGui(mm, new Vector3(e.TargetX, 0f, e.TargetZ), uiScale, out toGui);

                            if (hasRoute)
                            {
                                Vector2 localTo = toGui - clipOrigin;
                                DrawMapRouteGraphic(localFrom, localTo, localBounds, 2.0f, e.Role, roleCol, iconTexs, 21f);
                            }

                            if (localBounds.Contains(localFrom))
                            {
                                if (iconTexs != null)
                                {
                                    float faceAng = 0f;
                                    if (hasRoute)
                                    {
                                        Vector2 d = toGui - fromGui;
                                        if (d.sqrMagnitude > 4f)
                                            faceAng = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg + 90f;
                                    }

                                    if (e.Role == HqMapNetRoleCode.Garrison)
                                        DrawMapAtlasSprite(iconTexs, localFrom, 20f, faceAng, TexIdxGarrison, roleCol);
                                    else if (e.Role == HqMapNetRoleCode.Building)
                                        DrawMapAtlasSprite(iconTexs, localFrom, 20f, 0f, TexIdxBuilding, roleCol);
                                    else if (e.Role == HqMapNetRoleCode.Anvil)
                                        DrawMapAtlasSprite(iconTexs, localFrom, 18f, faceAng, TexIdxAnvilArch, roleCol);
                                    else
                                        DrawMapAtlasSprite(iconTexs, localFrom, 16f, 0f, TexIdxInfantryBox, roleCol);
                                }

                                string roleWord = GetHqRoleBadge(e.Role);
                                string badge = !string.IsNullOrEmpty(e.Callsign)
                                    ? $"{e.Callsign}:{roleWord}"
                                    : roleWord;
                                DrawMapBadge(new Vector2(localFrom.x, localFrom.y + 10f), localBounds, badge, roleCol, badge.Length > 7 ? 74f : 52f);
                            }
                        }
                    }

                    if (lbl != null)
                    {
                        lbl.fontSize = oldSize;
                        lbl.alignment = oldAlign;
                        lbl.fontStyle = oldStyle;
                        lbl.wordWrap = oldWrap;
                    }
                }
                finally
                {
                    GUI.EndClip();
                    GUI.matrix = outerMatrix;
                    GUI.color = outerColor;
                }

                GUI.color = Color.white;
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("HqMapOverlay", ex);
            }
        }
    }
}
