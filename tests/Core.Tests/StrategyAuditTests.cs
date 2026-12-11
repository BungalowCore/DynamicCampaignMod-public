using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25) The audit's batch 3, strategy and logistics: the stores of the forces that start at sea
// (F05), a raid's tally capped (F36), a convoy whose depot falls renamed (F49), the war plan kept by entry key (F50), victory decided on
// the capture (F51), the Amphibious operation on the next base free (F52), convoys with no depot left waiting in port (F53), and a
// war-plan base taken before its offer is accepted paid (F65).
internal static class StrategyAuditTests
{
    private static CampaignDefinition _pacific, _red;
    private static NavGrid _redNav;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static CampaignDefinition Red => _red ??= CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
    private static NavGrid RedNav => _redNav ??= new NavGrid(Heightmap.Load(Red.bounds, TestPaths.Heightmap), Red.bounds);

    private static CampaignSim RedSim(CampaignDefinition red = null) => new CampaignSim(StateFactory.Create(red ?? Red, new FixedCatalog()), RedNav, new FixedCatalog());

    // --- F05: the stores of the forces at sea at the start ------------------------------------------------------------------------

    // A naval base's starting target holds three bunkers of every ship based there, those at sea at the start too: Pacific 1985's
    // Midway group and DESRON 15 at Yokosuka, the RAN Task Group at Fleet Base East; Red Tide's Pacific Fleet Surface Group at
    // Vladivostok (0.25: the Novorossiysk group starts in port at Cam Ranh Bay).
    public static void ShipsAtSeaAtTheStartCountAtTheirHome()
    {
        foreach (var (campaign, home, atSea) in new[] { (Pacific, "yokosuka", "CVBG Midway"), (Pacific, "sydney", "RAN Task Group"), (Red, "vladivostok", "Pacific Fleet Surface Group") })
        {
            var catalog = new FixedCatalog();
            CampaignState state = StateFactory.Create(campaign, catalog);
            TaskForce group = state.TaskForces.First(t => t.Name == atSea);
            Assert.True(group.AtSea && group.Ships.All(s => s.HomeId == home), $"({atSea} starts at sea, based at {home})");
            double bunkers = state.TaskForces.Where(t => t.Convoy == null).SelectMany(t => t.Ships).Where(s => s.HomeId == home)
                .Sum(s => catalog.Ship(s.UnitIni).FuelT * Logistics.HomeBunkers);
            double atSeaBunkers = group.Ships.Sum(s => catalog.Ship(s.UnitIni).FuelT * Logistics.HomeBunkers);
            Assert.True(atSeaBunkers > 0 && Math.Abs(state.TargetOf(home).ShipFuelT - (Logistics.NavalBaseFuelT + bunkers)) < 0.01,
                $"{home}: {state.TargetOf(home).ShipFuelT:0} t, {Logistics.NavalBaseFuelT + bunkers:0} t with {atSea}'s {atSeaBunkers:0} t");
        }
    }

    // --- F36: a raid's tally ------------------------------------------------------------------------------------------------------

