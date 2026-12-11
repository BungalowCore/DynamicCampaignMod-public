using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Front AI FA5) The order of things: who is picked, what a front takes before a guard and which guard first, a port's bar, only a new game placed at once.
internal static class FrontAiGuardOrderTests
{
    private const string Folder = "east_asia_1985";

    private sealed class Niigata
    {
        public CampaignState State;
        public LandFronts Land;
        public LandCell Beach, Osaka;
        public List<LandCell> Line;
        public string Front => Land.FrontOf(Beach);

        public DivisionState Rear(string name) => Land.AddDivision("blue", "Japan", "infantry", name, Osaka, 100);

        public DivisionState Guard(string name, int post)
        {
            DivisionState d = Rear(name);
            d.GuardOf = Land.Map.Cells[post].Id;
            return d;
        }

        // The clock started, then the one hour whose redeployment is the test's.
        public void Redeployment()
        {
            Land.Update();
            State.Now = State.Now.AddHours(1);
            Land.Update();
        }
    }

    // (As LandTerritorialTests.Niigata; GuardsOff: the guards are the test's, by hand. The next hour a redeployment.)
    private static Niigata AtNiigata(int red, int blue, int hops)
    {
        CampaignState state = LandFrontTests.NewState(Folder);
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
        state.Fronts.Divisions.Clear();
        while ((state.Now.Hour + 1) % (int)LandBattle.RedeployHours != 0)
            state.Now = state.Now.AddHours(1);
        LandFronts land = LandFrontTests.LandOf(state);
        land.Battle.GuardsOff = true;
        LandCell beach = land.Map.CellAt(37.92, 139.04) ?? land.Map.NearestCell(37.92, 139.04, 15);
        var head = new List<LandCell> { beach };
        for (int k = 0; k < hops; k++)
            head = head.Concat(head.SelectMany(c => c.Neighbours)).Distinct().ToList();
        foreach (LandCell c in head)
            land.SetOwner(c, "red");
        land.Standing(land.FrontOf(beach)).Entries["red"] = beach.Id;
        for (int i = 0; i < red; i++)
            land.AddDivision("red", "Soviet", "marines", $"Soviet {i + 1} Naval Infantry", beach, 100);
        List<LandCell> line = land.Map.Cells.Where(c => land.OwnerOf(c) == "blue" && c.Neighbours.Any(n => head.Contains(n))).OrderBy(c => c.Index).ToList();
        LandCell osaka = land.Map.CellAt(34.69, 135.50) ?? land.Map.NearestCell(34.69, 135.50, 15);
        land.Battle.Prepare();
        List<LandCell> main = line.Where(c => land.Comp[c.Index] == land.Comp[osaka.Index]).ToList();
        for (int i = 0; i < blue; i++)
            land.AddDivision("blue", "Japan", "infantry", $"JGSDF {i + 1} Division", main[i % main.Count], 100);
        return new Niigata { State = state, Land = land, Beach = beach, Osaka = osaka, Line = line };
    }

    // (The port bar at its use, beyond the constant) A port under 30 is no new post; one already guarded keeps it down to GuardKeepValue.
    public static void APortUnderTheBarIsNoNewPost()
    {
        Niigata n = AtNiigata(red: 0, blue: 0, hops: 1);
        // ((1.0.1 portfield) One whose cell has no airfield beside its port: one with it (LandMap.BaseCells) is worth 12 more, over the bar half fed.)
        Dictionary<string, LandCell> decides = n.Land.Map.BaseCells(n.State.Definition);
        var port = n.Land.Battle.PostsOf("blue").First(p => !p.Capital
            && !decides.Any(d => d.Value.Index == p.Cell && n.State.Definition.Base(d.Key)?.kind == BaseKind.AirBase));
        n.Land.PortSupply = (side, b) => n.Land.Map.Cells[port.Cell].BaseIds.Contains(b.id) ? 0.5 : 1;
        n.State.Now = n.State.Now.AddHours(1);
        double value = n.Land.Battle.ValueOf(port.Cell);
        Assert.True(value >= LandBattle.GuardKeepValue && value < LandBattle.GuardPortValue, $"between the two: {value}");
        Assert.True(!n.Land.Battle.PostsOf("blue").Any(p => p.Cell == port.Cell), "under the bar: no new post");
        n.Guard("A Guard", port.Cell);
        Assert.True(n.Land.Battle.PostsOf("blue").Any(p => p.Cell == port.Cell), "guarded: keeps its post");
    }

    // Mutant 5. Territorials first, then the most worn, then the nearest: a far territorial and a far worn division before the three fresh ones by the post.
    public static void GuardsArePickedTerritorialsThenWornThenNearest()
    {
        CampaignState state = LandFrontTests.NewState(Folder);
        LandCombatTests.NoOpening(state);
        state.Fronts.Divisions.Clear();
        LandFronts land = LandFrontTests.LandOf(state);
        land.Battle.GuardsOff = true;
        land.Update();
        land.Battle.GuardsOff = false;
        land.Battle.Prepare();
        var post = land.Battle.PostsOf("blue")[0];
        Assert.True(post.Capital && post.Wanted == 3, "a capital first");
        byte me = (byte)land.SideIndex("blue");
        var seen = new HashSet<int> { post.Cell };
        var order = new List<int> { post.Cell };
        for (int k = 0; k < order.Count; k++)
            foreach (int x in land.Next[order[k]])
                if (land.Owner[x] == me && land.Comp[x] == land.Comp[post.Cell] && seen.Add(x))
                    order.Add(x);
        List<LandCell> rear = order.Skip(1).Where(c => land.Battle.TheatreAt(c) == null).Select(c => land.Map.Cells[c]).ToList();
        Assert.True(rear.Count >= 10, $"room to march ({rear.Count})");
        DivisionState At(string name, LandCell cell, double strength) => land.AddDivision("blue", "Japan", "infantry", name, cell, strength);
        DivisionState near1 = At("Near 1", rear[0], 100), near2 = At("Near 2", rear[1], 100), near3 = At("Near 3", rear[2], 100);
        DivisionState worn = At("Worn", rear[rear.Count - 1], 40), territorial = At("Territorial", rear[rear.Count - 2], 100), far = At("Far", rear[rear.Count - 3], 100);
        territorial.Territorial = true;
        land.Battle.PlaceGuards();
        string id = land.Map.Cells[post.Cell].Id;
        string picked = string.Join(", ", state.Fronts.Divisions.Where(d => d.GuardOf == id).Select(d => d.Name));
        Assert.True(territorial.GuardOf == id && worn.GuardOf == id && far.GuardOf != id && new[] { near1, near2, near3 }.Count(d => d.GuardOf == id) == 1, $"picked: {picked}");
    }

