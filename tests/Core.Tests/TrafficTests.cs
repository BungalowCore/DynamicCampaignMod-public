using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

internal static class TrafficTests
{
    private static readonly GeoPoint TaiwanStrait = new GeoPoint(24.3, 119.3);
    private static readonly GeoPoint EastChinaSeaShelf = new GeoPoint(29.5, 123.4);
    private static readonly GeoPoint MidPacific = new GeoPoint(25, 160);
    // Where the first test battle was fought: mid South China Sea, on the Singapore - Japan route.
    private static readonly GeoPoint SouthChinaSea = new GeoPoint(13.68, 113.71);

    private static double Average(GeoPoint center, NeutralKind kind)
    {
        var traffic = new SeaTraffic(TestWorld.Campaign, TestWorld.Nav);
        return Enumerable.Range(1, 12).Average(seed => traffic.Populate(center, new Random(seed)).Count(u => u.Kind == kind));
    }

    public static void MerchantsCrowdTheShippingLanesNotTheOpenOcean()
    {
        double strait = Average(TaiwanStrait, NeutralKind.Merchant), ocean = Average(MidPacific, NeutralKind.Merchant);
        Assert.True(strait >= 8, $"Taiwan Strait: {strait:0.0} merchants on average");
        Assert.True(ocean <= 2.5, $"mid-Pacific: {ocean:0.0} merchants on average");
        double southChinaSea = Average(SouthChinaSea, NeutralKind.Merchant);
        Assert.True(southChinaSea >= 5, $"South China Sea: {southChinaSea:0.0} merchants on average");
    }

    public static void FishingBoatsWorkTheShelfAndTheCoasts()
    {
        double shelf = Average(EastChinaSeaShelf, NeutralKind.Fishing), ocean = Average(MidPacific, NeutralKind.Fishing);
        Assert.True(shelf >= 4, $"East China Sea shelf: {shelf:0.0} fishing boats on average");
        Assert.True(ocean <= 1, $"mid-Pacific: {ocean:0.0} fishing boats on average");
        var boats = new SeaTraffic(TestWorld.Campaign, TestWorld.Nav).Populate(EastChinaSeaShelf, new Random(3)).Where(u => u.Kind == NeutralKind.Fishing);
        Assert.True(boats.All(b => TestWorld.Campaign.traffic.fishing["China"].Contains(b.UnitIni)), "Chinese boats off the Chinese coast");
    }

    public static void NeutralShipsAreAtSea()
    {
        var traffic = new SeaTraffic(TestWorld.Campaign, TestWorld.Nav);
        foreach (GeoPoint center in new[] { TaiwanStrait, EastChinaSeaShelf, new GeoPoint(34.3, 129.8) })
        {
            var units = traffic.Populate(center, new Random(5));
            Assert.True(units.All(u => TestWorld.Nav.IsNavigable(u.Position)), $"all at sea round {center}");
            Assert.True(units.Where(u => u.Waypoint.HasValue).All(u => TestWorld.Nav.IsNavigable(u.Waypoint.Value)), "merchant routes at sea");
            Assert.True(units.All(u => !string.IsNullOrEmpty(u.UnitIni)), "every unit has a type");
        }
    }

    // (0.23: three neutrals started on islands off Hirado, lanes ran across land and a merchant sailed
    // across Goto, battles 526 and 527; a full fix) Round Goto and off Sasebo, on the game's own seabed: every merchant, fishing
    // boat and whale starts on water 20 m deep, every merchant's lane and every wanderer's leg 20 m deep all the way; each sails
    // somewhere, keeps with the boat leading its group, or stays where it is (stopped).
    private static readonly GeoPoint Goto = new GeoPoint(32.9, 129.0), OffSasebo = new GeoPoint(33.15, 129.45);

    private static List<GeoPoint> WayOf(NeutralUnit unit) =>
        new[] { unit.Position }.Concat(unit.Waypoint is GeoPoint w ? new List<GeoPoint> { w } : unit.Way ?? new List<GeoPoint>()).ToList();

    public static void NeutralsRoundGotoKeepToDeepWater()
    {
        var files = new SeabedFiles(Path.GetDirectoryName(TestPaths.Heightmap), p => TestWorld.Nav.DepthM(p));
        var traffic = new SeaTraffic(TestWorld.Campaign, TestWorld.Nav);
        int units = 0, legs = 0;
        foreach (GeoPoint centre in new[] { Goto, OffSasebo })
        {
            Seabed seabed = files.Around(centre);
            var water = new FineWater(seabed.DepthM);
            for (int seed = 1; seed <= 8; seed++)
                foreach (NeutralUnit unit in traffic.Populate(centre, new Random(seed), seabed.DepthM))
                {
                    units++;
                    string what = $"{unit.Kind} (seed {seed}) at {unit.Position}";
                    Assert.True(water.DepthAt(unit.Position) >= NavGrid.OpenWaterDepthM, $"{what}: starts on {water.DepthAt(unit.Position):0} m of water");
                    List<GeoPoint> way = WayOf(unit);
                    for (int i = 1; i < way.Count; i++, legs++)
                        Assert.True(water.Line(way[i - 1], way[i], NavGrid.OpenWaterDepthM, 0), $"{what}: its leg {i} on 20 m of water all the way");
                    Assert.True(way.Count > 1 || unit.Telegraph == 0 || unit.Kind == NeutralKind.Fishing && unit.Way == null, $"{what}: sails, keeps with its group or stays");
                }
        }
        Assert.True(units >= 100 && legs >= 200, $"({units} neutrals, {legs} legs)");
    }

