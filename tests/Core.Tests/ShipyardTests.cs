using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class ShipyardTests
{
    // The test campaign with ranks (Commodore at 250 renown), a small catalogue and depots (Yokosuka with NAF Atsugi
    // next to it for Blue, Vladivostok with Knevichi for Red); no Red forces at sea. With the test catalogue every
    // ship costs 150 points and takes 40 days, aircraft 40 points and 5 days.
    private static CampaignSim World() => World(null);

    private static CampaignSim World(System.Action<CampaignDefinition> more)
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ranks["blue"] = new List<RankDefinition> { new RankDefinition { name = "Captain", renown = 0 }, new RankDefinition { name = "Commodore", renown = 250 } };
            campaign.ranks["red"] = new List<RankDefinition> { new RankDefinition { name = "Kapitan", renown = 0 } };
            campaign.catalogue.Add(new CatalogueEntry { unit = "usn_ff_knox_84", side = "blue", nation = "US", tier = 0 });
            campaign.catalogue.Add(new CatalogueEntry { unit = "jmsdf_dd_yamagumo", side = "blue", nation = "Japan", tier = 0 });
            campaign.catalogue.Add(new CatalogueEntry { unit = "usn_cg_ticonderoga", side = "blue", nation = "US", tier = 1 });
            // The player's longest build (ScaleSpreadDays mapped, 3.5 days; its cheapest MinShipDays, every other ship's time in proportion).
            campaign.catalogue.Add(new CatalogueEntry { unit = "usn_cvn_nimitz", side = "blue", nation = "US", tier = 1, cost = 1000 });
            campaign.catalogue.Add(new CatalogueEntry { unit = "usaf_f-15c", side = "blue", nation = "US", tier = 0, aircraft = true });
            campaign.catalogue.Add(new CatalogueEntry { unit = "wp_skr_krivak2", side = "red", nation = "Soviet", tier = 0 });
            campaign.Base("yokosuka").depot = true;
            campaign.Base("atsugi").port = "yokosuka";
            campaign.Base("vladivostok").depot = true;
            campaign.Base("knevichi").port = "vladivostok";
            more?.Invoke(campaign);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        return sim;
    }

    private static CatalogueEntry Entry(CampaignSim sim, string unit) => sim.State.Definition.catalogue.First(e => e.unit == unit);

    private static void Days(CampaignSim sim, int days)
    {
        for (int i = 0; i < days * 4; i++)
        {
            // (Contacts don't stop the clock here: the AI's ships, built fast, go out.)
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(6));
        }
    }

    // A nation's ships join at its yard (campaign.json "yards"), its aircraft at the airfield by it; without a yard of
    // its own (or when lost), at the side's first depot; without any depot, nothing is built.
    public static void UnitsJoinAtTheirNationsYard()
    {
        CampaignSim sim = World(c =>
        {
            c.Base("kure").depot = true;
            c.yards["Japan"] = "kure";
        });
        Assert.True(sim.Shipyards.YardFor(Entry(sim, "usn_ff_knox_84"))?.id == "yokosuka", "US ships at Yokosuka");
        Assert.True(sim.Shipyards.YardFor(Entry(sim, "jmsdf_dd_yamagumo"))?.id == "kure", "Japanese ships at Kure");
        Assert.True(sim.Shipyards.YardFor(Entry(sim, "usaf_f-15c"))?.id == "atsugi", "US aircraft at NAF Atsugi, by Yokosuka");
        sim.State.BaseOwner["kure"] = "red";
        Assert.True(sim.Shipyards.YardFor(Entry(sim, "jmsdf_dd_yamagumo"))?.id == "yokosuka", "Kure lost: at Yokosuka");
        CampaignSim none = World(c => c.Base("yokosuka").depot = false);
        Assert.True(none.Shipyards.Order(Entry(none, "usn_ff_knox_84")) != null, "no depot, no orders");
    }

    // An order is paid at once; once built it joins at its yard by itself, as a task force of its own in port, full.
    public static void OrderedShipJoinsAtItsYard()
    {
        CampaignSim sim = World();
        CatalogueEntry knox = Entry(sim, "usn_ff_knox_84");
        // The cheapest ship the player can order: MinShipDays.
        Assert.True(sim.Shipyards.CostOf(knox) == 150 && sim.Shipyards.DaysOf(knox) == Shipyards.MinShipDays, $"cost {sim.Shipyards.CostOf(knox)}, {sim.Shipyards.DaysOf(knox)} days");
        int points = sim.State.PointsOf("blue");
        int before = sim.State.TaskForces.Count(t => t.PortId == "yokosuka" && t.Convoy == null);
        Assert.True(sim.Shipyards.Order(knox) == null, "ordered");
        Assert.True(sim.State.PointsOf("blue") == points - 150, "paid");
        BuildOrder order = sim.State.BuildOrders.Single(o => o.SideId == "blue");
        // ((Rework P2) The player's own days: his order takes its entry's DaysOf, never sped up by any AI rule.)
        Assert.True(order.Days == sim.Shipyards.DaysOf(knox), $"the player's order takes {order.Days} days, its entry {sim.Shipyards.DaysOf(knox)}");
        Assert.True(sim.Shipyards.Deliver(order, "yokosuka") != null, "not ready yet");
        Days(sim, 41);
        Assert.True(!sim.State.BuildOrders.Contains(order), "delivered by itself");
        TaskForce built = sim.State.TaskForces.FirstOrDefault(t => t.PortId == "yokosuka" && t.Ships.Count == 1 && t.Ships[0].UnitIni == "usn_ff_knox_84" && t.InPortSince > sim.State.Definition.start);
        Assert.True(built != null && sim.State.TaskForces.Count(t => t.PortId == "yokosuka" && t.Convoy == null) == before + 1, "a new task force at Yokosuka");
        Assert.True(built.Ships[0].Ammo["sam"] == 40 && built.Ships[0].Fuel == 1, "full");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("commissioned at Yokosuka")), "reported");
    }

    // An order is cancelled for its whole price within a day of ordering (0.22: a mis-click was
    // permanent); after that, or once ready, it stays; the AI's never.
    public static void OrderCancelledWithinADayForItsPrice()
    {
        CampaignSim sim = World();
        CatalogueEntry knox = Entry(sim, "usn_ff_knox_84");
        int points = sim.State.PointsOf("blue");
        Assert.True(sim.Shipyards.Order(knox) == null, "ordered");
        BuildOrder order = sim.State.BuildOrders.Single(o => o.SideId == "blue");
        Assert.True(order.Started != null && sim.Shipyards.Cancellable(order), "started at once, but cancellable for a day");
        Assert.True(sim.Shipyards.Cancel(order) == null && !sim.State.BuildOrders.Contains(order) && sim.State.PointsOf("blue") == points, "cancelled: every point back");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Order cancelled: ") && m.Text.Contains("150 points back")), "told");

        Assert.True(sim.Shipyards.Order(knox) == null, "ordered again");
        order = sim.State.BuildOrders.Single(o => o.SideId == "blue");
        sim.State.Now = sim.State.Now.AddHours(Shipyards.CancelHours + 1);
        Assert.True(!sim.Shipyards.Cancellable(order) && sim.Shipyards.Cancel(order) != null && sim.State.BuildOrders.Contains(order)
                    && sim.State.PointsOf("blue") == points - 150, "a day on: no longer");

        sim.State.Points["red"] = 1000;
        Assert.True(sim.Shipyards.Order(Entry(sim, "wp_skr_krivak2")) == null, "the AI's order");
        Assert.True(!sim.Shipyards.Cancellable(sim.State.BuildOrders.Single(o => o.SideId == "red")), "the AI's: never");
    }

    // A landing ship comes with its troops aboard: as many battalions of its nation's landing force as it lifts, paid
    // with it.
    public static void LandingShipsComeWithTheirTroops()
    {
        CampaignSim sim = World(c =>
        {
            c.ground.units.Add(new GroundUnitTemplate { id = "usmc_bn", name = "Marine Battalion", side = "blue", nation = "US", strength = 4 });
            c.ground.lift["usn_lpd_austin"] = 2;
            c.catalogue.Add(new CatalogueEntry { unit = "usn_lpd_austin", side = "blue", nation = "US", tier = 0 });
        });
        sim.State.Points["blue"] = 1000;
        CatalogueEntry austin = Entry(sim, "usn_lpd_austin");
        Assert.True(sim.Shipyards.TroopsOf(austin).Count == 2, "two battalions");
        Assert.True(sim.Shipyards.OrderCostOf(austin) == sim.Shipyards.CostOf(austin) + 2 * Shipyards.GroundCost, "ship and troops in the price");
        Assert.True(sim.Shipyards.Order(austin) == null, "ordered");
        Days(sim, 41);
        Hull ship = sim.State.TaskForces.Where(t => t.PortId == "yokosuka" && t.InPortSince > sim.State.Definition.start).SelectMany(t => t.Ships).Single(s => s.UnitIni == "usn_lpd_austin");
        List<GroundUnit> aboard = sim.State.GroundUnits.Where(g => g.ShipId == ship.Id).ToList();
        Assert.True(aboard.Count == 2 && aboard.All(g => g.TemplateId == "usmc_bn" && g.BaseId == null), "two Marine battalions aboard");
    }

    // Aircraft: as many as the player chooses, paid each.
    public static void AircraftCountIsChosen()
    {
        CampaignSim sim = World();
        sim.State.Points["blue"] = 1000;
        CatalogueEntry eagle = Entry(sim, "usaf_f-15c");
        // Two thirds of 3 days + a day per 20 points (whole days), then (rework A) 0.3 of that to the half day, half a day to 3.
        double old = System.Math.Max(1, System.Math.Round(2.0 / 3 * (3 + sim.Shipyards.CostOf(eagle) / 20.0)));
        double days = System.Math.Max(0.5, System.Math.Min(3, System.Math.Round(0.3 * old * 2, System.MidpointRounding.AwayFromZero) / 2));
        Assert.True(sim.Shipyards.DaysOf(eagle) == days, $"{sim.Shipyards.DaysOf(eagle)} days, {days} expected");
        Assert.True(sim.Shipyards.OrderCostOf(eagle, aircraft: 6) == 6 * sim.Shipyards.CostOf(eagle), "six paid each");
        Assert.True(sim.Shipyards.Order(eagle, aircraft: 6) == null, "six ordered");
        Assert.True(sim.State.BuildOrders.Single(o => o.SideId == "blue").Count == 6, "a flight of six");
    }

    // A higher tier needs the rank; renown brings promotion, announced once, and unlocks it.
    public static void RankUnlocksTheNextTier()
    {
        CampaignSim sim = World();
        CatalogueEntry tico = Entry(sim, "usn_cg_ticonderoga");
        // (Theatre Commander: the gate and the news speak of renown, no rank name.)
        string gate = $"{sim.Shipyards.RanksOf("blue").First(r => r.name == "Commodore").renown:N0} renown";
        Assert.True(sim.Shipyards.Order(tico) == $"usn_cg_ticonderoga opens at {gate}.", sim.Shipyards.Order(tico) ?? "ordered");
        sim.State.Renown["blue"] = 300;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.Shipyards.Rank("blue").name == "Commodore", "promoted");
        string news = $"{gate}: a new Shipyard tier is open.";
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith(news)) == 1 && sim.State.Messages.Any(m => m.Text.Contains("usn_cg_ticonderoga")), "announced with what it unlocks");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("Commodore")), "no rank name");
        Assert.True(sim.State.Messages.First(m => m.Text.StartsWith(news)).Kind == MessageKind.Economy, "economy news (0.22: not a shipyard delivery)");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith(news)) == 1, "only once");
        Assert.True(sim.Shipyards.Order(tico) == null, "unlocked");
    }

    // The player's ships are built at their nation's yard only (0.19.1: only 3 shipyards for the player), all it
    // pays for at once ("as long as it has points"): three US frigates building at the US yard; a Japanese destroyer at
    // the Japanese yard. The AI's likewise, all it pays for.
    public static void YardsBuildAllThePlayerPaysFor()
    {
        CampaignSim sim = World(c =>
        {
            c.yards["US"] = "yokosuka";
            c.yards["Japan"] = "kure";
            c.Base("sasebo").depot = true;
        });
        sim.State.Points["blue"] = 1000;
        for (int i = 0; i < 3; i++)
            sim.Shipyards.Order(Entry(sim, "usn_ff_knox_84"));
        List<BuildOrder> knoxes = sim.Shipyards.OrdersOf("blue").ToList();
        Assert.True(knoxes.Count == 3 && knoxes.All(o => o.Started != null && sim.Shipyards.YardFor(o).id == "yokosuka"), "all three building at the US yard");
        sim.Shipyards.Order(Entry(sim, "jmsdf_dd_yamagumo"));
        BuildOrder japanese = sim.Shipyards.OrdersOf("blue").Single(o => o.UnitIni == "jmsdf_dd_yamagumo");
        Assert.True(japanese.Started != null && sim.Shipyards.YardFor(japanese).id == "kure", "the Japanese one at once, at Kure");
        sim.State.Points["red"] = 5000;
        for (int i = 0; i < 3; i++)
            sim.Shipyards.Order(Entry(sim, "wp_skr_krivak2"));
        List<BuildOrder> red = sim.Shipyards.OrdersOf("red").ToList();
        Assert.True(red.Count == 3 && red.All(o => o.Started != null), "the AI's all building too");
    }

    // Aircraft come by the flight into a squadron of their type at the depot's airfield (a new one if none).
    public static void AircraftJoinASquadronAtTheDepot()
    {
        CampaignSim sim = World();
        Assert.True(sim.Shipyards.Order(Entry(sim, "usaf_f-15c")) == null, "a flight of F-15s ordered");
        Assert.True(sim.State.BuildOrders.Single(o => o.SideId == "blue").Count == Shipyards.AircraftPerOrder, "four of them");
        Days(sim, 6);
        // (Delivered by itself at Atsugi, by Yokosuka.)
        Squadron squadron = sim.State.Squadrons.FirstOrDefault(s => s.BaseId == "atsugi" && s.Airframes.Any(a => a.UnitIni == "usaf_f-15c"));
        Assert.True(squadron != null && squadron.Airframes.Count == 4, "a new F-15 squadron at Atsugi");
        // They come with their stores (as a ship comes full): they can fly at once.
        Assert.True(sim.State.StockOf("atsugi").AmmoOf("AirToAir") >= 4 * 4 * Logistics.SortiesPerLoadout, $"Atsugi holds their missiles, {sim.State.StockOf("atsugi").AmmoOf("AirToAir")}");
        Assert.True(sim.State.TargetOf("atsugi").AmmoOf("AirToAir") >= 4 * 4 * Logistics.SortiesPerLoadout, "and wants them");
        Assert.True(sim.Air.Prepare(squadron, "usaf_f-15c", "AirToAir", 4, "Eagle 9", launchWhenReady: false, out string refused) != null, $"a sortie of all four at once ({refused})");
    }

    // A landing force alone (no longer offered to the player, but in the catalogue for its price) is raised at the
    // yard in its days, ashore there.
    public static void LandingForcesAreRaisedAtADepot()
    {
        CampaignSim sim = World(c =>
        {
            c.ground.units.Add(new GroundUnitTemplate { id = "usmc_bn", name = "Marine Battalion", side = "blue", nation = "US", strength = 4 });
            c.catalogue.Add(new CatalogueEntry { unit = "usmc_bn", side = "blue", nation = "US", tier = 0, ground = true });
        });
        CatalogueEntry marines = Entry(sim, "usmc_bn");
        Assert.True(sim.Shipyards.CostOf(marines) == Shipyards.GroundCost && sim.Shipyards.NameOf(marines) == "Marine Battalion", "cost and name");
        // Two thirds of 12 days, 8 on the old scale: (rework A) 2 on the ships' 1 to 6.
        Assert.True(sim.Shipyards.ScaleDaysOf(marines) == 8 && sim.Shipyards.DaysOf(marines) == 2, $"{sim.Shipyards.DaysOf(marines)} days to raise");
        Assert.True(sim.Shipyards.Order(marines) == null, "ordered");
        Days(sim, 3);
        GroundUnit unit = sim.State.GroundUnits.Single(g => g.SideId == "blue");
        Assert.True(unit.BaseId == "yokosuka" && unit.Strength == 4 && unit.Name == "Marine Battalion 1", $"{unit.Name} at {unit.BaseId}");
    }

    // ((Rework P2: the AI no longer builds ships or aircraft) The AI orders nothing: its daily orders, its tiers by days of war,
    // its savings and its cap on the player's fleet went, and their tests with them. Red's points still pay its lane escorts and tonnage.)
    public static void TheAiOrdersNothing()
    {
        CampaignSim sim = World();
        sim.State.Points["red"] = 100000;
        int ships = sim.State.TaskForces.Where(t => t.SideId == "red").Sum(t => t.Ships.Count);
        // ((A "<= ships" check a lost red group would also satisfy) No hull of red's with an id it didn't have at the start, but the
        // game master's own (Hull.CastAdded, AI/Cast): no stray delivery hides behind a loss.)
        var start = new HashSet<int>(sim.State.TaskForces.Where(t => t.SideId == "red").SelectMany(t => t.Ships).Select(s => s.Id));
        Days(sim, 2);
        Assert.True(!sim.State.BuildOrders.Any(o => o.SideId == "red"), "nothing on order for red");
        Assert.True(sim.State.TaskForces.Where(t => t.SideId == "red").Sum(t => t.Ships.Count) <= ships, "no ship given it");
        List<Hull> stray = sim.State.TaskForces.Where(t => t.SideId == "red").SelectMany(t => t.Ships).Where(s => !start.Contains(s.Id) && !s.CastAdded).ToList();
        Assert.True(stray.Count == 0, $"no new hull but the cast's: {string.Join(", ", stray.Select(s => $"{s.Name} ({s.UnitIni}, #{s.Id})"))}");
        Assert.True(sim.Shipyards.TierOf("blue") == sim.Shipyards.RankOf("blue"), "the player's rank for the player");
    }

    // (Rework A: half-day steps, the same order as before; carriers 6 days at most) The old scale's days mapped linearly, 5..20 onto
    // 1..6, to the half day: 5 -> 1, 6-7 -> 1.5, 8 -> 2, 9-10 -> 2.5, 11 -> 3, 12-13 -> 3.5, 14 -> 4, 15-16 -> 4.5, 17 ->
    // 5, 18-19 -> 5.5, 20 -> 6 (a landing force's 8: 2), held to the ends outside. Aircraft 0.3 of theirs, to the half day, half a
    // day to 3: an F-4E's 3 or 4 -> 1, an F/A-18's 5 -> 1.5, a P-3C's 6 -> 2, an F-14's 8 -> 2.5, an E-2C's or a B-52's 10 -> 3. Shown
    // as "1 day", "1.5 days", under a day in hours.
    public static void BuildTimesInHalfDays()
    {
        var table = new Dictionary<int, double>
        {
            [5] = 1, [6] = 1.5, [7] = 1.5, [8] = 2, [9] = 2.5, [10] = 2.5, [11] = 3, [12] = 3.5, [13] = 3.5, [14] = 4, [15] = 4.5,
            [16] = 4.5, [17] = 5, [18] = 5.5, [19] = 5.5, [20] = 6,
        };
        foreach (var (old, days) in table)
            Assert.True(Shipyards.BuildDays(old) == days, $"{old} old days -> {Shipyards.BuildDays(old)}, {days} expected");
        Assert.True(Shipyards.BuildDays(1) == 1 && Shipyards.BuildDays(50) == 6, "held to 1 to 6 (an old save's 50 days: 6)");
        var aircraft = new Dictionary<int, double> { [1] = 0.5, [2] = 0.5, [3] = 1, [4] = 1, [5] = 1.5, [6] = 2, [8] = 2.5, [10] = 3, [12] = 3, [20] = 3 };
        foreach (var (old, days) in aircraft)
            Assert.True(Shipyards.AircraftBuildDays(old) == days, $"aircraft: {old} old days -> {Shipyards.AircraftBuildDays(old)}, {days} expected");
        Assert.True(TimeText.Days(1) == "1 day" && TimeText.Days(1.5) == "1.5 days" && TimeText.Days(5) == "5 days" && TimeText.Days(0.5) == "12 h"
                    && TimeText.Days(0.75) == "18 h", $"as shown: {TimeText.Days(1)}, {TimeText.Days(1.5)}, {TimeText.Days(5)}, {TimeText.Days(0.5)}");
        // A catalogue entry's own days (campaign.json "days", still on the old scale) mapped alike; an order is due in its half days.
        CampaignSim sim = World(c => c.catalogue.Add(new CatalogueEntry { unit = "usn_ffg_oliver_hazard_perry", side = "blue", nation = "US", tier = 0, days = 7 }));
        sim.State.Points["blue"] = 5000;
        CatalogueEntry perry = Entry(sim, "usn_ffg_oliver_hazard_perry");
        Assert.True(sim.Shipyards.DaysOf(perry) == 1.5 && sim.Shipyards.Order(perry) == null, $"(a Perry of 7 catalogue days: {sim.Shipyards.DaysOf(perry)})");
        BuildOrder order = sim.State.BuildOrders.Single(o => o.SideId == "blue");
        Assert.True(order.Days == 1.5 && order.Due == order.Started.Value.AddHours(36), $"due in 36 h ({order.Days} days)");
    }

    // Ships' build times: the player's cheapest MinShipDays, its longest ScaleSpreadDays mapped (0.19: 20 to 50; 0.23.1: 5 to 15,
    // carriers apart; rework A: those mapped onto 1 to 6 days, 15 -> 4.5), the rest in proportion; an AI class cheaper than any of
    // the player's held at MinShipDays. ((Rework P2) The AI's half time went with its orders.)
    public static void BuildTimesSpreadFromMinToMax()
    {
        CampaignSim sim = World(campaign =>
        {
            campaign.catalogue.Add(new CatalogueEntry { unit = "wp_bpk_kara", side = "red", nation = "Soviet", tier = 0 });
            campaign.catalogue.Add(new CatalogueEntry { unit = "wp_ptg_osa2", side = "red", nation = "Soviet", tier = 0, cost = 25 });
            campaign.catalogue.Add(new CatalogueEntry { unit = "usn_cg_leahy", side = "blue", nation = "US", tier = 0, cost = 500 });
        });
        List<CatalogueEntry> ships = sim.Shipyards.CatalogueOf("blue").Where(e => !e.aircraft && !e.ground).ToList();
        Assert.True(ships.Max(sim.Shipyards.DaysOf) == 4.5 && ships.Min(sim.Shipyards.DaysOf) == Shipyards.MinShipDays && Shipyards.MinShipDays == 1,
            $"{ships.Min(sim.Shipyards.DaysOf)} to {ships.Max(sim.Shipyards.DaysOf)} days");
        // 10 days + a day per 5 points, from the cheapest (150: 40) to the Nimitz (1000: 210); a 500-point ship in between: on the old
        // scale 5, 15 and Round(5 + 10 * 70 / 170) = 9; mapped 1, 4.5 and 2.5.
        CatalogueEntry knox = Entry(sim, "usn_ff_knox_84"), nimitz = Entry(sim, "usn_cvn_nimitz"), leahy = Entry(sim, "usn_cg_leahy");
        Assert.True(sim.Shipyards.ScaleDaysOf(nimitz) == Shipyards.ScaleSpreadDays && sim.Shipyards.ScaleDaysOf(knox) == Shipyards.ScaleMinDays
                    && sim.Shipyards.ScaleDaysOf(leahy) == System.Math.Round(5 + 10 * (110 - 40) / 170.0), "the old scale");
        Assert.True(sim.Shipyards.DaysOf(nimitz) == 4.5 && sim.Shipyards.DaysOf(knox) == 1 && sim.Shipyards.DaysOf(leahy) == 2.5,
            $"in proportion: a Knox {sim.Shipyards.DaysOf(knox)} days, a Leahy {sim.Shipyards.DaysOf(leahy)}, a Nimitz {sim.Shipyards.DaysOf(nimitz)}");
        Assert.True(sim.Shipyards.DaysOf(Entry(sim, "wp_ptg_osa2")) == Shipyards.MinShipDays, $"an Osa {sim.Shipyards.DaysOf(Entry(sim, "wp_ptg_osa2"))} days");
    }

    // Loadouts: the class's default comes with it; a later one (1986 in a 1985 campaign) and a special-purpose one
    // (LandAttack) a rank higher, for its weapons' value (CS-rules R3; a tenth more before). A ship keeps the loadout it was ordered in.
    public static void LoadoutsUnlockWithRank()
    {
        CampaignSim sim = World();
        sim.State.Points["blue"] = 1000;
        CatalogueEntry knox = Entry(sim, "usn_ff_knox_84");
        Assert.True(sim.Shipyards.LoadoutsOf(knox).Count == 3, "three loadouts");
        Assert.True(sim.Shipyards.LoadoutUnlocked(knox, "Default") && !sim.Shipyards.LoadoutUnlocked(knox, "Late") && !sim.Shipyards.LoadoutUnlocked(knox, "LandAttack"),
            "only the default at Captain");
        Assert.True(sim.Shipyards.Order(knox, "Late") != null, "Late refused at Captain");
        sim.State.Renown["blue"] = 300;
        Assert.True(sim.Shipyards.LoadoutUnlocked(knox, "Late") && sim.Shipyards.LoadoutUnlocked(knox, "LandAttack"), "both at Commodore");
        // ((Custom weapons, prices as the game's, P1) A class with pools: the loadout's price, the class's plus the game's difference for it (the test Knox's 20), no UpgradeShare.)
        int cost = sim.Shipyards.OrderCostOf(knox), upgraded = sim.Shipyards.OrderCostOf(knox, "LandAttack");
        Assert.True(cost == 150 && upgraded == 170, $"{cost} -> {upgraded} points");
        Assert.True(sim.Shipyards.Order(knox, "LandAttack") == null, "ordered with LandAttack");
        BuildOrder order = sim.State.BuildOrders.Single(o => o.SideId == "blue");
        Assert.True(order.Loadout == "LandAttack" && sim.Shipyards.Describe(order).Contains("LandAttack"), sim.Shipyards.Describe(order));
        Days(sim, 41);
        Hull hull = sim.State.TaskForces.Where(t => t.PortId == "yokosuka").SelectMany(t => t.Ships).Single(s => s.Loadout == "LandAttack");
        Assert.True(Logistics.Aboard(hull, "tlam") == 8 && !hull.Ammo.ContainsKey("ssm"), "loaded as a land-attack ship");
        Assert.True(sim.Logistics.IsFull(hull), "full in its own loadout");
    }
}
