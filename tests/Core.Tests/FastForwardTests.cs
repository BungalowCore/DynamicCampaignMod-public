using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework E2) The fast-forward: its stops (the defaults, those that always stop), the important-battle rule, and
// runs on the test campaign: to a date, a contact that matches no stop auto-resolved and reported, one that matches a stop waiting for the
// player, the news marked as stops, the war-will pause.
internal static class FastForwardTests
{
    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // Mid Sea of Japan: open sea all round.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // Every switch off: only what always stops.
    private static FastForwardStops NoStops() => new FastForwardStops { ImportantBattle = false, Admiralty = false };

    public static void TheDefaultStopsAreRound46s()
    {
        var stops = new FastForwardStops();
        Assert.True(stops.ImportantBattle && stops.Admiralty, "on by default: an important battle, an Admiralty offer or phase");
        Assert.True(!stops.BaseAttacked && !stops.Raids && !stops.AnyContact && !stops.ConvoysAndLanes && !stops.GroupsIdleOrLow && !stops.Deliveries,
            "off by default: base attacked, raid inbound, any contact, convoy or lane attacked, group idle or low, delivery arrived");
        foreach (FastForwardStop always in new[] { FastForwardStop.WarWillThreshold, FastForwardStop.PeaceOffer, FastForwardStop.BaseLost,
                                                   FastForwardStop.LandingAshore, FastForwardStop.LandingBeaten })
            Assert.True(NoStops().Stops(always), $"{always} always stops");
        Assert.True(!NoStops().Stops(FastForwardStop.ImportantBattle) && !NoStops().Stops(FastForwardStop.LaneAttacked), "switches off: no stop");
        Assert.True(new FastForwardStops { GroupsIdleOrLow = true }.Stops(FastForwardStop.LowFuel), "fuel low is the groups' switch");
    }

