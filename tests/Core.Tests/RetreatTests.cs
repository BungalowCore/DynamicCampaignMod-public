using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((0.26, 10d F: a defeated unit retreats on the map, a bit like the Total War campaign map; land
// units don't move, and a pathfinding keeps ships from retreating over land; the retreat is instant, shown as a fast move, not an
// actual teleport) After any battle the side that lost, and any group that broke off, retreats at once (Battles.Retreat): a minor defeat
// 40 nm, a clear one 80 nm, a rout into the nearest friendly port, by sea round land; a draw pushes nobody back; a beaten landing is called
// off; convoys are left out. The video's loop is DecisiveBattleTests.TheVideosLoopIsGone.)
// ((Disabled for a time) The retreat was switched off for a day (Battles.InstantRetreat): every test of the
// retreat turns it on for itself (On, a using scope: back as it was in its finally, as CareerRulesTests' WithRules).
// ((Later: the old retreat back in, limited severely, 30 nm at most) On again by default, capped:
// a minor defeat or a break-off 20 nm, a clear defeat 30, a rout 30 and then sailing into port, never more than 30 (NoJumpIsLongerThan30Nm).
// The sail-away fallback's tests turn it off for themselves (Off).)
internal static class RetreatTests
{
    private const string B = "blue", R = "red";

    // The instant retreat on, or off, until disposed (Battles.InstantRetreat; back as it was even when the test fails).
    internal static IDisposable On() => new Switch(true);

    internal static IDisposable Off() => new Switch(false);

    private sealed class Switch : IDisposable
    {
        private readonly bool _was = Battles.InstantRetreat;
        public Switch(bool on) => Battles.InstantRetreat = on;
        public void Dispose() => Battles.InstantRetreat = _was;
    }

    // DESRON 15 (ours) and the enemy's Amphibious Group in open sea east of Okinawa, `apartNm` apart (the enemy at `bearing` from ours), the
    // only groups at sea, the enemy's AI held; `landing`: the Amphibious Group making for Sasebo (an InvasionTask). `groups` 3: two more
    // groups a side 5 nm off each (Escort Flotillas 2 and 3; the Frunze Group and a North Sea Fleet destroyer flotilla), for a minor defeat
    // (the test catalogue values every ship alike: a side must lose more ships than the other, under twice as many, none heavily).
    private static readonly string[] Ours = { "DESRON 15", "Escort Flotilla 2", "Escort Flotilla 3" };
    private static readonly string[] Theirs = { "Amphibious Group", "Frunze Group", "North Sea Fleet Destroyer Flotilla" };

    private static CampaignSim World(out TaskForce ours, out TaskForce theirs, double apartNm = 150, double bearing = 90, bool landing = false, int groups = 1,
                                     bool fog = false)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
        sim.AI.Memory(R).NextPlan = sim.AI.Memory(R).NextReact = DateTime.MaxValue;
        var here = new GeoPoint(25, 135);
        var kept = new List<TaskForce>();
        for (int i = 0; i < groups; i++)
            foreach (var (name, at) in new[] { (Ours[i], GeoPoint.Offset(here, 180, 5 * i)), (Theirs[i], GeoPoint.Offset(GeoPoint.Offset(here, bearing, apartNm), 180, 5 * i)) })
            {
                TaskForce t = sim.State.TaskForces.First(x => x.Name == name);
                if (!t.AtSea)
                    sim.Orders.Sortie(t);
                t.Position = at;
                t.Route.Clear();
                kept.Add(t);
            }
        ours = kept[0];
        theirs = kept[1];
        sim.State.TaskForces.RemoveAll(t => t.AtSea && !kept.Contains(t));
        sim.State.Flights.Clear();
        if (landing)
            sim.AI.Memory(R).Tasks.Add(new InvasionTask { MoverId = theirs.Id, BaseId = "sasebo" });
        return sim;
    }

    // The battle of every group at sea, ours deployed.
    private static BattlePlan Plan(CampaignSim sim)
    {
        List<TaskForce> groups = sim.State.TaskForces.Where(t => t.AtSea).ToList();
        TaskForce a = groups.First(t => t.SideId == B), b = groups.First(t => t.SideId == R);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(a.Position, b.Position), At = sim.State.Now,
                                          PlayerSideId = B, EnemySideId = R, Ranges = ContactRanges.OpenSea };
        var deployment = new Deployment();
        foreach (TaskForce g in groups)
        {
            engagement.Contacts.Add(g);
            if (g.SideId == B)
                deployment.TaskForces.Add(g);
        }
        return sim.Battles.Plan(engagement, deployment);
    }

    private static List<BattleUnit> Ships(BattlePlan plan, TaskForce group) =>
        plan.Units.Where(u => u.TaskForce == group && u.Hull != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).ToList();

    private static double Value(CampaignSim sim, BattleUnit unit) => Scoring.ValueOf(sim.Catalog, unit);

    // Losses that make `loser`'s side beaten as asked: Minor (a ship of each of its groups; the winner loses ships too, its kills more than
    // its losses and under twice them: World's `groups` 3), Clear (a ship of `loser`, the winner loses nothing), Rout (WeaponExchange.
    // HeavyLossShare of `loser`'s value sunk); never a rout but for Rout.
    private static HashSet<string> Losses(CampaignSim sim, BattlePlan plan, TaskForce loser, Battles.Beaten how)
    {
        List<BattleUnit> theirs = Ships(plan, loser).OrderByDescending(u => Value(sim, u)).ToList();
        double heavy = WeaponExchange.HeavyLossShare * theirs.Sum(u => Value(sim, u));
        if (how == Battles.Beaten.Rout)
        {
            var sunk = new HashSet<string>();
            double v = 0;
            foreach (BattleUnit u in theirs)
                if (v < heavy)
                {
                    sunk.Add(u.Tag);
                    v += Value(sim, u);
                }
            return sunk;
        }
        if (how == Battles.Beaten.Clear)
            return new HashSet<string> { theirs.Where(u => Value(sim, u) < heavy - 1).OrderBy(u => Value(sim, u)).First().Tag };
        List<TaskForce> losers = plan.Units.Where(u => u.TaskForce?.SideId == loser.SideId).Select(u => u.TaskForce).Distinct().ToList();
        List<BattleUnit> x = losers.Select(g => Ships(plan, g).OrderBy(u => Value(sim, u)).First()).ToList();
        double vx = x.Sum(u => Value(sim, u)), vy = 0;
        var y = new List<BattleUnit>();
        foreach (BattleUnit u in plan.Units.Where(u => u.TaskForce != null && u.TaskForce.SideId != loser.SideId && u.Hull != null).OrderBy(u => Value(sim, u)))
        {
            if (vx < Battles.ClearDefeatRatio * vy - 1)
                break;
            y.Add(u);
            vy += Value(sim, u);
        }
        Assert.True(vx > vy + 1 && vx < Battles.ClearDefeatRatio * vy - 1 && x.All(u => Value(sim, u) < WeaponExchange.HeavyLossShare * Ships(plan, u.TaskForce).Sum(z => Value(sim, z)) - 1),
                    $"(losses for a minor defeat: {vx:0} against {vy:0})");
        return new HashSet<string>(x.Concat(y).Select(u => u.Tag));
    }

    private static void Apply(CampaignSim sim, BattlePlan plan, HashSet<string> destroyed, ExchangeLog log = null, bool autoResolved = true) =>
        sim.Battles.Apply(plan, destroyed, 2, autoResolved: autoResolved, log: log);

    private static RetreatSlide SlideOf(CampaignSim sim, TaskForce group) => sim.State.Slides.FirstOrDefault(s => s.MoverId == group.Id);

    private static double SlidNm(RetreatSlide slide) => slide == null ? 0 : NavGrid.LengthNm(slide.Path.ToList());

    // The loser falls back 20 nm on a minor defeat and 30 nm on a clear one (were 40 and 80), along its slide's way, from where
    // it fought to where it is; the winner stays. Both sides alike: the enemy beaten, then ours.
    public static void TheLoserRetreatsByTheResult()
    {
        using IDisposable retreat = On();
        foreach (bool enemyLoses in new[] { true, false })
            foreach (var (how, nm) in new[] { (Battles.Beaten.Minor, Battles.MinorRetreatNm), (Battles.Beaten.Clear, Battles.ClearRetreatNm) })
            {
                CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, groups: 3);
                BattlePlan plan = Plan(sim);
                TaskForce loser = enemyLoses ? theirs : ours, winner = enemyLoses ? ours : theirs;
                GeoPoint was = loser.Position, held = winner.Position;
                Apply(sim, plan, Losses(sim, plan, loser, how));
                string outcome = sim.State.Reports.Last().Outcome;
                Assert.True(outcome == (enemyLoses ? "Victory" : "Defeat"), $"({how}: {outcome})");
                RetreatSlide slide = SlideOf(sim, loser);
                Assert.True(slide != null && Math.Abs(SlidNm(slide) - nm) < 1, $"{loser.Name}, {how}: retreats {SlidNm(slide):0.0} nm, expected {nm}");
                Assert.True(GeoPoint.DistanceNm(slide.Path[0], was) < 0.01 && GeoPoint.DistanceNm(slide.Path[slide.Path.Count - 1], loser.Position) < 0.01,
                            "its slide from where it fought to where it is");
                Assert.True(loser.AtSea && loser.Route.Count == 0, $"free at once, at sea ({loser.Route.Count} legs)");
                Assert.True(SlideOf(sim, winner) == null && GeoPoint.DistanceNm(held, winner.Position) < 0.01, "the winner stays");
                Assert.True(sim.State.Disengaged.Any(d => d.Quiet && d.Holds(ours, theirs)), "a quiet between them");
                string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
                Assert.True(enemyLoses ? told.Contains("the enemy falls back") : told.Contains($"{ours.Name} retreats {nm:0} nm"), $"told: {told}");
            }
    }

    // A rout (heavy losses) makes for the nearest friendly port: ((Capped like the rest) never put into it, however
    // near: it is moved at most the clear defeat's 30 nm along its way, short of the port at sea, and sails on into it at its own speed. Ours
    // (DESRON 15) 30 nm off Sasebo: at sea, sailing for the port, told so; the enemy's (ours to its east, its ports away to the north-west):
    // put 30 nm on its way, sailing on for its port.)
    public static void ARoutGoesIntoTheNearestPort()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        GeoPoint sasebo = sim.State.Position(sim.State.Base("sasebo"));
        GeoPoint off = Orders.Egress(sim.Orders.Nav, sasebo).Value;
        ours.Position = sim.Orders.Nav.OpenWaterNear(GeoPoint.Offset(off, 240, 30), 20) ?? GeoPoint.Offset(off, 240, 30);
        theirs.Position = GeoPoint.Offset(ours.Position, 240, 100);
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Rout));
        string port = ours.DestinationPortId;
        Assert.True(ours.AtSea && port != null && ours.Route.Count > 0, $"routed: at sea, sailing for {port ?? "nowhere"} ({GeoPoint.DistanceNm(ours.Position, sasebo):0} nm off Sasebo)");
        Assert.True(SlidNm(SlideOf(sim, ours)) <= Battles.RetreatMostNm + 0.5, $"moved {SlidNm(SlideOf(sim, ours)):0} nm at most 30");
        string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
        Assert.True(told.Contains($"(routed) and sails on for {sim.State.Base(port).name}") || told.Contains($"{ours.Name} sails into {sim.State.Base(port).name} (routed)"), $"told: {told}");

        sim = World(out ours, out theirs, bearing: 270);
        plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Rout));
        RetreatSlide slide = SlideOf(sim, theirs);
        Assert.True(slide != null && theirs.AtSea && theirs.DestinationPortId != null && theirs.Route.Count > 0,
                    $"the enemy routed: sails on for {theirs.DestinationPortId ?? "nowhere"} ({SlidNm(slide):0} nm at once)");
        Assert.True(Math.Abs(SlidNm(slide) - Battles.ClearRetreatNm) < 1, $"put {SlidNm(slide):0} nm on its way");
    }

    // Round land, by the sea pathfinder: the enemy's landing group beaten 10 nm off Sasebo's egress, ours at sea to its west, its way away
    // from us across Kyushu (the straight line from where it fought to where it ends crosses land): every point of its slide is water and each leg in plain sight over water (NavGrid), its end in open water.
    public static void ARetreatGoesRoundLand()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        NavGrid nav = sim.Orders.Nav;
        GeoPoint off = Orders.Egress(nav, sim.State.Position(sim.State.Base("sasebo"))).Value;
        theirs.Position = off;
        ours.Position = nav.OpenWaterNear(GeoPoint.Offset(off, 270, 40), 20) ?? GeoPoint.Offset(off, 270, 40);
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Clear));
        RetreatSlide slide = SlideOf(sim, theirs);
        Assert.True(slide != null && slide.Path.Count >= 2, "it retreats");
        Assert.True(!nav.LineOfSight(slide.Path[0], slide.Path[slide.Path.Count - 1], c => !nav.IsWater(c)), "(the straight way crosses land: it went round)");
        Assert.True(slide.Path.All(nav.IsWater), "every point of its way at sea");
        for (int i = 1; i < slide.Path.Count; i++)
            Assert.True(nav.LineOfSight(slide.Path[i - 1], slide.Path[i], c => !nav.IsWater(c)), $"leg {i} over water");
        Assert.True(nav.IsNavigable(theirs.Position), $"it ends at sea ({theirs.Position})");
    }

    // A draw (nothing lost either side, nobody broke off) pushes nobody back: no slide, both where they were; the quiet keeps them apart.
    public static void ADrawPushesNobodyBack()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        GeoPoint a = ours.Position, b = theirs.Position;
        Apply(sim, Plan(sim), new HashSet<string>());
        Assert.True(sim.State.Reports.Last().Outcome == "Draw", "(a draw)");
        Assert.True(sim.State.Slides.Count == 0 && GeoPoint.DistanceNm(a, ours.Position) < 0.01 && GeoPoint.DistanceNm(b, theirs.Position) < 0.01, "nobody moved");
        Assert.True(sim.State.Disengaged.Any(d => d.Quiet && d.Holds(ours, theirs)), "a quiet between them");
    }

    // A group of the winning side that broke off in the battle (the log's BrokeOff, Share 1) retreats too, as a minor defeat's; one ship
    // retiring alone (Share 0) doesn't take its group.
    public static void AWinnersGroupThatBrokeOffRetreats()
    {
        using IDisposable retreat = On();
        foreach (bool withSide in new[] { true, false })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
            BattlePlan plan = Plan(sim);
            BattleUnit leaver = Ships(plan, ours)[0];
            var log = new ExchangeLog();
            log.Bands.Add(ExchangeLog.KeyOf(100));
            int id = log.Add(leaver, leaver.SideId, BattleUnitKind.Ship, leaver.UnitIni, null, 60, 0).Id;
            log.Event(ExchangeLog.KeyOf(100), LogEventKind.BrokeOff, id, withSide ? 1 : 0);
            Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Clear), log);
            Assert.True(sim.State.Reports.Last().Outcome == "Victory", "(ours won)");
            Assert.True((SlideOf(sim, ours) != null) == withSide && (!withSide || Math.Abs(SlidNm(SlideOf(sim, ours)) - Battles.MinorRetreatNm) < 1),
                        $"broke off with its group {withSide}: retreats {SlidNm(SlideOf(sim, ours)):0} nm");
            Assert.True(SlideOf(sim, theirs) != null, "the loser too");
        }
    }

    // A beaten landing is called off, its troops aboard: the enemy's (InvasionTask) turned back and homeward (it regroups at its next step);
    // ours (an Invade mission) ended, its landing ships still in the group.
    public static void ABeatenLandingIsCalledOff()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, landing: true, groups: 3);
        var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().First(t => t.MoverId == theirs.Id);
        int ships = theirs.Ships.Count;
        BattlePlan plan = Plan(sim);
        HashSet<string> lost = Losses(sim, plan, theirs, Battles.Beaten.Minor);
        Apply(sim, plan, lost);
        Assert.True(invasion.Homeward && invasion.TurnedBackInBattle == "beaten", $"the enemy landing called off ({invasion.Homeward}, {invasion.TurnedBackInBattle})");
        Assert.True(theirs.Ships.Count == ships - lost.Count(t => plan.Units.Any(u => u.Tag == t && u.TaskForce == theirs)), "its ships (and troops) still aboard");
        Assert.True(sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text.Contains("the enemy landing on Sasebo is called off"), "told");

        sim = World(out ours, out theirs);
        ours.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok" };
        plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Clear));
        Assert.True(ours.Mission == null && SlideOf(sim, ours) != null, "our landing called off, the group retreated");
        Assert.True(sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text.Contains("our landing on Vladivostok is called off"), "told");
    }

    // ((Audit H06) Under the fog the enemy landing's base comes from the AI's own task: told only when the player knows it already.) Beaten,
    // the enemy's landing on Sasebo held only as an unidentified contact: called off all the same, Sasebo not named; held identified: named.
    public static void AnUnknownLandingsBaseIsNotTold()
    {
        using IDisposable retreat = On();
        foreach (bool identified in new[] { false, true })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, landing: true, groups: 3, fog: true);
            var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().First(t => t.MoverId == theirs.Id);
            sim.State.IntelOf(B).Contacts[theirs.Id] = new Contact { MoverId = theirs.Id, Position = theirs.Position, LastSeen = sim.State.Now, Identified = identified, SideId = R };
            BattlePlan plan = Plan(sim);
            Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Minor));
            string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
            Assert.True(invasion.Homeward, $"called off (identified {identified})");
            Assert.True(told.Contains("Sasebo") == identified, $"identified {identified}: {told}");
        }
    }

    // ((Audit M15) A landing of ours unloading over a beach (LandBeach, HoldSince set) that retreats stops unloading: its mission over, the
    // alert said; one not yet unloading carries on (it goes in again).
    public static void AnUnloadingLandingThatRetreatsStopsUnloading()
    {
        using IDisposable retreat = On();
        foreach (bool unloading in new[] { true, false })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
            ours.Mission = new GroupMission { Kind = MissionKind.LandBeach, CellId = "beach", Point = ours.Position, HoldSince = unloading ? sim.State.Now.AddHours(-2) : (DateTime?)null };
            BattlePlan plan = Plan(sim);
            Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Clear));
            Assert.True(SlideOf(sim, ours) != null, "(it retreated)");
            Assert.True((ours.Mission == null) == unloading, $"unloading {unloading}: mission {ours.Mission?.Kind.ToString() ?? "over"}");
            Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith($"{ours.Name} stops unloading over the beach")) == unloading, "the alert");
        }
    }

    // ((Audit M15) A rout ended our landing's mission silently, before its line.) Routed, our landing is called off and told: an Invade on its
    // base; a LandBeach not yet unloading on its beach, named (or "its beach" with no name for it, never "the beach at its beach").
    public static void ARoutedLandingOfOursIsCalledOffAndTold()
    {
        using IDisposable retreat = On();
        foreach (var (kind, named, line) in new[] { (MissionKind.Invade, false, "our landing on Vladivostok is called off"),
                                                    (MissionKind.LandBeach, false, "our landing on its beach is called off"),
                                                    (MissionKind.LandBeach, true, "our landing on the beach at Kume is called off") })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
            if (named)
                sim.Invasions.BeachName = cell => "Kume";
            ours.Mission = kind == MissionKind.Invade ? new GroupMission { Kind = kind, BaseId = "vladivostok" }
                : new GroupMission { Kind = kind, CellId = "beach", Point = ours.Position };
            BattlePlan plan = Plan(sim);
            Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Rout));
            string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
            Assert.True(told.Contains("(routed)"), $"(routed: {told})");
            Assert.True(ours.Mission == null, $"{kind}: mission {ours.Mission?.Kind.ToString() ?? "over"}");
            Assert.True(told.Contains($"{line}, its troops still aboard {ours.Name}"), $"{kind} (named {named}): {told}");
        }
    }

    // ((Audit M15) A landing of ours routed in its own battle for its beach (Landing.BeachCellId, its group): no "called off" line,
    // the beach's outcome (Invasions.BeachAshoreFought) tells how it went; its mission still over (a rout). Another beach's battle: the line.
    public static void ARoutedLandingInItsBeachsBattleIsNotCalledOff()
    {
        using IDisposable retreat = On();
        foreach (bool itsBeach in new[] { true, false })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
            sim.Invasions.BeachName = cell => "Kume";
            ours.Mission = new GroupMission { Kind = MissionKind.LandBeach, CellId = "beach", Point = ours.Position };
            BattlePlan plan = Plan(sim);
            plan.Engagement.Landing = new Landing { BeachCellId = itsBeach ? "beach" : "other", TaskForceId = ours.Id, AttackerSideId = B,
                                                    Approach = true, Beach = true, Ashore = true, BeachPoint = ours.Position };
            Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Rout));
            string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
            Assert.True(told.Contains("(routed)"), $"(routed: {told})");
            Assert.True(ours.Mission == null, $"its beach {itsBeach}: mission {ours.Mission?.Kind.ToString() ?? "over"}");
            Assert.True(told.Contains("our landing on the beach at Kume is called off") != itsBeach, $"its beach {itsBeach}: {told}");
            Assert.True(sim.State.Messages.Any(m => m.Text.Contains("never got ashore")), "the beach's battle told its outcome");
        }
    }

    // ((Audit H06) A draw or the enemy's win: the landing keeps on for its base, said only when the player knows it.) Ours beaten, the enemy's
    // landing on Sasebo held only as an unidentified contact under the fog: not named; held identified: "keeps on for Sasebo".
    public static void AnUnknownLandingKeepingOnIsNotNamed()
    {
        using IDisposable retreat = On();
        foreach (bool identified in new[] { false, true })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, landing: true, fog: true);
            var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().First(t => t.MoverId == theirs.Id);
            sim.State.IntelOf(B).Contacts[theirs.Id] = new Contact { MoverId = theirs.Id, Position = theirs.Position, LastSeen = sim.State.Now, Identified = identified, SideId = R };
            BattlePlan plan = Plan(sim);
            Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Clear));
            string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
            Assert.True(!invasion.Homeward && SlideOf(sim, ours) != null, $"(the landing keeps on, ours retreated: {told})");
            Assert.True(told.Contains("the enemy landing keeps on for Sasebo") == identified, $"identified {identified}: {told}");
            Assert.True(!told.Contains("Sasebo") || identified, $"nothing of Sasebo unidentified: {told}");
        }
    }

    // ((Audit M16) A carrier's group linked into a contact from far off (Engagement.Linked, beyond its join range: out of the exchange) neither
    // retreats nor counts the battle among its crews' in an auto-resolved battle; played, it is in the mission, as before.
    public static void ALinkedGroupFarOffNeitherRetreatsNorGainsABattle()
    {
        using IDisposable retreat = On();
        foreach (bool autoResolved in new[] { true, false })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
            BattlePlan plan = Plan(sim);
            GeoPoint far = GeoPoint.Offset(plan.Engagement.Point, 270, 300);
            foreach (BattleUnit u in plan.Units.Where(u => u.TaskForce == ours))
                u.Position = far;
            plan.Engagement.Linked.Add(ours.Id);
            HashSet<string> lost = Losses(sim, plan, ours, Battles.Beaten.Clear);
            Hull kept = ours.Ships.First(h => !plan.Units.Any(u => u.Hull == h && lost.Contains(u.Tag)));
            int battles = kept.Battles;
            Apply(sim, plan, lost, autoResolved: autoResolved);
            Assert.True((SlideOf(sim, ours) == null) == autoResolved, $"auto-resolved {autoResolved}: slide {SlidNm(SlideOf(sim, ours)):0} nm");
            Assert.True(kept.Battles == battles + (autoResolved ? 0 : 1), $"auto-resolved {autoResolved}: {kept.Battles - battles} battle(s) more");
        }
    }

    // ((Audit M16) The exchange leaves out each far ship alone, WeaponExchange.Arrival.) A linked group only partly far off, auto-resolved: it
    // retreats whole (a group moves as one, RemoteLinked), its ship within join range counts the battle, its far ones don't (FarLinked).
    public static void APartlyFarLinkedGroupsFarShipsGainNoBattle()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        BattlePlan plan = Plan(sim);
        plan.Engagement.Linked.Add(ours.Id);
        HashSet<string> lost = Losses(sim, plan, ours, Battles.Beaten.Clear);
        List<BattleUnit> afloat = Ships(plan, ours).Where(u => !lost.Contains(u.Tag)).ToList();
        Assert.True(afloat.Select(u => u.Hull).Distinct().Count() >= 2, $"({ours.Name}: {afloat.Count} ships afloat)");
        Hull near = afloat[0].Hull;
        List<Hull> far = afloat.Select(u => u.Hull).Where(h => h != near).Distinct().ToList();
        foreach (BattleUnit u in plan.Units.Where(u => u.TaskForce == ours && u.Hull != near))
            u.Position = GeoPoint.Offset(plan.Engagement.Point, 270, 300);
        int nearBattles = near.Battles;
        List<int> farBattles = far.Select(h => h.Battles).ToList();
        Apply(sim, plan, lost);
        Assert.True(SlideOf(sim, ours) != null, "the group retreats whole");
        Assert.True(near.Battles == nearBattles + 1, $"{near.Name} in the exchange: {near.Battles - nearBattles} battle(s) more");
        for (int i = 0; i < far.Count; i++)
            Assert.True(far[i].Battles == farBattles[i], $"{far[i].Name} far off: {far[i].Battles - farBattles[i]} battle(s) more");
    }

    // Convoys are left out (the campaign overhaul reworks them): a convoy of the side that lost stays where it is, and so does a group in
    // port (it fought at its base); a played battle's loser (no log, not auto-resolved) retreats as an auto-resolved one's.
    public static void ConvoysAndGroupsInPortStay()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        BattlePlan plan = Plan(sim);
        HashSet<string> lost = Losses(sim, plan, ours, Battles.Beaten.Clear);
        ours.Convoy = new Convoy();
        GeoPoint was = ours.Position;
        Apply(sim, plan, lost);
        Assert.True(sim.State.Reports.Last().Outcome == "Defeat" && SlideOf(sim, ours) == null && GeoPoint.DistanceNm(was, ours.Position) < 0.01, "a convoy beaten stays");

        sim = World(out ours, out theirs);
        plan = Plan(sim);
        lost = Losses(sim, plan, ours, Battles.Beaten.Clear);
        ours.PortId = "white_beach";
        was = ours.Position;
        Apply(sim, plan, lost);
        Assert.True(SlideOf(sim, ours) == null && GeoPoint.DistanceNm(was, ours.Position) < 0.01 && ours.PortId == "white_beach", "a group in port stays");

        sim = World(out ours, out theirs);
        plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Clear), autoResolved: false);
        Assert.True(Math.Abs(SlidNm(SlideOf(sim, theirs)) - Battles.ClearRetreatNm) < 1, $"a played battle's loser retreats ({SlidNm(SlideOf(sim, theirs)):0} nm)");
    }

    // ((Limited severely: some retreated 300 nm before) No longer out of contact at once (it was: contact range
    // + 15 nm, up to 300 nm): the enemy beaten (minor) 60 nm off ours in open sea (contact at 100 nm) falls back 20 nm only, still within
    // contact range; the firm quiet keeps them apart, both steering at each other, until the player sends his group at it.
    public static void AShortRetreatIsKeptApartByTheQuiet()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, apartNm: 60, groups: 3);
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Minor));
        double apart = GeoPoint.DistanceNm(ours.Position, theirs.Position);
        Assert.True(Math.Abs(SlidNm(SlideOf(sim, theirs)) - Battles.MinorRetreatNm) < 1 && apart < sim.Battles.RangesAt(GeoPoint.Midpoint(ours.Position, theirs.Position)).ContactNm,
                    $"20 nm, still within contact range: {apart:0} nm apart after {SlidNm(SlideOf(sim, theirs)):0} nm");
        Assert.True(sim.State.Disengaged.Any(d => d.Firm && d.Holds(ours, theirs) && d.Until == sim.State.Now.AddHours(Battles.WithdrawHours)), "a firm quiet for 6 h");
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t != ours && t != theirs);
        Assert.True(sim.Orders.SetCourse(theirs, ours.Position, append: false, enterPort: false) == null, "(the enemy steers at ours)");
        bool Meet() => sim.Battles.Detect() is Engagement e && e.Contacts.Contains(ours) && e.Contacts.Contains(theirs);
        Assert.True(!Meet(), "within contact range, closing: no contact");
        sim.State.Now = sim.State.Now.AddHours(Battles.WithdrawHours - 0.5);
        Assert.True(!Meet(), "5.5 h on: still none");
        Assert.True(sim.Missions.Course(ours, theirs.Position, append: false) == null, "(the player sends ours at it)");
        Assert.True(Meet(), "his order at it ends the quiet: they meet");
    }

    // ((30 nm at most; a rout capped like the rest) No jump ever goes further than 30 nm: a minor defeat and a
    // break-off 20, a clear defeat 30, near the enemy (60 nm) or far (150), either side; a rout 30 nm on its way (its port 400 nm off), then
    // sailing on into that port at its own speed, at sea; and one routed 30 nm off Sasebo moved no more and sailing in.
    public static void NoJumpIsLongerThan30Nm()
    {
        using IDisposable retreat = On();
        Assert.True(Battles.MinorRetreatNm == 20 && Battles.ClearRetreatNm == 30 && Battles.RetreatMostNm == 30, "20, 30, 30 at most");
        foreach (double apart in new[] { 60.0, 150.0 })
            foreach (bool enemyLoses in new[] { true, false })
                foreach (Battles.Beaten how in new[] { Battles.Beaten.Minor, Battles.Beaten.Clear, Battles.Beaten.BrokeOff })
                {
                    CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, apartNm: apart, groups: how == Battles.Beaten.Minor ? 3 : 1);
                    TaskForce loser = enemyLoses ? theirs : ours, winner = enemyLoses ? ours : theirs;
                    BattlePlan plan = Plan(sim);
                    ExchangeLog log = null;
                    if (how == Battles.Beaten.BrokeOff)
                    {
                        // (The winner's group breaks off with its side, the loser beaten clearly: the winner's break-off is the one looked at.)
                        BattleUnit leaver = Ships(plan, winner)[0];
                        log = new ExchangeLog();
                        log.Bands.Add(ExchangeLog.KeyOf(100));
                        log.Event(ExchangeLog.KeyOf(100), LogEventKind.BrokeOff, log.Add(leaver, leaver.SideId, BattleUnitKind.Ship, leaver.UnitIni, null, 60, 0).Id, 1);
                    }
                    Apply(sim, plan, Losses(sim, plan, loser, how == Battles.Beaten.BrokeOff ? Battles.Beaten.Clear : how), log);
                    TaskForce mover = how == Battles.Beaten.BrokeOff ? winner : loser;
                    double nm = SlidNm(SlideOf(sim, mover)), want = how == Battles.Beaten.Clear ? Battles.ClearRetreatNm : Battles.MinorRetreatNm;
                    Assert.True(Math.Abs(nm - want) < 1 && nm <= Battles.RetreatMostNm + 0.5, $"{how}, {apart} nm apart, enemy loses {enemyLoses}: {mover.Name} {nm:0.0} nm, {want} expected");
                    Assert.True(SlideOf(sim, loser) == null || SlidNm(SlideOf(sim, loser)) <= Battles.RetreatMostNm + 0.5, $"the loser {SlidNm(SlideOf(sim, loser)):0.0} nm");
                }

        CampaignSim far = World(out TaskForce desron, out TaskForce routed, bearing: 270);
        BattlePlan routPlan = Plan(far);
        GeoPoint was = routed.Position;
        Apply(far, routPlan, Losses(far, routPlan, routed, Battles.Beaten.Rout));
        string port = routed.DestinationPortId;
        Assert.True(Math.Abs(SlidNm(SlideOf(far, routed)) - Battles.ClearRetreatNm) < 1 && GeoPoint.DistanceNm(was, routed.Position) <= Battles.RetreatMostNm + 0.5,
                    $"a rout: {SlidNm(SlideOf(far, routed)):0.0} nm at once");
        Assert.True(routed.AtSea && port != null && routed.Route.Count > 0 && GeoPoint.DistanceNm(routed.Position, far.State.Position(far.State.Base(port))) > Battles.RetreatMostNm,
                    $"then sails on into {port ?? "nowhere"}, {(port != null ? GeoPoint.DistanceNm(routed.Position, far.State.Position(far.State.Base(port))) : 0):0} nm off");
        double left = NavGrid.LengthNm(new[] { routed.Position }.Concat(routed.Route.Select(p => p.Point)).ToList());
        far.State.PendingEngagement = null;
        far.Advance(far.State.Now.AddMinutes(30));
        Assert.True(routed.AtSea && routed.DestinationPortId == port && NavGrid.LengthNm(new[] { routed.Position }.Concat(routed.Route.Select(p => p.Point)).ToList()) < left - 1,
                    "at its own speed, half an hour nearer its port");

        CampaignSim near = World(out TaskForce ours2, out TaskForce theirs2);
        GeoPoint off = Orders.Egress(near.Orders.Nav, near.State.Position(near.State.Base("sasebo"))).Value;
        ours2.Position = near.Orders.Nav.OpenWaterNear(GeoPoint.Offset(off, 240, 30), 20) ?? GeoPoint.Offset(off, 240, 30);
        theirs2.Position = GeoPoint.Offset(ours2.Position, 240, 100);
        GeoPoint start = ours2.Position;
        BattlePlan nearPlan = Plan(near);
        Apply(near, nearPlan, Losses(near, nearPlan, ours2, Battles.Beaten.Rout));
        Assert.True(GeoPoint.DistanceNm(start, ours2.Position) <= Battles.RetreatMostNm + 0.5 && ours2.AtSea && ours2.DestinationPortId != null,
                    $"routed off Sasebo: moved {GeoPoint.DistanceNm(start, ours2.Position):0} nm, at sea, sailing for {ours2.DestinationPortId ?? "nowhere"}");
    }

    // (Never towards the enemy: DESRON 15 routed 60 nm south-west of Sasebo's way out, the enemy 40 nm beyond Sasebo
    // (Sasebo nearer than the enemy but his way): it doesn't go into Sasebo, and no point of its way is nearer the enemy than where it fought
    // (less RetreatClearNm).)
    public static void APortTowardsTheEnemyIsNotTaken()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        NavGrid nav = sim.Orders.Nav;
        GeoPoint egress = Orders.Egress(nav, sim.State.Position(sim.State.Base("sasebo"))).Value;
        ours.Position = nav.OpenWaterNear(GeoPoint.Offset(egress, 240, 60), 20) ?? GeoPoint.Offset(egress, 240, 60);
        theirs.Position = GeoPoint.Offset(egress, GeoPoint.BearingDeg(ours.Position, egress), 40);
        GeoPoint start = ours.Position;
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Rout));
        RetreatSlide slide = SlideOf(sim, ours);
        Assert.True(ours.PortId != "sasebo" && ours.DestinationPortId != "sasebo", $"not into Sasebo ({ours.PortId ?? ours.DestinationPortId ?? "at sea"})");
        double was = GeoPoint.DistanceNm(start, theirs.Position);
        Assert.True(slide != null && slide.Path.All(p => GeoPoint.DistanceNm(p, theirs.Position) >= was - Battles.RetreatClearNm - 0.5),
                    $"never nearer the enemy: {slide?.Path.Min(p => GeoPoint.DistanceNm(p, theirs.Position)):0} nm at the nearest, {was:0} at the start");
    }

    // A submarine group retreats as any group: Submarine Flotilla 1 with Escort Flotilla 2, their side beaten clearly (an escort sunk):
    // the boats too ClearRetreatNm (30 nm, was 80) by sea, at sea at the end.
    public static void ASubmarineGroupRetreats()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce desron, out TaskForce theirs, groups: 2);
        TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Submarine Flotilla 1"), escorts = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        if (!boats.AtSea)
            sim.Orders.Sortie(boats);
        boats.Position = desron.Position;
        boats.Route.Clear();
        sim.State.TaskForces.Remove(desron);
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t.SideId == R && t != theirs);
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, escorts, Battles.Beaten.Clear));
        Assert.True(Math.Abs(SlidNm(SlideOf(sim, boats)) - Battles.ClearRetreatNm) < 1 && boats.AtSea && sim.Orders.Nav.IsNavigable(boats.Position),
                    $"the boats retreat {SlidNm(SlideOf(sim, boats)):0} nm");
    }

    // A played battle (no log) whose battle AI turned the enemy's landing back (BattleExit.Readback.TurnedBack): nothing lost, a draw, but
    // the landing broke off: it retreats MinorRetreatNm and is called off; ours stay.
    public static void APlayedBattlesTurnedBackLandingRetreats()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, landing: true);
        var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().First(t => t.MoverId == theirs.Id);
        BattlePlan plan = Plan(sim);
        int groupId = plan.Units.First(u => u.TaskForce == theirs).GroupId;
        sim.Battles.Apply(plan, new HashSet<string>(), 2, autoResolved: false, turnedBack: new Dictionary<int, string> { [groupId] = "held off" });
        Assert.True(Math.Abs(SlidNm(SlideOf(sim, theirs)) - Battles.MinorRetreatNm) < 1 && SlideOf(sim, ours) == null, $"the landing retreats {SlidNm(SlideOf(sim, theirs)):0} nm, ours stay");
        Assert.True(invasion.Homeward && invasion.TurnedBackInBattle != null, "called off");
    }

    // The enemy's landing beaten: at its AI's next step it gives the landing up and regroups (InvasionTask.Execute: TurnedBackInBattle
    // taken although Homeward), its course set for a port of its side.
    public static void ABeatenLandingRegroupsAtItsNextStep()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, landing: true, groups: 3);
        var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().First(t => t.MoverId == theirs.Id);
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, theirs, Battles.Beaten.Minor));
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(5));
        Assert.True(invasion.TurnedBackInBattle == null, "the turn back taken");
        Assert.True(theirs.DestinationPortId != null && theirs.Route.Count > 0, $"it sails for {theirs.DestinationPortId ?? "nowhere"}");
    }

    // Our group's course is taken up again after its retreat: DESRON 15 sailing west, beaten by the enemy 150 nm east, retreats (its route
    // cleared) and at the next step sails on for the same waypoint.
    public static void OurCourseIsTakenUpAgain()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        GeoPoint west = GeoPoint.Offset(ours.Position, 270, 200);
        Assert.True(sim.Orders.SetCourse(ours, west, append: false) == null, "(a course west)");
        GeoPoint waypoint = ours.Route.Last(p => p.IsWaypoint).Point;
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Clear));
        Assert.True(SlideOf(sim, ours) != null && ours.Route.Count == 0 && sim.State.Withdrawals.Any(w => w.MoverId == ours.Id), "retreated, its course kept to take up");
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(5));
        Assert.True(ours.Route.Count > 0 && GeoPoint.DistanceNm(ours.Route.Last(p => p.IsWaypoint).Point, waypoint) < 1, "its course taken up again");
    }

    // An AI group on station beaten (the Frunze Group, its StationTask where it fought) doesn't sail back to its station at once (it met its
    // winner again there every 4 h). ((Rework P3, after a battle: the loser goes home) The game master sends it home, with the
    // retreat's respite and its chases of the winner given up. Without the game master (campaign.json "gameMaster": false, the tutorial's), as
    // before: it holds where it was put for RetreatRespiteHours; once that is over it sails back.)
    public static void ABeatenAiGroupKeepsOffItsStation()
    {
        using IDisposable retreat = On();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, groups: 2);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.State.TaskForces.Remove(theirs);
        sim.AI.Memory(R).Tasks.Add(new StationTask { MoverId = frunze.Id, Point = frunze.Position, AnchorId = "vladivostok" });
        // ((P2/P3: nothing of the rhythm acts before a side's takeover) The game master's side taken over: Rhythm.RunsFor.)
        sim.AI.Memory(R).TakenOver = true;
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, frunze, Battles.Beaten.Clear));
        SideAiState red = sim.AI.Memory(R);
        Assert.True(SlideOf(sim, frunze) != null && red.Retreated.ContainsKey(frunze.Id), "(it retreated)");
        Assert.True(red.TaskOf(frunze.Id) is ReturnTask && InterceptTask.GaveUp(red, sim.State, frunze.Id, ours.Id),
                    $"the game master's beaten group sent home, the winner not chased ({red.TaskOf(frunze.Id)?.Describe(sim.State)})");
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(frunze.DestinationPortId != null || !frunze.AtSea, $"on its way home ({frunze.Route.Count} legs, for {frunze.DestinationPortId})");
        HoldsWithoutTheGameMaster();
    }

    private static void HoldsWithoutTheGameMaster()
    {
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, groups: 2);
        sim.State.Definition.ai.gameMaster = false;
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.State.TaskForces.Remove(theirs);
        var station = new StationTask { MoverId = frunze.Id, Point = frunze.Position, AnchorId = "vladivostok" };
        sim.AI.Memory(R).Tasks.Add(station);
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, frunze, Battles.Beaten.Clear));
        Assert.True(SlideOf(sim, frunze) != null && sim.AI.Memory(R).Retreated.ContainsKey(frunze.Id), "(it retreated)");
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(frunze.Route.Count == 0, $"holds where it was put ({frunze.Route.Count} legs)");
        sim.AI.Memory(R).Retreated[frunze.Id] = sim.State.Now.AddHours(-SideAiState.RetreatRespiteHours - 0.1);
        sim.Advance(sim.State.Now.AddMinutes(5));
        Assert.True(frunze.Route.Count > 0, "the respite over: back to its station");
    }

    // ((The loser sails away instead) The jump off (the fallback behind Battles.InstantRetreat; the game has it on
    // again since the same day): after a clear defeat, either side's, nobody is moved or slid; the loser is given a course along its retreat's
    // way (to where the jump would put it, (capped) 30 nm), the winner's course kept; told "withdraws"; a firm quiet between them for 6 h. The enemy's beaten landing is turned back
    // and stands down; ours, beaten, has its Invade called off with its troops aboard, told so, and takes another order of the player's at once.
    public static void WithTheJumpOffTheLoserSailsAway()
    {
        using IDisposable fallback = Off();
        foreach (bool enemyLoses in new[] { true, false })
        {
            CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, landing: true);
            var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().First(t => t.MoverId == theirs.Id);
            if (enemyLoses)
                Assert.True(sim.Orders.SetCourse(ours, GeoPoint.Offset(ours.Position, 270, 200), append: false) == null, "(a course west)");
            else
                ours.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok" };
            int ships = ours.Ships.Count;
            GeoPoint ourEnd = ours.Route.Count > 0 ? ours.Route.Last().Point : default;
            GeoPoint a = ours.Position, b = theirs.Position;
            BattlePlan plan = Plan(sim);
            HashSet<string> lost = Losses(sim, plan, enemyLoses ? theirs : ours, Battles.Beaten.Clear);
            Apply(sim, plan, lost);
            TaskForce loser = enemyLoses ? theirs : ours, winner = enemyLoses ? ours : theirs;
            Assert.True(sim.State.Reports.Last().Outcome == (enemyLoses ? "Victory" : "Defeat"), $"({sim.State.Reports.Last().Outcome})");
            Assert.True(sim.State.Slides.Count == 0 && GeoPoint.DistanceNm(a, ours.Position) < 0.01 && GeoPoint.DistanceNm(b, theirs.Position) < 0.01
                        && ours.AtSea && theirs.AtSea, $"enemy loses {enemyLoses}: nobody jumped");
            var way = new List<GeoPoint> { loser.Position };
            way.AddRange(loser.Route.Select(p => p.Point));
            double end = GeoPoint.DistanceNm(loser.Route.LastOrDefault()?.Point ?? loser.Position, winner.Position);
            Assert.True(loser.Route.Count > 0 && Math.Abs(NavGrid.LengthNm(way) - Battles.ClearRetreatNm) < 1 && end > GeoPoint.DistanceNm(a, b),
                        $"{loser.Name} sails away: {loser.Route.Count} legs, {NavGrid.LengthNm(way):0} nm, ending {end:0} nm from the winner");
            Assert.True(!enemyLoses || GeoPoint.DistanceNm(ours.Route.Last().Point, ourEnd) < 0.01, "the winner's course kept");
            Assert.True(sim.State.Disengaged.Any(d => d.Firm && d.Holds(ours, theirs) && d.Until == sim.State.Now.AddHours(Battles.WithdrawHours)), "a firm quiet for 6 h");
            string told = sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text;
            if (enemyLoses)
            {
                Assert.True(told.Contains("the enemy withdraws") && invasion.Homeward && invasion.TurnedBackInBattle == "beaten", $"the enemy landing turned back: {told}");
                Assert.True(sim.AI.Memory(R).Retreated.ContainsKey(theirs.Id) && InterceptTask.GaveUp(sim.AI.Memory(R), sim.State, theirs.Id, ours.Id), "it stands down");
            }
            else
            {
                Assert.True(told.Contains($"{ours.Name} withdraws") && told.Contains("our landing on Vladivostok is called off, its troops still aboard"), $"told: {told}");
                Assert.True(ours.Mission == null && ours.Ships.Count == ships - lost.Count(t => plan.Units.Any(u => u.Tag == t && u.TaskForce == ours)), "its Invade ended, its ships aboard");
                GeoPoint north = GeoPoint.Offset(ours.Position, 0, 100);
                Assert.True(sim.Missions.Course(ours, north, append: false) == null && GeoPoint.DistanceNm(ours.Route.Last().Point, north) < 5, "the player orders it elsewhere at once");
            }
        }
    }

    // ((The jump off) A rout sails for the nearest friendly port: DESRON 15 routed 30 nm off Sasebo is sent into it, still at sea, told so.
    public static void WithTheJumpOffARoutSailsIntoPort()
    {
        using IDisposable fallback = Off();
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        GeoPoint sasebo = sim.State.Position(sim.State.Base("sasebo"));
        GeoPoint off = Orders.Egress(sim.Orders.Nav, sasebo).Value;
        ours.Position = sim.Orders.Nav.OpenWaterNear(GeoPoint.Offset(off, 240, 30), 20) ?? GeoPoint.Offset(off, 240, 30);
        theirs.Position = GeoPoint.Offset(ours.Position, 240, 100);
        GeoPoint was = ours.Position;
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Rout));
        Assert.True(ours.AtSea && GeoPoint.DistanceNm(was, ours.Position) < 0.01 && ours.DestinationPortId != null && ours.Route.Count > 0,
                    $"routed: sails for {ours.DestinationPortId ?? "nowhere"}, not put there");
        Assert.True(sim.State.Messages.Last(m => m.Text.StartsWith("After the battle")).Text.Contains($"{ours.Name} withdraws into {sim.State.Base(ours.DestinationPortId).name} (routed)"), "told");
    }

    // ((The firm quiet) After a battle the two make no contact for its hours, even 10 nm apart and steering at each
    // other; the player's own course at the enemy ends it for that pair, and they meet.
    public static void TheFirmQuietHoldsUntilThePlayerSendsAGroup()
    {
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs, apartNm: 60);
        Apply(sim, Plan(sim), new HashSet<string>());
        Assert.True(sim.State.Reports.Last().Outcome == "Draw", "(a draw)");
        theirs.Position = GeoPoint.Offset(ours.Position, 90, 10);
        Assert.True(sim.Orders.SetCourse(theirs, ours.Position, append: false, enterPort: false) == null, "(the enemy steers at ours)");
        Assert.True(sim.Orders.SetCourse(ours, GeoPoint.Offset(ours.Position, 90, 30), append: false, enterPort: false) == null, "(ours too, a course of before)");
        bool Meet() => sim.Battles.Detect() is Engagement e && e.Contacts.Contains(ours) && e.Contacts.Contains(theirs);
        Assert.True(!Meet(), "10 nm apart, closing: no contact during the firm quiet");
        sim.State.Now = sim.State.Now.AddHours(2);
        Assert.True(!Meet(), "2 h on: still none");
        Assert.True(sim.Missions.Course(ours, theirs.Position, append: false) == null, "(the player sends ours at it)");
        Assert.True(Meet(), "his order at it ends the quiet: they meet");
    }

    // ((A beaten allied group stands down like the enemy's) DESRON 15 run by its commander (Automatic), chasing the
    // Amphibious Group, beaten by it: its chase dropped and given up, the respite, and it sails away as its commander's own move, not jumped.
    // (That with the jump off; on (the game's), it falls back the clear defeat's 30 nm instead, its chase dropped, the respite.)
    public static void ABeatenCommandersGroupStandsDownAndSailsAway()
    {
        using (On())
        {
            CampaignSim jumped = World(out TaskForce ours, out TaskForce theirs);
            CommandTree tree = jumped.State.Command;
            tree.Set(tree.NodeOf(ours.Id), Automation.Automatic);
            tree.Sync(jumped.State);
            SideAiState mine = tree.Memory ??= new SideAiState { SideId = B };
            mine.Tasks.Add(new CommandChaseTask { MoverId = ours.Id, TargetId = theirs.Id, TargetName = theirs.Name, Since = jumped.State.Now });
            BattlePlan plan = Plan(jumped);
            Apply(jumped, plan, Losses(jumped, plan, ours, Battles.Beaten.Clear));
            Assert.True(!mine.Tasks.OfType<CommandChaseTask>().Any(t => t.MoverId == ours.Id) && InterceptTask.GaveUp(mine, jumped.State, ours.Id, theirs.Id)
                        && mine.Retreated.ContainsKey(ours.Id) && Math.Abs(SlidNm(SlideOf(jumped, ours)) - Battles.ClearRetreatNm) < 1,
                        $"the jump on: its chase dropped and given up, the respite, {SlidNm(SlideOf(jumped, ours)):0} nm back");
        }
        using IDisposable fallback = Off();
        SailsAwayWithTheJumpOff();
    }

    private static void SailsAwayWithTheJumpOff()
    {
        CampaignSim sim = World(out TaskForce ours, out TaskForce theirs);
        CommandTree tree = sim.State.Command;
        tree.Set(tree.NodeOf(ours.Id), Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(tree.Automatic(ours.Id), "(DESRON 15 on Automatic)");
        SideAiState mine = tree.Memory ??= new SideAiState { SideId = B };
        mine.Tasks.Add(new CommandChaseTask { MoverId = ours.Id, TargetId = theirs.Id, TargetName = theirs.Name, Since = sim.State.Now });
        GeoPoint was = ours.Position;
        BattlePlan plan = Plan(sim);
        Apply(sim, plan, Losses(sim, plan, ours, Battles.Beaten.Clear));
        Assert.True(sim.State.Reports.Last().Outcome == "Defeat", "(ours beaten)");
        Assert.True(!mine.Tasks.OfType<CommandChaseTask>().Any(t => t.MoverId == ours.Id) && InterceptTask.GaveUp(mine, sim.State, ours.Id, theirs.Id)
                    && mine.Retreated.ContainsKey(ours.Id), "its chase dropped and given up, the respite");
        Assert.True(mine.TaskOf(ours.Id) is CommandMoveTask && ours.Route.Count > 0 && GeoPoint.DistanceNm(was, ours.Position) < 0.01 && sim.State.Slides.Count == 0,
                    $"it sails away as its commander's move ({mine.TaskOf(ours.Id)?.Describe(sim.State)}), not jumped");
    }

    // The map's slide: from where it fought (0) to where it is (1), half way at a half, by distance along its way.
    public static void TheSlideRunsAlongItsWay()
    {
        var slide = new RetreatSlide();
        var a = new GeoPoint(25, 135);
        GeoPoint b = GeoPoint.Offset(a, 90, 30), c = GeoPoint.Offset(b, 0, 10);
        slide.Path.AddRange(new[] { a, b, c });
        Assert.True(GeoPoint.DistanceNm(slide.PointAt(0), a) < 0.01 && GeoPoint.DistanceNm(slide.PointAt(1), c) < 0.01, "ends");
        Assert.True(GeoPoint.DistanceNm(slide.PointAt(0.5), GeoPoint.Offset(a, 90, 20)) < 0.1, $"half way ({slide.PointAt(0.5)})");
        List<GeoPoint> cut = RetreatSlide.Along(slide.Path, 35);
        Assert.True(cut.Count == 3 && GeoPoint.DistanceNm(cut[2], GeoPoint.Offset(b, 0, 5)) < 0.1, "cut 35 nm along");
    }
}
