using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework B1, package B "more varied AI task forces") The AI's named group templates (campaign.json
// "groupTemplates", AI/GroupTemplates, AI/CommanderGroups): the data validated for all three campaigns, every AI warship class in a
// template, kinds that no longer collapse, AAW escorts in the Soviet capital groups, seeded variation, the odd ship's rate, no repeat
// per port, names, the start re-formed with the scripted forces kept, an older save given its templates. The ships' roles and ratings
// by the game's own data for the year (RatingsTests.CatalogOf): rating-dependent results need the real weapons.
internal static class GroupTemplateTests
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

    private static int YearOf(string id) => Campaigns.First(c => c.Id == id).Year;

    private static CampaignSim Sim(string id) => new CampaignSim(StateFactory.Create(Def(id), RatingsTests.CatalogOf(YearOf(id))), Nav(id), RatingsTests.CatalogOf(YearOf(id)));

    // ((1.0.1, game master takeover, package 3, row 31) The doctrine's own tests: on a side the game master owns it only mends now
    // (Commander.Mend: GameMasterTakeoverTests.TheDoctrineOnlyMends), so the doctrine is seen where it still runs whole, the campaign with
    // "gameMaster": false (a copy of its definition, not the shared one).)
    private static readonly Dictionary<string, CampaignDefinition> Classics = new Dictionary<string, CampaignDefinition>();

    private static CampaignSim Doctrine(string id)
    {
        CampaignDefinition definition;
        lock (Classics)
        {
            if (!Classics.TryGetValue(id, out definition))
            {
                Classics[id] = definition = CampaignDefinition.Load(TestPaths.Campaign(id));
                definition.ai.gameMaster = false;
            }
        }
        return new CampaignSim(StateFactory.Create(definition, RatingsTests.CatalogOf(YearOf(id))), Nav(id), RatingsTests.CatalogOf(YearOf(id)));
    }

    private static string AiOf(CampaignState state) => state.Definition.sides.Select(s => s.id).First(s => !state.IsPlayerSide(s));

    private static string Show(IEnumerable<TaskForce> groups) =>
        string.Join("; ", groups.Select(t => $"{t.Name} [{t.TemplateId}]: {string.Join(", ", t.Ships.Select(s => s.UnitIni))}"));

    // A lone new ship in port (as the yards deliver one), named as given.
    private static TaskForce NewShip(CampaignState state, string side, string unit, string port, string name = null)
    {
        var ship = new TaskForce { Id = state.NextId(), Name = name ?? unit, SideId = side, PortId = port, Position = state.Position(state.Definition.Base(port)) };
        ship.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = unit, Fuel = 1, Name = name });
        state.TaskForces.Add(ship);
        return ship;
    }

    // A planning round (the AI reorganises in it every Commander.ReorganiseHours).
    private static void Plan(CampaignSim sim)
    {
        sim.State.PendingEngagement = null;
        sim.State.PendingMerge = null;
        sim.Held = false;
        sim.Advance(sim.State.Now.AddMinutes(20));
    }

    // --- The data ------------------------------------------------------------------------------------------------------------

    // (Validated at load) Every campaign's templates load; a broken one is refused with its fault named.
    public static void TemplatesValidateAtLoad()
    {
        foreach (var (id, _) in Campaigns)
            Assert.True(Def(id).groupTemplates.Count >= 10, $"{id}: {Def(id).groupTemplates.Count} templates");
        string text = TestPaths.CampaignForACopy("east_asia_1985");
        string dir = Path.Combine(Path.GetTempPath(), "dcm-b1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "east_asia_1985"));
        try
        {
            foreach (var (from, to, fault) in new[]
                     {
                         ("\"wp_rkr_kirov\": 1 }", "\"wp_rkr_kirovv\": 1 }", "wp_rkr_kirovv"),
                         ("\"name\": \"KPUG-{n}\"", "\"name\": \"KPUG\"", "{n}"),
                         ("\"id\": \"sov_ss\", \"side\": \"red\", \"nations\": [\"Soviet\"], \"kind\": \"submarine\"", "\"id\": \"sov_ss\", \"side\": \"red\", \"nations\": [\"Soviet\"], \"kind\": \"boats\"", "kind"),
                         ("\"id\": \"sov_ssn\",", "\"id\": \"sov_ss\",", "twice"),
                         ("\"id\": \"plan_subs\", \"side\": \"red\", \"nations\": [\"China\"]", "\"id\": \"plan_subs\", \"side\": \"red\", \"nations\": [\"US\"]", "nations"),
                     })
            {
                Assert.True(text.Contains(from), $"(the test's text \"{from}\" is in campaign.json)");
                string path = Path.Combine(dir, "east_asia_1985", "campaign.json");
                File.WriteAllText(path, text.Replace(from, to));
                string refused = null;
                try
                {
                    CampaignDefinition.Load(path);
                }
                catch (InvalidDataException e)
                {
                    refused = e.Message;
                }
                Assert.True(refused != null && refused.Contains(fault), $"{to}: refused naming \"{fault}\" ({refused ?? "loaded"})");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // (Every warship class of an AI side belongs to at least one template) Every class the side has (its
    // catalogue and its forces), capital ships, escorts, patrol craft and submarines, in a slot of one of its templates and able to
    // lead one (a core); a capital template's core capital ships; an "aaw" slot's classes AAW escorts (AAW 5 or more).
    // Both sides of the 1985 campaigns (either is the AI's somewhere), Atlantic 1972's red.
    public static void EveryWarshipClassHasATemplate()
    {
        foreach (var (id, year) in Campaigns)
        {
            CampaignDefinition definition = Def(id);
            IUnitCatalog catalog = RatingsTests.CatalogOf(year);
            var state = new CampaignState { Definition = definition };
            foreach (string side in definition.groupTemplates.Select(t => t.side).Distinct())
            {
                List<GroupTemplateDefinition> templates = definition.groupTemplates.Where(t => t.side == side).ToList();
                var classes = definition.catalogue.Where(e => e.side == side && !e.aircraft && !e.ground).Select(e => e.unit)
                    .Concat(definition.forces.Where(f => f.side == side && f.type == ForceType.Surface).SelectMany(f => f.units.Select(u => ForceDefinition.ParseUnit(u).Unit)))
                    .Distinct().Where(u => Commander.RoleOf(state, catalog, u) is Commander.ShipRole.Capital or Commander.ShipRole.Escort or Commander.ShipRole.PatrolCraft or Commander.ShipRole.Submarine)
                    .ToList();
                List<string> stranded = classes.Where(u => !templates.Any(t => t.slots.Any(s => s.classes.ContainsKey(u)))).ToList();
                List<string> leaderless = classes.Where(u => !templates.Any(t => t.slots[0].classes.ContainsKey(u))).ToList();
                Assert.True(stranded.Count == 0 && leaderless.Count == 0, $"{id} {side}: in no template {string.Join(", ", stranded)}; leading none {string.Join(", ", leaderless)}");
                foreach (GroupTemplateDefinition template in templates)
                {
                    Assert.True(template.kind != "capital" || template.slots[0].classes.Keys.All(u => Commander.RoleOf(state, catalog, u) == Commander.ShipRole.Capital),
                        $"{id} {template.id}: a capital template led by capital ships");
                    foreach (string unit in template.slots.Where(s => s.role == "aaw").SelectMany(s => s.classes.Keys))
                        Assert.True(GroupTemplates.AawEscort(state, catalog, new Hull { UnitIni = unit }),
                            $"{id} {template.id}: {unit} an AAW escort ({UnitRatings.Built(catalog, new Hull { UnitIni = unit })})");
                    Assert.True(template.kind != "submarine" || template.slots.SelectMany(s => s.classes.Keys).All(u => Commander.RoleOf(state, catalog, u) == Commander.ShipRole.Submarine),
                        $"{id} {template.id}: submarines only");
                }
            }
        }
    }

    // An AAW escort: AAW 5 or more as built, even when it isn't its best rating (Sovremenny 5/6/4, Slava 6/9/5, Kara
    // 5/4/6); an Udaloy (4/3/7) isn't one; a capital ship never (an escort's place).
    public static void AawEscortsByRating()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var state = new CampaignState { Definition = Def("east_asia_1985") };
        foreach (string unit in new[] { "wp_em_sovremenny", "wp_rkr_slava", "wp_bpk_kara" })
            Assert.True(GroupTemplates.AawEscort(state, catalog, new Hull { UnitIni = unit }), $"{unit}: AAW escort {UnitRatings.Built(catalog, new Hull { UnitIni = unit })}");
        foreach (string unit in new[] { "wp_bpk_udaloy", "wp_skr_krivak1", "wp_rkr_kirov" })
            Assert.True(!GroupTemplates.AawEscort(state, catalog, new Hull { UnitIni = unit }), $"{unit}: no AAW escort {UnitRatings.Built(catalog, new Hull { UnitIni = unit })}");
    }

    // --- Kinds ---------------------------------------------------------------------------------------------------------------

    // (KindOf/derived kind no longer collapses groups) The AI's groups take their templates' kinds: East Asia's
    // red has surface action, ASW and patrol groups (its escorts were almost all "ASW" before), Red Tide's blue a surface action group
    // (it had none) and, given a battleship and her escorts at Pearl Harbor, a battleship group, a capital one, named after her.
    public static void KindsNoLongerCollapse()
    {
        CampaignSim east = Doctrine("east_asia_1985");
        Plan(east);
        var kinds = east.State.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null).GroupBy(t => Commander.KindOf(east.State, east.Catalog, t)).ToDictionary(g => g.Key, g => g.Count());
        Assert.True(kinds.GetValueOrDefault(Commander.GroupKind.SurfaceAction) >= 4 && kinds.GetValueOrDefault(Commander.GroupKind.Asw) >= 3 && kinds.GetValueOrDefault(Commander.GroupKind.Patrol) >= 6,
            $"East Asia red: {string.Join(", ", kinds.Select(k => $"{k.Key} {k.Value}"))}");

        CampaignSim red = Doctrine("pacific_1985_red_tide");
        CampaignState state = red.State;
        Assert.True(state.TaskForces.Any(t => t.SideId == "blue" && Commander.KindOf(state, red.Catalog, t) == Commander.GroupKind.SurfaceAction),
            $"Red Tide blue: a surface action group ({Show(state.TaskForces.Where(t => t.SideId == "blue"))})");
        NewShip(state, "blue", "usn_bb_iowa", "pearl_harbor", "Iowa BB-61");
        foreach (string unit in new[] { "usn_cg_ticonderoga", "usn_dd_spruance", "usn_dd_spruance_abl" })
            NewShip(state, "blue", unit, "pearl_harbor");
        Plan(red);
        TaskForce iowa = state.TaskForces.First(t => t.Ships.Any(s => s.UnitIni == "usn_bb_iowa"));
        Assert.True(iowa.TemplateId == "us_bb" && Commander.KindOf(state, red.Catalog, iowa) == Commander.GroupKind.Capital && iowa.Name == "Iowa Battle Group"
                    && iowa.Ships.Count >= 3 && iowa.Ships.Any(s => s.UnitIni == "usn_cg_ticonderoga"),
            $"the battleship group: {Show(new[] { iowa })}");
    }

    // The Soviet capital groups have their AAW escort: East Asia's Novorossiysk Group at the start, and a Kirov group
    // formed at Magadan from new ships (a Sovremenny for it, AAW 5, not its best rating).
    public static void SovietCapitalGroupsHaveAawEscorts()
    {
        CampaignSim sim = Doctrine("east_asia_1985");
        CampaignState state = sim.State;
        TaskForce novorossiysk = state.TaskForces.Single(t => t.Name == "Novorossiysk Group");
        Assert.True(novorossiysk.TemplateId == "sov_kiev" && novorossiysk.Ships.Any(s => GroupTemplates.AawEscort(state, sim.Catalog, s)), $"{Show(new[] { novorossiysk })}");
        NewShip(state, "red", "wp_rkr_kirov", "magadan", "Frunze");
        foreach (string unit in new[] { "wp_bpk_udaloy", "wp_skr_krivak2", "wp_skr_krivak1", "wp_em_sovremenny", "wp_ptg_osa2" })
            NewShip(state, "red", unit, "magadan");
        Plan(sim);
        TaskForce kirov = state.TaskForces.First(t => t.Ships.Any(s => s.UnitIni == "wp_rkr_kirov"));
        Assert.True(kirov.TemplateId == "sov_kirov" && kirov.Name == "Frunze Group" && kirov.Ships.Any(s => s.UnitIni == "wp_em_sovremenny")
                    && kirov.Ships.Count >= 4 && !kirov.Ships.Any(s => s.UnitIni == "wp_ptg_osa2"),
            $"{Show(state.TaskForces.Where(t => t.PortId == "magadan"))}");
    }

    // --- Variation -----------------------------------------------------------------------------------------------------------

    private static List<Hull> Pool(params (string Unit, int Count)[] ships)
    {
        var pool = new List<Hull>();
        int id = 1;
        foreach (var (unit, count) in ships)
            for (int i = 0; i < count; i++)
                pool.Add(new Hull { Id = id++, UnitIni = unit, Name = $"{unit} {i + 1}" });
        return pool;
    }

    // Seeded variation: the same draw forms the same groups; draws differ in size, each within its template's range, and in
    // the classes picked (weighted, not always the first to hand).
    public static void VariationIsSeeded()
    {
        CampaignState state = Sim("east_asia_1985").State;
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        List<Hull> pool = Pool(("wp_bpk_udaloy", 6), ("wp_bpk_kresta2", 4), ("wp_skr_krivak2", 8), ("wp_skr_krivak1", 8), ("wp_mpk_grisha3", 6));
        string Formed(int seed)
        {
            string last = null;
            return string.Join(" | ", GroupTemplates.Form(state, catalog, "red", pool, new Random(seed), ref last, false)
                .Select(f => $"{f.Template.id}:{string.Join(",", f.Ships.Select(s => s.Id))}"));
        }
        Assert.True(Formed(7) == Formed(7), "the same seed: the same groups");
        var sizes = new HashSet<int>();
        var escorts = new HashSet<string>();
        for (int seed = 0; seed < 40; seed++)
        {
            string last = null;
            foreach (GroupTemplates.Formation f in GroupTemplates.Form(state, catalog, "red", pool, new Random(seed), ref last, false))
            {
                sizes.Add(f.Size);
                Assert.True(f.Size >= f.Template.Least && f.Size <= f.Template.Most && f.Ships.Count <= f.Template.Most, $"{f.Template.id}: size {f.Size}, {f.Ships.Count} ships");
                if (f.Template.id == "sov_kpug")
                    escorts.Add(string.Join(",", f.Ships.Skip(1).Select(s => s.UnitIni).OrderBy(u => u)));
            }
        }
        Assert.True(sizes.Count >= 3 && escorts.Count >= 5, $"sizes {string.Join(",", sizes)}; KPUG escorts {escorts.Count}: {string.Join(" / ", escorts.Take(8))}");
        // (A new draw each game) The whole start: a game's own seed (StartOptions.GroupSeed, drawn at random by the game's start, saved)
        // forms the same groups again (and a save carries it); two games' seeds form different ones; none given (a test, an older save): the
        // campaign's seed.
        CampaignState Game(int seed) => StateFactory.Create(Def("atlantic_1972_hold_the_gap"), RatingsTests.CatalogOf(1972), new StartOptions { GroupSeed = seed });
        string Start(CampaignState s) => string.Join(";", s.TaskForces.Select(t => $"{t.Name}:{string.Join(",", t.Ships.Select(x => x.Name))}"));
        Assert.True(Start(Game(11)) == Start(Game(11)) && Start(Game(0)) == Start(Game(0)), "one game's draws: the same twice");
        Assert.True(Start(Game(11)) != Start(Game(12)) && Start(Game(11)) != Start(Game(0)), "two games: different groups");
        CampaignState game = Game(11);
        var header = new CampaignSave.Header { CampaignId = game.Definition.Id, CampaignName = game.Definition.name, Name = "Seed" };
        Assert.True(CampaignSave.Read(CampaignSave.Write(game, header), game.Definition, out _, out _).GroupSeed == 11, "the game's seed saved");
    }

    // (About 1 in 5 groups gets ONE odd ship) Over many formations about a fifth are drawn an odd ship, and those
    // given one (escorts of other classes to hand) carry exactly one ship of no slot of theirs: an escort, or a tanker with a big group.
    public static void AboutOneGroupInFiveHasAnOddShip()
    {
        CampaignState state = Sim("pacific_1985_red_tide").State;
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        List<Hull> pool = Pool(("usn_dd_spruance", 4), ("usn_ff_knox_84", 8), ("jmsdf_dd_hatsuyuki", 4), ("ran_ffg_adelaide_shorthull", 3), ("usn_ao_t2", 2));
        int formations = 0, drawn = 0, carried = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            string last = null;
            foreach (GroupTemplates.Formation f in GroupTemplates.Form(state, catalog, "blue", pool, new Random(seed), ref last, false))
            {
                formations++;
                drawn += f.Drawn ? 1 : 0;
                int[] slots = GroupTemplates.Match(state, catalog, f.Template, f.Ships);
                int odd = slots.Count(s => s < 0);
                Assert.True(odd <= 1 && (odd == 0 || f.Odd), $"{f.Template.id}: {odd} odd ships ({string.Join(",", f.Ships.Select(s => s.UnitIni))})");
                if (odd == 1)
                {
                    carried++;
                    Hull ship = f.Ships[Array.IndexOf(slots, -1)];
                    Assert.True(GroupTemplates.OddEligible(state, catalog, f.Template, ship), $"{f.Template.id}: odd {ship.UnitIni}");
                }
            }
        }
        double share = (double)drawn / formations;
        Assert.True(share >= 0.15 && share <= 0.25 && carried >= drawn / 3, $"{drawn} of {formations} drawn an odd ship ({share:P0}), {carried} carry one");
    }

    // No repeat per port: a port forming a new group avoids the template of the last formed there when its ships allow
    // another. Jiangdongs and Jianghus make a Luda group or a frigate division (a Jiangdong leads either): groups led by Jiangdongs one
    // after the other alternate; the Kidd leads a surface action group or a DESRON: at Guam, after a surface action group, a DESRON; at
    // Darwin, after a DESRON, a surface action group; and the AI remembers each port's last (SideAiState.LastTemplate).
    public static void NoRepeatInAPort()
    {
        CampaignSim east = Doctrine("east_asia_1985");
        IUnitCatalog catalog = east.Catalog;
        List<Hull> pool = Pool(("plan_ffg_jiangdong", 4), ("plan_ff_jianghu1", 8));
        for (int seed = 0; seed < 20; seed++)
        {
            string last = "plan_luda";
            List<GroupTemplates.Formation> formed = GroupTemplates.Form(east.State, catalog, "red", pool, new Random(seed), ref last, false);
            string said = string.Join(", ", formed.Select(f => $"{f.Template.id} led by {f.Ships[0].UnitIni}"));
            Assert.True(formed.Count >= 2 && formed[0].Template.id == "plan_frigates" && last == formed[formed.Count - 1].Template.id, $"after a Luda group, a frigate division: {said}");
            for (int i = 1; i < formed.Count; i++)
                if (formed[i].Ships[0].UnitIni == "plan_ffg_jiangdong")
                    Assert.True(formed[i].Template.id != formed[i - 1].Template.id, $"in turn: {said}");
        }
        CampaignSim red = Doctrine("pacific_1985_red_tide");
        CampaignState state = red.State;
        SideAiState blue = red.AI.Memory("blue");
        var kidds = new Dictionary<string, int>();
        foreach (var (port, last) in new[] { ("guam", "us_sag"), ("darwin", "us_asw") })
        {
            blue.LastTemplate[port] = last;
            kidds[port] = NewShip(state, "blue", "usn_ddg_kidd", port).Ships[0].Id;
            foreach (string unit in new[] { "usn_ff_knox_84", "usn_ff_knox_84" })
                NewShip(state, "blue", unit, port);
        }
        Plan(red);
        foreach (var (port, wanted) in new[] { ("guam", "us_asw"), ("darwin", "us_sag") })
        {
            TaskForce kidd = state.TaskForces.First(t => t.Ships.Any(s => s.Id == kidds[port]));
            Assert.True(kidd.TemplateId == wanted && kidd.Ships.Count == 3 && blue.LastTemplate[port] == wanted, $"{port}: {Show(new[] { kidd })}, last {blue.LastTemplate[port]}");
        }
    }

    // --- Names ---------------------------------------------------------------------------------------------------------------

    // The groups the AI forms are named after their leader in the template's style, else by the template with a number:
    // never a unit id, never a class's name ("Prj.205 «Moskit» 18 Group"). The three campaigns' starts, and East Asia a day in.
    public static void NamesAreNeverUnitIds()
    {
        foreach (var (id, year) in Campaigns)
        {
            CampaignSim sim = Sim(id);
            if (id == "east_asia_1985")
                for (int i = 0; i < 72; i++)
                    Plan(sim);
            CampaignState state = sim.State;
            string ai = AiOf(state);
            var units = new HashSet<string>(state.Definition.catalogue.Select(e => e.unit).Concat(state.Definition.forces.SelectMany(f => f.units.Select(u => ForceDefinition.ParseUnit(u).Unit))));
            List<string> classNames = units.Select(u => sim.Catalog.DisplayName(u)).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            foreach (TaskForce group in state.TaskForces.Where(t => t.SideId == ai && t.Convoy == null && t.Ships.Count > 1 && t.TemplateId != null && !state.Definition.forces.Any(f => f.name == t.Name)))
            {
                Assert.True(!units.Any(u => group.Name.Contains(u)) && !classNames.Any(n => group.Name.StartsWith(n, StringComparison.Ordinal)) && !group.Name.Contains("_"),
                    $"{id}: {group.Name} ({string.Join(", ", group.Ships.Select(s => s.UnitIni))})");
                GroupTemplateDefinition template = GroupTemplates.ById(state, group.TemplateId);
                Hull leader = group.Ships[0];
                bool byLeader = template.leader != null && GroupTemplates.OwnName(sim.Catalog, leader) && group.Name == template.leader.Replace("{leader}", Hull.ShortName(leader.Name));
                bool numbered = System.Text.RegularExpressions.Regex.IsMatch(group.Name, "^" + System.Text.RegularExpressions.Regex.Escape(template.name).Replace("\\{n}", "\\d+") + "$");
                Assert.True(byLeader || numbered, $"{id}: {group.Name}, of {template.id} ({template.leader} / {template.name}), led by {leader.Name}");
            }
        }
    }

    // (A lone Yamagumo once sailed on as "Escort Flotilla 4") A group left with one ship is named after her, its template's
    // number free again: Red Tide's TG 70.1 at Pearl Harbor stripped to its leader.
    public static void ALoneShipLosesHerGroupsName()
    {
        CampaignSim sim = Doctrine("pacific_1985_red_tide");
        CampaignState state = sim.State;
        TaskForce tg = state.TaskForces.Single(t => t.Name == "TG 70.1");
        Hull leader = tg.Ships[0];
        foreach (Hull ship in tg.Ships.Skip(1).ToList())
        {
            tg.Ships.Remove(ship);
            var alone = new TaskForce { Id = state.NextId(), Name = ship.Name, SideId = "blue", PortId = "guam", Position = state.Position(state.Definition.Base("guam")) };
            alone.Ships.Add(ship);
            state.TaskForces.Add(alone);
        }
        Plan(sim);
        Assert.True(tg.Ships.Count == 1 && tg.Name == leader.Name, $"{tg.Name} ({leader.Name})");
        Assert.True(GroupTemplates.Name(state, sim.Catalog, GroupTemplates.ById(state, "us_sag"), "blue", null) == "TG 70.1" || state.TaskForces.Any(t => t != tg && t.Name == "TG 70.1"),
            "its number free again");
    }

    // --- The start -----------------------------------------------------------------------------------------------------------

    // Every AI starting group is re-formed by template, but the forces the campaign scripts by name, which keep their
    // names and ships: its standing patrols (the SSBN bastions with them), its opening landings with their escorts (sailing for their
    // targets), its landing groups. No re-formed group above its template's most: Atlantic's 16-boat Volksmarine and 21-ship Egyptian Navy
    // split, every Egyptian ship still at Alexandria in a group of hers. A re-formed group led by a starting group's leader keeps its name.
    public static void TheStartIsReformedButScriptedForcesKept()
    {
        foreach (var (id, year) in Campaigns)
        {
            CampaignSim sim = Sim(id);
            CampaignState state = sim.State;
            string ai = AiOf(state);
            CampaignDefinition definition = state.Definition;
            foreach (PatrolDefinition patrol in definition.patrols.Where(p => definition.forces.First(f => f.name == p.force).side == ai))
            {
                ForceDefinition force = definition.forces.First(f => f.name == patrol.force);
                TaskForce group = state.TaskForces.SingleOrDefault(t => t.Name == patrol.force);
                List<string> wanted = force.units.SelectMany(u => Enumerable.Repeat(ForceDefinition.ParseUnit(u).Unit, ForceDefinition.ParseUnit(u).Count)).OrderBy(u => u).ToList();
                Assert.True(group != null && group.Ships.Select(s => s.UnitIni).OrderBy(u => u).SequenceEqual(wanted), $"{id}: the standing patrol {patrol.force} as written ({Show(new[] { group })})");
            }
            foreach (InvasionDefinition invasion in definition.invasions.Where(i => definition.forces.First(f => f.name == i.landing).side == ai))
            {
                TaskForce landing = state.TaskForces.SingleOrDefault(t => t.Name == invasion.landing);
                int escorts = invasion.escort == null ? 0 : definition.forces.First(f => f.name == invasion.escort).units.Sum(u => ForceDefinition.ParseUnit(u).Count);
                // ((Rework B2) An escort holding a capital ship covers it as its own group, as written: CoverLandingTask.)
                TaskForce cover = invasion.escort == null ? null : state.TaskForces.SingleOrDefault(t => t.Name == invasion.escort);
                if (cover != null)
                    Assert.True(cover.Ships.Count == escorts && cover.Ships.Any(s => Commander.RoleOf(state, sim.Catalog, s) == Commander.ShipRole.Capital)
                                && state.AiSides[ai].TaskOf(cover.Id) is CoverLandingTask covering && covering.LandingId == landing?.Id,
                        $"{id}: {invasion.escort} covers {invasion.landing} as written");
                Assert.True(landing != null && landing.AtSea && state.AiSides[ai].TaskOf(landing.Id) is InvasionTask task && task.BaseId == invasion.target
                            && landing.Ships.Count == definition.forces.First(f => f.name == invasion.landing).units.Sum(u => ForceDefinition.ParseUnit(u).Count) + (cover == null ? escorts : 0),
                    $"{id}: the opening landing {invasion.landing} with its escort, for {invasion.target}");
            }
            foreach (ForceDefinition force in definition.forces.Where(f => f.side == ai && f.type == ForceType.Surface && f.units.Any(u => definition.ground.lift.ContainsKey(ForceDefinition.ParseUnit(u).Unit))))
                Assert.True(state.TaskForces.Any(t => t.Name == force.name), $"{id}: the landing group {force.name}");
            foreach (TaskForce group in state.TaskForces.Where(t => t.SideId == ai && t.TemplateId != null && !definition.patrols.Any(p => p.force == t.Name)))
                Assert.True(group.Ships.Count <= GroupTemplates.ById(state, group.TemplateId).Most, $"{id}: {Show(new[] { group })} above its template's most");
            // (Every AI ship still afloat and in exactly one group.)
            int ships = definition.forces.Where(f => f.side == ai && f.type == ForceType.Surface).Sum(f => f.units.Sum(u => ForceDefinition.ParseUnit(u).Count));
            Assert.True(state.TaskForces.Where(t => t.SideId == ai && t.Convoy == null).Sum(t => t.Ships.Count) == ships
                        && state.TaskForces.Where(t => t.SideId == ai).SelectMany(t => t.Ships).Select(s => s.Id).Distinct().Count() == state.TaskForces.Where(t => t.SideId == ai).Sum(t => t.Ships.Count),
                $"{id}: {ships} ships, each once");
        }
        CampaignState gap = Sim("atlantic_1972_hold_the_gap").State;
        List<TaskForce> egypt = gap.TaskForces.Where(t => t.SideId == "red" && t.Ships.Any(s => s.Nation == "Egypt")).ToList();
        Assert.True(egypt.Sum(t => t.Ships.Count(s => s.Nation == "Egypt")) == 21 && egypt.All(t => t.PortId == "alexandria" && t.Ships.Count <= 6) && egypt.Count >= 5
                    && egypt.Any(t => t.Name == "Egyptian Navy" && t.Ships[0].UnitIni == "rn_dd_z-class"),
            $"the Egyptian Navy split: {Show(egypt)}");
        Assert.True(gap.TaskForces.Where(t => t.Ships.Any(s => s.Nation == "DDR")).All(t => t.Ships.Count <= 6), "the Volksmarine split");
        CampaignState east = Sim("east_asia_1985").State;
        Assert.True(east.TaskForces.Single(t => t.Name == "Novorossiysk Group").PortId == "cam_ranh", "the Novorossiysk Group, led by the Novorossiysk still, keeps its name");
    }

    // (Old saves: the best-matching template assigned on load or first reorganise) A save of groups without templates
    // (as an older one) loads, and its next reorganising gives each AI group in port the template it matches best, its name kept.
    public static void AnOlderSaveGetsItsTemplates()
    {
        CampaignSim sim = Doctrine("east_asia_1985");
        foreach (TaskForce group in sim.State.TaskForces)
        {
            group.TemplateId = null;
            group.TemplateSize = 0;
            group.TemplateOdd = false;
        }
        sim.State.AiSides["red"].LastTemplate.Clear();
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Old" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved.Replace("\"TemplateId\": null,", "").Replace("\"TemplateSize\": 0,", "").Replace("\"TemplateOdd\": false,", ""),
                                                 sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        var names = loaded.TaskForces.ToDictionary(t => t.Id, t => t.Name);
        var again = new CampaignSim(loaded, Nav("east_asia_1985"), sim.Catalog);
        // (Those in port when it reorganised, sailed since on the plan's tasks or not: (rework B3) the mission preference may send one
        // given its template, a Luda group on an approach, where an untemplated group at sea went before.)
        HashSet<int> wasInPort = loaded.TaskForces.Where(t => !t.AtSea).Select(t => t.Id).ToHashSet();
        Plan(again);
        List<TaskForce> port = loaded.TaskForces.Where(t => t.SideId == "red" && (!t.AtSea || wasInPort.Contains(t.Id)) && t.Convoy == null && t.Ships.Count > 1
                                                            && !t.Ships.Any(s => Commander.RoleOf(loaded, sim.Catalog, s) == Commander.ShipRole.Landing)).ToList();
        Assert.True(port.Count >= 5 && port.All(t => t.TemplateId != null), $"templates given: {Show(port)}");
        Assert.True(port.Where(t => names.ContainsKey(t.Id)).All(t => t.Name == names[t.Id]), "their names kept");
    }
}
