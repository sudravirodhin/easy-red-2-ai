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
            bool isHumanPlayer = AiCore.IsAnyHumanPlayerSoldier(s);
            if (isHumanPlayer)
                _specSb.Append("  [PLAYER]");
            if (!isHumanPlayer && s.IsSquadLeader() && classLabel.IndexOf("Leader", StringComparison.OrdinalIgnoreCase) < 0)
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

    }
}
