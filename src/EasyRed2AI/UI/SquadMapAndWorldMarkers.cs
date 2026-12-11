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
        internal const int HqMapNetMaxZones = 4;
        internal const int HqMapNetMaxContacts = 3;

        internal enum HqMapNetRoleCode : byte
        {
            Advance = 0,
            Anvil = 1,
            Flank = 2,
            Garrison = 3,
            Building = 4,
            Withdraw = 5
        }

        internal enum HqMapZoneKind : byte
        {
            DangerHotspot = 0,
            ArtilleryBarrage = 1,
            SmokeScreen = 2
        }

        internal struct HqMapZoneEntry
        {
            public HqMapZoneKind Kind;
            public float X;
            public float Z;
            public float Radius;
        }

        internal struct HqMapContactEntry
        {
            public float X;
            public float Z;
        }

        internal struct HqMapNetSquadEntry
        {
            public string Callsign;
            public HqMapNetRoleCode Role;
            public float X;
            public float Z;
            public float TargetX;
            public float TargetZ;
            public bool IsPinned;
        }

        internal struct HqMapNetSnapshot
        {
            public bool HasData;
            public int SideIdx;
            public EmergentEngine.Tier3NetLever ActiveLever;
            public float UpdatedAt;
            public int SquadCount;
            public HqMapNetSquadEntry[] Squads;
            public bool HasFrontLine;
            public float FrontX0;
            public float FrontZ0;
            public float FrontX1;
            public float FrontZ1;
            public float FrontDirX;
            public float FrontDirZ;
            public bool HasDefLine;
            public float DefX0;
            public float DefZ0;
            public float DefX1;
            public float DefZ1;
            public float DefDirX;
            public float DefDirZ;
            public bool DefBreached;
            public int ZoneCount;
            public HqMapZoneEntry[] Zones;
            public int ContactCount;
            public HqMapContactEntry[] Contacts;
        }

        private static HqMapNetSnapshot _hqNetSide0;
        private static readonly Vector3[] _hqScratchFriendlyPos = new Vector3[HqMapNetMaxSquads];
        private static readonly Vector3[] _hqScratchEnemyPos = new Vector3[24];
        private static readonly Vector3[] _hqScratchZonePos = new Vector3[8];
        private static readonly float[] _hqScratchZoneRad = new float[8];
        private static readonly Vector3[] _hqScratchContactPos = new Vector3[HqMapNetMaxContacts];
        private static HqMapNetSnapshot _hqNetSide1;
        private static readonly StringBuilder _hqNetSb = new StringBuilder(512);
        private static readonly string[] _hqCardCache = new string[4];
        private static Color _hqCardArtyColor = new Color(0.84f, 0.88f, 0.92f, 1.0f);
        private static readonly HashSet<IntPtr> _artyCountedVehPtrs = new HashSet<IntPtr>(8);
        private static float _artyCacheNextTime = -99f;
        private static int _artyCacheSide = -1;
        private static int _artyCacheReadyGuns;
        private static int _artyCacheTotalGuns;
        private static bool _artyCacheBusy;
        private static bool _artyCacheHasHe;
        private static bool _artyCacheHasSmoke;
        private static string _artyCacheLine = string.Empty;
        private static Color _artyCacheColor = Color.white;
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
        private static Vector2 _activeGuiClipOrigin = Vector2.zero;
        private static float _activeGuiScale = 1.0f;
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3> _hqMapCorners;
        private static Texture2D[] _mapIconTextures;
        private static bool _mapIconAtlasLoadAttempted;
        private static byte[] _mapIconAtlasRaw;
        private static int _mapIconSliceCursor;
        private static int _lastMapIconWarmFrame = -1;
        private static Color32[] _reusableSlicePixels;
        private static readonly int[] _hqAtlasIconCols = { 0, 1, 0, 1, 2, 3, 1, 1 };
        private static readonly int[] _hqAtlasIconRows = { 1, 1, 2, 2, 2, 2, 3, 4 };
        private static readonly HqMacroCluster[] _hqMacroClusters = new HqMacroCluster[HqMapNetMaxSquads];
        private static float _hqCardLastBuildTime = -99f;
        private static int _hqCardLastSide = -1;
        private static EmergentEngine.Tier3NetLever _hqCardLastLever = EmergentEngine.Tier3NetLever.None;
        private static int _hqCardLastSquadCount = -1;
        private static bool _hqCardLastSpectator;
        private static bool _hqCardLastZoomedIn;
        private static bool _hqCardLastHasDef;
        private static bool _hqCardLastDefBreached;
        private static PlayerHqMapLinkMode _hqCardLastLinkMode = PlayerHqMapLinkMode.NoSignal;
        private static string _hqCardLastRelayTag = string.Empty;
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
        private static readonly Color HqColFrontLine = new Color(0.68f, 0.11f, 0.14f, 0.90f);
        private static readonly Color HqColDefLine = new Color(0.11f, 0.35f, 0.64f, 0.90f);
        private static readonly Color HqColDefLineBreached = new Color(0.86f, 0.46f, 0.08f, 0.94f);
        private static readonly Color HqColDangerZone = new Color(0.76f, 0.22f, 0.10f, 0.72f);
        private static readonly Color HqColArtyZone = new Color(0.78f, 0.08f, 0.10f, 0.82f);
        private static readonly Color HqColSmokeZone = new Color(0.26f, 0.34f, 0.42f, 0.70f);
        private static readonly Color HqColContactQ = new Color(0.66f, 0.40f, 0.05f, 0.95f);
        private static readonly Color HqColPinnedAlert = new Color(0.84f, 0.11f, 0.09f, 0.98f);

        private const int HqAtlasW = 512;
        private const int HqAtlasH = 768;
        private const int HqAtlasIconSize = 128;
        private const int TexIdxArrowSolid = 0;
        private const int TexIdxArrowDotted = 1;
        private const int TexIdxGarrison = 2;
        private const int TexIdxInfantryBox = 3;
        private const int TexIdxBuilding = 4;
        private const int TexIdxAnvilArch = 5;
        private const int TexIdxDangerHatched = 6;
        private const int TexIdxDashedCircle = 7;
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
            public bool HasPinned;
        }

        internal static void ClearHqMapNetCache()
        {
            _hqNetSide0.HasData = false;
            _hqNetSide0.SquadCount = 0;
            _hqNetSide0.HasFrontLine = false;
            _hqNetSide0.HasDefLine = false;
            _hqNetSide0.DefBreached = false;
            _hqNetSide0.ZoneCount = 0;
            _hqNetSide0.ContactCount = 0;
            _hqNetSide1.HasData = false;
            _hqNetSide1.SquadCount = 0;
            _hqNetSide1.HasFrontLine = false;
            _hqNetSide1.HasDefLine = false;
            _hqNetSide1.DefBreached = false;
            _hqNetSide1.ZoneCount = 0;
            _hqNetSide1.ContactCount = 0;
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
            _activeGuiClipOrigin = Vector2.zero;
            _activeGuiScale = 1.0f;
            _hqCardLastBuildTime = -99f;
            _hqCardLastSide = -1;
            _hqCardLastSquadCount = -1;
            _hqCardLastZoomedIn = false;
            _hqCardLastLinkMode = PlayerHqMapLinkMode.NoSignal;
            _hqCardLastRelayTag = string.Empty;
            _hqCardCache[0] = null;
            _hqCardCache[1] = null;
            _hqCardCache[2] = null;
            _hqCardCache[3] = null;
            _artyCacheNextTime = -99f;
            _artyCacheSide = -1;
            _artyCacheLine = string.Empty;
        }

        private static void EnsureHqSnapshotBuffer(ref HqMapNetSnapshot snap, int sideIdx)
        {
            snap.SideIdx = sideIdx;
            if (snap.Squads == null || snap.Squads.Length < HqMapNetMaxSquads)
                snap.Squads = new HqMapNetSquadEntry[HqMapNetMaxSquads];
            if (snap.Zones == null || snap.Zones.Length < HqMapNetMaxZones)
                snap.Zones = new HqMapZoneEntry[HqMapNetMaxZones];
            if (snap.Contacts == null || snap.Contacts.Length < HqMapNetMaxContacts)
                snap.Contacts = new HqMapContactEntry[HqMapNetMaxContacts];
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
                if (e.IsPinned)
                    _hqNetSb.Append(",1");
            }

            int zCount = snap.Zones != null ? Math.Min(snap.ZoneCount, Math.Min(snap.Zones.Length, HqMapNetMaxZones)) : 0;
            int cCount = snap.Contacts != null ? Math.Min(snap.ContactCount, Math.Min(snap.Contacts.Length, HqMapNetMaxContacts)) : 0;
            if (snap.HasFrontLine || zCount > 0 || cCount > 0 || snap.HasDefLine)
            {
                _hqNetSb.Append('|');
                if (snap.HasFrontLine)
                {
                    _hqNetSb.Append(Mathf.RoundToInt(snap.FrontX0).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.FrontZ0).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.FrontX1).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.FrontZ1).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.FrontDirX * 100f).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.FrontDirZ * 100f).ToString(CultureInfo.InvariantCulture));
                }

                _hqNetSb.Append('|');
                for (int i = 0; i < zCount; i++)
                {
                    ref readonly HqMapZoneEntry z = ref snap.Zones[i];
                    if (i > 0)
                        _hqNetSb.Append(';');
                    _hqNetSb.Append((int)z.Kind).Append(',')
                            .Append(Mathf.RoundToInt(z.X).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(z.Z).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(z.Radius).ToString(CultureInfo.InvariantCulture));
                }

                _hqNetSb.Append('|');
                for (int i = 0; i < cCount; i++)
                {
                    ref readonly HqMapContactEntry ct = ref snap.Contacts[i];
                    if (i > 0)
                        _hqNetSb.Append(';');
                    _hqNetSb.Append(Mathf.RoundToInt(ct.X).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(ct.Z).ToString(CultureInfo.InvariantCulture));
                }

                if (snap.HasDefLine)
                {
                    _hqNetSb.Append('|')
                            .Append(Mathf.RoundToInt(snap.DefX0).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.DefZ0).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.DefX1).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.DefZ1).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.DefDirX * 100f).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(Mathf.RoundToInt(snap.DefDirZ * 100f).ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(snap.DefBreached ? '1' : '0');
                }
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
            snap.Zones = new HqMapZoneEntry[HqMapNetMaxZones];
            snap.Contacts = new HqMapContactEntry[HqMapNetMaxContacts];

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
                        TargetZ = tz,
                        IsPinned = cols.Length >= 7 && cols[6] == "1"
                    };
                }
            }

            if (header.Length > 5 && !string.IsNullOrEmpty(header[5]))
            {
                string[] fc = header[5].Split(',');
                if (fc.Length >= 6 &&
                    float.TryParse(fc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float fx0) &&
                    float.TryParse(fc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float fz0) &&
                    float.TryParse(fc[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float fx1) &&
                    float.TryParse(fc[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float fz1) &&
                    float.TryParse(fc[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx100) &&
                    float.TryParse(fc[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz100))
                {
                    snap.HasFrontLine = true;
                    snap.FrontX0 = fx0;
                    snap.FrontZ0 = fz0;
                    snap.FrontX1 = fx1;
                    snap.FrontZ1 = fz1;
                    snap.FrontDirX = dx100 * 0.01f;
                    snap.FrontDirZ = dz100 * 0.01f;
                }
            }

            if (header.Length > 6 && !string.IsNullOrEmpty(header[6]))
            {
                string[] zRows = header[6].Split(';');
                int zLim = Math.Min(zRows.Length, HqMapNetMaxZones);
                for (int i = 0; i < zLim; i++)
                {
                    string[] zc = zRows[i].Split(',');
                    if (zc.Length < 4 ||
                        !int.TryParse(zc[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kInt) ||
                        !float.TryParse(zc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float zx) ||
                        !float.TryParse(zc[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float zz) ||
                        !float.TryParse(zc[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float zrad))
                    {
                        continue;
                    }

                    snap.Zones[snap.ZoneCount++] = new HqMapZoneEntry
                    {
                        Kind = (kInt >= 0 && kInt <= (int)HqMapZoneKind.SmokeScreen) ? (HqMapZoneKind)(byte)kInt : HqMapZoneKind.DangerHotspot,
                        X = zx,
                        Z = zz,
                        Radius = Mathf.Clamp(zrad, 10f, 65f)
                    };
                }
            }

            if (header.Length > 7 && !string.IsNullOrEmpty(header[7]))
            {
                string[] cRows = header[7].Split(';');
                int cLim = Math.Min(cRows.Length, HqMapNetMaxContacts);
                for (int i = 0; i < cLim; i++)
                {
                    string[] cc = cRows[i].Split(',');
                    if (cc.Length < 2 ||
                        !float.TryParse(cc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float cx) ||
                        !float.TryParse(cc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float cz))
                    {
                        continue;
                    }

                    snap.Contacts[snap.ContactCount++] = new HqMapContactEntry { X = cx, Z = cz };
                }
            }

            if (header.Length > 8 && !string.IsNullOrEmpty(header[8]))
            {
                string[] dc = header[8].Split(',');
                if (dc.Length >= 6 &&
                    float.TryParse(dc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx0) &&
                    float.TryParse(dc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz0) &&
                    float.TryParse(dc[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx1) &&
                    float.TryParse(dc[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz1) &&
                    float.TryParse(dc[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float ddx100) &&
                    float.TryParse(dc[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float ddz100))
                {
                    snap.HasDefLine = true;
                    snap.DefX0 = dx0;
                    snap.DefZ0 = dz0;
                    snap.DefX1 = dx1;
                    snap.DefZ1 = dz1;
                    snap.DefDirX = ddx100 * 0.01f;
                    snap.DefDirZ = ddz100 * 0.01f;
                    snap.DefBreached = dc.Length >= 7 && dc[6] == "1";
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
            target.HasFrontLine = parsed.HasFrontLine;
            target.FrontX0 = parsed.FrontX0;
            target.FrontZ0 = parsed.FrontZ0;
            target.FrontX1 = parsed.FrontX1;
            target.FrontZ1 = parsed.FrontZ1;
            target.FrontDirX = parsed.FrontDirX;
            target.FrontDirZ = parsed.FrontDirZ;
            target.HasDefLine = parsed.HasDefLine;
            target.DefX0 = parsed.DefX0;
            target.DefZ0 = parsed.DefZ0;
            target.DefX1 = parsed.DefX1;
            target.DefZ1 = parsed.DefZ1;
            target.DefDirX = parsed.DefDirX;
            target.DefDirZ = parsed.DefDirZ;
            target.DefBreached = parsed.DefBreached;
            target.ZoneCount = parsed.ZoneCount;
            if (parsed.Zones != null)
            {
                for (int i = 0; i < parsed.ZoneCount; i++)
                    target.Zones[i] = parsed.Zones[i];
            }
            target.ContactCount = parsed.ContactCount;
            if (parsed.Contacts != null)
            {
                for (int i = 0; i < parsed.ContactCount; i++)
                    target.Contacts[i] = parsed.Contacts[i];
            }
            return true;
        }

        private static bool HasZoneNear(ref HqMapNetSnapshot snap, float x, float z, float minDistSq)
        {
            for (int i = 0; i < snap.ZoneCount; i++)
            {
                float dx = snap.Zones[i].X - x;
                float dz = snap.Zones[i].Z - z;
                if (dx * dx + dz * dz <= minDistSq)
                    return true;
            }
            return false;
        }

        private static void PopulateLocalSideHqSnapshot(ref HqMapNetSnapshot snap, int sideIdx, float now)
        {
            EnsureHqSnapshotBuffer(ref snap, sideIdx);
            snap.HasData = true;
            snap.ActiveLever = EmergentRuntimeBridge.GetActiveTier3LeverForSide(sideIdx);
            snap.UpdatedAt = now;
            snap.SquadCount = 0;
            snap.HasFrontLine = false;
            snap.HasDefLine = false;
            snap.DefBreached = false;
            snap.ZoneCount = 0;
            snap.ContactCount = 0;

            AiCore.EnsureWorldSnapshot();
            int sqTotal = AiCore.WorldSquadCount;
            var worldSquads = AiCore.WorldSquads;
            var worldSoldiers = AiCore.WorldSoldiers;
            int enemyPtCount = 0;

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
                if (!ShouldIncludeSquadInHqMapSnapshot(
                        VisionConfig.EnableRadiomanIntelNet.Value,
                        IsNoRadiomanMissionFallbackActiveForFaction(sqSnap.Faction),
                        sqSnap.IsPlayerInSquad,
                        sqSnap.HasRadioOrRelay))
                {
                    continue;
                }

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
                else if (hasBoard &&
                         b.HasPersistentFlankCorridor &&
                         now < b.FlankCorridorExpireTime &&
                         b.NetDirective != SquadNetDirective.Regroup_SectorWithdrawal)
                {
                    role = HqMapNetRoleCode.Flank;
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
                         b.HasPersistentFlankCorridor &&
                         now < b.FlankCorridorExpireTime &&
                         b.NetDirective != SquadNetDirective.Regroup_SectorWithdrawal &&
                         (b.FlankCorridorTargetPos.x * b.FlankCorridorTargetPos.x + b.FlankCorridorTargetPos.z * b.FlankCorridorTargetPos.z) > 1f)
                {
                    candTgt = b.FlankCorridorTargetPos;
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

                float suppSum = 0f;
                int suppN = 0;
                int uStart = Math.Max(0, sqSnap.UnitStartIndex);
                int uEnd = Math.Min(AiCore.WorldSoldierCount, uStart + sqSnap.UnitCount);
                for (int u = uStart; u < uEnd; u++)
                {
                    ref AiCore.SoldierSnapshot uSnap = ref worldSoldiers[u];
                    if (uSnap.IsInjured || !AiCore.IsUnityAlive(uSnap.Ref))
                        continue;
                    suppSum += AiCore.GetSuppressionFast(uSnap.Ref);
                    suppN++;
                }
                float avgSupp = suppN > 0 ? (suppSum / suppN) : 0f;
                bool isPinned = EvaluateSquadPinnedAlert(
                    avgSupp,
                    hasBoard ? b.DecayedRecentDeaths : 0f,
                    hasBoard && now < b.LeaderShockUntil,
                    hasBoard && b.WasHoldingForFriendlyBarrage);

                string cs = CleanHqCallsign(AiCore.FormatSquadPhoneticCallsign(sqSnap.Ref));
                int sqIdx = snap.SquadCount++;
                snap.Squads[sqIdx] = new HqMapNetSquadEntry
                {
                    Callsign = cs,
                    Role = role,
                    X = sqSnap.RefPos.x,
                    Z = sqSnap.RefPos.z,
                    TargetX = tgt.x,
                    TargetZ = tgt.z,
                    IsPinned = isPinned
                };
                _hqScratchFriendlyPos[sqIdx] = new Vector3(sqSnap.RefPos.x, 0f, sqSnap.RefPos.z);

                if (hasBoard &&
                    b.HasActiveThreat &&
                    now - b.LastKnownThreatTime <= 25f &&
                    enemyPtCount < _hqScratchEnemyPos.Length &&
                    (b.LastKnownThreatPos.x * b.LastKnownThreatPos.x + b.LastKnownThreatPos.z * b.LastKnownThreatPos.z) > 1f)
                {
                    _hqScratchEnemyPos[enemyPtCount++] = new Vector3(b.LastKnownThreatPos.x, 0f, b.LastKnownThreatPos.z);
                }
            }

            // 1. Active Artillery & Shelling Pockets (Crosshatched danger circles)
            for (int i = 0; i < _friendlyArtilleryZoneCount && snap.ZoneCount < HqMapNetMaxZones; i++)
            {
                ref ActiveBarragePocket az = ref _friendlyArtilleryZones[i];
                if (now >= az.ExpireTime || (!string.IsNullOrEmpty(az.Faction) && EmergentRuntimeBridge.ResolveSideIndex(az.Faction) != sideIdx))
                    continue;
                if (!HasZoneNear(ref snap, az.Position.x, az.Position.z, 28f * 28f))
                {
                    snap.Zones[snap.ZoneCount++] = new HqMapZoneEntry
                    {
                        Kind = HqMapZoneKind.ArtilleryBarrage,
                        X = az.Position.x,
                        Z = az.Position.z,
                        Radius = Mathf.Clamp(az.Radius, 18f, 55f)
                    };
                }
            }
            for (int i = 0; i < _activeShellingPockets.Length && snap.ZoneCount < HqMapNetMaxZones; i++)
            {
                ref ActiveBarragePocket sp = ref _activeShellingPockets[i];
                if (now >= sp.ExpireTime || sp.Radius <= 1f || (!string.IsNullOrEmpty(sp.Faction) && EmergentRuntimeBridge.ResolveSideIndex(sp.Faction) != sideIdx))
                    continue;
                if (!HasZoneNear(ref snap, sp.Position.x, sp.Position.z, 28f * 28f))
                {
                    snap.Zones[snap.ZoneCount++] = new HqMapZoneEntry
                    {
                        Kind = HqMapZoneKind.ArtilleryBarrage,
                        X = sp.Position.x,
                        Z = sp.Position.z,
                        Radius = Mathf.Clamp(sp.Radius, 16f, 50f)
                    };
                }
            }

            // 2. Danger Memory Hotspots (Hatched danger circles)
            if (snap.ZoneCount < HqMapNetMaxZones)
            {
                int dzCount = EmergentRuntimeBridge.CopyTopActiveDangerZones(sideIdx, now, _hqScratchZonePos, _hqScratchZoneRad, HqMapNetMaxZones);
                for (int i = 0; i < dzCount && snap.ZoneCount < HqMapNetMaxZones; i++)
                {
                    if (!HasZoneNear(ref snap, _hqScratchZonePos[i].x, _hqScratchZonePos[i].z, 28f * 28f))
                    {
                        snap.Zones[snap.ZoneCount++] = new HqMapZoneEntry
                        {
                            Kind = HqMapZoneKind.DangerHotspot,
                            X = _hqScratchZonePos[i].x,
                            Z = _hqScratchZonePos[i].z,
                            Radius = _hqScratchZoneRad[i]
                        };
                    }
                }
            }

            // 3. Active Smoke Screens (Dashed grey circles)
            if (snap.ZoneCount < HqMapNetMaxZones)
            {
                int smkCount = AiCore.CopyActiveSmokeZones(sideIdx, now, _hqScratchZonePos, 3);
                for (int i = 0; i < smkCount && snap.ZoneCount < HqMapNetMaxZones; i++)
                {
                    if (!HasZoneNear(ref snap, _hqScratchZonePos[i].x, _hqScratchZonePos[i].z, 28f * 28f))
                    {
                        snap.Zones[snap.ZoneCount++] = new HqMapZoneEntry
                        {
                            Kind = HqMapZoneKind.SmokeScreen,
                            X = _hqScratchZonePos[i].x,
                            Z = _hqScratchZonePos[i].z,
                            Radius = 18f
                        };
                    }
                }
            }

            // 4. Unconfirmed Acoustic Contacts (? markers within friendly hearing radius)
            if (snap.SquadCount > 0)
            {
                int acCount = VisionPatches.CopyRecentEnemyAcousticContacts(sideIdx, now, _hqScratchFriendlyPos, snap.SquadCount, _hqScratchContactPos, HqMapNetMaxContacts);
                for (int i = 0; i < acCount && snap.ContactCount < HqMapNetMaxContacts; i++)
                {
                    if (!HasZoneNear(ref snap, _hqScratchContactPos[i].x, _hqScratchContactPos[i].z, 28f * 28f))
                    {
                        snap.Contacts[snap.ContactCount++] = new HqMapContactEntry
                        {
                            X = _hqScratchContactPos[i].x,
                            Z = _hqScratchContactPos[i].z
                        };
                    }
                }
            }

            // 5. Known Enemy Positions -> Front Line Seam
            int remEnemySlots = _hqScratchEnemyPos.Length - enemyPtCount;
            if (remEnemySlots > 0)
            {
                int knownCount = EmergentRuntimeBridge.CopyKnownEnemyThreatPositions(sideIdx, now, _hqScratchZonePos, Math.Min(remEnemySlots, _hqScratchZonePos.Length));
                for (int i = 0; i < knownCount && enemyPtCount < _hqScratchEnemyPos.Length; i++)
                    _hqScratchEnemyPos[enemyPtCount++] = _hqScratchZonePos[i];
            }
            for (int i = 0; i < snap.ContactCount && enemyPtCount < _hqScratchEnemyPos.Length; i++)
                _hqScratchEnemyPos[enemyPtCount++] = new Vector3(snap.Contacts[i].X, 0f, snap.Contacts[i].Z);

            if (snap.SquadCount > 0 && enemyPtCount > 0 &&
                TryComputeFrontLineSeam(
                    _hqScratchFriendlyPos,
                    snap.SquadCount,
                    _hqScratchEnemyPos,
                    enemyPtCount,
                    out float fx0,
                    out float fz0,
                    out float fx1,
                    out float fz1,
                    out float fdx,
                    out float fdz))
            {
                snap.HasFrontLine = true;
                snap.FrontX0 = fx0;
                snap.FrontZ0 = fz0;
                snap.FrontX1 = fx1;
                snap.FrontZ1 = fz1;
                snap.FrontDirX = fdx;
                snap.FrontDirZ = fdz;
            }

            if (TryGetHqDefensiveLineForSide(sideIdx, out float dlx0, out float dlz0, out float dlx1, out float dlz1, out float dldx, out float dldz, out bool dlBreach))
            {
                snap.HasDefLine = true;
                snap.DefX0 = dlx0;
                snap.DefZ0 = dlz0;
                snap.DefX1 = dlx1;
                snap.DefZ1 = dlz1;
                snap.DefDirX = dldx;
                snap.DefDirZ = dldz;
                snap.DefBreached = dlBreach;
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

                bool mapOpen = MiniMapGUI.MiniMapOpened || ModCompat.IsImmersiveHudMapOpen();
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

        internal static bool ComputeImmersiveHudContentLocalPos(
            float worldX,
            float worldZ,
            float originX,
            float originZ,
            float sizeX,
            float sizeZ,
            float contentW,
            float contentH,
            out float localX,
            out float localY)
        {
            localX = 0f;
            localY = 0f;
            if (sizeX <= 0.001f || sizeZ <= 0.001f || contentW <= 1f || contentH <= 1f)
                return false;

            // Matches ImmersiveHUD.TacticalMap.FullMap.W(MapData d, float wx, float wz, float cw, float ch)
            localX = (((worldX - originX) / sizeX) - 0.5f) * contentW;
            localY = (((worldZ - originZ) / sizeZ) - 0.5f) * contentH;
            return !float.IsNaN(localX) && !float.IsNaN(localY);
        }

        private static bool TryProjectWorldPosToImmersiveHudMap(
            RectTransform contentRt,
            Camera uiCam,
            Vector4 mapRect,
            Vector3 worldPos,
            float uiScale,
            out Vector2 guiPos)
        {
            guiPos = default;
            if (!AiCore.IsUnityAlive(contentRt))
                return false;

            Rect r = contentRt.rect;
            if (!ComputeImmersiveHudContentLocalPos(
                worldPos.x,
                worldPos.z,
                mapRect.x,
                mapRect.y,
                mapRect.z,
                mapRect.w,
                r.width,
                r.height,
                out float localX,
                out float localY))
            {
                return false;
            }

            Vector3 local3d = new Vector3(r.center.x + localX, r.center.y + localY, 0f);
            Vector3 worldUiPt = contentRt.TransformPoint(local3d);
            Vector2 screenPt = RectTransformUtility.WorldToScreenPoint(uiCam, worldUiPt);
            float invScale = uiScale > 0.001f ? (1f / uiScale) : 1f;
            guiPos = new Vector2(screenPt.x * invScale, (Screen.height - screenPt.y) * invScale);
            return !float.IsNaN(guiPos.x) && !float.IsNaN(guiPos.y);
        }

        private static bool TryProjectWorldPosToActiveMap(
            bool useTopoMap,
            MiniMapGUI mm,
            RectTransform topoContentRt,
            Camera topoUiCam,
            Vector4 topoMapRect,
            Vector3 worldPos,
            float uiScale,
            out Vector2 guiPos)
        {
            return useTopoMap
                ? TryProjectWorldPosToImmersiveHudMap(topoContentRt, topoUiCam, topoMapRect, worldPos, uiScale, out guiPos)
                : TryProjectWorldPosToMinimapGui(mm, worldPos, uiScale, out guiPos);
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

        internal static bool EvaluateSquadPinnedAlert(
            float avgSuppression,
            float decayedRecentDeaths,
            bool leaderShocked,
            bool holdingForBarrage)
        {
            return avgSuppression >= 42.0f ||
                   decayedRecentDeaths >= 1.4f ||
                   leaderShocked ||
                   holdingForBarrage;
        }

        internal static bool TryComputeFrontLineSeam(
            Vector3[] friendlyPts,
            int friendlyCount,
            Vector3[] enemyPts,
            int enemyCount,
            out float x0,
            out float z0,
            out float x1,
            out float z1,
            out float dirX,
            out float dirZ)
        {
            x0 = 0f;
            z0 = 0f;
            x1 = 0f;
            z1 = 0f;
            dirX = 0f;
            dirZ = 1f;
            if (friendlyPts == null || enemyPts == null || friendlyCount <= 0 || enemyCount <= 0)
                return false;

            int fN = Math.Min(friendlyCount, friendlyPts.Length);
            int eN = Math.Min(enemyCount, enemyPts.Length);
            const float maxContactRangeSq = 320f * 320f;
            float fWx = 0f, fWz = 0f, eWx = 0f, eWz = 0f, wSum = 0f;

            for (int i = 0; i < fN; i++)
            {
                float fx = friendlyPts[i].x;
                float fz = friendlyPts[i].z;
                for (int j = 0; j < eN; j++)
                {
                    float ex = enemyPts[j].x;
                    float ez = enemyPts[j].z;
                    float dx = ex - fx;
                    float dz = ez - fz;
                    float dSq = dx * dx + dz * dz;
                    if (dSq > maxContactRangeSq)
                        continue;

                    float dist = Mathf.Sqrt(dSq);
                    float w = 1f / (30f + dist);
                    fWx += fx * w;
                    fWz += fz * w;
                    eWx += ex * w;
                    eWz += ez * w;
                    wSum += w;
                }
            }

            if (wSum <= 1e-5f)
                return false;

            float fcX = fWx / wSum;
            float fcZ = fWz / wSum;
            float ecX = eWx / wSum;
            float ecZ = eWz / wSum;
            float ax = ecX - fcX;
            float az = ecZ - fcZ;
            float axisLen = Mathf.Sqrt(ax * ax + az * az);
            if (axisLen < 1f)
                return false;

            dirX = ax / axisLen;
            dirZ = az / axisLen;
            float tanX = -dirZ;
            float tanZ = dirX;
            float midX = (fcX + ecX) * 0.5f;
            float midZ = (fcZ + ecZ) * 0.5f;

            float minProj = 0f;
            float maxProj = 0f;
            const float lateralRangeSq = 220f * 220f;
            for (int i = 0; i < fN; i++)
            {
                float rx = friendlyPts[i].x - midX;
                float rz = friendlyPts[i].z - midZ;
                if (rx * rx + rz * rz <= lateralRangeSq)
                {
                    float p = rx * tanX + rz * tanZ;
                    if (p < minProj) minProj = p;
                    if (p > maxProj) maxProj = p;
                }
            }
            for (int j = 0; j < eN; j++)
            {
                float rx = enemyPts[j].x - midX;
                float rz = enemyPts[j].z - midZ;
                if (rx * rx + rz * rz <= lateralRangeSq)
                {
                    float p = rx * tanX + rz * tanZ;
                    if (p < minProj) minProj = p;
                    if (p > maxProj) maxProj = p;
                }
            }

            float halfL = Mathf.Clamp(-minProj + 24f, 38f, 140f);
            float halfR = Mathf.Clamp(maxProj + 24f, 38f, 140f);
            x0 = midX - tanX * halfL;
            z0 = midZ - tanZ * halfL;
            x1 = midX + tanX * halfR;
            z1 = midZ + tanZ * halfR;
            return true;
        }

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
                    mc.HasPinned |= e.IsPinned;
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
                        AvgTargetZ = e.TargetZ,
                        HasPinned = e.IsPinned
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
            int pixelCount = w * h;
            if (_reusableSlicePixels == null || _reusableSlicePixels.Length != pixelCount)
                _reusableSlicePixels = new Color32[pixelCount];

            Color32[] managed = _reusableSlicePixels;
            int dst = 0;
            for (int y = 0; y < h; y++)
            {
                int rowBase = (srcUnityY + y) * HqAtlasW + srcX;
                for (int x = 0; x < w; x++)
                    managed[dst++] = new Color32(255, 255, 255, atlasRaw[rowBase + x]);
            }

            // Bulk-blit managed Color32[] across IL2CPP boundary once instead of per-pixel indexer P/Invoke calls.
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32> pixels = managed;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            tex.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(tex);
            return tex;
        }

        internal static void StepWarmMapIconTextures(int maxIconsThisFrame = 1)
        {
            if (_mapIconSliceCursor >= 8)
                return;

            int frame = Time.frameCount;
            if (frame == _lastMapIconWarmFrame)
                return;
            _lastMapIconWarmFrame = frame;

            try
            {
                if (!_mapIconAtlasLoadAttempted)
                {
                    _mapIconAtlasLoadAttempted = true;
                    using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("EasyRed2HumanAI.MapIconsAtlas.bin"))
                    {
                        if (res == null)
                        {
                            _mapIconSliceCursor = 8;
                            return;
                        }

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
                            {
                                _mapIconSliceCursor = 8;
                                return;
                            }
                        }

                        _mapIconAtlasRaw = raw;
                        _mapIconTextures = new Texture2D[8];
                        _mapIconSliceCursor = 0;
                    }
                    // Keep atlas decompression and GPU texture uploads in separate frames.
                    return;
                }

                if (_mapIconAtlasRaw == null || _mapIconTextures == null)
                {
                    _mapIconSliceCursor = 8;
                    return;
                }

                int budget = Mathf.Max(1, maxIconsThisFrame);
                int sliced = 0;
                while (_mapIconSliceCursor < 8 && sliced < budget)
                {
                    int idx = _mapIconSliceCursor++;
                    _mapIconTextures[idx] = SliceAlphaTexture(
                        _mapIconAtlasRaw,
                        _hqAtlasIconCols[idx] * HqAtlasIconSize,
                        HqAtlasH - _hqAtlasIconRows[idx] * HqAtlasIconSize,
                        HqAtlasIconSize,
                        HqAtlasIconSize);
                    sliced++;
                }

                if (_mapIconSliceCursor >= 8)
                {
                    _mapIconAtlasRaw = null;
                    _reusableSlicePixels = null;
                }
            }
            catch (Exception ex)
            {
                _mapIconAtlasRaw = null;
                _reusableSlicePixels = null;
                _mapIconSliceCursor = 8;
                _mapIconTextures = null;
                AiCore.ReportPatchException("HqMapAtlasInit", ex);
            }
        }

        private static Texture2D[] EnsureMapIconTextures()
        {
            if (_mapIconSliceCursor < 8)
                StepWarmMapIconTextures(2);
            return _mapIconTextures;
        }

        internal static void ComputeScaledGuiRotationParams(
            float uiScale,
            float prevTx,
            float prevTy,
            float unclippedPivotX,
            float unclippedPivotY,
            float angleDeg,
            out float outTx,
            out float outTy)
        {
            // Keep rotated IMGUI primitives anchored at (uiScale * P) when GUI.matrix scales the 1080p canvas (e.g. 2.0x at 4K).
            double rad = angleDeg * (Math.PI / 180.0);
            float c = (float)Math.Cos(rad);
            float sn = (float)Math.Sin(rad);
            float s = uiScale > 0.001f ? uiScale : 1.0f;
            outTx = prevTx + s * (unclippedPivotX - c * unclippedPivotX + sn * unclippedPivotY);
            outTy = prevTy + s * (unclippedPivotY - sn * unclippedPivotX - c * unclippedPivotY);
        }

        private static void ApplyScaledGuiRotation(Vector2 localPivot, float angleDeg)
        {
            float s = _activeGuiScale > 0.001f ? _activeGuiScale : 1.0f;
            ComputeScaledGuiRotationParams(
                s,
                0f,
                0f,
                _activeGuiClipOrigin.x + localPivot.x,
                _activeGuiClipOrigin.y + localPivot.y,
                angleDeg,
                out float tx,
                out float ty);
            GUI.matrix = Matrix4x4.TRS(
                new Vector3(tx, ty, 0f),
                Quaternion.Euler(0f, 0f, angleDeg),
                new Vector3(s, s, 1f));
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
                    ApplyScaledGuiRotation(centerLocal, angleDeg);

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

        private static Vector2 AdjustMapBadgeForPlayerClearance(Vector2 centerLocal, bool hasPlayerLocal, Vector2 playerLocal, Rect localBounds)
        {
            if (!hasPlayerLocal)
                return centerLocal;

            Vector2 diff = centerLocal - playerLocal;
            if (diff.sqrMagnitude >= 26f * 26f)
                return centerLocal;

            float shiftedY = centerLocal.y >= playerLocal.y
                ? playerLocal.y + 26f
                : playerLocal.y - 34f;
            centerLocal.y = Mathf.Clamp(shiftedY, localBounds.yMin + 4f, Mathf.Max(localBounds.yMin + 4f, localBounds.yMax - 20f));
            return centerLocal;
        }

        private static void DrawLocalPlayerMapLocator(Vector2 playerLocal, Vector2 fwdLocal, Rect localBounds)
        {
            if (!localBounds.Contains(playerLocal))
                return;

            const int segments = 12;
            const float radius = 11.5f;
            const float step = (Mathf.PI * 2f) / segments;
            Color ringHalo = new Color(0.05f, 0.06f, 0.08f, 0.92f);
            Color ringCore = new Color(1.0f, 0.90f, 0.24f, 0.98f);
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;
                Vector2 c0 = playerLocal + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * radius;
                Vector2 c1 = playerLocal + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * radius;
                if (ClipSegmentToRect(ref c0, ref c1, localBounds))
                {
                    DrawScreenLine(c0, c1, 3.4f, ringHalo);
                    DrawScreenLine(c0, c1, 1.8f, ringCore);
                }
            }

            Vector2 normFwd = fwdLocal.sqrMagnitude > 1e-4f ? fwdLocal.normalized : new Vector2(0f, -1f);
            DrawMapArrowHead(playerLocal + normFwd * 13.5f, normFwd, localBounds, 2.2f, 8.5f, new Color(1.0f, 0.90f, 0.24f, 1.0f));

            GUI.color = ringHalo;
            GUI.DrawTexture(new Rect(playerLocal.x - 3f, playerLocal.y - 3f, 6f, 6f), Texture2D.whiteTexture);
            GUI.color = ringCore;
            GUI.DrawTexture(new Rect(playerLocal.x - 2f, playerLocal.y - 2f, 4f, 4f), Texture2D.whiteTexture);
        }

        private static void DrawMapAlertGlyph(Vector2 centerLocal, Rect localBounds, string glyph, Color badgeColor, float boxSize)
        {
            if (string.IsNullOrEmpty(glyph) || !localBounds.Contains(centerLocal))
                return;

            float half = boxSize * 0.5f;
            float x = Mathf.Clamp(centerLocal.x - half, localBounds.xMin + 1f, localBounds.xMax - boxSize - 1f);
            float y = Mathf.Clamp(centerLocal.y - half, localBounds.yMin + 1f, localBounds.yMax - boxSize - 1f);
            Rect r = new Rect(x, y, boxSize, boxSize);
            GUI.color = new Color(0.97f, 0.94f, 0.86f, 0.92f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = badgeColor;
            GUI.Box(r, "");
            GUI.Label(new Rect(x - 2f, y - 2f, boxSize + 4f, boxSize + 4f), glyph);
        }

        private static void DrawToothedTacticalLine(
            bool useTopoMap,
            MiniMapGUI mm,
            RectTransform topoContentRt,
            Camera topoUiCam,
            Vector4 topoMapRect,
            float uiScale,
            Vector2 clipOrigin,
            Rect localBounds,
            float fx0,
            float fz0,
            float fx1,
            float fz1,
            float dirX,
            float dirZ,
            bool isZoomedIn,
            Color lineColor,
            bool dashed)
        {
            float dx = fx1 - fx0;
            float dz = fz1 - fz0;
            float worldSpan = Mathf.Sqrt(dx * dx + dz * dz);
            if (worldSpan < 10f)
                return;

            float bowWorld = Mathf.Clamp(worldSpan * 0.08f, 6f, 22f);
            float mx = (fx0 + fx1) * 0.5f + dirX * bowWorld;
            float mz = (fz0 + fz1) * 0.5f + dirZ * bowWorld;

            if (!TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(fx0, 0f, fz0), uiScale, out Vector2 gui0) ||
                !TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(fx1, 0f, fz1), uiScale, out Vector2 gui1) ||
                !TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(mx, 0f, mz), uiScale, out Vector2 guiMid) ||
                !TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(mx + dirX * 25f, 0f, mz + dirZ * 25f), uiScale, out Vector2 guiDirTip))
            {
                return;
            }

            Vector2 lp0 = gui0 - clipOrigin;
            Vector2 lp1 = gui1 - clipOrigin;
            Vector2 lpMid = guiMid - clipOrigin;
            Vector2 ctrl = 2.0f * lpMid - 0.5f * (lp0 + lp1);
            Vector2 enemyScreenDir = guiDirTip - guiMid;
            if (enemyScreenDir.sqrMagnitude < 1f)
                return;
            enemyScreenDir.Normalize();

            float lineW = isZoomedIn ? 2.5f : 2.1f;
            Color haloCol = new Color(HqColHalo.r, HqColHalo.g, HqColHalo.b, HqColHalo.a * 0.88f);
            Vector2 prev = lp0;
            for (int seg = 1; seg <= 3; seg++)
            {
                float t = seg / 3.0f;
                float omt = 1.0f - t;
                Vector2 pt = (omt * omt) * lp0 + (2.0f * omt * t) * ctrl + (t * t) * lp1;
                DrawClippedGreaseLine(prev, pt, localBounds, lineW, lineColor, dashed: dashed);

                Vector2 c0 = prev;
                Vector2 c1 = pt;
                if (ClipSegmentToRect(ref c0, ref c1, localBounds))
                {
                    Vector2 segVec = c1 - c0;
                    float segLen = segVec.magnitude;
                    if (segLen >= 10f)
                    {
                        Vector2 segDir = segVec / segLen;
                        Vector2 nrm = new Vector2(-segDir.y, segDir.x);
                        if (Vector2.Dot(nrm, enemyScreenDir) < 0f)
                            nrm = -nrm;

                        float tickLen = isZoomedIn ? 6.5f : 5.5f;
                        for (float d = 8f; d <= segLen - 4f; d += 17f)
                        {
                            Vector2 tp0 = c0 + segDir * d;
                            Vector2 tp1 = tp0 + nrm * tickLen;
                            if (ClipSegmentToRect(ref tp0, ref tp1, localBounds))
                            {
                                DrawScreenLine(tp0, tp1, lineW + 1.1f, haloCol);
                                DrawScreenLine(tp0, tp1, lineW * 0.85f, lineColor);
                            }
                        }
                    }
                }
                prev = pt;
            }
        }

        internal enum PlayerHqMapLinkMode : byte
        {
            NoSignal = 0,
            Linked = 1,
            Relayed = 2,
            RunnerNet = 3,
            Spectator = 4
        }

        internal static PlayerHqMapLinkMode EvaluatePlayerHqMapLinkMode(
            bool radioNetEnabled,
            bool playerAlive,
            bool runnerNetFallback,
            bool playerIsRadiomanOrInRadioVehicle,
            bool ownSquadHasAliveRadiomanWithin60m,
            bool nearbyLinkedRelayWithin22m)
        {
            if (!playerAlive)
                return PlayerHqMapLinkMode.Spectator;
            if (!radioNetEnabled)
                return PlayerHqMapLinkMode.Linked;
            if (runnerNetFallback)
                return PlayerHqMapLinkMode.RunnerNet;
            if (playerIsRadiomanOrInRadioVehicle || ownSquadHasAliveRadiomanWithin60m)
                return PlayerHqMapLinkMode.Linked;
            if (nearbyLinkedRelayWithin22m)
                return PlayerHqMapLinkMode.Relayed;
            return PlayerHqMapLinkMode.NoSignal;
        }

        internal static bool ShouldIncludeSquadInHqMapSnapshot(
            bool radioNetEnabled,
            bool runnerNetFallback,
            bool isPlayerSquad,
            bool squadHasRadioOrRelay)
        {
            if (!radioNetEnabled || runnerNetFallback || isPlayerSquad)
                return true;
            return squadHasRadioOrRelay;
        }

        private static PlayerHqMapLinkMode ResolveLocalPlayerHqMapLinkMode(
            Soldier lpSol,
            Squad lpSq,
            string lpFac,
            out string relaySourceTag)
        {
            relaySourceTag = string.Empty;
            bool playerAlive = lpSol != null && lpSol.Pointer != IntPtr.Zero && lpSol.IsAlive && lpSol.transform != null;
            bool radioNetEnabled = VisionConfig.EnableRadiomanIntelNet.Value;
            if (!playerAlive)
                return EvaluatePlayerHqMapLinkMode(radioNetEnabled, false, false, false, false, false);

            bool runnerNet = !string.IsNullOrEmpty(lpFac) && IsNoRadiomanMissionFallbackActiveForFaction(lpFac);
            if (!radioNetEnabled || runnerNet)
                return EvaluatePlayerHqMapLinkMode(radioNetEnabled, true, runnerNet, false, false, false);

            bool selfHasRadio = lpSol.IsRadioman() && !lpSol.HasSurrended();
            if (!selfHasRadio && lpSol.IsOnVehicle())
            {
                AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(lpSol.GetCurrentVehicle());
                if (vehH != null && !vehH.IsParachute && !vehH.IsStaticEmplacement && (vehH.IsWheeledOrTank || vehH.IsAir))
                    selfHasRadio = true;
            }
            if (selfHasRadio)
                return EvaluatePlayerHqMapLinkMode(radioNetEnabled, true, false, true, false, false);

            Vector3 lpPos = lpSol.transform.position;
            IntPtr lpPtr = lpSol.Pointer;
            IntPtr lpSqPtr = lpSq != null ? lpSq.Pointer : IntPtr.Zero;
            bool ownSqRadiomanWithin60 = false;
            bool nearbyRelayWithin22 = false;
            float bestRelayDistSq = 22.0f * 22.0f;

            AiCore.EnsureWorldSnapshot();
            int wCount = AiCore.WorldSoldierCount;
            var wSoldiers = AiCore.WorldSoldiers;
            const float ownSqRadMaxDistSq = 60.0f * 60.0f;

            for (int i = 0; i < wCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref wSoldiers[i];
                if (sSnap.Ptr == lpPtr || sSnap.IsInjured || sSnap.HasSurrendered || !sSnap.IsRadioman)
                    continue;

                float dSq = AiCore.VecDistSq(in lpPos, in sSnap.Pos);
                if (lpSqPtr != IntPtr.Zero && sSnap.SquadPtr == lpSqPtr)
                {
                    if (dSq <= ownSqRadMaxDistSq)
                        ownSqRadiomanWithin60 = true;
                    continue;
                }

                if (!string.IsNullOrEmpty(lpFac) &&
                    !string.IsNullOrEmpty(sSnap.Faction) &&
                    AiCore.AreSameSideFactions(lpFac, sSnap.Faction) &&
                    dSq <= bestRelayDistSq)
                {
                    bestRelayDistSq = dSq;
                    nearbyRelayWithin22 = true;
                    relaySourceTag = (AiCore.TryGetSquadSnapshot(sSnap.SquadPtr, out AiCore.SquadSnapshot relSqSnap) && relSqSnap.Ref != null)
                        ? (AiCore.FormatSquadPhoneticCallsign(relSqSnap.Ref) ?? "nearby radio")
                        : "nearby radio";
                }
            }

            if (!ownSqRadiomanWithin60 && !string.IsNullOrEmpty(lpFac))
            {
                int sqCount = AiCore.WorldSquadCount;
                var wSquads = AiCore.WorldSquads;
                for (int i = 0; i < sqCount; i++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref wSquads[i];
                    if (sqSnap.Ptr == IntPtr.Zero ||
                        !sqSnap.LeaderIsAlive ||
                        string.IsNullOrEmpty(sqSnap.Faction) ||
                        !AiCore.AreSameSideFactions(lpFac, sqSnap.Faction))
                    {
                        continue;
                    }

                    if (sqSnap.Ptr == lpSqPtr)
                    {
                        if (sqSnap.LeaderOnGroundVehicle && AiCore.VecDistSq(in lpPos, in sqSnap.RefPos) <= ownSqRadMaxDistSq)
                            ownSqRadiomanWithin60 = true;
                        continue;
                    }

                    if (!sqSnap.HasIntrinsicRadio && !sqSnap.LeaderOnGroundVehicle)
                        continue;

                    float dSq = AiCore.VecDistSq(in lpPos, in sqSnap.RefPos);
                    if (dSq <= bestRelayDistSq)
                    {
                        bestRelayDistSq = dSq;
                        nearbyRelayWithin22 = true;
                        relaySourceTag = sqSnap.Ref != null
                            ? (AiCore.FormatSquadPhoneticCallsign(sqSnap.Ref) ?? "nearby radio")
                            : "nearby radio";
                    }
                }
            }

            return EvaluatePlayerHqMapLinkMode(
                radioNetEnabled,
                true,
                false,
                false,
                ownSqRadiomanWithin60,
                nearbyRelayWithin22);
        }

        internal static string FormatArtilleryStatusLine(
            int readyGuns,
            int totalArtilleryGuns,
            bool anyBusy,
            bool hasHe,
            bool hasSmoke,
            out Color textColor)
        {
            if (readyGuns <= 0)
            {
                textColor = new Color(1.0f, 0.45f, 0.40f, 1.0f);
                return totalArtilleryGuns <= 0
                    ? "Artillery: UNAVAILABLE (no friendly artillery in sector)"
                    : "Artillery: UNAVAILABLE (no crewed gun near a live radio)";
            }

            string ammoTag;
            if (hasHe && hasSmoke)
                ammoTag = " | HE + Smoke";
            else if (hasHe)
                ammoTag = " | HE";
            else if (hasSmoke)
                ammoTag = " | Smoke";
            else
                ammoTag = string.Empty;

            if (anyBusy)
            {
                textColor = new Color(1.0f, 0.78f, 0.30f, 1.0f);
                return $"Artillery: BUSY (fire mission active | {readyGuns} crewed{ammoTag})";
            }

            textColor = new Color(0.45f, 0.96f, 0.56f, 1.0f);
            string unitWord = readyGuns == 1 ? "battery" : "batteries";
            return $"Artillery: READY ({readyGuns} {unitWord} on radio{ammoTag})";
        }

        private static string GetCachedArtilleryStatus(int sideIdx, out Color statusColor)
        {
            float uNow = AiCore.FastUnscaledTime;
            if (uNow < _artyCacheNextTime && _artyCacheSide == sideIdx && !string.IsNullOrEmpty(_artyCacheLine))
            {
                statusColor = _artyCacheColor;
                return _artyCacheLine;
            }

            _artyCacheNextTime = uNow + 0.5f;
            _artyCacheSide = sideIdx;
            _artyCacheReadyGuns = 0;
            _artyCacheTotalGuns = 0;
            _artyCacheBusy = false;
            _artyCacheHasHe = false;
            _artyCacheHasSmoke = false;

            try
            {
                AiCore.EnsureWorldSnapshot();
                _artyCountedVehPtrs.Clear();

                for (int i = 0; i < AiCore.WorldSoldierCount; i++)
                {
                    ref AiCore.SoldierSnapshot sSnap = ref AiCore.WorldSoldiers[i];
                    if (!sSnap.IsOnVehicle || sSnap.Ref == null || string.IsNullOrEmpty(sSnap.Faction))
                        continue;
                    if (EmergentRuntimeBridge.ResolveSideIndex(sSnap.Faction) != sideIdx)
                        continue;

                    Vehicle veh = sSnap.Ref.GetCurrentVehicle();
                    if (veh == null || veh.Pointer == IntPtr.Zero || !veh.IsArtillery())
                        continue;

                    if (!_artyCountedVehPtrs.Add(veh.Pointer))
                        continue;

                    _artyCacheTotalGuns++;
                    if (!RadioManager.IsNearRadio(sSnap.Pos))
                        continue;

                    bool hasAnyAmmo = true;
                    Turret mainTurret = veh.GetMainTurret(true);
                    TurretGun tg = mainTurret != null ? mainTurret.TryCast<TurretGun>() : null;
                    if (tg != null && tg.Pointer != IntPtr.Zero)
                    {
                        hasAnyAmmo = tg.HasAnyAmmo();
                        if (hasAnyAmmo && tg.weapons != null)
                        {
                            var weapons = tg.weapons;
                            for (int wi = 0; wi < weapons.Length; wi++)
                            {
                                TurretWeapon tw = weapons[wi];
                                if (tw == null || tw.ammos == null)
                                    continue;
                                var ammos = tw.ammos;
                                for (int ai = 0; ai < ammos.Length; ai++)
                                {
                                    TurretWeaponBullet ab = ammos[ai];
                                    if (ab == null || (ab.totalStoredAmmo <= 0 && tw.loadedAmmoCount <= 0))
                                        continue;
                                    BulletData bd = ab.usedBulletData_cache ?? ab.GetBulletData();
                                    if (bd == null)
                                        continue;
                                    if (bd.IsSmoke())
                                        _artyCacheHasSmoke = true;
                                    else if (bd.IsHe() || bd.explosionDamage > 0f)
                                        _artyCacheHasHe = true;
                                }
                            }
                        }
                    }

                    if (hasAnyAmmo)
                        _artyCacheReadyGuns++;
                }

                float now = Time.time;
                for (int s = 0; s < AiCore.WorldSquadCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref AiCore.WorldSquads[s];
                    if (sqSnap.Ref == null || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;
                    if (EmergentRuntimeBridge.ResolveSideIndex(sqSnap.Faction) != sideIdx)
                        continue;

                    Squad sq = sqSnap.Ref;
                    RadioRequest req = sq.radioRequest;
                    if (sq.radioRequestEnd > now &&
                        (req == RadioRequest.artilleryHE ||
                         req == RadioRequest.artilleryAPHE ||
                         req == RadioRequest.artillerySmoke))
                    {
                        _artyCacheBusy = true;
                        break;
                    }
                }
            }
            catch { }

            _artyCacheLine = FormatArtilleryStatusLine(
                _artyCacheReadyGuns,
                _artyCacheTotalGuns,
                _artyCacheBusy,
                _artyCacheHasHe,
                _artyCacheHasSmoke,
                out _artyCacheColor);
            statusColor = _artyCacheColor;
            return _artyCacheLine;
        }

        private static Camera ResolveMiniMapCanvasCamera(MiniMapGUI mm)
        {
            if (!AiCore.IsUnityAlive(mm))
                return null;
            if (mm.Pointer != _hqMapCanvasCheckedPtr)
            {
                _hqMapCanvasCheckedPtr = mm.Pointer;
                Canvas c = mm.GetComponentInParent(Il2CppType.Of<Canvas>())?.TryCast<Canvas>();
                _hqMapCanvasCam = (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay) ? c.worldCamera : null;
            }
            return _hqMapCanvasCam;
        }

        private static Rect ComputeCardRectAvoidingPlayerList(
            MiniMapGUI mm,
            Camera activeCam,
            float uiScale,
            float virtualW,
            float virtualH,
            float cardW,
            float cardH)
        {
            Rect card = new Rect(18f, 18f, cardW, cardH);
            if (!AiCore.IsUnityAlive(mm) || !AiCore.IsUnityAlive(mm.playerList) || !mm.playerList.activeInHierarchy)
                return card;

            RectTransform plRt = mm.playerList.GetComponent(Il2CppType.Of<RectTransform>())?.TryCast<RectTransform>();
            if (!AiCore.IsUnityAlive(plRt))
                return card;

            if (_hqMapCorners == null || _hqMapCorners.Length < 4)
                _hqMapCorners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            plRt.GetWorldCorners(_hqMapCorners);

            float invS = uiScale > 0.001f ? (1f / uiScale) : 1f;
            Vector2 s0 = RectTransformUtility.WorldToScreenPoint(activeCam, _hqMapCorners[0]);
            Vector2 s2 = RectTransformUtility.WorldToScreenPoint(activeCam, _hqMapCorners[2]);
            float xMin = Mathf.Min(s0.x, s2.x) * invS;
            float xMax = Mathf.Max(s0.x, s2.x) * invS;
            float yMin = (Screen.height - Mathf.Max(s0.y, s2.y)) * invS;
            float yMax = (Screen.height - Mathf.Min(s0.y, s2.y)) * invS;
            Rect plRect = Rect.MinMaxRect(xMin - 4f, yMin - 4f, xMax + 4f, yMax + 4f);
            if (plRect.width < 12f || plRect.height < 12f || !card.Overlaps(plRect))
                return card;

            float belowY = plRect.yMax + 10f;
            if (belowY + cardH <= virtualH - 12f)
            {
                card.y = belowY;
                return card;
            }

            float rightX = plRect.xMax + 12f;
            if (rightX + cardW <= virtualW - 12f)
            {
                card.x = rightX;
                return card;
            }

            card.x = Mathf.Max(18f, virtualW - cardW - 18f);
            return card;
        }

        internal static void DrawRadioMapHqOverlay(float virtualW, float virtualH)
        {
            try
            {
                bool useTopoMap = ModCompat.TryGetImmersiveHudFullMap(
                    out RectTransform topoViewRt,
                    out RectTransform topoContentRt,
                    out Camera topoUiCam,
                    out float topoZoom,
                    out Vector4 topoMapRect);
                MiniMapGUI mm = !useTopoMap ? MiniMapGUI.Instance : null;

                bool radioMenuOnly = !useTopoMap && !MiniMapGUI.MiniMapOpened && Corvostudio.GUI.RadioMenu.IsOpen();
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableRadioMapHqOverlay.Value ||
                    (!useTopoMap && !MiniMapGUI.MiniMapOpened && !radioMenuOnly))
                {
                    return;
                }

                if (!useTopoMap && !radioMenuOnly &&
                    (!AiCore.IsUnityAlive(mm) || !AiCore.IsUnityAlive(mm.miniMap) || !mm.miniMap.gameObject.activeInHierarchy))
                {
                    return;
                }

                float uiScale = virtualW > 1f ? (Screen.width / virtualW) : 1f;
                Camera activeCam = !useTopoMap ? ResolveMiniMapCanvasCamera(mm) : topoUiCam;

                Soldier lpSol = Soldier.CurrentControlledSoldierOrNull();
                bool playerAlive = lpSol != null && lpSol.Pointer != IntPtr.Zero && lpSol.IsAlive;
                Squad lpSq = playerAlive ? lpSol.joinedSquad : null;
                bool isSpectator = !playerAlive;

                if (radioMenuOnly)
                {
                    int rmSide = 0;
                    if (!isSpectator)
                    {
                        string rmFac = (lpSq != null && AiCore.TryGetSquadSnapshot(lpSq.Pointer, out AiCore.SquadSnapshot rmSqSnap) && !string.IsNullOrEmpty(rmSqSnap.Faction))
                            ? rmSqSnap.Faction
                            : AiCore.GetCachedFaction(AiCore.GetOrCreateSoldierHandles(lpSol), Time.time);
                        if (!string.IsNullOrEmpty(rmFac))
                            rmSide = EmergentRuntimeBridge.ResolveSideIndex(rmFac);
                    }
                    string rmArtyLine = GetCachedArtilleryStatus(rmSide, out Color rmArtyCol);
                    float rmW = Mathf.Min(virtualW - 36f, 510f);
                    Rect rmRect = ComputeCardRectAvoidingPlayerList(mm, activeCam, uiScale, virtualW, virtualH, rmW, 50f);
                    GUI.color = new Color(0.03f, 0.04f, 0.06f, 0.90f);
                    GUI.DrawTexture(rmRect, Texture2D.whiteTexture);
                    GUI.color = new Color(0.03f, 0.05f, 0.07f, 0.92f);
                    GUI.Box(rmRect, "");
                    GUI.color = new Color(0.98f, 0.88f, 0.42f, 1.0f);
                    GUI.Label(new Rect(rmRect.x + 10f, rmRect.y + 5f, rmW - 20f, 20f), "RADIO COORDINATES — FRIENDLY ARTILLERY STATUS");
                    GUI.color = rmArtyCol;
                    GUI.Label(new Rect(rmRect.x + 10f, rmRect.y + 25f, rmW - 20f, 20f), rmArtyLine);
                    GUI.color = Color.white;
                    return;
                }

                string lpFac = null;
                int sideIdx = 0;
                if (!isSpectator)
                {
                    lpFac = (lpSq != null && AiCore.TryGetSquadSnapshot(lpSq.Pointer, out AiCore.SquadSnapshot lpSqSnap) && !string.IsNullOrEmpty(lpSqSnap.Faction))
                        ? lpSqSnap.Faction
                        : AiCore.GetCachedFaction(AiCore.GetOrCreateSoldierHandles(lpSol), Time.time);
                    if (!string.IsNullOrEmpty(lpFac))
                        sideIdx = EmergentRuntimeBridge.ResolveSideIndex(lpFac);
                }
                else if (!_hqNetSide0.HasData && _hqNetSide1.HasData)
                {
                    sideIdx = 1;
                }

                PlayerHqMapLinkMode linkMode = ResolveLocalPlayerHqMapLinkMode(lpSol, lpSq, lpFac, out string relaySourceTag);
                if (linkMode == PlayerHqMapLinkMode.NoSignal)
                {
                    float noSigW = Mathf.Min(virtualW - 36f, 470f);
                    Rect noSigRect = ComputeCardRectAvoidingPlayerList(mm, activeCam, uiScale, virtualW, virtualH, noSigW, 36f);
                    GUI.color = new Color(0.03f, 0.04f, 0.055f, 0.90f);
                    GUI.DrawTexture(noSigRect, Texture2D.whiteTexture);
                    GUI.color = new Color(0.05f, 0.05f, 0.06f, 0.92f);
                    GUI.Box(noSigRect, "");
                    GUI.color = new Color(1.0f, 0.45f, 0.40f, 1.0f);
                    GUI.Label(new Rect(noSigRect.x + 10f, noSigRect.y + 7f, noSigW - 20f, 22f), "HQ RADIO NET: NO SIGNAL — Radioman down / out of range");
                    GUI.color = Color.white;
                    return;
                }

                ref HqMapNetSnapshot snap = ref (sideIdx == 0 ? ref _hqNetSide0 : ref _hqNetSide1);
                if (!snap.HasData && sideIdx == 0 && _hqNetSide1.HasData)
                    snap = ref _hqNetSide1;

                float mapZoom = useTopoMap
                    ? Mathf.Max(1f, topoZoom)
                    : (AiCore.IsUnityAlive(mm.miniMap) ? Mathf.Max(1f, mm.miniMap.localScale.x) : 1f);
                bool isZoomedIn = mapZoom >= HqMapZoomInScaleThreshold;

                float uNow = AiCore.FastUnscaledTime;
                string callsign = isSpectator
                    ? "Spectator"
                    : (lpSq != null ? (AiCore.FormatSquadPhoneticCallsign(lpSq) ?? "Squad") : "Lone Soldier");
                AiCore.BattleTheaterSnapshot theater = AiCore.GetBattleTheaterSnapshot();
                string artyStatusLine = GetCachedArtilleryStatus(sideIdx, out Color artyStatusCol);

                if (uNow >= _hqCardLastBuildTime + 0.5f ||
                    _hqCardLastSide != sideIdx ||
                    _hqCardLastLever != snap.ActiveLever ||
                    _hqCardLastSquadCount != snap.SquadCount ||
                    _hqCardLastSpectator != isSpectator ||
                    _hqCardLastZoomedIn != isZoomedIn ||
                    _hqCardLastHasDef != snap.HasDefLine ||
                    _hqCardLastDefBreached != snap.DefBreached ||
                    _hqCardLastLinkMode != linkMode ||
                    !string.Equals(_hqCardLastRelayTag, relaySourceTag, StringComparison.Ordinal) ||
                    _hqCardLastAtmo != theater.Atmosphere ||
                    !string.Equals(_hqCardLastCallsign, callsign, StringComparison.Ordinal) ||
                    !string.Equals(_hqCardCache[3], artyStatusLine, StringComparison.Ordinal))
                {
                    _hqCardLastBuildTime = uNow;
                    _hqCardLastSide = sideIdx;
                    _hqCardLastLever = snap.ActiveLever;
                    _hqCardLastSquadCount = snap.SquadCount;
                    _hqCardLastSpectator = isSpectator;
                    _hqCardLastZoomedIn = isZoomedIn;
                    _hqCardLastHasDef = snap.HasDefLine;
                    _hqCardLastDefBreached = snap.DefBreached;
                    _hqCardLastLinkMode = linkMode;
                    _hqCardLastRelayTag = relaySourceTag;
                    _hqCardLastAtmo = theater.Atmosphere;
                    _hqCardLastCallsign = callsign;

                    string signalTag;
                    if (linkMode == PlayerHqMapLinkMode.Spectator)
                        signalTag = "SPECTATOR NET";
                    else if (linkMode == PlayerHqMapLinkMode.RunnerNet)
                        signalTag = $"RUNNER NET ({callsign})";
                    else if (linkMode == PlayerHqMapLinkMode.Relayed)
                        signalTag = !string.IsNullOrEmpty(relaySourceTag) ? $"RELAYED ({callsign} via {relaySourceTag})" : $"RELAYED ({callsign})";
                    else
                        signalTag = $"LINKED ({callsign})";
                    string viewTag = isZoomedIn ? "SQUAD VIEW" : "CMD VIEW (Zoom in)";
                    string defTag = snap.HasDefLine ? (snap.DefBreached ? " | BREACH REPLAN" : " | DEF LINE") : string.Empty;
                    _hqCardCache[0] = $"HQ RADIO NET  •  {signalTag}  •  {GetHqAtmosphereShortName(theater.Atmosphere)}";
                    _hqCardCache[1] = $"Tier-3 Directive: {DescribeTier3LeverForRadio(snap.ActiveLever)}";
                    _hqCardCache[2] = $"{viewTag} ({snap.SquadCount}) | Push/Anvil/Flank/Garr/Bldg | Hatch=Hazard ?=Sound !=Pin{defTag}";
                    _hqCardCache[3] = artyStatusLine;
                    _hqCardArtyColor = artyStatusCol;
                }

                float cardW = Mathf.Min(virtualW - 36f, 560f);
                Rect cardRect = ComputeCardRectAvoidingPlayerList(mm, activeCam, uiScale, virtualW, virtualH, cardW, 94f);
                GUI.color = new Color(0.03f, 0.04f, 0.06f, 0.90f);
                GUI.DrawTexture(cardRect, Texture2D.whiteTexture);
                GUI.color = new Color(0.03f, 0.05f, 0.07f, 0.92f);
                GUI.Box(cardRect, "");
                GUI.color = new Color(0.98f, 0.88f, 0.42f, 1.0f);
                GUI.Label(new Rect(cardRect.x + 10f, cardRect.y + 5f, cardW - 20f, 20f), _hqCardCache[0]);
                GUI.color = new Color(0.55f, 0.94f, 1.0f, 1.0f);
                GUI.Label(new Rect(cardRect.x + 10f, cardRect.y + 25f, cardW - 20f, 20f), _hqCardCache[1]);
                GUI.color = new Color(0.84f, 0.88f, 0.92f, 1.0f);
                GUI.Label(new Rect(cardRect.x + 10f, cardRect.y + 45f, cardW - 20f, 20f), _hqCardCache[2]);
                GUI.color = _hqCardArtyColor;
                GUI.Label(new Rect(cardRect.x + 10f, cardRect.y + 65f, cardW - 20f, 20f), _hqCardCache[3]);

                if (!snap.HasData || snap.SquadCount <= 0 || snap.Squads == null || (!useTopoMap && !AiCore.IsUnityAlive(mm.unitsContainer)))
                {
                    GUI.color = Color.white;
                    return;
                }

                RectTransform viewportRt = useTopoMap ? topoViewRt : ResolveMinimapViewportRectTransform(mm);

                Rect clipRect = new Rect(0f, 0f, virtualW, virtualH);
                if (AiCore.IsUnityAlive(viewportRt))
                {
                    if (_hqMapCorners == null || _hqMapCorners.Length < 4)
                        _hqMapCorners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                    viewportRt.GetWorldCorners(_hqMapCorners);
                    float invS = uiScale > 0.001f ? (1f / uiScale) : 1f;
                    Vector2 s0 = RectTransformUtility.WorldToScreenPoint(activeCam, _hqMapCorners[0]);
                    Vector2 s2 = RectTransformUtility.WorldToScreenPoint(activeCam, _hqMapCorners[2]);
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
                _activeGuiClipOrigin = clipOrigin;
                _activeGuiScale = uiScale;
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

                    bool hasPlayerLocal = false;
                    Vector2 playerLocal = default;
                    Vector2 playerFwdLocal = new Vector2(0f, -1f);
                    if (playerAlive && AiCore.IsUnityAlive(lpSol.transform))
                    {
                        Vector3 lpWorldPos = lpSol.transform.position;
                        if (TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, lpWorldPos, uiScale, out Vector2 lpGui))
                        {
                            playerLocal = lpGui - clipOrigin;
                            hasPlayerLocal = localBounds.Contains(playerLocal);
                            if (hasPlayerLocal && TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, lpWorldPos + lpSol.transform.forward * 15f, uiScale, out Vector2 lpFwdGui))
                            {
                                Vector2 fwdDelta = lpFwdGui - lpGui;
                                if (fwdDelta.sqrMagnitude > 1.0f)
                                    playerFwdLocal = fwdDelta.normalized;
                            }
                        }
                    }

                    float underAlpha = isZoomedIn ? 0.88f : 0.76f;

                    // Underlayer 1: Front Line Seam (#1/#3 curved crimson frontline with enemy-facing ticks)
                    bool hasFront = snap.HasFrontLine;
                    float fx0 = snap.FrontX0, fz0 = snap.FrontZ0, fx1 = snap.FrontX1, fz1 = snap.FrontZ1, fdx = snap.FrontDirX, fdz = snap.FrontDirZ;
                    if (!hasFront && isSpectator && _hqNetSide0.HasData && _hqNetSide1.HasData && _hqNetSide0.SquadCount > 0 && _hqNetSide1.SquadCount > 0)
                    {
                        int n0 = Math.Min(_hqNetSide0.SquadCount, _hqScratchFriendlyPos.Length);
                        for (int i = 0; i < n0; i++)
                            _hqScratchFriendlyPos[i] = new Vector3(_hqNetSide0.Squads[i].X, 0f, _hqNetSide0.Squads[i].Z);
                        int n1 = Math.Min(_hqNetSide1.SquadCount, _hqScratchEnemyPos.Length);
                        for (int i = 0; i < n1; i++)
                            _hqScratchEnemyPos[i] = new Vector3(_hqNetSide1.Squads[i].X, 0f, _hqNetSide1.Squads[i].Z);
                        if (sideIdx != 0)
                            hasFront = TryComputeFrontLineSeam(_hqScratchEnemyPos, n1, _hqScratchFriendlyPos, n0, out fx0, out fz0, out fx1, out fz1, out fdx, out fdz);
                        else
                            hasFront = TryComputeFrontLineSeam(_hqScratchFriendlyPos, n0, _hqScratchEnemyPos, n1, out fx0, out fz0, out fx1, out fz1, out fdx, out fdz);
                    }
                    if (hasFront)
                    {
                        Color softFront = new Color(HqColFrontLine.r, HqColFrontLine.g, HqColFrontLine.b, HqColFrontLine.a * underAlpha);
                        DrawToothedTacticalLine(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, uiScale, clipOrigin, localBounds, fx0, fz0, fx1, fz1, fdx, fdz, isZoomedIn, softFront, dashed: false);
                    }
                    if (snap.HasDefLine)
                    {
                        Color baseDefCol = snap.DefBreached ? HqColDefLineBreached : HqColDefLine;
                        Color defCol = new Color(baseDefCol.r, baseDefCol.g, baseDefCol.b, baseDefCol.a * underAlpha);
                        DrawToothedTacticalLine(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, uiScale, clipOrigin, localBounds, snap.DefX0, snap.DefZ0, snap.DefX1, snap.DefZ1, snap.DefDirX, snap.DefDirZ, isZoomedIn, defCol, dashed: snap.DefBreached);
                    }

                    // Underlayer 2: Hatched / Crosshatched Danger & Smoke Zones (#33/#35)
                    if (iconTexs != null && snap.Zones != null && snap.ZoneCount > 0)
                    {
                        int zCount = Math.Min(snap.ZoneCount, snap.Zones.Length);
                        for (int i = 0; i < zCount; i++)
                        {
                            ref readonly HqMapZoneEntry z = ref snap.Zones[i];
                            if (!TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(z.X, 0f, z.Z), uiScale, out Vector2 zGui))
                                continue;

                            Vector2 zLocal = zGui - clipOrigin;
                            float worldR = Mathf.Clamp(z.Radius, 12f, 55f);
                            float screenRad = 22f;
                            if (TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(z.X + worldR, 0f, z.Z), uiScale, out Vector2 rGui))
                                screenRad = Mathf.Clamp((rGui - zGui).magnitude, 15f, 62f);

                            float sizePx = screenRad * 2.0f;
                            if (zLocal.x + screenRad < localBounds.xMin || zLocal.x - screenRad > localBounds.xMax ||
                                zLocal.y + screenRad < localBounds.yMin || zLocal.y - screenRad > localBounds.yMax)
                            {
                                continue;
                            }

                            if (z.Kind == HqMapZoneKind.ArtilleryBarrage)
                            {
                                Color softArty = new Color(HqColArtyZone.r, HqColArtyZone.g, HqColArtyZone.b, HqColArtyZone.a * underAlpha);
                                bool insideFull =
                                    zLocal.x - screenRad >= localBounds.xMin &&
                                    zLocal.x + screenRad <= localBounds.xMax &&
                                    zLocal.y - screenRad >= localBounds.yMin &&
                                    zLocal.y + screenRad <= localBounds.yMax;
                                if (insideFull)
                                {
                                    DrawMapAtlasSprite(iconTexs, zLocal, sizePx, 0f, TexIdxDangerHatched, softArty);
                                    DrawMapAtlasSprite(iconTexs, zLocal, sizePx, 90f, TexIdxDangerHatched, softArty);
                                }
                                if (isZoomedIn && localBounds.Contains(zLocal))
                                {
                                    Vector2 artyBadgePos = AdjustMapBadgeForPlayerClearance(new Vector2(zLocal.x, zLocal.y - screenRad * 0.25f), hasPlayerLocal, playerLocal, localBounds);
                                    DrawMapBadge(artyBadgePos, localBounds, "ARTY", HqColArtyZone, 42f);
                                }
                            }
                            else if (z.Kind == HqMapZoneKind.DangerHotspot)
                            {
                                Color softDanger = new Color(HqColDangerZone.r, HqColDangerZone.g, HqColDangerZone.b, HqColDangerZone.a * underAlpha);
                                DrawMapAtlasSprite(iconTexs, zLocal, sizePx, 0f, TexIdxDangerHatched, softDanger);
                            }
                            else
                            {
                                Color softSmoke = new Color(HqColSmokeZone.r, HqColSmokeZone.g, HqColSmokeZone.b, HqColSmokeZone.a * underAlpha);
                                DrawMapAtlasSprite(iconTexs, zLocal, sizePx, 0f, TexIdxDashedCircle, softSmoke);
                                if (isZoomedIn && localBounds.Contains(zLocal))
                                {
                                    Vector2 smkBadgePos = AdjustMapBadgeForPlayerClearance(new Vector2(zLocal.x, zLocal.y - screenRad * 0.25f), hasPlayerLocal, playerLocal, localBounds);
                                    DrawMapBadge(smkBadgePos, localBounds, "SMK", HqColSmokeZone, 38f);
                                }
                            }
                        }
                    }

                    // Underlayer 3: Unconfirmed Enemy Acoustic Contacts (#42 ?)
                    if (snap.Contacts != null && snap.ContactCount > 0)
                    {
                        int cCount = Math.Min(snap.ContactCount, snap.Contacts.Length);
                        for (int i = 0; i < cCount; i++)
                        {
                            ref readonly HqMapContactEntry ct = ref snap.Contacts[i];
                            if (!TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(ct.X, 0f, ct.Z), uiScale, out Vector2 cGui))
                                continue;

                            Vector2 cLocal = cGui - clipOrigin;
                            if (!localBounds.Contains(cLocal))
                                continue;

                            if (iconTexs != null)
                                DrawMapAtlasSprite(iconTexs, cLocal, isZoomedIn ? 24f : 20f, 0f, TexIdxDashedCircle, HqColContactQ);
                            DrawMapAlertGlyph(cLocal, localBounds, "?", HqColContactQ, 14f);
                        }
                    }

                    if (!isZoomedIn)
                    {
                        int clusterCount = BuildMacroCommanderClusters(snap.Squads, snap.SquadCount, _hqMacroClusters);
                        for (int i = 0; i < clusterCount; i++)
                        {
                            ref readonly HqMacroCluster mc = ref _hqMacroClusters[i];
                            if (!TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(mc.AvgX, 0f, mc.AvgZ), uiScale, out Vector2 fromGui))
                                continue;

                            Vector2 localFrom = fromGui - clipOrigin;
                            Color roleCol = GetHqRoleColor(mc.Role);
                            float dx = mc.AvgTargetX - mc.AvgX;
                            float dz = mc.AvgTargetZ - mc.AvgZ;
                            Vector2 toGui = default;
                            bool hasRoute = (dx * dx + dz * dz) >= 100f &&
                                TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(mc.AvgTargetX, 0f, mc.AvgTargetZ), uiScale, out toGui);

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

                                if (mc.MemberCount >= 2 || mc.HasPinned)
                                {
                                    string roleWord = GetHqRoleBadge(mc.Role);
                                    string badge = mc.MemberCount >= 2
                                        ? $"{mc.MemberCount}x {roleWord}"
                                        : roleWord;
                                    Vector2 badgePos = AdjustMapBadgeForPlayerClearance(new Vector2(localFrom.x, localFrom.y + 11f), hasPlayerLocal, playerLocal, localBounds);
                                    DrawMapBadge(badgePos, localBounds, badge, roleCol, mc.MemberCount >= 2 ? 58f : 48f);
                                }
                                if (mc.HasPinned)
                                    DrawMapAlertGlyph(new Vector2(localFrom.x + 11f, localFrom.y - 11f), localBounds, "!", HqColPinnedAlert, 14f);
                            }
                        }
                    }
                    else
                    {
                        int drawCount = Math.Min(snap.SquadCount, snap.Squads.Length);
                        for (int i = 0; i < drawCount; i++)
                        {
                            ref readonly HqMapNetSquadEntry e = ref snap.Squads[i];
                            if (!TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(e.X, 0f, e.Z), uiScale, out Vector2 fromGui))
                                continue;

                            Vector2 localFrom = fromGui - clipOrigin;
                            Color roleCol = GetHqRoleColor(e.Role);
                            float dx = e.TargetX - e.X;
                            float dz = e.TargetZ - e.Z;
                            Vector2 toGui = default;
                            bool hasRoute = (dx * dx + dz * dz) >= 100f &&
                                TryProjectWorldPosToActiveMap(useTopoMap, mm, topoContentRt, topoUiCam, topoMapRect, new Vector3(e.TargetX, 0f, e.TargetZ), uiScale, out toGui);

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
                                Vector2 badgePos = AdjustMapBadgeForPlayerClearance(new Vector2(localFrom.x, localFrom.y + 10f), hasPlayerLocal, playerLocal, localBounds);
                                DrawMapBadge(badgePos, localBounds, badge, roleCol, badge.Length > 7 ? 74f : 52f);
                                if (e.IsPinned)
                                    DrawMapAlertGlyph(new Vector2(localFrom.x + 11f, localFrom.y - 11f), localBounds, "!", HqColPinnedAlert, 14f);
                            }
                        }
                    }

                    if (hasPlayerLocal)
                        DrawLocalPlayerMapLocator(playerLocal, playerFwdLocal, localBounds);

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
                    _activeGuiClipOrigin = Vector2.zero;
                    _activeGuiScale = 1.0f;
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
