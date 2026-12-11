using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Fix: all sides in all campaigns spawn divisions continuously, at a standard rate, with no pool; no REFORGER after week 1, only the
// normal rate, under a soft cap; a slower rate for red sides) Sim/Fronts/LandBattle.Production.cs: every side's standard production, the
// shared soft cap, the REFORGER wave; the pools gone, an older save's records ignored.
internal static class ProductionTests
{
    private static readonly string[] Campaigns = { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "east_asia_1985", "pacific_1985_red_tide" };

    // `side`'s next standard division due at the next hour, of `nation` (its first turn in the side's mix).
    internal static void Due(CampaignState state, LandBattle battle, string side, string nation)
    {
        List<(string Nation, string Type)> mix = battle.ProductionMix(side);
        if (!state.Fronts.Production.TryGetValue(side, out ProductionState p))
            state.Fronts.Production[side] = p = new ProductionState();
        p.Made = mix.FindIndex(m => m.Nation == nation);
        p.Progress = 1;
    }

    // The divisions of `side` not among `before` (on the map or at sea), territorials and REFORGER's left out: those its production made.
    private static List<DivisionState> Made(CampaignState state, HashSet<string> before, string side) =>
        state.Fronts.Divisions.Concat(state.Fronts.Voyages.Select(v => v.Division))
            .Where(d => d.SideId == side && !before.Contains(d.Id) && !d.Territorial && !d.Name.StartsWith("US REFORGER")).ToList();

    // Eight days of each campaign's land war, its REFORGER wave spent: blue makes a division about every 2 days (4), red every 3 (2), each of a
    // nation of its own and in its side's mix's order; red in Pacific 1985 (no pool in the old data) too. With ProductionOn off, none.
    public static void EverySideMakesDivisionsAtItsStandardRate()
    {
        int Run(string folder, bool show, out string told)
        {
            CampaignState state = LandFrontTests.NewState(folder);
            if (state.Definition.Reinforcement("US REFORGER") is FrontReinforcementDefinition wave)
                state.Fronts.Reinforcements[wave.name] = new FrontReinforcementState { Arrived = wave.count };
            var before = new HashSet<string>(state.Fronts.Divisions.Select(d => d.Id));
            LandFronts land = LandFrontTests.LandOf(state);
            LandCombatTests.Run(state, land, 8 * 24);
            told = "";
            int all = 0;
            foreach (string side in new[] { "blue", "red" })
            {
                List<DivisionState> made = Made(state, before, side);
                List<(string Nation, string Type)> mix = land.Battle.ProductionMix(side);
                ProductionState p = state.Fronts.Production.TryGetValue(side, out ProductionState had) ? had : null;
                told += $"{side}: made {p?.Made} ({string.Join(", ", made.Select(d => $"{d.Name} at {Where(state, land, d)}"))}); ";
                all += made.Count;
                if (!show)
                    continue;
                int expected = side == "red" ? 2 : 4;
                Assert.True(made.Count >= expected - 1 && made.Count <= expected, $"{folder} {side}: {made.Count} made in 8 days (about {expected})");
                Assert.True(made.All(d => mix.Any(m => m.Nation == d.Nation && m.Type == d.Type)), $"{folder} {side}: each of its own nations and types");
                Assert.True(made.Select(d => d.Nation).OrderBy(n => n).SequenceEqual(mix.Take(p.Made).Select(m => m.Nation).OrderBy(n => n)), $"{folder} {side}: the nations in the mix's turn");
            }
            return all;
        }
        foreach (string folder in Campaigns)
        {
            Run(folder, true, out string told);
            Console.WriteLine($"    {folder}: {told}");
        }
        int off = 0;
        LandBattle.ProductionOn = false;
        try
        {
            off = Run("east_asia_1985", false, out _);
        }
        finally
        {
            LandBattle.ProductionOn = true;
        }
        Assert.True(off == 0, $"none with the rule off ({off})");
    }

