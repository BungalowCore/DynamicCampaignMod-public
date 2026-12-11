using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The campaigns as the mod ships them, loaded once for the game master's F7 tests and its long run (GameMasterLongRunTests): their
// definitions, nav grids and the game's units of their year.
internal static class GameMasterWorlds
{
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    // A fresh definition each time (a test may change it: the fog), its nav grid kept.
    public static CampaignDefinition Def(string id) => CampaignDefinition.Load(TestPaths.Campaign(id));

    public static NavGrid Nav(string id)
    {
        lock (Navs)
        {
            if (!Navs.TryGetValue(id, out NavGrid nav))
            {
                CampaignDefinition definition = Def(id);
                Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap);
                if (definition.straits != null && definition.straits.Count > 0)
                    heights = heights.Carve(definition.straits);
                Navs[id] = nav = new NavGrid(heights, definition.bounds);
            }
            return nav;
        }
    }

    // `id` from its start, the game's units of its year, calm weather, the player's side as asked (null: the campaign's default), the fog on.
    // `gameLike`: the snapshot answering as the game's catalogue does for what it lacks (GameLikeCatalog: the long run's battles).
    // ((Rework P8, package L) `realWeather`: the campaign's own weather model, not the calm; `newRules`: the start screen's new rules (war will,
    // the land war), as a new game is started by default.)
    public static CampaignSim Start(string id, string playerSide = null, Action<CampaignDefinition> change = null, bool gameLike = false, bool realWeather = false,
                                    bool newRules = false, bool shipCap = false)
    {
        CampaignDefinition definition = Def(id);
        definition.fogOfWar = true;
        change?.Invoke(definition);
        IUnitCatalog catalog = RatingsTests.CatalogOf(definition.start.Year < 1980 ? 1972 : 1985);
        if (gameLike)
            catalog = new GameLikeCatalog(catalog);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = playerSide, NewRules = newRules }), Nav(id), catalog);
        if (!realWeather)
            sim.Weather.Sample = (p, utc) => default;
        // ((1.0.1 package 5, item 19) The campaigns' starts stand over the game master's cap, so these worlds have it off unless `shipCap`; the
        // cap's own tests (GameMasterCapTests) and the openings harness run with it, as every game does.)
        sim.State.NoShipCap = !shipCap;
        return sim;
    }

    // East Asia 1985, blue played, the intel cleared, red taken over now (its strength now kept), blue's whole fleet in port.
    public static CampaignSim EastAsia()
    {
        CampaignSim sim = Start("east_asia_1985", "blue");
        sim.State.Intel.Clear();
        // ((1.0.1 package 5, item 19) A world built far over the game master's cap: off here; the cap's own tests turn it on (GameMasterCapTests).)
        sim.State.NoShipCap = true;
        sim.State.NoFarSea = true;
        SideAiState red = sim.AI.Memory("red");
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        red.TakeoverStrength = sim.AI.Cast.SideStrength("red");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.AtSea).ToList())
            Home(sim, t);
        sim.State.Flights.RemoveAll(f => f.SideId == "blue");
        return sim;
    }

    public static void Home(CampaignSim sim, TaskForce t)
    {
        BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == t.SideId)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), t.Position)).First();
        t.PortId = port.id;
        t.Position = sim.State.Position(port);
        t.Route.Clear();
    }

    public static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    // A point of open water `nm` from `from`, the first bearing (by 15°) that has one.
    public static GeoPoint OpenWater(CampaignSim sim, GeoPoint from, double nm) =>
        Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(from, i * 15, nm)).First(x => sim.Orders.Nav.IsOpenWater(x, NavGrid.OpenWaterDepthM));
}

// (Rework P2/P3, F7) The game master's rows of F7's "Forces and bases" card (Sim/ExerciseControl.GameMaster,
// bound in UI/Cheats/CheatsViewModel) on East Asia 1985 as the mod ships it: a group added at an enemy port through the cast's test (in port, at
// sea off it; refused with the reason and nothing kept; the second row past the test), the selected enemy group removed quietly or the reason it
// stays, a peak now in the selected place's sea region, the difficulty, the readout's numbers.
internal static class GameMasterExerciseTests
{
    private const string Red = "red", Blue = "blue";

