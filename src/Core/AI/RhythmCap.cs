using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (1.0.1 package 5, item 19: the enemy's numbers adapt to the player's size, by
    // difficulty: 1.2 / 1.5 / 1.8) The game master's total follows the player's size. At day 30 of the openings runs it had 98 / 92 / 84 / 78
    // warships against the player's 24 / 35 / 10 / 5.5 (Hold the Gap, Red Storm Rising, East Asia, Red Tide): "no starting total"
    // left nothing to hold it. Now its warships afloat stay at or below the Pace's Cap (Easy 1.2, Normal 1.5, Hard 1.8) times the player's side's.
    // - Counted (Afloat): warships, the hulls of non-convoy groups that are neither replenishment nor landing ships (Warships' own test), in port
    //   or at sea: for the game master every group of its side (its home stock and a landing's escorts included), for him every group of his side
    //   (in Career the whole side, the allies under the other commanders included). Arrivals decided and not yet placed count for the game master.
    // - The gate (Room, read by Cast.Decide): an Everyday, Home, Peak, Distraction, Crossing or Reinforce arrival that would pass the cap is not
    //   decided (a smaller template may still fit); a landing's escorts are sized within it (EnemyLandings.Compose), never below the landing's
    //   least (Commander.EscortLeast, or fewer if it wanted fewer).
    // - The trim (Trim, after Leave): while over the cap, MostTrimsPerPlan groups a plan at most leave through Cast.RemoveQuietly (every one of its
    //   refusals kept: nothing he holds a contact or anything on, nothing within 150 nm of him or inside his sensors, nothing busy, nothing while a
    //   contact waits for him; an opening landing until it is in, homeward or gone), in this order: the cast's own, the newest first; then the
    //   starting fleet's, those with no use first (Use), then those he never saw (no contact, never spotted), then the rest. A filler box is
    //   dropped for the try and given back when refused, as Leave does.
    // - Over the cap the home port floor (HomeStockGuard) stops protecting, but for one small group at each main naval base.
    // - Nothing grows it back by itself: the cap rises with his fleet, and the rhythm's arrivals come again within it.
    // - ((1.0.1 package 6: subs count like any ship, and are held to their own share, at most a quarter of its
    //   warships) Within the cap its submarines are at most SubmarineCapShare of its warships afloat (the cap's own count), every submarine
    //   hull counted wherever it sails, one in a surface group too (the 1985 Kiev and Kirov templates' Victor). The gate (SubmarinesFit, read by
    //   Cast.Decide with the arrivals decided and not yet placed): an arrival whose submarines would pass the share is not decided: a submarine
    //   template gives way to the next; a surface template drawn with a submarine slot comes with that slot empty. A landing's escorts carry no
    //   submarine (escort classes only). Over the share, the trim takes submarine groups first (the all-submarine ones, then mixed ones), with
    //   every refusal of RemoveQuietly kept, within MostTrimsPerPlan; ((M1) over the share alone, the cap itself held,
    //   only all-submarine groups: never a mixed or surface group for the share). The surprise submarine (AI/HiddenSubs) is no cast arrival: not held to it.
    internal sealed partial class Rhythm
    {
        // (Item 19: "about 4 groups a plan".)
        public const int MostTrimsPerPlan = 4;

        // ((Package 6) "at most a quarter of its warships".)
        public const double SubmarineCapShare = 0.25;

        // A warship class that is a submarine.
        public static bool SubmarineClass(CampaignState state, IUnitCatalog catalog, string unit) => WarshipClass(state, unit) && catalog.IsSubmarine(unit);

        // The submarines of a group: none in a convoy.
        public static int SubmarinesOf(CampaignState state, IUnitCatalog catalog, TaskForce t) =>
            t.Convoy != null ? 0 : t.Ships.Count(s => SubmarineClass(state, catalog, s.UnitIni));

        // `sideId`'s warships and submarines afloat, its arrivals decided and not yet placed with them (`pending`), in one walk.
        public static (int Warships, int Submarines) Fleet(CampaignState state, IUnitCatalog catalog, string sideId, bool pending = true)
        {
            int warships = 0, submarines = 0;
            foreach (TaskForce t in state.TaskForces)
                if (t.SideId == sideId && t.Convoy == null)
                    foreach (Hull h in t.Ships)
                        if (WarshipClass(state, h.UnitIni))
                        {
                            warships++;
                            if (catalog.IsSubmarine(h.UnitIni))
                                submarines++;
                        }
            if (pending && state.AiSides.TryGetValue(sideId, out SideAiState ai) && ai != null)
                foreach (Arrival a in ai.Arrivals)
                    if (a.GroupId == 0)
                        foreach (string u in a.Classes)
                            if (WarshipClass(state, u))
                            {
                                warships++;
                                if (catalog.IsSubmarine(u))
                                    submarines++;
                            }
            return (warships, submarines);
        }

        // Whether `submarines` of `warships` are within the share.
        public static bool SubmarinesFit(int warships, int submarines) => submarines <= Math.Floor(SubmarineCapShare * warships + 1e-9);

        // How many submarines `sideId` has afloat over its share now (0: none; where the cap does not run, 0).
        public static int SubmarinesOver(CampaignState state, IUnitCatalog catalog, string sideId)
        {
            if (!CapRuns(state, sideId))
                return 0;
            var (warships, submarines) = Fleet(state, catalog, sideId, pending: false);
            return Math.Max(0, submarines - (int)Math.Floor(SubmarineCapShare * warships + 1e-9));
        }

        // The purposes the gate holds to the cap (a landing's own: its escorts in EnemyLandings.Compose). ((1.0.1, game master takeover, package
        // 2) A lane raider (inside the ship cap) and a troop convoy's escort group too.)
        public static bool Capped(ArrivalPurpose purpose) =>
            purpose is ArrivalPurpose.Everyday or ArrivalPurpose.Home or ArrivalPurpose.Peak or ArrivalPurpose.Distraction or ArrivalPurpose.Crossing or ArrivalPurpose.Reinforce
                or ArrivalPurpose.Lane or ArrivalPurpose.Escort;

        // Whether a class is a warship: neither a replenishment ship nor a landing ship (Warships' own test, by class).
        public static bool WarshipClass(CampaignState state, string unit) =>
            !Replenishment.Carrier(state.Definition, unit) && !(state.Definition.ground?.lift != null && state.Definition.ground.lift.ContainsKey(unit));

        // The warships of a group: none in a convoy.
        public static int WarshipsOf(CampaignState state, TaskForce t) => t.Convoy != null ? 0 : t.Ships.Count(s => WarshipClass(state, s.UnitIni));

        // The warships afloat of `sideId` (in port or at sea), and of the player's side.
        public static int Afloat(CampaignState state, string sideId)
        {
            int n = 0;
            foreach (TaskForce t in state.TaskForces)
                if (t.SideId == sideId)
                    n += WarshipsOf(state, t);
            return n;
        }

        public static int HisAfloat(CampaignState state) => state.PlayerSideId == null ? 0 : Afloat(state, state.PlayerSideId);

        // Whether the cap holds for `sideId` now: a side the game master runs for, in a paced campaign (every campaign of the mod; not the tests'
        // frozen one), not switched off by a test world (CampaignState.NoShipCap, never set in a game).
        public static bool CapRuns(CampaignState state, string sideId) => state != null && !state.NoShipCap && Paced(state) && Cast.GameMasterSide(state, sideId);

        // The cap: the difficulty's factor times his side's warships afloat, rounded down.
        public static int CapOf(CampaignState state) => (int)Math.Floor(Of(state).Cap * HisAfloat(state) + 1e-9);

        // How many more warships the game master of `sideId` may bring now: the cap less its afloat and less its arrivals decided and not yet
        // placed (their warship classes). Null where the cap does not run.
        public static int? Room(CampaignState state, string sideId)
        {
            if (!CapRuns(state, sideId))
                return null;
            int pending = 0;
            if (state.AiSides.TryGetValue(sideId, out SideAiState ai) && ai != null)
                foreach (Arrival a in ai.Arrivals)
                    if (a.GroupId == 0)
                        pending += a.Classes.Count(u => WarshipClass(state, u));
            return CapOf(state) - Afloat(state, sideId) - pending;
        }

        // Whether `sideId` is over its cap now (its afloat alone).
        public static bool OverCap(CampaignState state, Invasions invasions, string sideId) =>
            CapRuns(state, sideId) && Afloat(state, sideId) > CapOf(state);

        // ((Item 19) How many it took off, side-wide: the long run's and the tests' readout.)
        internal int Trimmed { get; private set; }

        // ((Package 6) Of them, the submarines taken off: the tests' readout.)
        internal int SubmarinesTrimmed { get; private set; }

        // (See the class) Over the cap, up to MostTrimsPerPlan groups leave quietly, in the trim's order, until it is under.
        private void Trim(string sideId, SideAiState ai)
        {
            if (!CapRuns(_state, sideId))
                return;
            int over = Afloat(_state, sideId) - CapOf(_state);
            // ((Package 6) And its submarines over their share: the submarine groups first.)
            var (fleetWarships, fleetSubmarines) = Fleet(_state, _catalog, sideId, pending: false);
            bool SubsOver() => !SubmarinesFit(fleetWarships, fleetSubmarines);
            if (over <= 0 && !SubsOver())
                return;
            RhythmState r = ai.Rhythm;
            List<TaskForce> ours = _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0).ToList();
            var guard = new HomeStockGuard(_state, _context?.Invasions, Stocks(sideId, ours), overCap: true);
            var (sendable, his) = UseWorld(sideId, ai, ours);
            double back = Of(_state).BackHours;
            SideIntel intel = _state.PlayerSideId != null ? _state.IntelOf(_state.PlayerSideId) : null;
            bool Unseen(TaskForce t) => intel == null || !intel.Contacts.ContainsKey(t.Id) && !intel.Spotted.ContainsKey(t.Id);
            // (The order: the cast's own, newest first; then the starting fleet's, no use, then unseen, then the rest; the state's list within.)
            // ((Package 6) Over the submarine share: the submarine groups ahead of all the rest, the all-submarine ones first, then the mixed.)
            bool subsFirst = SubsOver();
            int SubOrder(TaskForce t) => !subsFirst ? 0 : SubmarinesOf(_state, _catalog, t) is int n && n > 0 ? (n == WarshipsOf(_state, t) ? 0 : 1) : 2;
            var order = ours.Where(t => WarshipsOf(_state, t) > 0)
                .Select((t, i) => (Group: t, Index: i, Cast: t.Ships.Any(s => s.CastAdded)))
                .OrderBy(x => SubOrder(x.Group))
                .ThenBy(x => x.Cast ? 0 : 1)
                .ThenByDescending(x => x.Cast ? x.Group.Id : 0)
                .ThenBy(x => x.Cast ? 0 : Use(ai, x.Group, guard, his, sendable, back) == null ? 0 : Unseen(x.Group) ? 1 : 2)
                .ThenBy(x => x.Index)
                .Select(x => x.Group)
                .ToList();
            int trimmed = 0;
            foreach (TaskForce group in order)
            {
                if (trimmed >= MostTrimsPerPlan || over <= 0 && !SubsOver())
                    return;
                int submarines = SubmarinesOf(_state, _catalog, group);
                // ((M1) Only the share over: only an all-submarine group is trimmed for it; a mixed group (a KUG with its
                // Victor) never, nor a surface group: taking one would cut its surface fleet and worsen the ratio.)
                if (over <= 0 && (submarines == 0 || submarines != WarshipsOf(_state, group)))
                    continue;
                if (guard.Keeps(group))
                    continue;
                // ((Rebalance trial) Nor a capital group that is no landing's feint: kept for the peaks (Rhythm.Use).)
                if (KeepsCapital(ai, group) || CapitalStays(ai, group))
                    continue;
                // ((Red submarine patrols trimmed away on day 0 must stay if the scenario places them)
                // Never a group on one of the campaign's standing patrols (campaign.json "patrols": the Java force's boats, the far pairs, an SSBN
                // bastion): trimmed, the commander would only refill the patrol with another group.)
                if (_state.Definition.patrols.Any(p => p.force == group.Name))
                    continue;
                AiTask task = ai.TaskOf(group.Id);
                // (A filler box only (a sortie's, a coastal one): a raider's lane task stays, RemoveRefusal says it is busy.)
                int index = task is LaneTask { Kind: LaneTask.Sortie or LaneTask.Coastal } ? ai.Tasks.IndexOf(task) : -1;
                if (index >= 0)
                    ai.Tasks.RemoveAt(index);
                int warships = WarshipsOf(_state, group);
                GeoPoint at = group.AtSea || !(_state.Base(group.PortId) is BaseDefinition port) ? group.Position : _state.Position(port);
                string fromPort = group.AtSea ? null : group.PortId;
                if (_cast.RemoveQuietly(group) != null)
                {
                    if (index >= 0)
                        ai.Tasks.Insert(Math.Min(index, ai.Tasks.Count), task);
                    continue;
                }
                guard.Gone(group);
                r.NoUseSince.Remove(group.Id);
                r.BeatenAt.Remove(group.Id);
                r.RemovedFor[RegionKey(_state, at)] = _state.Now;
                if (fromPort != null)
                    r.LeftPort[fromPort] = _state.Now;
                over -= warships;
                fleetWarships -= warships;
                fleetSubmarines -= submarines;
                trimmed++;
                Trimmed++;
                if (submarines > 0)
                    SubmarinesTrimmed += submarines;
            }
        }
    }
}
