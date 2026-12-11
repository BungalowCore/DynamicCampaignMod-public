using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework B3, package B, light mission preference: templates list their missions and the AI prefers a matching group among the
// nearest few free ones) Commander.Prefer: among the call site's first PreferAmong candidates as good as its choice (within 25 % or
// 30 nm more distance; an equal by the site's own order elsewhere), a group whose template lists the task's mission goes; none: the
// site's choice as before. A group with no template never suits. On the real campaigns (RatingsTests.CatalogOf).
internal static class MissionPreferenceTests
{
    private static readonly (string Id, int Year)[] Campaigns = { ("east_asia_1985", 1985), ("pacific_1985_red_tide", 1985), ("atlantic_1972_hold_the_gap", 1972) };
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

    private static CampaignSim Sim(string id, int year) => new CampaignSim(StateFactory.Create(Def(id), RatingsTests.CatalogOf(year)), Nav(id), RatingsTests.CatalogOf(year));

    // ((Rework P2/P3) The preference on the commander's own rules, no game master (ai.gameMaster false, a definition of its own):
    // with red's groups at sea gone its opening is settled and the game master would take over at the first plan, where only a whole ASW group
    // or a hunter goes after a boat (Commander.SubHunter) and the hunts no longer take the groups these tests count on.)
    private static readonly Dictionary<string, CampaignDefinition> Classic = new Dictionary<string, CampaignDefinition>();

    private static CampaignSim ClassicSim(string id, int year)
    {
        CampaignDefinition definition;
        lock (Classic)
        {
            if (!Classic.TryGetValue(id, out definition))
            {
                Classic[id] = definition = CampaignDefinition.Load(TestPaths.Campaign(id));
                definition.ai.gameMaster = false;
            }
        }
        return new CampaignSim(StateFactory.Create(definition, RatingsTests.CatalogOf(year)), Nav(id), RatingsTests.CatalogOf(year));
    }

