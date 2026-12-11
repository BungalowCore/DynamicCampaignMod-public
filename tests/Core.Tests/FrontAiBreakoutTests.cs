using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Front AI FA6) Pockets fight their way out, and the front outside goes to meet them.
internal static class FrontAiBreakoutTests
{
    private static (CampaignState State, LandFronts Land) Korea()
    {
        CampaignState state = LandFrontTests.NewState("pacific_1985_red_tide");
        var names = new HashSet<string>(state.Definition.Region("korea").divisions.Select(d => d.name));
        state.Fronts.Divisions.RemoveAll(d => !names.Contains(d.Name));
        LandCombatTests.NoOpening(state);
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
        foreach (var country in state.Definition.landWar.countries)
            state.Fronts.Territorials[country.Key] = country.Value.territorials;
        return (state, LandFrontTests.LandOf(state));
    }

    private static void Step(CampaignState state, LandFronts land)
    {
        state.Now = state.Now.AddHours(1);
        land.Update();
    }

    // Red's cells of Korea by how many cells they lie from blue's ground, none on the coast.
    private static Dictionary<int, int> HopsFromBlue(LandFronts land)
    {
        byte blue = (byte)land.SideIndex("blue"), red = (byte)land.SideIndex("red");
        var hops = new Dictionary<int, int>();
        var queue = new Queue<int>();
        foreach (LandCell cell in land.Map.Cells.Where(c => land.Owner[c.Index] == blue))
        {
            hops[cell.Index] = 0;
            queue.Enqueue(cell.Index);
        }
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            foreach (int next in land.Next[at])
                if (land.Owner[next] == red && !hops.ContainsKey(next))
                {
                    hops[next] = hops[at] + 1;
                    queue.Enqueue(next);
                }
        }
        return hops;
    }

    // A pocket of blue's in red's Korea, `radius` cells round a cell `hops` from blue's ground (the blob none of it nearer), with `divisions` of blue's on its middle at
    // `org` of full organisation, blue's others gone, red's far away: a pocket cut by the war.
    private static (CampaignState State, LandFronts Land, List<DivisionState> Cut, LandCell Middle) Pocket(int hops, int divisions = 1, int radius = 0, double org = 1)
    {
        var (state, land) = Korea();
        land.Update();
        Dictionary<int, int> from = HopsFromBlue(land);
        bool Inland(int c) => !land.Map.Cells[c].Coast && land.Next[c].All(x => !land.Map.Cells[x].Coast) && land.FrontOf(land.Map.Cells[c]) == "korea";
        LandCell middle = land.Map.Cells.Where(c => from.TryGetValue(c.Index, out int h) && h == hops && Inland(c.Index)).OrderBy(c => c.Index).First();
        var blob = new HashSet<int> { middle.Index };
        for (int r = 0; r < radius; r++)
            foreach (int c in blob.ToList())
                blob.UnionWith(land.Next[c].Where(x => Inland(x) && from.TryGetValue(x, out int h) && h >= hops - radius + 1));
        foreach (int c in blob)
            land.SetOwner(land.Map.Cells[c], "blue");
        List<DivisionState> blues = state.Fronts.Divisions.Where(d => d.SideId == "blue").OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
        List<DivisionState> cut = blues.Take(divisions).ToList();
        state.Fronts.Divisions.RemoveAll(d => d.SideId == "blue" && !cut.Contains(d));
        foreach (DivisionState d in cut)
        {
            d.CellId = middle.Id;
            d.WasSupplied = true;
            d.Organisation = org * land.Battle.FullOrganisation(d);
            d.Attacking = null;
            d.MovingTo = null;
        }
        LandCell far = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == (byte)land.SideIndex("red"))
            .OrderByDescending(c => GeoPoint.DistanceNm(c.Centre, middle.Centre)).First();
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red"))
        {
            d.CellId = far.Id;
            d.Attacking = null;
            d.MovingTo = null;
        }
        land.Battle.Prepare();
        return (state, land, cut, middle);
    }

    private static Breakout RecordOf(CampaignState state) => state.Fronts.Breakouts.Single();

    public static void TheNumbersAreAsSet()
    {
        // ((Fix E5) A pocket's 120 h, from 72.)
        Assert.True(LandBattle.CutOffHours == 120 && LandBattle.BreakoutReach == 8 && LandBattle.BreakoutTwoWaysFrom == 4 && LandBattle.BreakoutGiveUpHours == 24
                    && LandBattle.BreakoutStrongerBy == 1.5 && LandBattle.BreakoutOrgShare == 0.3 && LandBattle.BreakoutPointsNm == 40, "the answers");
        Assert.True(LandBattle.BreakoutAble(30, 100) && !LandBattle.BreakoutAble(29.9, 100), "30 % of its organisation");
        Assert.True(LandBattle.BreakoutWaysFor(3) == 1 && LandBattle.BreakoutWaysFor(4) == 2, "two ways from four");
        Assert.True(LandBattle.BreakoutHopeless(151, 100) && !LandBattle.BreakoutHopeless(150, 100), "over 1.5 x");
    }

    // A lone division three cells from home, nobody near: it walks out over the empty cells, the pocket is joined to its side and supplied, and nothing is left of the breakout.
    public static void APocketWalksOutToItsSide()
    {
        var (state, land, cut, middle) = Pocket(hops: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        BreakoutWay way = record.Ways.Single();
        Assert.True(way.Cells.Count == 2 && land.Map.Cell(way.Home) is LandCell home && land.Owner[home.Index] == land.SideIndex("blue") && !land.CutOff(home.Index, land.SideIndex("blue")), $"the way: {string.Join(" ", way.Cells)} to {way.Home}");
        Assert.True(cut[0].MovingTo == way.Cells[0], $"on its way into the first cell: {cut[0].MovingTo}");
        int hour = 0;
        for (; hour < 60 && land.CutOff(land.Map.Cell(cut[0].CellId).Index, land.SideIndex("blue")); hour++)
            Step(state, land);
        Console.WriteLine($"    joined up after {hour + 1} h");
        Assert.True(state.Fronts.Divisions.Contains(cut[0]) && !land.CutOff(land.Map.Cell(cut[0].CellId).Index, land.SideIndex("blue")) && hour < 60, $"joined up within 60 h ({hour})");
        Step(state, land);
        Assert.True(state.Fronts.Breakouts.Count == 0, "no breakout any more");
    }

    // Past the reach it holds; within it, at the limit, it goes.
    public static void ADeepPocketHolds()
    {
        var (state, land, cut, _) = Pocket(hops: LandBattle.BreakoutReach + 3);
        Step(state, land);
        Assert.True(RecordOf(state).Ways.Count == 0 && cut[0].MovingTo == null && cut[0].Attacking == null, "too far from home: it holds");
        var (near, nearLand, nearCut, _) = Pocket(hops: LandBattle.BreakoutReach + 1);
        Step(near, nearLand);
        Assert.True(RecordOf(near).Ways.Single().Cells.Count == LandBattle.BreakoutReach && nearCut[0].MovingTo != null, $"at the limit it goes: {RecordOf(near).Ways.Single().Cells.Count} cells");
    }

    public static void AWornDivisionHolds()
    {
        var (state, land, cut, _) = Pocket(hops: 3, org: 0.28);
        Step(state, land);
        Assert.True(cut[0].MovingTo == null && cut[0].Attacking == null && RecordOf(state).Ways.Count == 0, "under 30 %: it holds");
        var (fit, fitLand, fitCut, _) = Pocket(hops: 3, org: 0.32);
        Step(fit, fitLand);
        Assert.True(fitCut[0].MovingTo != null && fitCut[0].Organisation > 0.3 * fitLand.Battle.FullOrganisation(fitCut[0]) - 2, "over it: it goes");
    }

    // A cell held in the way is attacked, whatever the odds, the division fighting at no supply's 40 %.
    public static void AHeldCellIsAttackedWhateverTheOdds()
    {
        var (state, land, cut, _) = Pocket(hops: 3);
        Step(state, land);
        BreakoutWay way = RecordOf(state).Ways.Single();
        cut[0].MovingTo = null;
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red").Take(4))
            d.CellId = way.Cells[0];
        land.Battle.Prepare();
        Step(state, land);
        Assert.True(cut[0].Attacking == way.Cells[0], $"attacking it: {cut[0].Attacking}");
    }

    public static void FourDivisionsGoTwoWays()
    {
        var (state, land, cut, _) = Pocket(hops: 5, divisions: 4, radius: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        Assert.True(record.Ways.Count == 2, $"{record.Ways.Count} ways");
        LandCell a = land.Map.Cell(record.Ways[0].Cells[0]), b = land.Map.Cell(record.Ways[1].Cells[0]);
        Assert.True(GeoPoint.DistanceNm(a.Centre, b.Centre) >= LandBattle.BreakoutPointsNm, $"{GeoPoint.DistanceNm(a.Centre, b.Centre):0} nm apart");
        Assert.True(record.Ways[0].Divisions.Count == 2 && record.Ways[1].Divisions.Count == 2, "two on each");
        // ((An uneven split on purpose: shared out anew each hour by name, it would come out otherwise.)
        List<string> ids = cut.Select(d => d.Id).OrderBy(d => d, StringComparer.Ordinal).ToList();
        record.Ways[0].Divisions.Clear();
        record.Ways[0].Divisions.UnionWith(new[] { ids[0], ids[1] });
        record.Ways[1].Divisions.Clear();
        record.Ways[1].Divisions.UnionWith(new[] { ids[2], ids[3] });
        Step(state, land);
        Assert.True(record.Ways[0].Divisions.SetEquals(new[] { ids[0], ids[1] }) && record.Ways[1].Divisions.SetEquals(new[] { ids[2], ids[3] }), "each keeps its way");
        var (three, threeLand, _, _) = Pocket(hops: 5, divisions: 3, radius: 3);
        Step(three, threeLand);
        Assert.True(RecordOf(three).Ways.Count == 1, "three go one way");
    }

    // 24 h with no new cell against over 1.5 x: given up, its first cell not tried again; before 24 h, or against less, it goes on.
    // Those breaking out hold no sector and take no part in the front's reserve: nobody wanders off the way to a gap in the line, all close on the cell in the way.
    public static void BreakingOutDivisionsLeaveTheLineAlone()
    {
        var (state, land, cut, _) = Pocket(hops: 5, divisions: 6, radius: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        Assert.True(record.Ways.Count == 2, $"{record.Ways.Count} ways");
        foreach (BreakoutWay way in record.Ways)
            foreach (DivisionState red in state.Fronts.Divisions.Where(d => d.SideId == "red" && d.CellId != way.Cells[0]).OrderBy(d => d.Id, StringComparer.Ordinal).Take(2).ToList())
                red.CellId = way.Cells[0];
        land.Battle.Prepare();
        foreach (DivisionState d in cut)
            d.MovingTo = null;
        double Away(DivisionState d)
        {
            BreakoutWay way = record.Ways.Single(w => w.Divisions.Contains(d.Id));
            return GeoPoint.DistanceNm(land.Map.Cell(d.MovingTo ?? d.CellId).Centre, land.Map.Cell(way.Cells[0]).Centre);
        }
        var nearest = cut.ToDictionary(d => d, Away);
        var start = new Dictionary<DivisionState, double>(nearest);
        int attacking = 0;
        byte blue = (byte)land.SideIndex("blue");
        for (int hour = 0; hour < 12; hour++)
        {
            Step(state, land);
            // (Joined up: no pocket any more, the front's to order.)
            if (cut.Where(state.Fronts.Divisions.Contains).Any(d => !land.CutOff(land.Map.Cell(d.CellId).Index, blue)))
                break;
            attacking = Math.Max(attacking, cut.Count(d => d.Attacking != null));
            List<DivisionState> reserve = land.Battle.ReserveDivisionsOf("korea", "blue");
            Assert.True(reserve.Count == 0, $"none of them in the reserve at hour {hour}: {string.Join(", ", reserve.Select(d => $"{d.Id} org {d.Organisation:0}/{land.Battle.FullOrganisation(d):0} at {d.CellId} cut {land.CutOff(land.Map.Cell(d.CellId).Index, land.SideIndex("blue"))} ways {record.Ways.Count} in way {record.Ways.Any(w => w.Divisions.Contains(d.Id))}"))}");
            foreach (DivisionState d in cut.Where(state.Fronts.Divisions.Contains))
            {
                double away = Away(d);
                Assert.True(away <= nearest[d] + 1e-6, $"{d.Id} at hour {hour}: {away:0} nm from its way out, had been {nearest[d]:0}");
                nearest[d] = away;
            }
        }
        // ((The defenders put there leave as their own plans say: attacking or walking in, all that matters is that they closed on it.)
        Assert.True(attacking > 0 || cut.Count(d => nearest[d] < start[d] - 1) >= 2, $"attacking: {attacking}; closer: {cut.Count(d => nearest[d] < start[d] - 1)}");
    }

    public static void AHopelessWayIsGivenUp()
    {
        (CampaignState State, LandFronts Land, Breakout Record, string First) Stuck(int defenders, double clock)
        {
            var (state, land, cut, _) = Pocket(hops: 3);
            Step(state, land);
            Breakout record = RecordOf(state);
            BreakoutWay way = record.Ways.Single();
            string first = way.Cells[0];
            cut[0].MovingTo = null;
            foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red").OrderBy(d => d.Id, StringComparer.Ordinal).Take(defenders))
                d.CellId = first;
            land.Battle.Prepare();
            way.Since = state.Now.AddHours(1 - clock);
            way.Left = way.Cells.Count;
            Step(state, land);
            return (state, land, record, first);
        }
        var (_, _, hopeless, first) = Stuck(3, 24);
        Assert.True(hopeless.Closed.Contains(first) && hopeless.Ways.All(w => w.Cells[0] != first), "given up, and not tried again");
        var (_, _, early, firstEarly) = Stuck(3, 23);
        Assert.True(!early.Closed.Contains(firstEarly) && early.Ways.Single().Cells[0] == firstEarly, "not before 24 h");
        var (_, _, even, firstEven) = Stuck(0, 24);
        Assert.True(!even.Closed.Contains(firstEven), "not against nobody");
    }

    // The organisation falls by CutOffHours' share an hour (72 h then; (Fix E5) 120 h now), on a front or off one.
    public static void APocketOnAFrontDrainsOverSeventyTwoHours()
    {
        var (state, land, cut, _) = Pocket(hops: 3);
        land.Battle.BreakoutsOff = true;
        double full = land.Battle.FullOrganisation(cut[0]), before = cut[0].Organisation;
        for (int hour = 0; hour < 10; hour++)
            Step(state, land);
        Assert.True(land.Battle.TheatreAt(land.Map.Cell(cut[0].CellId).Index) != null, "on a front");
        Assert.True(Math.Abs(before - cut[0].Organisation - 10 * full / LandBattle.CutOffHours) < 1e-6, $"{before - cut[0].Organisation} lost in 10 h of {full}");
    }

    // A save in the middle of a breakout goes on as the game kept.
    public static void ABreakoutSurvivesASave()
    {
        var (state, land, _, _) = Pocket(hops: 5, divisions: 4, radius: 3);
        Step(state, land);
        Assert.True(state.Fronts.Breakouts.Count == 1, "under way");
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "out" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        LandFronts again = LandFrontTests.LandOf(loaded);
        for (int hour = 0; hour < 12; hour++)
        {
            Step(state, land);
            Step(loaded, again);
            Assert.True(LandCombatTests.Digest(state) == LandCombatTests.Digest(loaded), $"the same at hour {hour + 1}");
        }
    }

    // --- The front outside ------------------------------------------------------------------------------------------------------------------------

    // A pocket of `side`'s of one division in the enemy's ground, `hops` cells from its own, its other divisions where they are: the next hour's plans read its way out.
    private static List<DivisionState> PocketNearTheLine(CampaignState state, LandFronts land, string side, int hops = 3, int divisions = 1)
    {
        byte me = (byte)land.SideIndex(side);
        var from = new Dictionary<int, int>();
        var queue = new Queue<int>();
        foreach (LandCell cell in land.Map.Cells.Where(c => land.Owner[c.Index] == me && !land.CutOff(c.Index, me)))
        {
            from[cell.Index] = 0;
            queue.Enqueue(cell.Index);
        }
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            foreach (int next in land.Next[at])
                if (land.Owner[next] != me && land.Owner[next] != LandFronts.None && !from.ContainsKey(next))
                {
                    from[next] = from[at] + 1;
                    queue.Enqueue(next);
                }
        }
        LandCell middle = land.Map.Cells.Where(c => from.TryGetValue(c.Index, out int h) && h == hops && !c.Coast && land.Next[c.Index].All(x => !land.Map.Cells[x].Coast) && land.FrontOf(c) == "korea")
            .OrderBy(c => c.Index).First();
        land.SetOwner(middle, side);
        List<DivisionState> cut = state.Fronts.Divisions.Where(d => d.SideId == side).OrderBy(d => d.Id, StringComparer.Ordinal).Take(divisions).ToList();
        foreach (DivisionState d in cut)
        {
            d.CellId = middle.Id;
            d.WasSupplied = true;
            d.Organisation = land.Battle.FullOrganisation(d);
            d.MovingTo = null;
            d.Attacking = null;
        }
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId != side && d.CellId == middle.Id))
            d.CellId = land.Map.Cells[land.Next[middle.Index].First()].Id;
        land.Battle.Prepare();
        return cut;
    }

    private static LandCell FarEnd(CampaignState state, LandFronts land, string side)
    {
        byte me = (byte)land.SideIndex(side);
        BreakoutWay way = state.Fronts.Breakouts.Single(b => b.SideId == side).Ways[0];
        return way.Cells.Select(id => land.Map.Cell(id)).Last(c => land.Owner[c.Index] != me);
    }

    public static void TheFrontOutsideGoesForTheWayOut()
    {
        var (state, land) = Korea();
        land.Update();
        Step(state, land);
        PocketNearTheLine(state, land, "red");
        FrontSideState red = state.Fronts.Front("korea").SideOf("red");
        red.Objective = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == (byte)land.SideIndex("blue")).Id;
        Step(state, land);
        LandCell goal = FarEnd(state, land, "red");
        Assert.True(land.Battle.PostureOf("korea", "red") != FrontPosture.Hold && red.Objective == null, "its objective dropped");
        List<(LandCell Target, double Odds)> targets = land.Battle.TargetsOf("korea", "red");
        double D(LandCell c) => GeoPoint.DistanceNm(c.Centre, goal.Centre);
        List<(LandCell Target, double Odds)> good = targets.TakeWhile(x => x.Odds >= LandBattle.Bars(red.Aggression).Odds).ToList();
        for (int i = 1; i < good.Count; i++)
            Assert.True(D(good[i - 1].Target) <= D(good[i].Target) + 1e-6, "the targets nearest the way out first");
    }

    public static void ThePincerWaitsForTheRelief()
    {
        var (state, land) = Korea();
        land.Update();
        while ((state.Now.Hour + 1) % LandBattle.TransferHours != 0)
            Step(state, land);
        PocketNearTheLine(state, land, "red");
        FrontSideState red = state.Fronts.Front("korea").SideOf("red");
        string anywhere = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == (byte)land.SideIndex("blue")).Id;
        red.Pincer = new List<string> { anywhere };
        red.PincerCells = 1;
        red.PincerSince = state.Now.AddHours(-10);
        red.PincerInside = anywhere;
        red.PincerOutside = anywhere;
        DateTime since = red.PincerSince;
        Step(state, land);
        Assert.True(land.Battle.PostureOf("korea", "red") != FrontPosture.Hold, "red isn't holding");
        Assert.True(red.Pincer != null && red.PincerSince == since.AddHours(LandBattle.TransferHours), $"the clock stopped: {red.PincerSince:o}");
    }

    // A second way found after the first hour takes half the divisions, once.
    public static void ALaterWayTakesItsHalf()
    {
        var (state, land, cut, _) = Pocket(hops: 5, divisions: 4, radius: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        Assert.True(record.Ways.Count == 2, "two ways at first");
        record.Ways.RemoveAt(1);
        record.Ways[0].Divisions.Clear();
        record.Ways[0].Divisions.UnionWith(cut.Select(d => d.Id));
        Step(state, land);
        Assert.True(record.Ways.Count == 2 && record.Ways.All(w => w.Divisions.Count == 2), $"two each: {string.Join(", ", record.Ways.Select(w => w.Divisions.Count))}");
    }

    // A way emptied by wear takes nobody from the other: each keeps its way.
    public static void AnEmptiedWayTakesNobodyFromAnother()
    {
        var (state, land, cut, _) = Pocket(hops: 5, divisions: 8, radius: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        Assert.True(record.Ways.Count == 2 && record.Ways.All(w => w.Divisions.Count == 4), "four on each");
        List<string> kept = record.Ways[1].Divisions.ToList();
        foreach (DivisionState d in cut.Where(d => record.Ways[0].Divisions.Contains(d.Id)))
            d.Organisation = 0.1 * land.Battle.FullOrganisation(d);
        Step(state, land);
        Assert.True(record.Ways.Count == 2 && record.Ways[0].Divisions.Count == 0 && record.Ways[1].Divisions.SetEquals(kept), $"{record.Ways[0].Divisions.Count} and {record.Ways[1].Divisions.Count}");
    }

    // A pocket too worn to attack hasn't failed: its way stands while it lives, for the front outside.
    public static void AWornPocketKeepsItsWay()
    {
        var (state, land, cut, _) = Pocket(hops: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        BreakoutWay way = record.Ways.Single();
        cut[0].MovingTo = null;
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red").Take(3))
            d.CellId = way.Cells[0];
        land.Battle.Prepare();
        cut[0].Organisation = 0.2 * land.Battle.FullOrganisation(cut[0]);
        way.Since = state.Now.AddHours(-30);
        way.Left = way.Cells.Count;
        Step(state, land);
        Assert.True(record.Closed.Count == 0 && record.Ways.Count == 1, $"closed {record.Closed.Count}, ways {record.Ways.Count}");
    }

    public static void AClosedCellIsBarredAnywhereOnAWay()
    {
        var (state, land, cut, _) = Pocket(hops: 4);
        Step(state, land);
        Breakout record = RecordOf(state);
        string second = record.Ways.Single().Cells[1];
        record.Closed.Add(second);
        record.Ways.Clear();
        cut[0].MovingTo = null;
        Step(state, land);
        Assert.True(record.Ways.All(w => !w.Cells.Contains(second)), $"closed {second}: {string.Join(" ", record.Ways.SelectMany(w => w.Cells))}");
    }

    public static void FewerThanFourKeepTheNearerWay()
    {
        var (state, land, cut, _) = Pocket(hops: 5, divisions: 4, radius: 3);
        Step(state, land);
        Breakout record = RecordOf(state);
        BreakoutWay nearer = record.Ways[1];
        nearer.Left = 1;
        foreach (DivisionState d in cut)
            d.MovingTo = null;
        cut[0].Organisation = 0.1 * land.Battle.FullOrganisation(cut[0]);
        Step(state, land);
        Assert.True(record.Ways.Count == 1 && record.Ways[0] == nearer, "the way with the fewest left is kept");
    }

    // A dear cell on the only way within reach doesn't shut it out: the search keeps a way by its cells as well as by its cost.
    public static void ADearCellDoesNotShutOutAWayAtTheLimit()
    {
        for (int i = 1; i < LandBattle.BreakoutReach - 1; i++)
        {
            var (state, land, cut, _) = Pocket(hops: LandBattle.BreakoutReach + 1);
            Step(state, land);
            Breakout record = RecordOf(state);
            LandCell cell = land.Map.Cell(record.Ways.Single().Cells[i]);
            FrontTerrain was = cell.Terrain;
            cell.Terrain = FrontTerrain.Mountains;
            record.Ways.Clear();
            cut[0].MovingTo = null;
            land.Battle.Prepare();
            Step(state, land);
            cell.Terrain = was;
            Assert.True(record.Ways.Count == 1, $"mountains at cell {i} of the way: {record.Ways.Count} ways");
        }
    }

    // With no target near the far end of the way out, the point of attack is that end itself.
    public static void TheReliefPointIsTheFarEndWithNoTargetNearIt()
    {
        var (state, land) = Korea();
        land.Update();
        Step(state, land);
        PocketNearTheLine(state, land, "red");
        Step(state, land);
        LandCell goal = FarEnd(state, land, "red");
        double D(LandCell c) => GeoPoint.DistanceNm(c.Centre, goal.Centre);
        byte blue = (byte)land.SideIndex("blue");
        LandCell away = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == blue && land.Next[c.Index].Any(x => land.Owner[x] == (byte)land.SideIndex("red"))).OrderByDescending(D).First();
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "blue" && D(land.Map.Cell(d.CellId)) < 80))
        {
            d.CellId = away.Id;
            d.MovingTo = null;
            d.Attacking = null;
        }
        land.Battle.Prepare();
        Step(state, land);
        goal = FarEnd(state, land, "red");
        Assert.True(land.Battle.TargetsOf("korea", "red").All(x => D(x.Target) > LandBattle.PincerArmNm), "no target near the far end");
        Assert.True(land.Battle.PointOf("korea", "red") == goal.Id, $"the point of attack is the far end: {land.Battle.PointOf("korea", "red")} not {goal.Id}");
    }

    // A beachhead pushing for its port comes before the relief.
    public static void ABeachheadComesBeforeTheRelief()
    {
        var (state, land) = Korea();
        land.Update();
        Step(state, land);
        PocketNearTheLine(state, land, "red");
        byte red = (byte)land.SideIndex("red");
        string port = state.Definition.bases.First(b => land.PortCellOf(b.id) is int cell && cell >= 0 && land.FrontOf(land.Map.Cells[cell]) == "korea" && land.Owner[cell] != red).id;
        LandCell head = land.Map.Cells.First(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == red && land.Battle.TheatreAt(c.Index) != null && land.Contact[c.Index]);
        state.Fronts.Beachheads.Add(new Beachhead { SideId = "red", CellId = head.Id, Aim = port });
        Step(state, land);
        Assert.True(state.Fronts.Breakouts.Any(b => b.SideId == "red" && b.Ways.Count > 0), "a way out to relieve");
        List<(LandCell Target, double Odds)> targets = land.Battle.TargetsOf("korea", "red");
        Assert.True(land.Battle.PostureOf("korea", "red") == FrontPosture.Push && targets.Count > 0, "pushing, with targets");
        Assert.True(land.Battle.PointOf("korea", "red") == targets.First(x => land.FrontOf(x.Target) == "korea").Target.Id, $"the port's way first: {land.Battle.PointOf("korea", "red")}");
    }

    // A front's reserve is its own divisions': those breaking out take no slot of it.
    public static void BreakingOutDivisionsTakeNoReserveSlot()
    {
        var (state, land) = Korea();
        land.Update();
        Step(state, land);
        List<DivisionState> cut = PocketNearTheLine(state, land, "red", divisions: 3);
        // ((Nothing off the line or mobile to fill the reserve first: only then does a front look at the stacks on its line, where the pocket stands.)
        byte red = (byte)land.SideIndex("red");
        List<LandCell> line = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == red && land.Contact[c.Index] && !land.CutOff(c.Index, red) && land.Battle.TheatreAt(c.Index) != null).OrderBy(c => c.Index).ToList();
        int next = 0;
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red" && !cut.Contains(d)).OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            d.Type = "infantry";
            d.CellId = line[next++ % line.Count].Id;
            d.MovingTo = null;
            d.MarchTo = null;
            d.Attacking = null;
        }
        land.Battle.Prepare();
        Step(state, land);
        Assert.True(state.Fronts.Breakouts.Any(b => b.SideId == "red" && b.Ways.Count > 0), "breaking out");
        List<DivisionState> reserve = land.Battle.ReserveDivisionsOf("korea", "red");
        Assert.True(reserve.Count > 0 && !reserve.Intersect(cut).Any(), $"reserve {reserve.Count}, of the pocket {reserve.Intersect(cut).Count()}");
    }

    // A counter-attacking front walks onto the enemy's own ground along a pocket's way out.
    public static void ACounterAttackWalksAlongTheWayOut()
    {
        var (state, land) = Korea();
        land.Update();
        Step(state, land);
        DivisionState pocket = PocketNearTheLine(state, land, "blue").Single();
        Step(state, land);
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter, $"counter: {land.Battle.PostureOf("korea", "blue")}");
        BreakoutWay way = state.Fronts.Breakouts.Single(b => b.SideId == "blue").Ways[0];
        LandCell goal = FarEnd(state, land, "blue");
        Assert.True(land.StartOwner[goal.Index] != (byte)land.SideIndex("blue"), "the enemy's own ground");
        LandCell elsewhere = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == (byte)land.SideIndex("red")).OrderByDescending(c => GeoPoint.DistanceNm(c.Centre, goal.Centre)).First();
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "red"))
        {
            d.CellId = elsewhere.Id;
            d.MovingTo = null;
            d.Attacking = null;
        }
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "blue" && d != pocket).OrderBy(d => d.Id, StringComparer.Ordinal).Take(2))
        {
            d.CellId = way.Home;
            d.MovingTo = null;
            d.MarchTo = null;
            d.Attacking = null;
            d.Organisation = land.Battle.FullOrganisation(d);
        }
        land.Battle.Prepare();
        Step(state, land);
        Assert.True(state.Fronts.Divisions.Any(d => d.SideId == "blue" && d.MovingTo == goal.Id), $"one walks onto the far end {goal.Id}");
    }

    // A counter-attacking front walks onto ground the enemy always held only along a pocket's way out.
    public static void ACounterAttackMayCrossEnemyGroundOnlyForRelief()
    {
        Assert.True(LandBattle.MayWalkIn(FrontPosture.Push, false, false), "pushing: anywhere");
        Assert.True(LandBattle.MayWalkIn(FrontPosture.Counter, true, false), "counter-attacking: its own lost ground");
        Assert.True(!LandBattle.MayWalkIn(FrontPosture.Counter, false, false), "not the enemy's own");
        Assert.True(LandBattle.MayWalkIn(FrontPosture.Counter, false, true), "unless on a pocket's way out");
    }
}
