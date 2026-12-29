using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free entitlement gating policies for Easy Red 2 DLC ownership enforcement
    /// across campaign catalog visibility, mission selection, playlists, Instant Action, and loading.
    /// Fails closed whenever a required DLC check cannot be verified.
    /// </summary>
    public static class MissionEntitlementPolicy
    {
        public static bool ShouldIncludeCampaignInCatalog(bool campaignDlcOwned, bool hiddenIfNotOwned)
        {
            return campaignDlcOwned || !hiddenIfNotOwned;
        }

        public static bool EvaluateDlcRequirementOwned(
            int requiredDlcValue,
            bool nativeOwnDlcResult,
            bool branchAvailableResult,
            bool queryThrew)
        {
            if (requiredDlcValue == 0)
                return true;

            return !queryThrew && nativeOwnDlcResult && branchAvailableResult;
        }

        public static bool EvaluateBattleEntitlement(
            bool campaignDlcOwned,
            bool battleDataLoaded,
            bool battleOwnDlcsResult,
            bool vanillaCampaignDlcOwned,
            bool mapDlcOwned,
            bool queryThrew)
        {
            if (!campaignDlcOwned || queryThrew || !battleDataLoaded)
                return false;

            return battleOwnDlcsResult && vanillaCampaignDlcOwned && mapDlcOwned;
        }

        public static bool CanSelectOrQueueBattle(bool battleDlcOwned, bool hasBattleRef)
        {
            return hasBattleRef && battleDlcOwned;
        }

        public static bool CanLaunchSingleOrCampaignFromHere(
            bool hasChosenBattle,
            bool chosenBattleDlcOwned,
            bool canControlMatch)
        {
            return canControlMatch && hasChosenBattle && chosenBattleDlcOwned;
        }

        public static bool ShouldSkipBackgroundPreload(bool campaignDlcOwned)
        {
            return !campaignDlcOwned;
        }

        public static string FormatDlcDisplayName(string rawEnumName)
        {
            if (string.IsNullOrWhiteSpace(rawEnumName))
                return "Required DLC";

            string trimmed = rawEnumName.Trim();
            if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
                return "Required DLC";
            if (string.Equals(trimmed, "Stalingrad", StringComparison.OrdinalIgnoreCase))
                return "Stalingrad";
            if (string.Equals(trimmed, "Normandy", StringComparison.OrdinalIgnoreCase))
                return "Normandy";
            if (string.Equals(trimmed, "Ardennes", StringComparison.OrdinalIgnoreCase))
                return "Ardennes";
            if (string.Equals(trimmed, "ShanghaiNanking", StringComparison.OrdinalIgnoreCase))
                return "Shanghai-Nanking";
            if (string.Equals(trimmed, "Hungary", StringComparison.OrdinalIgnoreCase))
                return "Hungary";
            if (string.Equals(trimmed, "PrivateTesting", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "PrivateTestingWIP", StringComparison.OrdinalIgnoreCase))
                return "Private Testing";

            return trimmed;
        }

        public const int DefaultFallbackUnitCap = 32;
        public const float MinBotScale = 0.25f;
        public const float MaxBotScale = 3.00f;
        public const float MinSideBias = -0.40f;
        public const float MaxSideBias = 0.40f;

        /// <summary>
        /// Only mark a catalog entry's unit counts as resolved when both sides loaded positive counts.
        /// Prevents failed/deferred loads from locking in zero defaults and falling back to biased match caps.
        /// </summary>
        public static bool ShouldMarkUnitCountsResolved(int defaultMaxAllies, int defaultMaxAxis)
        {
            return defaultMaxAllies > 0 && defaultMaxAxis > 0;
        }

        /// <summary>
        /// Resolves unscaled base Allies/Axis unit counts in strict priority order:
        /// 1. Resolved BattleData default counts (defaultMaxAllies / defaultMaxAxis)
        /// 2. Unbiased proportional reference counts (proportionalAlliesRefValue / proportionalAxisRefValue)
        /// 3. Neutral fallback (32 / 32)
        /// Never reads biased maxAllies/maxAxis caps so skewed side-balance ratios cannot propagate.
        /// </summary>
        public static void ResolveBaseUnitCounts(
            int resolvedDefaultAllies,
            int resolvedDefaultAxis,
            int propRefAllies,
            int propRefAxis,
            out int baseAllies,
            out int baseAxis)
        {
            if (resolvedDefaultAllies > 0 && resolvedDefaultAxis > 0)
            {
                baseAllies = resolvedDefaultAllies;
                baseAxis = resolvedDefaultAxis;
                return;
            }

            if (propRefAllies > 0 && propRefAxis > 0)
            {
                baseAllies = propRefAllies;
                baseAxis = propRefAxis;
                return;
            }

            baseAllies = DefaultFallbackUnitCap;
            baseAxis = DefaultFallbackUnitCap;
        }

        /// <summary>
        /// Computes scaled Allies/Axis unit caps from unbiased base counts, bot scale, side bias, and per-side cap.
        /// </summary>
        public static void ComputeScaledUnitCounts(
            int baseAllies,
            int baseAxis,
            float botScale,
            float alliesBias,
            int maxUnitsPerSide,
            out short scaledAllies,
            out short scaledAxis)
        {
            float clampedScale = ClampFloat(botScale, MinBotScale, MaxBotScale);
            float clampedBias = ClampFloat(alliesBias, MinSideBias, MaxSideBias);
            float alliesMult = clampedScale * (1.0f + clampedBias);
            float axisMult = clampedScale * (1.0f - clampedBias);
            int cap = maxUnitsPerSide > 0 ? Math.Min(maxUnitsPerSide, short.MaxValue) : 500;

            int rawAllies = (int)Math.Round(Math.Max(1, baseAllies) * alliesMult, MidpointRounding.ToEven);
            int rawAxis = (int)Math.Round(Math.Max(1, baseAxis) * axisMult, MidpointRounding.ToEven);
            scaledAllies = (short)ClampInt(rawAllies, 1, cap);
            scaledAxis = (short)ClampInt(rawAxis, 1, cap);
        }

        /// <summary>
        /// Infers the applied side-balance bias from current max caps relative to unbiased base counts.
        /// Returns 0 when mission-default proportions are intact (including asymmetric missions like 50 vs 70).
        /// </summary>
        public static float InferSideBiasFromCaps(int maxAllies, int maxAxis, int baseAllies, int baseAxis)
        {
            if (maxAllies <= 0 || maxAxis <= 0 || baseAllies <= 0 || baseAxis <= 0)
                return 0f;

            float ratioAllies = (float)maxAllies / baseAllies;
            float ratioAxis = (float)maxAxis / baseAxis;
            float sum = ratioAllies + ratioAxis;
            if (sum <= 0.0001f)
                return 0f;

            float rawBias = (ratioAllies - ratioAxis) / sum;
            if (Math.Abs(rawBias) < 0.025f)
                return 0f;

            float snapped = (float)Math.Round(rawBias * 20f, MidpointRounding.AwayFromZero) / 20f;
            return ClampFloat(snapped, MinSideBias, MaxSideBias);
        }

        /// <summary>
        /// Pure state transition for detecting when a brand-new MatchData session starts from the Main Menu,
        /// without wiping Map Picker side-balance or bot-scale during mid-playlist or MP room transitions.
        /// </summary>
        public static bool ShouldResetSessionBalanceState(
            bool inBattle,
            bool onMainMenu,
            bool isMpSwitching,
            bool hasBattleLoader,
            long currentMatchDataPtr,
            long lastMatchDataPtr,
            bool sawMainMenuSinceLastBattle,
            out bool nextSawMainMenu)
        {
            nextSawMainMenu = sawMainMenuSinceLastBattle;

            if (!inBattle)
            {
                if (onMainMenu && !isMpSwitching && !hasBattleLoader)
                    nextSawMainMenu = true;
                return false;
            }

            if (currentMatchDataPtr == 0)
                return false;

            bool freshMatchInstance = lastMatchDataPtr != 0 && currentMatchDataPtr != lastMatchDataPtr && !isMpSwitching;
            if (sawMainMenuSinceLastBattle || freshMatchInstance)
            {
                nextSawMainMenu = false;
                return true;
            }

            return false;
        }

        public static string FormatSideBalanceLabel(float alliesBias)
        {
            int biasPct = (int)Math.Round(ClampFloat(alliesBias, MinSideBias, MaxSideBias) * 100f);
            if (biasPct == 0)
                return "Mission Default (0%)";
            return biasPct > 0 ? $"Allies +{biasPct}%" : $"Axis +{-biasPct}%";
        }

        public static string FormatActiveBiasIndicator(float alliesBias)
        {
            int biasPct = (int)Math.Round(ClampFloat(alliesBias, MinSideBias, MaxSideBias) * 100f);
            if (biasPct == 0)
                return string.Empty;
            string sideText = biasPct > 0 ? $"Allies +{biasPct}%" : $"Axis +{-biasPct}%";
            return $"Side Bias: {sideText} (Tab 2)";
        }

        private static float ClampFloat(float value, float min, float max)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                return min;
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }
    }
}