    // ((ECONOMY-8) A group of ours out of fuel is its own stop, which always fires: every switch off, it stops.)
    public static void OutOfFuelAlwaysStops()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == sim.State.PlayerSideId && t.Ships.Count > 0
                                                          && t.Ships.All(s => !sim.Catalog.Ship(s.UnitIni).Nuclear && sim.Catalog.Ship(s.UnitIni).EnduranceNm > 0));
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        foreach (Hull ship in group.Ships)
            ship.Fuel = 0.001;
        group.FuelWarned = 0;
        sim.Logistics.Burn(group, 500);
        SideMessage told = sim.State.Messages.Last(m => m.Text.StartsWith($"{group.Name} is out of fuel"));
        Assert.True(told.Stop == FastForwardStop.OutOfFuel && NoStops().Stops(told.Stop), $"{told.Stop}: stops with every switch off");
        Assert.True(!NoStops().Stops(FastForwardStop.LowFuel), "low fuel stays the groups' switch");
    }

    public static void AnImportantBattleIsACapitalShipALandingTheFlagshipOrTenOfOurs()
    {
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 9 }) == null, "9 of ours: not important");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 10 }) != null, "10 of ours: important");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 2, EnemyCapital = true }) != null, "an enemy capital ship");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 2, OurCapital = true }) != null, "one of ours");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 1, Landing = true }) != null, "a landing force");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 1, Flagship = true }) != null, "the flagship");
    }

    // Our task force and an enemy one set to meet in open sea in the next minutes, the enemy holding there.
    private static (CampaignSim Sim, TaskForce Ours, TaskForce Theirs) AboutToMeet(string ours)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        sim.State.PendingEngagement = null;
        TaskForce frunze = Group(sim, "Frunze Group");
        frunze.Position = OpenSea;
        frunze.Route.Clear();
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        TaskForce group = Group(sim, ours);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(frunze.Position, 150, 90);
        return (sim, group, frunze);
    }

    public static void ARunStopsAtItsDate()
    {
        CampaignSim sim = TestWorld.NewSim();
        System.DateTime until = sim.State.Now.AddHours(3);
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, until, 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 1000);
        Assert.True(!run.Running, "stopped");
        Assert.True(run.Record.Stop == FastForwardStop.DateReached, $"stopped at its date ({run.Record.Stop}: {run.Record.StopText})");
        Assert.True(sim.State.Now == until, $"at {until:HH:mm}, not {sim.State.Now:HH:mm}");
        Assert.True(FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now, 0, out refused) == null && refused != null, "a date not ahead is refused");
    }

    public static void AContactMatchingNoStopIsAutoResolvedAndReported()
    {
        var (sim, ours, theirs) = AboutToMeet("Escort Flotilla 3");
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(30), 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 1000);
        Assert.True(run.Record.Contacts.Count > 0, $"a contact settled and reported (stop: {run.Record.Stop}, {run.Record.StopText}; {run.Record.Error})");
        Assert.True(run.Record.Battles.Any(r => r.AutoResolved), "its battle report kept for the report");
        Assert.True(sim.State.PendingEngagement == null || !run.Running, "no contact left waiting while it runs");
    }

    public static void AContactMatchingAStopWaitsForThePlayer()
    {
        var (sim, ours, theirs) = AboutToMeet("Escort Flotilla 3");
        FastForward run = FastForward.Start(sim, new FastForwardStops { AnyContact = true }, FastForwardTarget.NeedsMe, null, 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 600);
        Engagement contact = sim.State.PendingEngagement;
        Assert.True(!run.Running && contact != null, $"stopped on the contact ({run.Record.Stop}: {run.Record.StopText})");
        Assert.True(run.Record.Stop == FastForwardStop.AnyContact || run.Record.Stop == FastForwardStop.ImportantBattle, $"stop: {run.Record.Stop}");
        Assert.True(run.Record.Battles.Count == 0, "nothing settled");
        Assert.True(FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out refused) == null, "can't start again while it waits");
    }

    public static void ACarrierInContactIsAnImportantBattle()
    {
        var (sim, ours, theirs) = AboutToMeet("CVBG Kitty Hawk");
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.NeedsMe, null, 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 600);
        Assert.True(sim.State.PendingEngagement != null && run.Record.Stop == FastForwardStop.ImportantBattle,
            $"stopped on the important battle, not settled ({run.Record.Stop}: {run.Record.StopText})");
        Assert.True(BattleImportance.Of(sim, sim.State.PendingEngagement).OurCapital, "our carrier counted");
    }

    public static void NewsMarkedAsAStopStopsItWhenTicked()
    {
        foreach (bool ticked in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim();
            var stops = NoStops();
            stops.Deliveries = ticked;
            FastForward run = FastForward.Start(sim, stops, FastForwardTarget.Date, sim.State.Now.AddMinutes(5), 0, out _);
            // (Told in the step, as a yard's delivery is.)
            sim.State.Tell(sim.State.PlayerSideId, "Test delivered.", MessageKind.Production).Stops(FastForwardStop.DeliveryArrived);
            run.Run(0, null, 1);
            Assert.True(ticked ? run.Record.Stop == FastForwardStop.DeliveryArrived : run.Record.Stop != FastForwardStop.DeliveryArrived,
                $"ticked {ticked}: {run.Record.Stop}");
            Assert.True(run.Record.Messages.Any(m => m.Text == "Test delivered."), "kept for the report either way");
        }
    }

    public static void AWarWillPauseAlwaysStops()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out _);
        sim.State.WarWill.PauseNow = true;
        run.Run(0, null, 1);
        Assert.True(!run.Running && run.Record.Stop == FastForwardStop.WarWillThreshold, $"stopped: {run.Record.Stop}");
    }

    // (Decided by what our side hasn't identified: important, but no reason given.)
    public static void AnUnidentifiedEnemyIsNeverNamedAsTheReason()
    {
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 2, EnemyCapital = true }) == "", "an unidentified enemy capital ship: important, unnamed");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 2, EnemyLanding = true }) == "", "an unidentified enemy landing force: important, unnamed");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 2, EnemyCapital = true, EnemyCapitalKnown = true }) == "an enemy carrier or capital ship", "identified: named");
        Assert.True(BattleImportance.Why(new BattleImportance.Facts { Ours = 2 }) == null, "none: not important");
    }

    public static void AnAdmiraltyOfferAPhaseOrAnOutcomeStopsIt()
    {
        var (sim, _) = AdmiraltyTests.Threatened(edit: AdmiraltyTests.RedDepot);
        sim.State.Renown["blue"] = 200;
        var stops = NoStops();
        stops.Admiralty = true;
        FastForward run = FastForward.Start(sim, stops, FastForwardTarget.NeedsMe, null, 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        var (operation, _) = AdmiraltyTests.SeaControlWithRaid(sim);
        Assert.True(operation != null, "an operation offered");
        run.Run(0, null, 1);
        Assert.True(run.Record.Stop == FastForwardStop.AdmiraltyOffer, $"the offer: {run.Record.Stop} ({run.Record.StopText})");

        // Accepted: its next phase begun stops it (the Admiralty's stop); with that stop off, "until the operation is ready" does.
        foreach (bool admiralty in new[] { true, false })
        {
            var (s2, _) = AdmiraltyTests.Threatened(edit: AdmiraltyTests.RedDepot);
            s2.State.Renown["blue"] = 200;
            var (op, phases) = AdmiraltyTests.SeaControlWithRaid(s2);
            Assert.True(s2.Admiralty.Accept(op) == null, "accepted");
            // (No new offer in these steps: the Admiralty offers an order of its own now and then (the threatened test campaign gave a lane
            // raid in the same step), and an offer is a stop too, met before the phase; what is looked at here is the phase.)
            s2.State.NextAdmiraltyOrder = s2.State.NextOperation = s2.State.NextIntelWatch = System.DateTime.MaxValue;
            var s = NoStops();
            s.Admiralty = admiralty;
            FastForward ready = FastForward.Start(s2, s, FastForwardTarget.Operation, null, op.Id, out refused);
            Assert.True(ready != null, $"started for {op.Name} ({refused})");
            phases[0].Progress = phases[0].Required;
            ready.Run(0, null, 5);
            Assert.True(ready.Record.Stop == (admiralty ? FastForwardStop.AdmiraltyPhase : FastForwardStop.OperationReady),
                $"Admiralty stop {admiralty}: {ready.Record.Stop} ({ready.Record.StopText})");
        }

        // An order or operation of ours ended: its outcome.
        CampaignSim fresh = TestWorld.NewSim();
        FastForward ended = FastForward.Start(fresh, stops, FastForwardTarget.NeedsMe, null, 0, out _);
        fresh.State.Outcomes.Add(new OrderOutcome { SideId = fresh.State.PlayerSideId, Title = "Test order", Status = OrderStatus.Completed });
        ended.Run(0, null, 1);
        Assert.True(ended.Record.Stop == FastForwardStop.AdmiraltyPhase, $"an outcome: {ended.Record.Stop}");
    }

    public static void OurLandingAshoreOrBeatenAlwaysStops()
    {
        foreach (FastForwardStop landing in new[] { FastForwardStop.LandingAshore, FastForwardStop.LandingBeaten })
        {
            CampaignSim sim = TestWorld.NewSim();
            FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out _);
            sim.State.Tell(sim.State.PlayerSideId, "Test landing.", MessageKind.Landing).Stops(landing);
            run.Run(0, null, 1);
            Assert.True(run.Record.Stop == landing, $"{landing}: {run.Record.Stop}");
        }
    }

    public static void AMergeWaitingHoldsItAndSaysSo()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out _);
        TaskForce a = Group(sim, "Escort Flotilla 3"), b = Group(sim, "DESRON 15");
        sim.State.PendingMerge = new PendingMerge { FromId = a.Id, IntoId = b.Id };
        run.Run(0, null, 5);
        Assert.True(run.Record.Stop == FastForwardStop.ClockHeld && run.Record.StopText.Contains("merge"), $"{run.Record.Stop}: {run.Record.StopText}");
    }

    public static void AStepThatFailsEndsItAsAFailure()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out _);
        sim.State.TaskForces.Add(null);
        bool threw = false;
        try
        {
            run.Run(0, null, 3);
        }
        catch (System.Exception)
        {
            threw = true;
        }
        sim.State.TaskForces.Remove(null);
        Assert.True(threw && !run.Running && run.Record.Stop == FastForwardStop.Failed && run.Record.Error != null, $"failed: {run.Record.Stop}");
    }

    // (The contact of a step is settled before that step's other stops: a contact matching no stop is never left to the
    // player because something else stopped the run in the same step.)
    public static void AContactIsSettledBeforeTheStepsOtherStops()
    {
        var (sim, ours, theirs) = AboutToMeet("Escort Flotilla 3");
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out _);
        sim.State.Tell(sim.State.PlayerSideId, "Test landing beaten.", MessageKind.Landing).Stops(FastForwardStop.LandingBeaten);
        run.Run(0, null, 1);
        Assert.True(run.Record.Stop == FastForwardStop.LandingBeaten, $"stopped on the landing: {run.Record.Stop}");
        Assert.True(run.Record.Contacts.Count == 1 && sim.State.PendingEngagement == null,
            $"its contact settled first ({run.Record.Contacts.Count}, pending {sim.State.PendingEngagement != null})");
    }

    // (Battles.ReportsKept trims the reports to 100: the run's own still found, and marked seen as it stops.)
    public static void ItsBattleReportsAreFoundPastTheReportCap()
    {
        var (sim, ours, theirs) = AboutToMeet("Escort Flotilla 3");
        while (sim.State.Reports.Count < Battles.ReportsKept)
            sim.State.Reports.Add(new BattleReport { PlayerSideId = sim.State.PlayerSideId, Seen = true });
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(30), 0, out _);
        run.Run(0, null, 1000);
        Assert.True(sim.State.Reports.Count == Battles.ReportsKept, $"the list kept at its cap ({sim.State.Reports.Count})");
        Assert.True(run.Record.Battles.Count == 1 && run.Record.Settled.Count == 1 && run.Record.Battles[0].AutoResolved,
            $"its battle found ({run.Record.Battles.Count}, settled {run.Record.Settled.Count})");
        Assert.True(run.Record.Settled.All(r => r.Seen), "marked seen as it stopped: no report window after it");
    }

    public static void ItsWarWillChangesAreFoundPastTheLogsCap()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.NeedsMe, null, 0, out _);
        // (As the log's trim does: older changes dropped, counted in Dropped.)
        sim.State.WarWill.Dropped += 5;
        sim.State.WarWill.Changes.Add(new WarWillChange { SideId = sim.State.PlayerSideId, Cause = "test" });
        Assert.True(run.Record.WillChanges(sim.State).Count(c => c.Cause == "test") == 1, "the change made since it began");
    }

    // (The same contact settled by the fast-forward and as the contact screen's Auto-resolve does (its preset deployment,
    // plan, seed, the battle fought to its end, applied: ContactDefaults): the same result.)
    public static void ItSettlesAContactAsTheContactScreenWould()
    {
        var (byRun, runOurs, _) = AboutToMeet("Escort Flotilla 3");
        FastForward run = FastForward.Start(byRun, NoStops(), FastForwardTarget.Date, byRun.State.Now.AddMinutes(1), 0, out _);
        run.Run(0, null, 1);
        BattleReport a = run.Record.Battles.Single();

        var (byScreen, screenOurs, _) = AboutToMeet("Escort Flotilla 3");
        byScreen.Advance(byScreen.State.Now.AddMinutes(1));
        Engagement contact = byScreen.State.PendingEngagement;
        Assert.True(contact != null && contact.Id == a.EngagementId, $"the same contact ({contact?.Id} / {a.EngagementId})");
        Deployment preset = ContactDefaults.Preset(byScreen, contact);
        BattlePlan plan = ContactDefaults.Plan(byScreen, contact, preset);
        ContactDefaults.Apply(byScreen, plan, ContactDefaults.Fight(byScreen, plan, ContactDefaults.Seed(contact)));
        BattleReport b = byScreen.State.Reports.Last(r => r.EngagementId == contact.Id);
        string Lost(BattleReport r) => string.Join("|", r.Sides.Values.OrderBy(s => s.SideId).Select(s => $"{s.SideId}:{string.Join(",", s.Lost)}"));
        Assert.True(a.Sides.Values.Any(s => s.Lost.Count > 0), $"a battle with losses, not two empty results ({Lost(a)})");
        Assert.True(Lost(a) == Lost(b), $"the same losses: {Lost(a)} / {Lost(b)}");
        Assert.True(System.Math.Abs(a.Hours - b.Hours) < 1e-9, $"the same hours: {a.Hours} / {b.Hours}");
        // (What was fired, as it is left aboard our ships.)
        string Aboard(TaskForce t) => string.Join("|", t.Ships.Select(s => string.Join(",", s.Ammo.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"))));
        Assert.True(Aboard(runOurs) == Aboard(screenOurs), $"the same fired: {Aboard(runOurs)} / {Aboard(screenOurs)}");
    }

    // A group under Avoid contact that couldn't break away (Battles.Avoid's roll failed, its seed the contact's id, found as BattleTests
    // finds one): its contact auto-resolved, reported as such. (The contact made between two of the run's steps, as a frame's end leaves it.)
    public static void AGroupThatCannotBreakAwayIsAutoResolved()
    {
        for (int id = 1; id <= 60; id++)
        {
            var (sim, ours, theirs) = AboutToMeet("Escort Flotilla 3");
            FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(30), 0, out string refused);
            Assert.True(run != null, $"started ({refused})");
            sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null, "the contact made");
            contact.Id = id;
            ours.Rules = Rules.AvoidContact;
            if (sim.Battles.Avoid(contact, byItself: true))
                continue;
            Assert.True(contact.AvoidFailed && sim.State.PendingEngagement == contact, "the roll failed: it waits");
            run.Run(0, null, 1);
            Assert.True(run.Record.Contacts.Any(c => c.Contains("could not break away")), $"settled after the avoid failed: {string.Join("; ", run.Record.Contacts)}");
            Assert.True(sim.State.PendingEngagement != contact, "not left waiting");
            return;
        }
        Assert.True(false, "no avoid roll failed in 60 contacts");
    }

    // (Every report of ours made during the run is marked seen as it stops (a base strike's too): none comes up after it.)
    public static void NoReportIsLeftUnseenAfterARun()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(3), 0, out _);
        // (A base strike's report, as BaseStrikes.Score files it during a step.)
        var strike = new BattleReport { PlayerSideId = sim.State.PlayerSideId, Where = "Air strike on a test base", At = sim.State.Now };
        sim.State.Reports.Add(strike);
        run.Run(0, null, 1000);
        Assert.True(!run.Running && run.Record.Battles.Contains(strike), "kept in its record");
        Assert.True(sim.State.UnseenReports(sim.State.PlayerSideId).Count == 0, "none unseen");
    }

    public static void ItKeepsBothWarWillsAndTheBasesThatChangeHands()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(2), 0, out _);
        string ours = sim.State.BaseOwner.First(b => b.Value == sim.State.PlayerSideId).Key;
        string enemy = sim.State.Definition.sides.First(s => s.id != sim.State.PlayerSideId).id;
        // (Lost between two steps: seen by the next.)
        run.Run(0, null, 1);
        sim.State.BaseOwner[ours] = enemy;
        run.Run(0, null, 1);
        Assert.True(run.Record.WillAtStart.Count == sim.State.Definition.sides.Count && run.Record.WillAtEnd.Count == run.Record.WillAtStart.Count, "both sides' war will");
        Assert.True(run.Record.Stop == FastForwardStop.BaseLost, $"stop: {run.Record.Stop}");
        Assert.True(run.Record.BaseChanges.Any(c => c.BaseId == ours && c.From == sim.State.PlayerSideId && c.To == enemy), "the base's change kept");
    }
}
