using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework D3) The war will as the player's screens show it, new rules only: the
    // top bar's two meters and their tooltip (UI/TopBar), the Victory panel's War will tab (UI/Strategy/WarWillPanel: the meters with
    // their 50/25/0 marks, the day chart, the change list, the talks' forecast, the bases by weight) and the base tooltips' weight line
    // (UI/Map/BaseLayer). Built from the state alone, so the tests read what the screens show. Every cause of the enemy's is as our
    // side knows it (WarWillChange.CauseFor): exact values, unknown causes kept unknown.
    internal static class WarWillView
    {
        public static bool Shown(CampaignState state) => WarWill.On(state);

        // ---- The meters ----

        // A threshold on the meters: its value and its word.
        public readonly struct Mark
        {
            public readonly double Value;
            public readonly string Label;

            public Mark(double value, string label)
            {
                Value = value;
                Label = label;
            }
        }

        public static List<Mark> Marks(CampaignState state)
        {
            return new List<Mark> { new Mark(WarWill.PressureAt(state), "pressure"), new Mark(WarWill.TalksAt(state), "talks"), new Mark(0, "collapse") };
        }

        // A meter's share of its full length (0..1). ((Feedback F9) Both meters on one scale, 0 to 400 (WarWill.Scale;
        // an older save's 100), so a side that started lower shows a shorter meter from the start.)
        public static double Share(CampaignState state, string sideId) => Math.Max(0, Math.Min(1, WarWill.Of(state, sideId) / WarWill.Scale(state)));

        // Where a value falls along a meter or up the chart (0..1), on the same scale.
        public static double At(CampaignState state, double value) => Math.Max(0, Math.Min(1, value / WarWill.Scale(state)));

        // "2 a day" or "3 a day (15+ behind: x1.5)": the side's weariness now. (A side that started lower:
        // "(15+ further behind than at the start: x1.5)", its opening gap left out, WarWill.Behind.)
        public static string RateText(CampaignState state, string sideId)
        {
            double rate = WarWill.WearinessRate(state, sideId);
            string text = $"{rate.ToString("0.#", CultureInfo.InvariantCulture)} a day";
            if (!WarWill.Behind(state, sideId) || rate <= WarWill.Rules(state).wearinessPerDay + 1e-9)
                return text;
            bool lower = state.Definition.sides.Any(s => s.id != sideId && WarWill.StartGap(state, sideId, s.id) > 0);
            return $"{text} ({WarWill.Rules(state).behindBy:0}+ {(lower ? "further behind than at the start" : "behind")}: x{WarWill.Rules(state).behindFactor.ToString("0.##", CultureInfo.InvariantCulture)})";
        }

        // ---- The changes ----

        // A change as a line: "12 May 14:00", "Ours" / "Enemy", "-15", why (fog-safe for the enemy's).
        public sealed class Row
        {
            public DateTime When;
            public string Day, Side, Amount, Cause;
            public bool Ours;
        }

        // The changes newest first (`count` at most; weariness as its daily rows), as the player's side knows them.
        public static List<Row> Rows(CampaignState state, int count = int.MaxValue) =>
            Enumerable.Range(0, state.WarWill.Changes.Count).Reverse().Select(i => state.WarWill.Changes[i]).Where(c => c.Amount != 0).Take(count)
                .Select(c => new Row
                {
                    When = c.When, Day = TimeText.At(c.When), Ours = state.IsPlayerSide(c.SideId), Side = state.IsPlayerSide(c.SideId) ? "Ours" : "Enemy",
                    Amount = WarWill.Signed(Math.Round(c.Amount, 1)), Cause = c.CauseFor(state.PlayerSideId),
                }).ToList();

        // The last few changes but weariness, one line each: "12 May 14:00 · enemy -10 (Battle, 40 nm from Sasebo: ...)".
        public static List<string> Recent(CampaignState state, int count) =>
            Enumerable.Range(0, state.WarWill.Changes.Count).Reverse().Select(i => state.WarWill.Changes[i])
                .Where(c => c.Kind != WarWillCause.Weariness && c.Amount != 0).Take(count)
                .Select(c => $"{TimeText.At(c.When)} · {(state.IsPlayerSide(c.SideId) ? "ours" : "enemy")} {WarWill.Signed(Math.Round(c.Amount, 1))} ({c.CauseFor(state.PlayerSideId)})").ToList();

        // ---- The chart ----

        // ((Feedback F6: the war will chart moves hourly) A side's war will at the end of each hour from the campaign's start
        // (WarWillState.Hourly, written each step by WarWill.Update; hours not written yet, an older save's before its first step: from the
        // change list), then now's.
        public static List<double> Hourly(CampaignState state, string sideId)
        {
            int hours = Math.Max(0, (int)Math.Floor((state.Now - state.Definition.start).TotalHours));
            List<double> values = state.WarWill.Hourly.TryGetValue(sideId, out List<double> kept) ? kept.Take(hours).ToList() : WarWill.FromChanges(state, sideId, hours);
            while (values.Count < hours)
                values.Add(WarWill.Of(state, sideId));
            values.Add(WarWill.Of(state, sideId));
            return values;
        }

        // A side's change over the last whole hour (0 before the first hour has passed).
        public static double LastHour(CampaignState state, string sideId)
        {
            List<double> values = Hourly(state, sideId);
            int hours = values.Count - 1;
            return hours < 1 ? 0 : values[hours - 1] - (hours >= 2 ? values[hours - 2] : WarWill.StartOf(state, sideId));
        }

        // The chart's line for `values` in a `width` x `height` box (0 at the bottom, `scale` at the top: (F9) WarWill.Scale), as path data
        // ("M 0,0 L 10,4 ..."); one value: a flat line across.
        public static string Line(List<double> values, double width, double height, double scale = WarWill.OldStart)
        {
            if (values.Count == 0)
                return "";
            // (In one StringBuilder, each figure appended digit by digit as F writes it: the Victory window's chart is drawn again
            // each game hour while its tab is open, 720 points a side by day 30, and a string a point (a Select of interpolations joined) made
            // hundreds of KB a redraw.)
            // A point inside a level stretch (both neighbours at its height as written) is left out: it lies on the straight line between
            // them, so the line drawn is the same, with fewer points for Geometry.Parse (the will stays level for hours at a time).
            int count = values.Count == 1 ? 2 : values.Count;
            double step = width / (count - 1);
            var text = new System.Text.StringBuilder(count * 12);
            long before = 0, y = YTenths(values, 0, height, scale);
            for (int i = 0; i < count; i++)
            {
                long next = i + 1 < count ? YTenths(values, i + 1, height, scale) : 0;
                if (i == 0 || i == count - 1 || before != y || next != y)
                {
                    text.Append(i == 0 ? "M " : " L ");
                    Append(text, Tenths(i * step));
                    text.Append(',');
                    Append(text, y);
                }
                before = y;
                y = next;
            }
            return text.ToString();
        }

        // The height of point `i` (the last value again past the end: one value's flat line), in tenths as written.
        private static long YTenths(List<double> values, int i, double height, double scale) =>
            Tenths(height - Math.Max(0, Math.Min(scale, values[Math.Min(i, values.Count - 1)])) / scale * height);

        // `v` in tenths, rounded as F rounds it.
        private static long Tenths(double v) => (long)Math.Round(v * 10, MidpointRounding.AwayFromZero);

        // `tenths` as F has it ("0.#": a tenth at most, none when whole), nothing allocated.
        private static void Append(System.Text.StringBuilder text, long tenths)
        {
            if (tenths < 0)
            {
                text.Append('-');
                tenths = -tenths;
            }
            Digits(text, tenths / 10);
            if (tenths % 10 != 0)
                text.Append('.').Append((char)('0' + tenths % 10));
        }

        private static void Digits(System.Text.StringBuilder text, long n)
        {
            if (n >= 10)
                Digits(text, n / 10);
            text.Append((char)('0' + n % 10));
        }

        // A level across the chart (a mark's line).
        public static string Level(double value, double width, double height, double scale = WarWill.OldStart) =>
            $"M 0,{F(height - value / scale * height)} L {F(width)},{F(height - value / scale * height)}";

        private static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        // ---- The talks ----

        // Where the war stands toward its end: the result; an offer waiting; talks open (and our terms to offer); else when talks would
        // open at the weariness rates now ("Talks in about 9 days at this rate, ours first").
        public static string Talks(CampaignState state)
        {
            if (state.Decided)
                return $"The war is over: {WarEnding.Name(WarEnding.TierOf(state, state.PlayerSideId)).ToLowerInvariant()}, {TimeText.Dated(state.VictoryAt)}. The war will is frozen.";
            if (state.WarWill.Offer is PeaceOffer offer)
                return offer.Kind == PeaceKind.OurTerms ? "Talks are open: our terms' paper waits for your answer."
                    : offer.Kind == PeaceKind.TheirTerms ? "Talks are open: the enemy's offer of terms waits for your answer." : "Talks are open: an armistice proposed waits for your answer.";
            PeaceKind? standing = WarEnding.Standing(state);
            WarWillDefinition rules = WarWill.Rules(state);
            if (standing == PeaceKind.OurTerms)
                return "Talks are open: we lead by enough to offer terms (a marginal victory).";
            if (standing == PeaceKind.TheirTerms)
                return "Talks are open: the enemy leads by enough to offer terms; its offer comes again every few days.";
            if (standing == PeaceKind.Armistice)
                return $"Talks are open: neither side leads by {rules.termsLead:0}; an armistice is proposed every few days.";
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            double Days(string side) => (WarWill.Of(state, side) - WarWill.TalksAt(state)) / Math.Max(1e-9, WarWill.WearinessRate(state, side));
            double ours = Days(player), theirs = Days(enemy), days = Math.Min(ours, theirs);
            string first = Math.Abs(ours - theirs) < 0.5 ? "both about together" : ours < theirs ? "ours first" : "the enemy's first";
            return days < 1 ? $"Talks within a day at this rate ({first})." : $"Talks in about {Math.Round(days):0} days at this rate (weariness alone; {first}).";
        }

        // ---- The bases ----

        // The bases of a weight, by name, each with its holder's side.
        public static List<BaseDefinition> OfWeight(CampaignState state, BaseWeight weight) =>
            state.Definition.bases.Where(b => b.Weight == weight).OrderBy(b => b.name, StringComparer.Ordinal).ToList();

        public static string WeightName(BaseWeight weight) => weight == BaseWeight.Key ? "Key" : weight == BaseWeight.Major ? "Major" : "Minor";

        // A base's tooltip line: "Key base: -15 war will if lost (+7 back if its own side retakes it)". Null under the classic rules.
        public static string BaseLine(CampaignState state, BaseDefinition b)
        {
            if (!Shown(state) || b == null)
                return null;
            WarWillDefinition rules = WarWill.Rules(state);
            return $"{WeightName(b.Weight)} base: {WarWill.Signed(-rules.Lost(b.Weight))} war will if lost ({WarWill.Signed(rules.Retaken(b.Weight))} back if its own side retakes it)";
        }

        // ---- The top bar's tooltip ----

        public static string Tip(CampaignState state)
        {
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            var lines = new List<string>
            {
                $"War will: ours {WarWill.Shown(WarWill.Of(state, player))}, the enemy's {WarWill.Shown(WarWill.Of(state, enemy))} (from {WarWill.Shown(WarWill.StartOf(state, player))} and {WarWill.Shown(WarWill.StartOf(state, enemy))} at the start; pressure at {WarWill.PressureAt(state):0}, talks at {WarWill.TalksAt(state):0}, collapse at 0).",
                state.Decided ? "Frozen: the war is over." : $"War weariness: ours {RateText(state, player)}, the enemy's {RateText(state, enemy)}.",
                Talks(state),
            };
            List<string> recent = Recent(state, 4);
            if (recent.Count > 0)
            {
                lines.Add("Last changes:");
                lines.AddRange(recent);
            }
            lines.Add("The Victory panel's War will tab has the chart and every change.");
            return string.Join(Environment.NewLine, lines);
        }
    }
}
