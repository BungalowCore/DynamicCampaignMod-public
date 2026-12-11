using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class AirTrafficTests
{
    private static CampaignDefinition _real;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The Pacific east of Japan, on the Tokyo - Honolulu airway (0.19: the Tokyo - Seoul one closed, Seoul occupied); the empty
    // South Pacific, far from any.
    private static readonly GeoPoint OnAirway = new GeoPoint(34.13, 152.0);
    private static readonly GeoPoint SouthPacific = new GeoPoint(-30, 195);

    private static List<NeutralUnit> Over(GeoPoint center, int seed) => new AirTraffic(Real).Populate(center, new Random(seed), 1000);

    // Airliners fly the airways, not the empty ocean: (0.25.1 TEST G1) none at all there, nor 250 nm off an airway (south of the
    // Tokyo - Honolulu one's first leg, away from Tokyo - Anchorage and Tokyo - Guam).
    public static void AirlinersFlyTheAirways()
    {
        double airway = Enumerable.Range(1, 20).Average(seed => Over(OnAirway, seed).Count);
        double ocean = Enumerable.Range(1, 20).Average(seed => Over(SouthPacific, seed).Count);
        GeoPoint tokyo = new GeoPoint(35.77, 140.39), leg = new GeoPoint(33.0, 160.0), mid = GeoPoint.Midpoint(tokyo, leg);
        GeoPoint off = GeoPoint.Offset(mid, GeoPoint.BearingDeg(tokyo, leg) + 90, 250);
        double beside = Enumerable.Range(1, 20).Average(seed => Over(off, seed).Count);
        Assert.True(airway >= 1.0, $"on the Tokyo - Honolulu airway: {airway:0.0} airliners on average");
        Assert.True(ocean == 0, $"South Pacific: {ocean:0.00} airliners on average");
        Assert.True(beside == 0, $"250 nm off the Tokyo - Honolulu airway: {beside:0.00} airliners on average");
    }

    // At cruising flight levels, heading along their airway, in that airway's airlines.
    public static void AirlinersLookTheirPart()
    {
        List<NeutralUnit> planes = Enumerable.Range(1, 20).SelectMany(seed => Over(OnAirway, seed)).ToList();
        Assert.True(planes.All(p => p.Kind == NeutralKind.Airliner && AirTraffic.FlightLevelsFt.Contains(p.AltitudeFt)), "flight levels");
        List<string> airway = Real.traffic.airways.First(w => w.name.StartsWith("Tokyo - Honolulu")).airliners;
        Assert.True(planes.Where(p => GeoPoint.DistanceNm(p.Position, OnAirway) < 60)
                          .All(p => airway.Contains($"{p.UnitIni}/{p.Squadron}")), "the Tokyo - Honolulu airway's airlines");
        double along = GeoPoint.BearingDeg(new GeoPoint(35.77, 140.39), new GeoPoint(33.0, 160.0));
        Assert.True(planes.Count(p => Math.Min(Math.Abs(p.HeadingDeg - along) % 360, Math.Abs(p.HeadingDeg - (along + 180) % 360) % 360) < 25) > planes.Count / 2,
                    "most head along the airway, either way");
        Assert.True(planes.All(p => p.Waypoint is GeoPoint w && Math.Abs(GeoPoint.DistanceNm(p.Position, w) - AirTraffic.LegNm) < 1), "towards a point ahead");
    }

    // Every airliner in the campaign is a civilian type with an airline.
    public static void AirlinersAreKnown()
    {
        var entries = Real.traffic.airliners.Concat(Real.traffic.airways.SelectMany(w => w.airliners)).ToList();
        Assert.True(entries.Count > 0, "(airliners listed)");
        foreach (string entry in entries)
        {
            string unit = AirTraffic.Unit(entry, out string squadron);
            Assert.True(unit.StartsWith("civ_") && squadron != null && squadron.StartsWith("Squadron"), $"{entry}");
        }
    }

    // ((0.25.1 TEST 3: no more "suspended" airways) No campaign suspends an airway; at war, at the front, every airway flies
    // WartimeShare (half) of its peacetime traffic, Tokyo - Shanghai - Beijing as any other; away from the front all of it.
    public static void EveryAirwayFliesHalfAtTheFront()
    {
        Assert.True(AirTraffic.WartimeShare == 0.5, $"(half: {AirTraffic.WartimeShare})");
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(definition.traffic.airways.All(w => !w.suspended), $"{id}: no airway suspended");
        }
        ShippingLane way = Real.traffic.airways.FirstOrDefault(w => w.name.StartsWith("Tokyo - Shanghai"));
        Assert.True(way != null, "(Tokyo - Shanghai - Beijing)");
        // Over its Shanghai - Beijing leg, far from any other airway.
        var leg = new GeoPoint((31.20 + 40.08) / 2, (121.34 + 116.58) / 2);
        double front = new AirTraffic(Real).Density(leg, front: true), away = new AirTraffic(Real).Density(leg);
        Assert.True(Math.Abs(front - away * AirTraffic.WartimeShare) < 1e-9 && away > 0.5, $"half its traffic at the front: density {front:0.00}, {away:0.00} away from it");
    }

    // At the front (bases of both sides near) the airlines fly less: about WartimeShare of the traffic is left.
    public static void AirlinersKeepAwayFromTheFront()
    {
        double peace = Enumerable.Range(1, 40).Average(seed => new AirTraffic(Real).Populate(OnAirway, new Random(seed), 1000).Count);
        double war = Enumerable.Range(1, 40).Average(seed => new AirTraffic(Real, _ => true).Populate(OnAirway, new Random(seed), 1000).Count);
        Assert.True(war <= peace * 0.75 && war >= peace * 0.3 && peace >= 1.0, $"{war:0.0} airliners at the front, {peace:0.0} away from it");

        CampaignSim sim = TestWorld.NewSim();
        Func<GeoPoint, bool> front = AirTraffic.FrontOf(sim.State);
        GeoPoint vladivostok = sim.State.Position(sim.State.Definition.Base("vladivostok")), sasebo = sim.State.Position(sim.State.Definition.Base("sasebo"));
        Assert.True(front(GeoPoint.Midpoint(vladivostok, sasebo)), "the Sea of Japan, between Vladivostok and Sasebo, is the front");
        Assert.True(!front(SouthPacific), "the South Pacific is not");
    }

    // (0.25.1 TEST G1: airliners never spawned) Each campaign at its outbreak, at war everywhere, still has airliners over its
    // battles: over every task force's position at the start (where its first battles are), on average, with the front as held at the
    // start; fewer at the front than away from it, never none. And the opening battle area of Pacific 1985 (the Tsushima Strait, between
    // Sasebo and Busan: closed airways, bases of both sides near) gets one in about every other battle (MinNearAirways).
    public static void EveryCampaignHasAirlinersAtWar()
    {
        var short_ = new List<string>();
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            CampaignState state = StateFactory.Create(definition, new FixedCatalog());
            var traffic = new AirTraffic(definition, AirTraffic.FrontOf(state));
            List<GeoPoint> battles = state.TaskForces.Select(t => t.Position).ToList();
            List<List<int>> draws = battles.Select(p => Enumerable.Range(1, 10).Select(seed => traffic.Populate(p, new Random(seed), 1000).Count).ToList()).ToList();
            List<double> counts = draws.Select(d => d.Average()).ToList();
            double mean = counts.Average(), some = counts.Count(c => c > 0) / (double)counts.Count;
            double battlesWithOne = draws.SelectMany(d => d).Count(c => c > 0) / (double)draws.Sum(d => d.Count);
            Console.WriteLine($"    {id}: {counts.Count} task forces, {mean:0.00} airliners a battle on average, {some:P0} of the places with some, "
                              + $"{battlesWithOne:P0} of the battles with one or more");
            // (Not every place: a port out of every airway's reach (the Kola, the Black Sea in the Atlantic) has none, as the empty ocean.)
            // ((0.25.1 TEST 3) Half an airliner a battle at least again, the Atlantic too: no airway suspended, Europe's own added.)
            if (mean < 0.5 || some < 0.3)
                short_.Add($"{id}: {mean:0.00} airliners a battle, {some:P0} of the places with some");
        }
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignState outbreak = StateFactory.Create(pacific, new FixedCatalog());
        var tsushima = new GeoPoint(34.3, 129.4);
        Assert.True(AirTraffic.FrontOf(outbreak)(tsushima), "(the Tsushima Strait is the front)");
        double there = Enumerable.Range(1, 40).Average(seed => new AirTraffic(pacific, AirTraffic.FrontOf(outbreak)).Populate(tsushima, new Random(seed), 1000).Count);
        Console.WriteLine($"    Tsushima Strait at the outbreak: {there:0.00} airliners a battle");
        Assert.True(there >= 0.3, $"the Tsushima Strait at the outbreak: {there:0.00} airliners a battle");
        Assert.True(short_.Count == 0, string.Join("; ", short_));
    }

    // An airliner shot down: whoever did it loses renown; the player is told (an alert when it was us).
    public static void ShootingDownAnAirlinerCostsRenown()
    {
        CampaignSim sim = TestWorld.NewSim();
        var plan = new BattlePlan { Engagement = new Engagement { Point = OnAirway, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now } };
        plan.Neutrals.AddRange(new AirTraffic(Real).Populate(OnAirway, new Random(3), 1000).Take(3));
        while (plan.Neutrals.Count < 3)
            plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Airliner, UnitIni = "civ_707", Tag = $"airliner-{2000 + plan.Neutrals.Count}" });
        Assert.True(plan.Neutrals.Select(n => n.Tag).Distinct().Count() == 3, "(tagged apart)");
        sim.State.Renown["blue"] = 100;
        sim.State.Renown["red"] = 30;
        var report = new BattleReport { EngagementId = plan.Engagement.Id, PlayerSideId = "blue" };
        sim.State.Reports.Add(report);
        sim.Battles.AirlinersDown(plan, new[] { (plan.Neutrals[0].Tag, "blue", "Nippon 707") });
        Assert.True(sim.State.RenownOf("blue") == 100 - Battles.AirlinerRenown, $"ours: {sim.State.RenownOf("blue")} renown");
        SideMessage ours = sim.State.Feed.Last();
        Assert.True(ours.Level == MessageLevel.Alert && ours.Text.Contains("Nippon 707") && ours.Text.Contains("our forces"), ours.Text);
        sim.Battles.AirlinersDown(plan, new[] { (plan.Neutrals[1].Tag, "red", "") });
        Assert.True(sim.State.RenownOf("red") == 0 && sim.State.RenownOf("blue") == 100 - Battles.AirlinerRenown, "theirs: their renown (not below 0), not ours");
        Assert.True(sim.State.Feed.Last().Level == MessageLevel.Notice && sim.State.Feed.Last().Text.Contains("by the enemy"), sim.State.Feed.Last().Text);
        sim.Battles.AirlinersDown(plan, new[] { (plan.Neutrals[2].Tag, (string)null, "KAL 902") });
        Assert.True(sim.State.RenownOf("blue") == 100 - Battles.AirlinerRenown && sim.State.Feed.Last().Text.Contains("lost"), "not known who: nobody pays");
        int told = sim.State.Feed.Count;
        sim.Battles.AirlinersDown(plan, new[] { ("not-an-airliner", "blue", "x") });
        Assert.True(sim.State.Feed.Count == told && sim.State.RenownOf("blue") == 100 - Battles.AirlinerRenown, "a tag not of the battle's airliners is ignored");
        Assert.True(report.Airliners.Count == 3 && report.Airliners[0].Contains("Nippon 707") && report.Airliners[0].Contains("by us")
                    && report.Airliners[1].Contains("by the enemy") && report.Airliners[2].Contains("not known"), "on the battle's report: " + string.Join(" | ", report.Airliners));
    }
}