    private static string Where(CampaignState state, LandFronts land, DivisionState d)
    {
        if (state.Fronts.Voyages.FirstOrDefault(v => v.Division == d) is DivisionVoyage v)
            return $"sea {v.FromBaseId}->{v.ToBaseId}";
        return land.Map.Cell(d.CellId) is LandCell c ? $"{c.Country}{(d.MarchTo != null || d.SailTo != null ? " (on its way)" : "")}" : "?";
    }

    // The shared soft cap: one ceiling N for both sides (the larger side's start count); full rate at a side's own start and up to 1.5 x N,
    // half at 1.75 x N, none at 2 x N; with ProductionCapOn off, full. In a running war: the ceiling is the larger start count, and a side at
    // twice it makes nothing in three days.
    public static void TheSoftCapIsOneCeilingForBothSides()
    {
        const int n = 100;
        Assert.True(LandBattle.CapFactor(60, n) == 1 && LandBattle.CapFactor(100, n) == 1 && LandBattle.CapFactor(140, n) == 1 && LandBattle.CapFactor(150, n) == 1,
                    "full at or under 1.5 x N");
        Assert.True(Math.Abs(LandBattle.CapFactor(175, n) - 0.5) < 1e-9 && LandBattle.CapFactor(160, n) > LandBattle.CapFactor(190, n), "slower between 1.5 and 2 x N");
        Assert.True(LandBattle.CapFactor(200, n) == 0 && LandBattle.CapFactor(250, n) == 0, "none at 2 x N");
        LandBattle.ProductionCapOn = false;
        try
        {
            Assert.True(LandBattle.CapFactor(250, n) == 1, "the rule off: full");
        }
        finally
        {
            LandBattle.ProductionCapOn = true;
        }

        CampaignState state = LandFrontTests.NewState("east_asia_1985");
        LandFronts land = LandFrontTests.LandOf(state);
        LandCombatTests.Run(state, land, 1);
        int blue = state.Fronts.Production["blue"].StartCount, red = state.Fronts.Production["red"].StartCount;
        Console.WriteLine($"    East Asia: start counts blue {blue}, red {red}; ceiling {land.Battle.ProductionCeiling()}");
        Assert.True(blue > 0 && red > 0 && land.Battle.ProductionCeiling() == Math.Max(blue, red), "the ceiling is the larger start count");
        // (Red's living divisions made twice the ceiling: a ceiling of half its own count.)
        int living = state.Fronts.Divisions.Count(d => d.SideId == "red" && !d.Territorial && d.GuardOf == null);
        state.Fronts.Production["blue"].StartCount = state.Fronts.Production["red"].StartCount = Math.Max(1, living / 2);
        int madeBefore = state.Fronts.Production["red"].Made;
        LandCombatTests.Run(state, land, 72);
        Assert.True(state.Fronts.Production["red"].Made == madeBefore, $"at twice the ceiling: none made ({state.Fronts.Production["red"].Made - madeBefore})");
    }

