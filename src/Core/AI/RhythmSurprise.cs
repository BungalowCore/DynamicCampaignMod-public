using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P6, package D, D6: one surprise per task force a day) Each task force
    // of his meets at most one surprise a game day: P4's ambush (SetAmbush, the slot: SlotFree), P4's timed attack (Form; the ordinary day's roll
    // and the peak's attack skip him), P5's surprise submarine (HiddenSubs: Gates, Place) and package E's bait (below: an ambush or a timed attack
    // like any, so the same marks). One shared daily record (RhythmState.Surprised), set and read in constant time; a second surprise that day
    // waits for the next day or lapses by its own rules. The marks of days gone dropped at the side's plan (Measure). Empty in an older save.
    // ((P6, package E) Keyed by his SHIPS, not his task force's id: each ship of the task force marked to the day, a task force surprised when any
    // ship of it is, so a split leaves both parts surprised and a merge carries the mark, as the ambush's slot does (Rhythm.Falls). A mark of
    // package D's build (a task force's id) is read as a ship's for the rest of that day at most.)
    //
    // (Rework P6, package E, rule 15: something waits on his way too) The bait: when a task force of his heads for one of
    // the side's distractions (the end of his route within BaitNm of its lure: EnemyLandings.Lure), P4's passes take it first (InOrder: the
    // everyday arrivals' Draw and TargetFor, the free groups' Commander.SendToShare, the peak's attack), so that the Counter share's own rolls
    // (the ambush's, the timed attack's, as today) fall on him first. No new roll, no new strength: every limit stays (his slot once a Back period,
    // Back's quiet, the 4-day submarine seam both ways, P5's seam, CounterRaidsPerDay, the group's own top, this one surprise a day). Only on
    // groups he runs himself: never one an automatic commander of his runs (CommandTree.Automatic), and in Career only his own command's (never
    // an allied commander's). Marked once a plan at Measure (HisGroup.Baited), over his groups at sea and the side's one open distraction.
    internal sealed partial class Rhythm
    {
        // (Proposed) How near a lure the end of his route must lie.
        public const double BaitNm = 200;

        // Whether `his` has met a surprise of the side today (any ship of his marked).
        internal static bool Surprised(CampaignState state, SideAiState ai, TaskForce his)
        {
            if (his == null || ai?.Rhythm == null || ai.Rhythm.Surprised.Count == 0)
                return false;
            DateTime today = state.Now.Date;
            foreach (Hull h in his.Ships)
                if (ai.Rhythm.Surprised.TryGetValue(h.Id, out DateTime day) && day == today)
                    return true;
            return false;
        }

        // `his` given today's surprise: each ship of his marked.
        internal static void Surprise(CampaignState state, SideAiState ai, TaskForce his)
        {
            if (his == null || ai?.Rhythm == null)
                return;
            foreach (Hull h in his.Ships)
                ai.Rhythm.Surprised[h.Id] = state.Now.Date;
        }

        // The marks of the days before today dropped.
        internal static void ForgetSurprises(CampaignState state, RhythmState r)
        {
            if (r.Surprised.Count == 0)
                return;
            foreach (int gone in r.Surprised.Where(s => s.Value < state.Now.Date).Select(s => s.Key).ToList())
                r.Surprised.Remove(gone);
        }

        // --- The bait (P6, E) -----------------------------------------------------------------------------------------------------------

        // The lures of the side's open distractions (EnemyLandings.Lure); none in an older save or with none open (at most one).
        internal List<GeoPoint> Lures(SideAiState ai)
        {
            var lures = new List<GeoPoint>();
            foreach (EnemyLanding d in ai.Distractions)
                if (EnemyLandings.Lure(_state, d) is GeoPoint at)
                    lures.Add(at);
            return lures;
        }

        // Whether `his` is baited: a surface task force of his he runs himself (never an automatic commander's; in Career his own command's,
        // `mine`), at sea with a route whose end lies within BaitNm of one of `lures`. (The Career test is a second guard: the tree runs every
        // group outside his post on Automatic, CommandTree.Effective.)
        internal bool Baited(TaskForce his, bool mine, bool career, List<GeoPoint> lures)
        {
            if (lures.Count == 0 || his == null || !his.AtSea || his.Route.Count == 0 || career && !mine)
                return false;
            if (_state.Command is CommandTree tree && tree.Automatic(his.Id))
                return false;
            GeoPoint end = his.Route[his.Route.Count - 1].Point;
            foreach (GeoPoint lure in lures)
                if (GeoPoint.DistanceNm(end, lure) <= BaitNm)
                    return true;
            return false;
        }
    }
}
