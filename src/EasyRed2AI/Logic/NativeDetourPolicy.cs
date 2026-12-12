using System;

namespace EasyRed2HumanAI.Logic
{
    /// <summary>
    /// Pure, engine-free policy helpers governing Win64 NativeDetours auto-yielding,
    /// legacy mod-loader safety enforcement, and startup diagnostics formatting.
    /// </summary>
    public static class NativeDetourPolicy
    {
        public static bool ShouldAutoYieldNativeDetoursForTier(int compatModTierValue)
        {
            return compatModTierValue == 2 || compatModTierValue == 3;
        }

        public static bool ShouldAllowNativeDetours(bool configEnabled, bool autoCompatYielded, bool isLegacyRuntime)
        {
            return !isLegacyRuntime && configEnabled && !autoCompatYielded;
        }

        public static string FormatLoaderVersionLabel(string rawInformationalVersion, bool isLegacyRuntime)
        {
            string trimmed = rawInformationalVersion != null ? rawInformationalVersion.Trim() : string.Empty;
            int plusIdx = trimmed.IndexOf('+');
            if (plusIdx >= 0)
                trimmed = trimmed.Substring(0, plusIdx).Trim();

            if (string.IsNullOrEmpty(trimmed))
                return isLegacyRuntime ? "unknown [legacy]" : "unknown";

            if (isLegacyRuntime && !trimmed.EndsWith("[legacy]", StringComparison.OrdinalIgnoreCase))
                return trimmed + " [legacy]";

            return trimmed;
        }

        public static string FormatNativeDetourStatus(
            bool allowNativeDetours,
            bool isYieldedByCompat,
            bool isLegacyRuntime,
            string yieldReason)
        {
            if (isLegacyRuntime)
            {
                return string.IsNullOrWhiteSpace(yieldReason)
                    ? "disabled [legacy]"
                    : $"disabled [{yieldReason.Trim()}]";
            }

            if (isYieldedByCompat)
            {
                return string.IsNullOrWhiteSpace(yieldReason)
                    ? "auto-yielded"
                    : $"auto-yielded [{yieldReason.Trim()}]";
            }

            return allowNativeDetours ? "ON" : "OFF";
        }

        public static string FormatCompactOwnerList(string rawOwners, int maxOwners = 2)
        {
            if (string.IsNullOrWhiteSpace(rawOwners))
                return string.Empty;

            int limit = maxOwners < 1 ? 1 : maxOwners;
            string[] parts = rawOwners.Split(new[] { " + " }, StringSplitOptions.RemoveEmptyEntries);
            int total = 0;
            string first = null;
            string second = null;
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (string.IsNullOrEmpty(p))
                    continue;
                total++;
                if (total == 1)
                    first = p;
                else if (total == 2)
                    second = p;
            }

            if (total == 0)
                return string.Empty;
            if (total == 1 || limit == 1)
                return total > 1 ? $"{first} (+{total - 1} more)" : first;
            if (total == 2)
                return $"{first} + {second}";
            if (limit == 2)
                return $"{first} + {second} (+{total - 2} more)";

            var sb = new System.Text.StringBuilder(rawOwners.Length);
            int shown = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (string.IsNullOrEmpty(p))
                    continue;
                if (shown < limit)
                {
                    if (shown > 0) sb.Append(" + ");
                    sb.Append(p);
                    shown++;
                }
            }
            if (total > shown)
                sb.Append($" (+{total - shown} more)");
            return sb.ToString();
        }
    }
}
