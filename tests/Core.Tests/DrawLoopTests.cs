using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (An endless auto-resolve draw: "Victory by warships", one line for two landings called off, the Shipyards' aircraft
// order looked up as a ship. The holding rule: DecisiveBattleTests.ACarrierWithNothingToStrikeWithCloses.)
internal static class DrawLoopTests
{
    private static SnapshotCatalog _catalog;
    private static SnapshotCatalog Catalog => _catalog ??= SnapshotCatalog.Load(1985);
    private const string B = "blue", R = "red";

    // ((A group that broke off counts as leaving for the contact rule until its quiet runs out) The Sasebo landing
    // broke off from the Midway and was sent straight back (its place and course as before the battle), its Ropuchas' weapons spent, the
    // quiet between them ended early, her magazine empty: she can't close on it, nothing to fight, no contact, until the quiet's time is out;
    // another group of ours still meets it. A group of ours that broke off from it, its Harpoons in reach, still does.
    public static void ABrokenOffGroupLeavesUntilItsQuietRunsOut()
    {
        CampaignSim sim = DecisiveBattleTests.Sasebo(out TaskForce midway, out TaskForce landing, courseAtThem: false);
        CampaignState s = sim.State;
        s.Definition.fogOfWar = false;
        // (At 3x the opening's landing starts 60 nm off Sasebo, Midway past the port: the fight would be at Sasebo, its shore
        // defences in it. Both stand where they did at 6x; the other landing squadron and its escorts, nearer now, out of the way.)
        landing.Position = new GeoPoint(35.16, 129.76);
        midway.Position = new GeoPoint(33.29, 128.90);
        s.TaskForces.RemoveAll(t => t.Name is "South Sea Fleet Landing Squadron" or "East Sea Fleet Destroyer Flotilla");
        // ((Rework A) The landing sails at once: campaign.json now holds it 2 h, sailHours, so that it is off Sasebo
        // some 4 h in at 6x; meanwhile another contact came first.)
        foreach (InvasionTask opening in sim.AI.Memory(R).Tasks.OfType<InvasionTask>())
            opening.NotBefore = s.Now;
        // ((Rework B2) The Minsk Group now covers the landing as its own group; this test's landing is the one it was written for, the
        // Minsk Group's ships inside it (as an older save's).)
        TaskForce minsk = s.TaskForces.First(t => t.Name == "Minsk Group");
        sim.AI.Memory(R).Tasks.RemoveAll(t => t.MoverId == minsk.Id);
        minsk.Mission = null;
        minsk.Position = landing.Position;
        Assert.True(sim.Orders.MoveShips(Enumerable.Range(0, minsk.Ships.Count).Select(i => (minsk, i)).ToList(), landing) == null, "(the Minsk Group inside the landing)");
        Engagement e = DecisiveBattleTests.NextContact(sim);
        Assert.True(e != null && e.Contacts.Contains(midway) && e.Contacts.Contains(landing), "(the contact)");
        BattlePlan plan = DecisiveBattleTests.PlanOf(sim, e);
        // (As measured: none of 600 seeds sinks nothing any more, 6 ships at the median. The first where the landing breaks off, its sinkings
        // taken out: what this test looks at is the quiet after a break-off.)
        AutoResolve.Outcome o = Enumerable.Range(0, 60).Select(seed => AutoResolve.Resolve(plan, Catalog, seed))
            .FirstOrDefault(r => r.Log.Events.Any(x => x.Kind == LogEventKind.BrokeOff && x.Share >= 1 && r.Log.Units[x.Unit].SideId == R));
        Assert.True(o != null, "(a seed where the landing breaks off)");
        o.Destroyed.Clear();
        GeoPoint was = landing.Position;
        List<RoutePoint> course = landing.Route.ToList();
        sim.Battles.Apply(plan, o.Destroyed, o.Hours, o.Fired, autoResolved: true, damage: o.Damage, airWingLost: o.AirWingLost, wingUsed: o.WingUsed, log: o.Log);
        s.PendingEngagement = null;
        BrokeAway away = s.BrokeAway.FirstOrDefault(x => x.MoverId == landing.Id && x.EnemyId == midway.Id);
        Assert.True(away != null && away.Until > s.Now, "the landing leaving towards the Midway");
        // (Sent straight back, the quiet gone, her Harpoons spent.)
        landing.Position = was;
        // ((1.0.4 contact rings) The contact now opens at the rings (110 nm, not the carrier pair's 120): sent back to 120 nm on the same bearing, out
        // of her escorts' RIM-67Bs, where the battle of the video began.)
        if (GeoPoint.DistanceNm(midway.Position, landing.Position) < ContactRanges.CarrierContactNm)
            landing.Position = GeoPoint.Offset(midway.Position, GeoPoint.BearingDeg(midway.Position, landing.Position), ContactRanges.CarrierContactNm);
        landing.Route.Clear();
        landing.Route.AddRange(course);
        if (sim.AI.Memory(R).TaskOf(landing.Id) is InvasionTask invasion)
        {
            invasion.Homeward = false;
            invasion.TurnedBackInBattle = null;
        }
        landing.Ships.RemoveAll(h => h.UnitIni != "wp_bdk_ropucha");
        foreach (Hull ship in landing.Ships)
        {
            if (ship.Ammo.Count == 0)
                foreach (var load in Logistics.FullLoad(Catalog.Ship(ship.UnitIni), ship))
                    ship.Ammo[load.Key] = load.Value;
            foreach (string ammo in ship.Ammo.Keys.ToList())
                ship.Ammo[ammo] = 0;
        }
        s.Disengaged.Clear();
        Hull hawk = midway.Ships.First(h => Catalog.Ship(h.UnitIni).HasRole("Carrier"));
        CarrierWing wing = CarrierWings.WingOf(Catalog.Ship(hawk.UnitIni), hawk);
        foreach (string store in wing.Stores.Keys.ToList())
            wing.Stores[store] = 0;
        wing.Points = 0;
        double nm = GeoPoint.DistanceNm(midway.Position, landing.Position);
        Assert.True(sim.Battles.NothingToFight(midway, landing, nm), $"during its quiet: nothing to fight ({sim.Battles.Hurts(midway, landing, nm)} / {sim.Battles.Hurts(landing, midway, nm)})");
        Engagement again = sim.Battles.Detect();
        Assert.True(again == null || !(again.Contacts.Contains(midway) && again.Contacts.Contains(landing)), "no contact during its quiet");
        TaskForce other = s.TaskForces.First(t => t.SideId == B && t.AtSea && t != midway && t.Convoy == null && !sim.Battles.IsSubmarineGroup(t));
        Assert.True(!sim.Battles.NothingToFight(other, landing, nm), $"another group of ours ({other.Name}): something to fight");
        // (Ours broke off from it, Harpoons aboard, 40 nm off: its own weapons in reach make the contact.)
        TaskForce harpoons = s.TaskForces.First(t => t.SideId == B && t.AtSea && t != midway && t.Convoy == null
                                                     && t.Ships.Any(h => (h.Ammo.Count > 0 ? h.Ammo : (IReadOnlyDictionary<string, int>)Logistics.FullLoad(Catalog.Ship(h.UnitIni), h))
                                                                             .Any(a => a.Value > 0 && a.Key.Contains("rgm-84"))));
        s.BrokeAway.Add(new BrokeAway { MoverId = harpoons.Id, EnemyId = landing.Id, Until = away.Until });
        string inReach = sim.Battles.Hurts(harpoons, landing, 40);
        Assert.True(inReach != null && !sim.Battles.NothingToFight(harpoons, landing, 40), $"{harpoons.Name} broken off, Harpoons in reach: {inReach}");
        // (Both broken off from each other, so neither closes: what it names must be a weapon in reach, not "(closing)".)
        s.BrokeAway.Add(new BrokeAway { MoverId = landing.Id, EnemyId = harpoons.Id, Until = away.Until });
        inReach = sim.Battles.Hurts(harpoons, landing, 40);
        Assert.True(inReach != null && !inReach.Contains("(closing)"), $"{harpoons.Name}, neither closing: a weapon in reach ({inReach})");
        s.Now = away.Until.AddMinutes(1);
        Assert.True(!sim.Battles.NothingToFight(midway, landing, nm), "its quiet out: something to fight again");
    }

    // ("Victory by warships") The fighting units' value decides; merchants and landing ships when that is even; a side that lost only
    // aircraft, at most two for each ship it sank, is never defeated.
    public static void VictoryGoesByWarships()
    {
        var builder = new PlanBuilder(Catalog);
        builder.Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga").Ships(B, "civ_ms_murom");
        builder.Ships(R, "wp_bdk_ropucha").Ships(R, "wp_skr_krivak2").Ships(R, "wp_skr_krivak2").Ships(R, "civ_ms_murom");
        BattlePlan plan = builder.Plan;
        string Tag(string side, string ini, int n = 0) => plan.Units.Where(u => u.SideId == side && u.UnitIni == ini).ElementAt(n).Tag;
        BattleReport Report(IEnumerable<string> destroyed, List<(string, string)> wing = null) =>
            Scoring.Report(plan, new HashSet<string>(destroyed), 1, Catalog, "here", autoResolved: true, airWingLost: wing);
        List<(string, string)> Wing(string side, string ini, int n) => Enumerable.Repeat((side, ini), n).ToList();

        Assert.True(Scoring.Combatant(Catalog, plan.Units.First(u => u.UnitIni == "wp_skr_krivak2"))
                    && !Scoring.Combatant(Catalog, plan.Units.First(u => u.UnitIni == "wp_bdk_ropucha"))
                    && !Scoring.Combatant(Catalog, plan.Units.First(u => u.UnitIni == "civ_ms_murom")), "(a Krivak fights; a Ropucha and a merchant don't)");
        // Tonight's: a merchant sunk for an A-6E lost: the guard, a draw (no retreat). Two A-6Es: a draw; three: by value, a defeat.
        Assert.True(Report(new[] { Tag(R, "civ_ms_murom") }, Wing(B, "usn_a-6e", 1)).Outcome == "Draw", "a merchant for an A-6E");
        Assert.True(Report(new[] { Tag(R, "civ_ms_murom") }, Wing(B, "usn_a-6e", 2)).Outcome == "Draw", "a merchant for two A-6Es");
        Assert.True(Report(new[] { Tag(R, "civ_ms_murom") }, Wing(B, "usn_a-6e", 3)).Outcome == "Defeat", "a merchant for three A-6Es");
        // Ten Tu-22Ms shot down for one of our merchants: our victory.
        Assert.True(Report(new[] { Tag(B, "civ_ms_murom") }, Wing(R, "wp_tu-22m2", 10)).Outcome == "Victory", "ten bombers for a merchant");
        // Merchants and landing ships alone: they decide, a victory.
        Assert.True(Report(new[] { Tag(R, "civ_ms_murom"), Tag(R, "wp_bdk_ropucha") }).Outcome == "Victory", "merchant and landing ship, nothing lost");
        double krivak = Scoring.ValueOf(Catalog, plan.Units.First(u => u.UnitIni == "wp_skr_krivak2")), a6 = Scoring.AircraftValue(Catalog.Aircraft("usn_a-6e"));
        // Even fighting losses (non-zero): the merchants and landing ships decide.
        var ours = new SideResult { CombatDestroyed = 50, CombatLost = 50, ValueDestroyed = 75, ValueLost = 50 };
        var theirs = new SideResult { CombatDestroyed = 50, CombatLost = 50, ValueDestroyed = 50, ValueLost = 75 };
        Assert.True(Scoring.Wins(ours, theirs) && !Scoring.Wins(theirs, ours), "even fighting losses: the merchant decides");
        // Two A-6Es lost for a Krivak, nothing else: never defeated (by value a defeat or a victory, at worst a draw).
        BattleReport guard = Report(new[] { Tag(R, "wp_skr_krivak2") }, Wing(B, "usn_a-6e", 2));
        Assert.True(guard.Outcome == (2 * a6 >= krivak - 1e-9 ? "Draw" : "Victory"), $"two A-6Es for a Krivak: {guard.Outcome} (krivak {krivak}, a6 {a6}, ours {guard.Player.CombatDestroyed}/{guard.Player.CombatLost})");
        // A Krivak sunk for an A-6E: a victory by the warships' value.
        Assert.True(Report(new[] { Tag(R, "wp_skr_krivak2") }, Wing(B, "usn_a-6e", 1)).Outcome == "Victory", "a Krivak for an A-6E");
        // The bonus follows the verdict only: the points for what was destroyed are as before.
        BattleReport merchant = Report(new[] { Tag(R, "civ_ms_murom") }, Wing(B, "usn_a-6e", 1));
        Assert.True(merchant.Player.Points == Scoring.BattlePoints(merchant.Player.ValueDestroyed, false, true), "points as before, no bonus for a draw");
    }

    // ("The enemy landing on Sasebo is called off" twice over) One line, how many said.
    public static void TwoLandingsCalledOffAreOneLine()
    {
        List<string> lines = Battles.CalledOffLines(new[] { "the enemy landing on Sasebo is called off", "the enemy landing on Sasebo is called off", "the enemy landing on Kure is called off",
                                                             "our landing on Chinhae is called off, its troops still aboard ATG 1" });
        Assert.True(lines.SequenceEqual(new[] { "the enemy landings on Sasebo (2) are called off", "the enemy landing on Kure is called off",
                                                "our landing on Chinhae is called off, its troops still aboard ATG 1" }), string.Join(" | ", lines));
    }

    // (Found running an autosave on) The AI's order for an aircraft (a Tu-142M) never looks it up as a ship class.
    public static void AnAircraftOrderIsNoShipClass()
    {
        CampaignSim sim = DecisiveBattleTests.Sasebo(out _, out _, courseAtThem: false);
        var bear = new CatalogueEntry { unit = "wp_tu-142m", side = R, nation = "Soviet", tier = 0, aircraft = true };
        sim.Catalog.Aircraft("wp_tu-142m");
        try
        {
            sim.Shipyards.Order(bear);
        }
        catch (KeyNotFoundException x)
        {
            Assert.True(false, $"looked up as a ship: {x.Message}");
        }
    }
}
