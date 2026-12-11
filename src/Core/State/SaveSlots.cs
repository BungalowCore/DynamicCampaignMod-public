using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DynamicCampaignMod.Core.State
{
    // Where a save goes, and when the day's autosave is due (0.17): the rules of Game/Session/Saves without the disk, so
    // they can be tested.
    // - A named save's slot is the slot of the save already of that name (names compared in any case: saving under a
    //   name again replaces that save, after asking), else one made from the name: letters and digits kept, anything
    //   else a dash, at most MaxLength; made unique among the slots there, compared in any case as Windows compares file
    //   names ("My Save" and "My_Save" are two saves, "my-save-2" the second's slot).
    // - An autosave's slot: autosave-yyyyMMdd-HHmm, "-battle" before a battle, also made unique; no named save's slot
    //   starts so (only autosaves are pruned).
    internal static class SaveSlots
    {
        public const string AutoPrefix = "autosave-";
        public const int MaxLength = 60;

        public sealed class Existing
        {
            public string Slot, Name;
            public bool Autosave;
        }

        public static string Named(string name, IReadOnlyCollection<Existing> existing)
        {
            Existing same = existing.FirstOrDefault(e => !e.Autosave && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (same != null)
                return same.Slot;
            var slot = new StringBuilder();
            foreach (char c in name)
            {
                if (char.IsLetterOrDigit(c))
                    slot.Append(c);
                else if (slot.Length > 0 && slot[slot.Length - 1] != '-')
                    slot.Append('-');
            }
            string text = slot.ToString().Trim('-');
            if (text.StartsWith(AutoPrefix.TrimEnd('-'), StringComparison.OrdinalIgnoreCase))
                text = "save-" + text;
            if (text.Length == 0)
                text = "save";
            if (text.Length > MaxLength)
                text = text.Substring(0, MaxLength).TrimEnd('-');
            return Unique(text, existing);
        }

        // (0.25, Battle AI overhaul, package G) The autosave before a Battle AI test: one fixed slot, written over by the next test, out of
        // the autosaves' rotation (never counted among the kept autosaves nor pruned: a sweep of tests would push the player's dailies
        // out: Saves.PruneAutosaves), its header's note AiTestNote.
        public const string AiTestSlot = AutoPrefix + "aitest", AiTestNote = "aitest";

        public static bool OutOfRotation(string note) => note == AiTestNote;

        public static string Auto(DateTime now, bool beforeBattle, IReadOnlyCollection<Existing> existing) =>
            Unique(AutoPrefix + now.ToString("yyyyMMdd-HHmm") + (beforeBattle ? "-battle" : ""), existing);

        private static string Unique(string slot, IReadOnlyCollection<Existing> existing)
        {
            var taken = new HashSet<string>(existing.Select(e => e.Slot), StringComparer.OrdinalIgnoreCase);
            string unique = slot;
            for (int n = 2; taken.Contains(unique); n++)
                unique = $"{slot}-{n}";
            return unique;
        }

        // The start screen's CONTINUE (Game/Session/Saves.LoadLatest): the saves of `newestFirst` tried in turn until one loads (`load` is told
        // the note for the player, null for the newest, else why the newest failed, and gives null once loaded, else why not); null once one
        // has, else why the newest can't (none: "No save of this campaign."). `failed` hears each one that didn't. ((Rework P1) A save
        // from before the enemy rework is listed as any other: CONTINUE passes over it to the newest that loads, and says why.)
        public static string Continue<T>(IEnumerable<T> newestFirst, Func<T, string> name, Func<T, string, string> load, Action<string> failed = null)
        {
            string first = null;
            foreach (T save in newestFirst)
            {
                // An older save than the newest, loaded: the player is told why.
                string why = load(save, first == null ? null : $"Loaded '{name(save)}': {first}");
                if (why == null)
                    return null;
                failed?.Invoke(why);
                first = first ?? why;
            }
            return first ?? "No save of this campaign.";
        }

        // The autosaves to prune, of `saves` newest first: all but the newest `kept` autosaves, never one `keep` holds (the last good one,
        // Saves.KeepLastGood), and (0.25: the autosave after a battle pushed the one before it out one
        // autosave sooner) never the newest one made before a battle, the way back to fight it again.
        public static List<T> Pruned<T>(IReadOnlyList<T> saves, Func<T, bool> autosave, Func<T, bool> beforeBattle, Func<T, bool> keep, int kept)
        {
            List<T> autosaves = saves.Where(s => autosave(s) && !keep(s)).ToList();
            int lastBattle = autosaves.FindIndex(s => beforeBattle(s));
            return autosaves.Where((s, i) => i >= kept && i != lastBattle).ToList();
        }

        // Every frame: true once a new campaign day has begun since `lastDay` (which it moves on). A session's first day
        // is counted from its start (default `lastDay`: none due at once, after a load either); a clock that jumped past
        // midnight (a battle, time compression) gives one autosave, not one a day.
        public static bool NewDay(ref DateTime lastDay, DateTime now) => NewPeriod(ref lastDay, now, 24);

        // (A choice between 3 hours, 6 hours, 12 hours and daily) The same, every `hours` from midnight.
        public static bool NewPeriod(ref DateTime last, DateTime now, int hours)
        {
            hours = Math.Max(1, Math.Min(24, hours));
            DateTime period = now.Date.AddHours(now.Hour / hours * hours);
            if (last == default)
            {
                last = period;
                return false;
            }
            if (period <= last)
                return false;
            last = period;
            return true;
        }

        // ((Replacing the old skip) The periodic autosave each frame: a new period
        // (NewPeriod, `last` moved on) is saved now, unless the last save of any kind was under `gapSeconds` of real time ago (no burst
        // of saves, a battle's saves just made); then it is `due`, made on the first frame after the gap instead of lost. One due at a time
        // (a second period begun in the gap makes no second save). `on`: the option; `skip`: a fast-forward that has its autosave already.
        // Off or skipped: nothing made, nothing due. Save: make the autosave now; NewPeriod: a period began this frame.
        public static (bool Save, bool NewPeriod) Autosave(ref DateTime last, ref bool due, DateTime now, int hours, bool on, bool skip,
                                                          double secondsSinceLastSave, double gapSeconds)
        {
            bool period = NewPeriod(ref last, now, hours);
            if (!on || skip)
            {
                due = false;
                return (false, period);
            }
            if (!period && !due)
                return (false, false);
            due = secondsSinceLastSave < gapSeconds;
            return (!due, period);
        }
    }
}
