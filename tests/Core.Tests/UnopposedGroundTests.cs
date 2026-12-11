using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5: a land unit with nothing facing it on a front advances, with no
// brakes) An enemy cell with no garrison and no enemy division in it or within two cells (LandBattle.Unopposed) is walked into by a
// division next to it that may walk in today, whatever its posture and whatever screens it from afar; garrisons and enemies near still stop it.
internal static class UnopposedGroundTests
{
    // No reinforcements at all (every pool spent).
    private static void NoReinforcements(CampaignState state)
    {
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
    }
    // (1.0.1 package 5: a land unit with nothing facing it on a front advances, with no
    // brakes) Korea of Red Tide with one ROK division on a blue line cell and two North Korean divisions on red's line at `redAt` (picked
    // from the ROK's cell), nobody else; no opening, no reinforcements. `more` before the first hour.
    private static (CampaignState State, LandFronts Land, DivisionState Rok, LandCell Line) Lonely(Func<LandFronts, LandCell, LandCell> redAt, Action<LandFronts, LandCell> more = null)
    {
        CampaignState state = LandFrontTests.NewState("pacific_1985_red_tide");
        NoReinforcements(state);
        LandCombatTests.NoOpening(state);
        LandFronts land = LandFrontTests.LandOf(state, null);
        DivisionState rokOf = state.Fronts.Divisions.First(d => d.SideId == "blue" && d.Type == "infantry" && d.Nation == "South_Korea");
        var reds = state.Fronts.Divisions.Where(d => d.SideId == "red" && d.Type == "infantry").Take(2).ToList();
        LandCell line = null, at = null;
        foreach (LandCell c in land.CellsOf("korea").Where(c => !c.Urban && land.StartOwnerOf(c) == "blue" && c.Neighbours.Any(n => land.StartOwnerOf(n) == "red")).OrderBy(c => c.Index))
            if (redAt(land, c) is LandCell r)
            {
                (line, at) = (c, r);
                break;
            }
        Assert.True(line != null, "a line cell to test");
        state.Fronts.Divisions.Clear();
        var rok = new DivisionState { Id = state.Fronts.NewDivisionId(), Name = "ROK 1", SideId = "blue", Nation = rokOf.Nation, Type = rokOf.Type, CellId = line.Id, Strength = 100, Organisation = rokOf.Organisation };
        state.Fronts.Divisions.Add(rok);
        foreach (DivisionState d in reds)
        {
            d.CellId = at.Id;
            d.MovingTo = null;
            d.Attacking = null;
            d.MarchTo = null;
            state.Fronts.Divisions.Add(d);
        }
        more?.Invoke(land, line);
        land.Battle.Prepare();
        land.Update();
        // (The first hour stepped: the sectors and the plans made.)
        state.Now = state.Now.AddHours(1);
        land.Update();
        return (state, land, rok, line);
    }

    // The hops between two cells by land (at most `most`; most + 1 farther).
    private static int Hops(LandCell from, LandCell to, int most)
    {
        var seen = new HashSet<LandCell> { from };
        var ring = new List<LandCell> { from };
        for (int hops = 0; hops <= most; hops++)
        {
            if (ring.Contains(to))
                return hops;
            ring = ring.SelectMany(c => c.Neighbours).Where(seen.Add).ToList();
        }
        return most + 1;
    }

    // A red line cell (red's at the start, next to blue's) chosen by `fits`.
    private static LandCell RedLine(LandFronts land, Func<LandCell, bool> fits) =>
        land.CellsOf("korea").Where(c => land.StartOwnerOf(c) == "red" && c.Neighbours.Any(n => land.StartOwnerOf(n) == "blue") && fits(c)).OrderBy(c => c.Index).FirstOrDefault();