    public static void F7AddsAnEnemyGroupThroughTheCastsTest()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        BaseDefinition vladivostok = state.Base("vladivostok");
        GeoPoint port = state.Position(vladivostok);
        SideAiState red = sim.AI.Memory(Red);
        BaseDefinition ours = state.Definition.bases.First(b => state.OwnerOf(b.id) == Blue && b.kind != BaseKind.AirBase);
        Assert.True(ExerciseControl.AddEnemyGroup(state, sim.AI, ours, "asw", false, false).StartsWith("Select an enemy port"), "one of our ports: refused");
        Assert.True(ExerciseControl.AddEnemyGroup(state, sim.AI, null, "asw", false, false).StartsWith("Select an enemy port"), "nothing selected");

        // In port, nothing of his near: it arrives, the cast's own, kept as a Test arrival placed.
        int groups = state.TaskForces.Count;
        string said = ExerciseControl.AddEnemyGroup(state, sim.AI, vladivostok, "asw", false, false);
        TaskForce added = state.TaskForces.Last();
        Assert.True(state.TaskForces.Count == groups + 1 && added.SideId == Red && added.PortId == vladivostok.id && added.Ships.All(s => s.CastAdded) && said.Contains("in port at Vladivostok"),
            $"in port: {said}");
        Assert.True(red.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Test && a.GroupId == added.Id), "kept as the cast's Test arrival, placed");

        // His DESRON within look range of the port: refused, the reason said, nothing kept.
        TaskForce desron = GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, port, 150));
        groups = state.TaskForces.Count;
        int arrivals = red.Arrivals.Count;
        said = ExerciseControl.AddEnemyGroup(state, sim.AI, vladivostok, "asw", false, false);
        Assert.True(said.StartsWith("Refused at Vladivostok") && said.Contains("within look range") && state.TaskForces.Count == groups && red.Arrivals.Count == arrivals,
            $"watched: {said}");

        // The second row: placed all the same, what the test said told.
        said = ExerciseControl.AddEnemyGroup(state, sim.AI, vladivostok, "asw", false, true);
        Assert.True(state.TaskForces.Count == groups + 1 && said.Contains("placed past the test") && said.Contains("within look range"), $"forced: {said}");

        // At sea off the port, his DESRON home again: a point some 100 nm off that passes the sea test, sailed from Vladivostok.
        GameMasterWorlds.Home(sim, desron);
        said = ExerciseControl.AddEnemyGroup(state, sim.AI, vladivostok, "submarine", true, false);
        TaskForce boat = state.TaskForces.Last();
        Assert.True(boat.AtSea && boat.SailedFrom == vladivostok.id && GeoPoint.DistanceNm(boat.Position, port) is double nm && nm > 60 && nm < 140 && said.Contains("at sea"),
            $"at sea: {said}");
        Assert.True(sim.AI.Cast.SeaRefusal(boat.Position, boat.Ships.Select(s => s.UnitIni).ToList(), vladivostok) == null, "where the sea test lets it");
    }

    public static void F7RemovesTheSelectedEnemyGroupOrSaysWhyNot()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        BaseDefinition vladivostok = state.Base("vladivostok");
        ExerciseControl.AddEnemyGroup(state, sim.AI, vladivostok, "asw", false, false);
        TaskForce added = state.TaskForces.Last();
        Assert.True(ExerciseControl.RemoveEnemyGroup(state, sim.AI, state.TaskForces.First(t => t.SideId == Blue)).StartsWith("Select an enemy task force"), "one of ours: refused");
        state.IntelOf(Blue).Contacts[added.Id] = new Contact { MoverId = added.Id, LastSeen = state.Now.AddHours(-2) };
        string said = ExerciseControl.RemoveEnemyGroup(state, sim.AI, added);
        Assert.True(said.Contains("stays") && said.Contains("contact") && state.TaskForces.Contains(added), $"held: {said}");
        state.IntelOf(Blue).Contacts.Remove(added.Id);
        int log = state.Log.Losses.Count + state.Log.Kills.Count;
        said = ExerciseControl.RemoveEnemyGroup(state, sim.AI, added);
        Assert.True(said.EndsWith("left quietly.") && !state.TaskForces.Contains(added) && state.Log.Losses.Count + state.Log.Kills.Count == log, $"gone, nothing logged: {said}");
    }

    public static void F7PlansAPeakNowAndSetsTheDifficulty()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        GeoPoint at = state.Position(state.Base("vladivostok"));
        Assert.True(ExerciseControl.PlanPeakNow(state, sim.AI, null).StartsWith("Select"), "nothing selected");
        string said = ExerciseControl.PlanPeakNow(state, sim.AI, at);
        Peak peak = red.Rhythm.Peak;
        Assert.True(peak != null && peak.Due == state.Now && peak.Region == Rhythm.RegionKey(state, at) && peak.Factor == 2 && red.NextPlan == state.Now
                    && Rhythm.PeakOn(state, red, peak.Region) && said.Contains("x2"), $"a peak now: {said}");
        state.WarWill.TalksOpen = true;
        red.Rhythm.Peak = null;
        Assert.True(ExerciseControl.PlanPeakNow(state, sim.AI, at).StartsWith("Talks are open") && red.Rhythm.Peak == null, "none while talks are open");
        state.WarWill.TalksOpen = false;
        red.TakenOver = false;
        Assert.True(ExerciseControl.PlanPeakNow(state, sim.AI, at).Contains("not taken over") && red.Rhythm.Peak == null, "none before the takeover");

        said = ExerciseControl.SetDifficulty(state, Difficulty.Hard);
        Assert.True(state.Difficulty == Difficulty.Hard && said.Contains("0.8-1.1") && said.Contains("2.5x every 5 days") && said.Contains("Back 12 h"), $"Hard: {said}");
        ExerciseControl.SetDifficulty(state, Difficulty.Easy);
        Assert.True(Rhythm.Of(state).High == 0.7, "the rhythm reads it");
    }

    public static void F7ReadsOutTheGameMastersNumbers()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        GeoPoint port = state.Position(state.Base("vladivostok"));
        string region = Rhythm.RegionKey(state, port);
        GeoPoint far = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(port, i * 15, 260))
            .First(x => sim.Orders.Nav.IsOpenWater(x, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(state, x) == region);
        GameMasterWorlds.AtSea(sim, "DESRON 15", far);
        sim.AI.Rhythm.Run(Red, red);
        RegionPace pace = red.Rhythm.Pace[region];
        string text = ExerciseControl.GameMasterReadout(state, sim.AI);
        string name = ExerciseControl.RegionName(state, region);        Assert.True(text.Contains($"{name}: ours {pace.Ours:N0}") && text.Contains($"committed {pace.Committed:N0}") && text.Contains($"top {pace.Top:N0}")
                    && text.Contains("share") && (text.Contains("Next peak") || text.Contains("Peak ")), $"the region's numbers and the peak:\n{text}");
        Assert.True(red.Arrivals.All(a => a.GroupId != 0) ? text.Contains("No arrivals due") : text.Contains("Arrival "), $"the arrivals due:\n{text}");
        Assert.True(text.Split('\n').Count(l => l.Contains(": ours ")) == red.Rhythm.Pace.Values.Count(p => p.Ours > 0), "only the regions where he is at sea");
        DateTime offensive = red.Rhythm.OffensiveAt;
        ExerciseControl.GameMasterReadout(state, sim.AI);
        Assert.True(red.Rhythm.OffensiveAt == offensive, "reading changes nothing");
    }
}
