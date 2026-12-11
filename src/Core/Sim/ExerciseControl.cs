using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1f-3b: F7 as "Exercise control") The test menu's rules, pure: the groups in their order, the search (every word
    // typed found in an entry's name, its line, its group or its choices', in any case), the pinned favourites (by id, in the order pinned, a
    // few at most; ids this menu doesn't have hidden, not deleted: another campaign's starts) and the exercise log (newest first, LogMost lines). UI/Cheats/CheatsViewModel binds it.
    internal static partial class ExerciseControl
    {
        public static readonly string[] Groups = { "CAREER", "WAR WILL", "TIME AND EVENTS", "FORCES AND BASES", "COMMANDERS", "MAP AND PERFORMANCE" };
        public const int PinsMost = 16, LogMost = 40;

        // Whether `query`'s every word is in one of `texts` (an empty query: everything).
        public static bool Matches(string query, IEnumerable<string> texts)
        {
            string[] words = (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
                return true;
            string all = string.Join(" | ", (texts ?? Enumerable.Empty<string>()).Where(t => t != null));
            return words.All(w => all.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // `ids` pinned if any of them isn't, else all unpinned (each row pins as one id, its PinId: a row with choices is one chip); the list
        // kept to PinsMost, the oldest first to go. True when they are pinned now.
        public static bool TogglePins(List<string> pins, IReadOnlyCollection<string> ids)
        {
            if (ids.Count == 0)
                return false;
            if (ids.All(pins.Contains))
            {
                pins.RemoveAll(ids.Contains);
                return false;
            }
            foreach (string id in ids)
                if (!pins.Contains(id))
                    pins.Add(id);
            while (pins.Count > PinsMost)
                pins.RemoveAt(0);
            return true;
        }

        // The pins the menu still has, in order (a test renamed or gone since: dropped).
        public static List<string> Known(IEnumerable<string> pins, ICollection<string> ids) => (pins ?? Enumerable.Empty<string>()).Where(ids.Contains).Distinct().ToList();

        internal sealed class LogLine
        {
            public DateTime At;
            public string What, Result;
            public bool Warn;
        }

        // A line added to the log (newest first), the oldest past LogMost dropped.
        public static void Log(List<LogLine> log, LogLine line)
        {
            log.Insert(0, line);
            if (log.Count > LogMost)
                log.RemoveRange(LogMost, log.Count - LogMost);
        }

        // An entry's id: its group and name.
        public static string Id(string group, string name) => $"{group}/{name}";

        // ((Rework P1: a second row turns the enemy's knowledge off, for testing) F7's "Enemy knowledge" row, beside the fog row:
        // whether the enemy's plan reads the truth (on, the default) or its contacts as before P1 (State.EnemyBlind, Intel/Knowledge.Truth).
        // For this session: the override is never saved. Its words tell when the fog is off, as then everyone sees everything anyway.)
        public static bool EnemyKnows(State.CampaignState state) => !state.EnemyBlind;

        public static string FlipEnemyKnowledge(State.CampaignState state)
        {
            state.EnemyBlind = !state.EnemyBlind;
            string said = state.EnemyBlind ? "Enemy knowledge off: the enemy plans from its contacts, as before P1." : "Enemy knowledge on: the enemy plans on the truth.";
            return state.Definition.fogOfWar ? said : said + " (The fog of war is off: everyone sees everything until it is on.)";
        }
    }
}
