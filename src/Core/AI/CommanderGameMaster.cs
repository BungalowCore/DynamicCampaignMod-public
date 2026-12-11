using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (1.0.1, game master takeover, package 1: the game master takes over the enemy side) The plan round of a side the game master
    // owns (Rhythm.OwnsSide: it runs for the side, has taken over, the world has sea regions). Commander.PlanRound hands over to it once the
    // side's memory is tidied and the held side is seen to; every other side keeps the old round, word for word.
    //
    // The order, the plan's:
    // 1. Housekeeping: the old commander's kinds of task let go (RetireOld), home waters, the weather ahead, the doctrine, supply priorities,
    //    the idle groups at sea, the ways home weighed again, the ports a land front threatens.
    // 2. The game master's own sends, through its gate (Paced, committed): the ambushes' waits, the timed attacks, the arrivals, the doorstep,
    //    the distractions, the rescues, his cripples, the hunts for his boats (near its bases and convoys, on a lead, on its cut lanes), the
    //    share, the raids on his convoys, the lane raids (package 2).
    // 3. What is kept of the old defence, uncounted (Defend, restricted there).
    // 4. The air: cover, interceptions, the struck depots' fighters, the base strikes (and the return strikes), the day's raids, the scouts,
    //    the standing fighter patrols.
    // 5. The supply: its lanes watched (no lane cover).
    // 6. The fillers: coastal patrols, standing patrols, the shadows' pairs.
    // Never called here: GuardDepots, SailToJoin, BalanceFronts, Invade (its old-save part:
    // RetireOld), EscortConvoys, Blockade, PatrolLanes, RaidTrunks, Approaches, Sorties, RefillPatrols, ScoutBySea, ForwardBase
    // (Reorganise), CoverSegment (LaneWatch), StrikeRail on its own; and in Defend no ScoutAhead.
    // Packages 2 to 6 of the build plan change passes called here: marked "(package n)" where they sit. Outside this round the takeover also
    // reaches: the units' thin sweep (package 4, Intel/Knowledge.Thin and its readers), the field sorties (package 5, Battles.SortieNeeds), the
    // pay (package 6, Sim/Economy.Pays), the traffic in battles (package 6, LaneTraffic.EnemyTrafficShare), the port groups after his landing's
    // approach (package 3, Invasions.Stand).
    internal sealed partial class Commander
    {
        // Whether this round is the game master's own: never the player's commanders.
        private bool OwnsRound(SideAiState ai) => !ForPlayer && ai != null && Rhythm.OwnsSide(_state, ai.SideId);

        private void GameMasterRound(SideView view, SideAiState ai, AiContext context)
        {
            // --- 1. Housekeeping ---
            RetireOld(view, ai, context);
            HoldToHomeWaters(view, ai);
            StormsAhead(view, ai);
            // ((Package 3) The doctrine only mends: Mend.)
            Reorganise(view, ai);
            Prioritise(view, ai);
            // ((Package 3) An idle group at sea goes home (ReturnTask.Idle), its station kept only by KeepsStation's.)
            Home(view, ai, context);
            Reroute(view, ai, context);
            // ((Package 3) Removed quietly first.)
            Evacuate(view, ai);

            // --- 2. The game master's sends, through its gate ---
            Waits(ai);
            TimedAttacks(view, ai);
            SendArrivals(view, ai);
            Doorstep(view, ai);
            Distractions(view, ai);
            Rescues(view, ai);
            Cripples(view, ai);
            LearnSubmarines(view, ai);
            Hunt(view, ai);
            HuntLeads(view, ai);
            // ((Package 2) The boats on its cut lanes hunted here, before the share; a surface raider of his there is the share's.)
            LaneHunts(view, ai);
            SendToShare(view, ai);
            // ((Package 2) His convoys raided after the share, counted, under its region's top.)
            Raid(view, ai);
            // ((Package 2) About one lane raider a sea region a week.)
            LaneRaids(view, ai);

            // --- 3. The old defence kept, uncounted ---
            EndFarHomeDefences(view, ai);
            Defend(view, ai);

            // --- 4. The air (package 5) ---
            // (Rows 39 to 42 as they were: cover, interceptions, the struck depots' fighters, the standing patrols.)
            Cover(view, ai);
            React(view, ai);
            DefendDepots(view, ai);
            // ((Rows 17 and 18) No base in a quiet region; the rail strike the day's one land strike.)
            StrikeBases(view, ai);
            // (The day's raids aimed by the rhythm: StrikeOrder; a defence raid once a day a base: StrikeAt.)
            Strike(view, ai);
            // ((Row 43) No scout brought for a sweep: Scout.)
            Scout(view, ai);
            StandingPatrols(view, ai);

            // --- 5. The supply (package 6) ---
            // ((Package 2) Its lanes watched: no lane cover, no hunt (LaneHunts above).) ((Package 6) Its escorts and
            // tonnage free, by rule: FreeEscorts, LaneFlow.TopUp.)
            LaneWatch(view, ai);

            // --- 6. The fillers ---
            // ((Package 3) Only while a group of his is within ThreatNm of the base.)
            CoastalPatrols(view, ai);
            AssignStandingPatrols(view, ai);
            Rhythm.BuildShadows(ai);
            // (No keyed landing left open with its task gone, as at the end of the old round.)
            EnemyLandings.SettleOrphans(_state, ai);
        }

        // (Package 1: "RetireOld: one walk of ai.Tasks per plan ... This brings old saves over") The old commander's kinds of task its round no longer
        // gives, let go at each plan: a box off a captured port (Approach), a sortie box (Sortie), a scouting sweep (Scout), a blockade of his port by
        // a surface group or a boat (Blockade, SubBlockade; not the doorstep's, DoorstepCounted), a submarine barrier on his lanes (Kind null; not a
        // distraction's), a lane cover (CoverLaneTask: its Cover lane mission dropped), a depot's guard station (StationTask.Guard). A box inside
        // its 48 h hold stays (Rhythm.RaiderHeld) and ends by itself. The doorstep's, the distractions', the hunts', the coastal patrols' and the
        // lane raids' boxes stay. An older save's escort wait for an old landing is let go, and an older save's unkeyed landing at sea still called
        // back to a lost port in reach (Recall), as Invade did on a game master's side (old saves only, a keyed landing never).
        // ((Package 3) And the plain stations of its idle groups at sea, but those a group keeps (KeepsStation): Home sends them home idle.)
        private void RetireOld(SideView view, SideAiState ai, AiContext context)
        {
            for (int i = ai.Tasks.Count - 1; i >= 0; i--)
            {
                AiTask task = ai.Tasks[i];
                switch (task)
                {
                    case LaneTask lane when OldBox(_state, ai, lane):
                        LetGo(ai, lane);
                        break;
                    case CoverLaneTask cover:
                        ai.Tasks.Remove(cover);
                        if (_state.TaskForces.FirstOrDefault(t => t.Id == cover.MoverId) is TaskForce covering)
                        {
                            if (covering.Mission?.Kind == MissionKind.CoverLane)
                                covering.Mission = null;
                            Drop(covering);
                        }
                        break;
                    case StationTask { Guard: true, Homeward: false } guard:
                        ai.Tasks.Remove(guard);
                        if (_state.TaskForces.FirstOrDefault(t => t.Id == guard.MoverId) is TaskForce guarding)
                            Drop(guarding);
                        break;
                    // ((Package 3) A plain station at sea (an older save's, or one given before its group's arrival was sent) let go once its
                    // group keeps none (KeepsStation): Home then sends it home idle in this same round. Not a deaf boat's (its radio station struck:
                    // the orders it holds stand, Deaf).)
                    case StationTask { Guard: false, Homeward: false, FallBack: false } station
                        when _state.TaskForces.FirstOrDefault(t => t.Id == station.MoverId) is TaskForce stationed && stationed.AtSea
                             && !KeepsStation(ai, stationed, NoWayHome(ai, stationed)) && !Deaf(ai, stationed):
                        ai.Tasks.Remove(station);
                        Drop(stationed);
                        break;
                }
            }
            ai.EscortWait.Clear();
            if (ai.Tasks.Any(t => t is InvasionTask { EnemyLandingKey: null, Opening: false, Landed: false, Homeward: false }))
                Recall(view, ai, context, view.Bases.Select(At).ToList());
        }

        // (It is the defence of its bases, nothing more.) A home defence (InterceptTask.HomeDefence: uncounted, never trimmed)
        // ends once its target is past ThreatNm of every base of the side: given up as a leash ends a chase (ai.GaveUpChase, its course dropped);
        // the group then goes home or on station as any group whose chase ended (Home). At the plan only: nothing per step.
        private void EndFarHomeDefences(SideView view, SideAiState ai)
        {
            foreach (InterceptTask chase in ai.Tasks.OfType<InterceptTask>().Where(t => t.HomeDefence && !t.Homeward).ToList())
            {
                if (!(_state.Mover(chase.TargetId) is Mover his) || view.Bases.Any(b => GeoPoint.DistanceNm(_state.Position(b), his.Position) <= ThreatNm))
                    continue;
                ai.GaveUpChase[InterceptTask.ChaseKey(chase.MoverId, chase.TargetId)] = _state.Now;
                ai.Tasks.Remove(chase);
                if (_state.TaskForces.FirstOrDefault(t => t.Id == chase.MoverId) is TaskForce group)
                    Drop(group);
                FarHomeDefencesEnded++;
            }
        }

        // ((1.0.1, game master takeover, package 6: the enemy commanders' style steers it, bold ones
        // sent closer, careful ones held back) Which of the able groups goes, never how many, on a side the game master owns (`able` in the call
        // site's order, the nearest first; `nm` its distance to the task at `target`). Its callers keep the count: SendToShare takes the styled order
        // only where the send loop sends as many either way and no attack, wait or counter answer hangs on the order; Defend
        // only for its one group strong enough; LaneRaids for its one boat. The order:
        // - among its equals (the first PreferAmong within the distance window of the nearest, Near, and within EnemyStyle.TradeTolerance of its
        //   strength), a group whose style is bold (EnemyStyle.OfGroup: its own commander's when big, else its area's admiral's) first, a careful
        //   one last, the call site's order kept otherwise;
        // - a careful group is not sent outside its side's fighter cover (UnderOurFighters at the target) while another able group is not careful:
        //   it goes behind every such group.
        // With no style anywhere (none drawn, styles off) the list comes back as it was. Nothing per step; a few lookups when a send is chosen.
        internal List<TaskForce> StyleRank(SideView view, SideAiState ai, List<TaskForce> able, Func<TaskForce, double> nm, GeoPoint target)
        {
            if (able.Count < 2 || !OwnsRound(ai) || !EnemyStyle.Enabled)
                return able;
            var styles = new Dictionary<TaskForce, EnemyStyle.Kind>();
            EnemyStyle.Kind Style(TaskForce t) => styles.TryGetValue(t, out EnemyStyle.Kind k) ? k : styles[t] = EnemyStyle.OfGroup(_state, _catalog, t);
            TaskForce head = able[0];
            double headStrength = Strength(head);
            Func<TaskForce, TaskForce, bool> near = Near(nm);
            List<TaskForce> equals = able.Take(PreferAmong).Where(t => t == head || near(head, t) && Math.Abs(Strength(t) - headStrength) <= EnemyStyle.TradeTolerance * headStrength).ToList();
            if (!equals.Any(t => Style(t) is EnemyStyle.Kind.Bold or EnemyStyle.Kind.Careful) && !able.Any(t => Style(t) == EnemyStyle.Kind.Careful))
                return able;
            int Rank(TaskForce t) => Style(t) == EnemyStyle.Kind.Bold ? 0 : Style(t) == EnemyStyle.Kind.Careful ? 2 : 1;
            List<TaskForce> ranked = equals.OrderBy(Rank).Concat(able.Where(t => !equals.Contains(t))).ToList();
            if (ranked.Any(t => Style(t) != EnemyStyle.Kind.Careful) && ranked.Any(t => Style(t) == EnemyStyle.Kind.Careful) && !UnderOurFighters(view, target))
                ranked = ranked.Where(t => Style(t) != EnemyStyle.Kind.Careful).Concat(ranked.Where(t => Style(t) == EnemyStyle.Kind.Careful)).ToList();
            return ranked;
        }

        // (The tests' count of the home defences ended so.)
        internal int FarHomeDefencesEnded { get; private set; }

        // Whether `lane` is a box of a kind the game master's round never gives (see RetireOld).
        private static bool OldBox(CampaignState state, SideAiState ai, LaneTask lane) =>
            !lane.Distraction && !ai.Rhythm.DoorstepCounted.ContainsKey(lane.MoverId) && !Rhythm.RaiderHeld(state, lane)
            && lane.Kind is null or LaneTask.Approach or LaneTask.Sortie or LaneTask.Scout or LaneTask.Blockade or LaneTask.SubBlockade;

        // ((Package 1 tests: "no retired kind on any plan") Whether `task` is one of the kinds RetireOld lets go, a box inside its hold aside.)
        internal static bool RetiredKind(CampaignState state, SideAiState ai, AiTask task) =>
            task is CoverLaneTask || task is StationTask { Guard: true, Homeward: false } || task is LaneTask lane && OldBox(state, ai, lane);
    }

    internal sealed partial class Rhythm
    {
        // ((1.0.1, game master takeover, package 3) The cast's own quiet removal and port test, for the commander's round: Evacuate and Mend.)
        internal string RemoveQuietly(TaskForce group) => _cast.RemoveQuietly(group);

        // (Whether he looked at port `b`'s forces within Cast.PortKeepHours (24 h): Cast.PortKept.)
        internal bool PortLookedLately(BaseDefinition b) => _cast.PortKept(b) != null;
    }
}
