using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework E3) The "While you were away" report read from a fast-forward's record (Sim/AwayReport): a quiet run is compact; a
// battle is a line with its report a click away and its losses counted, the enemy's only as the report lists them; the war will's causes
// fog-safe (an enemy change we don't know of keeps its cause unknown); bases, supply as it stops, deliveries.
internal static class AwayReportTests
{
    private static FastForwardStops NoStops() => new FastForwardStops { ImportantBattle = false, Admiralty = false };

    private static FastForward Run(CampaignSim sim, double minutes, System.Action between = null)
    {
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(minutes), 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        between?.Invoke();
        run.Run(0, null, 10000);
        return run;
    }

    public static void AQuietRunIsACompactReport()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = Run(sim, 5);
        AwayReport report = AwayReport.Of(sim, run.Record);
        Assert.True(report.Quiet, $"quiet ({report.Battles.Count} battles, {report.Bases.Count} bases, {report.Deliveries.Count} deliveries, {report.WillCauses.Count} causes)");
        Assert.True(report.StopKind == FastForwardStop.DateReached && !string.IsNullOrEmpty(report.Stop) && report.Span.Contains("→"), $"the stop and the time: {report.Stop} / {report.Span}");
    }

    public static void ABattleIsALineWithItsReportAndItsLosses()
    {
        // (Under the fog of war: the report read must be the fogged one.)
        CampaignSim sim = TestWorld.NewSim(edit: c => c.fogOfWar = true);
        sim.Advance(sim.State.Now.AddHours(6));
        sim.State.PendingEngagement = null;
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        frunze.Position = new GeoPoint(39.5, 134.5);
        frunze.Route.Clear();
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        TaskForce ours = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(ours);
        // (Close in, heading for it: under the fog the contact waits on our sensors.)
        ours.Position = GeoPoint.Offset(frunze.Position, 150, 30);
        sim.Orders.SetCourse(ours, frunze.Position, append: false);
        FastForward run = Run(sim, 120);
        AwayReport report = AwayReport.Of(sim, run.Record);
        Assert.True(!report.Quiet && report.Battles.Count == 1, $"one battle ({report.Battles.Count})");
        BattleReport battle = report.Battles[0].Report;
        Assert.True(battle != null && report.Battles[0].Line == BattleLogs.OneLine(battle), $"its line and its report: {report.Battles[0].Line}");
        // (Fog-safe: the enemy's losses are the report's own list, nothing more.)
        Assert.True(report.TheirCount == (battle.Enemy?.Lost.Count ?? 0), $"the enemy's losses as listed ({report.TheirCount} / {battle.Enemy?.Lost.Count})");
        Assert.True(report.OurCount == (battle.Player?.Lost.Count ?? 0), $"ours ({report.OurCount} / {battle.Player?.Lost.Count})");
        Assert.True(report.OurCount + report.TheirCount > 0, "a battle with losses");
        // (The test campaign plays under the fog of war: the report read is the fogged one, its enemy's losses only as seen.)
        Assert.True(sim.State.Definition.fogOfWar && battle.Fog, $"a fogged report (fog {sim.State.Definition.fogOfWar}, report {battle.Fog})");
    }

    // A record made by hand around a report, for the rules that read it.
    private static (CampaignSim Sim, FastForwardRecord Record) WithReport(BattleReport battle)
    {
        CampaignSim sim = TestWorld.NewSim();
        var record = new FastForwardRecord { Started = sim.State.Now, Ended = sim.State.Now.AddHours(5), Stop = FastForwardStop.DateReached, StopText = "test" };
        if (battle != null)
        {
            battle.PlayerSideId = sim.State.PlayerSideId;
            record.Battles.Add(battle);
        }
        return (sim, record);
    }

    private static BattleReport Battle(string player, string enemy, string[] ours, string oursKinds, string[] theirs, string theirKinds)
    {
        var battle = new BattleReport { PlayerSideId = player, Where = "40 nm from Test" };
        var a = new SideResult { SideId = player, LostKinds = oursKinds };
        a.Lost.AddRange(ours);
        var b = new SideResult { SideId = enemy, LostKinds = theirKinds };
        b.Lost.AddRange(theirs);
        battle.Sides[player] = a;
        battle.Sides[enemy] = b;
        return battle;
    }

    // (Under the fog the enemy's losses stay as the report has them: an unidentified one is never given a class.)
    public static void AFoggedLossStaysUnidentified()
    {
        CampaignSim probe = TestWorld.NewSim();
        string player = probe.State.PlayerSideId, enemy = probe.State.Definition.sides.First(s => s.id != player).id;
        var (sim, record) = WithReport(Battle(player, enemy, new string[0], "", new[] { "Unidentified submarine" }, "U"));
        AwayReport report = AwayReport.Of(sim, record);
        Assert.True(report.TheirCards.Count == 1 && report.TheirCards[0].Name == "Unidentified submarine" && string.IsNullOrEmpty(report.TheirCards[0].Class),
            $"as listed: {report.TheirCards.FirstOrDefault()?.Name} / {report.TheirCards.FirstOrDefault()?.Class}");
        Assert.True(report.TheirTotal == "1 submarine", $"its total by its kind: {report.TheirTotal}");
    }

    // Supply as it stops: one of our lanes interdicted (under 30 %), a base low on weapons, in invariant per cents.
    public static void AnInterdictedLaneAndABaseLowOnWeaponsAreTold()
    {
        // (East Asia 1985 itself, as LaneTests' fixture: the frozen test campaign is from before depots and has no lanes.)
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        sim.Lanes.Update();
        var record = new FastForwardRecord { Started = sim.State.Now, Ended = sim.State.Now.AddHours(5), Stop = FastForwardStop.DateReached, StopText = "test" };
        string player = sim.State.PlayerSideId;
        SupplyLane lane = sim.Lanes.Network.Lanes.First(l => l.SideId == player && l.Segments.Count > 0);
        foreach (LaneSegment segment in lane.Segments)
            sim.Lanes.StateOf(segment).Quality = 12;
        BaseDefinition armed = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == player && Logistics.TargetFor(sim.State, b.id).Ammo.Any(a => a.Value > 0));
        sim.State.StockOf(armed.id).Ammo.Clear();
        AwayReport report = AwayReport.Of(sim, record);
        Assert.True(report.Supply.Any(s => s.Contains(lane.Name) && s.Contains("12 %") && s.Contains("interdicted")), $"the lane: {string.Join("; ", report.Supply)}");
        Assert.True(report.Supply.Any(s => s.StartsWith(armed.name) && s.Contains("weapons 0 %")) || report.Supply.Any(s => s.StartsWith("and ")),
            $"the base low on weapons: {string.Join("; ", report.Supply)}");
    }

    public static void TheTotalsAreByKindWithTheLanesShipping()
    {
        var cards = new System.Collections.Generic.List<BattleLogs.LossCard>
        {
            new BattleLogs.LossCard { Kind = 'S' }, new BattleLogs.LossCard { Kind = 'U' }, new BattleLogs.LossCard { Kind = 'A' }, new BattleLogs.LossCard { Kind = 'A' }, new BattleLogs.LossCard { Kind = 'L' },
        };
        Assert.True(AwayReport.Total(cards, 6000) == "1 ship, 1 submarine, 2 aircraft, 1 ashore · ~6,000 t shipping", AwayReport.Total(cards, 6000));
        Assert.True(AwayReport.Total(new System.Collections.Generic.List<BattleLogs.LossCard>(), 0) == "nothing", "nothing");
    }

    public static void ABattlesRecordedConsequencesAreTold()
    {
        var battle = new BattleReport
        {
            Landing = "Naha taken", Strike = "Kadena's runway out for 30 h", InFlight = "3 enemy missiles in flight: 1 hit", Settled = "We withdrew under fire",
        };
        battle.Airliners.Add("Nippon 707, an airliner, shot down by us");
        battle.AfterBattle.AddRange(new[] { "Ripper 1 diverted", "Ripper 2 ran dry", "Ripper 3 home", "Ripper 4 home" });
        var lines = AwayReport.Consequences(battle);
        foreach (string told in new[] { "Naha taken", "Kadena's runway", "Nippon 707", "3 enemy missiles", "We withdrew", "Ripper 1", "Ripper 2" })
            Assert.True(lines.Any(l => l.Contains(told)), $"{told}: {string.Join("; ", lines)}");
        Assert.True(!lines.Any(l => l.Contains("Ripper 3")) && lines.Last() == "and 2 more after the battle (its report)", $"capped: {lines.Last()}");
    }

    public static void TheWarWillsCausesAreSummedAndCapped()
    {
        CampaignSim sim = TestWorld.NewSim();
        string player = sim.State.PlayerSideId;
        var changes = new System.Collections.Generic.List<WarWillChange>();
        for (int day = 0; day < 10; day++)
            changes.Add(new WarWillChange { SideId = player, Kind = WarWillCause.Weariness, Amount = -2, Cause = "weariness", When = sim.State.Now.AddDays(day) });
        for (int i = 0; i < 12; i++)
            changes.Add(new WarWillChange { SideId = player, Kind = WarWillCause.Losses, Amount = -(i + 1) * 0.5, Cause = $"Loss {i}", When = sim.State.Now });
        var lines = AwayReport.Causes(sim.State, changes);
        Assert.True(lines.Count(l => l.Contains("War weariness (10 days)") && l.Contains("-20")) == 1, $"weariness one line: {string.Join("; ", lines)}");
        Assert.True(lines.Count == AwayReport.CausesShown + 1 && lines.Last().StartsWith("and 5 more"), $"capped: {lines.Count}, {lines.Last()}");
    }

    public static void ABaseLostAndRetakenIsOneLine()
    {
        var (sim, record) = WithReport(null);
        string player = sim.State.PlayerSideId, enemy = sim.State.Definition.sides.First(s => s.id != player).id;
        BaseDefinition b = sim.State.Definition.bases.First(x => sim.State.OwnerOf(x.id) == player);
        record.BaseChanges.Add(new FastForwardBaseChange { BaseId = b.id, From = player, To = enemy, At = sim.State.Now.AddHours(1) });
        record.BaseChanges.Add(new FastForwardBaseChange { BaseId = b.id, From = enemy, To = player, At = sim.State.Now.AddHours(3) });
        AwayReport report = AwayReport.Of(sim, record);
        Assert.True(report.Bases.Count == 1 && report.Bases[0].StartsWith($"{b.name}: lost ") && report.Bases[0].Contains(", retaken "), string.Join("; ", report.Bases));
    }

    // (The lanes' shipping from the attacks as they happened, counted once: not the sinkings' list (trimmed after a week,
    // and holding a battle's lane traffic too, which its report lists), not the enemy's we weren't told of.)
    public static void TheLanesShippingIsCountedFromTheAttacksOnce()
    {
        CampaignSim sim = TestWorld.NewSim();
        string player = sim.State.PlayerSideId;
        TaskForce theirs = sim.State.TaskForces.First(t => t.SideId != player), ours = sim.State.TaskForces.First(t => t.SideId == player && t.Convoy == null);
        FastForward run = FastForward.Start(sim, new FastForwardStops { ImportantBattle = false, Admiralty = false }, FastForwardTarget.Date, sim.State.Now.AddMinutes(5), 0, out _);
        var attacked = (System.Action<LaneAttack>)typeof(LaneAttrition).GetField("Attacked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(sim.Attrition);
        attacked(new LaneAttack { Attacker = theirs, Tonnes = 4000 });
        attacked(new LaneAttack { Attacker = ours, Tonnes = 1500 });
        // (A battle's lane traffic and older sinkings in the list: not counted.)
        sim.State.SeaLanes.Sinkings.Add(new LaneSinking { SideId = player, When = sim.State.Now, Tonnes = 9999 });
        run.Run(0, null, 10);
        attacked(new LaneAttack { Attacker = theirs, Tonnes = 1000 });
        sim.State.SeaLanes.Sinkings.Clear();
        AwayReport report = AwayReport.Of(sim, run.Record);
        Assert.True(report.OurShippingT == 4000 && report.TheirShippingT == 1500, $"while it ran, once: ours {report.OurShippingT}, theirs {report.TheirShippingT}");
        Assert.True(report.OurTotal.Contains("4,000 t") && report.TheirTotal.Contains("1,500 t"), $"{report.OurTotal} / {report.TheirTotal}");
    }

    public static void TheWarWillsCausesAreFogSafe()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.NewRules = true;
        string enemy = sim.State.Definition.sides.First(s => s.id != sim.State.PlayerSideId).id;
        FastForward run = Run(sim, 2, () =>
        {
            sim.State.WarWill.Changes.Add(new WarWillChange { SideId = enemy, Amount = -3, Cause = "Secret convoy sunk", Known = false });
            sim.State.WarWill.Changes.Add(new WarWillChange { SideId = sim.State.PlayerSideId, Amount = -2, Cause = "Our test loss" });
        });
        AwayReport report = AwayReport.Of(sim, run.Record);
        Assert.True(report.WarWillShown && report.WarWill.Count == sim.State.Definition.sides.Count, "both sides' war will");
        Assert.True(report.WillCauses.Any(c => c.Contains("Our test loss")), "ours named");
        Assert.True(!report.WillCauses.Any(c => c.Contains("Secret convoy")) && report.WillCauses.Any(c => c.Contains(WarWillChange.UnknownCause)),
            $"the enemy's unknown change unnamed: {string.Join("; ", report.WillCauses)}");
    }

    public static void BasesSupplyAndDeliveriesAreTold()
    {
        CampaignSim sim = TestWorld.NewSim();
        string player = sim.State.PlayerSideId;
        string enemy = sim.State.Definition.sides.First(s => s.id != player).id;
        BaseDefinition lost = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == player);
        BaseDefinition dry = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == player && b.id != lost.id
                                                                   && Logistics.TargetFor(sim.State, b.id).ShipFuelT + Logistics.TargetFor(sim.State, b.id).JetFuelT > 0);
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(3), 0, out _);
        sim.State.Tell(player, "Test frigate commissioned.", MessageKind.Production).Stops(FastForwardStop.DeliveryArrived);
        run.Run(0, null, 1);
        sim.State.BaseOwner[lost.id] = enemy;
        sim.State.StockOf(dry.id).ShipFuelT = 0;
        sim.State.StockOf(dry.id).JetFuelT = 0;
        run.Run(0, null, 10);
        AwayReport report = AwayReport.Of(sim, run.Record);
        Assert.True(report.Bases.Any(b => b.Contains(lost.name) && b.Contains("lost")), $"the base lost: {string.Join("; ", report.Bases)}");
        Assert.True(report.Supply.Any(s => s.StartsWith(dry.name) && s.Contains("fuel")), $"the base low on fuel: {string.Join("; ", report.Supply)}");
        Assert.True(report.Deliveries.Contains("Test frigate commissioned."), "the delivery");
        Assert.True(!report.Quiet, "not quiet");
    }
}
