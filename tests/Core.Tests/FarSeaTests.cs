using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7: the game master's engagements tuned down the further away they are from port, against submarine spam in the
// Atlantic, significantly reduced without removing it, with a steep drop)
// The far-sea rule (AI/RhythmFar): full within 600 nm of the side's nearest supplied naval base, a quarter at 1,200 nm and beyond, never 0.
internal static class FarSeaTests
{
    private const string Red = "red";

    // The factor: 1 within 600 nm, linear to a quarter at 1,200 nm, a quarter beyond, never 0.
    public static void TheFactorFallsWithDistanceAndNeverReachesZero()
    {
        Assert.True(Rhythm.FarFactor(0) == 1 && Rhythm.FarFactor(600) == 1, "full within 600 nm");
        Assert.True(Math.Abs(Rhythm.FarFactor(900) - 0.625) < 1e-9, $"half way: {Rhythm.FarFactor(900)}");
        Assert.True(Rhythm.FarFactor(1200) == 0.25 && Rhythm.FarFactor(5000) == 0.25 && Rhythm.FarFactor(double.MaxValue) > 0, "a quarter from 1,200 nm, never 0");
    }

    // His group within 600 nm of a red naval base and the same group 1,200 nm and more from all of them: counted at a quarter far out (so its
    // share, its top and what comes for it), never 0; the lean's odds at it a quarter too.
    public static void AGroupFarOutGetsAQuarter()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        // (The older worlds' switch off: the rule on, as in every game.)
        state.NoFarSea = false;
        SideAiState ai = sim.AI.Memory(Red);
        List<GeoPoint> homes = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red && !Cast.Starved(state, b)).Select(b => state.Position(b)).ToList();
        double Nearest(GeoPoint p) => homes.Min(h => GeoPoint.DistanceNm(h, p));
        bool Open(GeoPoint p) => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM);
        GeoPoint? near = null, far = null;
        for (double lat = -10; lat <= 45 && (near == null || far == null); lat += 2.5)
            for (double lon = 105; lon <= 200 && (near == null || far == null); lon += 2.5)
            {
                var p = new GeoPoint(lat, lon);
                if (!Open(p))
                    continue;
                double nm = Nearest(p);
                if (near == null && nm <= 450 && nm >= 200)
                    near = p;
                if (far == null && nm >= 1300)
                    far = p;
            }
        Assert.True(near != null && far != null, "(an open sea spot near a red naval base and one 1,300 nm from all)");
        TaskForce his = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && Rhythm.WarshipsOf(state, t) > 2);
        double Counted(GeoPoint at, out HisGroup group)
        {
            RhythmTests.AtSea(sim, his.Name, at);
            sim.AI.Rhythm.Measure(Red, ai);
            group = ai.Rhythm.Pace.Values.SelectMany(p => p.Groups).First(g => g.Id == his.Id);
            return group.Counted;
        }
        double nearCounted = Counted(near.Value, out HisGroup nearGroup), farCounted = Counted(far.Value, out HisGroup farGroup);
        double raw = Commander.StrengthOf(sim.Catalog, his);
        Assert.True(Math.Abs(nearCounted - raw) < 1e-6 && Rhythm.FarOf(nearGroup) == 1, $"near ({Nearest(near.Value):0} nm): counted whole, {nearCounted:0.0} of {raw:0.0}");
        Assert.True(Math.Abs(farCounted - 0.25 * nearCounted) < 1e-6 && farCounted > 0 && Rhythm.FarOf(farGroup) == 0.25,
                    $"far ({Nearest(far.Value):0} nm): a quarter, {farCounted:0.0} of {nearCounted:0.0}, never 0");
        // ((S6) His group's own top and share there a quarter of what it gets near a port (the band the same), and its
        // region's top and share from the quarter.)
        Assert.True(Math.Abs(farGroup.Top - 0.25 * nearGroup.Top) < 1e-6 && farGroup.Top > 0, $"its top a quarter: {farGroup.Top:0.0} of {nearGroup.Top:0.0}");
        RegionPace farRegion = ai.Rhythm.Pace[Rhythm.RegionKey(state, far.Value)];
        double othersFar = farRegion.Groups.Where(g => g.Id != his.Id).Sum(g => g.Counted);
        Assert.True(Math.Abs(farRegion.Ours - (farCounted + othersFar)) < 1e-6 && farRegion.Top <= Rhythm.Of(state).High * farRegion.Ours + 1e-6 && farRegion.Share <= farRegion.Top + 1e-6
                    && farRegion.Top > 0, $"its region's ours, top and share from the quarter ({farRegion.Ours:0.0}, {farRegion.Top:0.0}, {farRegion.Share:0.0})");
        // (The lean at it a quarter as often: its counter roll over many plans, far against near.)
        int leanNear = 0, leanFar = 0;
        DateTime start = state.Now;
        for (int m = 0; m < 2000; m++)
        {
            state.Now = start.AddMinutes(30 * m);
            if (Rhythm.LeanRoll(state, Red, "x", his.Id, 0, Rhythm.Of(state).Counter * Rhythm.FarOf(nearGroup)))
                leanNear++;
            if (Rhythm.LeanRoll(state, Red, "x", his.Id, 0, Rhythm.Of(state).Counter * Rhythm.FarOf(farGroup)))
                leanFar++;
        }
        state.Now = start;
        Assert.True(leanFar > 0 && leanNear > 0 && Math.Abs((double)leanFar / leanNear - 0.25) < 0.08, $"the lean a quarter as often far out: {leanFar} of {leanNear}");
        Console.WriteLine($"    near {Nearest(near.Value):0} nm: {nearCounted:0.0}; far {Nearest(far.Value):0} nm: {farCounted:0.0}; leans {leanNear} / {leanFar}");
    }

    // ((M2) A lane's or a blockade's box far out is taken on a quarter of the days (the day's seeded roll), never none;
    // near a port always.)
    public static void FarLaneWorkGoesOnAQuarterOfTheDays()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        state.NoFarSea = false;
        GeoPoint home = state.Position(state.Base("vladivostok"));
        GeoPoint near = GeoPoint.Offset(home, 150, 300), far = GeoPoint.Offset(home, 120, 2500);
        Assert.True(Rhythm.FarAt(state, Red, near) == 1 && Rhythm.FarAt(state, Red, far) == 0.25, $"(the factors: {Rhythm.FarAt(state, Red, near)}, {Rhythm.FarAt(state, Red, far)})");
        int nearDays = 0, farDays = 0;
        DateTime start = state.Now;
        for (int d = 0; d < 400; d++)
        {
            state.Now = start.AddDays(d);
            nearDays += Rhythm.FarRoll(state, Red, near, "lane") ? 1 : 0;
            farDays += Rhythm.FarRoll(state, Red, far, "lane") ? 1 : 0;
        }
        Assert.True(nearDays == 400 && farDays > 60 && farDays < 140, $"near every day, far about a quarter: {nearDays}, {farDays} of 400");
        // (No supplied naval base: the held ones, not a quarter everywhere (S3).)
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red))
        {
            Logistics.TargetFor(state, b.id).ShipFuelT = 1000;
            state.StockOf(b.id).ShipFuelT = 0;
        }
        Assert.True(Rhythm.FarAt(state, Red, near) == 1, "every port starved: measured from its held ports");
    }

    // ((S1, S2, S3) The near lanes come first in the barriers' order, the busiest far trunk after them (PatrolLanes
    // uses NearFirst); in a region where his groups are counted no roll nor weight of its own (the scaled top holds it); the day's roll kept for
    // the day and the same however often asked, its seed's text culture-free.
    public static void NearLanesFirstAndNoDoubleScaling()
    {
        var lanes = new List<(string Name, double Weight)> { ("far busiest", 4), ("near", 1), ("far", 2.5), ("near second", 1) };
        List<string> order = Commander.NearFirst(lanes, l => l.Weight).Select(l => l.Name).ToList();
        Assert.True(order.SequenceEqual(new[] { "near", "near second", "far busiest", "far" }), $"near first, each in its order: {string.Join(", ", order)}");
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Fixture), "..", "..", "..", "src", "Core", "AI", "Commander.cs"));
        Assert.True(source.Contains("lanes = NearFirst(lanes, l => Weight(l.Center));") && source.Contains("far && !Rhythm.HisCountedAt(_state, ai, at)")
                    && source.Contains("lane && !Rhythm.HisCountedAt(_state, ai, target) && !Rhythm.FarRoll("), "PatrolLanes and Paced read them so");

        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        state.NoFarSea = false;
        SideAiState ai = sim.AI.Memory(Red);
        TaskForce his = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && Rhythm.WarshipsOf(state, t) > 2);
        GeoPoint far = GeoPoint.Offset(state.Position(state.Base("vladivostok")), 120, 2500);
        RhythmTests.AtSea(sim, his.Name, far);
        sim.AI.Rhythm.Measure(Red, ai);
        Assert.True(Rhythm.HisCountedAt(state, ai, far) && !Rhythm.HisCountedAt(state, ai, state.Position(state.Base("vladivostok"))),
                    "his group counted in its region (no roll nor weight there), none counted at red's port");
        bool once = Rhythm.FarRoll(state, Red, far, "lane");
        Assert.True(Enumerable.Range(0, 20).All(_ => Rhythm.FarRoll(state, Red, far, "lane") == once), "the day's roll the same however often asked");
        var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
        try
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            state.Now = state.Now.AddDays(1);
            bool arabic = Rhythm.FarRoll(state, Red, far, "lane");
            System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            state.Now = state.Now.AddDays(1);
            state.Now = state.Now.AddDays(-1);
            Assert.True(Rhythm.FarRoll(state, Red, far, "lane") == arabic, "the same roll in any culture");
        }
        finally
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = culture;
        }
    }
}
