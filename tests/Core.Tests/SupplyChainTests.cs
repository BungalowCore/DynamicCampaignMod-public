using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F3b) The depot chain (Sim/Lanes/SupplyChain), both sides: depots feed the fleet bases over
// trunks, the fleet bases their fleets' ports and airfields over feeders, no port past its fleet base; a fleet base that is a depot feeds its
// fleet directly; a fleet's depot from campaign.json, a lost one falling back to the nearest still held; a lost fleet base handed to the
// fleet's largest port still held, told, back when retaken, the side's own pick first; a fleet base's storage 2x its full stock; the enemy's
// bases still supplied (the numbers printed); an older save switched on load, its stocks kept; the lanes' trunk and feeder flags; the save.
internal static class SupplyChainTests
{
    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    // A campaign at its start with the tests' plain catalogue, no aircraft and no group at sea, the lanes weighed once.
    private static CampaignSim Campaign(string folder)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        if (!Navs.TryGetValue(folder, out NavGrid nav))
            Navs[folder] = nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.Lanes.Update();
        return sim;
    }

    private static FleetDefinition Fleet(CampaignSim sim, string id) => sim.State.Definition.Fleet(id);

    // Every lane of every side in the three campaigns where the chain puts it: into a fleet base not a depot, a trunk from a depot (its
    // fleet's, campaign.json's "depot" while held); into any other base of a fleet, a feeder from that fleet's base (a depot or not), never
    // from a depot past it; top-ups as they were (none left). Pacific 1985: Pearl Harbor (a depot and the 3rd Fleet's base) feeds its
    // ports directly, and Yokosuka (the 7th Fleet North's base, no depot) over a trunk, Yokosuka Sasebo over a feeder;
    // Pearl Harbor feeds Guam (the 7th Fleet South's) over a trunk; Red Tide: Shanghai to Qingdao and Zhanjiang; Hold the Gap: Norfolk to Den
    // Helder and Portsmouth.
    public static void LanesRunThroughTheFleetBases()
    {
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            CampaignState state = sim.State;
            int trunks = 0, feeders = 0;
            foreach (SupplyLane lane in sim.Lanes.Network.Lanes)
            {
                BaseDefinition from = state.Base(lane.FromId), to = state.Base(lane.ToId);
                Assert.True(SupplyChain.On(state, lane.SideId), $"{folder}: the chain on for {lane.SideId}");
                if (lane.TopUp)
                {
                    Assert.True(state.IsDepot(from) && state.IsDepot(to), $"{folder} {lane.Key}: a top-up between depots");
                    continue;
                }
                FleetDefinition fleet = SupplyChain.FleetOf(state, lane.SideId, to);
                BaseDefinition hub = SupplyChain.HubOf(state, lane.SideId, fleet);
                Assert.True(fleet != null && hub != null, $"{folder} {lane.Key}: {to.id} in a fleet with a base");
                if (hub.id == to.id)
                {
                    Assert.True(lane.Trunk && state.IsDepot(from) && from.id == SupplyChain.DepotOf(state, lane.SideId, fleet).id && (fleet.depot == null || from.id == fleet.depot),
                                $"{folder} {lane.Key}: a trunk from its fleet's depot");
                    trunks++;
                }
                else
                {
                    Assert.True(lane.Feeder && from.id == hub.id, $"{folder} {lane.Key}: a feeder from {fleet.name}'s base {hub.id}, no port past it");
                    feeders++;
                }
            }
            Console.WriteLine($"    {folder}: {trunks} trunks, {feeders} feeders, {sim.Lanes.Network.Lanes.Count(l => l.TopUp)} top-ups, unreached: {string.Join(", ", sim.Lanes.Network.Unreached)}");
            Assert.True(feeders > trunks, $"{folder}: feeders and trunks");
        }
        CampaignSim pacific = Campaign("east_asia_1985");
        Assert.True(pacific.Lanes.Network.Lane("yokosuka>sasebo")?.Feeder == true && pacific.Lanes.Network.Lane("pearl_harbor>guam")?.Trunk == true
                    && pacific.Lanes.Network.Lane("pearl_harbor>yokosuka")?.Trunk == true && pacific.Lanes.Network.Lanes.Any(l => l.FromId == "pearl_harbor" && l.Feeder),
                    "Yokosuka feeds Sasebo; Pearl Harbor's trunks to Yokosuka and Guam, and (a depot and the 3rd Fleet's base) its own ports directly");
        Assert.True(pacific.Lanes.Network.Lane("shanghai>qingdao")?.Trunk == true && pacific.Lanes.Network.Lane("shanghai>zhanjiang")?.Trunk == true,
                    "the enemy's chain: Shanghai's trunks to Qingdao and Zhanjiang");
        CampaignSim gap = Campaign("atlantic_1972_hold_the_gap");
        Assert.True(gap.Lanes.Network.Lane("norfolk>den_helder")?.Trunk == true && gap.Lanes.Network.Lane("norfolk>portsmouth")?.Trunk == true
                    && gap.Lanes.Network.Lane("norfolk>faslane")?.Trunk == true && gap.Lanes.Network.Lane("severodvinsk>severomorsk")?.Trunk == true,
                    "Hold the Gap: Norfolk's trunks across the Atlantic, Severodvinsk's to Severomorsk");
        // (A port's choice of depot is refused: it draws from its fleet base; a fleet base's is taken.)
        BaseDefinition sasebo = pacific.State.Base("sasebo"), guam = pacific.State.Base("guam");
        Assert.True(pacific.Supply.SetSource(sasebo, pacific.State.Base("pearl_harbor")) != null && !SupplyChain.ChoosesDepot(pacific.State, sasebo), "a port's depot not chosen");
        Assert.True(SupplyChain.ChoosesDepot(pacific.State, guam) && pacific.Supply.SetSource(guam, pacific.State.Base("sydney")) == null
                    && Supply.SourceOf(pacific.State, guam).id == "sydney", "a fleet base's depot chosen");
    }

    // ((Istanbul's source) The chain runs in Red Storm Rising and the tutorial too (their sectors baked, beta build 1's
    // stale comments said otherwise): each side's ports and airfields draw from their fleet's base, the fleet base from its depot; Istanbul
    // taken by red is the Black Sea Fleet's (its sectors hold the Black Sea and the Mediterranean) and draws from Sevastopol.
    public static void RedStormRisingAndTheTutorialRunTheChain()
    {
        foreach (string folder in new[] { "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignSim sim = Campaign(folder);
            CampaignState state = sim.State;
            foreach (SideDefinition side in state.Definition.sides)
            {
                Assert.True(SupplyChain.On(state, side.id), $"{folder}: the chain on for {side.id}");
                int fed = 0;
                foreach (BaseDefinition b in Supply.Destinations(state, side.id))
                {
                    FleetDefinition fleet = SupplyChain.FleetOf(state, side.id, b);
                    BaseDefinition hub = SupplyChain.HubOf(state, side.id, fleet);
                    Assert.True(fleet != null && hub != null, $"{folder} {b.id}: in a fleet of {side.id} with a base");
                    BaseDefinition source = Supply.SourceOf(state, b);
                    if (hub.id == b.id)
                        Assert.True(source != null && state.IsDepot(source) && source.id == SupplyChain.DepotOf(state, side.id, fleet).id, $"{folder} {b.id}: the {fleet.name}'s base, from its depot");
                    else
                    {
                        Assert.True(source?.id == hub.id && !SupplyChain.ChoosesDepot(state, b), $"{folder} {b.id}: from the {fleet.name}'s base {hub.id}, not {source?.id}");
                        fed++;
                    }
                }
                Console.WriteLine($"    {folder} {side.id}: {fed} ports and airfields fed by their fleet's base");
                Assert.True(fed > 0, $"{folder} {side.id}: ports fed by a fleet base");
            }
            BaseDefinition istanbul = state.Base("istanbul");
            sim.Invasions.Capture(istanbul, "red", new List<GroundUnit>());
            Assert.True(state.OwnerOf("istanbul") == "red" && SupplyChain.FleetOf(state, "red", istanbul)?.id == "black_sea_fleet"
                        && Supply.SourceOf(state, istanbul)?.id == "sevastopol" && !SupplyChain.ChoosesDepot(state, istanbul),
                        $"{folder}: Istanbul, red, draws from Sevastopol (not {Supply.SourceOf(state, istanbul)?.id})");
        }
    }

    // (A lost depot falls back to the nearest one still ours) Pearl Harbor taken: the 7th Fleet South's base, Guam, draws from the
    // nearest depot blue still holds; Pearl Harbor retaken: from it again.
    public static void ALostDepotFallsBackToTheNearest()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        FleetDefinition south = Fleet(sim, "7th_fleet_south");
        Assert.True(SupplyChain.DepotOf(state, "blue", south).id == "pearl_harbor", "campaign.json's depot");
        sim.Invasions.Capture(state.Base("pearl_harbor"), "red", new List<GroundUnit>());
        BaseDefinition guam = state.Base("guam");
        BaseDefinition nearest = state.Definition.bases.Where(d => state.IsDepot(d) && state.OwnerOf(d.id) == "blue")
            .OrderBy(d => GeoPoint.DistanceNm(state.Position(d), state.Position(guam))).First();
        Assert.True(SupplyChain.DepotOf(state, "blue", south).id == nearest.id && sim.Lanes.Network.Lane(nearest.id + ">guam")?.Trunk == true,
                    $"the nearest depot still ours: {nearest.id}");
        sim.Invasions.Capture(state.Base("pearl_harbor"), "blue", new List<GroundUnit>());
        Assert.True(SupplyChain.DepotOf(state, "blue", south).id == "pearl_harbor" && sim.Lanes.Network.Lane("pearl_harbor>guam") != null, "back to Pearl Harbor");
    }

    // (A lost fleet base passes to the fleet's largest port still held, the player told, and can pick another) Yokosuka (the 7th
    // Fleet North's base) taken: Kure (major, income 8, before Maizuru by id) its base at once, told, drawing from the fleet's depot (Pearl
    // Harbor); Sasebo's lane from Kure. The side's own pick (Maizuru) counts while it can be; Yokosuka
    // retaken: back there, told. A fleet with no port left (Guam taken: the 7th Fleet South's only one): its bases draw from the nearest
    // depot as before.
    public static void ALostFleetBaseHandsOver()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        FleetDefinition north = Fleet(sim, "7th_fleet_north");
        int told = state.Messages.Count;
        sim.Invasions.Capture(state.Base("yokosuka"), "red", new List<GroundUnit>());
        BaseDefinition kure = state.Base("kure");
        Assert.True(SupplyChain.HubOf(state, "blue", north)?.id == "kure" && state.FleetBasesKnown["blue:7th_fleet_north"] == "kure", "Kure its base at once");
        Assert.True(state.Messages.Skip(told).Any(m => m.SideId == "blue" && m.Text.StartsWith("The 7th Fleet North's base moves to Kure") && m.Text.Contains("Yokosuka is lost")),
                    "the player told");
        BaseDefinition depot = SupplyChain.DepotOf(state, "blue", north);
        Assert.True(depot != null && depot.id != "yokosuka" && sim.Lanes.Network.Lane(depot.id + ">kure")?.Trunk == true && sim.Lanes.Network.Lane("kure>sasebo")?.Feeder == true,
                    $"Kure's trunk from {depot?.id}, Sasebo's feeder from Kure");
        Assert.True(sim.Supply.CapacityOf(kure).ShipFuelT == SupplyChain.HubShare * state.TargetOf("kure").ShipFuelT, "Kure holds 2x now");
        state.FleetBaseChoices["blue:7th_fleet_north"] = "maizuru";
        sim.Lanes.Rebuild();
        Assert.True(SupplyChain.HubOf(state, "blue", north)?.id == "maizuru" && sim.Lanes.Network.Lane("maizuru>sasebo") != null, "the side's pick");
        state.FleetBaseChoices.Clear();
        told = state.Messages.Count;
        sim.Invasions.Capture(state.Base("yokosuka"), "blue", new List<GroundUnit>());
        Assert.True(SupplyChain.HubOf(state, "blue", north)?.id == "yokosuka" && sim.Lanes.Network.Lane("yokosuka>sasebo")?.Feeder == true, "Yokosuka retaken: back there");
        Assert.True(state.Messages.Skip(told).Any(m => m.SideId == "blue" && m.Text.StartsWith("The 7th Fleet North is based at Yokosuka again")), "told");
        // (No port left in the fleet's sectors.)
        sim.Invasions.Capture(state.Base("guam"), "red", new List<GroundUnit>());
        FleetDefinition south = Fleet(sim, "7th_fleet_south");
        Assert.True(SupplyChain.HubOf(state, "blue", south) == null && state.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith("The 7th Fleet South has no port left")),
                    "the 7th Fleet South without a base, told");
        foreach (BaseDefinition b in Supply.Destinations(state, "blue").Where(b => SupplyChain.FleetOf(state, "blue", b)?.id == south.id))
            Assert.True(state.IsDepot(Supply.SourceOf(state, b)), $"{b.id} from a depot as before");
    }

    // (A fleet base holds 2x a port's full stock) Guam (the 7th Fleet South's base, no depot): its capacity 2x its full stock; empty,
    // its trunk asks for its own lack and, apart, its storage (2x), filled from what its depot has left; full to 1x with its feeders full,
    // still its storage; full to 2x, nothing; its feeders draw on what it holds beyond its own target. A port's capacity stays 1x.
    public static void AFleetBaseHoldsTwiceAPortsStock()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        BaseDefinition guam = state.Base("guam"), darwin = state.Base("stirling");
        BaseStock own = state.TargetOf("guam");
        Assert.True(SupplyChain.IsHub(state, guam) && !state.IsDepot(guam) && sim.Supply.CapacityOf(guam).ShipFuelT == 2 * own.ShipFuelT
                    && sim.Supply.CapacityOf(darwin).ShipFuelT == state.TargetOf("stirling").ShipFuelT, "Guam's capacity 2x, Stirling's (a port) 1x");
        foreach (LaneFlowRow fed in sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "guam").ToList())
            state.StockOf(fed.To.id).Add(sim.Supply.TargetWithAirfields(fed.To));
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.id == "guam" || b.port == "guam"))
            foreach (string ammo in state.StockOf(b.id).Ammo.Keys.ToList())
                state.StockOf(b.id).Ammo[ammo] = 0;
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.id == "guam" || b.port == "guam"))
            state.StockOf(b.id).ShipFuelT = state.StockOf(b.id).JetFuelT = 0;
        sim.Flow.Invalidate();
        BaseStock target = sim.Supply.TargetWithAirfields(guam);
        LaneFlowRow trunk = sim.Flow.RowOf("pearl_harbor>guam");
        Assert.True(trunk != null && trunk.Lane.Trunk && Math.Abs(trunk.LackShipFuelT - target.ShipFuelT) < 1 && Math.Abs(trunk.StoreShipFuelT - own.ShipFuelT) < 1,
                    $"empty: its own lack, {trunk?.LackShipFuelT:N0} t of fuel, and its storage apart, {trunk?.StoreShipFuelT:N0} t");
        state.StockOf("guam").ShipFuelT = target.ShipFuelT;
        sim.Flow.Invalidate();
        trunk = sim.Flow.RowOf("pearl_harbor>guam");
        Assert.True(trunk.LackShipFuelT < 1 && Math.Abs(trunk.StoreShipFuelT - own.ShipFuelT) < 1, "full to 1x, its feeders full: still its storage");
        // (Storage last: filled from what Pearl Harbor has left once its other lanes are served. Every base full, Pearl with spare: Guam's
        // storage gets it; one of Pearl's own lanes short of exactly that spare: it gets it all, the storage none.)
        foreach (BaseDefinition b in Supply.Destinations(state, "blue").Where(b => b.id != "guam"))
            state.StockOf(b.id).ShipFuelT = Math.Max(state.StockOf(b.id).ShipFuelT, sim.Supply.TargetWithAirfields(b).ShipFuelT);
        state.StockOf("pearl_harbor").ShipFuelT = state.TargetOf("pearl_harbor").ShipFuelT + 10 * own.ShipFuelT;
        sim.Flow.Invalidate();
        trunk = sim.Flow.RowOf("pearl_harbor>guam");
        Assert.True(Math.Abs(trunk.AvailShipFuelT - own.ShipFuelT) < 1, $"Pearl Harbor's spare to Guam's storage ({trunk.AvailShipFuelT:N0} t)");
        // (A weapon Guam stores and one of Pearl Harbor's own lanes' bases too: every base full of it, Guam at 1x; that base emptied, Pearl
        // with exactly its lack to spare.)
        var pick = sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "pearl_harbor" && !r.Lane.Trunk && !r.Lane.TopUp)
            .SelectMany(r => sim.Supply.TargetWithAirfields(r.To).Ammo.Where(e => e.Value >= 4 && own.AmmoOf(e.Key) >= 4).Select(e => (Row: r, Key: e.Key)))
            .OrderBy(x => x.Row.Lane.Key, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal).First();
        foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == "blue" && !state.IsDepot(b)))
            state.StockOf(b.id).Ammo[pick.Key] = Math.Max(state.StockOf(b.id).AmmoOf(pick.Key), state.TargetOf(b.id).AmmoOf(pick.Key));
        state.StockOf("guam").Ammo[pick.Key] = target.AmmoOf(pick.Key) - (state.Definition.bases.Where(b => b.port == "guam").Sum(b => state.StockOf(b.id).AmmoOf(pick.Key)));
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.id == pick.Row.To.id || b.port == pick.Row.To.id))
            state.StockOf(b.id).Ammo[pick.Key] = 0;
        sim.Flow.Invalidate();
        double lack = sim.Flow.RowOf(pick.Row.Lane.Key).Lack[pick.Key];
        state.StockOf("pearl_harbor").Ammo[pick.Key] = state.TargetOf("pearl_harbor").AmmoOf(pick.Key) + (int)lack;
        sim.Flow.Invalidate();
        LaneFlowRow guamTrunk = sim.Flow.RowOf("pearl_harbor>guam");
        Assert.True(guamTrunk.StoreLack.TryGetValue(pick.Key, out double store) && store >= 1, $"(Guam's storage of {pick.Key} open)");
        Assert.True(Math.Abs(sim.Flow.RowOf(pick.Row.Lane.Key).Avail[pick.Key] - lack) < 0.5 && !guamTrunk.Avail.ContainsKey(pick.Key),
                    $"{pick.Row.Lane.Key} short of all Pearl Harbor spares of {pick.Key}: all of it to it, none to the storage");
        state.StockOf("guam").ShipFuelT = target.ShipFuelT + own.ShipFuelT;
        sim.Flow.Invalidate();
        Assert.True(sim.Flow.RowOf("pearl_harbor>guam").LackShipFuelT < 1 && sim.Flow.RowOf("pearl_harbor>guam").StoreShipFuelT < 1, "full to 2x: nothing");
        // (Its feeders empty: they draw on its spare, beyond its own target; what it can't give them its trunk asks for.)
        LaneFlowRow feeder = sim.Flow.FlowOf("blue").Rows.FirstOrDefault(r => r.From.id == "guam");
        if (feeder != null)
        {
            state.StockOf(feeder.To.id).ShipFuelT = 0;
            sim.Flow.Invalidate();
            feeder = sim.Flow.RowOf(feeder.Lane.Key);
            Assert.True(feeder.Lane.Feeder && feeder.AvailShipFuelT > 0 && feeder.AvailShipFuelT <= state.StockOf("guam").ShipFuelT + 1,
                        $"{feeder.Lane.Key} draws on Guam's stock");
        }
    }

    // (A fleet base that is no depot shares its whole stock, its own full stock a claim beside its feeders' lacks, pro rata by
    // weight: Yokosuka (the 7th Fleet North's base, no depot) at exactly its own full stock of fuel, Sasebo empty, the other ports
    // full: Sasebo gets its share at once (stock x lack / (lack + own), both Medium), not nothing until Yokosuka holds more than its target.)
    public static void AFleetBaseSharesItsStockProRata()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        Assert.True(SupplyChain.IsHub(state, state.Base("yokosuka")) && !state.IsDepot(state.Base("yokosuka")), "(Yokosuka a fleet base, no depot)");
        foreach (LaneFlowRow fed in sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "yokosuka").ToList())
            state.StockOf(fed.To.id).ShipFuelT = Math.Max(state.StockOf(fed.To.id).ShipFuelT, sim.Supply.TargetWithAirfields(fed.To).ShipFuelT);
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.id == "sasebo" || b.port == "sasebo"))
            state.StockOf(b.id).ShipFuelT = 0;
        double own = state.TargetOf("yokosuka").ShipFuelT;
        state.StockOf("yokosuka").ShipFuelT = own;
        sim.Flow.Invalidate();
        LaneFlowRow sasebo = sim.Flow.RowOf("yokosuka>sasebo");
        double lack = sasebo.LackShipFuelT, expected = own * lack / (lack + own);
        Assert.True(lack > 1 && Math.Abs(sasebo.AvailShipFuelT - expected) < 1 + expected * 0.01,
                    $"Sasebo's share of Yokosuka's {own:N0} t: {sasebo.AvailShipFuelT:N0} t (expected {expected:N0})");
        // (What Yokosuka gives away its trunk asks for again: its own lack.)
        sim.State.PendingEngagement = null;
        foreach (var entry in state.SeaLanes.Deliveries)
        {
            entry.Value.Next = entry.Key == "yokosuka>sasebo" ? state.Now.AddMinutes(1) : state.Now.AddDays(10);
            entry.Value.Last = entry.Key == "yokosuka>sasebo" ? state.Now.AddHours(-6) : state.Now;
        }
        foreach (LaneSegment segment in sasebo.Lane.Segments)
            sim.Lanes.StateOf(segment).Quality = 100;
        sim.Advance(state.Now.AddMinutes(2));
        sim.Flow.Invalidate();
        Assert.True(state.StockOf("sasebo").ShipFuelT > 0 && state.StockOf("yokosuka").ShipFuelT < own && sim.Flow.RowOf("pearl_harbor>yokosuka").LackShipFuelT > 0,
                    "delivered from Yokosuka's own stock; its trunk asks for it back");
    }

    // (The merchant tonnage serves every lane's lack before any fleet base's storage: blue's bases empty but Guam (full to 1x, its
    // storage open), tonnage for the lacks alone: each lane its lack's demand, Guam's trunk nothing; more on top: that to the storage.)
    public static void ShippingServesLacksBeforeStorage()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        foreach (BaseDefinition b in Supply.Destinations(state, "blue"))
        {
            BaseStock stock = state.StockOf(b.id);
            foreach (string ammo in stock.Ammo.Keys.ToList())
                stock.Ammo[ammo] = 0;
            stock.ShipFuelT = stock.JetFuelT = 0;
        }
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.id == "guam" || b.port == "guam"))
            state.StockOf(b.id).Add(state.TargetOf(b.id));
        foreach (LaneFlowRow fed in sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "guam").ToList())
            state.StockOf(fed.To.id).Add(sim.Supply.TargetWithAirfields(fed.To));
        state.StockOf("pearl_harbor").Add(state.TargetOf("guam"), 5);
        sim.Flow.Invalidate();
        SideFlow flow = sim.Flow.FlowOf("blue");
        LaneFlowRow trunk = flow.Rows.First(r => r.Lane.Key == "pearl_harbor>guam");
        double lacks = flow.Rows.Sum(r => r.DemandT - r.DemandStoreT);
        Assert.True(trunk.DemandStoreT > 0 && trunk.DemandT - trunk.DemandStoreT < 1, $"(Guam's storage asks {trunk.DemandStoreT:N0} t of shipping, its lack none)");
        state.SeaLanes.Tonnage["blue"] = lacks;
        flow = sim.Flow.FlowOf("blue");
        trunk = flow.Rows.First(r => r.Lane.Key == "pearl_harbor>guam");
        Assert.True(trunk.ShareT < 1 && flow.Rows.All(r => r.ShareT >= r.DemandT - r.DemandStoreT - 1), "the lacks served first, the storage none");
        state.SeaLanes.Tonnage["blue"] = lacks + trunk.DemandStoreT / 2;
        flow = sim.Flow.FlowOf("blue");
        trunk = flow.Rows.First(r => r.Lane.Key == "pearl_harbor>guam");
        Assert.True(Math.Abs(trunk.ShareT - trunk.DemandStoreT / 2) < 1 + trunk.DemandStoreT * 0.01, $"what is left to the storage ({trunk.ShareT:N0} t)");
    }

    // (Both sides use the chain, the enemy's supply checked) The enemy's front bases still supplied: Pacific 1985's red
    // (Chinhae, White Beach, Tsoying, Subic Bay, Singapore) and Hold the Gap's (Frederikshavn, Kiel, Haakonsvern, Istanbul), emptied, after
    // Days of play under the chain and without it (the same campaign, its sectors off: depots straight to every base, as before F3b). The
    // numbers printed; each base supplied, the bases together half of what they got before at least (the
    // depots, only in the rear, move the Pact's supply further back; the balance is left for later).
    public const int Days = 6;

    public static void TheEnemysFrontBasesStillGetSupplied()
    {
        Check("east_asia_1985", "red", "chinhae", "white_beach", "tsoying", "subic_bay", "singapore");
        Check("atlantic_1972_hold_the_gap", "red", "frederikshavn", "kiel", "haakonsvern", "istanbul");
    }

    private static void Check(string folder, string side, params string[] ids)
    {
        (double Fuel, double Ammo) Share(CampaignSim sim, string id)
        {
            BaseStock target = sim.Supply.TargetWithAirfields(sim.State.Base(id));
            var (_, have) = sim.Supply.Holdings(sim.State.Base(id));
            double ammo = target.Ammo.Where(e => e.Value > 0).Sum(e => e.Value), got = target.Ammo.Where(e => e.Value > 0).Sum(e => Math.Min(e.Value, have.AmmoOf(e.Key)));
            return (target.ShipFuelT > 0 ? have.ShipFuelT / target.ShipFuelT : 1, ammo > 0 ? got / ammo : 1);
        }
        var results = new Dictionary<bool, Dictionary<string, (double Fuel, double Ammo)>>();
        foreach (bool chain in new[] { true, false })
        {
            CampaignSim sim = Campaign(folder);
            if (!chain)
            {
                sim.State.Sectors = null;
                sim.Lanes.Rebuild();
            }
            Assert.True(SupplyChain.On(sim.State, side) == chain, $"{folder}: the chain {(chain ? "on" : "off")}");
            foreach (string id in ids)
                foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.id == id || b.port == id))
                {
                    BaseStock stock = sim.State.StockOf(b.id);
                    foreach (string ammo in stock.Ammo.Keys.ToList())
                        stock.Ammo[ammo] = 0;
                    stock.ShipFuelT = stock.JetFuelT = 0;
                }
            sim.Flow.Invalidate();
            DateTime end = sim.State.Now.AddDays(Days);
            while (sim.State.Now < end)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddHours(1));
            }
            results[chain] = ids.ToDictionary(id => id, id => Share(sim, id));
            if (chain)
                Console.WriteLine($"    {folder} {side}: lanes into them under the chain: "
                                  + string.Join(", ", ids.Select(id => sim.Lanes.Network.LanesOf(side).FirstOrDefault(l => l.ToId == id)?.Key ?? id + " (none)")));
        }
        double was = 0, now = 0;
        foreach (string id in ids)
        {
            var (fuelNow, ammoNow) = results[true][id];
            var (fuelWas, ammoWas) = results[false][id];
            Console.WriteLine($"    {folder} {id}: after {Days} days fuel {fuelNow:P0} (before F3b {fuelWas:P0}), weapons {ammoNow:P0} (before {ammoWas:P0})");
            was += fuelWas + ammoWas;
            now += fuelNow + ammoNow;
            Assert.True(fuelNow + ammoNow > 0.05, $"{folder} {id}: still supplied ({fuelNow + ammoNow:0.00} of {fuelWas + ammoWas:0.00})");
        }
        Console.WriteLine($"    {folder}: together {now / ids.Length / 2:P0} of their full stocks (before F3b {was / ids.Length / 2:P0})");
        Assert.True(now >= 0.5 * was, $"{folder}: the enemy's front bases together ({now:0.00} of {was:0.00} before)");
    }

    // (Old saves switch to the chain on load: lanes rebuilt, stocks kept) A save written with the lanes of before (depot to
    // every base: the sectors off while it was written, as a save from before F3b) loads into the chain: trunks and feeders, each delivery's
    // record for the new lanes and none for the old, every base's stock as saved, the fleets' bases recorded without a word; and the chain's
    // records (a fleet base picked, those known) round trip.
    public static void AnOlderSaveSwitchesToTheChain()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        state.Sectors = null;
        state.FleetBasesKnown.Clear();
        sim.Lanes.Rebuild();
        sim.Flow.Update();
        Assert.True(sim.Lanes.Network.Lanes.All(l => l.Role == LaneRole.Plain || l.TopUp) && state.SeaLanes.Deliveries.ContainsKey("cam_ranh>subic_bay") && state.SeaLanes.Deliveries.Keys.Any(k => k.EndsWith(">sasebo")), "(the lanes of before)");
        bool oldLane = state.SeaLanes.Deliveries.Keys.Any(k => k.EndsWith(">kure") && !k.StartsWith("yokosuka"));
        var stocks = state.Stocks.ToDictionary(e => e.Key, e => (e.Value.ShipFuelT, e.Value.JetFuelT, Ammo: e.Value.Ammo.Values.Sum()));
        state.FleetBaseChoices["red:pla_south_sea"] = "yulin";
        state.SeaLanes.DeliveriesInStep = false;
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Chain", CampaignTime = state.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.FleetBaseChoices["red:pla_south_sea"] == "yulin" && loaded.FleetBasesKnown.Count == 0, "the side's pick saved");
        int told = loaded.Messages.Count;
        var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(SupplyChain.On(loaded, "blue") && SupplyChain.On(loaded, "red"), "the chain on as it loads");
        Assert.True(again.Lanes.Network.Lane("pearl_harbor>guam")?.Trunk == true && again.Lanes.Network.Lane("yokosuka>sasebo")?.Feeder == true
                    && again.Lanes.Network.Lane("shanghai>yulin")?.Trunk == true && again.Lanes.Network.Lane("yulin>zhanjiang")?.Feeder == true,
                    "trunks and feeders (the enemy's picked fleet base, Yulin, its trunk)");
        Assert.True(loaded.SeaLanes.Deliveries.Keys.All(k => again.Lanes.Network.Lane(k) != null) && again.Lanes.Network.Lanes.All(l => loaded.SeaLanes.Deliveries.ContainsKey(l.Key)),
                    "a delivery's record for each new lane, none for the old");
        Assert.True(loaded.Stocks.All(e => stocks.TryGetValue(e.Key, out var s) && s.ShipFuelT == e.Value.ShipFuelT && s.JetFuelT == e.Value.JetFuelT && s.Ammo == e.Value.Ammo.Values.Sum()),
                    "every stock as saved");
        Assert.True(loaded.FleetBasesKnown["blue:7th_fleet_north"] == "yokosuka" && loaded.FleetBasesKnown["red:pla_south_sea"] == "yulin"
                    && loaded.Messages.Count == told, "the fleets' bases recorded, nothing told");
        // (Written twice the same: the records sorted.)
        string a = CampaignSave.Write(loaded, header), b = CampaignSave.Write(CampaignSave.Read(a, state.Definition, out _, out _), header);
        Assert.True(a == b, "a save written twice the same");
    }

    // (Trunks thick, feeders thin) The lanes the map draws carry their place in the chain: a trunk ends at a fleet base, a feeder
    // starts at one, a top-up and a plain lane neither; in each campaign, both sides.
    public static void TheLanesKnowTrunksAndFeeders()
    {
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            foreach (SupplyLane lane in sim.Lanes.Network.Lanes)
            {
                BaseDefinition from = sim.State.Base(lane.FromId), to = sim.State.Base(lane.ToId);
                Assert.True(lane.Role == SupplyChain.RoleOf(sim.State, from, to, lane.TopUp), $"{folder} {lane.Key}: its role");
                Assert.True(!lane.Trunk || SupplyChain.IsHub(sim.State, to) && sim.State.IsDepot(from), $"{folder} {lane.Key}: a trunk ends at a fleet base");
                Assert.True(!lane.Feeder || SupplyChain.IsHub(sim.State, from), $"{folder} {lane.Key}: a feeder starts at one");
            }
            foreach (SideDefinition side in sim.State.Definition.sides)
                Assert.True(sim.Lanes.Network.LanesOf(side.id).Any(l => l.Feeder), $"{folder} {side.id}: feeders");
        }
    }

    // --- F3b-2 ------------------------------------------------------------------------------------------------

    // Pacific 1985 with the game's units of 1985 (the shipyard prices and aircraft), its squadrons kept.
    private static CampaignSim Real(string folder)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        if (!Navs.TryGetValue(folder, out NavGrid nav))
            Navs[folder] = nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        IUnitCatalog catalog = SnapshotCatalog.Load(definition.start.Year);
        return new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
    }

    // (Rework F3b-2: requisitions arrive at the fleet the player picks: ships at its fleet base, aircraft at an airfield in its
    // sectors) Pacific 1985: a ship's and an aircraft's choices are blue's four fleets (the default's first); a Knox ordered for the 7th Fleet
    // South joins at Guam, its base, the order carrying the fleet; aircraft for it at an airfield of its sectors; the fleet's base picked
    // elsewhere before delivery: there.
    public static void RequisitionsJoinThePickedFleet()
    {
        CampaignSim sim = Real("east_asia_1985");
        CampaignState state = sim.State;
        state.Points["blue"] = 100000;
        CatalogueEntry knox = state.Definition.catalogue.First(e => e.side == "blue" && !e.aircraft && !e.ground && sim.Shipyards.Unlocked(e));
        List<(FleetDefinition Fleet, BaseDefinition At)> fleets = sim.Shipyards.ChoiceFleets(knox);
        Assert.True(fleets.Select(f => f.Fleet.id).OrderBy(x => x).SequenceEqual(new[] { "3rd_fleet", "7th_fleet_north", "7th_fleet_south", "australian_fleet" })
                    && fleets.All(f => f.At.id == SupplyChain.HubOf(state, "blue", f.Fleet).id), $"the four fleets, at their bases: {string.Join(", ", fleets.Select(f => $"{f.Fleet.id}@{f.At.id}"))}");
        Assert.True(sim.Shipyards.ChoiceYards(knox).Select(b => b.id).SequenceEqual(fleets.Select(f => f.At.id).Distinct()), "the drop-down's rows: the fleets' bases");
        Assert.True(sim.Shipyards.Order(knox, fleetId: "7th_fleet_south") == null, "ordered for the 7th Fleet South");
        BuildOrder order = state.BuildOrders.Last(o => o.SideId == "blue");
        Assert.True(order.FleetId == "7th_fleet_south" && order.YardId == "guam" && sim.Shipyards.DeliversAt(order, out _, out _).id == "guam", "it joins at Guam");
        Assert.True(sim.SetFleetBase("7th_fleet_south", "guam") == null, "(Guam picked: already its base)");
        CatalogueEntry plane = state.Definition.catalogue.FirstOrDefault(e => e.side == "blue" && e.aircraft && e.nation == "US" && sim.Shipyards.Unlocked(e));
        if (plane != null)
        {
            BaseDefinition field = SupplyChain.JoinOf(state, "blue", state.Definition.Fleet("7th_fleet_north"), aircraft: true);
            // (At the fleet base's own airfield, else the one nearest it.)
            BaseDefinition yokosuka = state.Base("yokosuka");
            BaseDefinition nearest = state.Definition.bases.Where(x => x.kind == BaseKind.AirBase && state.OwnerOf(x.id) == "blue")
                .OrderBy(x => GeoPoint.DistanceNm(state.Position(x), state.Position(yokosuka))).ThenBy(x => x.id, StringComparer.Ordinal).First();
            Assert.True(field != null && field.kind == BaseKind.AirBase && (state.Definition.ColocatedAirfield(yokosuka)?.id == field.id || field.port == "yokosuka" || field.id == nearest.id),
                        $"the 7th Fleet North's airfield, at or nearest Yokosuka: {field?.id}");
            Assert.True(sim.Shipyards.Order(plane, fleetId: "7th_fleet_north") == null, "aircraft ordered for it");
            BuildOrder flight = state.BuildOrders.Last(o => o.SideId == "blue");
            Assert.True(flight.FleetId == "7th_fleet_north" && sim.Shipyards.DeliversAt(flight, out _, out _).id == field.id, "they join there");
        }
        // (The 7th Fleet North based at Kure by the player before the Knox is ready: a Knox ordered for it joins at Kure.)
        Assert.True(sim.Shipyards.Order(knox, fleetId: "7th_fleet_north") == null && sim.SetFleetBase("7th_fleet_north", "kure") == null, "(another, its fleet based at Kure)");
        Assert.True(sim.Shipyards.DeliversAt(state.BuildOrders.Last(o => o.SideId == "blue" && !o.Aircraft), out _, out _).id == "kure", "it joins at Kure");
        // ((Rework P2) The AI's new ships at its fleet bases went with its orders (Shipyards.AiShipPort).)
    }

    // (Rework F3b-2: another can be picked in the Command tab's fleet row) A fleet's base picked: one of its ports held (Kure for the
    // 7th Fleet North), its lanes drawn at once from there (Kure to Sasebo, Pearl Harbor's trunk to Kure), saved; a port of another fleet's
    // sectors, the enemy's, or no fleet refused; back to the campaign's.
    public static void AFleetBaseIsPickedInTheCommandTab()
    {
        CampaignSim sim = Campaign("east_asia_1985");
        CampaignState state = sim.State;
        FleetDefinition north = state.Definition.Fleet("7th_fleet_north");
        Assert.True(SupplyChain.PortsOf(state, "blue", north).Select(b => b.id).Contains("kure") && !SupplyChain.PortsOf(state, "blue", north).Any(b => b.id == "guam"),
                    "the choices: its own ports");
        int version = sim.Lanes.Version;
        Assert.True(sim.SetFleetBase("7th_fleet_north", "kure") == null && SupplyChain.HubOf(state, "blue", north).id == "kure", "Kure picked");
        Assert.True(sim.Lanes.Version > version && sim.Lanes.Network.Lane("kure>sasebo")?.Feeder == true && sim.Lanes.Network.Lane("pearl_harbor>kure")?.Trunk == true,
                    "its lanes drawn at once");
        Assert.True(sim.SetFleetBase("7th_fleet_north", "guam") != null && sim.SetFleetBase("7th_fleet_north", "vladivostok") != null
                    && sim.SetFleetBase("pacific_fleet", "vladivostok") != null && sim.SetFleetBase("nothing", "kure") != null, "another fleet's port, the enemy's, the enemy's fleet, none: refused");
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Base", CampaignTime = state.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out _);
        Assert.True(loaded.FleetBaseChoices["blue:7th_fleet_north"] == "kure", "saved");
        Assert.True(sim.SetFleetBase("7th_fleet_north", null) == null && SupplyChain.HubOf(state, "blue", north).id == "yokosuka" && sim.Lanes.Network.Lane("yokosuka>sasebo") != null,
                    "back to Yokosuka");
    }

    // ((No front-line rule for deliveries; two fleets sharing an airfield were one row) Each fleet is its own
    // choice, its order carrying it, even where two fleets' aircraft join at one airfield; a ship for a fleet whose base is on the front line
    // (within 300 nm of an enemy base: Sasebo, the 7th Fleet North's base picked) joins there all the same.
    public static void EachFleetIsAChoiceAndTheFrontLineNoBar()
    {
        CampaignSim sim = Real("east_asia_1985");
        CampaignState state = sim.State;
        state.Points["blue"] = 100000;
        CatalogueEntry knox = state.Definition.catalogue.First(e => e.side == "blue" && !e.aircraft && !e.ground && sim.Shipyards.Unlocked(e));
        Assert.True(sim.SetFleetBase("7th_fleet_north", "sasebo") == null && sim.Shipyards.FrontLine("blue", state.Base("sasebo")), "(Sasebo the base, on the front line)");
        Assert.True(sim.Shipyards.Order(knox, fleetId: "7th_fleet_north") == null, "ordered");
        BuildOrder order = state.BuildOrders.Last(o => o.SideId == "blue");
        Assert.True(sim.Shipyards.DeliversAt(order, out _, out bool fallback).id == "sasebo" && !fallback, "it joins at Sasebo, front line or not");
        // (Two fleets sharing one join point, made so: the 3rd Fleet based where the 7th Fleet South is, its picks kept apart.)
        CatalogueEntry plane = state.Definition.catalogue.FirstOrDefault(e => e.side == "blue" && e.aircraft && e.nation == "US" && sim.Shipyards.Unlocked(e));
        if (plane == null)
            return;
        List<(FleetDefinition Fleet, BaseDefinition At)> fleets = sim.Shipyards.ChoiceFleets(plane);
        Assert.True(fleets.Select(f => f.Fleet.id).Distinct().Count() == fleets.Count && fleets.Count == 4, "a choice per fleet");
        var shared = fleets.GroupBy(f => f.At.id).FirstOrDefault(g => g.Count() > 1);
        foreach (var (fleet, at) in fleets)
        {
            Assert.True(sim.Shipyards.Order(plane, fleetId: fleet.id) == null, $"aircraft for the {fleet.name}");
            Assert.True(state.BuildOrders.Last(o => o.SideId == "blue").FleetId == fleet.id, $"the order carries the {fleet.name}{(shared != null && shared.Key == at.id ? " (sharing its airfield)" : "")}");
        }
    }

    // (Trunks thick, feeders thin, same state colours) The map's widths by a lane's place in the chain.
    public static void TrunksAreDrawnThickFeedersThin()
    {
        Assert.True(SupplyChain.WidthShareOf(LaneRole.Trunk) > SupplyChain.WidthShareOf(LaneRole.Plain) && SupplyChain.WidthShareOf(LaneRole.Plain) > SupplyChain.WidthShareOf(LaneRole.Feeder)
                    && SupplyChain.WidthShareOf(LaneRole.TopUp) == SupplyChain.WidthShareOf(LaneRole.Trunk), "trunk > plain > feeder");
    }}
