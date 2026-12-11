using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q2.2: in a base all aircraft of the same type are in 1 squadron, new arrivals included) The
    // squadron rule, of every side in every campaign ((1.0.1: the data changed too, and the enemy one squadron a type, the same rule
    // for the AI) the player's, the Career allies', the enemy's with or without the game master):
    // - at a land base ONE squadron per aircraft type, whatever nation flies them (mixed nations share it: each aircraft keeps its own flag,
    //   Airframe.Nation, where it isn't its squadron's);
    // - aircraft arriving where their type is (new from the shipyard, Shipyards.DeliverAircraft; rebased by a landing flight, AirOperations.Land;
    //   a squadron withdrawn from a field taken, Invasions; moved off a Career air start's field, CareerStarts; brought by the game master,
    //   Cast.MakeAir) MERGE into its squadron, which keeps its name; with none of their type there they form one as the mod names new squadrons;
    // - an older save's (and a new campaign's) several squadrons of one type at one base become one as it loads (CampaignSim), keeping the name
    //   of the largest; airframes with their readiness, arming and maintenance move as they are, so do those in the air (their flight is
    //   re-pointed to the squadron they belong to now, and lands into it), and everything naming a squadron folded away (flights, flights arming,
    //   reliefs, orders, the AI's air tasks (its standing patrols among them), its detachments, its record in the campaign's log) goes to the one it
    //   joined; the AI's own records follow their aircraft (Follow: the game master's strength of each squadron at the start, SideAiState.
    //   Squadrons, and when it last flew, SquadronFlew), so that nothing it gives back (Cast.AircraftBack) is given twice and no move reads as a
    //   loss; the game master's own aircraft stay its own wherever they join (Airframe.CastAdded).
    // Aboard a carrier the wing is already counted by type (CarrierWing.Aircraft: one "squadron" a type, arrivals added to its count), so nothing
    // changes there. Not pooled: an airlift fleet (its depot's transports, Squadron.AirliftOf, flown only as airlifts) and a carrier's wing ashore
    // (Squadron.DetachedFromHullId: her aircraft, flying back aboard).
    internal static class SquadronRule
    {
        // Whether the rule holds for a side's squadrons: every side's ((1.0.1) the AI's too, its planning by squadron reading the one of a type).
        public static bool Applies(CampaignState state, string sideId) => sideId != null;

        // A squadron of the base's pool: not an airlift fleet nor a carrier's wing ashore.
        public static bool Pooled(Squadron squadron) => squadron != null && squadron.AirliftOf == null && squadron.DetachedFromHullId == 0;

        // ((1.0.3, A6: fly home only) The same at its base now: nor, in Career, aircraft of the player's away at a
        // field outside his post (Career.Away): that field's command, his to fly home only, but kept apart from its own squadrons: nothing
        // arriving there joins them (deliveries included), no reload merges them.)
        public static bool Pooled(CampaignState state, Squadron squadron) => Pooled(squadron) && !Career.Away(state, squadron);

        // The squadron of a type at a base (of the side's pool), `except` aside; null when none holds that type.
        public static Squadron TypeAt(CampaignState state, string baseId, string sideId, string unitIni, Squadron except = null)
        {
            List<Squadron> squadrons = state.Squadrons;
            for (int i = 0; i < squadrons.Count; i++)
            {
                Squadron s = squadrons[i];
                if (s == except || s.BaseId != baseId || s.SideId != sideId || !Pooled(state, s))
                    continue;
                for (int j = 0; j < s.Airframes.Count; j++)
                    if (s.Airframes[j].UnitIni == unitIni)
                        return s;
            }
            return null;
        }

        // The flag an aircraft of a squadron flies: its own when it has one (Airframe.Nation), else its squadron's (Flags.OfAircraft).
        public static string NationOf(CampaignState state, Squadron squadron, Airframe airframe) =>
            !string.IsNullOrEmpty(airframe.Nation) ? airframe.Nation : Flags.OfAircraft(state, squadron, airframe.UnitIni);

        // An aircraft keeps the flag `nation` in `squadron`: none of its own when that is its squadron's.
        public static void KeepFlag(CampaignState state, Squadron squadron, Airframe airframe, string nation) =>
            airframe.Nation = nation == null || nation == Flags.OfAircraft(state, squadron, airframe.UnitIni) ? null : nation;

        // An aircraft moved from one squadron into another, as it is (status, arming, maintenance, tanker load), its flag kept.
        public static void Move(CampaignState state, Airframe airframe, Squadron from, Squadron into)
        {
            Follow(state, from, into, airframe);
            string nation = NationOf(state, from, airframe);
            from.Airframes.Remove(airframe);
            if (!into.Airframes.Contains(airframe))
                into.Airframes.Add(airframe);
            KeepFlag(state, into, airframe, nation);
        }

        // ((1.0.1, the squadron rule for every side) The game master's record of the squadron `airframe` leaves (Cast.Keep's strength at the start
        // and last count, by the root squadron: a detachment's its parent's) follows it to the squadron it joins, one aircraft's worth, when that
        // is another root: no aircraft is given back twice (Cast.AircraftBack fills a squadron up to its start), none moved reads as lost. The
        // game master's own aircraft (Airframe.CastAdded) are in no record. A root with no record yet gets one of its own aircraft now. Nothing for
        // a side with no such record (the player's).
        public static void Follow(CampaignState state, Squadron from, Squadron into, Airframe airframe)
        {
            if (airframe == null || airframe.CastAdded || from == null || into == null || from.SideId == null || !state.AiSides.TryGetValue(from.SideId, out AI.SideAiState ai))
                return;
            int fromRoot = from.ParentId != 0 ? from.ParentId : from.Id, intoRoot = into.ParentId != 0 ? into.ParentId : into.Id;
            if (fromRoot == intoRoot || !ai.Squadrons.TryGetValue(fromRoot, out AI.SquadronRecord record))
                return;
            bool start = record.Start > 0, seen = record.Seen > 0;
            if (start)
                record.Start--;
            if (seen)
                record.Seen--;
            if (!ai.Squadrons.TryGetValue(intoRoot, out AI.SquadronRecord to))
            {
                int own = state.Squadrons.Where(s => s.Id == intoRoot || s.ParentId == intoRoot).Sum(s => s.Airframes.Count(a => !a.CastAdded));
                ai.Squadrons[intoRoot] = to = new AI.SquadronRecord { Type = airframe.UnitIni, Start = own, Seen = own };
            }
            if (start)
                to.Start++;
            if (seen)
                to.Seen++;
        }

        // A name for a new squadron of a type at a field ("F-15C Eagle Squadron, Kadena", as the shipyard names one), unique there.
        public static string NewName(CampaignState state, IUnitCatalog catalog, string unitIni, BaseDefinition field)
        {
            string stem = $"{catalog.DisplayName(unitIni)} Squadron, {field?.name ?? "?"}", name = stem;
            for (int n = 2; state.Squadrons.Any(s => s.Name == name); n++)
                name = $"{stem} {n}";
            return name;
        }

        // Everything that names squadron `fromId` for aircraft of `unitIni` (null: any) names `intoId` instead: flights, flights arming,
        // reliefs, orders, the AI's air tasks, the salvoes they let go (the recap's credit).
        public static void Repoint(CampaignState state, int fromId, int intoId, string unitIni = null)
        {
            if (fromId == intoId)
                return;
            bool Of(string type) => unitIni == null || type == unitIni;
            foreach (Flight f in state.Flights)
                if (f.SquadronId == fromId && Of(f.UnitIni))
                    f.SquadronId = intoId;
            foreach (PendingFlight p in state.PendingFlights)
                if (p.SquadronId == fromId && Of(p.UnitIni))
                    p.SquadronId = intoId;
            foreach (ReliefStation r in state.ReliefStations)
                if (r.SquadronId == fromId && Of(r.UnitIni))
                    r.SquadronId = intoId;
            foreach (BuildOrder o in state.BuildOrders)
                if (o.SquadronId == fromId && Of(o.UnitIni))
                    o.SquadronId = intoId;
            // ((Rework G10) The squadron on a front follows its aircraft; where they went another field, FrontSupports sees it moved.)
            foreach (FrontSupport f in state.FrontSupports)
                if (f.SquadronId == fromId && Of(f.UnitIni))
                    f.SquadronId = intoId;
            FrontEffects.Repoint(state, fromId, intoId, unitIni);
            foreach (Salvo s in state.Salvos)
                if (s.SquadronId == fromId && Of(s.UnitIni))
                    s.SquadronId = intoId;
            foreach (AI.SideAiState ai in state.AiSides.Values)
                foreach (AI.AirMissionTask t in ai.Tasks.OfType<AI.AirMissionTask>())
                    if (t.SquadronId == fromId && Of(t.UnitIni))
                        t.SquadronId = intoId;
        }

        // A squadron folded into another: its aircraft (their flags kept), everything that names it (Repoint), its own detachments and its
        // record in the campaign's log go to `into`; it is gone. (AirOperations' detachments, 0.24.3, and the rule's merges.)
        public static void Fold(CampaignState state, Squadron from, Squadron into)
        {
            if (from == null || into == null || from == into)
                return;
            CampaignLogs.Fold(state, from, into);
            foreach (Airframe a in from.Airframes.ToList())
                Move(state, a, from, into);
            from.Airframes.Clear();
            Repoint(state, from.Id, into.Id);
            foreach (Squadron s in state.Squadrons)
                if (s.ParentId == from.Id && s != into)
                    s.ParentId = into.Id;
            if (into.ParentId == from.Id)
                into.ParentId = from.ParentId;
            FoldRecords(state, from, into);
            state.Squadrons.Remove(from);
        }

        // ((1.0.1, the squadron rule for every side) The AI's own records of a squadron folded away go to the one it joined: what is left of the
        // game master's record (the aircraft it lost since the start, its aircraft having moved already: Follow) added to the joiner's root's, and
        // its last mission's time where it is the later. Nothing where `from` was a detachment of `into` (one root) or the side keeps none.
        private static void FoldRecords(CampaignState state, Squadron from, Squadron into)
        {
            int intoRoot = into.ParentId != 0 ? into.ParentId : into.Id, fromRoot = from.ParentId != 0 ? from.ParentId : from.Id;
            if (from.SideId == null || fromRoot == intoRoot || !state.AiSides.TryGetValue(from.SideId, out AI.SideAiState ai))
                return;
            if (ai.Squadrons.TryGetValue(from.Id, out AI.SquadronRecord left))
            {
                ai.Squadrons.Remove(from.Id);
                if (!ai.Squadrons.TryGetValue(intoRoot, out AI.SquadronRecord to))
                {
                    int own = state.Squadrons.Where(s => s.Id == intoRoot || s.ParentId == intoRoot).Sum(s => s.Airframes.Count(a => !a.CastAdded));
                    ai.Squadrons[intoRoot] = to = new AI.SquadronRecord { Type = left.Type, Start = own, Seen = own };
                }
                to.Start += left.Start;
                to.Seen += left.Seen;
            }
            if (ai.SquadronFlew.TryGetValue(from.Id, out DateTime flew))
            {
                ai.SquadronFlew.Remove(from.Id);
                if (!ai.SquadronFlew.TryGetValue(into.Id, out DateTime there) || there < flew)
                    ai.SquadronFlew[into.Id] = flew;
            }
        }

        // Every base's squadrons of every side made one a type (an older save's as it loads, a new campaign's as it starts). The number of
        // squadrons folded away. ((1.0.1) First an older save's game master squadrons' aircraft marked its own (Airframe.CastAdded), so that they
        // stay so in whichever squadron they join, and the squadron's flag cleared: from then on the aircraft carry it, and the side's own
        // aircraft that join that squadron later never turn into its arrivals at a reload.)
        public static int MergeAll(CampaignState state, IUnitCatalog catalog)
        {
            foreach (Squadron s in state.Squadrons)
                if (s.CastAdded)
                {
                    foreach (Airframe a in s.Airframes)
                        a.CastAdded = true;
                    s.CastAdded = false;
                }
            int folded = 0;
            foreach (string baseId in state.Squadrons.Where(s => Applies(state, s.SideId) && Pooled(s)).Select(s => s.BaseId).Distinct().ToList())
                folded += Merge(state, catalog, baseId);
            return folded;
        }

        // A base's squadrons of each side made one a type: each type's aircraft go to the squadron holding the most of them (the
        // largest keeps its name; one already kept for another type passed over, a new one formed when every holder is), with their status,
        // arming, maintenance and flags as they are; flights, flights arming, reliefs, orders and AI tasks of each type follow their aircraft;
        // a squadron left with none folded into the one that took the most of its aircraft. The number folded away.
        // `arriving`: squadrons just come to the base (withdrawn there, moved off a Career air start's field): the base's own squadron of a type
        // keeps its name, as for a landing flight or a delivery; only where it has none of the type does an arriving one keep its own.
        public static int Merge(CampaignState state, IUnitCatalog catalog, string baseId, ICollection<Squadron> arriving = null)
        {
            int folded = 0;
            foreach (string sideId in state.Squadrons.Where(s => s.BaseId == baseId && Pooled(s) && Applies(state, s.SideId)).Select(s => s.SideId).Distinct().ToList())
            {
                List<Squadron> pool = state.Squadrons.Where(s => s.BaseId == baseId && s.SideId == sideId && Pooled(state, s)).ToList();
                var types = pool.SelectMany(s => s.Airframes).GroupBy(a => a.UnitIni)
                    .Select(g => (Type: g.Key, Count: g.Count())).OrderByDescending(t => t.Count).ThenBy(t => t.Type, StringComparer.Ordinal).ToList();
                bool split = pool.Any(s => s.Airframes.Select(a => a.UnitIni).Distinct().Count() > 1);
                if (!split && types.Count == pool.Count(s => s.Airframes.Count > 0))
                    continue;
                var keeper = new Dictionary<string, Squadron>();
                var kept = new HashSet<Squadron>();
                foreach (var (type, _) in types)
                {
                    int Of(Squadron s) => s.Airframes.Count(a => a.UnitIni == type);
                    List<Squadron> holders = pool.Where(s => Of(s) > 0).OrderBy(s => arriving != null && arriving.Contains(s) ? 1 : 0)
                        .ThenByDescending(Of).ThenByDescending(s => s.Airframes.Count).ThenBy(s => s.Id).ToList();
                    Squadron keep = holders.FirstOrDefault(s => !kept.Contains(s));
                    if (keep == null)
                    {
                        Squadron largest = holders[0];
                        keep = new Squadron { Id = state.NextId(), Name = NewName(state, catalog, type, state.Base(baseId)), SideId = sideId, BaseId = baseId,
                                              Nation = largest.Nation };
                        state.Squadrons.Add(keep);
                        pool.Add(keep);
                    }
                    kept.Add(keep);
                    keeper[type] = keep;
                }
                // Each aircraft to its type's squadron; who took the most of each squadron's.
                var took = new Dictionary<Squadron, Dictionary<Squadron, int>>();
                foreach (Squadron s in pool.ToList())
                    foreach (Airframe a in s.Airframes.ToList())
                    {
                        Squadron into = keeper[a.UnitIni];
                        if (into == s)
                            continue;
                        Move(state, a, s, into);
                        if (!took.TryGetValue(s, out Dictionary<Squadron, int> by))
                            took[s] = by = new Dictionary<Squadron, int>();
                        by[into] = (by.TryGetValue(into, out int n) ? n : 0) + 1;
                        Repoint(state, s.Id, into.Id, a.UnitIni);
                    }
                foreach (var gave in took)
                {
                    Squadron s = gave.Key;
                    if (s.Airframes.Count > 0 || kept.Contains(s))
                        continue;
                    Fold(state, s, gave.Value.OrderByDescending(x => x.Value).ThenBy(x => x.Key.Id).First().Key);
                    folded++;
                }
            }
            return folded;
        }
    }
}
