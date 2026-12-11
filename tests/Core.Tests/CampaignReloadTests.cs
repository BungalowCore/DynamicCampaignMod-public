using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// A whole campaign saved and loaded plays on as the game kept would: the fleets, the air, the lanes, the intelligence and the land war together.
// LandCombatTests.AReloadEveryHourPlaysTheSame has the land war alone, for longer.
internal static class CampaignReloadTests
{
    private static readonly Dictionary<string, (CampaignDefinition Definition, NavGrid Nav, IUnitCatalog Catalog)> Worlds = new Dictionary<string, (CampaignDefinition, NavGrid, IUnitCatalog)>();

    private static (CampaignDefinition Definition, NavGrid Nav, IUnitCatalog Catalog) World(string folder)
    {
        if (!Worlds.TryGetValue(folder, out var world))
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            Heightmap map = Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits);
            Worlds[folder] = world = (definition, new NavGrid(map, definition.bounds), SnapshotCatalog.Load(definition.start.Year));
        }
        return world;
    }

    private static CampaignSim New(string folder)
    {
        var world = World(folder);
        return new CampaignSim(StateFactory.Create(world.Definition, world.Catalog, new StartOptions { NewRules = true }), world.Nav, world.Catalog);
    }

    private static CampaignSave.Header HeaderOf(CampaignState state) => new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "reload" };

    private static string Saved(CampaignState state) => CampaignSave.Write(state, HeaderOf(state));

    private static CampaignSim Loaded(string json, CampaignDefinition definition, string folder)
    {
        CampaignState state = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(state != null, $"loaded ({refused})");
        var world = World(folder);
        return new CampaignSim(state, world.Nav, world.Catalog);
    }

    // What stops the clock taken away, the same way in both games.
    private static void Clear(CampaignSim sim, bool settle)
    {
        if (sim.State.WarWill.Offer != null)
            WarEnding.FightOn(sim.State);
        if (settle && sim.State.PendingEngagement is Engagement battle)
            CommandBattles.Settle(sim, battle);
        if (sim.State.PendingEngagement != null)
            TestWorld.Pass(sim);
        sim.State.PendingMerge = null;
    }

    private static JObject Parse(string json, Dictionary<string, JObject> ids)
    {
        JObject root;
        using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 512 })
            root = JObject.Load(reader);
        void Index(JToken token)
        {
            if (token is JObject o)
            {
                if (o.TryGetValue("$id", out JToken id))
                    ids[(string)id] = o;
                foreach (JProperty p in o.Properties())
                    Index(p.Value);
            }
            else if (token is JArray a)
                foreach (JToken e in a)
                    Index(e);
        }
        Index(root);
        return root;
    }

    // Every field of the mod's that is a HashSet, by name: written as a list, in no order that means anything.
    private static readonly HashSet<string> Sets = new HashSet<string>(typeof(CampaignState).Assembly.GetTypes()
        .Where(t => !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
        .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
        .Where(f => f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(HashSet<>)).Select(f => f.Name));

    // The first thing that differs between two saves, null if none: the order of a dictionary or a set and the save's own reference numbers
    // don't count (a loaded one is compact, a played one reuses its slots).
    internal static string FirstDifference(string a, string b)
    {
        if (a == b)
            return null;
        var idsA = new Dictionary<string, JObject>();
        var idsB = new Dictionary<string, JObject>();
        JObject rootA = Parse(a, idsA), rootB = Parse(b, idsB);
        var seen = new HashSet<(JToken, JToken)>();
        string Walk(JToken ra, JToken rb, string path)
        {
            JToken x = ra is JObject oa0 && oa0.TryGetValue("$ref", out JToken r0) ? idsA[(string)r0] : ra;
            JToken y = rb is JObject ob0 && ob0.TryGetValue("$ref", out JToken r1) ? idsB[(string)r1] : rb;
            if (x is JObject oa && y is JObject ob)
            {
                if (!seen.Add((oa, ob)))
                    return null;
                foreach (JProperty p in oa.Properties().Where(p => p.Name != "$id"))
                {
                    if (!ob.TryGetValue(p.Name, out JToken other))
                        return $"{path}.{p.Name}: only in the game kept";
                    string found = Walk(p.Value, other, path + "." + p.Name);
                    if (found != null)
                        return found;
                }
                JProperty extra = ob.Properties().FirstOrDefault(p => p.Name != "$id" && !oa.ContainsKey(p.Name));
                return extra == null ? null : $"{path}.{extra.Name}: only in the game loaded";
            }
            if (x is JArray aa && y is JArray ab)
            {
                if (aa.Count != ab.Count)
                    return $"{path}: {aa.Count} kept, {ab.Count} loaded";
                if (Sets.Contains(path.Substring(path.LastIndexOf('.') + 1)))
                {
                    var sa = aa.Select(t => t.ToString(Formatting.None)).OrderBy(t => t, StringComparer.Ordinal);
                    var sb = ab.Select(t => t.ToString(Formatting.None)).OrderBy(t => t, StringComparer.Ordinal);
                    return sa.SequenceEqual(sb) ? null : $"{path}: other members";
                }
                for (int i = 0; i < aa.Count; i++)
                {
                    string found = Walk(aa[i], ab[i], $"{path}[{i}]");
                    if (found != null)
                        return found;
                }
                return null;
            }
            string ta = x?.ToString(Formatting.None), tb = y?.ToString(Formatting.None);
            return ta == tb ? null : $"{path}: kept {ta}, loaded {tb}";
        }
        return Walk(rootA, rootB, "");
    }

    // Two days of each campaign, one game loaded every hour: at every hour it is the game never saved.
    public static void AWholeCampaignReloadedEveryHourPlaysTheSame() => Reload(48, 10);

    // A day of each, loaded at other minutes than the hour: players save at any.
    public static void AWholeCampaignReloadedMidHourPlaysTheSame() => Reload(24, 5, reloadEveryMinutes: 35);

    // ((A new start: Hold the Gap loaded at 21:00 measured the Netherlands front's pace as it loaded, the game kept only
    // at its next hour) A load measures no front's pace: a front with none in the save is measured at the next hour's step, as the game kept
    // does, not by the load's theatres for the readouts.
    public static void ALoadMeasuresNoFrontsPace()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        DateTime hour = sim.State.Now.Date.AddHours(sim.State.Now.Hour + 1);
        while (sim.State.Now < hour)
        {
            Clear(sim, false);
            sim.Advance(sim.State.Now.AddMinutes(5) > hour ? hour : sim.State.Now.AddMinutes(5));
        }
        Assert.True(sim.State.Fronts.Paces.ContainsKey("korea"), "Korea's pace measured by the first hour");
        JObject root = Parse(Saved(sim.State), new Dictionary<string, JObject>());
        JObject paces = (JObject)root.SelectToken("State.Fronts.Paces");
        Assert.True(paces != null && paces.Remove("korea"), "Korea's pace taken out of the save");
        CampaignSim loaded = Loaded(root.ToString(Formatting.None), sim.State.Definition, folder);
        Assert.True(!loaded.State.Fronts.Paces.ContainsKey("korea"), "not measured as the save loads");
        Assert.True(loaded.Fronts.Battle.Theatres.Any(t => t.Key.Id == "korea" && t.Divisions.Count > 0), "though Korea's theatre is fought over");
        DateTime next = hour.AddHours(1);
        while (loaded.State.Now < next)
        {
            Clear(loaded, false);
            loaded.Advance(loaded.State.Now.AddMinutes(5) > next ? next : loaded.State.Now.AddMinutes(5));
        }
        Assert.True(loaded.State.Fronts.Paces.ContainsKey("korea"), "measured at the next hour's step");
    }

    // (`settle`: the contacts auto-resolved, else let pass.)
    internal static void Reload(int hours, int stepMinutes, bool settle = false, int reloadEveryMinutes = 60, params string[] folders)
    {
        foreach (string folder in folders.Length > 0 ? folders : new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignSim kept = New(folder), reloaded = New(folder);
            CampaignDefinition definition = kept.State.Definition;
            for (int minute = stepMinutes; minute <= hours * 60; minute += stepMinutes)
            {
                Clear(kept, settle);
                Clear(reloaded, settle);
                DateTime to = kept.State.Now.AddMinutes(stepMinutes);
                kept.Advance(to);
                reloaded.Advance(to);
                bool reload = minute % reloadEveryMinutes == 0;
                if (!reload && minute % 60 != 0)
                    continue;
                string a = Saved(kept.State), b = Saved(reloaded.State);
                string difference = FirstDifference(a, b);
                Assert.True(difference == null, $"{folder}, {kept.State.Now:o} (minute {minute}): {difference}");
                if (reload)
                    reloaded = Loaded(b, definition, folder);
            }
        }
    }

    // The AI's look at the rail stays the saved hour's: within it, none again after a load; past it, one.
    // ((1.0.1, game master takeover, package 1) The stand-alone rail strike is among the passes the game master's own round never calls (package
    // 5 folds it into the day's one land strike): the old round's look, with "gameMaster": false, on a fresh copy of the campaign's definition.)
    public static void TheRailGateIsTheSavedHour()
    {
        const string folder = "east_asia_1985";
        var world = World(folder);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        definition.ai.gameMaster = false;
        var sim = new CampaignSim(StateFactory.Create(definition, world.Catalog, new StartOptions { NewRules = true }), world.Nav, world.Catalog);
        Assert.True(sim.State.AiSides.Values.All(a => !Rhythm.OwnsSide(sim.State, a.SideId)), "(the old round)");
        SideAiState ai = sim.State.AiSides.Values.First();
        // (Past DayAllows' first 20 h of the day.)
        DateTime start = sim.State.Now.Date.AddDays(1).AddHours(21);
        sim.State.Now = start;
        ai.NextPlan = start;
        sim.AI.Update();
        Assert.True(ai.RailLooked == start, $"the look is stamped: {ai.RailLooked:o}");
        CampaignSim again = Loaded(Saved(sim.State), sim.State.Definition, folder);
        SideAiState same = again.State.AiSides[ai.SideId];
        again.State.Now = start.AddMinutes(20);
        same.NextPlan = again.State.Now;
        again.AI.Update();
        Assert.True(same.RailLooked == start, "within the hour after a load: not looked again");
        // ((A new start) The first look now finds a rail target and flies the day's one rail strike, which would keep the
        // next look off for the day: the day's count taken back, so only the hour's gate is asked.)
        if (same.StrikesToday.TryGetValue(Commander.RailStrike, out DayStrikes today))
            today.Flown = 0;
        again.State.Now = start.AddMinutes(61);
        same.NextPlan = again.State.Now;
        again.AI.Update();
        Assert.True(same.RailLooked == again.State.Now, "past the hour: looked again");
    }

    // The rail's last count goes with the save only while it still stands: what it stood on changed, a load counts afresh, as the game kept
    // does at its next look.
    public static void ARailCountStandsOnlyWhileNothingHasChanged()
    {
        CampaignSim sim = New("east_asia_1985");
        LandRail rail = sim.Fronts.Rail;
        Assert.True(rail != null && rail.On, "a rail");
        rail.AiTargets("red", 1);
        FrontState fronts = sim.State.Fronts;
        Assert.True(fronts.RailCountedHour != 0 && fronts.RailCounts["red"].Pieces.Count == rail.Nodes.Count, "counted, and every node's piece kept");
        rail.Touched();
        Assert.True(fronts.RailCountedHour == 0, "a cell it stands on changed hands");
        rail.AiTargets("red", 1);
        Assert.True(fronts.RailCountedHour != 0, "counted again");
        rail.Cut(rail.Nodes.First(n => rail.IsTarget(rail.IndexOf(n.id))).id);
        Assert.True(fronts.RailCountedHour == 0, "a cut came");
    }

    // A group's flag stays as it was through a load (set from its ships once, an older save's at its load).
    public static void AGroupKeepsItsFlagThroughALoad()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        TaskForce group = sim.State.TaskForces.First(t => t.Convoy == null && t.Ships.Count > 0);
        group.Nation = "Atlantis";
        CampaignSim again = Loaded(Saved(sim.State), sim.State.Definition, folder);
        Assert.True(again.State.TaskForces.Single(t => t.Id == group.Id).Nation == "Atlantis", "the flag as saved");
    }

    // A group keeps the sea it last read through a load, within the hour and the slack; past the hour it reads it again.
    public static void AGroupKeepsItsSeaThroughALoad()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        TaskForce group = sim.State.TaskForces.First(t => t.AtSea && t.Ships.Count > 0);
        sim.Weather.UpdateCaps();
        CampaignSim again = Loaded(Saved(sim.State), sim.State.Definition, folder);
        TaskForce same = again.State.TaskForces.First(t => t.Id == group.Id);
        Assert.True(same.WeatherReadHour == group.WeatherReadHour && same.WeatherReadSea == group.WeatherReadSea && same.WeatherReadHour != default, "what it read is saved, and the load keeps it");
        int marked = same.WeatherReadSea + 1;
        same.WeatherReadSea = marked;
        again.Weather.UpdateCaps();
        Assert.True(same.WeatherSeaState == marked, $"not read again within the hour: {same.WeatherSeaState}");
        again.State.Now = again.State.Now.AddHours(1);
        again.Weather.UpdateCaps();
        Assert.True(same.WeatherReadHour != group.WeatherReadHour, "read again the next hour");
    }

    // A pass ending in the first step after a load is reported as in the game kept.
    public static void APassEndingJustAfterALoadIsReported()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        sim.Satellites.Update();
        Assert.True(sim.Satellites.Count > 0, "passes to come");
        SatellitePass pass = sim.Satellites[0];
        sim.State.Now = pass.End.AddMinutes(-1);
        sim.Satellites.Update();
        Assert.True(sim.State.SatellitesReportedThrough == sim.State.Now, "the moment is kept");
        CampaignSim again = Loaded(Saved(sim.State), sim.State.Definition, folder);
        again.State.Now = pass.End.AddMinutes(1);
        again.Satellites.Update();
        Assert.True(again.Satellites.Recent.Any(r => r.Pass.End == pass.End && r.Pass.Satellite.Id == pass.Satellite.Id), "the pass reported");
    }

    // A lane drawn just before the save takes its first delivery from the next step, as in the game kept, not from the load.
    public static void ANewLanesFirstDeliveryWaitsForTheNextStep()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        string key = sim.State.SeaLanes.Deliveries.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
        sim.State.SeaLanes.Deliveries.Remove(key);
        CampaignSim again = Loaded(Saved(sim.State), sim.State.Definition, folder);
        Assert.True(!again.State.SeaLanes.Deliveries.ContainsKey(key), "no record made at the load");
        DateTime to = sim.State.Now.AddMinutes(1);
        sim.Advance(to);
        again.Advance(to);
        Assert.True(sim.State.SeaLanes.Deliveries[key].Next == again.State.SeaLanes.Deliveries[key].Next, $"{sim.State.SeaLanes.Deliveries[key].Next:o}, {again.State.SeaLanes.Deliveries[key].Next:o}");
    }

    // (Front AI FA7) The map's land plans are a view: read after a load, with a new lane's first delivery still to be set up by the next step, they write nothing to the save.
    public static void ReadingTheLandPlansAfterALoadChangesNothing()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        string key = sim.State.SeaLanes.Deliveries.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
        sim.State.SeaLanes.Deliveries.Remove(key);
        string player = sim.State.PlayerSideId;
        byte me = (byte)sim.Fronts.SideIndex(player);
        LandCell aim = sim.Fronts.Map.Cells.First(c => sim.Fronts.FrontOf(c) == "korea" && sim.Fronts.Owner[c.Index] != me && sim.Fronts.Owner[c.Index] != LandFronts.None && sim.Fronts.Contact[c.Index]);
        FrontSideState ours = sim.State.Fronts.Front("korea").SideOf(player);
        ours.Pincer = null;
        ours.Objective = aim.Id;
        CampaignSim again = Loaded(Saved(sim.State), sim.State.Definition, folder);
        string before = Saved(again.State);
        Assert.True(LandPlans.Arrows(again.State, again.Fronts, player).Any(a => a.Ours && a.Kind == LandPlanKind.Objective), "our objective drawn");
        Assert.True(!again.State.SeaLanes.Deliveries.ContainsKey(key), "no delivery record made by the map");
        Assert.True(Saved(again.State) == before, "the save the same to the byte");
    }

    // The threats known on a segment stay the saved hour's through a load, and an older save without them weighs them at its load.
    public static void TheThreatsKnownOnALaneSurviveALoad()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = New(folder);
        LaneSegmentState record = sim.State.SeaLanes.Segments.First(s => !s.SubmarineKnown && !s.SurfaceKnown);
        record.SubmarineKnown = true;
        string json = Saved(sim.State);
        CampaignSim again = Loaded(json, sim.State.Definition, folder);
        Assert.True(again.Lanes.StateOf(record.Id).SubmarineKnown, "kept through the load's own weighing");

        CampaignState older = CampaignSave.Read(json, sim.State.Definition, out _, out _);
        older.SeaLanes.ThreatsWeighed = false;
        var world = World(folder);
        var weighed = new CampaignSim(older, world.Nav, world.Catalog);
        Assert.True(!weighed.Lanes.StateOf(record.Id).SubmarineKnown, "an older save weighs them at its load");
    }

}
