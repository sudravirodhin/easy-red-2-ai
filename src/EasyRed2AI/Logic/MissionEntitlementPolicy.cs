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
    }
}
