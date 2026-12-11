using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.6) The Economy window's pure part (UI/Strategy/EconomyViewModel), from the state alone so the
    // tests read what the window shows, nothing invented:
    // - the payments kept (CampaignState.IncomeHistory: Economy keeps 30 days), the last ChartDays of a side's, oldest first; each labelled by
    //   the day of the war its 00:00Z payment fell on (the history holds no payment before the campaign's start: no "pre-war" day to label);
    // - the bases a side has lost to the enemy: of its own at the war's start (WarWill.HomeSide, as the Victory window's "lost"), held by
    //   another side now; their income is what they now pay the other side;
    // - the bases of a side a land front threatens now (FrontState.Threats, the Fronts window's), still held by it: the income at risk.
    // Plain loops, no LINQ: the lists are made only when the window rebuilds a part.
    internal static class EconomyList
    {
        // The chart's days: two weeks.
        public const int ChartDays = 14;

        // A side's last `most` payments, oldest first.
        public static List<IncomeRecord> Payments(CampaignState state, string sideId, int most = ChartDays)
        {
            var paid = new List<IncomeRecord>(most);
            List<IncomeRecord> history = state.IncomeHistory;
            for (int i = history.Count - 1; i >= 0 && paid.Count < most; i--)
                if (history[i].SideId == sideId)
                    paid.Add(history[i]);
            paid.Reverse();
            return paid;
        }

        // "day 7": the day of the war a payment fell on (the top bar's count).
        public static string DayLabel(CampaignState state, DateTime day) => $"day {WarPapers.DayOfWar(state, day)}";

        // The whole minutes to the next payment, rounded up (09:58 left at 14:02:10 reads "9 h 58 min"; it changes as a clock minute starts).
        public static int MinutesToPayment(CampaignState state, DateTime next)
        {
            long ticks = (next - state.Now).Ticks;
            return ticks <= 0 ? 0 : (int)((ticks + TimeSpan.TicksPerMinute - 1) / TimeSpan.TicksPerMinute);
        }

        // "in 9 h 58 min", "in 12 min", "due now".
        public static string InText(int minutes) =>
            minutes <= 0 ? "due now" : minutes < 60 ? $"in {minutes} min" : $"in {minutes / 60} h {minutes % 60:00} min";

        // A side's bases lost to the enemy (its own at the start, another side's now), the richest first.
        public static List<BaseDefinition> Lost(CampaignState state, string sideId)
        {
            var lost = new List<BaseDefinition>();
            foreach (BaseDefinition b in state.Definition.bases)
            {
                string holder = state.OwnerOf(b.id);
                if (holder != null && holder != sideId && WarWill.HomeSide(state, b) == sideId)
                    lost.Add(b);
            }
            lost.Sort(ByIncome);
            return lost;
        }

        // A side's bases a land front threatens now and that it still holds, the soonest deadline first (the Fronts window's order). None
        // while the land war doesn't run (classic rules, an older save).
        public static List<(BaseDefinition Base, BaseThreat Threat)> AtRisk(CampaignState state, string sideId)
        {
            var risk = new List<(BaseDefinition, BaseThreat)>();
            if (state.Fronts?.Started != true)
                return risk;
            foreach (BaseThreat threat in state.Fronts.Threats)
                if (threat.SideId == sideId && state.OwnerOf(threat.BaseId) == sideId && state.Base(threat.BaseId) is BaseDefinition b)
                    risk.Add((b, threat));
            risk.Sort((x, y) =>
            {
                int byDeadline = x.Item2.Deadline.CompareTo(y.Item2.Deadline);
                return byDeadline != 0 ? byDeadline : string.CompareOrdinal(x.Item1.id, y.Item1.id);
            });
            return risk;
        }

        // The richest first, then by name.
        public static int ByIncome(BaseDefinition x, BaseDefinition y)
        {
            int byIncome = y.income.CompareTo(x.income);
            return byIncome != 0 ? byIncome : string.CompareOrdinal(x.name, y.name);
        }

        // "Miyako-jima +5, Kume-jima +3".
        public static string Names(List<BaseDefinition> bases)
        {
            var text = new System.Text.StringBuilder();
            foreach (BaseDefinition b in bases)
            {
                if (text.Length > 0)
                    text.Append(", ");
                text.Append(b.name).Append(" +").Append(b.income);
            }
            return text.ToString();
        }
    }
}
