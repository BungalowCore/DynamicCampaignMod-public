using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The 0.22 release's hardening fixes (the chaos test and the architecture audit): the clock through a battle, the
// simulation's steps, captures while forces are on their way, avoided contacts taken up again, older saves, the state's
// invariants.
internal static class HardeningTests
{
    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // A flight of two F-15s of Kadena's 18th TFW in the air.
    private static Flight Eagles(CampaignSim sim, string callsign = "Eagle 1")
    {
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        PendingFlight pending = sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, callsign, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        for (int i = 0; i < 3 && !sim.State.Flights.Any(f => f.Name == callsign); i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Flight flight = sim.State.Flights.FirstOrDefault(f => f.Name == callsign);
        Assert.True(flight != null, "(the flight is up)");
        return flight;
    }

    // --- The clock (0.22: the campaign map's time moving during and after a battle) -------------------

    // A battle, fought or auto-resolved, leaves the campaign clock where it was: a landing's hold off a port doesn't run out
    // for the hours of a battle fought elsewhere, nor an order's deadline.
    public static void ABattleLeavesTheClockAlone()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = Group(sim, "ARG Tarawa"), eastSea = Group(sim, "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 4001, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.State.PendingEngagement = engagement;
        DateTime before = sim.State.Now;
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, sim.Catalog, 7);
        sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage);
        Assert.True(sim.State.Now == before, $"auto-resolved, {outcome.Hours:0.0} h: the clock stays");
        Assert.True(sim.State.Reports.Last().Hours == outcome.Hours, "the report keeps how long it lasted");
        Assert.True(sim.State.PendingEngagement == null, "the contact is over");
        Assert.True(sim.State.Disengaged.Any(d => d.Holds(tarawa, eastSea) && d.Until == before.AddHours(Battles.AfterBattleHours)),
            "those who fought part for AfterBattleHours from now");
    }

    // --- Steps (0.22: at most a minute of campaign time each) ---------------------------------------------------------

    // A frame's time in steps of MaxStepSeconds at most, MaxStepsPerFrame of them: a long one isn't caught up; nothing is
    // stepped while the game is paused but a merge that can't be called off; a frame's fraction of a millisecond isn't lost.
    public static void FramesAreSteppedAMinuteAtATime()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        DateTime start = sim.State.Now;
        Assert.True(sim.Run(1000) == 17 && sim.State.Now == start.AddSeconds(1000), $"1,000 s in 17 steps ({sim.State.Now - start})");
        DateTime next = sim.State.Now;
        Assert.True(sim.Run(100000) == CampaignSim.MaxStepsPerFrame && sim.State.Now == next.AddSeconds(CampaignSim.MaxStepsPerFrame * CampaignSim.MaxStepSeconds),
            "a hitch of a day is taken as half an hour");

        sim.State.PendingMerge = new PendingMerge { FromId = 999998, IntoId = 999999 };
        next = sim.State.Now;
        Assert.True(sim.Run(0) == 0 && sim.State.Now == next, "paused: no step");
        Assert.True(sim.State.PendingMerge == null, "paused: a merge of groups gone is still called off");

        next = sim.State.Now;
        int stepped = 0;
        for (int i = 0; i < 1000; i++)
            stepped += sim.Run(0.0035);
        // (Audit M01) In steps of MinStepSeconds at least: 3 of them, the last half second kept for the next.
        Assert.True(stepped == 3 && Math.Abs((sim.State.Now - next).Ticks + sim.PendingSeconds * TimeSpan.TicksPerSecond - 35000000L) <= 1,
            $"1,000 frames of 3.5 ms make 3.5 s in 3 steps ({stepped} steps, {(sim.State.Now - next).TotalMilliseconds} ms + {sim.PendingSeconds:0.000} s kept)");
        Assert.True(sim.State.Now - next >= TimeSpan.FromSeconds(3) && sim.PendingSeconds < CampaignSim.MinStepSeconds, "no step shorter than MinStepSeconds");
    }

    // (Audit M01) Frames shorter than MinStepSeconds are kept, not stepped one by one; a contact stopping the clock drops
    // what was kept; the same steps come of the same frames.
    public static void ShortFramesWaitForAMinimumStep()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        DateTime start = sim.State.Now;
        Assert.True(sim.Run(0.4) == 0 && sim.Run(0.4) == 0 && sim.State.Now == start, "0.8 s: no step yet");
        Assert.True(sim.Run(0.4) == 1 && Math.Abs((sim.State.Now - start).Ticks - 12000000L) <= 1 && sim.PendingSeconds < 1e-6, "1.2 s: one step of all of it");
        sim.Run(0.5);
        Assert.True(Math.Abs(sim.PendingSeconds - 0.5) < 1e-6, "half a second kept");
        sim.Held = true;
        Assert.True(sim.Run(0.2) == 0 && sim.PendingSeconds == 0, "the clock held: what was kept dropped");
        sim.Held = false;
        DateTime held = sim.State.Now;
        Assert.True(sim.Run(0.9) == 0 && sim.State.Now == held, "nothing carried over the hold");
    }

    // A frame's steps stop once they have taken FrameBudgetSeconds of real time (a slow machine at high compression: each
    // frame asked for more steps than the last, and the game crawled); the rest is dropped, and one step always runs.
    public static void FramesStopAtTheirRealTimeBudget()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        // A clock that moves 5 ms each time it is read: the budget (8 ms) is spent after the second step.
        double wall = 0;
        sim.WallClock = () => wall += 0.005;
        DateTime start = sim.State.Now;
        Assert.True(sim.Run(1800) == 2 && sim.State.Now == start.AddSeconds(2 * CampaignSim.MaxStepSeconds), $"two steps of a minute ({sim.State.Now - start})");
        // A step slower than the whole budget: still one a frame.
        sim.WallClock = () => wall += 1;
        start = sim.State.Now;
        Assert.True(sim.Run(1800) == 1 && sim.State.Now == start.AddSeconds(CampaignSim.MaxStepSeconds), "one step whatever it costs");
        // No clock: every step the frame may take.
        sim.WallClock = null;
        Assert.True(sim.Run(1800) == CampaignSim.MaxStepsPerFrame, "no budget without a clock");
    }

    // Two groups closing at high time compression meet within a minute of their crossing into contact range, the clock
    // stopping there (the rest of the frame isn't run), not a whole frame later on the far side of each other.
    public static void ContactIsFoundWithinAStep()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Group(sim, "DESRON 15"), frunze = Group(sim, "Frunze Group");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t != frunze);
        var sea = new GeoPoint(30.0, 140.0);
        foreach (TaskForce taskForce in new[] { desron, frunze })
            sim.Orders.Sortie(taskForce);
        desron.Position = sea;
        frunze.Position = GeoPoint.Offset(sea, 90, 160);
        sim.Orders.SetCourse(desron, GeoPoint.Offset(sea, 90, 400), append: false);
        sim.Orders.SetCourse(frunze, GeoPoint.Offset(sea, 270, 400), append: false);
        DateTime start = sim.State.Now;
        for (int frame = 0; frame < 20 && sim.State.PendingEngagement == null; frame++)
            sim.Run(1800);
        Engagement contact = sim.State.PendingEngagement;
        Assert.True(contact != null, "contact");
        double apart = GeoPoint.DistanceNm(desron.Position, frunze.Position);
        // ((Rework A) Within the step they close in: at 6x on the map some 5 nm a minute, 2 nm before.)
        double closing = (Movement.MapKnots(desron) + Movement.MapKnots(frunze)) * CampaignSim.MaxStepSeconds / 3600;
        Assert.True(apart <= contact.Ranges.ContactNm && apart >= contact.Ranges.ContactNm - Math.Max(2, closing), $"made at the contact range, {apart:0.0} nm apart (closing {closing:0.0} nm a step)");
        Assert.True((sim.State.Now - start).TotalSeconds % 1800 != 0, "the clock stopped within the frame");
    }

    // --- Captures while forces are on their way -------------------------------------------------------------------------

    // A group sailing home to a port the enemy takes meanwhile turns for another of ours; one that reaches a port no longer
    // ours doesn't enter it; one left in such a port (an older save) puts to sea.
    public static void APortTakenOnTheWayIsNotEntered()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Group(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        Assert.True(sim.Orders.SetCourse(desron, sim.State.Position(sim.State.Base("kure")), append: false) == null && desron.DestinationPortId == "kure", "(sailing for Kure)");
        sim.Invasions.Capture(sim.State.Base("kure"), "red", new List<GroundUnit>());
        Assert.True(desron.DestinationPortId != "kure" && desron.Route.Count > 0, $"turned for another port ({desron.DestinationPortId})");
        Assert.True(sim.State.Feed.Any(m => m.MoverId == desron.Id && m.Text.Contains("enemy hands")), "and told");

        // Arriving at a port taken (the capture after its course was set again, say): not entered.
        sim.Invasions.Capture(sim.State.Base("maizuru"), "red", new List<GroundUnit>());
        desron.DestinationPortId = "maizuru";
        desron.Position = sim.State.Position(sim.State.Base("maizuru"));
        desron.Route.Clear();
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(desron.AtSea && desron.DestinationPortId != "maizuru", "at Maizuru, now the enemy's: not entered");

        // A group in a port its side doesn't hold puts to sea.
        TaskForce kitty = Group(sim, "CVBG Kitty Hawk");
        Assert.True(!kitty.AtSea, "(Kitty Hawk in port)");
        string port = kitty.PortId;
        sim.State.BaseOwner[port] = "red";
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(!sim.State.TaskForces.Contains(kitty) || kitty.AtSea, $"it doesn't stay in {port}, the enemy's");
    }

    // A port of ours no ship can reach (Chinhae moved inland, beyond any sea), the nearest: a group turned away from a port
    // lost, or escaping one taken, sails for the next one it can reach (0.22: only the nearest was tried, the group held
    // where it was, or was lost, though another port lay open).
    public static void AnUnreachablePortIsPassedOver()
    {
        var inland = new GeoPoint(34.5, 113.5);
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            BaseDefinition chinhae = c.bases.First(b => b.id == "chinhae");
            chinhae.lat = inland.Lat;
            chinhae.lon = inland.Lon;
        });
        Assert.True(sim.Nav.FindPath(new GeoPoint(34.0, 122.0), inland) == null, "(Chinhae can't be reached)");
        // Ours besides: Yokosuka, then Subic Bay.
        void OnlyOurs(params string[] kept)
        {
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue" && !kept.Contains(b.id)))
                sim.State.BaseOwner[b.id] = "red";
        }

        // At sea in the Yellow Sea, bound for a port lost: Chinhae nearest, Yokosuka next.
        TaskForce desron = Group(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(34.0, 122.0);
        desron.Route.Clear();
        OnlyOurs("chinhae", "yokosuka", "subic_bay");
        Assert.True(GeoPoint.DistanceNm(desron.Position, inland) < GeoPoint.DistanceNm(desron.Position, sim.State.Position(sim.State.Base("yokosuka"))),
            "(Chinhae is the nearest)");
        sim.Invasions.Reroute(desron, sim.State.Base("kure"));
        Assert.True(desron.DestinationPortId == "yokosuka" && desron.Route.Count > 0, $"rerouted to Yokosuka ({desron.DestinationPortId})");

        // In Yokosuka when it is taken: Chinhae nearest of the naval bases left, Subic Bay next.
        TaskForce kitty = Group(sim, "CVBG Kitty Hawk");
        Assert.True(!kitty.AtSea && kitty.PortId == "yokosuka", $"(Kitty Hawk in Yokosuka: {kitty.PortId})");
        sim.State.BaseOwner["yokosuka"] = "red";
        GeoPoint yokosuka = sim.State.Position(sim.State.Base("yokosuka"));
        Assert.True(GeoPoint.DistanceNm(yokosuka, inland) < GeoPoint.DistanceNm(yokosuka, sim.State.Position(sim.State.Base("subic_bay"))), "(Chinhae is the nearest)");
        sim.Invasions.Update();
        Assert.True(sim.State.TaskForces.Contains(kitty) && kitty.AtSea && kitty.DestinationPortId == "subic_bay",
            $"escaped for Subic Bay ({kitty.DestinationPortId}), not lost");
    }

    // A flight going home to a field the enemy has taken meanwhile turns for another of ours; it lands there, its weapons
    // into our stocks.
    public static void AFlightHomeToAFieldTakenDiverts()
    {
        CampaignSim sim = TestWorld.NewSim();
        Flight eagle = Eagles(sim);
        sim.Air.ReturnToBase(eagle, "test", "kadena");
        Assert.True(eagle.Returning && eagle.LandingBaseId == "kadena", "(home to Kadena)");
        sim.Invasions.Capture(sim.State.Base("kadena"), "red", new List<GroundUnit>());
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(eagle.LandingBaseId != "kadena" && sim.State.OwnerOf(eagle.LandingBaseId) == "blue", $"diverted ({eagle.LandingBaseId})");
        for (int step = 0; step < 6 * 8 && sim.State.Flights.Contains(eagle); step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(!sim.State.Flights.Contains(eagle), "landed");
        Assert.True(sim.State.Squadrons.Where(s => s.SideId == "blue").SelectMany(s => s.Airframes).Count(a => a.UnitIni == "usaf_f-15c") == 12, "both F-15s still ours");
        Assert.True(!sim.State.Squadrons.Any(s => s.BaseId == "kadena" && s.SideId == "blue"), "none of ours at Kadena");
    }

    // A side's last airfield taken with its flights in the air and others arming: they are lost with their squadron, and
    // the simulation runs on (0.22: a flight whose squadron was gone stopped it every frame).
    public static void TheLastAirfieldTakenTakesItsFlights()
    {
        CampaignSim sim = TestWorld.NewSim();
        Flight eagle = Eagles(sim);
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        PendingFlight arming = sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 2", launchWhenReady: false, out _);
        Assert.True(arming != null, "(two more arming)");
        foreach (BaseDefinition field in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.id != "kadena" && sim.State.OwnerOf(b.id) == "blue"))
            sim.State.BaseOwner[field.id] = "red";
        sim.Invasions.Capture(sim.State.Base("kadena"), "red", new List<GroundUnit>());
        Assert.True(!sim.State.Squadrons.Contains(eagles) && !sim.State.Flights.Contains(eagle) && !sim.State.PendingFlights.Contains(arming),
            "the squadron, its flight and its arming aircraft are gone");
        Assert.True(sim.State.Feed.Any(m => m.Level == MessageLevel.Alert && m.Text.Contains("18th TFW")), "told as an alert");
        for (int step = 0; step < 12; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        List<string> problems = StateInvariants.Check(sim.State).Where(p => !p.Contains("held by no one")).ToList();
        Assert.True(!problems.Any(p => p.Contains("squadron")), $"no flight of a squadron gone: {string.Join("; ", problems)}");
    }

    // --- Avoided contacts: what a group was doing is taken up again ---------------------------------------------------

    // Our group sailing for port, and a transport on its way to its field, break away from the enemy; once their withdrawal
    // is flown they take up their course again (0.22: they stopped there for good).
    public static void AfterBreakingAwayTheCourseIsTakenUp()
    {
        for (int id = 1; id <= 50; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            TaskForce desron = Group(sim, "DESRON 15"), frunze = Group(sim, "Frunze Group");
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t != frunze);
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            var sea = new GeoPoint(30.0, 140.0);
            sim.Orders.Sortie(desron);
            sim.Orders.Sortie(frunze);
            desron.Position = sea;
            Assert.True(sim.Orders.SetCourse(desron, sim.State.Position(sim.State.Base("yokosuka")), append: false) == null && desron.DestinationPortId == "yokosuka",
                "(sailing for Yokosuka)");
            // The enemy south of it, the port north: the way on leads away from it.
            frunze.Position = GeoPoint.Offset(sea, 180, 60);
            frunze.Route.Clear();
            Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
            var lift = new Flight
            {
                Id = sim.State.NextId(), Name = "Lift 1", SideId = "blue", Nation = "US", SquadronId = eagles.Id, UnitIni = "usaf_c-141", LoadoutName = "Transport",
                Position = GeoPoint.Offset(sea, 270, 20), SpeedKnots = 430, FuelNm = 2500, MaxFuelNm = 2500,
                Airlift = new AirliftLoad { ToBaseId = "kadena", FieldId = "kadena", Airframes = 1 },
            };
            sim.State.Flights.Add(lift);
            sim.Orders.SetCourse(lift, sim.State.Position(sim.State.Base("kadena")), append: false);
            var contact = new Engagement
            {
                Id = id, Point = GeoPoint.Midpoint(desron.Position, frunze.Position), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red",
                Ranges = ContactRanges.OpenSea,
            };
            contact.Contacts.Add(desron);
            contact.Contacts.Add(lift);
            contact.Contacts.Add(frunze);
            sim.State.PendingEngagement = contact;
            if (!sim.Battles.Avoid(contact))
                continue;
            Withdrawal ours = sim.State.Withdrawals.FirstOrDefault(w => w.MoverId == desron.Id), its = sim.State.Withdrawals.FirstOrDefault(w => w.MoverId == lift.Id);
            Assert.True(ours?.PortId == "yokosuka" && its?.AirliftFieldId == "kadena", "what they were doing is kept");
            Assert.True(desron.DestinationPortId == null && GeoPoint.DistanceNm(desron.Route.Last().Point, ours.WithdrawTo) < 0.5, "(withdrawing)");

            // Their withdrawals flown.
            desron.Position = ours.WithdrawTo;
            desron.Route.Clear();
            lift.Position = its.WithdrawTo;
            lift.Route.Clear();
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(desron.DestinationPortId == "yokosuka" && desron.Route.Count > 0, "the group sails on for Yokosuka");
            Assert.True(lift.Route.Count > 0 && GeoPoint.DistanceNm(lift.Route.Last().Point, sim.State.Position(sim.State.Base("kadena"))) < 1,
                "the transport flies on for Kadena");
            Assert.True(sim.State.Withdrawals.Count == 0, "nothing left to take up");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // A group breaking away a second time while still withdrawing keeps what it was doing before the first: it sails on for
    // its port in the end (0.22: the second withdrawal took the first one's leg for its course, and the port was lost).
    public static void BreakingAwayTwiceKeepsTheFirstIntent()
    {
        for (int id = 1; id <= 50; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            TaskForce desron = Group(sim, "DESRON 15"), frunze = Group(sim, "Frunze Group");
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t != frunze);
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            var sea = new GeoPoint(30.0, 140.0);
            sim.Orders.Sortie(desron);
            sim.Orders.Sortie(frunze);
            desron.Position = sea;
            Assert.True(sim.Orders.SetCourse(desron, sim.State.Position(sim.State.Base("yokosuka")), append: false) == null, "(sailing for Yokosuka)");
            frunze.Position = GeoPoint.Offset(sea, 180, 60);
            frunze.Route.Clear();
            Engagement Contact(int engagementId)
            {
                var contact = new Engagement
                {
                    Id = engagementId, Point = GeoPoint.Midpoint(desron.Position, frunze.Position), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red",
                    Ranges = ContactRanges.OpenSea,
                };
                contact.Contacts.Add(desron);
                contact.Contacts.Add(frunze);
                sim.State.PendingEngagement = contact;
                return contact;
            }
            if (!sim.Battles.Avoid(Contact(id)))
                continue;
            GeoPoint firstEnd = sim.State.Withdrawals.Single(w => w.MoverId == desron.Id).WithdrawTo;

            // Halfway through its withdrawal, the enemy upon it again (south of it): it breaks away again.
            desron.Position = GeoPoint.Midpoint(desron.Position, firstEnd);
            frunze.Position = GeoPoint.Offset(desron.Position, 180, 30);
            bool again = false;
            for (int second = 1000; second < 1050 && !again; second++)
                again = sim.Battles.Avoid(Contact(second));
            Assert.True(again, "(broke away again)");
            Withdrawal kept = sim.State.Withdrawals.Single(w => w.MoverId == desron.Id);
            Assert.True(kept.PortId == "yokosuka", $"its port kept ({kept.PortId})");
            Assert.True(!kept.Course.Any(p => GeoPoint.DistanceNm(p, firstEnd) < 0.5), "the first withdrawal's end is not taken for its course");
            Assert.True(GeoPoint.DistanceNm(kept.WithdrawTo, firstEnd) > 0.5 && GeoPoint.DistanceNm(desron.Route.Last().Point, kept.WithdrawTo) < 0.5,
                "it withdraws to where the second withdrawal ends");

            // That withdrawal flown: on for Yokosuka.
            desron.Position = kept.WithdrawTo;
            desron.Route.Clear();
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(desron.DestinationPortId == "yokosuka" && desron.Route.Count > 0, $"the group sails on for Yokosuka ({desron.DestinationPortId})");
            Assert.True(sim.State.Withdrawals.Count == 0, "nothing left to take up");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // A group on a mission keeps its withdrawal course while it withdraws: the mission doesn't plot its own over it (0.22:
    // a landing's hold, a follow or an escort did, at once).
    public static void AMissionWaitsForTheWithdrawal()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Group(sim, "DESRON 15"), kitty = Group(sim, "CVBG Kitty Hawk"), frunze = Group(sim, "Frunze Group");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t != frunze);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        var sea = new GeoPoint(30.0, 140.0);
        foreach (TaskForce t in new[] { desron, kitty, frunze })
            sim.Orders.Sortie(t);
        kitty.Position = sea;
        kitty.Route.Clear();
        desron.Position = GeoPoint.Offset(sea, 0, 20);
        desron.Route.Clear();
        frunze.Position = GeoPoint.Offset(sea, 0, 600);
        frunze.Route.Clear();
        Assert.True(sim.Missions.Follow(desron, kitty) == null, "(following Kitty Hawk)");
        GeoPoint away = GeoPoint.Offset(desron.Position, 90, 60);
        Assert.True(sim.Orders.SetCourse(desron, away, append: false) == null, "(a withdrawal course)");
        GeoPoint end = desron.Route.Last().Point;
        sim.State.Disengaged.Add(new Disengagement { A = desron.Id, B = frunze.Id, Until = sim.State.Now.AddHours(6), Quiet = true, CloseNm = 40, WithdrawingId = desron.Id, WithdrawTo = end });
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(desron.Mission != null && desron.Route.Count > 0 && GeoPoint.DistanceNm(desron.Route.Last().Point, end) < 0.5, "still on its withdrawal");
    }

    // A follow plots its course again at most every Missions.ReplanMinutes, however its station moves (0.22: every mile,
    // each a sea route worked out).
    public static void AMovingAimIsPlottedAtMostEveryFewMinutes()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Group(sim, "DESRON 15"), kitty = Group(sim, "CVBG Kitty Hawk");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        var sea = new GeoPoint(39.5, 134.5);
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(kitty);
        kitty.Position = sea;
        desron.Position = GeoPoint.Offset(sea, 180, 30);
        desron.Route.Clear();
        sim.Orders.SetCourse(kitty, GeoPoint.Offset(sea, 90, 200), append: false);
        Assert.True(sim.Missions.Follow(desron, kitty) == null, "(following)");
        var aims = new HashSet<DateTime>();
        for (int minute = 0; minute < 30; minute++)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            aims.Add(desron.Mission.AimedTime);
        }
        Assert.True(aims.Count <= 30 / Missions.ReplanMinutes + 1, $"plotted {aims.Count} times in 30 minutes");
        Assert.True(GeoPoint.DistanceNm(desron.Position, kitty.Position) < 30, "and it closes on the carrier");
    }

    // --- Groups and squadrons -------------------------------------------------------------------------------------------

    // Ships split off a group are in its disengagements (a battle just fought, a contact avoided): the same enemy isn't met
    // again at once because they formed a new group.
    public static void ASplitGroupKeepsItsDisengagements()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Group(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        DateTime until = sim.State.Now.AddHours(3);
        sim.State.Disengaged.Add(new Disengagement { A = desron.Id, B = 777, Until = until, Quiet = true, CloseNm = 40 });
        sim.State.Disengaged.Add(new Disengagement { A = 778, B = desron.Id, Until = until });
        var (split, refused) = sim.Orders.SplitAtSea(desron, new[] { 1 }, "Detached");
        Assert.True(split != null, $"(split: {refused})");
        Assert.True(sim.State.Disengaged.Any(d => d.A == split.Id && d.B == 777 && d.Until == until && d.Quiet && d.CloseNm == 40), "the quiet one");
        Assert.True(sim.State.Disengaged.Any(d => d.A == 778 && d.B == split.Id && d.Until == until && !d.Quiet), "and the one after a battle");
    }

    // Aircraft are armed only at a field their side holds; ships formed into a group only in a port their side holds.
    public static void OnlyOurBasesTakeOurOrders()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.State.BaseOwner["kadena"] = "red";
        Assert.True(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 9", launchWhenReady: false, out string refused) == null && refused != null,
            $"not armed at a field the enemy holds ({refused})");
        TaskForce kitty = Group(sim, "CVBG Kitty Hawk");
        sim.State.BaseOwner[kitty.PortId] = "red";
        Assert.True(sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (kitty, kitty.Ships.Count - 1) }, "New") == null, "no group formed in a port the enemy holds");
    }

    // --- Older saves ------------------------------------------------------------------------------------------------------

    // A base campaign.json has gained since a save was written is given to its side, with the stocks, stock target and
    // garrison a new campaign gives it, and the player is told (0.22: nobody held it, and the campaign couldn't be won).
    public static void AnOlderSaveGetsTheNewBases()
    {
        CampaignSim old = TestWorld.NewSim();
        CampaignState state = old.State;
        foreach (var dictionary in new System.Collections.IDictionary[] { state.BaseOwner, state.Stocks, state.Targets, state.Garrisons })
            dictionary.Remove("wake");
        var sim = new CampaignSim(state, old.Nav, old.Catalog);
        Assert.True(sim.State.OwnerOf("wake") == "blue", "Wake is blue's");
        Assert.True(sim.State.TargetOf("wake").JetFuelT > 0 && sim.State.Stocks.ContainsKey("wake") && sim.State.GarrisonOf("wake") > 0, "with its stocks, target and garrison");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("Wake Island")), "and the player is told");
        Assert.True(StateInvariants.Check(sim.State).Count == 0, string.Join("; ", StateInvariants.Check(sim.State)));
    }

    // --- The state's invariants -----------------------------------------------------------------------------------------

    // Two days of a campaign with the fog of war and the AI at work: every invariant holds (stocks and fuel never below
    // nothing, every ship in one group, every airframe in one squadron, no flight of a squadron gone).
    public static void InvariantsHoldOverTwoDays()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        for (int step = 0; step < 2 * 24 * 6; step++)
        {
            if (sim.State.PendingEngagement != null)
                sim.Battles.Avoid(sim.State.PendingEngagement);
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        List<string> problems = StateInvariants.Check(sim.State);
        Assert.True(problems.Count == 0, string.Join("; ", problems));
        var stock = new BaseStock();
        stock.Add("sam", 3);
        stock.Add("sam", -5);
        Assert.True(stock.AmmoOf("sam") == 0, "a stock never goes below nothing");
    }

    // --- Memory that only grew ---------------------------------------------------------------------------------------

    // The AI forgets what it gave up, failed at or struck once the respite is over, and the reports kept are the newest
    // Battles.ReportsKept.
    public static void OldMemoryIsLetGo()
    {
        CampaignSim sim = TestWorld.NewSim();
        DynamicCampaignMod.Core.AI.SideAiState ai = sim.AI.Memory("red");
        ai.GaveUpChase["1:2"] = sim.State.Now.AddHours(-48);
        ai.Struck[5] = sim.State.Now.AddDays(-1);
        ai.HomeFailed[6] = sim.State.Now.AddHours(-12);
        ai.GaveUp.Add(999999);
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(!ai.GaveUpChase.ContainsKey("1:2") && !ai.Struck.ContainsKey(5) && !ai.HomeFailed.ContainsKey(6) && !ai.GaveUp.Contains(999999), "forgotten");

        TaskForce tarawa = Group(sim, "ARG Tarawa");
        sim.Orders.Sortie(tarawa);
        for (int i = 0; i < Battles.ReportsKept; i++)
            sim.State.Reports.Add(new BattleReport { Seen = true });
        var engagement = new Engagement { Id = 4002, Point = tarawa.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        sim.Battles.Apply(sim.Battles.Plan(engagement, deployment), new HashSet<string>(), 1);
        Assert.True(sim.State.Reports.Count == Battles.ReportsKept && sim.State.Reports.Last().EngagementId == 4002, "the newest reports kept");
    }

    // A battle whose result can't be brought in: the contact is over and those in it part, as after a battle.
    public static void ABattleAbandonedPartsThoseInIt()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = Group(sim, "ARG Tarawa"), eastSea = Group(sim, "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 4003, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.State.PendingEngagement = engagement;
        sim.Battles.Abandon(plan);
        Assert.True(sim.State.PendingEngagement == null && sim.State.Disengaged.Any(d => d.Holds(tarawa, eastSea)), "over, and they part");
    }

    // Rounds fired that can't be read (a stand-in for anything failing while a result is brought in).
    private sealed class UnreadableRounds : IReadOnlyDictionary<string, Dictionary<string, int>>
    {
        public Dictionary<string, int> this[string key] => throw new InvalidOperationException("unreadable");
        public IEnumerable<string> Keys => throw new InvalidOperationException("unreadable");
        public IEnumerable<Dictionary<string, int>> Values => throw new InvalidOperationException("unreadable");
        public int Count => throw new InvalidOperationException("unreadable");
        public bool ContainsKey(string key) => throw new InvalidOperationException("unreadable");
        public bool TryGetValue(string key, out Dictionary<string, int> value) => throw new InvalidOperationException("unreadable");
        public IEnumerator<KeyValuePair<string, Dictionary<string, int>>> GetEnumerator() => throw new InvalidOperationException("unreadable");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // A battle's result failing part way in: the contact is over and those in it part all the same, the error goes on to the
    // caller (which logs it), and the player is told (0.22: the contact just went, no word of it).
    public static void ABattleResultFailingPartWayIsTold()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = Group(sim, "ARG Tarawa"), eastSea = Group(sim, "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 4004, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.State.PendingEngagement = engagement;
        bool threw = false;
        try
        {
            sim.Battles.Apply(plan, new HashSet<string>(), 1, new UnreadableRounds());
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Assert.True(threw, "the error goes on to the caller");
        Assert.True(sim.State.PendingEngagement == null && sim.State.Disengaged.Any(d => d.Holds(tarawa, eastSea)), "over, and they part");
        Assert.True(sim.State.Feed.Any(m => m.Level == MessageLevel.Alert && m.Text.Contains("could not be fully applied")), "and the player is told");
    }

    // --- The campaign's file ------------------------------------------------------------------------------------------

    // campaign.json's own "id" names its saves and files (its folder's name without one, and a save under that name is
    // still its own); a start without an offset is UTC; an id a folder can't have is refused.
    public static void TheCampaignsIdAndStart()
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcm-tests", "some_folder");
        System.IO.Directory.CreateDirectory(folder);
        // The fixture is LF in the repo but CRLF in a worktree checked out with core.autocrlf: the edits below match LF.
        string json = System.IO.File.ReadAllText(TestPaths.Fixture).Replace("\r\n", "\n");
        string path = System.IO.Path.Combine(folder, "campaign.json");
        try
        {
            System.IO.File.WriteAllText(path, json.Replace("\"start\": \"1985-06-01T00:00:00Z\"", "\"start\": \"1985-06-01T00:00:00\"").Replace("{\n  \"name\"", "{\n  \"id\": \"author.test\",\n  \"name\""));
            CampaignDefinition campaign = CampaignDefinition.Load(path);
            Assert.True(campaign.start.Kind == DateTimeKind.Utc && campaign.start == new DateTime(1985, 6, 1, 0, 0, 0, DateTimeKind.Utc), $"UTC ({campaign.start:o})");
            Assert.True(campaign.Id == "author.test" && campaign.FolderName == "some_folder", $"its id ({campaign.Id})");
            Assert.True(campaign.IsCampaign("author.test") && campaign.IsCampaign("some_folder") && !campaign.IsCampaign("another"), "its saves, older ones too");
            System.IO.File.WriteAllText(path, json.Replace("{\n  \"name\"", "{\n  \"id\": \"a;b\",\n  \"name\""));
            bool refused = false;
            try
            {
                CampaignDefinition.Load(path);
            }
            catch (System.IO.InvalidDataException)
            {
                refused = true;
            }
            Assert.True(refused, "an id with ';' refused");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
