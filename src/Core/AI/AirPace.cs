using System;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((1.0.1 package 7) Air should be far less present, so that it is a naval game again: the AI's air missions at about a third of what they were, one general rule for every campaign
    // and both AI sides (the game master's and the allied commanders'):
    // - raids and base strikes (Commander.DayAllows: a convoy, fleet or base strike; Rhythm.CounterRaidAllowed: the counter raids; BaseCommand's
    //   raids and base strikes but those at a threat to its base or groups) fly only on a third of the days (Day: a seeded draw by the campaign,
    //   the side, the kind and the day, the same on every reading), every other limit as before on those days;
    // - standing fighter patrols (Commander.StandingPatrols, BaseCommand.Caps) are launched and relieved only inside a window of a third of each
    //   day (PatrolHour: PatrolWindowHours from a seeded hour of that day, by the side and the station's key); a pair up when it closes flies
    //   its time out and is not relieved.
    // Untouched: interceptions, cover over a group of its own in a fight, defence of its bases and against landings, searches and spotters
    // (what finds a target), front support. (Tests: Enabled, set off by the test runner for the older tests' worlds; AirPaceTests set it on.)
    internal static class AirPace
    {
        public const double Share = 1.0 / 3, PatrolWindowHours = 24 * Share;

        // (Tests only: the older tests' scenes were built on every day an air day. Never saved; the game always runs with it.)
        internal static bool Enabled = true;

        // Whether `sideId`'s strikes of `kind` may fly on `day`: a third of the days.
        public static bool Day(CampaignState state, string sideId, string kind, DateTime day) =>
            !Enabled || Draw(state, sideId, kind, day.Date) < Share;

        // Whether a standing patrol of `sideId` at `key` may be launched or relieved at `now`: inside its window of the day.
        public static bool PatrolHour(CampaignState state, string sideId, string key, DateTime now)
        {
            if (!Enabled)
                return true;
            DateTime day = now.Date;
            foreach (DateTime d in new[] { day.AddDays(-1), day })
            {
                DateTime opens = d.AddHours(Math.Floor(Draw(state, sideId, "patrol:" + key, d) * 24));
                if (now >= opens && now < opens.AddHours(PatrolWindowHours))
                    return true;
            }
            return false;
        }

        // A seeded draw in [0, 1) by the game, the side, the kind and the day (FNV over the text, invariant culture).
        private static double Draw(CampaignState state, string sideId, string kind, DateTime day)
        {
            // ((S1) The game's own seed (GroupTemplates.SeedOf: GroupSeed, else the campaign's): each game its own air days.)
            string text = $"{(state == null ? "" : GroupTemplates.SeedOf(state))}:{sideId}:{kind}:{day.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)}";
            ulong hash = 14695981039346656037UL;
            foreach (char c in text)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            return (hash % 1000003UL) / 1000003.0;
        }
    }
}
