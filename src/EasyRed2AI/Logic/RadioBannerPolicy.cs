using System;

namespace EasyRed2HumanAI.Logic
{
    public enum RadioBannerCategory : byte
    {
        Squad = 0,
        Attack = 1,
        Flank = 2,
        Defend = 3,
        Retreat = 4,
        RadioLost = 5,
        Danger = 6
    }

    public enum RadioBannerImportance : byte
    {
        Ambient = 0,
        Tactical = 1,
        Urgent = 2
    }

    /// <summary>
    /// Formats HQ and squad radio notices into color-coded 2-line headlines:
    /// subtle context on the smaller top line (<c>child 0</c>) and bold semantic
    /// colors on the large main headline (<c>child 1</c>), plus 3-tier verbosity gating.
    /// </summary>
    public static class RadioBannerPolicy
    {
        public static bool ShouldShowBanner(RadioBannerImportance importance, int mode)
        {
            if (mode == 1)
                return importance >= RadioBannerImportance.Urgent;
            if (mode == 2)
                return true;
            return importance >= RadioBannerImportance.Tactical;
        }

        public static void FormatBanner(
            string rawMessage,
            bool isUrgentDanger,
            out string coloredKicker,
            out string coloredHeadline,
            out string plainHeadline,
            out RadioBannerCategory category,
            out RadioBannerImportance importance)
        {
            string trimmed = string.IsNullOrWhiteSpace(rawMessage) ? string.Empty : rawMessage.Trim();
            bool fromSquad = StartsWithIgnoreCase(trimmed, "Squad Radio:") ||
                             StartsWithIgnoreCase(trimmed, "Squad Order:") ||
                             StartsWithIgnoreCase(trimmed, "Chain of Command:") ||
                             StartsWithIgnoreCase(trimmed, "Command Succession:") ||
                             StartsWithIgnoreCase(trimmed, "Field Radio:");

            string body = StripKnownPrefixes(trimmed);
            body = StripTrailingNotes(body);
            string upper = body.ToUpperInvariant();

            string kickerText;
            string kickerHex = "#CBD5E1";
            string headlineHex;
            string cleanHeadline;

            if (isUrgentDanger ||
                ContainsAny(upper, "DANGER", "BARRAGE", "FIRE MISSION", "ARTILLERY", "FRIENDLY FIRE", "INCOMING", "CLEAR THE", "CLEAR AREA"))
            {
                category = RadioBannerCategory.Danger;
                importance = RadioBannerImportance.Urgent;
                kickerHex = "#FFD6D6";
                headlineHex = "#FF2E2E";
                kickerText = "FRIENDLY ARTILLERY";
                cleanHeadline = ShortenHeadline(ReplaceFirstWord(upper, "DANGER CLOSE —", ""), 42);
                if (string.IsNullOrEmpty(cleanHeadline) || !ContainsIgnoreCase(cleanHeadline, "DANGER"))
                    cleanHeadline = "DANGER CLOSE — CLEAR AREA";
            }
            else if (ContainsAny(upper, "RADIOMAN DOWN", "CUT OFF", "OUT OF FRIENDLY RELAY", "BALKED"))
            {
                if (ContainsIgnoreCase(upper, "RADIOMAN DOWN") && ContainsIgnoreCase(upper, "RELAY"))
                {
                    category = RadioBannerCategory.Defend;
                    importance = RadioBannerImportance.Ambient;
                    headlineHex = "#FFC400";
                    kickerText = "SQUAD RADIO";
                    cleanHeadline = "RADIOMAN DOWN — ON RELAY";
                }
                else
                {
                    category = RadioBannerCategory.RadioLost;
                    headlineHex = "#FF9500";
                    if (ContainsIgnoreCase(upper, "BALKED"))
                    {
                        importance = RadioBannerImportance.Ambient;
                        kickerText = "HQ RADIO";
                        cleanHeadline = "ORDER HELD — CURRENT AXIS";
                    }
                    else if (ContainsIgnoreCase(upper, "OUT OF FRIENDLY RELAY"))
                    {
                        importance = RadioBannerImportance.Urgent;
                        kickerText = "COMMAND NET";
                        cleanHeadline = "RADIO LOST — OUT OF RELAY";
                    }
                    else
                    {
                        importance = RadioBannerImportance.Urgent;
                        kickerText = "COMMAND NET";
                        cleanHeadline = "RADIO LOST — NO HQ LINK";
                    }
                }
            }
            else if (ContainsAny(upper, "RETREAT", "FALL BACK", "FALLBACK", "WITHDRAW", "PULL BACK", "WIPED OUT"))
            {
                category = RadioBannerCategory.Retreat;
                importance = RadioBannerImportance.Urgent;
                headlineHex = "#FF4D4D";
                if (ContainsIgnoreCase(upper, "WIPED OUT"))
                {
                    kickerText = "FIELD RADIO";
                    cleanHeadline = ShortenHeadline(
                        upper.Replace("SQUAD WIPED OUT — ", "").Replace("YOUR SQUAD WAS WIPED OUT — ", "SQUAD WIPED — "),
                        42);
                    if (!ContainsIgnoreCase(cleanHeadline, "WIPED"))
                        cleanHeadline = "SQUAD WIPED — " + cleanHeadline;
                }
                else
                {
                    kickerText = fromSquad ? "SQUAD ORDER" : "HQ ORDER";
                    cleanHeadline = ShortenHeadline(
                        upper.Replace("RETREAT TO FRIENDLY LINES — ", "FALL BACK — "),
                        42);
                    if (!ContainsAny(cleanHeadline, "RETREAT", "FALL BACK", "WITHDRAW"))
                        cleanHeadline = "FALL BACK — " + cleanHeadline;
                }
            }
            else if (ContainsAny(upper, "FLANK", "SMOKE", "PINCER", "ENVELOP", "SCREEN", "SHIFT ATTACK AXIS", "BYPASS"))
            {
                category = RadioBannerCategory.Flank;
                headlineHex = "#22D3FF";
                bool isAmbientSupport = ContainsIgnoreCase(upper, "SUPPORT YOUR POSITION") || ContainsIgnoreCase(upper, "SMOKE");
                importance = isAmbientSupport ? RadioBannerImportance.Ambient : RadioBannerImportance.Tactical;
                kickerText = ContainsIgnoreCase(upper, "SMOKE")
                    ? "HQ SUPPORT"
                    : (ContainsIgnoreCase(upper, "SUPPORT YOUR POSITION") ? "ALLY FLANK" : (fromSquad ? "SQUAD ORDER" : "HQ ORDER"));
                cleanHeadline = ShortenHeadline(
                    upper
                        .Replace("ORDER AVAILABLE — ", "")
                        .Replace("HEAVY FIRE ACROSS LINE — ", "")
                        .Replace("FRIENDLY ELEMENT MIA — ", "")
                        .Replace(" ENEMY CONTACT TO SUPPORT YOUR POSITION", " FLANKING ENEMY"),
                    42);
            }
            else if (ContainsAny(upper, "RECONNECTED", "RECOVERED A FIELD RADIO", "BACK IN FRIENDLY RELAY"))
            {
                category = RadioBannerCategory.Attack;
                importance = RadioBannerImportance.Tactical;
                headlineHex = "#2EE86C";
                kickerText = "COMMAND NET";
                cleanHeadline = ContainsIgnoreCase(upper, "RELAY")
                    ? "RADIO RESTORED — RELAY LIVE"
                    : "RADIO LINK RESTORED";
            }
            else if (ContainsAny(upper, "ATTACK", "ASSAULT", "PUSH", "SEIZE", "PRESS", "CAPTURE", "CHARGE", "BREAKTHROUGH", "COUNTERATTACK"))
            {
                category = RadioBannerCategory.Attack;
                headlineHex = "#2EE86C";
                bool isAmbientCopy = ContainsIgnoreCase(upper, "COPY —") || ContainsIgnoreCase(upper, "ENEMY DEFENSE SOFTENING");
                importance = isAmbientCopy ? RadioBannerImportance.Ambient : RadioBannerImportance.Tactical;
                kickerText = ContainsIgnoreCase(upper, "COPY —") ? "HQ RADIO" : (fromSquad ? "SQUAD ORDER" : "HQ ORDER");
                cleanHeadline = ShortenHeadline(
                    upper
                        .Replace("COPY — ", "")
                        .Replace("ENEMY DEFENSE SOFTENING — ", "")
                        .Replace("ORDER AVAILABLE — ", ""),
                    42);
            }
            else if (ContainsAny(upper, "DEFEND", "HOLD", "DIG IN", "FORTIFY", "RALLY", "REINFORCE THREATENED", "REGROUP", "STANDBY"))
            {
                category = RadioBannerCategory.Defend;
                importance = RadioBannerImportance.Tactical;
                headlineHex = "#FFC400";
                kickerText = fromSquad ? "SQUAD ORDER" : "HQ ORDER";
                cleanHeadline = ShortenHeadline(
                    upper
                        .Replace("DEFENSE BUCKLING — ", "")
                        .Replace("ORDER AVAILABLE — ", ""),
                    42);
            }
            else
            {
                category = RadioBannerCategory.Squad;
                headlineHex = "#8CE99A";
                if (ContainsIgnoreCase(upper, "ACTING SQUAD LEADER"))
                {
                    importance = RadioBannerImportance.Urgent;
                    kickerText = "SQUAD COMMAND";
                    cleanHeadline = "YOU ARE SQUAD LEADER";
                }
                else if (ContainsIgnoreCase(upper, "STEPPED UP TO LEAD"))
                {
                    importance = RadioBannerImportance.Ambient;
                    kickerText = "SQUAD COMMAND";
                    cleanHeadline = ShortenHeadline(upper.Replace(" STEPPED UP TO LEAD", " NOW LEADS"), 42);
                }
                else if (ContainsIgnoreCase(upper, "LINKED UP"))
                {
                    importance = RadioBannerImportance.Ambient;
                    kickerText = "SQUAD";
                    cleanHeadline = ShortenHeadline(
                        upper
                            .Replace("LINKED UP — ", "")
                            .Replace("STRAGGLER ", "ALLY "),
                        42);
                }
                else if (ContainsIgnoreCase(upper, "NEW SQUAD OBJECTIVE"))
                {
                    importance = RadioBannerImportance.Tactical;
                    kickerText = "SQUAD OBJECTIVE";
                    cleanHeadline = ShortenHeadline(upper.Replace("NEW SQUAD OBJECTIVE — ", ""), 42);
                }
                else if (ContainsIgnoreCase(upper, "MOVING TO SUPPORT"))
                {
                    importance = RadioBannerImportance.Ambient;
                    kickerText = "RADIO NET";
                    cleanHeadline = ShortenHeadline(upper.Replace(" MOVING TO SUPPORT YOUR POSITION", " SUPPORTING YOU"), 42);
                }
                else
                {
                    importance = RadioBannerImportance.Ambient;
                    kickerText = fromSquad ? "SQUAD RADIO" : "HQ RADIO";
                    cleanHeadline = ShortenHeadline(upper, 42);
                }
            }

            if (string.IsNullOrEmpty(cleanHeadline))
                cleanHeadline = "RADIO UPDATE";

            plainHeadline = cleanHeadline;
            coloredKicker = "<color=" + kickerHex + ">" + kickerText + "</color>";
            coloredHeadline = "<color=" + headlineHex + ">" + cleanHeadline + "</color>";
        }