    // ((1.0.1 fishing) Round Goto, among the islands: each boat after its group's first has its station (MissionWriter's
    // StationPosition) on open water as any start (SeaTraffic.OpenAt), none two on one, or none at all (0) where none was open.
    public static void FishingStationsAreOnOpenWater()
    {
        var files = new SeabedFiles(Path.GetDirectoryName(TestPaths.Heightmap), p => TestWorld.Nav.DepthM(p));
        var traffic = new SeaTraffic(TestWorld.Campaign, TestWorld.Nav);
        int stations = 0, none = 0;
        foreach (GeoPoint centre in new[] { Goto, OffSasebo })
        {
            Seabed seabed = files.Around(centre);
            var water = new FineWater(seabed.DepthM);
            for (int seed = 1; seed <= 12; seed++)
                foreach (var group in traffic.Populate(centre, new Random(seed), seabed.DepthM).Where(u => u.Kind == NeutralKind.Fishing).GroupBy(u => u.GroupId))
                {
                    NeutralUnit first = group.First();
                    List<NeutralUnit> after = group.Skip(1).ToList();
                    Assert.True(first.StationEastNm == null && after.All(b => b.StationEastNm.HasValue), $"(seed {seed}) the first none, each after it chosen");
                    List<double> east = after.Select(b => b.StationEastNm.Value).Where(e => e != 0).ToList();
                    Assert.True(east.Distinct().Count() == east.Count, $"(seed {seed}) no two on one station: {string.Join(", ", east)}");
                    foreach (double e in east)
                        Assert.True(SeaTraffic.OpenAt(TestWorld.Nav, water, GeoPoint.Offset(first.Position, e > 0 ? 90 : 270, Math.Abs(e))), $"(seed {seed}) its station {e} nm on open water");
                    stations += east.Count;
                    none += after.Count - east.Count;
                }
        }
        Console.WriteLine($"  {stations} stations on open water, {none} with none open");
        Assert.True(stations >= 5, $"({stations} stations)");
    }

    // The spy ship off Goto: it starts and wanders on water 20 m deep.
    public static void ASpyShipRoundGotoKeepsToDeepWater()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.spyShips = new SpyShipsDefinition { units = { "wp_agi_okean" }, side = "red", nation = "Soviet", chance = 1, laneNm = 100000 });
        var traffic = new SeaTraffic(sim.State.Definition, sim.Nav);
        Seabed seabed = new SeabedFiles(Path.GetDirectoryName(TestPaths.Heightmap), p => sim.Nav.DepthM(p)).Around(Goto);
        var water = new FineWater(seabed.DepthM);
        int spies = 0;
        for (int id = 1; id <= 30; id++)
        {
            var engagement = new Engagement { Id = 9000 + id, Point = Goto, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            if (!(SpyShips.Spawn(sim.State, traffic, sim.Nav, engagement, new List<GeoPoint>(), new Random(id), seabed.DepthM) is NeutralUnit spy))
                continue;
            spies++;
            List<GeoPoint> way = WayOf(spy);
            Assert.True(water.DepthAt(spy.Position) >= NavGrid.OpenWaterDepthM && (way.Count > 1 || spy.Telegraph == 0), $"starts on 20 m of water ({water.DepthAt(spy.Position):0} m at {spy.Position})");
            for (int i = 1; i < way.Count; i++)
                Assert.True(water.Line(way[i - 1], way[i], NavGrid.OpenWaterDepthM, 0), $"its leg {i} on 20 m of water ({spy.Position})");
        }
        Assert.True(spies >= 20, $"({spies} spy ships)");
    }

    // A battle in the Tsushima Strait: its merchants and fishing boats tagged apart from the campaign's units and the spy ship's, each
    // its own (the battle keeps them afloat and off shallows), written so; its whales not.
    public static void NeutralVesselsAreTaggedForTheBattle()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce ours = AiInBattleTests.AtSea(sim, "Escort Flotilla 2", new GeoPoint(34.41, 129.76));
        TaskForce theirs = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", new GeoPoint(35.16, 129.76));
        Engagement engagement = AiInBattleTests.Meet(sim, null, ours, theirs);
        BattlePlan plan = sim.Battles.Plan(engagement, AiInBattleTests.Deploy(ours));
        List<NeutralUnit> vessels = plan.Neutrals.Where(n => n.Kind == NeutralKind.Merchant || n.Kind == NeutralKind.Fishing).ToList();
        Assert.True(vessels.Count >= 3, $"(shipping in the strait: {vessels.Count})");
        Assert.True(vessels.All(n => n.Tag != null && n.Tag.StartsWith($"dcm{engagement.Id}-n")) && vessels.Select(n => n.Tag).Distinct().Count() == vessels.Count
                    && vessels.All(n => plan.Units.All(u => u.Tag != n.Tag)), "each tagged, its own, no campaign unit's");
        Assert.True(plan.Neutrals.Where(n => n.Kind == NeutralKind.MarineLife).All(n => n.Tag == null), "whales not");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "battles-neutrals");
        string path = MissionWriter.Write(plan, "Neutrals", folder);
        try
        {
            string[] lines = File.ReadAllLines(path);
            Assert.True(vessels.All(n => lines.Contains($"CampaignTag={n.Tag}")), "written");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