    // A red group of `units` on template `template` (null: none, a legacy group), in `port`, full and of that home.
    private static TaskForce Group(CampaignSim sim, string name, string template, string port, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "red", Nation = "Soviet", SpeedKnots = 15, TemplateId = template };
        foreach (string unit in units)
            group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Fuel = 1 });
        sim.State.TaskForces.Add(group);
        group.PortId = port;
        group.Position = sim.State.Position(sim.State.Definition.Base(port));
        foreach (Hull ship in group.Ships)
        {
            Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
            ship.HomeId = port;
        }
        return group;
    }

    private static TaskForce AtSea(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        return group;
    }

    // One planning round of red's now (its tasks cleared, its next reorganising hours away), then a minute on.
    private static SideAiState Plan(CampaignSim sim)
    {
        SideAiState red = sim.AI.Memory("red");
        red.Reorganised = sim.State.Now;
        red.NextPlan = sim.State.Now;
        sim.State.PendingEngagement = null;
        sim.State.PendingMerge = null;
        sim.Held = false;
        sim.Advance(sim.State.Now.AddMinutes(1));
        red.NextPlan = red.NextReact = DateTime.MaxValue;
        return red;
    }

    private static string Tasks(CampaignSim sim, SideAiState ai) => string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)));

    // Every template lists two missions or more, all known tags, and the obvious ones: ASW groups "asw", submarines "raid" or "asw",
    // coastal craft "coastal", surface action groups "strike" or "escort".
    public static void TemplatesListSensibleMissions()
    {
        foreach (var (id, _) in Campaigns)
            foreach (GroupTemplateDefinition t in Def(id).groupTemplates)
            {
                Assert.True(t.missions.Count >= 2 && t.missions.All(GroupTemplateDefinition.MissionTags.Contains), $"{id} {t.id}: [{string.Join(", ", t.missions)}]");
                Assert.True(t.kind != "asw" || t.missions.Contains("asw"), $"{id} {t.id}: an ASW group lists asw");
                Assert.True(t.kind != "submarine" || t.missions.Contains("raid") || t.missions.Contains("asw"), $"{id} {t.id}: boats raid or hunt");
                Assert.True(!t.coastal || t.missions.Contains("coastal"), $"{id} {t.id}: coastal craft list coastal");
                Assert.True(t.kind != "surfaceAction" || t.missions.Contains("strike") || t.missions.Contains("escort"), $"{id} {t.id}: a surface action group strikes or escorts");
            }
    }

    // Suits: an AI group's kept template's missions; never a group without a template, nor the player's.
    public static void OnlyTemplatedAiGroupsSuit()
    {
        CampaignSim sim = Sim("east_asia_1985", 1985);
        TaskForce kpug = Group(sim, "KPUG", "sov_kpug", "petropavlovsk", "wp_bpk_udaloy", "wp_skr_krivak2");
        TaskForce strike = Group(sim, "Strike", "sov_strike", "petropavlovsk", "wp_rkr_slava", "wp_skr_krivak2");
        TaskForce legacy = Group(sim, "Legacy", null, "petropavlovsk", "wp_bpk_udaloy", "wp_skr_krivak2");
        Assert.True(Commander.Suits(sim.State, sim.Catalog, kpug, Commander.HuntMissions), "a KPUG suits a hunt");
        Assert.True(!Commander.Suits(sim.State, sim.Catalog, strike, Commander.HuntMissions) && Commander.Suits(sim.State, sim.Catalog, strike, Commander.BlockadeMissions),
            "a strike group suits a blockade, not a hunt");
        Assert.True(!Commander.Suits(sim.State, sim.Catalog, legacy, Commander.HuntMissions), "a group with no template never suits");
        TaskForce blue = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null);
        blue.TemplateId = "us_asw";
        Assert.True(!Commander.Suits(sim.State, sim.Catalog, blue, Commander.HuntMissions), "the player's group never suits (blue plays East Asia)");
    }

    // The window, on Prefer itself: a suiting group 20 % further goes; 40 % further (past 25 % and 30 nm) not; near the target the 30 nm
    // floor lets one 6 times further go; a fourth candidate is out of reach; none suiting: the site's choice; a site's own equal (`like`)
    // narrows it.
    public static void TheWindow()
    {
        TaskForce A = new TaskForce { Id = 1 }, B = new TaskForce { Id = 2 }, C = new TaskForce { Id = 3 }, D = new TaskForce { Id = 4 };
        TaskForce Pick(Dictionary<TaskForce, double> nm, params TaskForce[] suit) =>
            Commander.Prefer(nm.OrderBy(x => x.Value).Select(x => x.Key), t => suit.Contains(t), Commander.Near(t => nm[t]));
        Assert.True(Pick(new() { [A] = 100, [B] = 120 }, B) == B, "20 % further: the suiting one");
        Assert.True(Pick(new() { [A] = 100, [B] = 140 }, B) == A, "40 % and 40 nm further: the nearest");
        Assert.True(Pick(new() { [A] = 5, [B] = 30 }, B) == B, "within 30 nm of a near target: the suiting one");
        Assert.True(Pick(new() { [A] = 5, [B] = 40 }, B) == A, "36 nm further: the nearest");
        Assert.True(Pick(new() { [A] = 100, [B] = 101, [C] = 102, [D] = 103 }, D) == A, "the fourth nearest is out of the few");
        Assert.True(Pick(new() { [A] = 100, [B] = 101, [C] = 102, [D] = 103 }, C, D) == C, "the third is in");
        Assert.True(Pick(new() { [A] = 100, [B] = 110 }) == A, "none suits: the nearest");
        Assert.True(Commander.Prefer(new TaskForce[0], t => true, (h, t) => true) == null, "no candidate: none");
        Assert.True(Commander.Prefer(new[] { A, B }, t => t == B, (h, t) => false) == A, "not the site's equal: its choice");
        // PreferOrder: none suiting keeps the order; else each is the preferred of what is left.
        var order = new[] { A, B, C, D };
        Assert.True(Commander.PreferOrder(order, t => false, (h, t) => true).SequenceEqual(order), "none suits: the order kept");
        Assert.True(Commander.PreferOrder(order, t => t == C || t == D, (h, t) => true).SequenceEqual(new[] { C, D, A, B }), "the suiting first, each among the next few");
        Assert.True(Commander.PreferOrder(order, t => t == D, (h, t) => true).SequenceEqual(new[] { A, D, B, C }), "the fourth only once it is among the next three");
    }

    // A lead on a submarine (HuntLeads, distance order): a KPUG ("hunt", "asw") 20 nm further than a strike group goes; 100 nm further,
    // out of the window, the strike group (nearest) still goes; two strike groups, or the KPUG without a template: the nearest as before.
    // ((Rework P1) Blind, F7's override (CampaignState.EnemyBlind): knowing, red's plan makes a lead of every boat of ours at its true place
    // (LearnSubmarines), so the test's own lead would not be the one hunted.)
    public static void AHuntPrefersAnAswGroupInTheWindow()
    {
        string Hunter(string farTemplate, string nearTemplate, double farNm, bool gameMaster = false)
        {
            CampaignSim sim = gameMaster ? Sim("east_asia_1985", 1985) : ClassicSim("east_asia_1985", 1985);
            CampaignState state = sim.State;
            state.EnemyBlind = true;
            // (Red's groups at sea gone, those in port kept: its depots' guards; the lead out in the Philippine Sea, far from its ports.)
            state.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t.Convoy == null);
            SideAiState red = sim.AI.Memory("red");
            red.Tasks.Clear();
            red.SubLeads.Clear();
            var lead = new GeoPoint(12, 135);
            TaskForce near = AtSea(sim, Group(sim, "Near", nearTemplate, "cam_ranh", "wp_rkr_slava", "wp_skr_krivak2"), GeoPoint.Offset(lead, 270, 100));
            // (A strike group holding its core, a Slava: one of Udaloys would match a KPUG best, GroupTemplates.TemplateOf.)
            TaskForce far = AtSea(sim, Group(sim, "Far", farTemplate, "cam_ranh", farTemplate == "sov_strike" ? "wp_rkr_slava" : "wp_bpk_udaloy", "wp_skr_krivak2"),
                GeoPoint.Offset(lead, 300, farNm));
            TaskForce boat = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
            red.SubLeads.Add(new SubLead { MoverId = boat.Id, At = lead, RadiusNm = 30, Learnt = state.Now, Source = "test" });
            Plan(sim);
            LaneTask hunt = red.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.Hunt && l.Lane == LaneTask.Hunt + ":" + boat.Id);
            Assert.True(hunt != null, "a search for the lead: " + Tasks(sim, red));
            return hunt.MoverId == near.Id ? "near" : hunt.MoverId == far.Id ? "far" : "other";
        }
        Assert.True(Hunter("sov_kpug", "sov_strike", 120) == "far", "the KPUG 20 nm further hunts");
        Assert.True(Hunter("sov_kpug", "sov_strike", 200) == "near", "the KPUG 100 nm further: the nearest hunts");
        Assert.True(Hunter("sov_strike", "sov_strike", 120) == "near", "no group suits: the nearest");
        Assert.True(Hunter(null, "sov_strike", 120) == "near", "a KPUG without a template: the nearest");
        // ((Rework P2/P3) Under the game master a strike group is no answer to a boat: the KPUG goes, out of the window.)
        Assert.True(Hunter("sov_kpug", "sov_strike", 200, gameMaster: true) == "far", "the game master's: the KPUG 100 nm further, never the strike group");
    }

    // The approaches to a port it took (Approaches: patrol craft first, then the nearest): of two groups in the same port, the same
    // distance, the KPUG ("patrol") goes before the strike group ahead of it in the fleet's order; two strike groups: the first as before.
    public static void AnApproachPrefersAPatrolGroupAmongEquals()
    {
        string Taker(string second)
        {
            CampaignSim sim = ClassicSim("east_asia_1985", 1985);
            CampaignState state = sim.State;
            // ((Rework P1) Blind, F7's override (CampaignState.EnemyBlind): knowing every group of ours, red's plan sends its groups at White
            // Beach elsewhere first; the preference itself is what is tested here.)
            state.EnemyBlind = true;
            // (White Beach, taken from the Americans at the start: its approaches held by the nearest; red's groups at sea and there gone,
            // the rest in their ports, so there are approaches enough for every port it took.)
            state.TaskForces.RemoveAll(t => t.SideId == "red" && t.Convoy == null && (t.AtSea || t.PortId == "white_beach"));
            SideAiState red = sim.AI.Memory("red");
            red.Tasks.Clear();
            TaskForce first = Group(sim, "First", "sov_strike", "white_beach", "wp_rkr_slava", "wp_skr_krivak2");
            TaskForce next = Group(sim, "Next", second, "white_beach", second == "sov_strike" ? "wp_rkr_slava" : "wp_bpk_udaloy", "wp_skr_krivak2");
            Plan(sim);
            LaneTask approach = red.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.Approach && l.Lane == LaneTask.Approach + ":white_beach");
            Assert.True(approach != null, "White Beach's approaches patrolled: " + Tasks(sim, red));
            return approach.MoverId == first.Id ? "first" : approach.MoverId == next.Id ? "next" : "other";
        }
        Assert.True(Taker("sov_kpug") == "next", "the KPUG takes the approach");
        Assert.True(Taker("sov_strike") == "first", "no group suits: the first as before");
    }

    // The tasks the AI makes are unchanged by the preference (only who takes them): East Asia, where it swaps most (escort calls), two
    // days with and without it (Commander.MissionPreference), the same seed: every kind of task as often within max(3, 25 %). (Not exact:
    // one swapped group is somewhere else afterwards, and the runs drift apart from then on as two runs of slightly different starts do;
    // a 15-day probe: with no swap, Red Tide's runs were identical.) ((Rework P3, the share)
    // Red is the game master's: a chase at one of his groups is Defend's ("intercepting a threat to our bases", "defending a depot", "...a
    // landing force") or the share's ("intercepting the enemy", Commander.SendToShare), which counts Defend's sends at the same minute as its
    // own; which of the two gets there first, and how many groups fill the share (one Minsk group or four frigate divisions), follows where
    // the drifted runs' groups are, so these are counted as one kind; the hunt of a boat stays its own.)
    public static void TheTasksMadeAreUnchanged()
    {
        Dictionary<string, int> Run(bool prefer)
        {
            CampaignSim sim = Sim("east_asia_1985", 1985);
            // ((1.0.1 package 5, items 19 and 21) With the game master from day 0, East Asia's start over the cap is trimmed in the first hours,
            // and which idle groups the trim takes follows where the two drifted runs' groups are: station tasks 8 against 12 in two days with it,
            // within the tolerance without it. The preference measured without the trim.)
            sim.State.NoShipCap = true;
            sim.State.NoFarSea = true;
            sim.AI.Commander.MissionPreference = prefer;
            sim.Open();
            var seen = new HashSet<int>();
            var counts = new Dictionary<string, int>();
            DateTime until = sim.State.Now.AddDays(2);
            while (sim.State.Now < until)
            {
                sim.State.PendingEngagement = null;
                sim.State.PendingMerge = null;
                sim.Held = false;
                DateTime before = sim.State.Now;
                sim.Advance(sim.State.Now.AddMinutes(20));
                foreach (AiTask t in sim.AI.Memory("red").Tasks.Where(t => seen.Add(t.Id)).ToList())
                {
                    string kind = t is LaneTask l ? "lane:" + l.Kind
                        : t is InterceptTask i ? (i.Why == "hunting a submarine" ? "intercept:" + i.Why : "intercept:at his groups") : t.GetType().Name;
                    counts[kind] = counts.TryGetValue(kind, out int n) ? n + 1 : 1;
                }
                if (sim.State.Now == before)
                    break;
            }
            return counts;
        }
        Dictionary<string, int> with = Run(true), without = Run(false);
        foreach (string kind in with.Keys.Union(without.Keys))
        {
            int a = with.TryGetValue(kind, out int x) ? x : 0, b = without.TryGetValue(kind, out int y) ? y : 0;
            Assert.True(Math.Abs(a - b) <= Math.Max(3, 0.25 * Math.Max(a, b)), $"{kind}: {a} with, {b} without");
        }
        Assert.True(Math.Abs(with.Values.Sum() - without.Values.Sum()) <= 0.1 * without.Values.Sum(), $"all: {with.Values.Sum()} with, {without.Values.Sum()} without");
    }
}