        private static string StripKnownPrefixes(string s)
        {
            string[] prefixes =
            {
                "HQ Command Net:",
                "HQ Radio:",
                "HQ:",
                "Squad Radio:",
                "Squad Order:",
                "Chain of Command:",
                "Command Succession:",
                "Command Net:",
                "Radio Net:",
                "Field Radio:"
            };

            for (int i = 0; i < prefixes.Length; i++)
            {
                string p = prefixes[i];
                if (StartsWithIgnoreCase(s, p))
                    return s.Substring(p.Length).Trim();
            }
            return s;
        }

        private static string StripTrailingNotes(string s)
        {
            string[] tails =
            {
                " (squad ordered)",
                " (reassigning net)",
                " (Loot a radio or stay near friendly squads)",
                " [Radial]"
            };

            string res = s;
            for (int i = 0; i < tails.Length; i++)
            {
                string t = tails[i];
                int idx = res.IndexOf(t, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                    res = (res.Substring(0, idx) + res.Substring(idx + t.Length)).Trim();
            }
            return res.TrimEnd('!', '.');
        }

        private static string ShortenHeadline(string upper, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(upper))
                return string.Empty;

            string s = upper.Trim();
            while (s.IndexOf("  ", StringComparison.Ordinal) >= 0)
                s = s.Replace("  ", " ");

            if (s.Length <= maxChars)
                return s;

            int cut = s.LastIndexOf(' ', maxChars);
            if (cut < maxChars / 2)
                cut = maxChars;
            return s.Substring(0, cut).TrimEnd('-', ' ', '—');
        }

        private static string ReplaceFirstWord(string text, string prefix, string replacement)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return replacement + text.Substring(prefix.Length).Trim();
            return text;
        }

        private static bool StartsWithIgnoreCase(string text, string prefix)
            => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        private static bool ContainsIgnoreCase(string text, string needle)
            => text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool ContainsAny(string text, params string[] needles)
        {
            for (int i = 0; i < needles.Length; i++)
            {
                if (text.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