    // Mutant 9. A line short: the plain rear goes, the guard stays.
    public static void RedeployTakesTheRearBeforeAGuard()
    {
        Niigata n = AtNiigata(red: 1, blue: 0, hops: 2);
        int thin = LandBattle.ThinLineWidth * FrontSectors.FrontageCells("infantry", false);
        int rears = (n.Line.Count + thin - 1) / thin + 1;
        DivisionState guard = n.Guard("A Guard", n.Land.Battle.PostsOf("blue")[0].Cell);
        List<DivisionState> rear = Enumerable.Range(1, rears).Select(i => n.Rear($"Rear {i}")).ToList();
        n.Redeployment();
        Assert.True(rear.Any(d => d.MarchTo != null), "the rear sent");
        Assert.True(guard.GuardOf != null && guard.MarchTo == null, $"the guard stays: {guard.MarchTo}");
    }

    // Mutant 10. Outnumbered but held thinly: the plain rear goes, the guard stays.
    public static void RedeployLeavesAGuardWhenOnlyOutnumbered()
    {
        Niigata n = AtNiigata(red: 4, blue: 2, hops: 1);
        DivisionState guard = n.Guard("A Guard", n.Land.Battle.PostsOf("blue")[0].Cell);
        DivisionState rear = n.Rear("Rear");
        n.Redeployment();
        Assert.True(n.Land.Battle.LineShort[(n.Front, "blue")] == 0, $"held thinly: short {n.Land.Battle.LineShort[(n.Front, "blue")]}");
        Assert.True(rear.MarchTo != null, "outnumbered: the rear sent");
        Assert.True(guard.GuardOf != null && guard.MarchTo == null, $"the guard stays: {guard.MarchTo}");
    }

    // Mutant 11. Short with no rear left: the least valuable post gives up its guard, the capital last.
    public static void RedeployTakesTheLeastValuablePostFirst()
    {
        Niigata n = AtNiigata(red: 1, blue: 1, hops: 1);
        var posts = n.Land.Battle.PostsOf("blue");
        var capital = posts.First(p => p.Capital);
        var ports = posts.Where(p => !p.Capital).ToList();
        Assert.True(ports.Count >= 2, "two ports");
        // (A port's worth moves with its lane: this one's poor from the next hour.)
        n.Land.PortSupply = (side, b) => n.Land.Map.Cells[ports[1].Cell].BaseIds.Contains(b.id) ? 0.5 : 1;
        DivisionState atCapital = n.Guard("A Capital", capital.Cell), rich = n.Guard("B Rich", ports[0].Cell), poor = n.Guard("C Poor", ports[1].Cell);
        n.Redeployment();
        Assert.True(n.Land.Battle.ValueOf(ports[1].Cell) < n.Land.Battle.ValueOf(ports[0].Cell), "the poor port worth less");
        string went = $"capital {atCapital.MarchTo}, rich {rich.MarchTo}, poor {poor.MarchTo}";
        Assert.True(poor.GuardOf == null && poor.MarchTo != null, $"the least valuable called: {went}");
        Assert.True(atCapital.GuardOf != null && atCapital.MarchTo == null && rich.GuardOf != null && rich.MarchTo == null, $"the others stay: {went}");
    }

    // Mutant 12. A guard standing inside a front (called to a landing) is no spare for another.
    public static void AGuardOnAFrontIsNotFreeToGo()
    {
        CampaignState state = LandFrontTests.NewState(Folder);
        LandCombatTests.NoOpening(state);
        LandFronts land = LandFrontTests.LandOf(state);
        land.Battle.GuardsOff = true;
        land.Update();
        state.Now = state.Now.AddHours(1);
        land.Update();
        foreach (string side in state.Definition.sides.Select(s => s.id).Where(s => land.Battle.NeedsOf(s).Sum(n => n.Free) > 0).ToList())
        {
            foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == side))
                d.GuardOf = "somewhere";
            Assert.True(land.Battle.NeedsOf(side).Sum(n => n.Free) == 0, $"{side}: none free");
            return;
        }
        Assert.True(false, "no front had a free division");
    }

    // Mutant 17. Only a new game's first hour places them: a clock gone back to a save doesn't.
    public static void AClockGoneBackPlacesNobody()
    {
        CampaignState state = LandFrontTests.NewState(Folder);
        LandCombatTests.NoOpening(state);
        LandFronts land = LandFrontTests.LandOf(state);
        land.Battle.GuardsOff = true;
        land.Update();
        land.Battle.GuardsOff = false;
        state.Fronts.SteppedThrough = state.Fronts.SteppedThrough.AddHours(5);
        land.Update();
        Assert.True(state.Fronts.Divisions.All(d => d.GuardOf == null), "none placed");
    }
}