    // The REFORGER wave in both Atlantic campaigns: 20 divisions in the Central Front's theatre within 7 days of its opening, straight there
    // (never at sea), none after; with WavesOn off, none. The standard production off, not to muddle the count.
    public static void TheReforgerWaveBringsTwentyInAWeek()
    {
        foreach (string folder in new[] { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandCombatTests.NoProduction(state);
            LandFronts land = LandFrontTests.LandOf(state);
            var fronts = new List<string>();
            land.DivisionArrived += (front, d) =>
            {
                if (d.Name.StartsWith("US REFORGER"))
                    fronts.Add(front);
            };
            bool atSea = false;
            DateTime opened = default;
            int byWeek = 0;
            land.Update();
            for (int h = 1; h <= 9 * 24; h++)
            {
                state.Now = state.Now.AddHours(1);
                land.Update();
                if (opened == default && state.Fronts.Reinforcements.TryGetValue("US REFORGER", out FrontReinforcementState r) && r.WaveFrom != default)
                    opened = r.WaveFrom;
                atSea |= state.Fronts.Voyages.Any(v => v.Division.Name.StartsWith("US REFORGER"));
                if (opened != default && state.Now <= opened.AddDays(7))
                    byWeek = state.Fronts.Reinforcements["US REFORGER"].Arrived;
            }
            int total = state.Fronts.Reinforcements["US REFORGER"].Arrived;
            Console.WriteLine($"    {folder}: opened {opened:u}, {byWeek} by its seventh day, {total} in nine days; fronts {string.Join(",", fronts.Distinct())}");
            Assert.True(byWeek == 20 && total == 20, $"{folder}: 20 in the week, none after ({byWeek}, {total})");
            Assert.True(!atSea && fronts.Count == 20 && fronts.All(f => f == "central_front"), $"{folder}: all straight onto the Central Front ({fronts.Count})");
        }
        CampaignState off = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandCombatTests.NoProduction(off);
        LandFronts offLand = LandFrontTests.LandOf(off);
        LandBattle.WavesOn = false;
        try
        {
            LandCombatTests.Run(off, offLand, 48);
        }
        finally
        {
            LandBattle.WavesOn = true;
        }
        Assert.True(!off.Fronts.Divisions.Any(d => d.Name.StartsWith("US REFORGER")), "the rule off: none");
    }

    // Red Storm Rising: NATO's next standard division of the US's spawns at its home port across the Atlantic and sails aboard a troop convoy;
    // the convoy sunk, the division is lost, the player told (Red Storm Rising is the Pact's to play).
    public static void ARsrUsDivisionCrossesByConvoyAndCanBeSunk()
    {
        const string Rsr = "atlantic_1972_red_storm_rising";
        CampaignDefinition definition = LandFrontTests.Definition(Rsr);
        CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(definition.start.Year), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        CampaignSim sim = LandOutcomeTests.Load(state, Rsr).Sim;
        sim.Weather.Sample = (p, utc) => default;
        void Hours(int hours)
        {
            sim.Fronts.Update();
            for (int i = 0; i < hours; i++)
            {
                sim.State.Now = sim.State.Now.AddHours(1);
                sim.Fronts.Update();
            }
        }
        Hours(1);
        var known = new HashSet<DivisionVoyage>(sim.State.Fronts.Voyages);
        Due(sim.State, sim.Fronts.Battle, "blue", "US");
        DivisionVoyage Voyage() => sim.State.Fronts.Voyages.FirstOrDefault(v => !known.Contains(v) && v.Division.Nation == "US");
        for (int h = 0; h < 24 && !(Voyage() is DivisionVoyage v && v.GroupId != 0); h++)
            Hours(1);
        DivisionVoyage voyage = Voyage();
        TaskForce convoy = voyage == null ? null : sim.State.TaskForces.FirstOrDefault(t => t.Id == voyage.GroupId);
        Console.WriteLine($"    {voyage?.Division.Name}: {voyage?.FromBaseId} -> {voyage?.ToBaseId}, convoy {convoy?.Name}");
        Assert.True(voyage != null && convoy != null && sim.State.Base(voyage.FromBaseId).lon < -40 && sim.State.OwnerOf(voyage.ToBaseId) == "blue",
                    $"at sea from America ({voyage?.FromBaseId} -> {voyage?.ToBaseId})");
        string port = sim.State.Base(voyage.ToBaseId).name;
        sim.State.TaskForces.Remove(convoy);
        Hours(1);
        string line = DynamicCampaignMod.Core.AI.TroopConvoys.SunkLine(port, voyage.Division.Name);
        Console.WriteLine($"    after: voyage kept {sim.State.Fronts.Voyages.Contains(voyage)}, on the map {sim.State.Fronts.Divisions.Contains(voyage.Division)}; told: "
                          + string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains("sunk")).Select(m => $"{m.SideId}: {m.Text}")));
        Assert.True(!sim.State.Fronts.Voyages.Contains(voyage) && !sim.State.Fronts.Divisions.Contains(voyage.Division)
                    && sim.State.Messages.Any(m => m.Text == line && m.SideId == sim.State.PlayerSideId), $"sunk: lost, told the player ({line})");
    }

    // Each campaign at its start, sea moves on (the whole campaign): where a standard division of each of each side's nations comes in, at home
    // (its country) or at its home port aboard for a landing port; every nation's has somewhere (none stays unmade).
    public static void WhereEachNationsDivisionsSpawn()
    {
        foreach (string folder in Campaigns)
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(definition.start.Year), new StartOptions { NewRules = true });
            CampaignSim sim = LandOutcomeTests.Load(state, folder).Sim;
            sim.Weather.Sample = (p, utc) => default;
            sim.Fronts.Update();
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Fronts.Update();
            var lines = new List<string>();
            foreach (string side in new[] { "blue", "red" })
                foreach (string nation in sim.Fronts.Battle.ProductionMix(side).Select(m => m.Nation).Distinct())
                {
                    var before = new HashSet<string>(sim.State.Fronts.Divisions.Select(d => d.Id).Concat(sim.State.Fronts.Voyages.Select(v => v.Division.Id)));
                    Due(sim.State, sim.Fronts.Battle, side, nation);
                    sim.State.Now = sim.State.Now.AddHours(1);
                    sim.Fronts.Update();
                    DivisionState d = Made(sim.State, before, side).FirstOrDefault();
                    string where = d == null ? "nowhere"
                        : sim.State.Fronts.Voyages.FirstOrDefault(v => v.Division == d) is DivisionVoyage v ? $"aboard at {v.FromBaseId} for {v.ToBaseId}{(v.BeachCellId != null ? " (beach)" : "")}"
                        : sim.Fronts.Map.Cell(d.CellId) is LandCell c ? $"{c.Country}{(d.SailTo != null ? $", marching to {d.SailFrom} to sail for {d.SailTo}" : d.MarchTo != null ? $", marching to {sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.MarchTo))}" : $", {sim.Fronts.FrontOf(c)}")}" : "?";
                    lines.Add($"{side} {nation}{(d != null && d.Nation != nation ? $" (made {d.Nation})" : "")}: {where}");
                    Assert.True(d != null, $"{folder} {side} {nation}: nowhere to come in");
                }
            Console.WriteLine($"    {folder}: {string.Join("; ", lines)}");
        }
    }

    // An older save's pool record (the Soviet Second Echelon half way to its next division, a credit waiting) loads and is ignored: no division
    // of it comes in two days, the record kept as it was.
    public static void AnOlderSavesPoolRecordIsIgnored()
    {
        const string Gap = "atlantic_1972_hold_the_gap";
        CampaignState state = LandFrontTests.NewState(Gap);
        LandCombatTests.NoProduction(state);
        var older = new FrontReinforcementState { Arrived = 3, Progress = 0.9 };
        older.Credits.Add(new TroopCredit { Unit = "Soviet Second Echelon 4th Armour Division", Type = "armour", Share = 1 });
        state.Fronts.Reinforcements["Soviet Second Echelon"] = older;
        CampaignDefinition definition = LandFrontTests.Definition(Gap);
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "older pools" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), definition, out _, out string refused);
        FrontReinforcementState back = loaded?.Fronts.Reinforcements.TryGetValue("Soviet Second Echelon", out FrontReinforcementState r) == true ? r : null;
        Assert.True(back != null && back.Arrived == 3, $"loaded with its record ({refused})");
        LandFronts land = LandFrontTests.LandOf(loaded);
        LandCombatTests.Run(loaded, land, 48);
        Assert.True(!loaded.Fronts.Divisions.Any(d => d.Name.StartsWith("Soviet Second Echelon")) && back.Arrived == 3 && back.Credits.Count == 1,
                    "ignored: no division of it, its record as it was");
    }
}
