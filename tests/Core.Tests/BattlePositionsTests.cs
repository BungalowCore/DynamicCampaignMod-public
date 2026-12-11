using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, after a battle (battle positions kept; apart 1 h, and only while they part): each group goes on from where its lead ship ended a battle played (Battles.KeepPositions), at
// sea; those who fought don't meet again for an hour, or until either closes on the other (Disengagement.ApartNm); and every ship
// starts a battle in deep water, escorts on shallow stations at the nearest deep water (Battles.Afloat, DeepSearchNm).
internal static class BattlePositionsTests
{
    // Open sea, the Philippine Sea far from land (AiInBattleTests.FarOut).
    private static readonly GeoPoint FarOut = new GeoPoint(25, 135);

    // The test campaign without the fog, red's AI kept from planning.
    private static CampaignSim Calm()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = false);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        return sim;
    }

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint position)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = position;
        group.Route.Clear();
        return group;
    }

    // Nothing else at sea or in the air: no other contact.
    private static void Alone(CampaignSim sim, params TaskForce[] groups)
    {
        sim.State.TaskForces.RemoveAll(t => t.AtSea && !groups.Contains(t));
        sim.State.Flights.Clear();
    }

    private static Engagement Meet(CampaignSim sim, ContactRanges ranges, TaskForce ours, TaskForce theirs)
    {
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(ours.Position, theirs.Position), At = sim.State.Now,
                                          PlayerSideId = "blue", EnemySideId = "red", Ranges = ranges };
        engagement.Contacts.Add(ours);
        engagement.Contacts.Add(theirs);
        return engagement;
    }

    private static BattlePlan Plan(CampaignSim sim, ContactRanges ranges, TaskForce ours, TaskForce theirs)
    {
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        return sim.Battles.Plan(Meet(sim, ranges, ours, theirs), deployment);
    }

    // Each ship of `group` where it started, moved `nm` along `bearing`.
    private static void Ran(BattlePlan plan, TaskForce group, double bearing, double nm, Dictionary<string, GeoPoint> ended)
    {
        foreach (BattleUnit ship in plan.Units.Where(u => u.TaskForce == group))
            ended[ship.Tag] = GeoPoint.Offset(ship.Position, bearing, nm);
    }

    // A played battle of 2 hours left with no enemy within 40 nm: nothing more is fought, and the result goes in as it was read.
    private static BattleExit.Result Leave(CampaignSim sim, BattlePlan plan, Dictionary<string, GeoPoint> ended, HashSet<string> destroyed = null, bool read = true) =>
        BattleExit.Leave(sim, plan, new BattleExit.Readback
        {
            Hours = 2, Alive = ended.Where(e => destroyed?.Contains(e.Key) != true).ToDictionary(e => e.Key, e => e.Value),
            Destroyed = destroyed ?? new HashSet<string>(), Ended = read ? ended : null,
        });

    // (Battle positions kept) DESRON 15 ran 40 nm north in the battle, the Frunze Group 10 nm east: on the map each is where
    // its lead ship ended it, DESRON 15 40 nm north of where it was, its course on (the next point of it the same), the Frunze Group
    // 10 nm east. Its lead ship sunk, a group is where the next of its ships ended it. With no positions read (an auto-resolved
    // battle, or the read failed), a group stays where it was. ((0.26, 10d F) A Frunze Group ship sunk with it: a draw, so that nobody
    // retreats from there, Battles.Retreat.)
    public static void AGroupIsWhereItsLeadShipEndedTheBattle()
    {
        foreach (bool leadSunk in new[] { false, true })
        {
            CampaignSim sim = Calm();
            TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
            Alone(sim, desron, frunze);
            Assert.True(sim.Orders.SetCourse(desron, GeoPoint.Offset(FarOut, 180, 100), append: false) == null, "(a course south)");
            RoutePoint next = desron.Route[0];
            BattlePlan plan = Plan(sim, ContactRanges.OpenSea, desron, frunze);
            var ended = new Dictionary<string, GeoPoint>();
            Ran(plan, desron, 0, 40, ended);
            Ran(plan, frunze, 90, 10, ended);
            BattleUnit lead = plan.Units.Where(u => u.TaskForce == desron).OrderBy(u => u.ShipIndex).First();
            BattleUnit second = plan.Units.Where(u => u.TaskForce == desron).OrderBy(u => u.ShipIndex).ElementAt(1);
            var destroyed = leadSunk ? new HashSet<string> { lead.Tag, plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).Last().Tag } : null;
            BattleExit.Result result = Leave(sim, plan, ended, destroyed);
            Assert.True(result.Settled == null && sim.State.TaskForces.Contains(desron) && desron.Ships.Count == (leadSunk ? 2 : 3), "(left as it was)");
            GeoPoint expected = leadSunk ? ended[second.Tag] : GeoPoint.Offset(FarOut, 0, 40);
            Assert.True(GeoPoint.DistanceNm(desron.Position, expected) < 0.01,
                        $"{(leadSunk ? "its lead ship sunk, where the next ended it" : "40 nm north")}: {GeoPoint.DistanceNm(FarOut, desron.Position):0.0} nm, {GeoPoint.BearingDeg(FarOut, desron.Position):0}°");
            Assert.True(desron.Route.Count > 0 && desron.Route[0].Point.Equals(next.Point) && desron.Route[0].IsWaypoint, "its course on: the same next point");
            BattleUnit theirLead = plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).First();
            Assert.True(GeoPoint.DistanceNm(frunze.Position, ended[theirLead.Tag]) < 0.01 && Math.Abs(GeoPoint.DistanceNm(GeoPoint.Offset(FarOut, 90, 60), frunze.Position) - 10) < 1,
                        "the enemy's, where its lead ship ended it");
            Assert.True(plan.GroupsKept.Count == 2 && plan.GroupsKept.Any(k => k.StartsWith("DESRON 15 ")), $"for the log ({string.Join("; ", plan.GroupsKept)})");
        }
        // None read: where it was.
        {
            CampaignSim sim = Calm();
            TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
            Alone(sim, desron, frunze);
            BattlePlan plan = Plan(sim, ContactRanges.OpenSea, desron, frunze);
            var ended = new Dictionary<string, GeoPoint>();
            Ran(plan, desron, 0, 40, ended);
            Ran(plan, frunze, 90, 10, ended);
            Leave(sim, plan, ended, read: false);
            Assert.True(GeoPoint.DistanceNm(desron.Position, FarOut) < 0.01 && plan.GroupsKept.Count == 0, "no positions read: where it was");
        }
    }

    // (0.23) DESRON 15's course south: an automatic turn point 20 nm on, its waypoint 100 nm on. It ran 40 nm south in the
    // battle, past the turn point: it goes on for its waypoint, not back north to the turn point. One it hasn't passed (it ran 5 nm)
    // is kept, and so is a point the player placed, passed or not.
    public static void ATurnPointRunPastInTheBattleIsDropped()
    {
        foreach (var (ran, turnPoint, kept) in new[] { (40.0, true, false), (5.0, true, true), (40.0, false, true) })
        {
            CampaignSim sim = Calm();
            TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
            Alone(sim, desron, frunze);
            GeoPoint turn = GeoPoint.Offset(FarOut, 180, 20), waypoint = GeoPoint.Offset(FarOut, 180, 100);
            desron.Route.Add(new RoutePoint { Point = turn, IsWaypoint = !turnPoint });
            desron.Route.Add(new RoutePoint { Point = waypoint, IsWaypoint = true });
            BattlePlan plan = Plan(sim, ContactRanges.OpenSea, desron, frunze);
            var ended = new Dictionary<string, GeoPoint>();
            Ran(plan, desron, 180, ran, ended);
            Ran(plan, frunze, 90, 0, ended);
            Leave(sim, plan, ended);
            string what = $"{(turnPoint ? "a turn point" : "a waypoint")}, ran {ran:0} nm";
            Assert.True(desron.Route.Count > 0 && desron.Route[0].Point.Equals(kept ? turn : waypoint) && desron.Route.Last().Point.Equals(waypoint),
                        $"{what}: next {GeoPoint.DistanceNm(FarOut, desron.Route[0].Point):0} nm south ({desron.Route.Count} points)");
        }
    }

    // (At sea and clear of land) A lead ship that ended the battle on the heightmap's land (the game's finer coast): its group
    // is put at the nearest open water by sea (a submarine group's 30 m deep), within 20 nm, and its way on to the next point of its
    // course round the land: every leg over water.
    public static void APointOnLandSnapsToSea()
    {
        foreach (string name in new[] { "DESRON 15", "Submarine Flotilla 1" })
        {
            CampaignSim sim = Calm();
            NavGrid nav = TestWorld.Nav;
            // Okinawa's west coast, by Kadena: the shore pixel nearest the sea off it.
            GeoPoint off = new GeoPoint(26.4, 127.6), shore = off;
            for (double d = 0; d < 20 && nav.IsWater(shore); d += 0.2)
                shore = GeoPoint.Offset(off, 90, d);
            Assert.True(!nav.IsWater(shore) && GeoPoint.DistanceNm(off, shore) < 20, "(a point ashore on Okinawa's west coast)");
            TaskForce ours = AtSea(sim, name, GeoPoint.Offset(shore, 270, 30));
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(shore, 270, 80));
            Alone(sim, ours, frunze);
            // A course to the other side of the island, east of it.
            Assert.True(sim.Orders.SetCourse(ours, GeoPoint.Offset(shore, 90, 40), append: false) == null, "(a course to the far side)");
            GeoPoint waypoint = ours.Route.Last(p => p.IsWaypoint).Point;
            BattlePlan plan = Plan(sim, ContactRanges.Coastal, ours, frunze);
            var ended = new Dictionary<string, GeoPoint>();
            Ran(plan, frunze, 270, 0, ended);
            foreach (BattleUnit ship in plan.Units.Where(u => u.TaskForce == ours))
                ended[ship.Tag] = shore;
            Leave(sim, plan, ended);
            int depth = name == "DESRON 15" ? NavGrid.OpenWaterDepthM : NavGrid.SubmarineDepthM;
            Assert.True(nav.IsOpenWater(ours.Position, depth) && GeoPoint.DistanceNm(ours.Position, shore) <= Battles.DeepSearchNm,
                        $"{name}: in open water ({depth} m) within {Battles.DeepSearchNm:0} nm ({GeoPoint.DistanceNm(ours.Position, shore):0.0} nm, {nav.DepthM(ours.Position)} m)");
            Assert.True(ours.Route.Count > 0 && ours.Route.Last(p => p.IsWaypoint).Point.Equals(waypoint), $"{name}: its course on to the same waypoint");
            GeoPoint from = ours.Position;
            foreach (RoutePoint point in ours.Route)
            {
                Assert.True(nav.LineOfSight(from, point.Point, c => !nav.IsWater(c)), $"{name}: each leg over water ({from} to {point.Point})");
                from = point.Point;
            }
        }
    }

    // (0.23.1: against auto-resolve spam the loser withdraws) After an auto-resolved battle with both still afloat the loser goes and
    // they don't meet again for WithdrawHours. ((0.26, 10d F: a defeated unit retreats on the map, a draw
    // pushes nobody back) Now at once (Battles.Retreat): a draw (nothing lost) moves nobody, the quiet keeping them apart as they lie;
    // we lose a ship, only ours retreat (a clear defeat), the enemy holds where it is; the enemy's landing loses one, it retreats and
    // its landing is called off (a beaten landing); it loses two (heavy losses: a rout), it is routed; a draw with it, nobody moves and
    // it keeps on for its base; and a landing's own battle (its approach) now goes by the same rule: beaten, it retreats, called off.)
    public static void AfterAnAutoResolveTheLoserBreaksOff()
    {
        // (The retreat's own test: on for it, Battles.InstantRetreat (on by default again).)
        using IDisposable retreat = RetreatTests.On();
        foreach (string loser in new[] { "none", "blue", "red", "red-light", "draw-landing", "approach" })
        {
            CampaignSim sim = Calm();
            bool isLanding = loser.StartsWith("red") || loser == "draw-landing" || loser == "approach";
            TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
            TaskForce enemy = AtSea(sim, isLanding ? "Amphibious Group" : "Frunze Group", GeoPoint.Offset(FarOut, 90, 50));
            Alone(sim, desron, enemy);
            var landing = new DynamicCampaignMod.Core.AI.InvasionTask { MoverId = enemy.Id, BaseId = "sasebo" };
            if (isLanding)
                sim.AI.Memory("red").Tasks.Add(landing);
            BattlePlan plan = Plan(sim, ContactRanges.OpenSea, desron, enemy);
            if (loser == "approach")
                plan.Engagement.Landing = new Landing { TaskForceId = enemy.Id, BaseId = "sasebo", AttackerSideId = "red", Approach = true };
            var destroyed = new HashSet<string>();
            if (loser == "blue" || loser.StartsWith("red") || loser == "approach")
                destroyed.Add(plan.Units.First(u => u.TaskForce == (loser == "blue" ? desron : enemy) && u.ShipIndex == 1).Tag);
            if (loser == "red")
                destroyed.Add(plan.Units.First(u => u.TaskForce == enemy && u.ShipIndex == 0).Tag);
            GeoPoint ourStart = desron.Position, theirStart = enemy.Position;
            sim.Battles.Apply(plan, destroyed, 2, autoResolved: true);
            double ours = GeoPoint.DistanceNm(ourStart, desron.Position), theirs = GeoPoint.DistanceNm(theirStart, enemy.Position);
            bool weGo = loser == "blue", theyGo = loser.StartsWith("red") || loser == "approach";
            Assert.True((ours > 10) == weGo && (theirs > 10) == theyGo, $"{loser} lost: ours moved {ours:0} nm, theirs {theirs:0} nm");
            // ((30 nm at most) No longer out of contact at once: at most 30 nm, the firm quiet keeping them apart.)
            Assert.True(ours <= Battles.RetreatMostNm + 0.5 && theirs <= Battles.RetreatMostNm + 0.5, $"{loser} lost: 30 nm at most ({ours:0}, {theirs:0})");
            Disengagement quiet = sim.State.Disengaged.FirstOrDefault(d => d.Quiet && d.Holds(desron, enemy));
            Assert.True(quiet != null && quiet.Firm && quiet.Until == sim.State.Now.AddHours(Battles.WithdrawHours), $"{loser} lost: a firm quiet for {Battles.WithdrawHours} h");
            Assert.True(!weGo && !theyGo || sim.State.Messages.Any(m => m.Text.StartsWith("After the battle")), $"{loser} lost: told");
            Assert.True(landing.Homeward == theyGo, $"{loser}: the enemy's landing called off only when beaten ({landing.Homeward})");
            // (Our group never ends on land.)
            Assert.True(!desron.AtSea || sim.Nav.IsNavigable(desron.Position), "at sea");
            if (loser != "none")
                continue;
            // A draw: nobody moves, and the quiet keeps them from meeting again.
            for (int step = 0; step < 18; step++)
            {
                sim.Advance(sim.State.Now.AddMinutes(10));
                Assert.True(!(sim.State.PendingEngagement is Engagement e && e.Contacts.Contains(desron) && e.Contacts.Contains(enemy)), $"no new contact {step * 10 + 10} min after");
            }
        }
    }

    // (0.26, auto-resolve step 7, rule 6) The exchange's own break-offs decide who goes: a draw (nothing lost) where the
    // log has the Frunze Group's ship break off sends the Frunze Group alone; a log where DESRON 15's broke off sends ours, told that it
    // retreats ("broke off"); the quiet between them either way. ((Narrowed) A break-off with its side or group (the log's
    // Share 1); one ship of the Frunze Group retiring alone (Share 0: a damaged ship) is nobody breaking off: ((0.26, 10d F) a draw,
    // nobody moves.))
    public static void AfterAnAutoResolveThoseWhoBrokeOffWithdraw()
    {
        // (The retreat's own test: on for it, Battles.InstantRetreat.)
        using IDisposable retreat = RetreatTests.On();
        foreach (string who in new[] { "red", "blue", "red-alone" })
        {
            CampaignSim sim = Calm();
            TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
            TaskForce enemy = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 50));
            Alone(sim, desron, enemy);
            BattlePlan plan = Plan(sim, ContactRanges.OpenSea, desron, enemy);
            BattleUnit leaver = plan.Units.First(u => u.TaskForce == (who.StartsWith("red") ? enemy : desron));
            var log = new ExchangeLog();
            log.Bands.Add(ExchangeLog.KeyOf(100));
            int id = log.Add(leaver, leaver.SideId, BattleUnitKind.Ship, leaver.UnitIni, null, 60, 0).Id;
            log.Event(ExchangeLog.KeyOf(100), LogEventKind.BrokeOff, id, who == "red-alone" ? 0 : 1);
            GeoPoint ourStart = desron.Position, theirStart = enemy.Position;
            sim.Battles.Apply(plan, new HashSet<string>(), 0.5, autoResolved: true, log: log);
            double ours = GeoPoint.DistanceNm(ourStart, desron.Position), theirs = GeoPoint.DistanceNm(theirStart, enemy.Position);
            Assert.True((ours > 10) == (who == "blue") && (theirs > 10) == (who == "red"), $"{who} broke off: ours moved {ours:0} nm, theirs {theirs:0} nm");
            Assert.True(sim.State.Disengaged.Any(d => d.Quiet && d.Holds(desron, enemy)), $"{who}: the quiet between them");
            if (who == "blue")
                Assert.True(sim.State.Messages.Any(m => m.Text.Contains("DESRON 15 retreats") && m.Text.Contains("(broke off)")), "told: retreats, broke off");
        }
    }

    // (Apart 1 h, and only while they part) After a battle, DESRON 15 and the Frunze Group 60 nm apart don't meet again while they
    // part, nor once an hour is up; either closing on the other by more than 1 nm (the Frunze Group turning back) meets it again at once.
    // Our group near the battle that stayed out of it: the same hour, and the same closing. (Those who fought: a firm hour, closing
    // or not; the player's course at the other ends it.)
    public static void TheQuietAfterABattleIsAnHourWhileTheyPart()
    {
        foreach (bool waitTheHour in new[] { false, true })
        {
            CampaignSim sim = Calm();
            TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 50));
            TaskForce near = AtSea(sim, "Escort Flotilla 2", GeoPoint.Offset(FarOut, 0, 90));
            Alone(sim, desron, frunze, near);
            BattlePlan plan = Plan(sim, ContactRanges.OpenSea, desron, frunze);
            var ended = new Dictionary<string, GeoPoint>();
            Ran(plan, desron, 270, 5, ended);
            Ran(plan, frunze, 90, 5, ended);
            Leave(sim, plan, ended);
            Assert.True(Battles.AfterBattleHours == 1, "an hour");
            DateTime until = sim.State.Now.AddHours(1);
            Disengagement fought = sim.State.Disengaged.FirstOrDefault(d => d.Holds(desron, frunze) && !d.Quiet);
            Assert.True(fought != null && fought.Until == until && Math.Abs(fought.ApartNm - 60) < 0.5, $"those who fought: an hour, from 60 nm ({fought?.ApartNm:0.0})");
            Disengagement quiet = sim.State.Disengaged.FirstOrDefault(d => d.Holds(near, frunze) && d.Quiet);
            Assert.True(quiet != null && quiet.Until == until && Math.Abs(quiet.ApartNm - GeoPoint.DistanceNm(near.Position, frunze.Position)) < 0.01,
                        "ours that stayed out: the same hour, from where they are");
            bool Meet() => sim.Battles.Detect() is Engagement e && e.Contacts.Contains(desron) && e.Contacts.Contains(frunze);
            Assert.True(!Meet(), "apart, 60 nm: no contact");
            GeoPoint at = frunze.Position;
            frunze.Position = GeoPoint.Offset(at, 90, 5);
            Assert.True(!Meet(), "parting: none");
            frunze.Position = GeoPoint.Offset(at, 270, 0.5);
            Assert.True(!Meet(), "0.5 nm nearer: none");
            if (waitTheHour)
            {
                sim.State.Now = until.AddMinutes(-1);
                Assert.True(!Meet(), "a minute before the hour is up: none");
                sim.State.Now = until;
                Assert.True(Meet(), "the hour up: they meet again");
                continue;
            }
            // ((The firm quiet) Closing no longer ends it for those who fought: only the player's own order sending his
            // group at the other (Battles.Reordered, Over).)
            frunze.Position = GeoPoint.Offset(at, 270, 2);
            Assert.True(fought.Firm && !Meet(), "the Frunze Group turned back, 2 nm nearer: still none (the quiet is firm)");
            Assert.True(sim.Missions.Course(desron, frunze.Position, append: false) == null, "(the player sends DESRON 15 at it)");
            Assert.True(Meet(), "his course at it: they meet again at once");
        }
    }

    // (0.23, a player: landing ships aground as the battle began, among islands) Every ship starts in open water at its depth, escorts
    // whose station is shallow at the nearest deep water, off their station: the enemy's landing group among the Korean south-west
    // islands, off Mokpo (before, three of its four ships started in shallow water, the deep water more than 6 nm off by sea), and
    // ours there.
    public static void AFormationNearIslandsStartsEveryShipDeep()
    {
        var islands = new GeoPoint(34.525, 126.125);
        NavGrid nav = TestWorld.Nav;
        GeoPoint? clear = null;
        for (int bearing = 0; bearing < 360 && clear == null; bearing += 30)
            if (nav.IsOpenWater(GeoPoint.Offset(islands, bearing, 45)))
                clear = GeoPoint.Offset(islands, bearing, 45);
        Assert.True(nav.IsNavigable(islands) && !nav.IsOpenWater(islands) && clear != null, "(among the islands off Mokpo, open water 45 nm off)");
        foreach (bool theirs in new[] { true, false })
        {
            CampaignSim sim = Calm();
            TaskForce near = AtSea(sim, theirs ? "Amphibious Group" : "ARG Tarawa", islands);
            TaskForce far = AtSea(sim, theirs ? "DESRON 15" : "Frunze Group", clear.Value);
            Alone(sim, near, far);
            BattlePlan plan = theirs ? Plan(sim, ContactRanges.Coastal, far, near) : Plan(sim, ContactRanges.Coastal, near, far);
            List<BattleUnit> ships = plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine).ToList();
            foreach (BattleUnit ship in ships)
                Assert.True(nav.IsOpenWater(ship.Position, ship.Kind == BattleUnitKind.Submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM),
                            $"{near.Name}: {ship.GroupName} {ship.UnitIni} starts in open water ({nav.DepthM(ship.Position)} m; moved: {string.Join("; ", plan.ShipsMovedAfloat)})");
            Assert.True(plan.ShipsNotAfloat.Count == 0, $"{near.Name}: none left where it was ({string.Join("; ", plan.ShipsNotAfloat)})");
            List<BattleUnit> group = ships.Where(u => u.TaskForce == near).ToList();
            Assert.True(group.Any(u => u.OffStation) && group.Where(u => u.OffStation).All(u => GeoPoint.DistanceNm(u.Position, islands) <= Battles.DeepSearchNm + 10),
                        $"{near.Name}: moved on their own off their stations, to deep water near");
        }
    }

    // The Guide says so, in After a battle: where the groups go on from, and how long they keep apart:
    // an hour after a played battle nobody retreated from, 6 hours after a retreat or any auto-resolve. ((The rewrite) Every start on deep
    // water was cut as detail.) (Those who fought make no contact for the quiet's hours; the jump capped: 20, 30, 30 at most.)
    public static void TheGuideStatesAfterABattle()
    {
        string guide = GuideText.Code();
        Assert.True(!guide.Contains("won't meet again for 3 hours"), "not 3 hours");
        Assert.True(guide.Contains("S(\"After a battle\"") && guide.Contains("each task force carries on from where its lead ship ended it"), "where they go on from");
        // ((The firm quiet) No contact at all between those who fought: 6 hours after an auto-resolved battle or a
        // retreat, 1 after a played one nobody fell back from, unless the player orders a group at one of them.)
        Assert.True(guide.Contains("T(\"An auto-resolved battle, or one a side fell back from\", \"6 hours\")") && guide.Contains("T(\"A played battle nobody fell back from\", \"1 hour\")")
                    && guide.Contains("Unless you order one of your groups at one of them"), "how long they make no contact");
        // ((30 nm at most) The distances from the constants, the rout's port at its own speed.)
        Assert.True(guide.Contains("A minor defeat or a break-off: {Num(Core.Sim.Battles.MinorRetreatNm)} nm. A clear defeat: {Num(Core.Sim.Battles.ClearRetreatNm)} nm. Never more than {Num(Core.Sim.Battles.RetreatMostNm)} nm.")
                    && guide.Contains("then sails into the nearest friendly port at its own speed"), "how far, and the rout");
    }
}