    // Blue counter-attacks in Korea (red the attacker, blue the weaker), so before the rule it never walked into red's own ground, and red's
    // one sector holder screened its whole line from afar: now the ROK division, nothing of red's within two cells of its red neighbours,
    // walks into one of them at march speed and stands on red's start ground.
    public static void ACounterAttackerWalksIntoUnopposedGround()
    {
        var (state, land, rok, line) = Lonely((l, c) => RedLine(l, r => Hops(r, c, 6) > 6));
        Assert.True(land.Battle.PostureOf("korea", "blue") == FrontPosture.Counter, $"blue counter-attacks: {land.Battle.PostureOf("korea", "blue")}");
        List<LandCell> targets = line.Neighbours.Where(n => land.StartOwnerOf(n) == "red").ToList();
        Assert.True(targets.All(e => land.Battle.Unopposed(e.Index, "blue")), "its red neighbours unopposed");
        Assert.True(targets.Any(e => land.Battle.Defended(e.Index, "blue")), "screened from afar by red's sector holder (the old rule's block)");
        for (int h = 0; h < 12 && land.StartOwnerOf(land.Map.Cell(rok.CellId)) != "red"; h++)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
        }
        LandCell now = land.Map.Cell(rok.CellId);
        Assert.True(land.StartOwnerOf(now) == "red" && land.OwnerOf(now) == "blue", $"the ROK walked into red's ground: {rok}, at {now.Id} ({land.StartOwnerOf(now)}'s at the start)");
        // (The pace, told: the hours of a step on into red's ground at Korea's pace, on foot; a mechanised division takes 0.15 / 0.25 of it.)
        double cellHours = land.Battle.PaceOf("korea").CellHours;
        var steps = now.Neighbours.Where(n => land.OwnerOf(n) == "red").Select(n => land.Battle.MoveHours(rok, n, cellHours)).ToList();
        Console.WriteLine($"    a step on: {(steps.Count == 0 ? 0 : steps.Average()):0.0} h on foot ({cellHours:0.0} h a cell's fighting in Korea)");
    }

    // A red division within two cells of the ROK's red neighbour: that cell is still defended (attacked, not walked into).
    public static void ACellWithAnEnemyWithinTwoCellsIsStillDefended()
    {
        LandCell target = null;
        var (state, land, rok, line) = Lonely((l, c) =>
        {
            foreach (LandCell e in c.Neighbours.Where(n => l.StartOwnerOf(n) == "red").OrderBy(n => n.Index))
                if (RedLine(l, r => !c.Neighbours.Contains(r) && r != c && Hops(r, e, 2) == 2 && e.Neighbours.Any(m => m.Neighbours.Contains(r) && l.StartOwnerOf(m) == "red")) is LandCell red)
                {
                    target = e;
                    return red;
                }
            return null;
        });
        Assert.True(land.Battle.Defended(target.Index, "blue") && !land.Battle.Unopposed(target.Index, "blue") && land.Battle.Opposed(target.Index, "blue"),
            $"{target.Id} defended: {land.Battle.Defended(target.Index, "blue")}, unopposed {land.Battle.Unopposed(target.Index, "blue")}");
        Assert.True(rok.MovingTo != target.Id && rok.CellId != target.Id && land.OwnerOf(target) == "red", $"not walked into: {rok}");
    }

    // A garrison still blocks: the ROK's red neighbours with a strong garrison are neither unopposed nor walked into.
    public static void AGarrisonStillBlocksAnUnopposedWalkIn()
    {
        var (state, land, rok, line) = Lonely((l, c) => RedLine(l, r => Hops(r, c, 6) > 6), (l, c) =>
        {
            foreach (LandCell e in c.Neighbours.Where(n => l.StartOwnerOf(n) == "red"))
                l.GarrisonDefence[e.Index] = 1000;
        });
        List<LandCell> targets = line.Neighbours.Where(n => land.StartOwnerOf(n) == "red").ToList();
        Assert.True(targets.All(e => !land.Battle.Unopposed(e.Index, "blue") && land.Battle.Opposed(e.Index, "blue")), "garrisoned: opposed");
        for (int h = 0; h < 6; h++)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
        }
        Assert.True(targets.All(e => land.OwnerOf(e) == "red" && rok.MovingTo != e.Id) && land.StartOwnerOf(land.Map.Cell(rok.CellId)) == "blue", $"none taken: {rok}");
    }

}
