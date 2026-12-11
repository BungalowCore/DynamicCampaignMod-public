using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework B2, package B: landings no longer take capital ships, a capital group covers a landing as a whole group) A landing's
// escorts come from surface action and ASW groups and lone escorts (Commander.EscortLanding), never a capital ship; when the defence calls
// for more than they give, a free capital group there or near covers it whole (CoverLandingTask: it follows it, keeping its template, ships
// and name) until the landing is over, then is released. An AI opening landing's campaign.json escort holding a capital ship covers it as
// its own group (StateFactory.OpeningInvasions). An older save's landing group holding capital ships keeps them at sea and lets them go,
// a group of their own, once back in port (Unescort). On the real campaigns, by the game's own data for the year (RatingsTests.CatalogOf).
internal static class LandingCoverTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    private static CampaignDefinition Def(string id)
    {
        lock (Definitions)
        {
            if (!Definitions.TryGetValue(id, out CampaignDefinition definition))
                Definitions[id] = definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            return definition;
        }
    }

    private static NavGrid Nav(string id)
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

    // ((Rework P6, A2) `gameMaster` false (its own definition, not the shared one): the commander's own landings (Commander.Invade), which run
    // only for a side the game master doesn't run for since A2; the tests of a landing mounted by that logic run there.)
    private static CampaignSim Sim(string id, int year, bool gameMaster = true)
    {
        CampaignDefinition definition = Def(id);
        if (!gameMaster)
        {
            definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            definition.ai.gameMaster = false;
        }
        return new CampaignSim(StateFactory.Create(definition, RatingsTests.CatalogOf(year)), Nav(id), RatingsTests.CatalogOf(year));
    }

    private static bool Capital(CampaignSim sim, Hull ship) => Commander.RoleOf(sim.State, sim.Catalog, ship) == Commander.ShipRole.Capital;

    private static string Show(TaskForce t) => t == null ? "(none)" : $"{t.Name}: {string.Join(", ", t.Ships.Select(s => s.UnitIni))}";

    // A group brought into `port` (its course and mission dropped), its ships full (ready to sail: AiTask.ReadyToSail) and of that home.
    private static void Berth(CampaignSim sim, TaskForce group, string port)
    {
        group.PortId = port;
        group.Position = sim.State.Position(sim.State.Definition.Base(port));
        group.Route.Clear();
        group.Mission = null;
        foreach (Hull ship in group.Ships)
        {
            Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
            ship.HomeId = port;
        }
    }

    // A new group of `units` in `port` (full, of that home).
    private static TaskForce InPort(CampaignSim sim, string name, string port, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "red", Nation = "Soviet", SpeedKnots = 15 };
        foreach (string unit in units)
            group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Fuel = 1 });
        sim.State.TaskForces.Add(group);
        Berth(sim, group, port);
        return group;
    }

    // Red's AI with no task left and nothing else in `port`, but `keep`; its plans held until asked (Plan).
    private static SideAiState Quiet(CampaignSim sim, string port, params TaskForce[] keep)
    {
        SideAiState red = sim.AI.Memory("red");
        red.Tasks.Clear();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == port && !keep.Contains(t));
        red.Reorganised = sim.State.Now;
        red.NextPlan = red.NextReact = DateTime.MaxValue;
        return red;
    }

    // One planning round now, a landing forced (SideAiState.InvadeNow), then `minutes` on (no contact holding the clock).
    private static void Plan(CampaignSim sim, bool invade, double minutes = 1)
    {
        SideAiState red = sim.AI.Memory("red");
        red.InvadeNow = invade;
        red.NextPlan = sim.State.Now;
        Run(sim, minutes);
        red.NextPlan = DateTime.MaxValue;
    }

    private static void Run(CampaignSim sim, double minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        while (sim.State.Now < until)
        {
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Held = false;
            DateTime before = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(Math.Min(20, (until - sim.State.Now).TotalMinutes)));
            if (sim.State.Now == before)
                break;
        }
    }

    // Hold the Gap's opening: the Moskva Group (both Moskvas) isn't joined to the Black Sea Landing Group; it covers it as its own group,
    // tracked at the outbreak as the landing is, and sails with it once the landing sails (Missions.Follow), within the battle AI's support.
    public static void HoldTheGapMoskvaGroupCoversTheOpeningLanding()
    {
        CampaignSim sim = Sim("atlantic_1972_hold_the_gap", 1972);
        CampaignState state = sim.State;
        TaskForce landing = state.TaskForces.Single(t => t.Name == "Black Sea Landing Group"), moskva = state.TaskForces.SingleOrDefault(t => t.Name == "Moskva Group");
        Assert.True(moskva != null && moskva.Ships.Count(s => s.UnitIni == "wp_pkr_moskva") == 2 && moskva.Ships.Count == 5, $"the Moskva Group as written ({Show(moskva)})");
        Assert.True(!landing.Ships.Any(s => Capital(sim, s)), $"no capital ship inside the landing ({Show(landing)})");
        SideAiState red = sim.AI.Memory("red");
        Assert.True(red.TaskOf(moskva.Id) is CoverLandingTask cover && cover.LandingId == landing.Id, "it covers the landing");
        Assert.True(state.IntelOf(state.PlayerSideId).Contacts.TryGetValue(moskva.Id, out Contact contact) && contact.Identified, "tracked at the outbreak with it");
        // (The Kresta I Group, no capital ship, joins its landing as written.)
        Assert.True(!state.TaskForces.Any(t => t.Name == "Kresta I Group"), "the Kresta I Group joined the Northern Fleet's landing");
        // Sailing: the landing goes now; the Moskva Group with it, a few hours on.
        ((InvasionTask)red.TaskOf(landing.Id)).NotBefore = state.Now;
        red.NextPlan = red.NextReact = DateTime.MaxValue;
        Run(sim, 4 * 60);
        Assert.True(state.TaskForces.Contains(landing) && landing.AtSea && red.TaskOf(landing.Id) is InvasionTask, "(the landing under way)");
        double apart = GeoPoint.DistanceNm(landing.Position, moskva.Position);
        Assert.True(red.TaskOf(moskva.Id) is CoverLandingTask && moskva.Mission?.Kind == MissionKind.Follow && moskva.Mission.TargetId == landing.Id && apart <= 25,
            $"the Moskva Group follows it ({apart:0} nm off, {moskva.Mission?.Kind})");
        Assert.True(moskva.Ships.Count == 5 && !landing.Ships.Any(s => Capital(sim, s)), "each keeps its ships");
    }

    // A landing the AI mounts (Commander.Invade) in Hold the Gap: from Sevastopol with only the Moskva Group there, its escort short of what
    // the defence calls for, it sails with no capital ship inside it and the Moskva Group, whole, covers it.
    // ((Rework P1) Blind, F7's override (CampaignState.EnemyBlind): knowing every group of ours, red's plan calls the Moskva Group in to
    // Kaliningrad instead; the landing's cover by the doctrine is what is tested here.)
    public static void HoldTheGapLandingSailsCoveredByTheMoskvaGroup()
    {
        CampaignSim sim = Sim("atlantic_1972_hold_the_gap", 1972, gameMaster: false);
        sim.State.EnemyBlind = true;
        TaskForce landing = sim.State.TaskForces.Single(t => t.Name == "Black Sea Landing Group"), moskva = sim.State.TaskForces.Single(t => t.Name == "Moskva Group");
        Berth(sim, landing, "sevastopol");
        Berth(sim, moskva, "sevastopol");
        // (Sevastopol is a southern depot: its guard stays, the strongest group there but patrol craft first, GuardDepots. A guard
        // never covers a landing: two Osas guard it here.)
        TaskForce boats = InPort(sim, "Test Guard Boats", "sevastopol", "wp_ptg_osa2", "wp_ptg_osa2");
        SideAiState red = Quiet(sim, "sevastopol", landing, moskva, boats);
        List<int> ships = moskva.Ships.Select(s => s.Id).ToList();
        Plan(sim, invade: true);
        Assert.True(red.TaskOf(landing.Id) is InvasionTask, $"a landing mounted ({Show(landing)})");
        Assert.True(!landing.Ships.Any(s => Capital(sim, s)), $"no capital ship inside it ({Show(landing)})");
        Assert.True(sim.State.TaskForces.Contains(moskva) && moskva.Ships.Select(s => s.Id).SequenceEqual(ships) && moskva.Name == "Moskva Group",
            $"the Moskva Group kept whole ({Show(moskva)})");
        Assert.True(red.TaskOf(moskva.Id) is CoverLandingTask cover && cover.LandingId == landing.Id,
            $"it covers the landing ({red.TaskOf(moskva.Id)?.Describe(sim.State) ?? "no task"}; {(moskva.AtSea ? "at sea" : moskva.PortId)})");
        Run(sim, 3 * 60);
        Assert.True(landing.AtSea && moskva.AtSea && moskva.Mission?.Kind == MissionKind.Follow && GeoPoint.DistanceNm(landing.Position, moskva.Position) <= 25,
            $"they sail together ({GeoPoint.DistanceNm(landing.Position, moskva.Position):0} nm)");
    }

    // East Asia: a landing from Cam Ranh takes its escorts from a surface action group there, never the Novorossiysk Group's Kiev nor any
    // of her group: the Kiev group keeps its ships (covering the landing if the escort is short, else in port as it was).
    public static void EastAsiaKievGroupKeepsItsShipsWhenALandingSails()
    {
        CampaignSim sim = Sim("east_asia_1985", 1985, gameMaster: false);
        TaskForce kiev = sim.State.TaskForces.Single(t => t.SideId == "red" && t.Ships.Any(s => s.UnitIni == "wp_takr_kiev") && t.PortId == "cam_ranh");
        Berth(sim, kiev, "cam_ranh");
        TaskForce landing = InPort(sim, "Test Landing Group", "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        TaskForce sag = InPort(sim, "Test Destroyer Group", "cam_ranh", "wp_bpk_udaloy", "wp_bpk_kara", "wp_skr_krivak2");
        // (Cam Ranh's guard: two Stenkas, as Sevastopol's above.)
        TaskForce boats = InPort(sim, "Test Guard Boats", "cam_ranh", "wp_pt_stenka", "wp_pt_stenka");
        SideAiState red = Quiet(sim, "cam_ranh", kiev, landing, sag, boats);
        List<int> ships = kiev.Ships.Select(s => s.Id).ToList();
        Plan(sim, invade: true);
        Assert.True(red.TaskOf(landing.Id) is InvasionTask, $"a landing mounted ({Show(landing)})");
        int escorts = landing.Ships.Count(s => Commander.RoleOf(sim.State, sim.Catalog, s) != Commander.ShipRole.Landing);
        Assert.True(escorts == 3 && !landing.Ships.Any(s => Capital(sim, s)), $"its escorts the destroyers, no capital ship ({Show(landing)})");
        Assert.True(sim.State.TaskForces.Contains(kiev) && kiev.Ships.Select(s => s.Id).SequenceEqual(ships), $"the Kiev group keeps its ships ({Show(kiev)})");
        Assert.True(red.TaskOf(kiev.Id) is CoverLandingTask cover && cover.LandingId == landing.Id, "short of the escort wanted (3 of at least 5): the Kiev group covers it");
    }

    // A covering group is released once the landing is over (the port taken): its Follow ended, its ships as they were, free for the next
    // plan; a landing back in port releases its cover too.
    public static void ACoveringGroupIsReleasedAfterTheLanding()
    {
        foreach (bool taken in new[] { true, false })
        {
            CampaignSim sim = Sim("atlantic_1972_hold_the_gap", 1972);
            TaskForce landing = sim.State.TaskForces.Single(t => t.Name == "Black Sea Landing Group"), moskva = sim.State.TaskForces.Single(t => t.Name == "Moskva Group");
            SideAiState red = sim.AI.Memory("red");
            InvasionTask invasion = (InvasionTask)red.TaskOf(landing.Id);
            invasion.NotBefore = sim.State.Now;
            red.NextPlan = red.NextReact = DateTime.MaxValue;
            Run(sim, 60);
            Assert.True(red.TaskOf(moskva.Id) is CoverLandingTask && moskva.Mission?.Kind == MissionKind.Follow, "(covering, following)");
            if (taken)
                invasion.Landed = true;
            else
            {
                // (Back in port: the landing's task over there, as when it regrouped and berthed.)
                red.Tasks.Remove(invasion);
                Berth(sim, landing, "sevastopol");
            }
            Run(sim, 1);
            Assert.True(!(red.TaskOf(moskva.Id) is CoverLandingTask) && moskva.Mission?.Kind != MissionKind.Follow && moskva.Ships.Count == 5,
                $"{(taken ? "the port taken" : "the landing in port")}: released ({red.TaskOf(moskva.Id)?.GetType().Name ?? "no task"}, {moskva.Mission?.Kind})");
        }
    }

    // An older save: a landing group holding capital ships (0.20-B1's escort rule) keeps them at sea, and back in port lets them go as a
    // group of their own (Unescort, before any landing is mounted: they never sail inside it again), which may then cover the next landing.
    public static void AnOldSaveLandingLetsItsCapitalShipsGoInPort()
    {
        CampaignSim sim = Sim("atlantic_1972_hold_the_gap", 1972, gameMaster: false);
        TaskForce landing = sim.State.TaskForces.Single(t => t.Name == "Black Sea Landing Group"), moskva = sim.State.TaskForces.Single(t => t.Name == "Moskva Group");
        SideAiState red = sim.AI.Memory("red");
        red.Tasks.RemoveAll(t => t.MoverId == moskva.Id);
        List<int> capitals = moskva.Ships.Where(s => Capital(sim, s)).Select(s => s.Id).ToList();
        // (As 0.20-B1 joined them: the Moskva Group's ships moved into the landing, met at sea.)
        moskva.Position = landing.Position;
        Assert.True(sim.Orders.MoveShips(Enumerable.Range(0, moskva.Ships.Count).Select(i => (moskva, i)).ToList(), landing) == null, "(merged)");
        Assert.True(capitals.Count == 2 && capitals.All(id => landing.Ships.Any(s => s.Id == id)), "(the Moskvas inside the landing)");
        // At sea, under way: kept.
        Plan(sim, invade: false);
        Assert.True(capitals.All(id => landing.Ships.Any(s => s.Id == id)), "kept at sea");
        // Back in port, its task over: let go at the next plan, landing or not.
        red.Tasks.RemoveAll(t => t.MoverId == landing.Id);
        Berth(sim, landing, "sevastopol");
        Quiet(sim, "sevastopol", landing);
        Plan(sim, invade: true);
        TaskForce released = sim.State.TaskForces.FirstOrDefault(t => t.SideId == "red" && t != landing && capitals.All(id => t.Ships.Any(s => s.Id == id)));
        Assert.True(!landing.Ships.Any(s => Capital(sim, s)) && released != null, $"the Moskvas a group of their own ({Show(released)}; landing {Show(landing)})");
        Assert.True(!(red.TaskOf(landing.Id) is InvasionTask) || red.TaskOf(released.Id) is CoverLandingTask, "a landing mounted at once is covered by them, not joined");
    }
}
