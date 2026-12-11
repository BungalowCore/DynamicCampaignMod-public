using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1g-2: the relief/promotion/outcome papers as the game's naval message) The heading of a paper laid out as the
    // game's own campaign events on paper (its Pacific Strike Task Force's message traffic: "NAVAL MESSAGE", the classification between
    // stars, the department; under a double rule the precedence and its date-time group on the left, the routing line on the right; then the
    // FM / TO / INFO / SUBJ grid, the classification and BT before the text, BT and the message number after it). Pure: the pieces as text, the
    // same paper always numbered alike (seeded from what it is). Laid out by BriefingPaper.Paper and the career papers (UI/Honours).
    internal static class NavalMessage
    {
        public const string Title = "NAVAL MESSAGE";
        public const string Flash = "FLASH", Immediate = "IMMEDIATE", Priority = "PRIORITY", Routine = "ROUTINE";
        public const string Secret = "SECRET", Confidential = "CONFIDENTIAL", Unclassified = "UNCLASSIFIED";
        // The message's end and its start (the "break" around the text).
        public const string Break = "BT";

        // "*******S E C R E T*******", as the game's papers print it between the title and the department (fewer stars on a narrower paper).
        public static string Banner(string classification, int stars = 7)
        {
            string row = new string('*', Math.Max(0, stars));
            return $"{row}{string.Join(" ", (classification ?? Secret).ToUpperInvariant().Where(c => c != ' ').Select(c => c.ToString()))}{row}";
        }

        // The precedence's prosign: Z flash, O immediate, P priority, R routine.
        public static string Prosign(string precedence) => (precedence ?? Priority).ToUpperInvariant() switch
        {
            Flash => "Z",
            Immediate => "O",
            Routine => "R",
            _ => "P",
        };

        // A date-time group as the game's papers print it: "192200Z JUL 85".
        public static string Dtg(DateTime at) =>
            $"{at.ToString("ddHHmm", CultureInfo.InvariantCulture)}Z {at.ToString("MMM", CultureInfo.InvariantCulture).ToUpperInvariant()} {at.ToString("yy", CultureInfo.InvariantCulture)}";

        // The mod's written date-time group ("141820ZJUN72", ContactBriefing.Dtg) spaced as the paper prints it; any other text as it is.
        public static string Spaced(string dtg)
        {
            Match m = Regex.Match(dtg ?? "", @"^(\d{6}Z)([A-Z]{3})(\d{2})$");
            return m.Success ? $"{m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value}" : dtg ?? "";
        }

        // The precedence's line under the rule: "O 192200Z JUL 85".
        public static string PrecedenceLine(string precedence, string dtg) => $"{Prosign(precedence)} {Spaced(dtg)}".Trim();

        // The message's number (1000-9999), the same for the same paper.
        public static int Serial(string key) => 1000 + (int)((uint)Story.Hash($"message/{key}") % 9000);

        // The routing line on the right ("ZYUW RAYOC0777 2002200" on the game's): the operating signal, a station of four letters seeded by
        // the sender, the serial, the day of the year and the time; empty without a time.
        public static string Routing(string from, string key, DateTime? at)
        {
            if (at is not DateTime when || when == default)
                return "";
            uint seed = (uint)Story.Hash($"station/{from}");
            string station = new string(Enumerable.Range(0, 4).Select(i => (char)('A' + (int)(seed >> (i * 5) & 31) % 26)).ToArray());
            return $"ZYUW R{station}{Serial(key):0000} {when.DayOfYear:000}{when.ToString("HHmm", CultureInfo.InvariantCulture)}";
        }

        // The department printed on the right of the title: the US Navy's "NAVY DEPARTMENT", another navy its name.
        public static string Department(string navyId, string navyName) =>
            navyId == "usn" ? "NAVY DEPARTMENT" : !string.IsNullOrWhiteSpace(navyName) ? navyName.ToUpperInvariant() : "NAVAL STAFF";

        // A numbered paragraph: "2. (C) TEXT", the classification's letter, in capitals as the paper types it.
        public static string Paragraph(int number, string classification, string text) =>
            $"{number}. ({Letter(classification)}) {(text ?? "").Trim().ToUpperInvariant()}";

        public static string Letter(string classification) => (classification ?? Secret).ToUpperInvariant() switch
        {
            Confidential => "C",
            Unclassified => "U",
            _ => "S",
        };
    }
}
