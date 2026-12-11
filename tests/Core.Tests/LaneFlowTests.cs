using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N2) What flows over the supply lanes (Sim/Lanes/LaneFlow): production at 2 %,
// pull by need against the bases' limits, capacity from the pool's tonnage over each lane's round trip, the weights 3/2/1 when short,
// proportional cargo, the quality's cut left at the depot, deliveries every 5-7 h, the pool (start, regrowth, buying), strain, the
// transatlantic top-ups, an older save's convoys dissolved, captures at 5 %.
internal static class LaneFlowTests
{
    private static NavGrid _pacificNav;
    private static readonly Dictionary<string, (NavGrid Nav, IUnitCatalog Catalog)> Real = new Dictionary<string, (NavGrid, IUnitCatalog)>();

    // Pacific 1985 with the tests' plain catalogue, no aircraft and no group at sea (nothing threatens a lane but the airfields), the lanes
    // weighed once.
    private static CampaignSim Pacific()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _pacificNav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.Lanes.Update();
        return sim;
    }

    // A playable campaign at its start with the game's units of its year (a new sim each time; the grid and catalogue kept).
    private static CampaignSim Campaign(string folder)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        if (!Real.TryGetValue(folder, out var kept))
            Real[folder] = kept = (new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds),
                                   SnapshotCatalog.Load(definition.start.Year));
        var sim = new CampaignSim(StateFactory.Create(definition, kept.Catalog), kept.Nav, kept.Catalog);
        sim.Lanes.Update();
        return sim;
    }

    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };

    private static void Empty(BaseStock stock)
    {
        foreach (string ammo in stock.Ammo.Keys.ToList())
            stock.Ammo[ammo] = 0;
        stock.ShipFuelT = stock.JetFuelT = 0;
    }

    // Every lane's next delivery far off but `key`'s, due within a minute and carrying for `hours`.
    private static void OnlyDue(CampaignSim sim, string key, double hours = 6)
    {
        foreach (var entry in sim.State.SeaLanes.Deliveries)
        {
            entry.Value.Next = entry.Key == key ? sim.State.Now.AddMinutes(1) : sim.State.Now.AddDays(10);
            entry.Value.Last = entry.Key == key ? sim.State.Now.AddHours(-hours) : sim.State.Now;
        }
    }

    // --- Production --------------------------------------------------------------------------------------

    // Depots make 2 % of their side's targets a day (4 % before) and keep their target and 10 days of that; the side's production in tonnes
    // is that share of its targets' tonnes.
    public static void DepotsMakeTwoPercentADay()
    {
        Assert.True(Supply.DepotShare == 0.02 && Supply.DepotDays == 10, "2 % a day, 10 days kept");
        CampaignSim sim = Pacific();
        BaseStock all = sim.Supply.SideTarget("blue");
        double tons = all.ShipFuelT + all.JetFuelT + all.Ammo.Sum(e => e.Value * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(SupplyClasses.KeyFor(sim.Catalog, e.Key) ?? "")));
        double held = sim.Supply.DepotsOf("blue").Sum(d => Supply.ProductionShare(sim.State, d));
        Assert.InRange(sim.Flow.ProductionT("blue"), tons * 0.02 * held * 0.999, tons * 0.02 * held * 1.001, "blue's production a day (t)");
        BaseDefinition pearl = sim.State.Definition.Base("pearl_harbor");
        BaseStock capacity = sim.Supply.CapacityOf(pearl);
        Assert.InRange(capacity.ShipFuelT - sim.State.TargetOf("pearl_harbor").ShipFuelT, all.ShipFuelT * 0.02 * 10 * Supply.ProductionShare(sim.State, pearl) * 0.999,
            all.ShipFuelT * 0.02 * 10 * Supply.ProductionShare(sim.State, pearl) * 1.001, "Pearl keeps its target and 10 days of its output");
    }

    // --- Asks --------------------------------------------------------------------------------------------

    // A base asks for what it lacks against its two limits, each a share of its own full stock: none past it (no million Harpoons at one
    // base), none when it holds more than its limit; 100 % each by default.
    public static void BasesAskUpToTheirLimits()
    {
        CampaignSim sim = Pacific();
        // ((Rework F3b) A port, not a fleet base (Guam is the 7th Fleet South's: its trunk asks for its storage too, SupplyChainTests).)
        BaseDefinition guam = sim.State.Definition.Base("stirling");
        Assert.True(!SupplyChain.IsHub(sim.State, guam), "(Stirling a port of the Australian Fleet, whose base is Darwin)");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.id == "stirling" || b.port == "stirling"))
            Empty(sim.State.StockOf(b.id));
        BaseStock target = sim.Supply.TargetWithAirfields(guam);
        LaneFlowRow row = sim.Flow.RowOf(guam);
        Assert.True(sim.Flow.LimitsOf("stirling").Weapons == 1 && sim.Flow.LimitsOf("stirling").Fuel == 1, "100 % each by default");
        Assert.True(row != null && Math.Abs(row.LackShipFuelT - target.ShipFuelT) < 1 && target.Ammo.Where(e => e.Value > 0).All(e => Math.Abs(row.Lack[e.Key] - e.Value) < 0.5),
            "empty: it lacks its whole full stock, no more");
        Assert.True(sim.Flow.SetLimits("stirling", 0.5, 0.25) == null, "limits set");
        row = sim.Flow.RowOf(guam);
        Assert.True(Math.Abs(row.LackShipFuelT - target.ShipFuelT * 0.25) < 1 && Math.Abs(row.LackJetFuelT - target.JetFuelT * 0.25) < 1, "fuel up to 25 %");
        Assert.True(target.Ammo.Where(e => e.Value > 1).All(e => Math.Abs(row.Lack[e.Key] - e.Value * 0.5) <= 0.51), "weapons up to 50 % (whole rounds)");
        sim.State.StockOf("stirling").Add(target, 0.6);
        sim.Flow.Invalidate();
        row = sim.Flow.RowOf(guam);
        Assert.True(row.LackShipFuelT == 0 && row.Lack.Count == 0 && row.AskT == 0, "above both limits: it asks nothing");
        Assert.True(sim.Flow.SetLimits("stirling", 2, -1) == null && sim.Flow.LimitsOf("stirling").Weapons == 1 && sim.Flow.LimitsOf("stirling").Fuel == 0, "clamped to 0-100 %");
        sim.Flow.SetLimits("stirling", 1, 1);
        Assert.True(!sim.State.SeaLanes.Limits.ContainsKey("stirling"), "both at 100 %: nothing kept");
    }

    // --- Tonnage ------------------------------------------------------------------------------------------

    // A lane's round trip is twice its length at 72 kn (12 kn x 6 on the map); its tonnage demand is its ask x that; with tonnage to spare
    // every lane gets its demand's share of it, so a long lane holds more tonnage for the same tonne a day: capacity = share / round trip.
    public static void CapacityIsTonnageOverTheRoundTrip()
    {
        // ((F5) 12 kn at 3x: 36, 72 at 6x.)
        Assert.True(LaneFlow.MapKnots == 36, "convoys at 36 kn on the map");
        CampaignSim sim = Pacific();
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
            Empty(sim.State.StockOf(b.id));
        SideFlow flow = sim.Flow.FlowOf("blue");
        sim.State.SeaLanes.Tonnage["blue"] = flow.Rows.Sum(r => r.DemandT) * 2;
        flow = sim.Flow.FlowOf("blue");
        List<LaneFlowRow> rows = flow.Rows.Where(r => r.AskT > 100).OrderBy(r => r.Lane.LengthNm).ToList();
        Assert.True(rows.Count >= 2, $"(lanes asking: {rows.Count})");
        foreach (LaneFlowRow row in rows)
        {
            Assert.InRange(row.RoundTripDays, 2 * row.Lane.LengthNm / 36 / 24 * 0.999, 2 * row.Lane.LengthNm / 36 / 24 * 1.001, $"{row.Lane.Key}'s round trip (days)");
            Assert.InRange(row.DemandT, row.AskT * row.RoundTripDays * 0.999, row.AskT * row.RoundTripDays * 1.001, $"{row.Lane.Key}'s tonnage demand");
            Assert.InRange(row.CapacityT, row.ShareT / row.RoundTripDays * 0.999, row.ShareT / row.RoundTripDays * 1.001, $"{row.Lane.Key}'s capacity");
            Assert.InRange(row.Strain, 0.499, 0.501, $"{row.Lane.Key}: twice the tonnage it needs, strain 50 %");
        }
        LaneFlowRow near = rows.First(), far = rows.Last();
        Assert.True(far.ShareT / far.AskT > near.ShareT / near.AskT * 1.5, $"{far.Lane.Key} ({far.Lane.LengthNm:0} nm) holds more tonnage a tonne than {near.Lane.Key} ({near.Lane.LengthNm:0} nm)");
    }

    // The side's asks past its tonnage: the tonnage goes by priority, 3/2/1 (High/Medium/Low): a High lane served three times the share of
    // its demand a Low one is; none past its demand.
    public static void ShortTonnageGoesByPriority()
    {
        CampaignSim sim = Pacific();
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
            Empty(sim.State.StockOf(b.id));
        List<LaneFlowRow> asking = sim.Flow.FlowOf("blue").Rows.Where(r => r.AskT > 100 && !r.Lane.TopUp).ToList();
        LaneFlowRow high = asking[0], medium = asking[1], low = asking[2];
        sim.State.SupplyPriorities[high.To.id] = SupplyPriority.High;
        sim.State.SupplyPriorities[low.To.id] = SupplyPriority.Low;
        sim.Flow.Invalidate();
        sim.State.SeaLanes.Tonnage["blue"] = asking.Sum(r => r.DemandT) * 0.05;
        SideFlow flow = sim.Flow.FlowOf("blue");
        double Served(LaneFlowRow r) => flow.Rows.First(x => x.Lane.Key == r.Lane.Key) is LaneFlowRow x ? x.ShareT / x.DemandT : 0;
        Assert.InRange(Served(high) / Served(low), 2.99, 3.01, "High three times Low");
        Assert.InRange(Served(medium) / Served(low), 1.99, 2.01, "Medium twice Low");
        Assert.InRange(flow.Rows.Sum(r => r.ShareT), flow.TonnageT * 0.999, flow.TonnageT * 1.001, "all the tonnage given");
        Assert.True(flow.Strain > 1 && flow.Rows.Where(r => r.AskT > 0).All(r => r.Strain > 1), $"short everywhere: strain {flow.Strain:P0}");

        // (None past its demand: with a little short, High lanes are served whole, and the rest share what is left.)
        sim.State.SeaLanes.Tonnage["blue"] = flow.Rows.Sum(r => r.DemandT) * 0.95;
        flow = sim.Flow.FlowOf("blue");
        Assert.True(flow.Rows.Where(r => r.Priority == SupplyPriority.High && r.DemandT > 0).All(r => Math.Abs(r.ShareT - r.DemandT) < 1)
                    && flow.Rows.All(r => r.ShareT <= r.DemandT + 1), "High served whole, none past its demand");
    }

    // A lane short of capacity carries weapons and fuel in proportion to what is lacking (each item of what its depot gives cut by the same
    // share), the tonnes it carries its capacity over the hours since its last delivery.
    public static void AShortLaneCarriesInProportion()
    {
        CampaignSim sim = Pacific();
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
            Empty(sim.State.StockOf(b.id));
        sim.State.SeaLanes.Tonnage["blue"] = sim.Flow.FlowOf("blue").Rows.Sum(r => r.DemandT) * 0.1;
        LaneFlowRow row = sim.Flow.FlowOf("blue").Rows.Where(r => r.AvailShipFuelT > 100 && r.Avail.Count > 0 && !r.Lane.TopUp).OrderByDescending(r => r.Avail.Values.Sum()).First();
        foreach (LaneSegment segment in row.Lane.Segments)
            sim.Lanes.StateOf(segment).Quality = 100;
        double ask = row.AvailT, capacity = row.CapacityT, fuelAsked = row.AvailShipFuelT, roundsAsked = row.Avail.Values.Sum();
        Assert.True(capacity * 6 / 24 < ask, "(the lane is short)");
        Assert.InRange(row.AskT, 0, row.AvailT + 1e-6, "(a day's ask: no more than the depot gives)");
        Assert.True(row.Ask.All(e => Math.Abs(e.Value - Math.Min(row.Lack[e.Key] / LaneFlow.AskDays, row.Avail[e.Key])) < 1e-6)
                    && Math.Abs(row.AskShipFuelT - Math.Min(row.LackShipFuelT / LaneFlow.AskDays, row.AvailShipFuelT)) < 1e-6, "a day's ask: the lack over 3 days, as far as the depot gives it");
        OnlyDue(sim, row.Lane.Key, hours: 6);
        BaseStock arrived = null;
        double carried = 0;
        sim.Flow.Delivered += (lane, got, tonnes) => { if (lane.Key == row.Lane.Key) (arrived, carried) = (got, tonnes); };
        sim.Advance(sim.State.Now.AddMinutes(2));
        Assert.True(arrived != null, "delivered");
        Assert.InRange(carried, capacity * 6 / 24 * 0.99, capacity * 6 / 24 * 1.01, "its capacity over 6 hours");
        double share = carried / ask;
        Assert.InRange(arrived.ShipFuelT / fuelAsked, share * 0.99, share * 1.01, "fuel cut by that share");
        Assert.InRange(arrived.Ammo.Values.Sum() / roundsAsked, share * 0.9 - 0.02, share * 1.1 + 0.02, "weapons cut by the same share");
    }

    // What arrives is the cargo x the lane's quality (its weakest segment); what the quality holds back stays at the depot.
    public static void TheQualityCutStaysAtTheDepot()
    {
        CampaignSim sim = Pacific();
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
            Empty(sim.State.StockOf(b.id));
        LaneFlowRow row = sim.Flow.FlowOf("blue").Rows.Where(r => r.AskShipFuelT > 100 && !r.Lane.TopUp).OrderBy(r => r.Lane.Segments.Count).First();
        foreach (LaneSegment segment in row.Lane.Segments)
            sim.Lanes.StateOf(segment).Quality = 80;
        sim.Lanes.StateOf(row.Lane.Segments.Last()).Quality = 40;
        Assert.True(sim.Lanes.QualityOf(row.Lane).Quality == 40, "the weakest segment's");
        OnlyDue(sim, row.Lane.Key);
        BaseStock depot = sim.State.StockOf(row.From.id);
        double before = depot.ShipFuelT, arrivedT = 0, carriedT = 0, fuel = 0;
        sim.Flow.Delivered += (lane, got, tonnes) => { if (lane.Key == row.Lane.Key) (arrivedT, carriedT, fuel) = (sim.Supply.TonsOf(got), tonnes, got.ShipFuelT); };
        sim.Advance(sim.State.Now.AddMinutes(2));
        Assert.True(carriedT > 0, "(delivered)");
        Assert.InRange(arrivedT, carriedT * 0.4 * 0.95 - 50, carriedT * 0.4 * 1.05 + 50, $"40 % of {carriedT:0} t arrives");
        Assert.InRange(before - depot.ShipFuelT, fuel - 1, fuel + 1, "the depot gives what arrives only: the rest stays");
    }

    // ((1.0.1 package 7, item 2: deliveries and raids) Each delivery kept in its lane's record (the last three): when, the
    // tonnes loaded and arrived (loaded x quality), the quality, the weakest segment's causes; the Logistics readout from it (NEXT, the rhythm,
    // Next, the last three, Held back with every cause, "no deliveries recorded yet" in an older save); saved, an older save reading none.
    public static void ALanesLastThreeDeliveriesAreKept()
    {
        CampaignSim sim = Pacific();
        CampaignState state = sim.State;
        foreach (BaseDefinition b in Supply.Destinations(state, "blue"))
            Empty(state.StockOf(b.id));
        LaneFlowRow row = sim.Flow.FlowOf("blue").Rows.Where(r => r.AskShipFuelT > 100 && !r.Lane.TopUp).OrderBy(r => r.Lane.Segments.Count).First();
        foreach (LaneSegment segment in row.Lane.Segments)
            sim.Lanes.StateOf(segment).Quality = 80;
        LaneDelivery record = state.SeaLanes.Deliveries[row.Lane.Key];
        Assert.True(record.Recent.Count == 0, "(none kept yet)");
        LogisticsReadout.DeliveriesReadout none = LogisticsReadout.Deliveries(sim, row.To);
        Assert.True(none != null && none.NoneYet == "no deliveries recorded yet" && none.Last.Count == 0 && none.HeldShare == null, "none recorded yet");
        Assert.True(none.Rhythm == $"a ship from {row.From.name} every 5 to 7 hours" && none.Next.StartsWith("in about "), $"{none.Rhythm} / {none.Next}");
        for (int i = 0; i < 4; i++)
        {
            OnlyDue(sim, row.Lane.Key);
            sim.Advance(state.Now.AddMinutes(2));
        }
        Assert.True(record.Recent.Count == LaneDelivery.RecentKept && record.Recent.All(r => r.LoadedT > 0 && Math.Abs(r.ArrivedT - Math.Round(r.LoadedT * r.Quality / 100, 1)) < 0.2),
                    $"the last three, loaded x quality: {string.Join("; ", record.Recent.Select(r => $"{r.ArrivedT}/{r.LoadedT} at {r.Quality}"))}");
        Assert.True(record.Recent.Zip(record.Recent.Skip(1), (a, b) => a.At <= b.At).All(x => x), "the oldest first");

        LogisticsReadout.DeliveriesReadout readout = LogisticsReadout.Deliveries(sim, row.To);
        Assert.True(readout.NoneYet == null && readout.Last.Count == 3 && readout.Last.All(p => p.Text.Contains(" of ") && p.Text.EndsWith(" t")), string.Join(" | ", readout.Last.Select(p => p.Text)));
        Assert.True(readout.HeldShare.StartsWith("−") && readout.HeldText.Contains($"stayed at {row.From.name} (not lost)."), $"{readout.HeldShare}{readout.HeldText}");
        Assert.True(LogisticsReadout.NextCell(sim, row.To, false, false).EndsWith(" h") && LogisticsReadout.NextCell(sim, row.To, true, false) == "makes its own"
                    && LogisticsReadout.NextCell(sim, row.To, false, true) == "hourly", "NEXT");

        // Saved; an older save (no record) reads none.
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "P7", PlayerSideId = "blue", CampaignTime = state.Now };
        string saved = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        LaneDelivery back = loaded.SeaLanes.Deliveries[row.Lane.Key];
        Assert.True(back.Recent.Count == 3 && back.Recent.Select(r => (r.At, r.LoadedT, r.ArrivedT, r.Quality)).SequenceEqual(record.Recent.Select(r => (r.At, r.LoadedT, r.ArrivedT, r.Quality))), "saved");
        string older = System.Text.RegularExpressions.Regex.Replace(saved, ",\"Recent\":\\[[^\\]]*\\]", "");
        Assert.True(!older.Contains("\"Recent\":[{"), "(the records taken out)");
        CampaignState old = CampaignSave.Read(older, state.Definition, out _, out refused);
        Assert.True(old != null && old.SeaLanes.Deliveries.Values.All(d => d.Recent.Count == 0), refused ?? "an older save: none");
    }

    // --- Deliveries ---------------------------------------------------------------------------------------

    // Each lane delivers every 5-7 h, to the minute, seeded by the game and the lane: never all on the clock, never all together.
    public static void DeliveriesComeEveryFiveToSevenHours()
    {
        CampaignSim sim = Pacific();
        var intervals = new List<double>();
        var at = new List<DateTime>();
        sim.Flow.Delivered += (lane, got, tonnes) =>
        {
            LaneDelivery record = sim.State.SeaLanes.Deliveries[lane.Key];
            intervals.Add((record.Next - record.Last).TotalHours);
        };
        Assert.True(sim.State.SeaLanes.Deliveries.Count == sim.Lanes.Network.Lanes.Count, "a record for each lane");
        Dictionary<string, DateTime> firsts = sim.State.SeaLanes.Deliveries.ToDictionary(d => d.Key, d => d.Value.Next);
        List<DateTime> first = firsts.Values.ToList();
        Assert.True(first.Distinct().Count() > first.Count / 2 && first.Count(t => t.Minute == 0) < first.Count / 2, "the first ones spread, not on the hour");
        // ((Rework P2) Each contact passed over (TestWorld.Pass): the game master's landing ships, red's at sea taken out here, let its plan mount
        // a landing, and a contact with it stopped the clock for the rest of the two days.)
        for (int i = 0; i < 6 * 24 * 2; i++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(intervals.Count > sim.Lanes.Network.Lanes.Count * 4, $"{intervals.Count} deliveries in 2 days");
        Assert.True(intervals.All(h => h >= LaneFlow.IntervalMinHours - 1e-9 && h <= LaneFlow.IntervalMaxHours + 1e-9), "each 5-7 h after the last");
        Assert.True(intervals.Select(h => Math.Round(h, 2)).Distinct().Count() > intervals.Count / 4, "not the same interval each time");
        CampaignSim again = Pacific();
        Assert.True(again.State.SeaLanes.Deliveries.All(d => firsts.TryGetValue(d.Key, out DateTime was) && was == d.Value.Next), "seeded: the same for the same game");
        again.State.GroupSeed = 12345;
        again.State.SeaLanes.Deliveries.Clear();
        again.Flow.FlowOf("blue");
        Assert.True(again.State.SeaLanes.Deliveries.Count(d => firsts[d.Key] != d.Value.Next) > firsts.Count / 2, "another game's otherwise");
    }

    // (F17) A base's depot changed by the player: its lane from the new depot drawn at once (the network's Version, the map's
    // cue), the old one gone; its first delivery from the new depot 48 h after the change, none before, then every 5-7 h as any lane; the
    // Logistics row and the base screen say "First delivery from X in about 48 h" until then. Back to its usual depot: 48 h again. The
    // AI's reroute (its choice, the lanes drawn again at the next hour) waits 48 h from its change too.
    public static void ChangingADepotDelaysItsFirstDelivery()
    {
        CampaignSim sim = Pacific();
        CampaignState state = sim.State;
        BaseDefinition b = Supply.Destinations(state, "blue").First(x => Supply.SourceOf(state, x) is BaseDefinition d && sim.Lanes.Network.Lane(d.id + ">" + x.id) != null
                                                                      && sim.Supply.DepotsOf("blue").Count(o => o.id != d.id && o.id != x.id) > 0 && !state.IsDepot(x)
                                                                      && SupplyChain.ChoosesDepot(state, x));
        BaseDefinition usual = Supply.SourceOf(state, b);
        BaseDefinition other = sim.Supply.DepotsOf("blue").Where(d => d.id != usual.id && d.id != b.id).OrderBy(d => GeoPoint.DistanceNm(state.Position(d), state.Position(b))).First();
        var delivered = new List<(string Key, DateTime At)>();
        sim.Flow.Delivered += (lane, got, tonnes) => delivered.Add((lane.Key, state.Now));
        int version = sim.Lanes.Version;
        DateTime changed = state.Now;
        Assert.True(sim.Supply.SetSource(b, other) == null, "the choice taken");
        string key = other.id + ">" + b.id;
        Assert.True(sim.Lanes.Version > version && sim.Lanes.Network.Lane(key) != null && sim.Lanes.Network.Lane(usual.id + ">" + b.id) == null,
                    $"{key} drawn at once, {usual.id}>{b.id} gone");
        Assert.True(state.SeaLanes.Deliveries[key].Next == changed.AddHours(LaneFlow.FirstDeliveryHours) && !state.SeaLanes.Deliveries.ContainsKey(usual.id + ">" + b.id),
                    $"its first delivery 48 h on: {state.SeaLanes.Deliveries[key].Next:dd HH:mm}");
        string line = LogisticsReadout.FirstDelivery(sim, b);
        Assert.True(line == $"First delivery from {other.name} in about 48 h (its depot was changed).", $"said: {line}");
        Assert.True(LogisticsReadout.InflowLine(sim, b).StartsWith(line), "the base screen's inflow line says it first");
        // (Saved: a save loaded in the 48 h still waits for it.)
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Depot", CampaignTime = state.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.SeaLanes.SourceChanged.TryGetValue(b.id, out DateTime kept) && kept == changed
                    && loaded.SeaLanes.Deliveries[key].Next == changed.AddHours(LaneFlow.FirstDeliveryHours), "the change and its wait saved");
        for (int h = 0; h < 47; h++)
        {
            state.PendingEngagement = null;
            sim.Advance(state.Now.AddHours(1));
        }
        Assert.True(!delivered.Any(d => d.Key == key), "nothing from the new depot within 47 h");
        Assert.True(LogisticsReadout.FirstDelivery(sim, b)?.Contains("in about 1 h") == true, $"an hour to go: {LogisticsReadout.FirstDelivery(sim, b)}");
        for (int h = 0; h < 2; h++)
        {
            state.PendingEngagement = null;
            sim.Advance(state.Now.AddHours(1));
        }
        Assert.True(delivered.Count(d => d.Key == key) == 1 && delivered.First(d => d.Key == key).At >= changed.AddHours(LaneFlow.FirstDeliveryHours),
                    "its first delivery 48 h after the change");
        Assert.True(LogisticsReadout.FirstDelivery(sim, b) == null && state.SeaLanes.Deliveries[key].Next > state.Now.AddHours(LaneFlow.IntervalMinHours - 1.01),
                    "then as any lane");
        // Back to its usual depot: the same rule.
        DateTime back = state.Now;
        sim.Supply.SetSource(b, null);
        Assert.True(state.SeaLanes.Deliveries[usual.id + ">" + b.id].Next == back.AddHours(LaneFlow.FirstDeliveryHours), "back to its usual depot: 48 h again");
        // The same depot chosen again: no change, no wait.
        DateTime next = state.SeaLanes.Deliveries[usual.id + ">" + b.id].Next;
        sim.Supply.SetSource(b, usual);
        Assert.True(state.SeaLanes.Deliveries[usual.id + ">" + b.id].Next == next, "its own depot chosen: nothing changes");

        // The AI's reroute: its choice recorded as Commander.Reroute does, the lanes drawn again at the next hour, 48 h from its change.
        BaseDefinition red = Supply.Destinations(state, "red").First(x => Supply.SourceOf(state, x) is BaseDefinition d && sim.Lanes.Network.Lane(d.id + ">" + x.id) != null
                                                                     && sim.Supply.DepotsOf("red").Any(o => o.id != d.id && o.id != x.id) && !state.IsDepot(x)
                                                                     && SupplyChain.ChoosesDepot(state, x));
        BaseDefinition redUsual = Supply.SourceOf(state, red), redOther = sim.Supply.DepotsOf("red").First(d => d.id != redUsual.id && d.id != red.id);
        DateTime rerouted = state.Now;
        state.SupplySources[red.id] = redOther.id;
        state.SupplySourceSides[red.id] = "red";
        sim.Flow.SourceChanged(red, redraw: false);
        Assert.True(sim.Lanes.Network.Lane(redOther.id + ">" + red.id) == null, "(the AI's: drawn at the next hour)");
        state.PendingEngagement = null;
        sim.Advance(state.Now.AddHours(1));
        string redKey = redOther.id + ">" + red.id;
        Assert.True(sim.Lanes.Network.Lane(redKey) != null && state.SeaLanes.Deliveries[redKey].Next == rerouted.AddHours(LaneFlow.FirstDeliveryHours),
                    $"the AI's rerouted lane first delivers 48 h after its change: {state.SeaLanes.Deliveries.GetValueOrDefault(redKey)?.Next:dd HH:mm}");

        // The new depot taken within the 48 h: said in the base's row, the lane from the next depot, held to the same hour.
        DateTime again = state.Now;
        sim.Supply.SetSource(b, other);
        sim.Invasions.Capture(other, "red", new List<GroundUnit>());
        BaseDefinition fallback = Supply.SourceOf(state, b);
        string lost = LogisticsReadout.FirstDelivery(sim, b);
        Assert.True(fallback != null && fallback.id != other.id && lost == $"Its new depot, {other.name}, was lost; first delivery from {fallback.name} in about 48 h.", $"said: {lost}");
        Assert.True(state.SeaLanes.Deliveries[fallback.id + ">" + b.id].Next == again.AddHours(LaneFlow.FirstDeliveryHours), "still 48 h from the change");
    }

    // --- The pool -----------------------------------------------------------------------------------------

    // Each campaign's sides start with its share of the need: Pacific 1985 60 %, Red Tide 95 %, Atlantic 1972 65 % (campaign.json); the
    // numbers printed.
    public static void PoolsStartAtTheirCampaignsShare()
    {
        var expected = new Dictionary<string, double> { ["east_asia_1985"] = 0.6, ["pacific_1985_red_tide"] = 0.95, ["atlantic_1972_hold_the_gap"] = 0.65 };
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            foreach (SideDefinition side in sim.State.Definition.sides)
            {
                double need = sim.Flow.NeedOf(side.id), have = sim.Flow.TonnageOf(side.id);
                Console.WriteLine($"    {folder} {side.id}: production {sim.Flow.ProductionT(side.id):N0} t/day, need {need:N0} t, start {have:N0} t ({have / need:P0}), "
                                  + $"{sim.Lanes.Network.LanesOf(side.id).Count()} lanes, mean round trip {sim.Lanes.Network.LanesOf(side.id).Select(LaneFlow.RoundTripDays).DefaultIfEmpty(0).Average():0.0} days");
                Assert.True(need > 0, $"{folder} {side.id}: lanes to carry for");
                double want = sim.State.IsPlayerSide(side.id) ? expected[folder] : 1;
                Assert.InRange(have / need, want - 0.001, want + 0.001, $"{folder} {side.id}'s start share (the AI's side 100 %)");
            }
        }
    }

    // The pool regrows 1 % of the need a day, up to the need; sinkings take tonnage off (never below none).
    public static void ThePoolRegrowsAndSinks()
    {
        CampaignSim sim = Pacific();
        double need = sim.Flow.NeedOf("blue");
        sim.State.SeaLanes.Tonnage["blue"] = need * 0.5;
        sim.Advance(sim.State.Now.Date.AddDays(1).AddMinutes(1));
        Assert.InRange(sim.Flow.TonnageOf("blue") / sim.Flow.NeedOf("blue"), 0.5099, 0.5101, "+1 % of the need in a day");
        sim.State.SeaLanes.Tonnage["blue"] = sim.Flow.NeedOf("blue") * 0.995;
        sim.Advance(sim.State.Now.Date.AddDays(1).AddMinutes(1));
        Assert.InRange(sim.Flow.TonnageOf("blue") / sim.Flow.NeedOf("blue"), 0.9999, 1.0001, "up to the need, no more");
        sim.State.SeaLanes.Tonnage["blue"] = 25000;
        Assert.True(sim.Flow.SinkTonnage("blue", 10000) == 10000 && sim.Flow.TonnageOf("blue") == 15000, "a sinking takes its tonnage");
        Assert.True(sim.Flow.SinkTonnage("blue", 1e6) == 15000 && sim.Flow.TonnageOf("blue") == 0, "never below none");
        // (N2) A merchant is 2 % of its side's need: what sinking one takes, what a named convoy's three take.
        need = sim.Flow.NeedOf("blue");
        sim.State.SeaLanes.Tonnage["blue"] = need;
        Assert.True(Math.Abs(sim.Flow.MerchantTonnageOf("blue") - need * 0.02) < 1e-6 && Math.Abs(sim.Flow.SinkMerchants("blue", 3) - need * 0.06) < 1e-6
                    && Math.Abs(sim.Flow.TonnageOf("blue") - need * 0.94) < 1e-6, "three merchants sunk: 6 % of the need");
    }

    // (N2) A day's ask is a third of the lack, but a lane with capacity to spare carries all the depot gives of the lack
    // (its capacity over the hours since the last): an empty base fills over a few days, topping up toward full.
    public static void BasesFillOverAFewDays()
    {
        CampaignSim sim = Pacific();
        // ((Rework F3b) A port, not a fleet base (Guam is the 7th Fleet South's: its trunk asks for its storage too, SupplyChainTests).)
        BaseDefinition guam = sim.State.Definition.Base("stirling");
        Assert.True(!SupplyChain.IsHub(sim.State, guam), "(Stirling a port of the Australian Fleet, whose base is Darwin)");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.id == "stirling" || b.port == "stirling"))
            Empty(sim.State.StockOf(b.id));
        double target = sim.Supply.TargetWithAirfields(guam).ShipFuelT;
        LaneFlowRow row = sim.Flow.RowOf(guam);
        // (Its depot with plenty to spare: the lane alone sets the pace. (Pearl Harbor also tops up Yokosuka, and
        // through it Japan's bases: those and Yokosuka full, so its trunk asks for nothing, nor its ships.)
        sim.State.StockOf(row.From.id).ShipFuelT = sim.State.TargetOf(row.From.id).ShipFuelT + 10 * target;
        foreach (LaneFlowRow fed in sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "yokosuka" || r.To.id == "yokosuka").ToList())
            sim.State.StockOf(fed.To.id).Add(sim.Supply.TargetWithAirfields(fed.To));
        sim.Flow.Invalidate();
        row = sim.Flow.RowOf(guam);
        Assert.InRange(row.AskShipFuelT, row.LackShipFuelT / 3 - 1, row.LackShipFuelT / 3 + 1, "a day's ask: a third of the lack");
        var days = new List<double>();
        for (int day = 0; day < 4; day++)
        {
            for (int h = 0; h < 24; h++)
            {
                // (Tonnage to spare, the lane's quality at 100, no contact holding the clock: the fill alone.)
                sim.State.PendingEngagement = null;
                sim.State.SeaLanes.Tonnage["blue"] = sim.Flow.NeedOf("blue") * 3;
                foreach (LaneSegment segment in row.Lane.Segments)
                    sim.Lanes.StateOf(segment).Quality = 100;
                sim.Advance(sim.State.Now.AddHours(1));
            }
            days.Add(sim.Supply.Holdings(guam).Have.ShipFuelT / target);
        }
        Console.WriteLine($"    Guam's ship fuel, day by day: {string.Join(", ", days.Select(d => $"{d:P0}"))}");
        Assert.True(days[0] > 0.2 && days.Zip(days.Skip(1), (a, b) => b >= a - 0.01).All(x => x) && days[3] > 0.8, "filling day by day, past 80 % in 4 days");
    }

    // Tonnage bought: +5 % of the need for 60 points, at once, any number of times; not without the points.
    public static void TonnageIsBoughtForPoints()
    {
        CampaignSim sim = Pacific();
        double need = sim.Flow.NeedOf("blue"), have = sim.Flow.TonnageOf("blue");
        sim.State.Points["blue"] = 2 * LaneFlow.BuyCost + 5;
        Assert.True(sim.Flow.BuyTonnage("blue") == null && sim.Flow.BuyTonnage("blue") == null, "bought twice");
        Assert.InRange(sim.Flow.TonnageOf("blue") - have, need * 0.1 - 1, need * 0.1 + 1, "+5 % of the need each time");
        Assert.True(sim.State.PointsOf("blue") == 5 && sim.Flow.BuyTonnage("blue") != null, "60 points each; not without them");
        sim.State.Points["red"] = LaneFlow.BuyCost;
        Assert.True(sim.Flow.BuyTonnage("red") == null && sim.State.PointsOf("red") == 0, "either side may buy");
    }

    // --- Strain -------------------------------------------------------------------------------------------

    // Strain = tonnes a day asked / capacity, per base (its lane's; an airfield with a port, its port's), per lane, per side: green under
    // 80 %, amber to 100 %, red past it.
    public static void StrainIsAskedOverCapacity()
    {
        Assert.True(LaneFlow.StrainLevelOf(0.79) == StrainLevel.Green && LaneFlow.StrainLevelOf(0.8) == StrainLevel.Amber
                    && LaneFlow.StrainLevelOf(1.0) == StrainLevel.Amber && LaneFlow.StrainLevelOf(1.01) == StrainLevel.Red, "the thresholds");
        CampaignSim sim = Pacific();
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
            Empty(sim.State.StockOf(b.id));
        SideFlow flow = sim.Flow.FlowOf("blue");
        LaneFlowRow row = flow.Rows.First(r => r.AskT > 0);
        Assert.InRange(sim.Flow.StrainOfLane(row.Lane.Key), row.AskT / row.CapacityT * 0.999, row.AskT / row.CapacityT * 1.001, "the lane's");
        Assert.True(sim.Flow.StrainOfBase(row.To) == sim.Flow.StrainOfLane(row.Lane.Key), "its base's");
        Assert.InRange(sim.Flow.StrainOfSide("blue"), flow.AskT / flow.CapacityT * 0.999, flow.AskT / flow.CapacityT * 1.001, "the side's: all asks over all capacities");
        if (sim.State.Definition.bases.FirstOrDefault(b => b.kind == BaseKind.AirBase && b.port == row.To.id) is BaseDefinition field)
            Assert.True(sim.Flow.StrainOfBase(field) == sim.Flow.StrainOfBase(row.To), "an airfield with a port: its port's");
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
            sim.State.StockOf(b.id).Add(sim.Supply.TargetWithAirfields(b));
        // ((Rework F3b) A fleet base that is no depot holds 2x its own full stock: its storage full too.)
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue").Where(b => SupplyChain.IsHub(sim.State, b)))
            sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id), SupplyChain.HubShare - 1);
        // (A topped-up depot, Yokosuka from Pearl Harbor, asks its trunk for its own lack too: full as well.)
        foreach (BaseDefinition d in sim.State.Definition.bases.Where(d => d.side == "blue" && sim.State.Definition.bases.Any(t => t.topsUp.Contains(d.id))))
            sim.State.StockOf(d.id).Add(sim.Supply.TargetWithAirfields(d));
        sim.Flow.Invalidate();
        Assert.True(sim.Flow.StrainOfSide("blue") == 0 && sim.Flow.StrainOfBase(row.To) == 0, "every base full: no strain");
    }

    // --- Atlantic 1972's top-ups ---------------------------------------------------------------------------

    // A depot that tops up others sends its spare (above its own target) over its topsUp lane to a receiving depot, which asks for its own
    // lack (up to its target, not its 10 days of production on top) and what its own lanes lack that its spare can't give them (N2:
    // Europe's unmet needs passed on), shared between the topsUp lanes into it by what their depots can spare (rework N3; since
    // F18, Norfolk's alone into Faslane: Halifax is no depot, so Norfolk's lane asks for all of it).
    public static void DepotsTopUpAcrossTheAtlantic()
    {
        CampaignSim sim = Campaign("atlantic_1972_hold_the_gap");
        BaseDefinition faslane = sim.State.Definition.Base("faslane");
        BaseStock target = sim.Supply.TargetWithAirfields(faslane);
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.id == "faslane" || b.port == "faslane"))
            Empty(sim.State.StockOf(b.id));
        sim.State.StockOf("faslane").ShipFuelT = target.ShipFuelT * 0.5;
        sim.State.StockOf("norfolk").ShipFuelT = sim.State.TargetOf("norfolk").ShipFuelT + 50000;
        LaneFlowRow row = sim.Flow.RowOf("norfolk>faslane");
        // ((Rework F3b) Faslane no depot: the Striking Fleet's base, Norfolk's trunk into it the same rule as the top-up was.)
        Assert.True(row != null && row.Lane.Trunk, "Norfolk's trunk to Faslane");
        double unmet = sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "faslane" && r.Lane.Feeder).Sum(r => r.LackShipFuelT - r.AvailShipFuelT);
        Assert.True(unmet > 0, "(Faslane, with no spare, can't give its own lanes anything)");
        // ((F18) Norfolk's the only topsUp lane into Faslane: all of it.)
        Assert.True(sim.Flow.FlowOf("blue").Rows.Count(r => (r.Lane.TopUp || r.Lane.Trunk) && r.To.id == "faslane") == 1 && sim.Flow.RowOf("halifax>faslane") == null, "Norfolk's lane alone");
        Assert.InRange(row.LackShipFuelT, target.ShipFuelT * 0.5 + unmet - 1, target.ShipFuelT * 0.5 + unmet + 1, "Faslane's own lack and its lanes' unmet needs, all on Norfolk's lane");
        Assert.True(row.AskShipFuelT > 0 && row.AskShipFuelT <= 50000 + 1, "asked out of Norfolk's spare");
        sim.State.StockOf("norfolk").ShipFuelT = sim.State.TargetOf("norfolk").ShipFuelT;
        sim.Flow.Invalidate();
        Assert.True(sim.Flow.RowOf("norfolk>faslane").AskShipFuelT == 0, "none from Norfolk at its own target");
        sim.State.StockOf("norfolk").ShipFuelT += 50000;
        double before = sim.State.StockOf("faslane").ShipFuelT;
        OnlyDue(sim, "norfolk>faslane");
        sim.Advance(sim.State.Now.AddMinutes(2));
        Assert.True(sim.State.StockOf("faslane").ShipFuelT > before, $"Faslane topped up ({before:0} -> {sim.State.StockOf("faslane").ShipFuelT:0} t)");
        // (Halifax a port now, its lane from Norfolk, the need counting no trunk of its own.)
        Assert.True(sim.Flow.RowOf("norfolk>halifax") is LaneFlowRow halifax && !halifax.Lane.TopUp, "Halifax supplied from Norfolk like any port");
    }

    // The Pacific campaigns' trunk, like Faslane's: Yokosuka makes less than its bases use (production 0.4) and Pearl
    // Harbor tops it up across the Pacific: in both Pacific campaigns its top-up lane asks out of Pearl's spare and delivers. (What a cut
    // trunk does to the bases behind it: DepotsTopUpAcrossTheAtlantic's sibling, the transatlantic cut, the same code.)
    public static void PearlTopsUpYokosuka()
    {
        foreach (string folder in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignSim sim = Campaign(folder);
            BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.id == "yokosuka" || b.port == "yokosuka"))
                Empty(sim.State.StockOf(b.id));
            sim.State.StockOf("pearl_harbor").ShipFuelT = sim.State.TargetOf("pearl_harbor").ShipFuelT + 50000;
            Assert.True(sim.Flow.RowOf("pearl_harbor>yokosuka") is LaneFlowRow row && row.Lane.Trunk && row.AskShipFuelT > 0, $"{folder}: Pearl Harbor's trunk to Yokosuka, asking");
            // ((Rework F3b) Yokosuka no depot: the 7th Fleet North's base, drawing from Pearl Harbor over a trunk.)
            Assert.True(!sim.State.IsDepot(yokosuka), $"{folder}: Yokosuka no depot");
            double before = sim.State.StockOf("yokosuka").ShipFuelT;
            OnlyDue(sim, "pearl_harbor>yokosuka");
            sim.Advance(sim.State.Now.AddMinutes(2));
            Assert.True(sim.State.StockOf("yokosuka").ShipFuelT > before, $"{folder}: Yokosuka topped up");
        }
    }

    // (Rework N3) Several topsUp lanes into one depot share its lack by what each topping depot can spare (none of the
    // campaigns has two since F18: BySpare checked alone).
    public static void TopUpsShareBySpare()
    {
        double[] parts = LaneFlow.BySpare(90, new double[] { 20, 10 });
        Assert.True(Math.Abs(parts[0] - 60) < 1e-9 && Math.Abs(parts[1] - 30) < 1e-9, $"by spare: {parts[0]}, {parts[1]}");
        parts = LaneFlow.BySpare(90, new double[] { 0, 0 });
        Assert.True(parts[0] == 45 && parts[1] == 45, "evenly with none to spare");
    }

    // (N2) The transatlantic trunk matters: with Norfolk's lane to Faslane cut (its own stretch at 5 %), what reaches
    // Faslane's bases over a few days falls, Faslane at its own target at the start (nothing of its own to spare beyond its output).
    public static void CuttingTheAtlanticTrunkStarvesEurope()
    {
        double Inflow(bool cut)
        {
            CampaignSim sim = Campaign("atlantic_1972_hold_the_gap");
            BaseStock faslane = sim.State.StockOf("faslane");
            faslane.Clear();
            // ((Rework F3b) A quarter of its full stock: a fleet base now shares its whole stock with its ports at once, so what keeps
            // them going after it is the trunk.)
            faslane.Add(sim.State.TargetOf("faslane"), 0.25);
            SupplyLane trunk = sim.Lanes.Network.Lane("norfolk>faslane");
            var faslaneLanes = sim.Lanes.Network.Lanes.Where(l => l.FromId == "faslane").ToList();
            // (Only the trunk's own segments: not those Faslane's own lanes run through.)
            List<LaneSegment> own = trunk.Segments.Where(s => !s.Lanes.Any(l => l.FromId == "faslane")).ToList();
            double inflow = 0;
            sim.Flow.Delivered += (lane, got, tonnes) => { if (lane.FromId == "faslane" && !lane.TopUp) inflow += sim.Supply.TonsOf(got); };
            for (int h = 0; h < 5 * 24; h++)
            {
                if (cut)
                    foreach (LaneSegment segment in own)
                        sim.Lanes.StateOf(segment).Quality = 5;
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddHours(1));
            }
            Assert.True(own.Count > 0 && faslaneLanes.Count > 0, "(the trunk's own stretch, Faslane's lanes)");
            return inflow;
        }
        double open = Inflow(cut: false), cutOff = Inflow(cut: true);
        Console.WriteLine($"    Faslane's bases over 5 days: {open:N0} t with the trunk open, {cutOff:N0} t with it cut");
        Assert.True(cutOff < open * 0.9, $"less reaches Faslane's bases with the trunk cut ({cutOff:N0} t, open {open:N0} t)");
    }

    // --- Routine convoys retired ---------------------------------------------------------------------------

    // A saved state with routine convoys whose lanes' flow hasn't begun (in port, and at sea with cargo and a merchant sunk): its convoys dissolved
    // as the sim opens it: none left, the cargo of the one at sea (its surviving share) back at its depot, their frigates gone with them,
    // the pool the campaign's share of the need times the share of the old fleet still afloat; told once; not again on the next load.
    // ((Rework P1) It was a format 3 save's, whose migration went with the saves from before the enemy rework, refused now: the dissolving as the
    // sim opens such a state (LaneFlow.Start) and the flow's save stay, read here from a current save.)
    public static void RoutineConvoysAreDissolvedAsTheFlowBegins()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.Base("yokosuka").depot = true;
            campaign.Base("shanghai").depot = true;
            campaign.Base("yokosuka").convoys = 2;
            campaign.Base("shanghai").convoys = 2;
            campaign.convoys.merchants["US"] = new List<string> { "civ_ms_freighter_a" };
            campaign.convoys.merchants["Soviet"] = new List<string> { "civ_ms_murom" };
            campaign.convoys.escorts["US"] = "usn_ff_knox_84";
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Convoy == null);
        BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
        TaskForce atSea = sim.Supply.Sail("blue", yokosuka, sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        // (One in port at its depot, as a standing fleet's was.)
        TaskForce inPort = sim.Supply.Sail("blue", yokosuka, sim.State.Definition.Base("sasebo"), new BaseStock());
        inPort.PortId = "yokosuka";
        inPort.Position = sim.State.Position(yokosuka);
        inPort.Route.Clear();
        inPort.Convoy.Phase = ConvoyPhase.InPort;
        inPort.Convoy.ToBaseId = "yokosuka";
        Assert.True(inPort != atSea && sim.State.TaskForces.Count(t => t.Convoy != null) == 2, "(two convoys)");
        sim.Advance(sim.State.Now.AddHours(3));
        atSea.Ships.Remove(atSea.Convoy.Merchants(atSea).First());
        Assert.True(atSea.AtSea && atSea.Convoy.Merchants(atSea).Count() == 2, "(one at sea, a merchant sunk)");
        CampaignState state = sim.State;
        state.ConvoyFleets = true;
        state.SeaLanes.FlowStarted = false;
        state.SeaLanes.Tonnage.Clear();
        state.DepotEscorts.Clear();
        // (An older save's convoys took nothing from a pool.)
        foreach (TaskForce convoy in state.TaskForces.Where(t => t.Convoy != null))
            convoy.Convoy.PoolT = 0;
        int convoys = state.TaskForces.Count(t => t.Convoy != null), afloat = state.TaskForces.Where(t => t.Convoy != null && t.SideId == "blue").Sum(t => t.Convoy.Merchants(t).Count());
        int frigates = state.TaskForces.Count(t => t.Convoy != null && t.SideId == "blue" && t.Ships.Any(s => s.Id == t.Convoy.EscortId));
        double depotFuel = state.StockOf("yokosuka").ShipFuelT;
        string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "v3", CampaignTime = state.Now, PlayerSideId = state.PlayerSideId });
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.TaskForces.Count(t => t.Convoy != null) == convoys && !loaded.SeaLanes.FlowStarted, $"read, its convoys still there ({refused})");
        int messages = loaded.Messages.Count;
        var opened = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(!loaded.TaskForces.Any(t => t.Convoy != null), "no convoy left");
        Assert.InRange(loaded.StockOf("yokosuka").ShipFuelT - depotFuel, 9000 * 2 / 3.0 - 1, 9000 * 2 / 3.0 + 1, "the cargo afloat back at Yokosuka");
        // ((N2) Their frigates gone with them: no reserve, no loss logged, no war will.)
        Assert.True(frigates > 0 && loaded.DepotEscorts.Count == 0 && loaded.Log.Losses.Count == state.Log.Losses.Count && loaded.WarWill.Changes.Count == state.WarWill.Changes.Count,
                    $"its {frigates} frigates stood down with them, not as losses");
        int full = opened.Supply.DepotsOf("blue").Sum(opened.Supply.ConvoysWanted) * Supply.MerchantsPerConvoy;
        double expected = opened.Flow.NeedOf("blue") * opened.Flow.StartShareOf("blue") * afloat / full;
        Assert.InRange(opened.Flow.TonnageOf("blue"), expected * 0.999, expected * 1.001, $"the pool: the start share ({opened.Flow.StartShareOf("blue"):P0}, none in the test campaign) of the need x {afloat} of {full} merchants afloat");
        Assert.True(loaded.SeaLanes.FlowStarted && !loaded.ConvoyFleets, "the flow begun");
        Assert.True(loaded.Messages.Skip(messages).Count(m => m.Text.StartsWith("Routine convoys are retired")) == 1, "told the player");
        string saved = CampaignSave.Write(loaded, new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "v4", CampaignTime = loaded.Now, PlayerSideId = loaded.PlayerSideId });
        Assert.True(CampaignSave.ReadHeaderOf(saved).Format == CampaignSave.FormatVersion, "saved again in the current format");
        CampaignState reloaded = CampaignSave.Read(saved, state.Definition, out _, out _);
        double tonnage = reloaded.SeaLanes.TonnageOf("blue");
        // (Everything the flow keeps, as it was: limits (a 0 among them), each lane's deliveries, the pools' day.)
        Assert.True(reloaded.SeaLanes.PoolGrownThrough == loaded.SeaLanes.PoolGrownThrough && reloaded.SeaLanes.Deliveries.Count == loaded.SeaLanes.Deliveries.Count
                    && loaded.SeaLanes.Deliveries.All(d => reloaded.SeaLanes.Deliveries.TryGetValue(d.Key, out LaneDelivery r) && r.Next == d.Value.Next && r.Last == d.Value.Last && r.Count == d.Value.Count),
                    "the deliveries and the pools' day saved");
        // (Run a little, limits set, written again.)
        opened.Flow.SetLimits("guam", 0, 0.5);
        for (int i = 0; i < 12; i++)
            opened.Advance(loaded.Now.AddHours(1));
        string again = CampaignSave.Write(loaded, new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "v4b", CampaignTime = loaded.Now, PlayerSideId = loaded.PlayerSideId });
        CampaignState back = CampaignSave.Read(again, state.Definition, out _, out _);
        Assert.True(back.SeaLanes.Limits.TryGetValue("guam", out SupplyLimits limits) && limits.Weapons == 0 && limits.Fuel == 0.5 && limits.SideId == "blue", "the limits saved, 0 too");
        Assert.True(back.SeaLanes.Deliveries.Count > 0 && back.SeaLanes.Deliveries.Any(d => d.Value.Count > 0)
                    && loaded.SeaLanes.Deliveries.All(d => back.SeaLanes.Deliveries[d.Key].Next == d.Value.Next && back.SeaLanes.Deliveries[d.Key].Count == d.Value.Count)
                    && back.SeaLanes.PoolGrownThrough == loaded.SeaLanes.PoolGrownThrough && back.SeaLanes.TonnageOf("blue") == loaded.SeaLanes.TonnageOf("blue"),
                    "deliveries made, their Next and Count, the pools' day and tonnage saved");
        new CampaignSim(reloaded, sim.Nav, sim.Catalog);
        Assert.True(reloaded.SeaLanes.TonnageOf("blue") == tonnage && !reloaded.Messages.Skip(messages + 1).Any(m => m.Text.StartsWith("Routine convoys are retired")), "not again");
    }

    // --- Captures -----------------------------------------------------------------------------------------

    // A base taken during the war keeps 5 % of its stock (50 % before); one taken before the war (campaign.json "captured") starts
    // with 55 %.
    public static void ACaptureKeepsFivePercent()
    {
        Assert.True(Invasions.CaptureStockShare == 0.05 && Supply.CapturedStartShare == 0.55, "5 % in the war, 55 % before it");
        CampaignSim sim = Pacific();
        BaseStock guam = sim.State.StockOf("guam");
        Empty(guam);
        guam.ShipFuelT = 10000;
        guam.Add("AntiShip", 100);
        sim.Invasions.Capture(sim.State.Definition.Base("guam"), "red", new List<GroundUnit>());
        Assert.True(sim.State.OwnerOf("guam") == "red" && Math.Abs(guam.ShipFuelT - 500) < 0.01 && guam.AmmoOf("AntiShip") == 5, $"5 % kept ({guam.ShipFuelT:0} t, {guam.AmmoOf("AntiShip")} rounds)");
    }

    // A base's limits are its holder's: the player's on Guam count nothing for the enemy that takes it (it asks up to
    // 100 %), and are gone when the player takes it back.
    public static void LimitsBelongToTheBasesHolder()
    {
        CampaignSim sim = Pacific();
        BaseDefinition guam = sim.State.Definition.Base("guam");
        Assert.True(sim.Flow.SetLimits("guam", 0.2, 0) == null && sim.Flow.LimitsOf("guam").Weapons == 0.2 && sim.Flow.LimitsOf("guam").SideId == "blue", "the player's limits");
        sim.Invasions.Capture(guam, "red", new List<GroundUnit>());
        Assert.True(!sim.State.SeaLanes.Limits.ContainsKey("guam") && sim.Flow.LimitsOf("guam").Weapons == 1 && sim.Flow.LimitsOf("guam").Fuel == 1, "the captor's: 100 % each");
        sim.State.SeaLanes.Limits["guam"] = new SupplyLimits { SideId = "blue", Weapons = 0, Fuel = 0 };
        Assert.True(sim.Flow.LimitsOf("guam").Fuel == 1 && sim.Flow.LimitsOf("guam").Weapons == 1, "another side's limits never count for the holder");
        sim.Lanes.Rebuild();
        sim.Flow.Invalidate();
        LaneFlowRow red = sim.Flow.RowOf(guam);
        BaseStock target = sim.Supply.TargetWithAirfields(guam);
        Assert.True(red == null || Math.Abs(red.LackShipFuelT - Math.Max(0, target.ShipFuelT - sim.Supply.Holdings(guam).Have.ShipFuelT)) < 1, "the enemy's Guam asks up to its full stock");
        sim.Invasions.Capture(guam, "blue", new List<GroundUnit>());
        Assert.True(sim.Flow.LimitsOf("guam").Weapons == 1 && sim.Flow.LimitsOf("guam").Fuel == 1 && !sim.State.SeaLanes.Limits.ContainsKey("guam"), "retaken: back to the default");
    }

    // An older save's "raid shipping to X" phase (an Interdict with no convoy as target, a base's shipping) under way:
    // no enemy convoy is bound there once the routine convoys are dissolved, so it is withdrawn, its operation called off, no renown lost.
    public static void AnOlderSavesShippingRaidIsWithdrawn()
    {
        CampaignSim sim = Pacific();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        var operation = new AdmiraltyOperation { Id = state.NextId(), SideId = player, Name = "Test", Status = OrderStatus.Active, PenaltyRenown = 40 };
        var raid = new AdmiraltyOrder { Id = state.NextId(), SideId = player, Kind = OrderKind.Interdict, Title = "raid shipping to Shanghai", Status = OrderStatus.Active,
                                        BaseId = "shanghai", Required = 2, PenaltyRenown = 30, OperationId = operation.Id, Phase = 1, Issued = state.Now, Deadline = state.Now.AddDays(6) };
        var blockade = new AdmiraltyOrder { Id = state.NextId(), SideId = player, Kind = OrderKind.Blockade, Title = "blockade Shanghai", Status = OrderStatus.Pending,
                                            BaseId = "shanghai", OperationId = operation.Id, Phase = 2 };
        operation.Phases.Add(raid.Id);
        operation.Phases.Add(blockade.Id);
        state.Operations.Add(operation);
        state.AdmiraltyOrders.Add(raid);
        state.AdmiraltyOrders.Add(blockade);
        state.SeaLanes.FlowStarted = false;
        state.ConvoyFleets = true;
        int renown = state.RenownOf(player);
        new CampaignSim(state, sim.Nav, sim.Catalog);
        Assert.True(raid.Status == OrderStatus.Cancelled && operation.Status == OrderStatus.Cancelled && blockade.Status == OrderStatus.Cancelled,
                    $"withdrawn, its operation called off ({raid.Status}, {operation.Status}, {blockade.Status})");
        Assert.True(state.RenownOf(player) == renown, "no renown lost");
    }

    // --- A week of it -------------------------------------------------------------------------------------

    // Each playable campaign run for 7 days from its start, hour by hour: each side's asks, capacity, what arrived, its depots' stock and its
    // pool, day by day (printed; the numbers for the report). Something arrives on every side.
    public static void AWeekOfFlowInEachCampaign()
    {
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            var arrived = sim.State.Definition.sides.ToDictionary(s => s.id, s => 0.0);
            sim.Flow.Delivered += (lane, got, tonnes) => arrived[lane.SideId] += sim.Supply.TonsOf(got);
            double DepotsT(string side) => sim.Supply.DepotsOf(side).Sum(d => sim.Supply.TonsOf(sim.State.StockOf(d.id)));
            double BasesT(string side) => Supply.Destinations(sim.State, side).Sum(b => sim.Supply.TonsOf(sim.State.StockOf(b.id)));
            Console.WriteLine($"    {folder}");
            var total = sim.State.Definition.sides.ToDictionary(s => s.id, s => 0.0);
            for (int day = 1; day <= 7; day++)
            {
                var asked = sim.State.Definition.sides.ToDictionary(s => s.id, s => (Ask: sim.Flow.FlowOf(s.id).AskT, Cap: sim.Flow.FlowOf(s.id).CapacityT));
                foreach (string side in arrived.Keys.ToList())
                    arrived[side] = 0;
                for (int h = 0; h < 24; h++)
                {
                    sim.State.PendingEngagement = null;
                    sim.Advance(sim.State.Now.AddHours(1));
                }
                foreach (SideDefinition side in sim.State.Definition.sides)
                {
                    total[side.id] += arrived[side.id];
                    Console.WriteLine($"      day {day} {side.id}: asked {asked[side.id].Ask:N0} t/day, capacity {asked[side.id].Cap:N0} t/day, arrived {arrived[side.id]:N0} t, "
                                      + $"production {sim.Flow.ProductionT(side.id):N0} t/day, depots {DepotsT(side.id):N0} t, bases {BasesT(side.id):N0} t, pool {sim.Flow.PoolShareOf(side.id):P0}, strain {sim.Flow.StrainOfSide(side.id):P0}");
                }
            }
            foreach (SideDefinition side in sim.State.Definition.sides)
                Assert.True(total[side.id] > 0, $"{folder} {side.id}: something arrived in a week");
        }
    }
}
