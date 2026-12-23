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

        public static bool HasExternalNativeJumpPrologue(byte b0, byte b1, byte b10, byte b11, byte b12)
        {
            if (b0 == 0xE9)
                return true;
            if (b0 == 0xFF && b1 == 0x25)
                return true;
            if (b0 == 0x48 && b1 == 0xB8 && b10 == 0xFF && b11 == 0xE0)
                return true;
            if (b0 == 0x49 && b1 == 0xBA && b10 == 0x41 && b11 == 0xFF && b12 == 0xE2)
                return true;
            if (b0 == 0x49 && b1 == 0xBB && b10 == 0x41 && b11 == 0xFF && b12 == 0xE3)
                return true;
            return false;
        }

        public static bool IsRealismOverhaulPluginFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return false;
            string name = fileName.Trim();
            if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                return false;
            return name.IndexOf("realismoverhaul", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("er2realismfixesnoverhaul", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsUserTrustedCompanionGuid(string trustedGuidsCsv, string pluginGuid)
        {
            if (string.IsNullOrWhiteSpace(trustedGuidsCsv) || string.IsNullOrWhiteSpace(pluginGuid))
                return false;

            string target = pluginGuid.Trim();
            int len = trustedGuidsCsv.Length;
            int start = 0;
            for (int i = 0; i <= len; i++)
            {
                if (i < len && trustedGuidsCsv[i] != ',' && trustedGuidsCsv[i] != ';' && trustedGuidsCsv[i] != '\n' && trustedGuidsCsv[i] != '\r')
                    continue;

                int segStart = start;
                int segEnd = i;
                while (segStart < segEnd && char.IsWhiteSpace(trustedGuidsCsv[segStart])) segStart++;
                while (segEnd > segStart && char.IsWhiteSpace(trustedGuidsCsv[segEnd - 1])) segEnd--;
                int segLen = segEnd - segStart;
                if (segLen == target.Length &&
                    string.Compare(trustedGuidsCsv, segStart, target, 0, segLen, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    return true;
                }
                start = i + 1;
            }
            return false;
        }
    }
}
