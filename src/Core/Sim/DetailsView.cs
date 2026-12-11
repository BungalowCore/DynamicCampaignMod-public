using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F6b: the DETAILS panel reworked in the MISSION panel's style) What
    // the task force panel shows that can be worked out without the game, here so it is tested (DetailsViewTests): its sections down the left
    // (Overview, Ships · N, Air wing for a group with a carrier, Supply and damage, Commander for ours), the unit header's one line ("At sea,
    // holding · 161 nm from Sasebo · No mission · fuel 85 % · weapons 100 %"), the days at sea its fuel leaves at its speed, a bar's share, and
    // a carrier's aircraft type as a line ("F-14A: 8 ready · 2 arming · 4 airborne · 24 full").
    internal static class DetailsView
    {
        public const string Overview = "overview", Ships = "ships", Air = "air", Supply = "supply", Commander = "commander";

        // The sections, in order, with their titles; `carrier`: a fleet carrier with a tracked wing among its ships; `ours`: the player's
        // (a commander and a career to show).
        public static List<(string Key, string Title)> Sections(int ships, bool carrier, bool ours)
        {
            var list = new List<(string, string)> { (Overview, "Overview"), (Ships, $"Ships · {ships}") };
            if (carrier)
                list.Add((Air, "Air wing"));
            list.Add((Supply, "Supply and damage"));
            if (ours)
                list.Add((Commander, "Commander"));
            return list;
        }

        // ((F6b: a view-model test: pick a rule, the rules changed and the right choice checked; section switching)
        // The panel's choices, done here so the tests run them; the view model only calls these and binds what they say. (M1f: the
        // rules of engagement left DETAILS, only in the MISSION panel; only the section switching stays here.))

        // The section shown, switched by a click: one asked for that the panel has (else it stays); one no longer there falls back to Overview.
        internal sealed class SectionPicker
        {
            public string Shown { get; private set; } = Overview;

            public bool Choose(string key, IEnumerable<(string Key, string Title)> sections)
            {
                if (key == null || key == Shown || !sections.Any(s => s.Key == key))
                    return false;
                Shown = key;
                return true;
            }

            // The sections changed (a carrier gone, the group no longer ours).
            public bool Keep(IEnumerable<(string Key, string Title)> sections)
            {
                string now = DetailsView.Shown(Shown, sections);
                bool changed = now != Shown;
                Shown = now;
                return changed;
            }

            public bool IsShown(string key) => Shown == key;
        }

        // A section shown: the one asked for while there is one, else Overview.
        public static string Shown(string asked, IEnumerable<(string Key, string Title)> sections) =>
            asked != null && sections.Any(s => s.Key == asked) ? asked : Overview;

        // "At sea, holding · 161 nm from Sasebo · No mission · fuel 85 % · weapons 100 %": its state (where and how), its mission, the lowest
        // ship's fuel (null: all nuclear) and its weapons (null: none to carry, no part).
        public static string HeaderLine(string status, string mission, double? fuel, double? weapons)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(status))
                parts.Add(status.Trim());
            if (!string.IsNullOrWhiteSpace(mission))
                parts.Add(mission.Trim());
            parts.Add(fuel == null ? "fuel nuclear" : $"fuel {Percent(fuel.Value)}");
            if (weapons != null)
                parts.Add($"weapons {Percent(weapons.Value)}");
            return string.Join(" · ", parts);
        }

        public static string Percent(double share) => $"{Math.Round(Math.Max(0, Math.Min(1, share)) * 100).ToString("0", CultureInfo.InvariantCulture)} %";

        // A bar's width: `share` (0..1) of `full`.
        public static double Bar(double share, double full) => full * Math.Max(0, Math.Min(1, double.IsNaN(share) ? 0 : share));

        // The days at sea the fuel aboard leaves at `knots`: the ship that runs dry first (its fuel share of its endurance), nuclear ships and
        // those without an endurance left out; null when none burns fuel or it isn't moving.
        public static double? DaysAtSea(IEnumerable<(double Fuel, double EnduranceNm, bool Nuclear)> ships, double knots)
        {
            if (knots <= 0)
                return null;
            double? least = null;
            foreach (var (fuel, endurance, nuclear) in ships ?? Enumerable.Empty<(double, double, bool)>())
            {
                if (nuclear || endurance <= 0)
                    continue;
                double days = Math.Max(0, fuel) * endurance / (knots * 24);
                least = least == null ? days : Math.Min(least.Value, days);
            }
            return least;
        }

        // ((F6b: days at sea in port or holding use the group's own cruise speed, its slowest ship's) A ship's cruise: Ahead Standard,
        // StandardShare of its top speed (the game's telegraph; the endurance it is read with, ShipSpec.EnduranceNm, is at Ahead Standard).
        // The group's: its slowest ship's, in whole knots.
        public const double StandardShare = 2.0 / 3;
        public static double CruiseKnots(IEnumerable<double> topKnots)
        {
            double slowest = (topKnots ?? Enumerable.Empty<double>()).Where(k => k > 0).DefaultIfEmpty(0).Min();
            return Math.Round(slowest * StandardShare);
        }

        // "about 3.5 days at sea at 20 kn" (under way, at its speed), "about 4 days at sea at 16 kn cruise" (in port or holding), "under a
        // day at sea at 30 kn", or "no fuel burnt (nuclear)".
        public static string DaysText(double? days, double knots, bool cruise = false)
        {
            if (days == null)
                return "no fuel burnt (nuclear)";
            string at = $"at {knots.ToString("0", CultureInfo.InvariantCulture)} kn{(cruise ? " cruise" : "")}";
            return days < 1 ? $"under a day at sea {at}" : $"about {days.Value.ToString("0.#", CultureInfo.InvariantCulture)} days at sea {at}";
        }

        // A carrier's aircraft type: "F-14A: 8 ready · 2 arming · 4 airborne · 24 full" (the parts at 0 left out but ready and full; "lost"
        // when some are).
        public static string WingLine(string type, int ready, int arming, int airborne, int full, int lost)
        {
            var parts = new List<string> { $"{ready} ready" };
            if (arming > 0)
                parts.Add($"{arming} arming");
            if (airborne > 0)
                parts.Add($"{airborne} airborne");
            parts.Add($"{full} full");
            if (lost > 0)
                parts.Add($"{lost} lost");
            return $"{type}: {string.Join(" · ", parts)}";
        }

        // (Decks and fields: the player's carriers refill only from fields, no "Replace lost aircraft") A type of the player's
        // carrier with open slots (what CarrierWings.LostOf counts: lost or sent away): "F/A-18A 12 · 8 aboard · 4 open: fly them aboard from a
        // field". Whole types keep their own line.
        public const string OpenHint = "fly them aboard from a field";

        public static string OpenLine(string type, int full, int aboard, int open) => $"{type} {full} · {aboard} aboard · {OpenPart(open)}";

        // Its open part, after the other counts (the task force panel's line keeps its ready, arming, airborne): "4 open: fly them
        // aboard from a field".
        public static string OpenPart(int open) => $"{open} open: {OpenHint}";
    }
}
