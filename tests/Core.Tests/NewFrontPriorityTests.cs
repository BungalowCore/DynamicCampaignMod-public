using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Fix: the AI sent no troops to a new front opened by a player landing; both AIs now send troops, an empty or new front
// being a priority) Sim/Fronts/LandBattle.Transfers.cs (StretchNeedsOn, FirstNeedsOn) and
// LandBattle.Travel.cs (BeachLandingOn): the defender sends divisions to meet a landing, inside a theatre it already fights in or in a quiet
// one; the lander's new divisions land over its established beachhead by sea. Each fails with its rule off.
internal static class NewFrontPriorityTests
{
    // A landing of `side`'s on `cell`: the cell its, a division of its there, its beachhead (landed now; `established` or not).
    private static DivisionState Land(CampaignState state, LandFronts land, LandCell cell, string side, string nation, string type, bool established = true)
    {
        land.HandOver(cell, side);
        var d = new DivisionState { Id = state.Fronts.NewDivisionId(), Name = "Landing Force", SideId = side, Nation = nation, Type = type, CellId = cell.Id, Strength = 100 };
        d.Organisation = state.Definition.DivisionTemplate(nation, type)?.organisation ?? 60;
        state.Fronts.Divisions.Add(d);
        state.Fronts.Beachheads.Add(new Beachhead { CellId = cell.Id, SideId = side, Name = "test", LandedAt = state.Now, Established = established });
        land.Battle.Prepare();
        return d;
    }

    // The defender's cells next to the beachhead's piece of land: the beachhead's stretch.
    private static HashSet<int> StretchOf(LandFronts land, LandCell beach, string defender)
    {
        int piece = land.Comp[beach.Index];
        byte me = (byte)land.SideIndex(defender);
        var cells = new HashSet<int>();
        foreach (LandCell c in land.Map.Cells)
            if (land.Owner[c.Index] != me && land.Comp[c.Index] == piece)
                foreach (LandCell n in c.Neighbours)
                    if (land.Owner[n.Index] == me)
                        cells.Add(n.Index);
        return cells;
    }

    // The defender's divisions standing on the beachhead's stretch or marching to it.
    private static int Meeting(CampaignState state, LandFronts land, LandCell beach, string defender)
    {
        HashSet<int> stretch = StretchOf(land, beach, defender);
        return state.Fronts.Divisions.Count(d => d.SideId == defender
                                                  && (land.Map.Cell(d.CellId) is LandCell at && stretch.Contains(at.Index) || d.MarchTo != null && land.Map.Cell(d.MarchTo) is LandCell to && stretch.Contains(to.Index)));
    }

