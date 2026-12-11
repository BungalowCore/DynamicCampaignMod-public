using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P9, packages A, B and C, A1) The war around the player in
    // Career, below the theatre post: the allied fleets' losses since the takeover come back as deliveries to their ports, like for like, never
    // above their starting size, faster when his side is behind and slower when it is ahead ("1. A soft brake both ways"; "1. Delivered to a port,
    // with a message"; "A sunk allied carrier or battleship: lost for good").
    // - Who is an ally (A): a task force of his side whose node is outside his post (CommandTree.Inside false), under a fleet, not a convoy, not
    //   lent to him (Hull.LoanedFor); a squadron of his side at a field outside his post, under a fleet, not an airlift fleet, not a carrier's wing
    //   ashore, no transports. His own command never counts and is never touched.
    // - The starting size (A1): at the first plan P9 runs (a new game: the enemy's takeover; an older save: that plan), every allied hull (capital
    //   ships left out: never owed) and airframe, by id, in its fleet's row (AlliedWarState.Fleets), with its class or type, its flag and the sector
    //   it was last seen in.
    // - The shortfall (A3): an entry whose hull or airframe exists nowhere on his side any more (sunk, shot down, trapped in a port that fell).
    //   One moved to another fleet, lent, in refit or taken into his command is not lost. A replacement takes its entry's place (its new id), so a
    //   fleet's row never grows: never above the starting size.
    // - The rebase (A2, D5): at every plan, each entry marked inside his post or not (a hull or airframe there, or a lost one last seen there):
    //   never owed while inside, but kept, so a ship lent to him and back is owed again; a fleet now inside his post is dropped with its delivery
    //   decided: his ships come by his own requests, as today; once outside again (a relief, a new post), its starting size is taken again as
    //   it is then (AlliedWarState.Dropped). An airframe boarded onto a carrier leaves its row (Boarded).
    // - Who is winning: Lead, the war-will gap's swing from its starting gap, the same both ways (the existing measure, behindBy).
    // - Ship deliveries (B): a fleet's next delivery decided when its shortfall first appears and after each one (NextAt, by Lead then); at it, up
    //   to ShipsPerDelivery of its lost ships, the classes most short first, made new in a port of the fleet's own sectors outside his post (its
    //   fleet base, else its depot, else its other ports nearest the base) that is held, supplied, whose sector takes new groups
    //   (CommandNode.Reinforce) and that his side does not know to be under attack (a detected and identified landing force within
    //   UnderAttackNm, a landing warning naming it, enemy troops ashore, a battle fought within UnderAttackNm in the last BattleHours); one
    //   group per kind (surface ships, submarines, landing ships, empty) and flag, each under its port's sector by the Reinforce tick; one
    //   Routine line, no
    //   pause, no fast-forward stop. None that day: still due, the next plan looks again.
    // - Aircraft (C): on their own due time (AircraftAt, the same rule), up to AircraftPerDelivery of its lost airframes to a field of the
    //   fleet's own sectors outside his post in the ships' order, no further than the field's room (FieldLimits): what does not fit waits. No
    //   line of their own (the Routine line counts ships). ((1.0.5, B5) Each to the field it was last seen at when that field takes it and its
    //   runway is open; the rest as before: DeliverAircraft.)
    // ((1.0.1: the friendly AI always maintains its starting forces with no time constraints) The deliveries come at
    // the first plan that finds a loss, all of it at once (AtOnce), to a port or field of the fleet's own sectors first, else the nearest safe one
    // of his side (AnyPortAfterOwn). Career below the theatre post only, as before (On; Career allies only: nothing free in
    // Theatre Commander nor at the theatre post).)
    // Everything on CampaignAI's plan clock (its own Through), from CampaignAI.UpdateCommand; nothing rolled (every choice is the state's own, in
    // a fixed order), the times decided ahead and saved, so a reload replays the same deliveries. Nothing here removes an allied unit.
    internal sealed class AlliedWar
    {
        // ((Proposed) The pace by Lead: every 4 days when even, 3 when his side is behind, 6 when ahead; up to 3 ships and 12
        // aircraft a delivery; "under attack" a detected landing force within 200 nm, a landing warning of the last 72 h.)
        // ((1.0.1: the friendly AI always maintains its starting forces with no time constraints) No longer the game's
        // rule while AtOnce is on: every loss owed comes back at the first plan that finds it (CampaignAI.PlanEveryHours), all of it in one
        // delivery (no ShipsPerDelivery or AircraftPerDelivery cap; a field's room still limits aircraft), never above the starting size.)
        public const double DaysEven = 4, DaysBehind = 3, DaysAhead = 6;
        public const int ShipsPerDelivery = 3, AircraftPerDelivery = 12;

        // ((Tests) Off: the old cadence by Lead and the caps per delivery, to show their tests fail.)
        internal static bool AtOnce = true;
        public const double UnderAttackNm = 200, LandingWarnedHours = 72;
        // ((Proposed) "A battle is on": a battle fought within UnderAttackNm in the last 24 h (a battle is settled within
        // the step it is found in, so none is ever going on when the plan looks; the clock stands still while one waits for him).)
        public const double BattleHours = 24;
        public const int BattlesKept = 50;
        public const int DeliveriesKept = 50;

        // Kinds of a delivery's groups: one group each.
        private const int Surface = 0, Submarines = 1, LandingShips = 2;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Shipyards _yards;

        // ((Tests) Off: the rule switched off, to show its tests fail.)
        internal static bool Enabled = true;

        public AlliedWar(CampaignState state, IUnitCatalog catalog, Shipyards yards)
        {
            _state = state;
            _catalog = catalog;
            _yards = yards;
        }

        // Whether P9 runs: Career, a post of his below the theatre (none: Theatre Commander; a post gone: none), the sea regions baked, an enemy side
        // the game master runs for past its takeover, not the tutorial.
        public static bool On(CampaignState state)
        {
            CommandTree tree = state?.Command;
            if (!Enabled || !Career.On(state) || tree == null || !tree.HasPost || !(tree.PlayerNode is CommandNode post) || post.Level == CommandLevel.Theatre
                || !Rhythm.Paced(state) || state.Definition.tutorial)
                return false;
            return EnemyTakenOver(state);
        }

        private static bool EnemyTakenOver(CampaignState state)
        {
            foreach (SideDefinition side in state.Definition.sides)
                if (!state.IsPlayerSide(side.id) && Rhythm.RunsFor(state, side.id))
                    return true;
            return false;
        }

        // ("Who is winning" is the war-will gap's swing from its starting gap, the same both ways) +1 his side ahead by
        // behindBy or more beyond the gap it started with, -1 behind by as much, else 0. Not WarWill.Behind (it excuses only the lower side's
        // starting gap: in East Asia it would work one way). Read once a plan; nothing saved.
        public static int Lead(CampaignState state)
        {
            string his = state?.PlayerSideId;
            if (his == null || !WarWill.On(state))
                return 0;
            string enemy = state.Definition.sides.FirstOrDefault(s => s.id != his)?.id;
            if (enemy == null)
                return 0;
            double swing = WarWill.Of(state, his) - WarWill.Of(state, enemy) - (WarWill.StartOf(state, his) - WarWill.StartOf(state, enemy));
            double by = state.Definition.warWill?.behindBy ?? 15;
            return swing >= by - 1e-9 ? 1 : swing <= -by + 1e-9 ? -1 : 0;
        }

        // The days to a fleet's next delivery by Lead now.
        public static double DaysFor(int lead) => lead > 0 ? DaysAhead : lead < 0 ? DaysBehind : DaysEven;

        // ((Rework P9, E: the enemy presses the side that is winning a little harder and the side that is losing a little less)
        // The brake on the enemy's pressure: in the rhythm's measure (Rhythm.Measure) the ALLIED part of each sea region (his side's groups at sea
        // outside his command) gets its share, top and floor times BrakeFactor: 1 + BrakeStep x Lead (proposed: 1.15 when his side is ahead,
        // 0.85 when it is behind, 1 when even). What his own command meets is never changed. Only while P9 runs (On): never in Theatre Commander
        // nor at the theatre post. Read once a plan, nothing saved.)
        // ((Rebalance trial, from the campaign statistics) 0.15 -> 0.4.)
        public const double BrakeStep = 0.4;

        // ((Tests) Off: no brake (the old rule), to show its tests fail.)
        internal static bool BrakeOn = true;

        // ((P9: the brake must not change what his own command meets when an allied group shares his sea region)
        // A region where a group of his command is at sea (RegionPace.Mine > 0) is measured as before P9, its allied groups too: unbraked and
        // unraised by the battle elsewhere. Everything that fills his groups reads the region's totals (Rhythm.Everyday and Draw's room,
        // Commander.SendToShare's Met and the region's top, the attacks' and shadows' tops, Rhythm.Allows, OverTheTop), and what is sent at an
        // ally there counts in them, also at the next plans. (Tests) Off: the allied part of such a region braked as elsewhere.)
        internal static bool BrakeSparesHisRegions = true;

        // ((1.0.1, rankPace: 30 % at Captain, shrinking each rank, gone at Vice Admiral) Times (1 - RankEase) too.)
        public static double BrakeFactor(CampaignState state) =>
            On(state) ? (BrakeOn ? 1 + BrakeStep * Lead(state) : 1) * (1 - RankEase(state)) : 1;

        // ((1.0.1, rankPace: 30 % at Captain, shrinking each rank, gone at Vice Admiral; Career only) While he is a junior
        // Career officer, the enemy's pressure on the allied fleets (BrakeFactor) and his land divisions' strength (LandBattle's hour) are
        // this much lower: RankEaseAtCaptain at Captain, less by a third of it each rank, nothing from RankEaseGoneAt (Vice Admiral) up
        // (0.3, 0.2, 0.1, 0). Read where it is used (a plan, the land war's hour), nothing saved.)
        public const double RankEaseAtCaptain = 0.3;
        public const int RankEaseGoneAt = 3;

        // ((Tests) Off: no ease by rank (the 1.0 rule), to show its tests fail.)
        internal static bool RankPaceOn = true;

        public static double RankEase(CampaignState state) =>
            RankPaceOn && Career.On(state) ? RankEaseAtCaptain * Math.Max(0, RankEaseGoneAt - PlayerCommander.RankIndex(state)) / RankEaseGoneAt : 0;

        // --- The plan --------------------------------------------------------------------------------------------------------------

        // Once a plan (CampaignAI.PlanEveryHours, its own Through): a step between plans does nothing.
        public void Run()
        {
            // (Between plans: one comparison, before anything else.)
            if (_state.Command?.Allied is AlliedWarState kept && kept.Through != default && _state.Now < kept.Through.AddHours(CampaignAI.PlanEveryHours))
                return;
            if (!On(_state))
                return;
            CommandTree tree = _state.Command;
            AlliedWarState w = tree.Allied ??= new AlliedWarState();
            w.Through = _state.Now;
            Present present = Look(tree);
            if (w.StartAt == default)
                Take(w, tree);
            Rebase(w, tree, present);
            // ((1.0.1) The deliveries whose sailing home was refused, tried again.)
            if (w.SailingHome.Count > 0)
                SailHomeAgain(w, tree);
            // (A fleet back outside his post, after a relief or a new post: its starting size taken again, as it is now.)
            foreach (string fleet in w.Dropped.ToList())
                if (!(tree.FleetNode(fleet) is CommandNode node))
                    w.Dropped.Remove(fleet);
                else if (!tree.Inside(node) && RetakeFleets)
                {
                    w.Dropped.Remove(fleet);
                    if (!w.Fleets.ContainsKey(fleet))
                        Take(w, tree, fleet);
                }
            int lead = Lead(_state);
            foreach (KeyValuePair<string, AlliedFleetRow> row in w.Fleets)
            {
                AlliedFleetRow fleet = row.Value;
                FleetDefinition def = _state.Definition.fleets?.FirstOrDefault(f => f.id == row.Key);
                AlliedDelivery delivery = null;
                // (Ships and aircraft each on their own due time: a delivery of one never moves the other's, and a due one with no place today
                // stays due, so the next plan looks again.)
                if (Due(ref fleet.NextAt, Owed(fleet.Ships, present.Hulls), lead) && def != null
                    && DeliverShips(tree, def, fleet, present, delivery ??= new AlliedDelivery { At = _state.Now, FleetId = row.Key }))
                    fleet.NextAt = Owed(fleet.Ships, present.Hulls) ? Next(lead) : default;
                if (Due(ref fleet.AircraftAt, Owed(fleet.Aircraft, present.Airframes), lead) && def != null
                    && DeliverAircraft(tree, def, fleet, present, delivery ??= new AlliedDelivery { At = _state.Now, FleetId = row.Key }))
                    fleet.AircraftAt = Owed(fleet.Aircraft, present.Airframes) ? Next(lead) : default;
                if (delivery != null && (delivery.HullIds.Count > 0 || delivery.Aircraft > 0))
                {
                    w.Delivered.Add(delivery);
                    if (w.Delivered.Count > DeliveriesKept)
                        w.Delivered.RemoveRange(0, w.Delivered.Count - DeliveriesKept);
                }
            }
            // ((1.0.1, carrierAir) The allied carriers' wings, Career below the theatre post only.)
            if (On(_state))
                RefillAlliedWings(w, tree, present);
            // (G) Help, when he is clearly outmatched: after the deliveries, on this same plan.
            HelpLook(w, tree);
            CharterTonnage(w);
        }

        // ((1.0.4: the allies buy tonnage back often, +5 % every 6 h
        // to 100 %, free as the allied ships that are replaced) In Career below the theatre post he may not buy merchant tonnage himself
        // (Career.SideWideRefused) and nobody did: his side's fleet only regrew (LaneFlow.GrowthShare a day). Now, while it is under what the
        // lanes need, its theatre commander charters LaneFlow.BuyShare of the need every TonnageEveryHours, free, never past the need
        // (LaneFlow.Charter). One Routine line each TonnageToldEveryHours at most. On the plan clock, nothing rolled.
        public const double TonnageEveryHours = 6, TonnageToldEveryHours = 24;

        // ((Tests) Off: nobody charters (the rule before), to show its tests fail.)
        internal static bool AlliedTonnage = true;

        // The lanes' flow (set by CampaignSim, which owns it; null in a context without lanes: then none of this).
        internal LaneFlow Flow { get; set; }

        private void CharterTonnage(AlliedWarState w)
        {
            if (!AlliedTonnage || Flow == null || w.TonnageAt != default && (_state.Now - w.TonnageAt).TotalHours < TonnageEveryHours)
                return;
            string side = _state.PlayerSideId;
            if (!Flow.Charter(side))
                return;
            w.TonnageAt = _state.Now;
            if (w.TonnageToldAt != default && (_state.Now - w.TonnageToldAt).TotalHours < TonnageToldEveryHours)
                return;
            w.TonnageToldAt = _state.Now;
            _state.Tell(side, $"The theatre commander chartered merchant tonnage: the merchant fleet is now {Flow.PoolShareOf(side):P0} of what the lanes need.",
                MessageKind.Supply, MessageLevel.Routine);
        }

        // ((1.0.1, carrierAir: in Career the allied AI replenishes over time at sea, nothing under the player;
        // one aircraft a day) Each allied carrier (a carrier or CVS of a task force outside his post, not a convoy, not lent) gets one lost
        // aircraft back every WingRefillHours, at sea or in port, the type most short first: CarrierWings.GiveBack, as the game master's in
        // port (Cast.RefillWings); never what is aloft or ashore (CarrierWings.LostOf). Up to (maintain
        // its starting forces): her starting wing for a carrier never in his command (her whole wing, or campaign.json's startingWingStrength
        // share of it: the Midway's half, the Constellation's 40 %, CarrierWings.StartCount; from the campaign's data, a 1.0 save too); for one
        // that was, her wing as it was when she left it (AlliedWarState.Wings,
        // taken then), so nothing he lost in his command comes back. While she is in his command: nothing, and her entry is marked (WingsHis)
        // and any earlier top forgotten. On the plan clock; nothing told.
        public const double WingRefillHours = 24;

        // ((Tests) Off: no allied carrier refills (the 1.0 rule), to show its tests fail.)
        internal static bool AlliedWingsRefill = true;

        private void RefillAlliedWings(AlliedWarState w, CommandTree tree, Present present)
        {
            if (!AlliedWingsRefill)
                return;
            foreach (TaskForce group in _state.TaskForces)
            {
                if (group.SideId != _state.PlayerSideId || group.Convoy != null || !(tree.NodeOf(group.Id) is CommandNode node))
                    continue;
                bool his = tree.Inside(node);
                foreach (Hull hull in group.Ships)
                {
                    ShipSpec spec = _catalog.Ship(hull.UnitIni);
                    if (spec == null || !CarrierWings.Tracked(spec, hull))
                        continue;
                    if (his || hull.LoanedFor != 0)
                    {
                        // (In his command: nothing; a top taken before is forgotten, a new one taken when she leaves.)
                        w.WingsHis.Add(hull.Id);
                        w.Wings.Remove(hull.Id);
                        continue;
                    }
                    if (w.WingsHis.Remove(hull.Id))
                    {
                        var left = new Dictionary<string, int>(StringComparer.Ordinal);
                        foreach (var (type, aboard) in CarrierWings.Aboard(spec, hull))
                            left[type] = aboard + CarrierWings.AloftOf(_state, hull, type);
                        w.Wings[hull.Id] = left;
                    }
                    if (hull.Wing == null || w.WingRefilled.TryGetValue(hull.Id, out DateTime last) && (_state.Now - last).TotalHours < WingRefillHours)
                        continue;
                    w.Wings.TryGetValue(hull.Id, out Dictionary<string, int> top);
                    // (The type most short of its top, by what is lost (aboard and aloft below it); ties by name.)
                    string most = null;
                    int short_ = 0;
                    foreach (var (type, aboard) in CarrierWings.Aboard(spec, hull).OrderBy(g => g.Aircraft, StringComparer.Ordinal))
                    {
                        int full = CarrierWings.Full(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count);
                        int cap = top != null ? (top.TryGetValue(type, out int had) ? had : 0)
                            : CarrierWings.StartCount(full, _state.Definition.StartingWingStrength(hull.UnitIni, hull.Name) ?? 1);
                        int owed = Math.Min(CarrierWings.LostOf(_state, spec, hull, type), cap - aboard - CarrierWings.AloftOf(_state, hull, type));
                        if (owed > short_)
                        {
                            most = type;
                            short_ = owed;
                        }
                    }
                    if (most == null)
                        continue;
                    CarrierWings.GiveBack(spec, hull, most, 1);
                    CarrierWings.Tidy(spec, hull);
                    w.WingRefilled[hull.Id] = _state.Now;
                }
            }
            // (Carriers no longer of his side, sunk or taken, forgotten.)
            foreach (int id in w.Wings.Keys.Concat(w.WingsHis).Concat(w.WingRefilled.Keys).Where(id => !present.Hulls.ContainsKey(id)).Distinct().ToList())
            {
                w.Wings.Remove(id);
                w.WingsHis.Remove(id);
                w.WingRefilled.Remove(id);
            }
        }

        // --- G: help, as the story needs ------------------------------------------------------------------------------------------

        // ((Rework P9, G: sometimes, as the story needs: Easy 1 in 2, Normal 1 in 3, Hard 1 in 4) When his command is clearly
        // outmatched, his superior may send one nearby allied group to him unasked, through the asked help's own path (Sim/AdmiraltyGroupHelp:
        // FindHelper as it is, a real Follow for GroupHelpHours, one helper at a time, his superior's line and the help line on the map).
        // - Clearly outmatched (proposed): a task force of his command at sea (not a convoy, not submarines only) with the
        //   enemy groups his side has DETECTED within HelpLookNm of it (its own view: SideView.For, the campaign's fog; with the fog off what he
        //   sees) at least HelpOdds times the strength of his command's groups at sea within HelpLookNm of it. Never read from the game master's
        //   plans. Also during his own weekly peak.
        // - One roll per occasion for his whole command: an occasion is the first plan any of his groups is outmatched, at least one Back period
        //   (Rhythm.Pace.BackHours, his difficulty's) after the last occasion began; splitting, merging or several outmatched groups roll nothing
        //   more. Seeded by the game, his post and the hour, rolled once and saved (AlliedWarState.Occasions) before anything is sent. None while a
        //   group already follows him (asked or not) or while the wait after his own ask runs (CommandTree.NoHelpBefore).
        // - Help: the helper his superior would send to his most outmatched group (FindHelper: a Captain's warship group, never a landing group
        //   or a carrier group; a free one first (no work of its own, not in a chase), else one on a patrol, as for asked help); none: the
        //   occasion passes. (Never from a post he could not ask from, Admiralty.AsksAt.)
        //   Unasked (GroupHelp.Unasked): his asks are not used up and its end starts no wait (Sim/AdmiraltyGroupHelp.GroupHelpWatch).
        public const double HelpLookNm = 200, HelpOdds = 1.5;
        public const int OccasionsKept = 20;

        // ((Tests) Off: no help unasked (the rule switched off), to show its tests fail; and each of its parts: one roll a Back period, his
        // side's view (off: the truth), the odds (off: any enemy detected), one helper at a time and the ask's wait.)
        internal static bool HelpOn = true, HelpOncePerBack = true, HelpReadsHisView = true, HelpOutmatchedOnly = true, HelpWaitsItsTurn = true,
                             HelpOnlyWhereHeAsks = true;

        // ((P9; the long run only) Every occasion's roll taken as a yes, so that the Career long run sees a helper
        // sent, following and its end. Off in the game.)
        internal static bool HelpForcedForTests;

        // (Set by CampaignSim) His side's view (CampaignAI.View) and the sending, by his superior (Sim/Admiralty.SendUnaskedHelp: the helper's
        // id, 0 when none could be sent).
        public Func<string, SideView> View;
        public Func<TaskForce, int> SendHelp;
        // ((1.0.1; set by CampaignSim) A group sent to a port of ours, out of port first (Sim/Missions.ReturnToPort):
        // why not, or null.)
        public Func<TaskForce, BaseDefinition, string> SailHome;
        // ((1.0.1; set by Plugin) A delivery's sailing home refused, for the log (SendHome): once a reason.)
        public static Action<string> Refused;

        // The port of its own fleet a delivery made elsewhere sails for: its fleet base when held and in a sector of its fleet, else the held port
        // of its home sector nearest where it was made; null: none. ((1.0.1) Never one in his command (Held: a base his
        // post commands; a sector inside his post); one not under attack as his side knows it and supplied (Takes' UnderAttack and Supplied)
        // first, the fleet base, then its home sector's; failing those, the fleet base, then its home sector's nearest, as before.)
        internal BaseDefinition HomePort(CommandTree tree, FleetDefinition fleet, string homeSector, GeoPoint from)
        {
            bool Ours(BaseDefinition b) => b != null && b.kind != BaseKind.AirBase && Held(b) && !(tree.SectorAt(_state, _state.Position(b)) is CommandNode s && tree.Inside(s));
            bool Safe(BaseDefinition b) => !UnderAttack(b) && Supplied(b);
            BaseDefinition fleetBase = _state.Base(fleet.@base) is BaseDefinition b0 && Ours(b0) && tree.FleetOf(tree.SectorAt(_state, _state.Position(b0)))?.FleetId == fleet.id ? b0 : null;
            List<BaseDefinition> sector = _state.Definition.bases.Where(b => Ours(b) && tree.SectorAt(_state, _state.Position(b))?.SectorId == homeSector)
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), from)).ThenBy(b => b.id, StringComparer.Ordinal).ToList();
            return (fleetBase != null && Safe(fleetBase) ? fleetBase : null) ?? sector.FirstOrDefault(Safe) ?? fleetBase ?? sector.FirstOrDefault();
        }

        // ((1.0.1: a replacement's sailing results are not ignored; never strand it) A delivery made in another fleet's port sent
        // for its own fleet's (HomePort, SailHome: out of port, then ReturnToPort). Refused (the sea outside too high for its patrol craft, a refit,
        // no way out, no port of its fleet held now): kept in AlliedWarState.SailingHome and tried again each plan (SailHomeAgain) until it sails
        // or is gone; each new reason logged once (Refused). `waiting`: its entry, a retry.
        private void SendHome(AlliedWarState w, CommandTree tree, FleetDefinition fleet, string homeSector, GeoPoint from, TaskForce group, AlliedSailHome waiting = null)
        {
            if (SailHome == null)
                return;
            BaseDefinition homePort = HomePort(tree, fleet, homeSector, from);
            string refused = homePort == null ? $"no port of the {fleet.name} of ours to go to" : SailHome(group, homePort);
            if (refused == null)
            {
                if (waiting != null)
                    w.SailingHome.Remove(waiting);
                return;
            }
            if (waiting == null)
                w.SailingHome.Add(waiting = new AlliedSailHome { GroupId = group.Id, FleetId = fleet.id, Sector = homeSector });
            if (waiting.Refused == refused)
                return;
            waiting.Refused = refused;
            Refused?.Invoke($"Allied reinforcements: {group.Name} can't sail for the {fleet.name}'s waters yet ({refused.TrimEnd('.')}); tried again each plan.");
        }

        // Each plan: the deliveries whose sailing home was refused, tried again; one gone, or at sea on its way to a port of ours, dropped.
        private void SailHomeAgain(AlliedWarState w, CommandTree tree)
        {
            foreach (AlliedSailHome waiting in w.SailingHome.ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == waiting.GroupId);
                FleetDefinition fleet = _state.Definition.fleets?.FirstOrDefault(f => f.id == waiting.FleetId);
                // (Gone; at sea on a mission (its way home, or one its sector's commander gave it); or in a port of its own fleet's waters.)
                if (group == null || group.Ships.Count == 0 || fleet == null || group.AtSea && group.Mission != null
                    || !group.AtSea && _state.Base(group.PortId) is BaseDefinition port && OwnArea(tree, port, fleet.id))
                {
                    w.SailingHome.Remove(waiting);
                    continue;
                }
                SendHome(w, tree, fleet, waiting.Sector, group.Position, group, waiting);
            }
        }

        // The share of occasions helped by difficulty.
        public static double HelpShare(Difficulty difficulty) => difficulty switch
        {
            Difficulty.Easy => 1.0 / 2,
            Difficulty.Hard => 1.0 / 4,
            _ => 1.0 / 3,
        };

        private void HelpLook(AlliedWarState w, CommandTree tree)
        {
            // ((1.0.1) Below the theatre post only (On), the deliveries' wider reach not counted.)
            if (!HelpOn || !On(_state) || SendHelp == null || View == null || !(tree.PlayerNode is CommandNode post))
                return;
            // ((P9) Never from a post he could not ask from (Admiralty.AsksAt, the ask's own rule: an air base's).)
            if (HelpOnlyWhereHeAsks && !Admiralty.AsksAt(post))
                return;
            if (HelpWaitsItsTurn && (tree.Help != null || _state.Now < tree.NoHelpBefore))
                return;
            if (HelpOncePerBack && w.Occasions.Count > 0 && _state.Now < w.Occasions[w.Occasions.Count - 1].At.AddHours(Rhythm.Of(_state).BackHours))
                return;
            (TaskForce his, double odds) = MostOutmatched(HelpReadsHisView ? View(_state.PlayerSideId) : SideView.Build(_state, _state.PlayerSideId, false, m => m is Flight ? ContactKind.Air : ContactKind.Surface));
            if (his == null)
                return;
            double share = HelpShare(_state.Difficulty);
            double roll = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:help:{post.Id}:{_state.Now:yyyyMMddHHmm}")).NextDouble();
            var occasion = new HelpOccasion { At = _state.Now, PostId = post.Id, ForId = his.Id, Odds = Math.Round(odds, 2), Roll = roll, Share = share };
            // (Saved before anything is sent: a reload replays the same roll.)
            w.Occasions.Add(occasion);
            if (w.Occasions.Count > OccasionsKept)
                w.Occasions.RemoveRange(0, w.Occasions.Count - OccasionsKept);
            if (roll < share || HelpForcedForTests)
                occasion.HelperId = SendHelp(his);
        }

        // His command's task force most outmatched now (the enemy his side has detected within HelpLookNm against his own groups at sea there),
        // and by how much; none: (null, 0).
        internal (TaskForce His, double Odds) MostOutmatched(SideView view)
        {
            var his = new List<TaskForce>();
            foreach (TaskForce t in _state.TaskForces)
                if (t.SideId == _state.PlayerSideId && t.AtSea && t.Ships.Count > 0 && t.Convoy == null && Career.Commands(_state, t))
                    his.Add(t);
            TaskForce worst = null;
            double most = 0;
            foreach (TaskForce t in his.OrderBy(t => t.Id))
            {
                if (t.Ships.All(h => _catalog.IsSubmarine(h.UnitIni)))
                    continue;
                double enemy = 0;
                foreach (KnownEnemy e in view.Enemies)
                    if (e.Kind != ContactKind.Air && GeoPoint.DistanceNm(e.Position, t.Position) <= HelpLookNm)
                        enemy += Commander.StrengthOf(_state, _catalog, e);
                if (enemy <= 0)
                    continue;
                double mine = his.Where(m => GeoPoint.DistanceNm(m.Position, t.Position) <= HelpLookNm).Sum(m => Commander.StrengthOf(_catalog, m));
                double odds = enemy / Math.Max(1e-6, mine);
                if ((odds >= HelpOdds - 1e-9 || !HelpOutmatchedOnly) && odds > most)
                {
                    worst = t;
                    most = odds;
                }
            }
            return (worst, worst == null ? 0 : most);
        }

        // A due time kept: none while nothing is owed, decided by Lead when something first is; whether it is due now.
        private bool Due(ref DateTime at, bool owed, int lead)
        {
            if (!owed)
            {
                at = default;
                return false;
            }
            if (at == default)
            {
                at = Next(lead);
                return AtOnce;
            }
            // ((1.0.1) At once also for a time decided before (a 1.0 save's NextAt, days ahead): not waited out.)
            return AtOnce || _state.Now >= at;
        }

        // (1.0.1) The next due time after a delivery with more still owed (a field with no room left, no port today): the next plan (AtOnce),
        // else by Lead.
        private DateTime Next(int lead) => AtOnce ? _state.Now : _state.Now.AddDays(DaysFor(lead));

        // What exists on his side now, by id: each hull's node (null: a convoy's, or in refit only) and each airframe's field, and whether it is
        // inside his post.
        private sealed class Present
        {
            public readonly Dictionary<int, (string Sector, bool Inside)> Hulls = new Dictionary<int, (string, bool)>();
            public readonly Dictionary<int, (string Sector, bool Inside)> Airframes = new Dictionary<int, (string, bool)>();
            // ((1.0.5, B5) Each airframe's field, for one at a field (its squadron's).)
            public readonly Dictionary<int, string> AirframeFields = new Dictionary<int, string>();
        }

        private Present Look(CommandTree tree)
        {
            var present = new Present();
            string side = _state.PlayerSideId;
            foreach (TaskForce t in _state.TaskForces)
            {
                if (t.SideId != side)
                    continue;
                CommandNode node = tree.NodeOf(t.Id);
                (string, bool) where = node != null ? (tree.SectorOf(node)?.SectorId, tree.Inside(node)) : (null, Career.Commands(_state, t));
                foreach (Hull h in t.Ships)
                    present.Hulls[h.Id] = where;
            }
            foreach (Hull h in _state.Refitting)
                if (!present.Hulls.ContainsKey(h.Id))
                    present.Hulls[h.Id] = (null, false);
            foreach (Squadron s in _state.Squadrons)
            {
                if (s.SideId != side)
                    continue;
                CommandNode node = tree.NodeOfBase(s.BaseId);
                (string, bool) where = (node != null ? tree.SectorOf(node)?.SectorId : null, Career.CommandsSquadron(_state, s));
                foreach (Airframe a in s.Airframes)
                {
                    present.Airframes[a.Id] = where;
                    present.AirframeFields[a.Id] = s.BaseId;
                }
            }
            foreach (Flight f in _state.Flights)
                if (f.SideId == side)
                    foreach (Airframe a in f.Airframes)
                        if (!present.Airframes.ContainsKey(a.Id))
                            present.Airframes[a.Id] = (null, Career.Commands(_state, f));
            foreach (PendingFlight p in _state.PendingFlights)
                if (_state.Squadron(p.SquadronId) is Squadron s && s.SideId == side)
                    foreach (Airframe a in p.Airframes)
                        if (!present.Airframes.ContainsKey(a.Id))
                            present.Airframes[a.Id] = (null, Career.CommandsSquadron(_state, s));
            return present;
        }

        // An entry owed back: lost (its hull or airframe nowhere on his side) and last seen outside his post.
        private static bool Owed(List<AlliedUnit> units, Dictionary<int, (string Sector, bool Inside)> present)
        {
            foreach (AlliedUnit u in units)
                if (!u.Inside && !present.ContainsKey(u.Id))
                    return true;
            return false;
        }

        // (A1) The starting size: every allied hull but a capital ship, every allied airframe at a field, in its fleet's row; a fleet wholly
        // inside his post noted (Dropped), to be taken once it is outside again. `only`: that one fleet's, taken again (Run).
        private void Take(AlliedWarState w, CommandTree tree, string only = null)
        {
            string side = _state.PlayerSideId;
            if (only == null)
            {
                w.StartAt = _state.Now;
                foreach (FleetDefinition f in _state.Definition.fleets ?? new List<FleetDefinition>())
                    if (f.side == side && tree.FleetNode(f.id) is CommandNode inside && tree.Inside(inside) && !w.Dropped.Contains(f.id))
                        w.Dropped.Add(f.id);
            }
            foreach (TaskForce t in _state.TaskForces.OrderBy(t => t.Id))
            {
                if (t.SideId != side || t.Convoy != null || !(tree.NodeOf(t.Id) is CommandNode node) || tree.Inside(node)
                    || !(tree.FleetOf(node)?.FleetId is string fleet) || only != null && fleet != only)
                    continue;
                string sector = tree.SectorOf(node)?.SectorId;
                foreach (Hull h in t.Ships)
                    if (h.LoanedFor == 0 && _catalog.Ship(h.UnitIni) != null && !BattleImportance.IsCapital(_catalog, h))
                        Row(w, fleet).Ships.Add(new AlliedUnit { Id = h.Id, Unit = h.UnitIni, Nation = h.Nation ?? t.Nation, Sector = sector });
            }
            foreach (Squadron s in _state.Squadrons.OrderBy(s => s.Id))
            {
                if (s.SideId != side || s.AirliftOf != null || s.DetachedFromHullId != 0 || Career.CommandsSquadron(_state, s)
                    || !(tree.NodeOfBase(s.BaseId) is CommandNode node) || !(tree.FleetOf(node)?.FleetId is string fleet) || only != null && fleet != only)
                    continue;
                string sector = tree.SectorOf(node)?.SectorId;
                foreach (Airframe a in s.Airframes)
                    if (!Airlift.IsTransport(_state.Definition, a.UnitIni) && _catalog.Aircraft(a.UnitIni) != null)
                        Row(w, fleet).Aircraft.Add(new AlliedUnit { Id = a.Id, Unit = a.UnitIni, Nation = a.Nation ?? s.Nation, Sector = sector, Field = s.BaseId });
            }
        }

        // (C0) A field's aircraft landed aboard a carrier for good (Sim/CarrierAir.Board: counts in her wing, their airframes gone): they leave
        // their fleet's row, as a carrier's wing is never owed; else their airframes would read as lost and be made again at a field.
        public static void Boarded(CampaignState state, IEnumerable<Airframe> airframes)
        {
            if (!BoardedLeaves || !(state?.Command?.Allied is AlliedWarState w) || w.Fleets.Count == 0)
                return;
            var ids = new HashSet<int>(airframes.Select(a => a.Id));
            if (ids.Count == 0)
                return;
            foreach (AlliedFleetRow row in w.Fleets.Values)
                row.Aircraft.RemoveAll(u => ids.Contains(u.Id));
        }

        // ((Tests) Off: aircraft boarded stay in their rows (the old rule), to show its test fails.)
        internal static bool BoardedLeaves = true;

        private static AlliedFleetRow Row(AlliedWarState w, string fleet)
        {
            if (!w.Fleets.TryGetValue(fleet, out AlliedFleetRow row))
                w.Fleets[fleet] = row = new AlliedFleetRow();
            return row;
        }

        // (A2, D5) A fleet inside his post is dropped, its delivery with it. Each other entry marked inside his post or not (AlliedUnit.Inside):
        // one that exists by where it is now, a lost one by where it was last seen (its last mark, or a sector now his). An entry inside is never
        // owed while it is, but it stays in its row: a ship lent to him or handed to him for a while is owed back to her fleet again once she is
        // outside, if she is lost there. The sectors kept up to date.
        private void Rebase(AlliedWarState w, CommandTree tree, Present present)
        {
            foreach (string fleet in w.Fleets.Keys.ToList())
                if (!(tree.FleetNode(fleet) is CommandNode node) || tree.Inside(node))
                {
                    w.Fleets.Remove(fleet);
                    if (tree.FleetNode(fleet) != null && !w.Dropped.Contains(fleet))
                        w.Dropped.Add(fleet);
                }
            foreach (AlliedFleetRow row in w.Fleets.Values)
            {
                Rebase(row.Ships, tree, present.Hulls);
                Rebase(row.Aircraft, tree, present.Airframes);
                // ((1.0.5, B5) Each airframe's field kept up to date: where a lost one comes back.)
                foreach (AlliedUnit u in row.Aircraft)
                    if (present.AirframeFields.TryGetValue(u.Id, out string field))
                        u.Field = field;
            }
        }

        // ((Tests) Off: the old rule (an entry inside his post left its row for good), to show its test fails.)
        internal static bool KeepEntriesInside = true;

        // ((Tests) Off: a fleet dropped while inside his post never taken again (the old rule), to show its test fails.)
        internal static bool RetakeFleets = true;

        private void Rebase(List<AlliedUnit> units, CommandTree tree, Dictionary<int, (string Sector, bool Inside)> present)
        {
            foreach (AlliedUnit u in units)
            {
                if (present.TryGetValue(u.Id, out var at))
                {
                    u.Inside = at.Inside;
                    if (at.Sector != null)
                        u.Sector = at.Sector;
                }
                else if (!u.Inside && u.Sector != null && tree.SectorNode(u.Sector) is CommandNode s && tree.Inside(s))
                    u.Inside = true;
            }
            if (!KeepEntriesInside)
                units.RemoveAll(u => u.Inside);
        }

        // --- B and C: a delivery --------------------------------------------------------------------------------------------------

        // Up to `most` of a row's lost entries owed (Owed), the classes (types) most short first, ties by name, then by entry.
        private static List<AlliedUnit> Lost(List<AlliedUnit> units, Dictionary<int, (string Sector, bool Inside)> present, int most) =>
            units.Where(u => !u.Inside && !present.ContainsKey(u.Id)).GroupBy(u => u.Unit)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .SelectMany(g => g).Take(most).ToList();

        // A fleet's ships due now to one of its ports (PortFor); whether any came (none: no port today).
        private bool DeliverShips(CommandTree tree, FleetDefinition fleet, AlliedFleetRow row, Present present, AlliedDelivery delivery)
        {
            List<AlliedUnit> lost = Lost(row.Ships, present.Hulls, AtOnce ? int.MaxValue : ShipsPerDelivery);
            if (lost.Count == 0 || !(PortFor(tree, fleet) is BaseDefinition port))
                return false;
            DeliverShips(fleet, port, lost, delivery, present);
            return true;
        }

        // A fleet's aircraft due now to one of its fields with room (FieldFor); whether any came.
        private bool DeliverAircraft(CommandTree tree, FleetDefinition fleet, AlliedFleetRow row, Present present, AlliedDelivery delivery)
        {
            List<AlliedUnit> lost = Lost(row.Aircraft, present.Airframes, AtOnce ? int.MaxValue : AircraftPerDelivery);
            if (lost.Count == 0)
                return false;
            // ((1.0.5, B5: empty fields refilled: replacement aircraft go to the field that lost
            // them, unless it is under attack (then the fleet's main field, as before)) Each lost airframe to the field it was last seen at
            // (AlliedUnit.Field) when that field passes FieldFor's own test (held, outside his post, of the fleet's own sectors, room, not under
            // attack) and its runway is open (BaseStrikes.RunwayOut); those whose field does not, to FieldFor's field as before.
            // (What its own field's room leaves waits for the next plan, as FieldFor's leftovers always have: its field full by then, FieldFor's.)
            var waiting = new HashSet<AlliedUnit>();
            if (OwnField)
                foreach (IGrouping<string, AlliedUnit> back in lost.Where(u => u.Field != null).GroupBy(u => u.Field).OrderBy(g => g.Key, StringComparer.Ordinal).ToList())
                    if (_state.Base(back.Key) is BaseDefinition own && own.kind == BaseKind.AirBase && FieldTakes(tree, own, fleet) && !BaseStrikes.RunwayOut(_state, own.id))
                    {
                        DeliverAircraft(own, back.ToList(), delivery, present);
                        waiting.UnionWith(back);
                    }
            // (A replacement takes its entry's id, so those delivered are present now.)
            lost = lost.Where(u => !present.Airframes.ContainsKey(u.Id) && !waiting.Contains(u)).ToList();
            if (lost.Count > 0 && FieldFor(tree, fleet) is BaseDefinition field)
                DeliverAircraft(field, lost, delivery, present);
            return delivery.Aircraft > 0;
        }

        // ((Tests) Off: every replacement to the fleet's field (FieldFor) as before B5, to show its tests fail.)
        internal static bool OwnField = true;

        private void DeliverShips(FleetDefinition fleet, BaseDefinition port, List<AlliedUnit> lost, AlliedDelivery delivery, Present present)
        {
            string side = _state.PlayerSideId;
            // (One group per kind and flag: a US Knox and a Japanese Yamagumo come in two groups, each under her own flag.)
            var groups = new Dictionary<(int Kind, string Flag), TaskForce>();
            CommandTree tree = _state.Command;
            string sector = tree.SectorAt(_state, _state.Position(port))?.SectorId;
            // ((1.0.1) A port of another fleet's (AnyPortAfterOwn): the groups go under a sector of their own fleet (HomeSector)
            // and sail for it from there as its commander tasks them; the port's fleet never grows past its start.)
            string home = OwnArea(tree, port, fleet.id) ? null : HomeSector(tree, fleet, lost);
            if (home != null)
                sector = home;
            foreach (AlliedUnit u in lost)
            {
                (int, string) kind = (KindOf(u.Unit), GroupPerFlag ? u.Nation ?? "" : "");
                groups.TryGetValue(kind, out TaskForce into);
                TaskForce group = _yards.Replace(u.Unit, u.Nation, port, side, into);
                groups[kind] = group;
                u.Id = group.Ships[group.Ships.Count - 1].Id;
                u.Sector = sector;
                delivery.HullIds.Add(u.Id);
                present.Hulls[u.Id] = (sector, false);
            }
            delivery.PortId = port.id;
            if (home != null)
            {
                tree.Sync(_state);
                // (And it sails for a port of its own fleet at once, whatever its new sector's commander keeps
                // in port (a Defend sector's): HomePort.)
                // ((1.0.1) Refused: tried again each plan, never stranded: SendHome.)
                foreach (TaskForce group in groups.Values)
                {
                    tree.AssignToSector(_state, group.Id, home);
                    SendHome(tree.Allied ??= new AlliedWarState(), tree, fleet, home, _state.Position(port), group);
                }
            }
            int n = delivery.HullIds.Count;
            TaskForce first = groups.OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Flag, StringComparer.Ordinal).Select(g => g.Value).First();
            // ((The Routine line) Quiet: Routine, no pause, no fast-forward stop.)
            _state.Tell(side, ShipsLine(fleet.name, port.name, n), MessageKind.Fleet, MessageLevel.Routine, _state.Position(port), first.Id);
        }

        // "Reinforcements for the 7th Fleet have arrived at Yokosuka: 3 ships."
        public static string ShipsLine(string fleet, string port, int ships) =>
            $"Reinforcements for the {fleet} have arrived at {port}: {ships} ship{(ships == 1 ? "" : "s")}.";

        private void DeliverAircraft(BaseDefinition field, List<AlliedUnit> lost, AlliedDelivery delivery, Present present)
        {
            string side = _state.PlayerSideId;
            int room = Room(field);
            string sector = _state.Command.SectorAt(_state, _state.Position(field))?.SectorId;
            foreach (IGrouping<string, AlliedUnit> type in lost.Take(room).GroupBy(u => u.Unit + "|" + u.Nation))
            {
                List<AlliedUnit> units = type.ToList();
                List<Airframe> made = _yards.ReplaceAircraft(units[0].Unit, units[0].Nation, units.Count, field, side);
                for (int i = 0; i < units.Count && i < made.Count; i++)
                {
                    units[i].Id = made[i].Id;
                    units[i].Sector = sector;
                    present.Airframes[units[i].Id] = (sector, false);
                }
                delivery.Aircraft += made.Count;
            }
            if (delivery.Aircraft > 0)
                delivery.FieldId = field.id;
        }

        // ((Tests) Off: one group per kind whatever the flag (the old rule), to show its test fails.)
        internal static bool GroupPerFlag = true;

        private int KindOf(string unit) =>
            _catalog.IsSubmarine(unit) ? Submarines
            : _state.Definition.ground?.lift != null && _state.Definition.ground.lift.TryGetValue(unit, out int lift) && lift > 0 ? LandingShips
            : Surface;

        // --- Where ---------------------------------------------------------------------------------------------------------------

        // ((Tests) Off: any fleet's port or field takes a delivery (the old rule), to show its tests fail.)
        internal static bool OwnAreasOnly = true;

        // (B3) The port a fleet's ships come to now: its fleet base, else its depot, else its other ports (depots first, then nearest its base),
        // the first that passes (Takes), and only inside the fleet's own sectors (OwnArea: a group made there sails for the fleet whose sector it
        // is, so another fleet's port would grow that fleet and leave this one short); null: none today, the next plan looks again.
        internal BaseDefinition PortFor(CommandTree tree, FleetDefinition fleet)
        {
            BaseDefinition home = _state.Base(fleet.@base);
            var tried = new List<BaseDefinition>();
            if (home != null)
                tried.Add(home);
            if (_state.Base(fleet.depot) is BaseDefinition depot && depot != home)
                tried.Add(depot);
            GeoPoint from = home != null ? _state.Position(home) : default;
            tried.AddRange(_state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && !tried.Contains(b))
                .OrderBy(b => _state.IsDepot(b) ? 0 : 1).ThenBy(b => home != null ? GeoPoint.DistanceNm(from, _state.Position(b)) : 0).ThenBy(b => b.id, StringComparer.Ordinal));
            BaseDefinition own = tried.FirstOrDefault(b => b.kind != BaseKind.AirBase && OwnArea(tree, b, fleet.id) && Takes(tree, b));
            if (own != null || !AnyPortAfterOwn)
                return own;
            // ((1.0.1: allied task forces spawn in any allied port) None of its own takes it today: the nearest to its base
            // of his side's other ports that does; the group is put under its own fleet there (DeliverShips, HomeSector), so
            // no fleet grows above its start.)
            return tried.Where(b => b.kind != BaseKind.AirBase).OrderBy(b => home != null ? GeoPoint.DistanceNm(from, _state.Position(b)) : 0)
                .ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault(b => Takes(tree, b));
        }

        // ((Tests) Off: only a port of the fleet's own sectors (the 1.0 rule), to show its tests fail.)
        internal static bool AnyPortAfterOwn = true;

        // ((1.0.1) The sector of its own fleet a delivery made in another fleet's port is put under: its fleet base's, else
        // the one its first lost ship was last seen in, else its first by id; never one inside his post. Null: none (it stays where it came).)
        private string HomeSector(CommandTree tree, FleetDefinition fleet, List<AlliedUnit> lost)
        {
            if (!(tree.FleetNode(fleet.id) is CommandNode node))
                return null;
            // (Those taking new groups (the Reinforce tick) first; its own fleet before the tick.)
            foreach (bool tick in new[] { true, false })
            {
                bool Ours(CommandNode s) => s != null && tree.FleetOf(s)?.FleetId == fleet.id && !tree.Inside(s) && (s.Reinforce || !tick);
                if (_state.Base(fleet.@base) is BaseDefinition b && tree.SectorAt(_state, _state.Position(b)) is CommandNode baseSector && Ours(baseSector))
                    return baseSector.SectorId;
                foreach (AlliedUnit u in lost)
                    if (u.Sector != null && tree.SectorNode(u.Sector) is CommandNode seen && Ours(seen))
                        return seen.SectorId;
                if (tree.SectorsOf(node).Where(Ours).OrderBy(s => s.Id).FirstOrDefault() is CommandNode first)
                    return first.SectorId;
            }
            return null;
        }

        // (C1) The field a fleet's aircraft come to now, in the ships' order: its fleet base's field, else its depot's, else its other fields
        // nearest its base; the first held, outside his post, inside the fleet's own sectors (OwnArea), not under attack as his side knows it, and
        // with room (FieldLimits); null: none today.
        internal BaseDefinition FieldFor(CommandTree tree, FleetDefinition fleet)
        {
            BaseDefinition home = _state.Base(fleet.@base);
            var tried = new List<BaseDefinition>();
            foreach (BaseDefinition b in new[] { home, _state.Base(fleet.depot) })
                if (b != null && FieldOf(b) is BaseDefinition field && !tried.Contains(field))
                    tried.Add(field);
            GeoPoint from = home != null ? _state.Position(home) : default;
            tried.AddRange(_state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && !tried.Contains(b))
                .OrderBy(b => home != null ? GeoPoint.DistanceNm(from, _state.Position(b)) : 0).ThenBy(b => b.id, StringComparer.Ordinal));
            // ((1.0.1) Its own fields only, as before: aircraft at a field are that base's, so another fleet's field would make
            // them that fleet's. Ships may come to any safe allied port and are put under their own fleet: DeliverShips.)
            return tried.FirstOrDefault(f => FieldTakes(tree, f, fleet));
        }

        // (FieldFor's test, and (1.0.5, B5) the field that lost them: DeliverAircraft.)
        private bool FieldTakes(CommandTree tree, BaseDefinition f, FleetDefinition fleet) =>
            Held(f) && OwnArea(tree, f, fleet.id) && !(tree.SectorAt(_state, _state.Position(f)) is CommandNode s && tree.Inside(s)) && Room(f) > 0 && !UnderAttack(f);

        // A port's field (itself for an airfield).
        private BaseDefinition FieldOf(BaseDefinition b) =>
            b.kind == BaseKind.AirBase ? b
            : _state.Definition.ColocatedAirfield(b)
              ?? _state.Definition.bases.Where(a => a.kind == BaseKind.AirBase && a.port == b.id).OrderBy(a => GeoPoint.DistanceNm(_state.Position(a), _state.Position(b))).FirstOrDefault();

        private int Room(BaseDefinition field) =>
            Math.Max(0, FieldLimits.Of(field, _catalog) - FieldLimits.Count(FieldLimits.Based(_state, _state.PlayerSideId), field.id));

        // A place inside one of the fleet's own sectors (by the command tree now: a sector moved to another fleet is that fleet's).
        private bool OwnArea(CommandTree tree, BaseDefinition b, string fleetId) =>
            !OwnAreasOnly || tree.SectorAt(_state, _state.Position(b)) is CommandNode sector && tree.FleetOf(sector)?.FleetId == fleetId;

        // A port a delivery may come to: his side's, outside his post, supplied (Supplied: its fuel at a quarter of its target or more), its sector taking new groups (the Reinforce tick: else the group would wait under the Theatre with no work), and not
        // under attack as his side knows it.
        internal bool Takes(CommandTree tree, BaseDefinition port)
        {
            if (!Held(port) || !Supplied(port))
                return false;
            if (!(tree.SectorAt(_state, _state.Position(port)) is CommandNode sector) || !sector.Reinforce || tree.Inside(sector))
                return false;
            return !UnderAttack(port);
        }

        // Supplied: its ship fuel at CarrierWings.StarvedFuelShare of its target or more (none set: supplied). Cast.Starved's other half, the
        // lanes' strain, is left out: it reads red for his side's main ports from the first hours of a game (the game master's own sides are
        // excused from it by their takeover's reading, his side has none), so no fleet base would ever take a delivery.
        private bool Supplied(BaseDefinition b) =>
            !(_state.Targets.TryGetValue(b.id, out BaseStock target) && target.ShipFuelT > 0
              && _state.StockOf(b.id).ShipFuelT < CarrierWings.StarvedFuelShare * target.ShipFuelT);

        private bool Held(BaseDefinition b) => _state.OwnerOf(b.id) == _state.PlayerSideId && !Career.CommandsBase(_state, b.id);

        // (B3, "as his side knows it") A detected and identified enemy landing force within UnderAttackNm (its contact's place; identified as
        // FastForward.Facts' EnemyLandingKnown reads it: a contact not yet identified is only a contact); a landing warning told to his side
        // naming it in the last LandingWarnedHours (a wrong one too: what his side believes); enemy troops ashore there; a battle his side fought
        // within UnderAttackNm in the last BattleHours (Fought). An unseen or unidentified landing force moves nothing.
        // ((Tests) Off: a seen contact counts by its true ships (the old rule), to show its test fails.)
        internal static bool IdentifiedOnly = true;

        internal bool UnderAttack(BaseDefinition b)
        {
            string side = _state.PlayerSideId;
            GeoPoint at = _state.Position(b);
            SideIntel intel = _state.IntelOf(side);
            foreach (TaskForce t in _state.TaskForces)
            {
                if (t.SideId == side || !t.AtSea || !intel.Sees(t.Id, _state.Now) || !intel.Contacts.TryGetValue(t.Id, out Contact c)
                    || IdentifiedOnly && _state.Definition.fogOfWar && !c.Identified || GeoPoint.DistanceNm(c.Position, at) > UnderAttackNm)
                    continue;
                if (t.Ships.Any(h => _state.Definition.ground?.lift != null && _state.Definition.ground.lift.TryGetValue(h.UnitIni, out int lift) && lift > 0)
                    || _state.GroundUnits.Any(g => g.Embarked && t.Ships.Any(h => h.Id == g.ShipId)))
                    return true;
            }
            if (Intel.IntelWarnings.LandingWarnedWithin(_state, side, b.id, LandingWarnedHours))
                return true;
            foreach (GroundUnit g in _state.GroundUnits)
                if (g.SideId != side && !g.Embarked && g.BaseId == b.id)
                    return true;
            // (A battle there: one his side fought within UnderAttackNm in the last BattleHours, Fought's record.)
            if (_state.Command?.Allied is AlliedWarState w)
                foreach (AlliedBattle f in w.Battles)
                    if (_state.Now >= f.At && (_state.Now - f.At).TotalHours <= BattleHours && GeoPoint.DistanceNm(f.Point, at) <= UnderAttackNm)
                        return true;
            return false;
        }

        // (Sim/Battles, a battle's outcome applied, his side always one of its two sides) Where and when, for UnderAttack: kept BattleHours (at
        // most BattlesKept), only while P9 runs and has its record.
        public static void Fought(CampaignState state, GeoPoint point)
        {
            if (!(state?.Command?.Allied is AlliedWarState w) || !On(state))
                return;
            w.Battles.RemoveAll(f => (state.Now - f.At).TotalHours > BattleHours);
            w.Battles.Add(new AlliedBattle { At = state.Now, Point = point });
            if (w.Battles.Count > BattlesKept)
                w.Battles.RemoveRange(0, w.Battles.Count - BattlesKept);
        }
    }

    // ((Rework P9, A) One allied hull or airframe of a fleet's starting size (by id: a replacement takes its place), its class or type, its flag,
    // the sector it was last seen in.)
    internal sealed class AlliedUnit
    {
        public int Id;
        public string Unit, Nation, Sector;
        // ((1.0.5, B5) An airframe's field at the last plan it was seen at one (its squadron's), kept while it flies; a lost one comes back there
        // (AlliedWar.DeliverAircraft). Null for a hull, and in an older save until its next plan.)
        public string Field;
        // Inside his post at the last plan (a lost one: where it was last seen): never owed while it is (AlliedWar.Rebase).
        public bool Inside;
    }

    // ((Rework P9, A and B) A fleet's row: its ships and aircraft owed back (never a capital ship), and when its next ship and aircraft deliveries
    // are due (default: none decided; each on its own time).)
    internal sealed class AlliedFleetRow
    {
        public readonly List<AlliedUnit> Ships = new List<AlliedUnit>();
        public readonly List<AlliedUnit> Aircraft = new List<AlliedUnit>();
        public DateTime NextAt, AircraftAt;
    }

    // ((Rework P9, B and C) A delivery made: when, for which fleet, where, the hulls made and the aircraft.)
    internal sealed class AlliedDelivery
    {
        public DateTime At;
        public string FleetId, PortId, FieldId;
        public readonly List<int> HullIds = new List<int>();
        public int Aircraft;
    }

    // ((Rework P9, A) The war around the player, saved on the command tree (CommandTree.Allied; null in an older save, made at the first plan P9
    // runs): its last plan, when the starting size was taken (default: not yet), each fleet's row by its campaign.json id, the last deliveries.)
    internal sealed class AlliedWarState
    {
        public DateTime Through;
        public DateTime StartAt;
        public readonly SortedDictionary<string, AlliedFleetRow> Fleets = new SortedDictionary<string, AlliedFleetRow>(StringComparer.Ordinal);
        public readonly List<AlliedDelivery> Delivered = new List<AlliedDelivery>();
        // Fleets wholly inside his post (none in an older save): taken again once outside (AlliedWar.Run); the battles of the last
        // BattleHours (AlliedWar.Fought).
        public readonly List<string> Dropped = new List<string>();
        public readonly List<AlliedBattle> Battles = new List<AlliedBattle>();
        // ((Rework P9, G) The occasions he was clearly outmatched, the last OccasionsKept: each rolled once (AlliedWar.HelpLook). Empty in an
        // older save.)
        public readonly List<HelpOccasion> Occasions = new List<HelpOccasion>();
        // ((1.0.1, carrierAir) By hull id: a carrier's wing by type as it was when she left his command (never refilled past
        // it; one never in his command: her whole wing), the carriers in his command now (WingsHis), and when each was last given an aircraft
        // back (AlliedWar.RefillAlliedWings). Empty in an older save.)
        public readonly Dictionary<int, Dictionary<string, int>> Wings = new Dictionary<int, Dictionary<string, int>>();
        public readonly HashSet<int> WingsHis = new HashSet<int>();
        public readonly Dictionary<int, DateTime> WingRefilled = new Dictionary<int, DateTime>();
        // ((1.0.1) The deliveries whose sailing for their own fleet's waters was refused, tried again each plan (AlliedWar.SendHome).
        // Empty in an older save.)
        public readonly List<AlliedSailHome> SailingHome = new List<AlliedSailHome>();
        // ((1.0.4) When his side's theatre commander last chartered merchant tonnage, and when that was last told (AlliedWar.CharterTonnage).
        // Default in an older save: the next plan charters if the fleet is short.)
        public DateTime TonnageAt, TonnageToldAt;
    }

    // ((1.0.1) A delivery waiting to sail for its own fleet's waters: the group, its fleet and home sector, the last reason it couldn't.)
    internal sealed class AlliedSailHome
    {
        public int GroupId;
        public string FleetId, Sector, Refused;
    }

    // ((Rework P9, G) An occasion he was clearly outmatched: when, his post, his most outmatched group and by how much, the roll against the
    // difficulty's share, and the group sent (0: none, by the roll or as none was free).)
    internal sealed class HelpOccasion
    {
        public DateTime At;
        public int PostId, ForId, HelperId;
        public double Odds, Roll, Share;
    }

    // ((Rework P9, B3) A battle his side fought: when and where (AlliedWar.UnderAttack).)
    internal sealed class AlliedBattle
    {
        public DateTime At;
        public GeoPoint Point;
    }
}
