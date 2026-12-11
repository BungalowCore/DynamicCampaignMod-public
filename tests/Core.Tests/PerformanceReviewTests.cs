using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.22) The alpha's performance fixes: no route searched again and again for nothing
// (F1, F3, F5), the look-out finding every contact a full look finds (F6), the AI's wishes worked out once (F8). The
// times themselves are the harness's (PerfTests), not asserted here.
internal static class PerformanceReviewTests
{
    // The approaches to Sasebo: the first point at sea off the port, the second in an enclosed bay
    // west of Kyushu (a basin of its own on the grid).
    private static readonly GeoPoint OffSasebo = new GeoPoint(31.946, 129.141), InTheBay = new GeoPoint(32.25, 130.35);
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static NavGrid Nav => TestWorld.Nav;

    // A red warship group at sea at `at`, the AI planning nothing, and what its tasks are run with.
    private static (CampaignSim Sim, TaskForce Group, AiContext Context) RedAtSea(GeoPoint at)
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = DateTime.MaxValue;
        ai.Tasks.Clear();
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        var context = new AiContext
        {
            State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Invasions = sim.Invasions, Catalog = sim.Catalog, Ai = ai,
        };
        return (sim, group, context);
    }

    // F1: the grid's basins tell what can be sailed to, without a search.
    public static void SameSeaKnowsAnEnclosedBay()
    {
        int searches = Nav.Searches;
        Assert.True(Nav.SameSea(OffSasebo, OpenSea), "off Sasebo and the Sea of Japan: one sea");
        Assert.True(!Nav.SameSea(OffSasebo, InTheBay), "the bay is a basin of its own");
        Assert.True(Nav.FindPath(OffSasebo, InTheBay) == null && Nav.Searches == searches, "no way into it, and no search for one");
    }

    // F1: a box with a point its group can't sail to holds the box on the others, dropping that point once (one route asked
    // for), not plotting a leg of no length and searching for the bay every step.
    public static void AnUnreachableBoxPointIsDroppedOnce()
    {
        var (_, group, context) = RedAtSea(OffSasebo);
        var box = new LaneTask { MoverId = group.Id, Kind = LaneTask.Approach, Lane = LaneTask.Approach + ":sasebo", Name = "Sasebo", Center = OffSasebo };
        box.Points.AddRange(new[] { OffSasebo, InTheBay });
        int routes = Nav.Routes;
        for (int i = 0; i < 120; i++)
        {
            Assert.True(box.Execute(context), "holding the box");
            Movement.Advance(group, 1 / 60.0);
        }
        Assert.True(box.Points.Count == 1 && box.Points[0].Equals(OffSasebo), $"the bay's point dropped ({box.Points.Count} left)");
        Assert.True(group.Route.Count == 0 && GeoPoint.DistanceNm(group.Position, OffSasebo) < LaneTask.HoldNm, "holding off Sasebo, no leg of no length");
        Assert.True(Nav.Routes - routes <= 1, $"{Nav.Routes - routes} routes asked for in 120 steps");

        // Nothing it can reach: no way there (given up for a while: SideAiState.GaveUpLane), at once.
        var (_, other, otherContext) = RedAtSea(OpenSea);
        var lost = new LaneTask { MoverId = other.Id, Kind = LaneTask.Approach, Lane = LaneTask.Approach + ":bay", Name = "the bay", Center = InTheBay };
        lost.Points.Add(InTheBay);
        Assert.True(!lost.Execute(otherContext) && lost.Failed, "a box it can't reach fails");
    }

    // F1: a course to where a group already is adds no leg and asks for no route.
    public static void ACourseToWhereItIsAddsNoLeg()
    {
        var (sim, group, _) = RedAtSea(OpenSea);
        int routes = Nav.Routes;
        Assert.True(sim.Orders.SetCourse(group, OpenSea, append: false) == null, "ordered");
        Assert.True(group.Route.Count == 0 && Nav.Routes == routes, "already there: nothing to sail");
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(OpenSea, 90, 20), append: false) == null && group.Route.Count == 1, "20 nm on: one leg");
    }

    // F2/F3: in open water a course is the straight leg, found without a search; a course asked for again is the one found
    // before.
    public static void ClearWaterNeedsNoSearch()
    {
        int searches = Nav.Searches;
        GeoPoint to = GeoPoint.Offset(OpenSea, 45, 60);
        List<GeoPoint> path = Nav.FindPath(OpenSea, to);
        Assert.True(path.Count == 2 && path[0].Equals(OpenSea) && path[1].Equals(to), $"the straight leg ({path.Count} points)");
        Assert.True(Nav.Searches == searches, "no search");
        // (Round Kyushu: a search, once.)
        List<GeoPoint> round = Nav.FindPath(OffSasebo, new GeoPoint(31.5, 131.8));
        int after = Nav.Searches;
        List<GeoPoint> again = Nav.FindPath(OffSasebo, new GeoPoint(31.5, 131.8));
        Assert.True(round.Count > 2 && Nav.Searches == after && again.Count == round.Count && again != round, "the route kept, a copy given each time");
    }

    // A station kept for `hours` in steps of `seconds`: the courses plotted for it; of the steps the other was under way, the
    // share the group was too (its course not run out); and, once it has closed up (within a mile of where it should be,
    // `off`), the furthest it was from there.
    private static (int Plots, double UnderWay, double WorstOff) Keep(CampaignSim sim, TaskForce group, TaskForce other, double hours, double seconds, Func<double> off)
    {
        int plots = 0, otherSailing = 0, sailing = 0;
        double worst = 0;
        bool settled = false;
        DateTime aimed = group.Mission.AimedTime, until = sim.State.Now.AddHours(hours);
        while (sim.State.Now < until && group.Mission != null)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddSeconds(seconds));
            if (group.Mission != null && group.Mission.AimedTime != aimed)
            {
                plots++;
                aimed = group.Mission.AimedTime;
            }
            if (other.Route.Count > 0)
            {
                otherSailing++;
                if (group.Route.Count > 0)
                    sailing++;
            }
            settled |= off() <= 1;
            if (settled)
                worst = Math.Max(worst, off());
        }
        return (plots, otherSailing == 0 ? 1 : (double)sailing / otherSailing, worst);
    }

    private static (CampaignSim Sim, TaskForce Desron) Blue(GeoPoint at, Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(edit);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = at;
        desron.Route.Clear();
        return (sim, desron);
    }

    // F3: an escort keeps its station on a convoy under way sailing with it at its pace, its course plotted at most once
    // every ReplanMinutes, at any step: before, it plotted a new course every second or third step (36 %, the same at 1
    // and 10 s), and then (batch 2's first go) it sprinted to its station and waited there, 40 % of the time stopped.
    public static void AnEscortKeepsStationWithoutReplotting()
    {
        foreach (double seconds in new[] { 1.0, 10.0 })
        {
            var (sim, desron) = Blue(OpenSea);
            TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
            convoy.SpeedKnots = 12;
            desron.Position = convoy.Position;
            Assert.True(sim.Missions.Escort(desron, convoy) == null, "escort ordered");
            var (plots, underWay, worst) = Keep(sim, desron, convoy, 2, seconds, () => GeoPoint.DistanceNm(desron.Position, convoy.Position) - Missions.StationNm);
            Console.WriteLine($"        (escort at {seconds} s steps: {plots} courses in 2 h, under way {underWay:P0} of the time the convoy was, at most {worst + Missions.StationNm:0.0} nm off it)");
            Assert.True(plots <= 2 * 60 / Missions.ReplanMinutes + 1, $"{plots} courses in 2 h at {seconds} s steps");
            // (89 % at 3x, at both step sizes.)
            Assert.True(underWay >= 0.88, $"under way {underWay:P0} of the time the convoy was");
            Assert.True(desron.Mission != null && worst <= 1.5, $"on station ({worst + Missions.StationNm:0.0} nm from the convoy at most)");
        }
    }

    // F3: the same for a follower; and once the other holds, it holds on its station.
    public static void AFollowerKeepsStationWithoutReplotting()
    {
        var (sim, desron) = Blue(GeoPoint.Offset(OpenSea, 0, 10));
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(carrier);
        carrier.Position = OpenSea;
        carrier.SpeedKnots = 12;
        Assert.True(sim.Orders.SetCourse(carrier, GeoPoint.Offset(OpenSea, 90, 100), append: false) == null, "(the carrier sails east)");
        Assert.True(sim.Missions.Follow(desron, carrier) == null, "following");
        var (plots, underWay, worst) = Keep(sim, desron, carrier, 2, 1, () => Math.Abs(GeoPoint.DistanceNm(desron.Position, carrier.Position) - Missions.FollowNm));
        Console.WriteLine($"        (follow: {plots} courses in 2 h, under way {underWay:P0} of the time the carrier was, at most {worst:0.0} nm off station)");
        Assert.True(plots <= 2 * 60 / Missions.ReplanMinutes + 1, $"{plots} courses in 2 h");
        Assert.True(underWay >= 0.9, $"under way {underWay:P0} of the time the carrier was");
        Assert.True(worst <= 1.5, $"astern of it ({worst:0.0} nm off station at most)");
        carrier.Route.Clear();
        var (held, _, _) = Keep(sim, desron, carrier, 1, 10, () => 0);
        Assert.True(held <= 2 && desron.Route.Count == 0 && desron.Mission.PaceKnots == 0
                    && Math.Abs(GeoPoint.DistanceNm(desron.Position, carrier.Position) - Missions.FollowNm) <= Missions.ArrivedOnStationNm + 0.1,
                    $"the carrier holding: so does it, on station ({held} courses)");
    }

    // F3: a follower off its station (here 10 nm abeam of it) sails at its own speed to get there, not at the other's pace
    // (by the error along the course alone it counted as on station, even ahead, and closed at 4 kn).
    public static void AFollowerOffStationClosesAtItsOwnSpeed()
    {
        var (sim, desron) = Blue(GeoPoint.Offset(OpenSea, 0, 10));
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(carrier);
        carrier.Position = GeoPoint.Offset(OpenSea, 90, 5);
        carrier.SpeedKnots = 12;
        Assert.True(sim.Orders.SetCourse(carrier, GeoPoint.Offset(OpenSea, 90, 100), append: false) == null, "(the carrier sails east)");
        Assert.True(sim.Missions.Follow(desron, carrier) == null, "following");
        sim.Advance(sim.State.Now.AddSeconds(10));
        Assert.True(Movement.SpeedOf(desron) == desron.SpeedKnots, $"off station: at its own {desron.SpeedKnots:0} kn ({Movement.SpeedOf(desron):0.0} kn)");
        DateTime start = sim.State.Now;
        while (Math.Abs(GeoPoint.DistanceNm(desron.Position, carrier.Position) - Missions.FollowNm) > 1 && sim.State.Now < start.AddHours(2))
            sim.Advance(sim.State.Now.AddSeconds(10));
        double minutes = (sim.State.Now - start).TotalMinutes;
        Assert.True(minutes <= 60, $"on station after {minutes:0} min");
        Console.WriteLine($"        (10 nm abeam: on station after {minutes:0} min)");
    }

    // F3: a follower that breaks away from a contact (Avoid) withdraws at its own speed, not at its pace on station.
    public static void AWithdrawalIsSailedAtOwnSpeed()
    {
        var (sim, desron) = Blue(GeoPoint.Offset(OpenSea, 180, 5), c => c.fogOfWar = false);
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(carrier);
        carrier.Position = OpenSea;
        carrier.SpeedKnots = 12;
        Assert.True(sim.Orders.SetCourse(carrier, GeoPoint.Offset(OpenSea, 90, 100), append: false) == null, "(the carrier sails east)");
        Assert.True(sim.Missions.Follow(desron, carrier) == null, "following");
        Keep(sim, desron, carrier, 0.5, 10, () => 0);
        Assert.True(desron.Mission.PaceKnots > 0 && Movement.SpeedOf(desron) < desron.SpeedKnots, $"on station at the carrier's pace ({Movement.SpeedOf(desron):0.0} kn)");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(desron.Position, 180, 30);
        frunze.Route.Clear();
        // ((1.0.4 contact rings, S3: no Avoid in a contact they opened) Frunze Group on Close, so that the contact is his to avoid.)
        frunze.Ring = ContactRing.Close;
        bool broke = false;
        for (int i = 0; i < 30 && !broke; i++)
        {
            sim.State.NextId();   // (another contact id: another roll)
            Engagement contact = sim.Battles.Detect();
            Assert.True(contact != null, "contact");
            broke = sim.Battles.Avoid(contact);
            sim.State.PendingEngagement = null;
        }
        Assert.True(broke && desron.Route.Count > 0, "broke away");
        GeoPoint from = desron.Position;
        sim.Advance(sim.State.Now.AddMinutes(6));
        // ((Rework A) Its map speed over Movement.ShipMapFactor: its own knots.)
        double knots = GeoPoint.DistanceNm(from, desron.Position) / 0.1 / Movement.ShipMapFactor;
        Assert.True(Math.Abs(knots - desron.SpeedKnots) < 0.5 && desron.Mission?.PaceKnots == 0, $"withdrew at {knots:0.0} kn (its own {desron.SpeedKnots:0})");
    }

    // F5: an interception whose target has moved in open water turns its last leg to it, without a search; one that has
    // reached where it aimed doesn't plot a course to where it is, step after step.
    public static void AnInterceptionReaimsItsLastLeg()
    {
        var (sim, group, context) = RedAtSea(OpenSea);
        TaskForce target = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(target);
        target.Position = GeoPoint.Offset(OpenSea, 90, 150);
        target.Route.Clear();
        context.Locate = (side, id) => (GeoPoint?)sim.State.TaskForces.First(t => t.Id == id).Position;
        var chase = new InterceptTask { MoverId = group.Id, TargetId = target.Id, Why = "test", Since = sim.State.Now };
        Assert.True(chase.Execute(context) && group.Route.Count > 0, "chasing");
        int searches = Nav.Searches, routes = Nav.Routes;
        target.Position = GeoPoint.Offset(target.Position, 0, 40);
        Assert.True(chase.Execute(context), "chasing on");
        Assert.True(group.Route[group.Route.Count - 1].Point.Equals(target.Position) && Nav.Searches == searches && Nav.Routes == routes,
                    "its last leg turned to the target, no route asked for");
        // There, the target still: nothing more to plot.
        group.Position = target.Position;
        group.Route.Clear();
        routes = Nav.Routes;
        for (int i = 0; i < 30; i++)
            Assert.True(chase.Execute(context), "waiting on it");
        Assert.True(Nav.Routes == routes, $"{Nav.Routes - routes} routes asked for while there");
    }

    // F5: a re-aim doesn't double back (the target come back past its course's last turn: a new course), and a chase never
    // ends in a port of its own near the target (Orders.Reaim: enterPort false).
    public static void AReaimNeitherDoublesBackNorEntersPort()
    {
        var (sim, group, _) = RedAtSea(OpenSea);
        GeoPoint turn = GeoPoint.Offset(OpenSea, 90, 30);
        group.Route.Add(new RoutePoint { Point = turn });
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(OpenSea, 90, 60), IsWaypoint = true });
        GeoPoint behind = GeoPoint.Offset(OpenSea, 270, 20);
        Assert.True(sim.Orders.Reaim(group, behind) == null, "aimed again");
        Assert.True(group.Route.All(p => !p.Point.Equals(turn)) && group.Route[group.Route.Count - 1].Point.Equals(behind), "a new course, not out to the turn and back");

        GeoPoint vladivostok = sim.State.Position(sim.State.Definition.Base("vladivostok"));
        Assert.True(Nav.TrySnapToSea(GeoPoint.Offset(vladivostok, 180, 8), out GeoPoint offPort), "(at sea off Vladivostok)");
        group.Position = GeoPoint.Offset(vladivostok, 180, 60);
        group.Route.Clear();
        Assert.True(sim.Orders.Reaim(group, offPort) == null && group.DestinationPortId == null
                    && GeoPoint.DistanceNm(group.Route[group.Route.Count - 1].Point, offPort) < 0.1, "a target off its own port: chased at sea, not into port");
    }

    // F6: the look-out (Battles.Lookout) finds every contact a full look finds, step by step, the same: two campaigns side by
    // side, one with it and one without, three days of steps of 60 s, then 1 s, then 10 min, their contacts fought the same.
    public static void TheLookoutMissesNoContact()
    {
        CampaignSim with = PerfTests.RealCampaign(), without = PerfTests.RealCampaign();
        without.Battles.Lookout = false;
        int contacts = 0;
        foreach (var (seconds, hours) in new[] { (60.0, 48.0), (1.0, 1.0), (600.0, 24.0) })
        {
            DateTime until = with.State.Now.AddHours(hours);
            while (with.State.Now < until)
            {
                DateTime next = with.State.Now.AddSeconds(seconds);
                with.Advance(next);
                without.Advance(next);
                Engagement a = with.State.PendingEngagement, b = without.State.PendingEngagement;
                Assert.True(with.State.Now == without.State.Now, "in step");
                Assert.True((a == null) == (b == null) && (a == null || a.Id == b.Id && a.Contacts.Select(m => m.Id).SequenceEqual(b.Contacts.Select(m => m.Id))),
                            $"{with.State.Now:MM-dd HH:mm:ss}: {Describe(a)} with the look-out, {Describe(b)} without");
                if (a == null)
                    continue;
                contacts++;
                PerfTests.AutoResolveContact(with);
                PerfTests.AutoResolveContact(without);
            }
        }
        Assert.True(contacts > 0, "contacts made");
        Console.WriteLine($"        ({contacts} contacts, the same)");
    }

    private static string Describe(Engagement e) => e == null ? "no contact" : $"contact {e.Id} ({string.Join(", ", e.Contacts.Select(m => m.Name))})";

    // F6: a group that turns up within contact range between two looks, however it got there (a sortie, a launch, moved
    // by a battle), is met at the next look.
    public static void TheLookoutSeesAGroupThatJumped()
    {
        var (sim, desron) = Blue(OpenSea, c => c.fogOfWar = false);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 600);
        frunze.Route.Clear();
        Assert.True(sim.Battles.Detect() == null && sim.Battles.Detect() == null, "far apart: no contact");
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 30);
        Assert.True(sim.Battles.Detect()?.Contacts.Contains(desron) == true, "moved within range: contact at once");
    }

    // ((Rework P2: the AI no longer builds ships or aircraft) F8's wishes, worked out once, went with the AI's orders.)
}