    // Red Tide's Korea alone, no opening offensive, no reinforcements: the North lands on the South's coast far behind the line (a coastal
    // cell of the South's with no base, the farthest from the line); `hours` on, the South's divisions meeting it.
    private static int KoreaLanding(int hours, out string told)
    {
        CampaignState state = LandFrontTests.NewState("pacific_1985_red_tide");
        var names = new HashSet<string>(state.Definition.Region("korea").divisions.Select(d => d.name));
        state.Fronts.Divisions.RemoveAll(d => !names.Contains(d.Name));
        LandCombatTests.NoOpening(state);
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        byte blue = (byte)land.SideIndex("blue");
        List<LandCell> line = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == blue && land.Contact[c.Index]).ToList();
        LandCell beach = land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == blue && c.Coast && !c.BaseIds.Any() && !land.Contact[c.Index])
            .OrderByDescending(c => line.Min(l => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(l.Centre, c.Centre))).ThenBy(c => c.Index).First();
        // (The South's divisions all up on the line, none behind it: its whole army deployed against the North when the landing comes.)
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "blue"))
            d.CellId = line.OrderBy(l => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(l.Centre, land.Map.Cell(d.CellId).Centre)).ThenBy(l => l.Index).First().Id;
        land.Battle.Prepare();
        DivisionState like = state.Fronts.Divisions.First(d => d.SideId == "red");
        Land(state, land, beach, "red", like.Nation, like.Type);
        int at = 0, first = -1;
        HashSet<int> stretch = null;
        for (int h = 0; h < hours; h++)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
            stretch = StretchOf(land, beach, "blue");
            at = Math.Max(at, Meeting(state, land, beach, "blue"));
            if (first < 0 && state.Fronts.Divisions.Any(d => d.SideId == "blue" && land.Map.Cell(d.CellId) is LandCell c && stretch.Contains(c.Index)))
                first = h + 1;
            if ((h + 1) % 6 == 0)
                Console.WriteLine($"      h{h + 1}: red holds {land.Map.Cells.Count(c => land.Comp[c.Index] == land.Comp[beach.Index] && land.OwnerOf(c) == "red")} cells there; nearest blue "
                                  + $"{state.Fronts.Divisions.Where(d => d.SideId == "blue").Min(d => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(land.Map.Cell(d.CellId).Centre, beach.Centre)):0} nm; "
                                  + string.Join(", ", state.Fronts.Divisions.Where(d => d.SideId == "blue" && d.MarchTo != null).Select(d => $"{d.Name} {d.CellId}->{d.MarchTo} whole {d.MarchWhole}")));
        }
        int standing = state.Fronts.Divisions.Count(d => d.SideId == "blue" && land.Map.Cell(d.CellId) is LandCell c && stretch.Contains(c.Index));
        told = $"beach {beach.Id} in {land.Battle.TheatreAt(beach.Index)?.Key.Id}; blue on its stretch {standing} (first at hour {first}, at most {at} there or marching); blue needs: "
               + string.Join("; ", land.Battle.NeedsOf("blue").Select(n => $"{n.Front}/{n.Piece} has {n.Have:0.#} enemy {n.Enemy:0.#} line {n.Line}"));
        return standing;
    }

    // Hold the Gap, the land war a day on, no reinforcements: the Pact lands on `country`'s coast where no front is (a coastal cell of NATO's
    // there in no theatre, with no base, the farthest from any theatre); `hours` on, NATO's divisions standing on its stretch.
    private static int QuietLanding(string country, int hours, out string told)
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
        LandFronts land = LandFrontTests.LandOf(state);
        LandCombatTests.Run(state, land, 24);
        byte blue = (byte)land.SideIndex("blue");
        List<LandCell> fronts = land.Map.Cells.Where(c => land.Battle.TheatreAt(c.Index) != null).ToList();
        LandCell beach = land.Map.Cells.Where(c => c.Country == country && land.Owner[c.Index] == blue && c.Coast && !c.BaseIds.Any() && land.Battle.TheatreAt(c.Index) == null)
            .OrderByDescending(c => fronts.Min(f => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(f.Centre, c.Centre))).ThenBy(c => c.Index).First();
        DivisionState like = state.Fronts.Divisions.First(d => d.SideId == "red" && !d.Territorial);
        Land(state, land, beach, "red", like.Nation, like.Type);
        HashSet<int> stretch = null;
        for (int h = 0; h < hours; h++)
        {
            state.Now = state.Now.AddHours(1);
            land.Update();
            stretch = StretchOf(land, beach, "blue");
        }
        int standing = state.Fronts.Divisions.Count(d => d.SideId == "blue" && land.Map.Cell(d.CellId) is LandCell c && stretch.Contains(c.Index));
        int piece = land.Comp[land.Map.Cells.First(c => land.Owner[c.Index] == blue && c.Neighbours.Contains(beach)).Index];
        told = $"beach {beach.Id} ({country}) in {land.Battle.TheatreAt(beach.Index)?.Key.Id}; NATO on its stretch {standing}; NATO's rear on that land "
               + $"{string.Join(", ", state.Fronts.Divisions.Where(d => d.SideId == "blue" && land.Map.Cell(d.CellId) is LandCell c && land.Comp[c.Index] == piece && land.Battle.TheatreAt(c.Index) == null).Select(d => $"{d.Name} guard {d.GuardOf} str {d.Strength:0}"))}; "
               + $"line short {land.Battle.LineShort.Where(x => x.Key.Side == "blue" && x.Key.Front == land.Battle.TheatreAt(beach.Index)?.Key.Id).Select(x => x.Value).FirstOrDefault()}; "
               + $"territorials {state.Fronts.Divisions.Count(d => d.SideId == "blue" && d.Territorial && land.Map.Cell(d.CellId) is LandCell t && stretch.Contains(t.Index))}";
        return standing;
    }

    // --- The lander (BeachLandingOn) ---------------------------------------------------------------------------------------------

    private const string Gap = "atlantic_1972_hold_the_gap", Reforger = "US REFORGER";

    private static void Hours(CampaignSim sim, int hours)
    {
        sim.Fronts.Update();
        for (int i = 0; i < hours; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Fronts.Update();
        }
    }

    // Hold the Gap played by NATO, the Central Front all the Pact's (NATO's divisions there gone), and NATO's beachhead on its North Sea coast
    // (`established` or not), a division of NATO's ashore there; the land war stepped an hour.
    private static (CampaignSim Sim, LandCell Beach) Beachhead(bool established)
    {
        CampaignDefinition definition = LandFrontTests.Definition(Gap);
        CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(definition.start.Year), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        CampaignSim sim = LandOutcomeTests.Load(state, Gap).Sim;
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Fronts.Reinforcements[Reforger] = new FrontReinforcementState { Arrived = 20 };
        Hours(sim, 1);
        LandFronts land = sim.Fronts;
        foreach (LandCell cell in land.CellsOf("central_front").ToList())
            land.SetOwner(cell, "red");
        sim.State.Fronts.Divisions.RemoveAll(d => d.SideId != "red" && land.FrontOf(land.Map.Cell(d.CellId)) == "central_front");
        Hours(sim, 1);
        LandCell beach = land.CellsOf("central_front").Where(c => c.Coast && c.Country == "West Germany" && !c.BaseIds.Any() && !c.Neighbours.Any(n => land.OwnerOf(n) == "blue"))
            .OrderByDescending(c => c.Centre.Lat).ThenBy(c => c.Index).First();
        DivisionState like = sim.State.Fronts.Divisions.First(d => d.SideId == "blue" && !d.Territorial && d.Nation == "US");
        Land(sim.State, land, beach, "blue", like.Nation, like.Type, established);
        Hours(sim, 1);
        return (sim, beach);
    }

    // ((Fix) The schedules went: NATO's next standard division due, a US one (no US ground in Europe: spawned at its home port,
    // aboard at once), a day at most until its convoy sails: its voyage. The REFORGER wave spent, not to muddle it.)
    private static DivisionVoyage Sailing(CampaignSim sim)
    {
        sim.State.Fronts.Reinforcements[Reforger] = new FrontReinforcementState { Arrived = 20 };
        var known = new HashSet<DivisionVoyage>(sim.State.Fronts.Voyages);
        ProductionTests.Due(sim.State, sim.Fronts.Battle, "blue", "US");
        DivisionVoyage Voyage() => sim.State.Fronts.Voyages.FirstOrDefault(v => !known.Contains(v) && v.Division.Nation == "US");
        for (int h = 0; h < 24 && !(Voyage() is DivisionVoyage v && v.GroupId != 0); h++)
            Hours(sim, 1);
        return Voyage();
    }

    // Its convoy put into the port it sails for, an hour on: where the division is.
    private static string Arrive(CampaignSim sim, DivisionVoyage v)
    {
        TaskForce convoy = sim.State.TaskForces.FirstOrDefault(t => t.Id == v.GroupId);
        if (convoy != null)
        {
            convoy.Route.Clear();
            convoy.PortId = v.ToBaseId;
            convoy.Position = sim.State.Position(sim.State.Base(v.ToBaseId));
            convoy.InPortSince = sim.State.Now;
            sim.Supply.Update();
        }
        Hours(sim, 1);
        return sim.State.Fronts.Divisions.Contains(v.Division) ? v.Division.CellId : null;
    }

    // (iii) NATO's established beachhead (a new front, ranking first): NATO's next US division sails for the port the beachhead's line
    // over the beach runs from, and comes ashore on the beachhead's cell. Not established (its landing ships still unloading): it lands at a
    // port as before, never on the beach; nor with BeachLandingOn off.
    public static void TheLandersNewDivisionLandsOverItsBeachhead()
    {
        string Run(bool established, out string told)
        {
            var (sim, beach) = Beachhead(established);
            LandFronts land = sim.Fronts;
            DivisionVoyage v = Sailing(sim);
            told = $"beach {beach.Id} (supply {land.SupplyAt(beach, "blue"):0.##}, line from {land.BeachLine(sim.State.Fronts.Beachheads.First(h => h.SideId == "blue")).Port?.id}); "
                   + $"best front {land.Battle.BestTheatre("blue")?.Key.Id}; voyage {v?.FromBaseId} -> {v?.ToBaseId} beach {v?.BeachCellId} (sailed {v?.GroupId != 0})";
            if (v == null)
                return null;
            string at = Arrive(sim, v);
            told += $"; ashore at {at}";
            return at;
        }
        string with = Run(true, out string told);
        Console.WriteLine($"    established: {told}");
        string unloading = Run(false, out told);
        Console.WriteLine($"    not established: {told}");
        string off = Without(on => LandBattle.BeachLandingOn = on, () => Run(true, out told));
        Console.WriteLine($"    BeachLandingOn off: {told}");
        string beachId = Beachhead(true).Beach.Id;
        Assert.True(with == beachId, $"ashore on the beachhead ({with}, beach {beachId})");
        Assert.True(unloading != beachId && off != beachId, $"not on the beach unestablished ({unloading}) nor with the rule off ({off})");
    }

    // `run` with a rule switched off, then on again.
    private static T Without<T>(Action<bool> rule, Func<T> run)
    {
        rule(false);
        try
        {
            return run();
        }
        finally
        {
            rule(true);
        }
    }

    // (i) A landing inside a theatre the defender already fights in (the North behind the South's line in Korea, the South's army all up on
    // the line): within a day divisions of the South's stand on the beachhead's own stretch, more than its guards bring. Not with StretchNeedsOn off (the beachhead's line
    // only made the old front's need longer), nor with MarchToStretchOn off (a division sent inside its theatre is the front plan's from the
    // start, walked a cell at a time at the front's pace: days from the line to the coast).
    public static void TheDefenderMeetsALandingInsideItsFront()
    {
        int with = KoreaLanding(24, out string told);
        Console.WriteLine($"    with the rules: {told}");
        string off = null;
        int noStretch = Without(on => LandBattle.StretchNeedsOn = on, () => KoreaLanding(24, out off));
        Console.WriteLine($"    StretchNeedsOn off: {off}");
        int noMarch = Without(on => LandBattle.MarchToStretchOn = on, () => KoreaLanding(24, out off));
        Console.WriteLine($"    MarchToStretchOn off: {off}");
        // (One of the South's comes either way: the guard of a port within reach, LandBattle.Guards.cs; the rules send more.)
        Assert.True(with >= 2, $"the South meets the landing ({with})");
        Assert.True(noStretch < with && noMarch < with, $"fewer there with a rule off ({noStretch}, {noMarch} vs {with})");
    }

    // (ii) A landing where no front is, on land NATO shares with the Central Front (France's Atlantic coast): within a day NATO's rear on that
    // land stands on the beachhead's stretch. Not with FirstNeedsOn off (the new front ranked by its value, after the fronts already fought,
    // whose needs take the rear first), nor with MarchToStretchOn off (once in the new front's theatre, walked at the front's pace).
    public static void TheDefenderMeetsALandingWhereNoFrontWas()
    {
        int with = QuietLanding("France", 24, out string told);
        Console.WriteLine($"    with the rules: {told}");
        string off = null;
        int noFirst = Without(on => LandBattle.FirstNeedsOn = on, () => QuietLanding("France", 24, out off));
        Console.WriteLine($"    FirstNeedsOn off: {off}");
        int noMarch = Without(on => LandBattle.MarchToStretchOn = on, () => QuietLanding("France", 24, out off));
        Console.WriteLine($"    MarchToStretchOn off: {off}");
        Assert.True(with >= 1, $"NATO meets the landing ({with})");
        Assert.True(noFirst < with && noMarch < with, $"fewer there with a rule off ({noFirst}, {noMarch} vs {with})");
    }
}
