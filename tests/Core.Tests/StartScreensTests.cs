using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;
using Newtonsoft.Json.Linq;

// (Rework M1d) The start and setup screens' Core: the player's own commander
// (State/PlayerCharacter, Sim/PlayerCommander) saved, an older save given a default; the Career start taken right after the state is made
// (Sim/GameStart) with one "You take command"; Theatre Commander's Admiral title without the tiers and its delegation preset; the
// starts' map (Sim/StartMap).
internal static class StartScreensTests
{
    // (A catalogue whose given aircraft are helicopters, the rest as its inner one's.)
    private sealed class WingCatalog : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        private readonly HashSet<string> _helicopters;

        public WingCatalog(IUnitCatalog inner, IEnumerable<string> helicopters)
        {
            _inner = inner;
            _helicopters = new HashSet<string>(helicopters);
        }

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _inner.Aircraft(unitIni);
            if (spec != null)
                spec.Helicopter = _helicopters.Contains(unitIni);
            return spec;
        }

        public ShipSpec Ship(string unitIni) => _inner.Ship(unitIni);
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();
    private static readonly Dictionary<string, CareerStartsTests.StartsCatalog> Catalogs = new Dictionary<string, CareerStartsTests.StartsCatalog>();

    private static CampaignDefinition Load(string id) =>
        Definitions.TryGetValue(id, out CampaignDefinition d) ? d : Definitions[id] = CampaignDefinition.Load(TestPaths.Campaign(id));

    private static NavGrid Nav(string id) =>
        Navs.TryGetValue(id, out NavGrid nav) ? nav : Navs[id] = new NavGrid(Heightmap.Load(Load(id).bounds, TestPaths.Heightmap).Carve(Load(id).straits), Load(id).bounds);

    private static CareerStartsTests.StartsCatalog Catalog(string id) =>
        Catalogs.TryGetValue(id, out CareerStartsTests.StartsCatalog c) ? c : Catalogs[id] = new CareerStartsTests.StartsCatalog(Load(id));

    // A new game as CampaignSession.Start makes it: the state, the simulation, then the screens' choices put in.
    private static CampaignSim Started(string id, StartOptions options, out string refused)
    {
        var sim = new CampaignSim(StateFactory.Create(Load(id), Catalog(id), options), Nav(id), Catalog(id));
        refused = GameStart.Apply(sim, options);
        return sim;
    }

    private static int TakeCommand(CampaignState state) => state.Messages.Count(m => m.Text.StartsWith("You take command"));

    // (The brief: "no duplicate 'You take command' message") A Career start chosen on the setup screen: no default post while the state is
    // made (Career.Sync skips it), then the start taken with its own one line; his post the start's task force; the commander kept, a Captain.
    public static void ACareerStartTellsTakeCommandOnce()
    {
        CampaignDefinition d = Load("east_asia_1985");
        CareerStartDefinition samar = d.careerStarts.Start("pac_us_samar");
        var options = new StartOptions
        {
            Mode = CampaignMode.Career, CareerStartId = samar.id, CareerNation = "US",
            CareerPick = CareerStarts.DefaultPick(d, Catalog("east_asia_1985"), samar, "US"),
            Commander = PlayerCommander.Make(d, CampaignMode.Career, "US", "  Jane Corrigan  ", "asw", "cautious"),
        };
        var sim = new CampaignSim(StateFactory.Create(d, Catalog("east_asia_1985"), options), Nav("east_asia_1985"), Catalog("east_asia_1985"));
        Assert.True(sim.State.CareerStartPending && !sim.State.Command.HasPost && TakeCommand(sim.State) == 0, "no default post while the start is pending");
        string refused = GameStart.Apply(sim, options);
        Assert.True(refused == null, refused);
        Assert.True(!sim.State.CareerStartPending && TakeCommand(sim.State) == 1, $"one 'You take command': {TakeCommand(sim.State)}");
        // ((The Career start no longer gets the starting points on top of the Career setup's budget) His points: what the
        // setup's budget had left, not the side's starting points; a task force's post earns no daily income.
        int left = CareerStarts.Budget(d) - CareerStarts.CostOf(d, Catalog("east_asia_1985"), samar, "US", options.CareerPick);
        Assert.True(left >= 0 && sim.State.PointsOf(sim.State.PlayerSideId) == left && left != d.Side(sim.State.PlayerSideId).startingPoints,
                    $"the budget's rest: {sim.State.PointsOf(sim.State.PlayerSideId)} (budget {CareerStarts.Budget(d)}, left {left})");
        Assert.True(sim.Economy.IncomePerDay(sim.State.PlayerSideId) == 0, "a Captain's task force holds no base: no daily income");
        // ((The player chooses without points and starts the campaign with 0 points) A submarine start
        // taken the same way, through the game's start: no points, though the budget would have had a rest after his boat.
        CareerStartDefinition luzon = d.careerStarts.Start("pac_us_luzon_strait");
        var boatOptions = new StartOptions
        {
            Mode = CampaignMode.Career, CareerStartId = luzon.id, CareerNation = "US",
            CareerPick = CareerStarts.DefaultPick(d, Catalog("east_asia_1985"), luzon, "US"),
            Commander = PlayerCommander.Make(d, CampaignMode.Career, "US", "Sam Dealey", "asw", "cautious"),
        };
        var boat = new CampaignSim(StateFactory.Create(d, Catalog("east_asia_1985"), boatOptions), Nav("east_asia_1985"), Catalog("east_asia_1985"));
        string boatRefused = GameStart.Apply(boat, boatOptions);
        int rest = CareerStarts.Budget(d) - CareerStarts.CostOf(d, Catalog("east_asia_1985"), luzon, "US", boatOptions.CareerPick);
        Assert.True(boatRefused == null && CareerStarts.Free(luzon) && rest > 0 && boat.State.PointsOf(boat.State.PlayerSideId) == 0,
                    boatRefused ?? $"a submarine start's points: {boat.State.PointsOf(boat.State.PlayerSideId)} (the budget's rest would be {rest})");
        sim.State.Command.Sync(sim.State);
        Assert.True(TakeCommand(sim.State) == 1, "and no more on the next step");
        CommandNode post = Career.PlayerNode(sim.State);
        Assert.True(post?.Level == CommandLevel.TaskForce && sim.State.TaskForces.First(t => t.Id == post.MoverId).Ships.Select(h => h.UnitIni).SequenceEqual(options.CareerPick.Units),
                    "his post: the start's task force");
        PlayerCharacter me = sim.State.Player;
        Assert.True(me.Name == "Jane Corrigan" && me.Nation == "US" && me.Navy == "usn" && me.Background == "asw" && me.Trait == "cautious"
                    && me.RankFloor == 0, "his commander kept, trimmed");
        Assert.True(PlayerCommander.RankName(sim.State) == "Captain" && PlayerCommander.Title(sim.State) == "Capt. Jane Corrigan", PlayerCommander.Title(sim.State));
        // ((M1f) The Career panel's header: the full rank before the name.)
        Assert.True(PlayerCommander.FullTitle(sim.State) == "Captain Jane Corrigan", PlayerCommander.FullTitle(sim.State));
        // (No start chosen (a test, a tool): the default post, told once, as M1a gave it.)
        CampaignSim plain = Started("east_asia_1985", new StartOptions { Mode = CampaignMode.Career }, out refused);
        Assert.True(refused == null && plain.State.Command.HasPost && TakeCommand(plain.State) == 1, "the default post without a start");
        // (A start refused (not his nation's): said, the campaign not started.)
        options.CareerNation = "Japan";
        Started("east_asia_1985", options, out refused);
        Assert.True(refused != null && refused.Contains("not offered"), refused);
    }

    // (Theatre Commander also creates a character and starts as Admiral; renown and medals still unlock the catalogue tiers as
    // before) His title Admiral (the navy's own when it names one: the Soviet "Admiral flota"), his renown rank (the tiers) still the first;
    // the title follows renown past it (Fleet Admiral); Career's title is renown's alone.
    public static void TheatreCommanderIsAnAdmiralWithoutTheTiers()
    {
        CampaignDefinition d = Load("east_asia_1985");
        CampaignSim sim = Started("east_asia_1985", new StartOptions
        {
            Mode = CampaignMode.TheatreCommander, NewRules = true,
            Commander = PlayerCommander.Make(d, CampaignMode.TheatreCommander, "Japan", "Hayashida Hiroshi", "aviator"),
        }, out string refused);
        Assert.True(refused == null, refused);
        CampaignState state = sim.State;
        Assert.True(state.Player.RankFloor == PlayerCommander.AdmiralRank && Shipyards.RankOf(state, state.PlayerSideId) == 0, "Admiral's floor, the tiers' rank the first");
        Assert.True(PlayerCommander.RankName(state) == "Admiral" && PlayerCommander.Title(state) == "Adm. Hayashida Hiroshi", PlayerCommander.Title(state));
        Assert.True(Career.LevelOf(PlayerCommander.RankIndex(state)) == CommandLevel.Theatre, "the theatre's rank");
        state.Renown[state.PlayerSideId] = 20000;
        Assert.True(PlayerCommander.RankName(state) == "Fleet Admiral" && Shipyards.RankOf(state, state.PlayerSideId) == 5, $"renown past it: {PlayerCommander.RankName(state)}");
        // (Career: renown's rank alone, the floor 0 whatever the commander asked.)
        CampaignSim career = Started("east_asia_1985", new StartOptions
        {
            Mode = CampaignMode.Career, Commander = new PlayerCharacter { Name = "X", Nation = "US", RankFloor = 4 },
        }, out refused);
        Assert.True(refused == null && career.State.Player.RankFloor == 0 && PlayerCommander.RankName(career.State) == "Captain", "Career: a Captain");
        // (Red Tide's Soviet Admiral: the navy's own name; the PLA Navy's.)
        CampaignDefinition red = Load("pacific_1985_red_tide");
        NavyDefinition soviet = PlayerCommander.NavyOf(red, "Soviet"), plan = PlayerCommander.NavyOf(red, "China");
        Assert.True(PlayerCommander.RankName(red, soviet, "red", PlayerCommander.AdmiralRank, 1985) == "Admiral flota"
                    && PlayerCommander.RankName(red, plan, "red", PlayerCommander.AdmiralRank, 1985) == "Admiral"
                    && PlayerCommander.RankName(red, soviet, "red", 0, 1985) == "Kapitan 1-go ranga", "the navies' names");
        // (A navy without one: its side's campaign.json rank, shortened.)
        NavyDefinition ran = PlayerCommander.NavyOf(d, "Australia");
        Assert.True(PlayerCommander.RankName(d, ran, "blue", 4, 1985) == "Admiral" && PlayerCommander.RankName(d, ran, "blue", 4, 1985, true) == "Adm.", "the side's rank");
    }

    // ((Rework M1d) Theatre Commander's delegation preset, chosen on the start screen: applied at the start, said once.)
    public static void ThePresetIsAppliedAtTheStart()
    {
        CampaignSim sim = Started("east_asia_1985", new StartOptions { Mode = CampaignMode.TheatreCommander, NewRules = true, Preset = CommandPreset.ReleaseSectors }, out string refused);
        Assert.True(refused == null && CommandPresets.Current(sim.State.Command) == CommandPreset.ReleaseSectors, $"{CommandPresets.Current(sim.State.Command)}");
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Release sectors:")) == 1, "said once");
        CampaignSim plain = Started("east_asia_1985", new StartOptions { Mode = CampaignMode.TheatreCommander, NewRules = true, Preset = CommandPreset.AllDirect }, out refused);
        Assert.True(refused == null && CommandPresets.Current(plain.State.Command) == CommandPreset.AllDirect && !plain.State.Messages.Any(m => m.Text.StartsWith("All direct")),
                    "All direct control: as a new game has it, nothing said");
    }

    // (The brief: "the commander saved in the state (reflection save); older saves: no player character → a default") Saved and loaded as
    // he was; a save without one (before M1d) loads with a default: a surface officer of the side's first nation, named from its navy, the
    // same name each time, Admiral in Theatre Commander.
    public static void TheCommanderIsSavedAndOlderSavesGetOne()
    {
        CampaignDefinition d = Load("east_asia_1985");
        CampaignSim sim = Started("east_asia_1985", new StartOptions
        {
            Mode = CampaignMode.TheatreCommander, NewRules = true,
            Commander = PlayerCommander.Make(d, CampaignMode.TheatreCommander, "Australia", "Bruce Hallam", "submariner", "reckless", "mine:me.png"),
        }, out _);
        var header = new CampaignSave.Header { CampaignId = d.Id, CampaignName = d.name, Name = "M1d", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, d, out _, out string refused);
        Assert.True(loaded != null, refused);
        PlayerCharacter me = loaded.Player;
        Assert.True(me.Name == "Bruce Hallam" && me.Nation == "Australia" && me.Navy == "ran" && me.Background == "submariner" && me.Trait == null && me.Flaw == "reckless"
                    && me.Portrait == "mine:me.png" && me.RankFloor == PlayerCommander.AdmiralRank, "kept");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        Assert.True(!saved.Contains("CareerStartPending"), "the pending start never saved");

        JObject root = JObject.Parse(saved);
        ((JObject)root["State"]).Remove("Player");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), d, out _, out refused);
        Assert.True(old != null && old.Player == null, refused);
        Assert.True(PlayerCommander.Of(old)?.Name is string drawn && drawn.Length > 0, "a default even before the simulation");
        var again = new CampaignSim(old, sim.Nav, sim.Catalog);
        PlayerCharacter made = again.State.Player;
        Assert.True(made != null && made.Nation == "US" && made.Navy == "usn" && made.Background == PlayerCommander.NoBackground && made.Trait == null
                    && made.RankFloor == PlayerCommander.AdmiralRank && made.Name != PlayerCommander.Unnamed && made.Name.Contains(' '), $"the default: {made?.Name}");
        Assert.True(PlayerCommander.Default(again.State).Name == made.Name, "the same name each time");
        Assert.True(PlayerCommander.Title(again.State).StartsWith("Adm. "), PlayerCommander.Title(again.State));
    }

    // The backgrounds: four, each one of traits.json's personality traits;
    // the name drawn from the navy's list (the same key, the same name; the family name first where the navy writes it so; never an avoided
    // pair), cleaned; the pictures' paths by their prefix, only their file's name kept.
    public static void TheCommandersPieces()
    {
        CampaignDefinition d = Load("east_asia_1985");
        CommanderBook book = d.commanders;
        Assert.True(PlayerCommander.Backgrounds.Select(b => b.Name).SequenceEqual(new[] { "Surface officer", "Naval aviator", "Submariner", "ASW specialist" }), "the four");
        // (Each with its line and its player-only modifier; the trait a free choice of the personality traits and flaws, anything
        // else none.)
        foreach (PlayerCommander.Background b in PlayerCommander.Backgrounds)
            Assert.True(b.Suits.StartsWith("Suits ") && PlayerCrew.Modifier(b.Id).Contains("one crew step better"),
                        $"{b.Name}: its line and modifier");
        List<TraitDefinition> traits = PlayerCommander.Traits(book);
        // ((Rework P8, package T6) Never the enemy-only Submariner: the same list as before it was listed.)
        Assert.True(traits.Count == book.OfKind(CommanderBook.Personality).Count(t => !t.enemyOnly) + book.OfKind(CommanderBook.Flaw).Count(t => !t.enemyOnly)
                    && traits.All(t => (t.kind == CommanderBook.Personality || t.kind == CommanderBook.Flaw) && !t.enemyOnly) && traits[0].kind == CommanderBook.Personality, "personality traits, then flaws");
        Assert.True(PlayerCommander.Make(d, CampaignMode.Career, "US", "A B", "surface", "sea_wolf").Trait == null
                    && PlayerCommander.Make(d, CampaignMode.Career, "US", "A B", "nonsense", "reckless").Background == null
                    && PlayerCommander.TraitText(book, "reckless") == "Reckless (flaw)", "earned traits and unknown backgrounds refused");
        NavyDefinition usn = PlayerCommander.NavyOf(d, "US"), jmsdf = PlayerCommander.NavyOf(d, "Japan");
        Assert.True(PlayerCommander.DrawName(usn, "k") == PlayerCommander.DrawName(usn, "k"), "the same key, the same name");
        for (int i = 0; i < 40; i++)
        {
            string us = PlayerCommander.DrawName(usn, "k" + i), jp = PlayerCommander.DrawName(jmsdf, "k" + i);
            Assert.True(usn.first.Contains(us.Split(' ')[0]) && usn.last.Contains(us.Split(' ')[1]) && !usn.avoid.Contains(us), us);
            Assert.True(jmsdf.last.Contains(jp.Split(' ')[0]) && jmsdf.first.Contains(jp.Split(' ')[1]), $"family name first: {jp}");
        }
        Assert.True(PlayerCommander.CleanName("   ") == "Commander" && PlayerCommander.CleanName(new string('a', 60)).Length == PlayerCommander.NameMost, "cleaned");
        Assert.True(PlayerCommander.PortraitPath("mine:..\\..\\x.png", "M", "Y") == System.IO.Path.Combine("Y", "x.png")
                    && PlayerCommander.PortraitPath("mod:a.jpg", "M", "Y") == System.IO.Path.Combine("M", "a.jpg")
                    && PlayerCommander.PortraitPath("mod:a.jpg", null, "Y") == null && PlayerCommander.PortraitPath(null, "M", "Y") == null, "the pictures' paths");
        Assert.True(PlayerCommander.IsPicture("a.PNG") && PlayerCommander.IsPicture("b.jpeg") && !PlayerCommander.IsPicture("c.gif"), "PNG and JPG only");
        // ((M1f) The setup screen's title without the "DCM " the Campaign menu shows; the menu's name itself kept.)
        Assert.True(CampaignDefinition.WithoutPrefix("DCM Pacific 1985: Red Tide") == "Pacific 1985: Red Tide" && CampaignDefinition.WithoutPrefix("Red Tide") == "Red Tide"
                    && CampaignDefinition.WithoutPrefix(null) == null, "the prefix dropped");
        Assert.True(Load("pacific_1985_red_tide").name == "DCM Pacific 1985: Red Tide", "the menu's name kept");
        Assert.True(PlayerCommander.RankLine("Captain", usn) == "Captain, US Navy · Green", "the rank line");
    }

    // (A map with pins) Each nation's starts on its map: inside the frame and its margin, the frame twice as wide as high once the
    // longitudes are shortened, inside the campaign's bounds; the heightmap's land and sea in it, the coast between.
    public static void TheStartsMapFramesEachNationsStarts()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition d = Load(id);
            foreach (string nation in CareerStarts.Nations(d))
            {
                var points = CareerStarts.For(d, nation).Select(s => StartMap.PointOf(d, s)).ToList();
                Assert.True(points.All(p => p != null), $"{id} {nation}: every start has a point");
                StartMap.Frame f = StartMap.FrameOf(points.Select(p => p.Value), d.bounds);
                double cos = Math.Cos((f.LatMin + f.LatMax) / 2 * Math.PI / 180);
                bool cut = Math.Abs(f.LonMax - f.LonMin - (d.bounds.lonMax - d.bounds.lonMin)) < 1e-9 || Math.Abs(f.LatMax - f.LatMin - (d.bounds.latMax - d.bounds.latMin)) < 1e-9;
                Assert.True(cut || Math.Abs((f.LonMax - f.LonMin) * cos / (f.LatMax - f.LatMin) - 2) < 0.15, $"{id} {nation}: twice as wide as high");
                Assert.True(f.LatMin >= d.bounds.latMin - 1e-9 && f.LatMax <= d.bounds.latMax + 1e-9 && f.LonMin >= d.bounds.lonMin - 1e-9 && f.LonMax <= d.bounds.lonMax + 1e-9,
                            $"{id} {nation}: inside the bounds");
                foreach (var p in points)
                {
                    (double x, double y) = StartMap.Place(f, p.Value.Lat, p.Value.Lon);
                    Assert.True(x >= 8 && x <= StartMap.Width - 8 && y >= 8 && y <= StartMap.Height - 8, $"{id} {nation}: a pin at {x:0},{y:0} on the map");
                }
            }
        }
        // (The mask: land, sea, and the coast where they meet.)
        var frame = new StartMap.Frame { LatMin = 0, LatMax = 10, LonMin = 0, LonMax = 20 };
        byte[] mask = StartMap.Mask(frame, (lat, lon) => lon < 10 ? 100 : -100, 20, 10);
        Assert.True(mask[0] == StartMap.Land && mask[9] == StartMap.Coast && mask[10] == StartMap.Sea && mask[19] == StartMap.Sea, "land, coast, sea");
        // (The real map of the US's Pacific starts: both.)
        CampaignDefinition pacific = Load("east_asia_1985");
        StartMap.Frame us = StartMap.FrameOf(CareerStarts.For(pacific, "US").Select(s => StartMap.PointOf(pacific, s).Value), pacific.bounds);
        byte[] real = StartMap.Mask(us, Nav("east_asia_1985").Heights.At);
        Assert.True(real.Count(b => b == StartMap.Sea) > real.Length / 3 && real.Count(b => b != StartMap.Sea) > real.Length / 20, "the Pacific: sea and land");
    }

    // (The background gives player-only modifiers: units of the player's own command in that domain fight one crew-skill step
    // better, in battles and in auto-resolve) Sim/PlayerCrew.Mark on a battle's units: the background's domain only, the player's units only
    // (in Career only his command's), none without a background (an older save); the battle's CrewSkill one step up (MissionWriter.CrewOf,
    // WingCrewOf), never past Ultra; the auto-resolve's kill chances a tenth up (WeaponExchange.Crewed, Skilled), within the caps, never down.
    public static void TheBackgroundSharpensItsDomainsCrews()
    {
        CampaignDefinition d = Load("east_asia_1985");
        CampaignSim Game(string background, CampaignMode mode = CampaignMode.TheatreCommander) => Started("east_asia_1985", new StartOptions
        {
            Mode = mode, NewRules = true, Commander = PlayerCommander.Make(d, mode, "US", "A B", background),
        }, out _);
        CampaignSim sim = Game("surface");
        CampaignState state = sim.State;
        TaskForce ours = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0);
        TaskForce theirs = state.TaskForces.First(t => t.SideId == "red" && t.Ships.Count > 0);
        Squadron squadron = state.Squadrons.First(s => s.SideId == "blue");
        var fresh = new Hull { Id = 999001, UnitIni = "usn_ff_knox_84" };
        BattleUnit Ship(TaskForce g, string ini, BattleUnitKind kind = BattleUnitKind.Ship) =>
            new BattleUnit { SideId = g.SideId, Nation = g.SideId == "blue" ? "US" : "Soviet", UnitIni = ini, Kind = kind, TaskForce = g, Hull = fresh };
        BattleUnit knox = Ship(ours, "usn_ff_knox_84"), gearing = Ship(ours, "usn_dd_gearing_fram2_mod"), permit = Ship(ours, "usn_ssn_permit", BattleUnitKind.Submarine),
            enemy = Ship(theirs, "wp_skr_krivak1");
        BattleUnit orion = new BattleUnit { SideId = "blue", Nation = "US", UnitIni = "usn_p-3c", Kind = BattleUnitKind.Aircraft, Squadron = squadron },
            tomcat = new BattleUnit { SideId = "blue", Nation = "US", UnitIni = "usn_f-14a", Kind = BattleUnitKind.Aircraft, Squadron = squadron };
        var plan = new BattlePlan();
        plan.Units.AddRange(new[] { knox, gearing, permit, enemy, orion, tomcat });
        string Steps() => string.Join(" ", plan.Units.Select(u => $"{u.CrewSteps}{u.AswSteps}{u.WingSteps}{u.WingAswSteps}"));
        Assert.True(sim.Catalog.Ship("usn_ff_knox_84").HasRole("ASW") && !sim.Catalog.Ship("usn_dd_gearing_fram2_mod").HasRole("ASW"), "(the roles read)");
        // (The embarked aircraft, which the tests' catalogue doesn't read: the Knox's SH-2F, the Kitty Hawk's F-14As and SH-3Hs.)
        var wings = new WingCatalog(sim.Catalog, new[] { "usn_sh-2f", "usn_sh-3h" });
        wings.Ship("usn_ff_knox_84").AirGroup.Add(("usn_sh-2f", 1));
        wings.Ship("usn_cv_kitty_hawk").AirGroup.AddRange(new[] { ("usn_f-14a", 24), ("usn_sh-3h", 6) });

        PlayerCrew.Mark(state, wings, plan);
        Assert.True(Steps() == "1000 1000 0000 0000 0000 0000", $"surface officer: his surface ships ({Steps()})");
        state.Player.Background = "submariner";
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(Steps() == "0000 0000 1000 0000 0000 0000", $"submariner: his submarines ({Steps()})");
        state.Player.Background = "aviator";
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(Steps() == "0010 0010 0000 0000 1000 1000", $"aviator: his aircraft and his ships' ({Steps()})");
        state.Player.Background = "asw";
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(Steps() == "0101 0000 0000 0000 0100 0000", $"ASW specialist: ASW ships, patrol aircraft, embarked helicopters, at submarines ({Steps()})");
        // (A carrier's wing: not the ASW specialist's (its lines have one crew for all), a helicopter frigate's is.)
        var carrierPlan = new BattlePlan();
        BattleUnit kittyHawk = Ship(ours, "usn_cv_kitty_hawk");
        carrierPlan.Units.Add(kittyHawk);
        PlayerCrew.Mark(state, wings, carrierPlan);
        Assert.True(kittyHawk.WingAswSteps == 0 && PlayerCrew.HelicoptersOnly(wings, wings.Ship("usn_ff_knox_84"), null), "no carrier wing; the Knox's helicopter");
        state.Player.Background = null;
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(Steps() == "0000 0000 0000 0000 0000 0000", "no background: nothing");
        state.Player.Background = PlayerCommander.NoBackground;
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(Steps() == "0000 0000 0000 0000 0000 0000" && PlayerCrew.Modifier(PlayerCommander.NoBackground) == "No background: no modifier."
                    && PlayerCommander.BackgroundName(PlayerCommander.NoBackground) == "No background", "an older save's \"none\": nothing, so said");

        // (The battle: one step up, Ultra the most: a US crew Seasoned, its veterans Ultra already.)
        state.Player.Background = "surface";
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(MissionWriter.CrewOf(knox) == CrewSkill.Veterans && MissionWriter.CrewOf(enemy) == CrewSkills.Baseline("Soviet"), $"one step up: {MissionWriter.CrewOf(knox)}");
        fresh.Battles = CrewSkills.EliteBattles;
        Assert.True(MissionWriter.CrewOf(knox) == CrewSkill.Ultra && PlayerCrew.Effective(CrewSkill.Ultra, 1) == 0, "never past Ultra");
        Assert.True(PlayerCrew.Factor(CrewSkill.Ultra, 1) == 1 && Math.Abs(PlayerCrew.Factor(CrewSkill.Seasoned, 1) - 1.1) < 1e-9, "the auto-resolve's factor, capped too");
        fresh.Battles = 0;
        state.Player.Background = "aviator";
        PlayerCrew.Mark(state, wings, plan);
        Assert.True(MissionWriter.WingCrewOf(knox) == CrewSkill.Veterans && MissionWriter.CrewOf(knox) == CrewSkill.Seasoned, "aviator: her wing one step up, not her crew");

        // (The auto-resolve: its units' Skill from their BattleUnit, kill chances a tenth up within the caps, never down.)
        state.Player.Background = "asw";
        PlayerCrew.Mark(state, wings, plan);
        var knoxUnit = WeaponExchange.Crewed(new WeaponExchange.Unit { Battle = knox, SideId = "blue" });
        var enemyUnit = WeaponExchange.Crewed(new WeaponExchange.Unit { Battle = enemy, SideId = "red" });
        Assert.True(knoxUnit.Skill == 1 && Math.Abs(knoxUnit.AswSkill - 1.1) < 1e-9 && enemyUnit.Skill == 1 && enemyUnit.AswSkill == 1, "ASW: her shots at submarines only");
        Assert.True(Math.Abs(WeaponExchange.Skilled(0.3, knoxUnit, true) - 0.33) < 1e-9 && WeaponExchange.Skilled(0.3, knoxUnit) == 0.3, "at a submarine a tenth up");
        var sharp = new WeaponExchange.Unit { Skill = 1.1 };
        Assert.True(WeaponExchange.Skilled(0.58, sharp) == WeaponExchange.MaxPk && Math.Abs(WeaponExchange.Skilled(WeaponExchange.MissileHit, sharp) - 0.77) < 1e-9
                    && WeaponExchange.Skilled(1, sharp) == 1 && WeaponExchange.Skilled(0.3, null) == 0.3, "within the caps, never down");

        // (Career: only his command's units; the others' crews as they are.)
        CampaignSim career = Started("east_asia_1985", new StartOptions
        {
            Mode = CampaignMode.Career, Commander = PlayerCommander.Make(d, CampaignMode.Career, "US", "A B", "surface"),
        }, out _);
        TaskForce post = career.State.TaskForces.First(t => t.Id == Career.PlayerNode(career.State).MoverId);
        TaskForce other = career.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && t != post && !Career.Commands(career.State, t));
        var careerPlan = new BattlePlan();
        BattleUnit mine = Ship(post, "usn_dd_gearing_fram2_mod"), outside = Ship(other, "usn_dd_gearing_fram2_mod");
        careerPlan.Units.AddRange(new[] { mine, outside });
        PlayerCrew.Mark(career.State, career.Catalog, careerPlan);
        Assert.True(mine.CrewSteps == 1 && outside.CrewSteps == 0, "Career: his command's only");
    }
}