    // A raid on a convoy asked for one merchant sunk reads "1 of 1", not "3 of 1", when the whole convoy went down.
    public static void ARaidsTallyIsCapped()
    {
        CampaignSim sim = TestWorld.NewSim();
        var order = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Interdict, TargetId = 12345, Required = 1, Progress = 3, Status = OrderStatus.Active };
        Assert.True(sim.Admiralty.ProgressOf(order) == "1 of 1 of its merchants sunk", sim.Admiralty.ProgressOf(order));
        order.TargetId = 0;
        order.BaseId = "guam";
        Assert.True(sim.Admiralty.ProgressOf(order).StartsWith("1 of 1 merchants bound for"), sim.Admiralty.ProgressOf(order));
    }

    // --- F49, F53: convoys whose depot falls ---------------------------------------------------------------------------------------

    // The test world with depots: blue's Yokosuka and Kure, red's Shanghai and Cam Ranh.
    private static CampaignSim DepotWorld()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            foreach (string id in new[] { "yokosuka", "kure", "shanghai", "cam_ranh" })
                campaign.Base(id).depot = true;
            campaign.convoys.merchants["US"] = new List<string> { "civ_ms_freighter_a" };
            campaign.convoys.merchants["Soviet"] = new List<string> { "civ_ms_murom" };
            campaign.convoys.escorts["US"] = "usn_ff_knox_84";
            campaign.convoys.escorts["Soviet"] = "wp_skr_krivak1";
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Convoy == null);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        return sim;
    }

    // A convoy on its way out whose depot falls takes the nearest depot of its side as home, renamed at once and told (it read
    // "Yokosuka to Apra Harbor" until it unloaded).
    public static void AConvoyWhoseDepotFallsIsRenamed()
    {
        CampaignSim sim = DepotWorld();
        BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
        TaskForce convoy = sim.Supply.Sail("blue", yokosuka, sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 2000 });
        string before = convoy.Name;
        sim.Invasions.Capture(yokosuka, "red", new List<GroundUnit>());
        Assert.True(convoy.Convoy.FromBaseId == "kure" && convoy.Name == $"Convoy {convoy.Convoy.Number}: Kure to Apra Harbor", $"renamed: {convoy.Name}");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith(before) && m.Text.Contains("Kure is the convoy's depot now")), "told");
    }

    // With its side's last depot gone, a convoy waits in the nearest port of its side instead of vanishing: one on
    // its way out sails on and unloads; one turned back (its destination taken too) makes for a port of ours, unloads its cargo there
    // and waits; saved and loaded, it still waits; a depot retaken, it sails for it at once, to rejoin its fleet. The AI's alike.
    public static void ConvoysWithNoDepotLeftWaitInPort()
    {
        foreach (var (side, enemy, from, other, to) in new[] { ("blue", "red", "yokosuka", "kure", "guam"), ("red", "blue", "shanghai", "cam_ranh", "fuzhou") })
        {
            CampaignSim sim = DepotWorld();
            BaseDefinition depot = sim.State.Definition.Base(from), second = sim.State.Definition.Base(other), destination = sim.State.Definition.Base(to);
            TaskForce convoy = sim.Supply.Sail(side, depot, destination, new BaseStock { ShipFuelT = 2000 });
            Assert.True(convoy != null, $"{side}: (sailed for {destination.name})");
            sim.Invasions.Capture(second, enemy, new List<GroundUnit>());
            sim.Invasions.Capture(depot, enemy, new List<GroundUnit>());
            Assert.True(!sim.Supply.DepotsOf(side).Any() && sim.State.TaskForces.Contains(convoy) && convoy.Convoy.Phase == ConvoyPhase.Outbound,
                $"{side}: no depot left, it sails on for {destination.name}");
            Assert.True(sim.State.Messages.Any(m => m.SideId == side && m.Text.Contains("no depot of ours is left; once it has unloaded")), $"{side}: told");
            // Its destination taken too: it makes for a port of ours, with its cargo.
            sim.Invasions.Capture(destination, enemy, new List<GroundUnit>());
            BaseDefinition port = sim.State.Base(convoy.Convoy.ToBaseId);
            Assert.True(sim.State.TaskForces.Contains(convoy) && convoy.Convoy.Waiting && convoy.AtSea && port.kind != BaseKind.AirBase && sim.State.OwnerOf(port.id) == side
                        && !convoy.Convoy.Cargo.IsEmpty && convoy.Name == $"Convoy {convoy.Convoy.Number}: to {port.name}, no depot left",
                $"{side}: making for a port of ours to wait: {convoy.Name}");
            Assert.True(sim.State.Messages.Any(m => m.SideId == side && m.Text.Contains($"no depot of ours is left; it makes for {port.name}")), $"{side}: told where");
            // In port there: it unloads, and waits.
            convoy.Route.Clear();
            convoy.DestinationPortId = null;
            convoy.PortId = port.id;
            convoy.Position = sim.State.Position(port);
            convoy.InPortSince = sim.State.Now;
            double fuel = sim.State.StockOf(port.id).ShipFuelT;
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(Supply.UnloadHours + 0.1));
            Assert.True(convoy.Convoy.Waiting && !convoy.AtSea && convoy.Convoy.Cargo.IsEmpty && sim.State.StockOf(port.id).ShipFuelT > fuel + 1500
                        && convoy.Name == $"Convoy {convoy.Convoy.Number} (waiting at {port.name})", $"{side}: unloaded, waiting: {convoy.Name}");
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(12));
            Assert.True(sim.State.TaskForces.Contains(convoy) && convoy.Convoy.Waiting && convoy.PortId == port.id, $"{side}: still waiting");
            // Saved and loaded: the same.
            var header = new CampaignSave.Header { CampaignId = "fixtures", Name = "Test", SavedAt = new DateTime(2026, 10, 13), CampaignTime = sim.State.Now };
            CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null, refused);
            var reloaded = new CampaignSim(loaded, TestWorld.Nav, new FixedCatalog());
            TaskForce read = reloaded.State.TaskForces.First(t => t.Id == convoy.Id);
            Assert.True(read.Convoy.Waiting && read.PortId == port.id && read.Convoy.FromBaseId == from, $"{side}: loaded, waiting ({read.Name})");
            // A depot retaken: it sails for it, as one of its convoys again.
            sim.Invasions.Capture(second, side, new List<GroundUnit>());
            Assert.True(!convoy.Convoy.Waiting && convoy.AtSea && convoy.Convoy.FromBaseId == other && convoy.Convoy.ToBaseId == other
                        && convoy.Convoy.Phase == ConvoyPhase.Returning && sim.Supply.ConvoysOf(second).Contains(convoy), $"{side}: home to {second.name}: {convoy.Name}");
            Assert.True(sim.State.Messages.Any(m => m.SideId == side && m.Text.Contains($"{second.name} is a depot of ours again")), $"{side}: told");
        }
    }

    // A convoy waiting for a depot whose port is taken makes for the next port of its side (told); one whose port
    // it is making for is taken, the same; with no port of its side left to reach, it is dispersed, and its side told.
    public static void AWaitingConvoysPortTakenSendsItOn()
    {
        CampaignSim sim = DepotWorld();
        BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka"), guam = sim.State.Definition.Base("guam");
        TaskForce convoy = sim.Supply.Sail("blue", yokosuka, guam, new BaseStock { ShipFuelT = 2000 });
        sim.Invasions.Capture(sim.State.Definition.Base("kure"), "red", new List<GroundUnit>());
        sim.Invasions.Capture(yokosuka, "red", new List<GroundUnit>());
        sim.Invasions.Capture(guam, "red", new List<GroundUnit>());
        BaseDefinition first = sim.State.Base(convoy.Convoy.ToBaseId);
        Assert.True(convoy.Convoy.Waiting && convoy.AtSea, $"(making for {first.name} to wait)");
        // Waiting in port there, the port taken: on to the next.
        convoy.Route.Clear();
        convoy.DestinationPortId = null;
        convoy.PortId = first.id;
        convoy.Position = sim.State.Position(first);
        convoy.InPortSince = sim.State.Now.AddHours(-Supply.UnloadHours - 1);
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(convoy.Convoy.Waiting && convoy.PortId == first.id, $"(waiting at {first.name}: {convoy.Name})");
        sim.Invasions.Capture(first, "red", new List<GroundUnit>());
        BaseDefinition second = sim.State.Base(convoy.Convoy.ToBaseId);
        Assert.True(sim.State.TaskForces.Contains(convoy) && convoy.Convoy.Waiting && convoy.AtSea && second.id != first.id && sim.State.OwnerOf(second.id) == "blue"
                    && second.kind != BaseKind.AirBase, $"its port taken: on to {second.name}");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains($"it makes for {second.name}")), "told");
        // The port it makes for taken: on to another.
        sim.Invasions.Capture(second, "red", new List<GroundUnit>());
        BaseDefinition third = sim.State.Base(convoy.Convoy.ToBaseId);
        Assert.True(sim.State.TaskForces.Contains(convoy) && convoy.Convoy.Waiting && convoy.AtSea && third.id != second.id && sim.State.OwnerOf(third.id) == "blue",
            $"the port it made for taken: on to {third.name}");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains($"it makes for {third.name}")), "told");
        // No port of ours left to reach: dispersed, told.
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && b.id != third.id && sim.State.OwnerOf(b.id) == "blue"))
            sim.State.BaseOwner[b.id] = "red";
        sim.Invasions.Capture(third, "red", new List<GroundUnit>());
        Assert.True(!sim.State.TaskForces.Contains(convoy) && sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains("no port of ours it can reach; it is dispersed")),
            "dispersed, told");
    }

    // --- F50: the war plan by entry key --------------------------------------------------------------------------------------------

    // An older save's war plan, by index (Tsoying and White Beach dealt with, White Beach's order open), loaded under a campaign.json that
    // has since gained an entry between them: the entries kept are the same two, by key, and the new one is offered when due.
    public static void AnOlderSavesWarPlanIsKeyedByEntry()
    {
        CampaignDefinition red = CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
        CampaignState state = StateFactory.Create(red, new FixedCatalog());
        state.WarPlanDone.UnionWith(new[] { 0, 1 });
        state.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = state.NextId(), SideId = "red", Kind = OrderKind.CapturePort, BaseId = "tsoying", WarPlan = 1, Status = OrderStatus.Completed, Title = "War plan, Taiwan: take Tsoying" });
        state.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = state.NextId(), SideId = "red", Kind = OrderKind.CapturePort, BaseId = "white_beach", WarPlan = 2, Status = OrderStatus.Active,
                                                       Title = "War plan, Okinawa: take White Beach", Issued = state.Now, Deadline = state.Now.AddDays(6), Required = 1 });
        state.BaseOwner["tsoying"] = "red";
        // (The update: "Kyushu" inserted at index 1.)
        red.warPlan.Insert(1, new WarPlanEntry { side = "red", name = "Kyushu", target = "sasebo", hours = 12, days = 4, points = 50, renown = 30 });
        var sim = new CampaignSim(state, RedNav, new FixedCatalog());
        Assert.True(state.WarPlanDone.Count == 0 && state.WarPlanDealtWith.SetEquals(new[] { "red/tsoying/Taiwan", "red/white_beach/Okinawa" }),
            "by key: " + string.Join(", ", state.WarPlanDealtWith));
        Assert.True(state.AdmiraltyOrders.Single(o => o.BaseId == "white_beach").WarPlanKey == "red/white_beach/Okinawa", "the open order's entry");
        sim.State.Now = red.start.AddHours(12.1);
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.AdmiraltyOrders.Any(o => o.BaseId == "sasebo" && o.WarPlanKey == "red/sasebo/Kyushu" && o.Status == OrderStatus.Offered), "the new entry offered when due");
        Assert.True(sim.State.AdmiraltyOrders.Count(o => o.BaseId == "white_beach") == 1, "White Beach not offered again");
    }

    // An older save's entry passed over (no order behind its index: its base was already ours when it came due),
    // under a list that has since gained an entry before it: read as the entry near its index whose base the player holds, not as
    // whatever the list now has at that index.
    public static void AnOlderSavesPassedOverEntryIsTheOneHeld()
    {
        CampaignDefinition red = CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
        CampaignState state = StateFactory.Create(red, new FixedCatalog());
        // (Saved under the old list: Tsoying (0) offered and taken, White Beach (1) not yet due, Chinhae (2) already red's, passed over.)
        state.WarPlanDone.UnionWith(new[] { 0, 2 });
        state.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = state.NextId(), SideId = "red", Kind = OrderKind.CapturePort, BaseId = "tsoying", WarPlan = 1, Status = OrderStatus.Completed, Title = "War plan, Taiwan: take Tsoying" });
        state.BaseOwner["tsoying"] = "red";
        state.BaseOwner["chinhae"] = "red";
        // (The update: an entry inserted at index 1, so index 2 is now White Beach's.)
        red.warPlan.Insert(1, new WarPlanEntry { side = "red", name = "Kyushu", target = "sasebo", hours = 12, days = 4, points = 50, renown = 30 });
        new CampaignSim(state, RedNav, new FixedCatalog());
        Assert.True(state.WarPlanDealtWith.SetEquals(new[] { "red/tsoying/Taiwan", "red/chinhae/Korea" }), "Chinhae, held, not White Beach: " + string.Join(", ", state.WarPlanDealtWith));
    }

    // Two entries of a side alike (target and name) are refused at load: a save could keep only one of them.
    public static void TwoWarPlanEntriesAlikeAreRefused()
    {
        string text = TestPaths.CampaignForACopy("pacific_1985_red_tide");
        const string Korea = "{ \"side\": \"red\", \"name\": \"Korea\", \"target\": \"chinhae\", \"hours\": 96, \"days\": 10, \"points\": 150, \"renown\": 100, \"penalty\": 30 },";
        Assert.True(text.Contains(Korea), "(Korea's entry)");
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dcm_warplan_{Guid.NewGuid():N}.json");
        System.IO.File.WriteAllText(path, text.Replace(Korea, Korea + "\n    " + Korea));
        try
        {
            CampaignDefinition.Load(path);
            Assert.True(false, "accepted");
        }
        catch (System.IO.InvalidDataException e)
        {
            Assert.True(e.Message.Contains("same \"name\""), e.Message);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    // --- F65: a war-plan base taken before its offer is accepted --------------------------------------------------------------------

    // Tsoying taken while the plan's offer still waits for an answer: done and paid, as if accepted; not "lapsed".
    public static void AWarPlanBaseTakenBeforeAcceptingIsPaid()
    {
        CampaignSim sim = RedSim();
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder taiwan = sim.State.AdmiraltyOrders.Single(o => o.WarPlan != 0);
        Assert.True(taiwan.Status == OrderStatus.Offered, "(offered)");
        int points = sim.State.PointsOf("red"), renown = sim.State.RenownOf("red");
        sim.Invasions.Capture(sim.State.Definition.Base("tsoying"), "red", new List<GroundUnit>());
        Assert.True(taiwan.Status == OrderStatus.Completed && sim.State.PointsOf("red") - points == taiwan.RewardPoints && sim.State.RenownOf("red") - renown == taiwan.RewardRenown
                    && taiwan.RewardRenown == 100 * Admiralty.RewardMultiplier, $"{taiwan.Status}: +{sim.State.PointsOf("red") - points} points, +{sim.State.RenownOf("red") - renown} renown");
        TestWorld.Pass(sim);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(taiwan.Status == OrderStatus.Completed && !sim.State.Messages.Any(m => m.Text.Contains("offer lapsed: War plan, Taiwan")), "not lapsed");
    }

    // White Beach taken before its entry comes due: its order is written and done at once, paid (doubled as any),
    // told as a completed order; not offered again when it comes due.
    public static void AWarPlanBaseTakenBeforeItsOrderIsPaid()
    {
        CampaignSim sim = RedSim();
        sim.Advance(sim.State.Now.AddMinutes(1));
        WarPlanEntry okinawa = sim.State.Definition.warPlan.First(e => e.side == "red" && e.target == "white_beach");
        Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.BaseId == "white_beach") && !sim.State.WarPlanDealtWith.Contains(okinawa.Key), "(not offered yet)");
        int points = sim.State.PointsOf("red"), renown = sim.State.RenownOf("red");
        sim.Invasions.Capture(sim.State.Definition.Base("white_beach"), "red", new List<GroundUnit>());
        AdmiraltyOrder early = sim.State.AdmiraltyOrders.SingleOrDefault(o => o.BaseId == "white_beach" && o.WarPlan != 0);
        Assert.True(early != null && early.Status == OrderStatus.Completed && early.RewardRenown == okinawa.renown * Admiralty.RewardMultiplier
                    && sim.State.PointsOf("red") - points == early.RewardPoints && sim.State.RenownOf("red") - renown == early.RewardRenown,
                    $"paid as done: {early?.Status}, +{sim.State.PointsOf("red") - points} points, +{sim.State.RenownOf("red") - renown} renown");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Admiralty order done: War plan, Okinawa")), "told as a completed order");
        TestWorld.Pass(sim);
        sim.State.Now = sim.State.Definition.start.AddHours(okinawa.hours + 1);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.AdmiraltyOrders.Count(o => o.BaseId == "white_beach" && o.WarPlan != 0) == 1, "not offered again");
    }

    // --- F52: the Amphibious operation beside the war plan --------------------------------------------------------------------------

    // Red Tide's opening: the plan holds Tsoying, White Beach and Chinhae, the nearest bases to invade; the Amphibious operation is
    // offered all the same, on the best base it leaves free.
    public static void AnAmphibiousOperationTakesTheNextBaseFree()
    {
        CampaignSim sim = RedSim();
        sim.Advance(sim.State.Now.AddMinutes(1));
        sim.Admiralty.BeachChance = 0; // (a port is what this is about, not the 25 % beach)
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("red", OperationTemplate.Amphibious);
        Assert.True(operation != null, "an amphibious operation offered");
        AdmiraltyOrder capture = sim.Admiralty.PhasesOf(operation).Single(p => p.Kind == OrderKind.CapturePort);
        Assert.True(!Red.warPlan.Any(e => e.target == capture.BaseId), $"not on a base of the plan: {capture.BaseId}");
    }

    // --- F51: victory on the capture -----------------------------------------------------------------------------------------------

    // The capture that decides the war decides it then (a landing's in Missions, after the step's own check): the campaign is won in
    // that step, and no contact comes up in it (the end panel first); the next step's contacts as ever.
    public static void TheDecisiveCaptureWinsAtOnce()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
        });
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        CampaignState state = sim.State;
        BaseDefinition fuzhou = state.Definition.Base("fuzhou");
        var falls = new HashSet<string>(sim.Invasions.CapturePlace(fuzhou).Select(b => b.id));
        foreach (BaseDefinition b in Victory.Objectives(state, "blue").Where(b => !falls.Contains(b.id)))
            state.BaseOwner[b.id] = "blue";
        Victory.Check(state);
        Assert.True(state.Victor == null && state.OwnerOf("fuzhou") == "red", "(Fuzhou the last)");
        TestWorld.DestroyDefences(sim, "fuzhou");
        TaskForce arg = state.TaskForces.First(t => t.Name == "ARG Tarawa");
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "(under way)");
        arg.Position = GeoPoint.Offset(state.Position(fuzhou), 90, 10);
        arg.Route.Clear();
        arg.LeavingPortUntil = default;
        arg.Mission.HoldSince = state.Now.AddHours(-Invasions.InvadeHours + 0.05);
        // A red frigate at sea in the ARG's sight, out of Fuzhou's 20 nm (its warships there would stop the hold).
        var red = new TaskForce { Id = state.NextId(), Name = "Test Krivak", SideId = "red", Nation = "Soviet", Position = GeoPoint.Offset(state.Position(fuzhou), 90, 32) };
        var krivak = new Hull { Id = state.NextShipId(), UnitIni = "wp_skr_krivak2", Name = "Test Krivak", Fuel = 1 };
        Logistics.Fill(krivak, sim.Catalog.Ship(krivak.UnitIni));
        red.Ships.Add(krivak);
        state.TaskForces.Add(red);
        state.PendingEngagement = null;
        sim.Advance(state.Now.AddMinutes(10));
        Assert.True(state.OwnerOf("fuzhou") == "blue" && state.Victor == "blue" && state.VictoryAt == state.Now, $"won in the step of the capture ({state.Victor})");
        Assert.True(state.PendingEngagement == null, "no contact in that step");
        sim.Advance(state.Now.AddMinutes(10));
        Assert.True(state.PendingEngagement != null, "the next step's contact");
    }
}
