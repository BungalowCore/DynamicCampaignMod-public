using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.25.0 package B: the second campaign, "Pacific 1985: Red Tide" (red only, H-hour 1985-05-04): the allied bases blue under their own
// flags with light garrisons, Subic Bay a blue depot, Pacific 1985's two orders of battle at their pre-war stations, the opening landings
// at sea and loaded, and the Main Naval Staff's war plan as orders.
internal static class RedTideTests
{
    private static CampaignDefinition _red, _pacific;
    private static NavGrid _nav;
    private static CampaignDefinition Red => _red ??= CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Red.bounds, TestPaths.Heightmap), Red.bounds);

    private static CampaignSim NewSim() => new CampaignSim(StateFactory.Create(Red, new FixedCatalog()), Nav, new FixedCatalog());

    // The game's flags (StreamingAssets/original/ui/Default/Settings_UI_General.ini, [NationFlags], game 0.8.5): a base's nation must
    // be one of them for the map to fly its flag.
    private static readonly string[] NationFlags =
    {
        "Algeria", "Argentina", "Australia", "Belgium", "Brazil", "Bulgaria", "Canada", "Chile", "China", "Cuba", "Cyprus", "Czech", "DDR", "Denmark",
        "Ecuador", "Egypt", "Finland", "France", "Germany", "Ghana", "Greece", "Grenada", "Hungary", "Iceland", "India", "Indonesia", "Iran", "Iraq",
        "Israel", "Italy", "Japan", "Jordan", "Kuwait", "Liberia", "Libya", "Mali", "Malta", "Malaysia", "Marshall_Islands", "Mexico", "Morocco",
        "Myanmar", "Netherlands", "NewZealand", "North_Korea", "Norway", "Pakistan", "Panama", "Philippines", "Poland", "Portugal", "Qatar", "RoC",
        "Romania", "Saudi", "South_Africa", "South_Korea", "South_Vietnam", "South_Yemen", "Singapore", "Spain", "Sri_Lanka", "Sudan", "Sweden",
        "Switzerland", "Syria", "Thailand", "Tunisia", "Turkey", "UK", "US", "USA", "Soviet", "Vietnam",
    };

    // The 17 bases Pacific 1985 starts with "captured", blue here under their own flags.
    private static readonly Dictionary<string, string> Allied = new Dictionary<string, string>
    {
        ["tsoying"] = "RoC", ["ching_chuan_kang"] = "RoC", ["chinhae"] = "South_Korea", ["white_beach"] = "US", ["kadena"] = "US", ["subic_bay"] = "US",
        ["clark"] = "US", ["singapore"] = "Singapore", ["tengah"] = "Singapore", ["lumut"] = "Malaysia", ["butterworth"] = "Malaysia",
        ["kuantan"] = "Malaysia", ["tanjung_priok"] = "Indonesia", ["halim"] = "Indonesia", ["surabaya"] = "Indonesia", ["iswahjudi"] = "Indonesia",
        ["balikpapan"] = "Indonesia",
    };

    // It loads and validates; red is the only side offered, and the player is red whatever is asked for; the blue side is the AI's, US
    // first (the game's nation for it: TriassicCampaignFiles), its allies after.
    public static void RedIsTheOnlySideOffered()
    {
        Assert.True(Red.Id == "bungalow.pacific_1985_red_tide" && Red.start == new DateTime(1985, 5, 4, 0, 0, 0, DateTimeKind.Utc), $"{Red.Id} {Red.start:o}");
        Assert.True(Red.OfferedSides().Select(s => s.id).SequenceEqual(new[] { "red" }) && Red.PlayableSides().Select(s => s.id).SequenceEqual(new[] { "red" }), "red alone");
        Assert.True(Red.sides[0].id == "red" && Red.Side("blue").aiOnly && Red.Side("blue").nations[0] == "US", "red first, blue the AI's, US first");
        foreach (string asked in new[] { null, "blue", "red" })
            Assert.True(StateFactory.Create(Red, new FixedCatalog(), new StartOptions { PlayerSideId = asked }).PlayerSideId == "red", $"asked for {asked ?? "none"}");
        Assert.True(Red.Side("red").hq == "COMPACFLT VLADIVOSTOK" && Red.Side("red").command == "MAIN NAVAL STAFF MOSCOW", "red's headquarters");
    }

    // Every base's nation and every side's nation is one the game has a flag for; the allied bases are blue, none "captured", under
    // their own flags.
    public static void EveryBaseFliesAFlagTheGameHas()
    {
        string bad = string.Join(", ", Red.bases.Where(b => !NationFlags.Contains(b.nation)).Select(b => $"{b.id}: {b.nation}"));
        Assert.True(bad == "", "no flag: " + bad);
        Assert.True(Red.sides.SelectMany(s => s.nations).All(NationFlags.Contains), "the sides' nations");
        Assert.True(Red.bases.All(b => !b.captured), "nothing captured before the war");
        foreach (var allied in Allied)
            Assert.True(Red.Base(allied.Key) is BaseDefinition b && b.side == "blue" && b.nation == allied.Value, $"{allied.Key}: blue, {allied.Value}");
        Assert.True(Pacific.bases.Count(b => b.captured) == Allied.Count && Pacific.bases.Where(b => b.captured).All(b => Allied.ContainsKey(b.id)), "Pacific 1985's captured bases");
    }

    // (Rework F3b-1) Under the depot chain Subic Bay is no depot but the 7th Fleet South's base, supplied from Pearl Harbor. The allies start
    // with low stocks (30 %), the US bases on Okinawa and at Clark at 55 %, as Pacific 1985's captured bases.
    public static void SubicIsAFleetBaseAndTheAlliesStartLow()
    {
        BaseDefinition subic = Red.Base("subic_bay");
        FleetDefinition south = Red.fleets.Single(f => f.id == "7th_fleet_south");
        Assert.True(!subic.depot && subic.side == "blue" && !Red.IsYard("subic_bay") && south.@base == "subic_bay" && south.depot == "pearl_harbor", "Subic: the 7th Fleet South's base, no depot, no yard");
        CampaignState state = StateFactory.Create(Red, new FixedCatalog());
        Assert.True(!state.IsDepot(subic), "no depot at the start");
        foreach (var allied in Allied.Where(a => a.Key != "subic_bay"))
            Assert.True(Supply.StartShareOf(state, allied.Key) == (allied.Value == "US" ? 0.55 : 0.3), $"{allied.Key}: {Supply.StartShareOf(state, allied.Key)}");
        // (Light: an allied naval base one battery, as its stock gives it; the US two.)
        var sim = new CampaignSim(state, Nav, new FixedCatalog());
        Assert.True(sim.Invasions.Batteries(Red.Base("tsoying")) == 1 && sim.Invasions.Batteries(Red.Base("white_beach")) == 2,
                    $"batteries: Tsoying {sim.Invasions.Batteries(Red.Base("tsoying"))}, White Beach {sim.Invasions.Batteries(Red.Base("white_beach"))}");
        // ((Rework F3b-1) Who feeds whom, by the fleets' sectors: the south from Subic Bay; Taiwan, Okinawa and Korea from Yokosuka.)
        string Hub(string id) => SupplyChain.HubOf(state, "blue", SupplyChain.FleetOf(state, "blue", Red.Base(id)))?.id;
        foreach (string id in new[] { "singapore", "lumut", "tanjung_priok", "surabaya", "balikpapan" })
            Assert.True(Hub(id) == "subic_bay", $"{id} from Subic Bay: {Hub(id)}");
        foreach (string id in new[] { "tsoying", "white_beach", "chinhae" })
            Assert.True(Hub(id) == "yokosuka", $"{id} from Yokosuka: {Hub(id)}");
        // ((Rework F3b-1) Clark and Subic Bay are one place, and Subic Bay no depot at full stocks any more: the same batteries, fewer than all four. Subic's
        // share is the campaign's own draw (Supply.StartShareOf). guideCaptured still says four: left for the text pass.)
        Assert.True(sim.Invasions.Batteries(Red.Base("clark")) == sim.Invasions.Batteries(subic) && sim.Invasions.Batteries(subic) < Invasions.MostBatteries,
                    $"batteries: Clark {sim.Invasions.Batteries(Red.Base("clark"))}, Subic Bay {sim.Invasions.Batteries(subic)}");
        // (0.25, audit F64) No blue force starts at HMAS Stirling, and guideEnemy doesn't put one there.
        Assert.True(!Red.forces.Any(f => f.@base == "stirling") && !Red.texts["guideEnemy"].Contains("Stirling"), "nobody at HMAS Stirling");
    }

    // The units of a side's forces by type (named or not), and how many; `allied`: with the allies' forces, the air forces and (game 0.9)
    // Taiwan's boats (a "nation" of their own that Pacific 1985's blue side doesn't have; Australia's stand-in frigates, under a
    // "nation" for their flag, are both campaigns').
    // ((1.0.1) `air` false: its ships and ground units only, its air forces left out.)
    private static Dictionary<string, int> Units(CampaignDefinition campaign, string side, bool allied = true, bool air = true)
    {
        var units = new Dictionary<string, int>();
        foreach (ForceDefinition f in campaign.forces.Where(f => f.side == side && (allied || f.nation == null || Pacific.Side("blue").nations.Contains(f.nation)) && (air || f.type != ForceType.Air)))
            foreach (string spec in f.units)
            {
                var (unit, count) = ForceDefinition.ParseUnit(spec);
                units[unit] = (units.TryGetValue(unit, out int n) ? n : 0) + count;
            }
        return units;
    }

    private static string Diff(Dictionary<string, int> a, Dictionary<string, int> b) =>
        string.Join(", ", a.Keys.Union(b.Keys).Where(k => (a.TryGetValue(k, out int x) ? x : 0) != (b.TryGetValue(k, out int y) ? y : 0))
            .Select(k => $"{k} {(a.TryGetValue(k, out int x) ? x : 0)}/{(b.TryGetValue(k, out int y) ? y : 0)}"));

    // Both orders of battle are Pacific 1985's, unit for unit (the allied air forces aside, blue's own here); about two thirds of red's
    // groups are at sea, blue's nearly all in port; no blue landing is under way (Pacific's Sasebo landings were red's, now gone).
    // ((0.25) But the 43rd Bomb Wing at Andersen: six B-52Gs here, one in Pacific 1985, where the player flies them.)
    // ((0.25.0's follow-ups, Pacific 1985 only, Red Tide unchanged) And Pacific's red, weeks into the war, has the force off Java
    // and the submarine pairs far out that Red Tide's opening night hasn't. (0.25: the surface ships removed from the group in the
    // middle of the Pacific in Red Tide) Both Kamchatka Flotillas are its two missile boats alone.)
    private static readonly string[] PacificOnly =
    {
        "Surabaya Surface Action Group", "Timor Sea Submarine Patrol", "Arafura Sea Submarine Patrol", "Hawaiian Approaches Submarine Patrol",
        "Midway Submarine Patrol", "Marianas Submarine Patrol", "South Pacific Submarine Patrol",
    };

    public static void TheOrdersOfBattleArePacific1985s()
    {
        // ((1.0.1, the new starting air forces) Each campaign's air forces are set numbers for it (Red Tide's and Pacific 1985's set
        // apart): the orders of battle compared without them.)
        Dictionary<string, int> redTide = Units(Red, "red", air: false);
        foreach (ForceDefinition force in Pacific.forces.Where(f => PacificOnly.Contains(f.name) && f.type != ForceType.Air))
            foreach (string spec in force.units)
            {
                var (unit, count) = ForceDefinition.ParseUnit(spec);
                redTide[unit] = (redTide.TryGetValue(unit, out int n) ? n : 0) + count;
            }
        Assert.True(PacificOnly.All(n => Pacific.forces.Any(f => f.name == n) && !Red.forces.Any(f => f.name == n))
                    && Red.forces.Single(f => f.name == "Kamchatka Flotilla").units.SequenceEqual(new[] { "wp_ssgn_echo2 named K-116" })
                    && Pacific.forces.Single(f => f.name == "Kamchatka Flotilla").units.SequenceEqual(new[] { "wp_ssgn_echo2 named K-116" }),
            "Pacific's own: the force off Java, the far submarine patrols; the Kamchatka Flotilla its one missile boat (1.0.4: red's ocean boats halved in both)");
        string red = Diff(redTide, Units(Pacific, "red", air: false)), blue = Diff(Units(Red, "blue", allied: false, air: false), Units(Pacific, "blue", air: false));
        Assert.True(red == "" && blue == "", $"red: {red}; blue: {blue}");
        Assert.True(Red.forces.Single(f => f.name == "43rd Bomb Wing").units.SequenceEqual(new[] { "usaf_b-52g x1" })
                    && Pacific.forces.Single(f => f.name == "43rd Bomb Wing").units.SequenceEqual(new[] { "usaf_b-52g x1" })
                    && Pacific.forces.Single(f => f.name == "43rd Bomb Wing").@base == "andersen"
                    && Pacific.texts["guideExampleStrike"].StartsWith("The B-52 at Andersen (the 43rd Bomb Wing has one)"),
                    "the 43rd Bomb Wing: one in Red Tide (six before the new numbers), one at Andersen in Pacific 1985, as its Guide's example has it");
        List<ForceDefinition> redGroups = Red.forces.Where(f => f.side == "red" && f.type == ForceType.Surface).ToList();
        double atSea = redGroups.Count(f => f.at != null) / (double)redGroups.Count;
        Assert.InRange(atSea, 0.6, 0.75, "red's groups at sea");
        Assert.True(Red.forces.Count(f => f.side == "blue" && f.at != null) <= 3, "blue in port but a few");
        Assert.True(Red.invasions.All(i => Red.forces.First(f => f.name == i.landing).side == "red") && !Red.invasions.Any(i => i.target == "sasebo"), "no Sasebo landing");
        // (No red force at a base it doesn't hold, air forces on red fields: none at the allied fields Pacific had them at.)
        Assert.True(Red.forces.Where(f => f.side == "red").All(f => Red.Base(f.@base).side == "red"), "red at home");
        // ((Game 0.9) A "nation" of its own: the allied air forces, and now two forces of ships, Australia's five River-class destroyer
        // escorts on the Ikara Leander's hull, a stand-in under the Australian flag, and Taiwan's two submarines at Tsoying.)
        Assert.True(Red.forces.Where(f => f.nation != null).All(f => f.side == "blue")
                    && Red.forces.Where(f => f.nation != null && f.type != ForceType.Air).Select(f => f.name).SequenceEqual(new[] { "3rd Australian Destroyer Squadron", "ROCN Submarine Squadron" }),
                    "the allied air forces, Australia's stand-in frigates and Taiwan's boats");
        Assert.True(Red.forces.Single(f => f.name == "ROCN Submarine Squadron") is ForceDefinition roc && roc.@base == "tsoying" && roc.nation == "RoC"
                    && roc.units.SequenceEqual(new[] { "rocn_ss_hai_shih x2 named Hai Shih SS-791; Hai Pao SS-792" }) && !Pacific.forces.Any(f => f.name == roc.name),
                    "Hai Shih and Hai Pao at Tsoying, here only (Taiwan is no side of Pacific 1985's)");
        Assert.True(Red.patrols.Where(p => Red.forces.First(f => f.name == p.force).side == "red").All(p => p.hold), "red keeps only its bastion patrols");
    }

    // (1.0.1 rq-data, a player's request: a Sverdlov for the Pacific Soviets) The command cruiser Admiral Senyavin, Pacific Fleet at Vladivostok in
    // 1985 (the game's wp_kr_sverdlov Variant7, no end date), sails with the Pacific Fleet Surface Group in both Pacific campaigns, valued as in the
    // Atlantic (59); one cruiser more, no catalogue entry (none can be bought). In Pacific 1985 (red the AI's) she stays with that group's ships as
    // it is re-formed at the start.
    public static void AdmiralSenyavinSailsWithThePacificFleet()
    {
        string names = File.ReadAllText(Path.Combine(TestPaths.Units, "language_en", "vessel_names.ini"));
        Assert.True(names.Contains("Variant7=Admiral Senyavin CL-437,Senyavin"), "the game's hull");
        foreach (CampaignDefinition campaign in new[] { Red, Pacific })
        {
            ForceDefinition group = campaign.forces.Single(f => f.name == "Pacific Fleet Surface Group");
            Assert.True(group.side == "red" && group.@base == "vladivostok" && group.units.Contains("wp_kr_sverdlov named Admiral Senyavin CL-437")
                        && campaign.forces.Sum(f => f.units.Where(u => ForceDefinition.ParseUnit(u).Unit == "wp_kr_sverdlov").Sum(u => ForceDefinition.ParseUnit(u).Count)) == 1
                        && campaign.values["wp_kr_sverdlov"] == 59 && !campaign.catalogue.Any(e => e.unit == "wp_kr_sverdlov"), $"{campaign.id}: Admiral Senyavin");
            CampaignState state = StateFactory.Create(campaign, new FixedCatalog());
            TaskForce with = state.TaskForces.Single(t => t.Ships.Any(s => s.UnitIni == "wp_kr_sverdlov"));
            Assert.True(with.SideId == "red" && with.Ships.Single(s => s.UnitIni == "wp_kr_sverdlov").Name == "Admiral Senyavin CL-437"
                        && with.Ships.Any(s => s.Name == "Vladivostok RKR-097") && with.Ships.Count >= 2,
                        $"{campaign.id}: with {with.Name}: {string.Join(", ", with.Ships.Select(s => s.Name))}");
        }
    }

    // The opening landings are the player's: troops (their lift) aboard, escorts joined, no AI task, at sea a few hours off Tsoying and
    // two days or so off White Beach, and in the red SITREP (from COMPACFLT, the Main Naval Staff informed) with the war plan's intent.
    public static void TheOpeningLandingsAreLoadedAndInTheSitrep()
    {
        CampaignState state = StateFactory.Create(Red, new FixedCatalog());
        TaskForce taiwan = state.TaskForces.First(t => t.Name == "South Sea Fleet Landing Squadron"), okinawa = state.TaskForces.First(t => t.Name == "Pacific Fleet Landing Group");
        Assert.True(taiwan.AtSea && okinawa.AtSea && taiwan.SideId == "red" && okinawa.SideId == "red", "at sea, red");
        Assert.True(!state.TaskForces.Any(t => t.Name == "Minsk Group" || t.Name == "East Sea Fleet Destroyer Flotilla"), "the escorts joined them");
        Assert.True(taiwan.Ships.Count == 8 && okinawa.Ships.Count == 8, $"{taiwan.Ships.Count} and {okinawa.Ships.Count} ships");
        var sim = new CampaignSim(state, Nav, new FixedCatalog());
        Assert.True(sim.Invasions.Battalions(taiwan) >= Invasions.PortBattalions && sim.Invasions.Battalions(okinawa) >= Invasions.PortBattalions,
                    $"enough for a port: {sim.Invasions.Battalions(taiwan)}, {sim.Invasions.Battalions(okinawa)}");
        Assert.True(sim.Invasions.AssaultRefused(taiwan, Red.Base("tsoying")) == null && sim.Invasions.AssaultRefused(okinawa, Red.Base("white_beach")) == null, "each can invade its target");
        double TaiwanHours = GeoPoint.DistanceNm(taiwan.Position, state.Position(Red.Base("tsoying"))), OkinawaNm = GeoPoint.DistanceNm(okinawa.Position, state.Position(Red.Base("white_beach")));
        // ((F5) Half as far as at 6x, so they arrive when they did: about 1 h off Tsoying, 11 h off White Beach.)
        Assert.True(TaiwanHours < 50 && OkinawaNm > 250 && OkinawaNm < 450, $"{TaiwanHours:0} nm off Tsoying, {OkinawaNm:0} nm off White Beach");
        Assert.True(!state.AiSides.Values.SelectMany(a => a.Tasks).OfType<InvasionTask>().Any(), "no AI landing");
        string sitrep = Story.Opening(state, new FixedCatalog()).Text();
        Assert.True(sitrep.Contains("From: COMPACFLT VLADIVOSTOK") && sitrep.Contains("MAIN NAVAL STAFF MOSCOW"), sitrep);
        Assert.True(sitrep.Contains("South Sea Fleet Landing Squadron, 8 battalions aboard, ") && sitrep.Contains(" for Tsoying (about ")
                    && sitrep.Contains("Pacific Fleet Landing Group, 8 battalions aboard, ") && sitrep.Contains(" for White Beach (about "), $"our landings:\n{sitrep}");
        Assert.True(sitrep.Contains("Take Tsoying, then Okinawa.") && sitrep.Contains("war plan of the Main Naval Staff"), "the story's intent and situation");
        Assert.True(state.Feed.Any(m => m.Text.Contains("Our landing groups at sea: South Sea Fleet Landing Squadron for Tsoying; Pacific Fleet Landing Group for White Beach")), "the notice");
        // (No enemy landing claimed, no "captured" bases told as lost.)
        Assert.True(!sitrep.Contains("Landing forces at sea with troops embarked: ") && !sitrep.Contains(" hands: "), sitrep);
    }

    // Red wins with every base outside mainland Australia and Hawaii (Japan, Guam, Port Moresby among them); blue with every base outside
    // the Russian and Chinese mainland (Sakhalin, Hainan, Cam Ranh among them): Pacific 1985's homeland and exemptions.
    public static void VictoryMirrorsTheBlueCampaign()
    {
        CampaignState state = StateFactory.Create(Red, new FixedCatalog());
        List<string> red = Victory.Objectives(state, "red").Select(b => b.id).ToList(), blue = Victory.Objectives(state, "blue").Select(b => b.id).ToList();
        foreach (string id in new[] { "sydney", "darwin", "tindal", "cairns", "williamtown", "amberley", "stirling", "pearl_harbor", "hickam" })
            Assert.True(!red.Contains(id), $"{id} is no objective for red");
        foreach (string id in new[] { "yokosuka", "guam", "port_moresby", "wake", "tsoying", "singapore" })
            Assert.True(red.Contains(id), $"{id} is one for red");
        foreach (string id in new[] { "korsakov", "lingshui", "cam_ranh", "zhoushan", "yulin" })
            Assert.True(blue.Contains(id), $"{id} is one for blue");
        Assert.True(!blue.Contains("vladivostok") && !blue.Contains("shanghai"), "the mainland isn't");
        Assert.True(Red.bases.Where(b => b.homeland).Select(b => b.id).OrderBy(x => x).SequenceEqual(Pacific.bases.Where(b => b.homeland).Select(b => b.id).OrderBy(x => x)), "homeland as in Pacific 1985");
        Assert.True(Red.bases.Where(b => b.notObjectiveFor.Count > 0).Select(b => b.id).OrderBy(x => x).SequenceEqual(new[] { "hickam", "pearl_harbor" }), "Hawaii exempt for red");
        Assert.True(!Victory.Achieved(state, "red") && !Victory.Achieved(state, "blue"), "nobody has won at H-hour");
    }

    // Every blue base puts real land units ashore (the game's files; for an allied nation without its own units, US ones), with room for
    // them on land round it; the allied lists are light: no Nike Hercules on Taiwan, in Korea or the south. (The unit
    // swapped) The RoC's air defence is the Skyguard family's 35 mm guns, which can be destroyed (EveryLandUnitCanBeDestroyed).
    public static void GarrisonsAreRealUnits()
    {
        var sim = NewSim();
        string landUnits = Path.Combine(TestPaths.Units, "land_units");
        foreach (BaseDefinition b in Red.bases.Where(b => b.side == "blue"))
        {
            List<string> units = sim.Invasions.DefendersOf(b);
            Assert.True(units.Count > 0, $"{b.name}: something ashore");
            foreach (string unit in units)
                Assert.True(File.Exists(Path.Combine(landUnits, unit + ".ini")), $"{b.name}: {unit} is the game's");
            int wanted = Invasions.MostDefenders(Red, b);
            Assert.True(Battles.LandSpots(Nav, new GeoPoint(b.lat, b.lon), wanted, out _).Count == wanted, $"{b.name}: room for {wanted}");
        }
        foreach (string unit in Red.ground.garrisons.Values.Concat(Red.ground.airDefence.Values).Concat(Red.ground.troops.Values).SelectMany(l => l))
            Assert.True(File.Exists(Path.Combine(landUnits, ForceDefinition.ParseUnit(unit).Item1 + ".ini")), $"{unit} is the game's");
        foreach (var allied in Allied.Where(a => a.Value != "US"))
        {
            List<string> units = sim.Invasions.DefendersOf(Red.Base(allied.Key));
            Assert.True(!units.Any(u => u.Contains("nike")), $"{allied.Key}: light, {string.Join(", ", units)}");
            Assert.True(sim.Invasions.DefenderNation(Red.Base(allied.Key)) == allied.Value, $"{allied.Key} defended by {allied.Value}'s lists");
        }
        Assert.True(sim.Invasions.DefendersOf(Red.Base("tsoying")).Contains("nato_aaa_gdf"), "the RoC's 35 mm guns");
    }

    // The game takes a land unit as destroyed only when the systems it has lost add up to over 99 % of its damage points (LandUnit's
    // update; a SAM site also with all its radars gone): the Skyguard, 3 hittable of 4, stood for ever with its only weapon wrecked. No campaign may place one.
    public static void EveryLandUnitCanBeDestroyed()
    {
        string landUnits = Path.Combine(TestPaths.Units, "land_units");
        string campaigns = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), ".."));
        var bad = new List<string>();
        foreach (string file in Directory.GetFiles(campaigns, "campaign.json", SearchOption.AllDirectories))
        {
            CampaignDefinition campaign = CampaignDefinition.Load(file);
            if (campaign.ground == null)
                continue;
            foreach (string listed in campaign.ground.garrisons.Values.Concat(campaign.ground.airDefence.Values).Concat(campaign.ground.troops.Values).SelectMany(l => l).Distinct())
            {
                string unit = ForceDefinition.ParseUnit(listed).Item1;
                var (points, hittable) = DamageOf(Path.Combine(landUnits, unit + ".ini"));
                if (points > 0 && hittable <= 0.99 * points)
                    bad.Add($"{Path.GetFileName(Path.GetDirectoryName(file))}: {unit} ({hittable} of {points})");
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // A land unit's damage points, and what its systems with a collider can lose between them (the only ones a hit reaches).
    private static (double Points, double Hittable) DamageOf(string ini)
    {
        double points = 0, hittable = 0, integrity = 0;
        bool collider = false;
        foreach (string raw in File.ReadLines(ini))
        {
            string line = raw.Split(new[] { "//" }, 2, StringSplitOptions.None)[0].Trim();
            if (line.StartsWith("["))
            {
                hittable += collider ? integrity : 0;
                integrity = 0;
                collider = false;
            }
            else if (line.StartsWith("DamagePoints="))
                points = double.Parse(line.Substring(13), System.Globalization.CultureInfo.InvariantCulture);
            else if (line.StartsWith("Integrity="))
                integrity = double.Parse(line.Substring(10), System.Globalization.CultureInfo.InvariantCulture);
            else if (line.StartsWith("Collider="))
                collider = true;
        }
        return (points, hittable + (collider ? integrity : 0));
    }

    // (The first minute: the squadron moved) CVBG Constellation sails from Subic and was at once in contact with the Cam Ranh Squadron, a
    // lone frigate placed 112 nm off, inside a carrier's contact range. It starts more than that and an hour's steaming away, at sea.
    public static void TheCarrierDoesNotSailIntoAFightAtOnce()
    {
        var sim = NewSim();
        TaskForce frigate = sim.State.TaskForces.First(t => t.Name == "Cam Ranh Squadron");
        var subic = new GeoPoint(Red.Base("subic_bay").lat, Red.Base("subic_bay").lon);
        double nm = GeoPoint.DistanceNm(frigate.Position, subic);
        Assert.True(nm > ContactRanges.CarrierContactNm + 60, $"{nm:0} nm from Subic");
        Assert.True(Nav.IsNavigable(frigate.Position), "at sea");
    }

    // A game ini's sections and their Nation lines ("" for none), in order.
    private static List<(string Section, string Nation)> Nations(string path)
    {
        var sections = new List<(string, string)>();
        if (!File.Exists(path))
            return sections;
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Split(new[] { "//", "#" }, StringSplitOptions.None)[0].Trim();
            if (line.StartsWith("[") && line.Contains("]"))
                sections.Add((line.Substring(1, line.IndexOf(']') - 1), ""));
            else if (sections.Count > 0 && line.StartsWith("Nation="))
                sections[sections.Count - 1] = (sections[sections.Count - 1].Item1, line.Substring(7).Trim());
        }
        return sections;
    }

    // The fixed catalogue, with the land units' flags and the aircraft's squadrons as the game's catalogue reads them
    // (land_units/<unit>_variants.ini, aircraft/<unit>_squadrons.ini: each section's Nation).
    internal sealed class LandFlags : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            string path = Path.Combine(TestPaths.Units, "land_units", unitIni + "_variants.ini");
            if (!File.Exists(path))
                return spec;
            spec.Flags.Clear();
            spec.Flags.AddRange(Nations(path).Where(s => s.Section != "General" && s.Nation != "").Select(s => (s.Section, s.Nation)));
            return spec;
        }

        public AircraftSpec Aircraft(string unitIni)
        {
            // (By index, as the game's catalogue and flight deck read them, [Default] then Squadron1 to [General]
            // NumberOfSquadrons; a file's sections can outnumber it, usn_fa-18a's 20 for 9.)
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            string path = Path.Combine(TestPaths.Units, "aircraft", unitIni + "_squadrons.ini");
            var sections = new Dictionary<string, string>();
            foreach (var (section, nation) in Nations(path))
                sections.TryAdd(section, nation);
            int count = File.Exists(path) ? File.ReadLines(path).Select(l => l.Split(new[] { "//", "#" }, StringSplitOptions.None)[0].Trim())
                .Where(l => l.StartsWith("NumberOfSquadrons=")).Select(l => int.TryParse(l.Substring(18), out int n) ? n : 0).FirstOrDefault() : 0;
            if (sections.TryGetValue("Default", out string main))
                spec.Squadrons.Add(("Default", main));
            for (int i = 1; i <= count; i++)
                spec.Squadrons.Add(($"Squadron{i}", sections.TryGetValue($"Squadron{i}", out string nation) ? nation : ""));
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // In a battle off Tsoying its land units stand under the RoC's flag where the game has the RoC's variant (the Skyguard), else as
    // the US's (the M113, the M110: 0.25, the holder's first nation; a random variant of any nation before, a Korean M113 maybe).
    public static void AlliedLandUnitsStandUnderTheirFlagOrTheUs()
    {
        var catalog = new LandFlags();
        var sim = new CampaignSim(StateFactory.Create(Red, catalog), Nav, catalog);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "South Sea Fleet Landing Squadron");
        BaseDefenceTests.Off(sim, group, "tsoying");
        var engagement = new Engagement { Id = 991, Point = group.Position, PlayerSideId = "red", EnemySideId = "blue" };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { group } });
        List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "tsoying").ToList();
        Assert.True(land.Count > 0 && land.All(u => u.SideId == "blue"), $"Tsoying's land units ({land.Count})");
        string Nation(BattleUnit u) => catalog.Ship(u.UnitIni).Flags.FirstOrDefault(f => f.Variant == u.Variant).Nation;
        // The 35 mm guns in the Skyguard's place have neither the RoC's variant nor the US's: their Default, as Singapore's Rapier below.
        Assert.True(land.Any(u => u.UnitIni == "nato_aaa_gdf") && land.Where(u => u.UnitIni == "nato_aaa_gdf").All(u => u.Variant == "Default"), "the RoC's guns stand as their Default");
        Assert.True(land.Where(u => u.UnitIni != "nato_aaa_gdf").All(u => Nation(u) == "US"),
                    "the rest the US's: " + string.Join(", ", land.Select(u => $"{u.UnitIni} {u.Variant} {Nation(u)}")));
        // (A unit with neither the nation's nor the US's, Singapore's Rapier, stands as its Default, never Random.)
        TaskForce south = sim.State.TaskForces.First(t => t.Name == "South China Sea Surface Action Group");
        BaseDefenceTests.Off(sim, south, "singapore");
        BattlePlan off = sim.Battles.Plan(new Engagement { Id = 992, Point = south.Position, PlayerSideId = "red", EnemySideId = "blue" }, new Deployment { TaskForces = { south } });
        List<BattleUnit> singapore = off.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "singapore").ToList();
        Assert.True(singapore.Any(u => u.UnitIni == "raf_rapier_launcher") && singapore.Where(u => u.UnitIni == "raf_rapier_launcher").All(u => u.Variant == "Default")
                    && singapore.All(u => u.Variant != null), "Singapore's: " + string.Join(", ", singapore.Select(u => $"{u.UnitIni} {u.Variant}")));
    }

    // The same rule in Pacific 1985: Darwin's M113s, Australia's with no Australian variant in the game, stand as the
    // US's (a random variant before).
    public static void PacificLandUnitsStandAsTheirSidesFirstNation()
    {
        var catalog = new LandFlags();
        var sim = new CampaignSim(StateFactory.Create(Pacific, catalog), new NavGrid(Heightmap.Load(Pacific.bounds, TestPaths.Heightmap), Pacific.bounds), catalog);
        TaskForce ran = sim.State.TaskForces.First(t => t.Name == "RAN Task Group");
        BaseDefenceTests.Off(sim, ran, "darwin");
        BattlePlan plan = sim.Battles.Plan(new Engagement { Id = 993, Point = ran.Position, PlayerSideId = "blue", EnemySideId = "red" }, new Deployment { TaskForces = { ran } });
        List<BattleUnit> darwin = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "darwin" && u.UnitIni == "usa_apc_m113").ToList();
        Assert.True(darwin.Count > 0 && darwin.All(u => catalog.Ship(u.UnitIni).Flags.FirstOrDefault(f => f.Variant == u.Variant).Nation == "US"),
                    "Darwin's M113s: " + string.Join(", ", darwin.Select(u => u.Variant)));
    }

    // Allied aircraft fly their nation's squadron in a battle (the game's Default livery is the US's): the first of
    // that nation's in the type's _squadrons.ini, written as the game's missions do (SquadronReference=, a field's parked aircraft by
    // squadron); a US one, or any type whose Default is its nation's (all of Pacific 1985's), keeps the Default and writes nothing new.
    public static void AlliedAircraftFlyTheirNationsSquadron()
    {
        var catalog = new LandFlags();
        Assert.True(catalog.Aircraft("usaf_f-5e").SquadronOf("RoC") == "Squadron22" && catalog.Aircraft("usaf_f-5e").SquadronOf("Malaysia") == "Squadron18"
                    && catalog.Aircraft("usaf_f-5e").SquadronOf("Indonesia") == "Squadron14" && catalog.Aircraft("usaf_f-5a").SquadronOf("Philippines") == "Squadron11",
                    "the allies' squadrons");
        Assert.True(catalog.Aircraft("usaf_f-5e").SquadronOf("US") == null && catalog.Aircraft("usaf_f-4e").SquadronOf("US") == null
                    && catalog.Aircraft("usaf_f-5e").SquadronOf("South_Korea") == "Squadron39" && catalog.Aircraft("usaf_f-5e").SquadronOf("Atlantis") == null, "the Default otherwise");
        foreach (ForceDefinition force in Pacific.forces.Where(f => f.type == ForceType.Air))
            foreach (string spec in force.units)
            {
                string unit = ForceDefinition.ParseUnit(spec).Unit;
                Assert.True(catalog.Aircraft(unit).SquadronOf(Pacific.catalogue.FirstOrDefault(e => e.unit == unit && e.side == force.side)?.nation ?? Pacific.Base(force.@base).nation) == null,
                            $"Pacific 1985's {unit} keeps its Default");
            }
        var sim = new CampaignSim(StateFactory.Create(Red, catalog), Nav, catalog);
        Squadron roc = sim.State.Squadrons.First(s => s.Name == "427th TFW (ROCAF)");
        // ((1.0.1, the new starting air forces: the 427th two F-5Es) Two more, so that some stay parked while the pair flies.)
        for (int i = 0; i < 2; i++)
            roc.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_f-5e", Status = AirframeStatus.Ready });
        Assert.True(sim.Air.Prepare(roc, "usaf_f-5e", "AirToAir", 2, "Tiger 1", true, out string refused) != null, refused);
        sim.Advance(sim.State.Now.AddMinutes(30));
        Flight tiger = sim.State.Flights.First(f => f.SquadronId == roc.Id);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "South Sea Fleet Landing Squadron");
        BaseDefenceTests.Off(sim, group, "tsoying");
        var engagement = new Engagement { Id = 994, Point = tiger.Position, PlayerSideId = "red", EnemySideId = "blue" };
        group.Position = sim.Nav.AtSea(GeoPoint.Offset(tiger.Position, 270, 20));
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { group } });
        List<BattleUnit> flight = plan.Units.Where(u => u.Flight == tiger).ToList();
        Assert.True(flight.Count == 2 && flight.All(u => u.Variant == "Squadron22" && u.Nation == "RoC"), $"the flight: {string.Join(", ", flight.Select(u => u.Variant))}");
        sim.Battles.PlaceFields(plan);
        BattleUnit cck = plan.Units.FirstOrDefault(u => u.Kind == BattleUnitKind.Field && u.BaseId == "ching_chuan_kang");
        Assert.True(cck != null && cck.ParkedIds.TryGetValue("usaf_f-5e", out List<int> parked) && parked.Count > 0 && parked.All(id => cck.ParkedSquadrons[id] == "Squadron22"),
                    "Ching Chuan Kang's parked F-5Es");
        string folder = Path.Combine(Path.GetTempPath(), $"dcm_redtide_{Guid.NewGuid():N}");
        try
        {
            string mission = File.ReadAllText(DynamicCampaignMod.Game.Battle.MissionWriter.Write(plan, "test", folder));
            Assert.True(mission.Contains("SquadronReference=Squadron22") && mission.Contains($"usaf_f-5e=Squadron22,{cck.ParkedIds["usaf_f-5e"].Count},{CrewSkills.Key(CrewSkills.Baseline(cck.Nation))}"),
                        "written: the flight's SquadronReference and the field's parked F-5Es");
            Assert.True(!plan.Units.Any(u => u.Kind == BattleUnitKind.Aircraft && u.Flight != tiger && u.Variant != null && u.Nation == "US"), "no US aircraft off its Default");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    // The war plan: Tsoying offered at once, a war-plan capture order with its renown (the Admiralty's multiplier on top); White Beach as
    // soon as Tsoying falls (before its 24 hours); an entry whose base is already ours passed over, and the next offered as it has
    // "fallen"; they take no room from the intelligence orders. Taken while accepted, it is done.
    public static void TheWarPlanIsIssued()
    {
        CampaignSim sim = NewSim();
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        List<AdmiraltyOrder> plan = sim.State.AdmiraltyOrders.Where(o => o.WarPlan != 0).ToList();
        Assert.True(plan.Count == 1 && plan[0].BaseId == "tsoying" && plan[0].Kind == OrderKind.CapturePort && plan[0].Status == OrderStatus.Offered
                    && plan[0].Title == "War plan, Taiwan: take Tsoying" && plan[0].RewardRenown == 100 * Admiralty.RewardMultiplier && plan[0].PenaltyRenown == 30,
                    $"Tsoying at once: {string.Join("; ", plan.Select(o => o.Title))}");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("War plan, Taiwan: take Tsoying")), "told");
        Assert.True(sim.Admiralty.Accept(plan[0]) == null && plan[0].Status == OrderStatus.Active, "accepted");
        TestWorld.Run(sim, TimeSpan.FromHours(1));
        Assert.True(sim.State.AdmiraltyOrders.Count(o => o.WarPlan != 0) == 1, "nothing more before Tsoying falls or a day passes");
        sim.Invasions.Capture(Red.Base("tsoying"), "red", new List<GroundUnit>());
        Assert.True(plan[0].Status == OrderStatus.Completed, $"taken: {plan[0].Status}");
        // (Chinhae taken meanwhile, out of the plan's order: passed over once due, and Subic Bay offered after it.)
        sim.State.BaseOwner["chinhae"] = "red";
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        List<string> offered = sim.State.AdmiraltyOrders.Where(o => o.WarPlan != 0).OrderBy(o => o.WarPlan).Select(o => o.BaseId).ToList();
        Assert.True(offered.SequenceEqual(new[] { "tsoying", "white_beach" }), "White Beach next: " + string.Join(", ", offered));
        sim.Invasions.Capture(Red.Base("white_beach"), "red", new List<GroundUnit>());
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        offered = sim.State.AdmiraltyOrders.Where(o => o.WarPlan != 0).OrderBy(o => o.WarPlan).Select(o => o.BaseId).ToList();
        Assert.True(offered.SequenceEqual(new[] { "tsoying", "white_beach", "subic_bay" }), "Chinhae passed over, Subic Bay next: " + string.Join(", ", offered));
        AdmiraltyOrder subic = sim.State.AdmiraltyOrders.First(o => o.BaseId == "subic_bay" && o.WarPlan != 0);
        Assert.True(subic.Briefing.Contains(sim.Invasions.Required("red", Red.Base("subic_bay")) <= 1 ? "carrying battalions" : "15 battalions") && subic.Title == "War plan, the Philippines: take Subic Bay", subic.Title + ": " + subic.Briefing);
        Assert.True(sim.Admiralty.Standing.Count(o => o.WarPlan != 0) >= 1, "in the Admiralty panel's list");
        // (Pacific 1985 has none.)
        Assert.True(Pacific.warPlan.Count == 0, "Pacific 1985 has no war plan");
    }

    // A war plan entry for the player's own base, or of an unknown side, or of a side nobody plays, or due before the
    // one above it, is refused at load.
    public static void ABadWarPlanIsRefused()
    {
        string text = TestPaths.CampaignForACopy("pacific_1985_red_tide");
        const string Singapore = "{ \"side\": \"red\", \"name\": \"Southeast Asia\", \"target\": \"singapore\", \"hours\": 480,";
        Assert.True(text.Contains(Singapore), "Singapore's entry");
        foreach (string bad in new[]
                 {
                     Singapore.Replace("singapore", "vladivostok"), Singapore.Replace("singapore", "nowhere"),
                     "{ \"side\": \"blue\", \"name\": \"Southeast Asia\", \"target\": \"cam_ranh\", \"hours\": 480,", Singapore.Replace("480", "200"),
                 })
        {
            string path = Path.Combine(Path.GetTempPath(), $"dcm_warplan_{Guid.NewGuid():N}.json");
            File.WriteAllText(path, text.Replace(Singapore, bad));
            try
            {
                CampaignDefinition.Load(path);
                Assert.True(false, $"{bad} accepted");
            }
            catch (InvalidDataException e)
            {
                Assert.True(e.Message.Contains("warPlan"), e.Message);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    // The allied air forces fly their own flags (the catalogue gives the F-5E the US's) and exist only as starting forces: blue's catalogue
    // has no allied nation, so its yards can't order one, and a yard asked for one of them answers without failing.
    public static void TheAlliedAirForcesAreStartingForcesUnderTheirFlags()
    {
        CampaignSim sim = NewSim();
        Squadron roc = sim.State.Squadrons.First(s => s.Name == "427th TFW (ROCAF)"), us = sim.State.Squadrons.First(s => s.Name == "3rd TFW");
        Assert.True(Flags.OfSquadron(sim.State, roc) == "RoC" && Flags.OfSquadron(sim.State, us) == "US", $"{Flags.OfSquadron(sim.State, roc)}, {Flags.OfSquadron(sim.State, us)}");
        Assert.True(sim.State.Squadrons.Where(s => s.Nation != null).Select(s => s.Nation).Distinct().OrderBy(n => n)
                    .SequenceEqual(new[] { "Indonesia", "Malaysia", "Philippines", "RoC" }), "the allies' squadrons");
        PendingFlight pending = sim.Air.Prepare(roc, "usaf_f-5e", "AirToAir", 2, "Tiger 1", true, out string refused);
        Assert.True(pending != null, refused);
        sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(sim.State.Flights.Any(f => f.SquadronId == roc.Id && f.Nation == "RoC"), "its flights too");
        string[] allies = { "RoC", "South_Korea", "Philippines", "Singapore", "Malaysia", "Indonesia" };
        Assert.True(Red.catalogue.All(e => !allies.Contains(e.nation)), "no allied nation in the catalogue");
        Assert.True(!Red.yards.Keys.Any(allies.Contains), "nor yards");
        foreach (string nation in allies)
            Assert.True(sim.Shipyards.YardFor("blue", nation) is BaseDefinition yard && yard.side == "blue" && sim.Shipyards.AirfieldFor(yard, "blue") != null, nation);
        Assert.True(sim.Shipyards.CatalogueOf("blue").All(e => new[] { "US", "Japan", "Australia" }.Contains(e.nation)), "blue orders US, Japanese and Australian units only");
    }

    // The red player's own data: replenishment ships to order (Kazbek, Boris Chilikin), yard choices for its frigates and small ships
    // only, Soviet ranks, no spy ships (the AI's alone), the airways across the front and into Taiwan and the Philippines (war zones from
    // H-hour) closed, and its own texts for every key
    // the code reads.
    public static void TheRedPlayersData()
    {
        foreach (string ship in new[] { "wp_vt_kazbek", "wp_vt_boris_chilikin" })
            Assert.True(Red.replenishment.ContainsKey(ship) && Red.catalogue.Any(e => e.unit == ship && e.side == "red") && Red.values.ContainsKey(ship), ship);
        Assert.True(Red.yardChoices.Keys.All(u => Red.catalogue.Any(e => e.unit == u && e.side == "red"))
                    && Red.yardChoices.Values.All(v => v.Split(',').Select(y => y.Trim()).All(y => Red.Base(y)?.side == "red")), "red's yard choices");
        Assert.True(Red.ranks["red"][0].name == "Kapitan 1-go Ranga" && Red.ranks["red"].Count == 6, "Soviet ranks");
        Assert.True(Red.spyShips == null, "no spy ships");
        // ((0.25.1 TEST 3) No airway suspended any more: the five that were, flown at half their traffic at the front.)
        Assert.True(Red.traffic.airways.All(a => !a.suspended)
                    && new[] { "Hong Kong - Manila", "Honolulu - Guam - Manila", "Seoul - Taipei", "Tokyo - Shanghai - Beijing", "Tokyo - Taipei - Hong Kong" }
                        .All(n => Red.traffic.airways.Any(a => a.name == n)), "airways");
        HashSet<string> read = SingleSideTests.KeysTheCodeReads();
        string missing = string.Join(", ", read.Where(k => !Red.texts.ContainsKey(k)));
        Assert.True(missing == "", "keys Red Tide lacks: " + missing);
        Assert.True(Red.texts.Values.All(t => !t.Contains("Sasebo")), "red's words");
        Assert.True(Red.story.opening.ContainsKey("red") && !Red.story.opening.ContainsKey("blue"), "red's story");
    }

    // 0.25 (aircraft can be delivered to other shipyards, the same
    // as ships): campaign.json "aircraftYards". Red Tide's as its ships': Soviet aircraft Vladivostok then Cam Ranh, Chinese Shanghai
    // then Cam Ranh, each to the field by it, the first by default; the blue AI's US aircraft none. Pacific 1985's: US aircraft Pearl
    // Harbor, Yokosuka, Fleet Base East (Hickam, Atsugi, Williamtown), Pearl Harbor's by default; Japanese and Australian aircraft none.
    public static void AircraftPickTheirYardAsShipsDo()
    {
        Assert.True(Red.aircraftYards.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(new[] { "China", "Soviet" })
                    && Red.aircraftYards.Values.All(v => v.Split(',').Select(y => y.Trim()).All(y => Red.Base(y)?.side == "red")), "red's aircraft yards");
        Assert.True(Pacific.aircraftYards.Keys.SequenceEqual(new[] { "US" }), "Pacific 1985: US aircraft only");
        CatalogueEntry Of(CampaignDefinition c, string side, string nation) => c.catalogue.FirstOrDefault(e => e.side == side && e.nation == nation && e.aircraft);
        // (Rework A: aircraft join at ANY airfield of the side away from the front, the field by the nation's yard first; the
        // "aircraftYards" lists above are kept in the data, checked at load, but no longer read for delivery.)
        List<string> Fields(CampaignSim sim, CatalogueEntry e) => sim.Shipyards.ChoiceYards(e).Select(y => y.id).ToList();

        CampaignSim red = NewSim();
        CatalogueEntry soviet = Of(Red, "red", "Soviet"), chinese = Of(Red, "red", "China");
        Assert.True(Fields(red, soviet)[0] == "knevichi" && Fields(red, soviet).Contains("cam_ranh_ab") && Fields(red, soviet).Contains("dachang"), "Soviet: " + string.Join(",", Fields(red, soviet)));
        Assert.True(Fields(red, chinese)[0] == "dachang" && Fields(red, chinese).Contains("cam_ranh_ab"), "Chinese: " + string.Join(",", Fields(red, chinese)));
        Assert.True(red.State.Definition.bases.Where(b => Fields(red, soviet).Contains(b.id)).All(b => b.kind == BaseKind.AirBase && red.State.OwnerOf(b.id) == "red"), "red's airfields only");
        Assert.True(red.Shipyards.JoinsAt(soviet, null).id == "knevichi" && red.Shipyards.JoinsAt(chinese, null).id == "dachang", "the first yard's field by default, as before");
        Assert.True(red.Shipyards.ChoiceYards(Of(Red, "blue", "US")).Count == 0, "the AI's US aircraft: none");

        var catalog = new FixedCatalog();
        var pacific = new CampaignSim(StateFactory.Create(Pacific, catalog), Nav, catalog);
        CatalogueEntry us = Of(Pacific, "blue", "US");
        // ((Rework F3b-2) Under the depot chain the player picks a fleet: its airfield is where the aircraft join, the fleet of its yard first.)
        Assert.True(Fields(pacific, us).SequenceEqual(new[] { "hickam", "atsugi", "andersen", "tindal" }), "US, the fleets' airfields: " + string.Join(",", Fields(pacific, us)));
        Assert.True(pacific.Shipyards.JoinsAt(us, null).id == "hickam", "Hickam by default, as before");
        foreach (string nation in new[] { "Japan", "Australia" })
            Assert.True(Of(Pacific, "blue", nation) is not CatalogueEntry e || Fields(pacific, e)[0] == SupplyChain.JoinOf(pacific.State, "blue", SupplyChain.FleetOf(pacific.State, "blue", pacific.Shipyards.YardFor(e)), true).id, nation + ": its yard's fleet's field first");
    }

    // An order made ready now and delivered where it is due (Shipyards.Deliver, as Update does).
    private static Squadron DeliverNow(CampaignSim sim, CatalogueEntry entry, string yardId)
    {
        sim.State.Points[entry.side] = 100000;
        Assert.True(sim.Shipyards.Order(entry, yardId: yardId) == null, $"{entry.unit} ordered for {yardId}");
        BuildOrder order = sim.State.BuildOrders.Last();
        order.Days = 0;
        BaseDefinition field = sim.Shipyards.YardFor(order);
        Assert.True(sim.Shipyards.Deliver(order, field.id) == null, $"{entry.unit} delivered at {field.id}");
        return sim.State.Squadrons.Last(s => s.BaseId == field.id && s.Airframes.Any(a => a.UnitIni == entry.unit));
    }

    // (0.25, carrier air item 4) Aircraft delivered to another nation's field fly their own flag: Chinese aircraft
    // picked for Cam Ranh don't fill the emptied Soviet "Cam Ranh Air Group" (a squadron of their own, China's), while Soviet ones still
    // do; Pacific 1985's US aircraft picked for the Australian Fleet ((Rework F3b-2) its airfield) land at RAAF Tindal under the US flag.
    public static void AircraftAtAnotherNationsFieldFlyTheirOwnFlag()
    {
        CampaignSim red = NewSim();
        Squadron airGroup = red.State.Squadrons.Single(s => s.Name == "Cam Ranh Air Group");
        airGroup.Airframes.Clear();
        CatalogueEntry chinese = Red.catalogue.First(e => e.side == "red" && e.nation == "China" && e.aircraft && e.tier == 0);
        // (Rework A: the field itself is picked now, not the yard by it.)
        Squadron joined = DeliverNow(red, chinese, "cam_ranh_ab");
        Assert.True(joined != airGroup && joined.BaseId == "cam_ranh_ab" && joined.Nation == "China" && Flags.OfSquadron(red.State, joined) == "China"
                    && airGroup.Airframes.Count == 0, $"Chinese aircraft in a squadron of their own ({joined.Name}, {joined.Nation})");
        string[] there = { "wp_tu-16k", "wp_tu-142m" };
        CatalogueEntry soviet = Red.catalogue.First(e => e.side == "red" && e.nation == "Soviet" && e.aircraft && e.tier == 0 && !there.Contains(e.unit));
        Assert.True(DeliverNow(red, soviet, "cam_ranh_ab") == airGroup, "Soviet aircraft fill the emptied Soviet group");

        var catalog = new FixedCatalog();
        var pacific = new CampaignSim(StateFactory.Create(Pacific, catalog), Nav, catalog);
        CatalogueEntry phantom = Pacific.catalogue.First(e => e.unit == "usaf_f-4e" && e.side == "blue");
        Squadron atTindal = DeliverNow(pacific, phantom, "tindal");
        Assert.True(atTindal.BaseId == "tindal" && Flags.OfSquadron(pacific.State, atTindal) == "US", $"US at Tindal under the US flag ({atTindal.Nation})");
    }

    // A bad "aircraftYards" entry is refused at load: an airfield, another side's base, an unknown base, a nation of no side, an empty list.
    public static void BadAircraftYardsAreRefused()
    {
        string text = TestPaths.CampaignForACopy("pacific_1985_red_tide");
        const string Good = "\"aircraftYards\": { \"Soviet\": \"vladivostok, cam_ranh\", \"China\": \"shanghai, cam_ranh\" }";
        Assert.True(text.Contains(Good), "Red Tide's entry");
        foreach (string bad in new[]
                 {
                     Good.Replace("vladivostok", "knevichi"), Good.Replace("shanghai", "pearl_harbor"), Good.Replace("shanghai", "nowhere"),
                     Good.Replace("\"Soviet\"", "\"Narnia\""), Good.Replace("\"shanghai, cam_ranh\"", "\"\""),
                 })
        {
            string path = Path.Combine(Path.GetTempPath(), $"dcm_aircraftyards_{Guid.NewGuid():N}.json");
            File.WriteAllText(path, text.Replace(Good, bad));
            try
            {
                CampaignDefinition.Load(path);
                Assert.True(false, $"{bad} accepted");
            }
            catch (InvalidDataException e)
            {
                Assert.True(e.Message.Contains("aircraftYards"), e.Message);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    // The blue AI's standing patrols are its own now (a few: two submarines and a Japanese flotilla), not inert as the player's side's: the
    // submarines take theirs at once; the flotilla takes its patrol when the AI has nothing else for it (a standing patrol yields to its
    // other tasks: at H-hour it calls the flotilla in as an escort, the war footing package C is to hold back).
    // The same patrol is inert for the player's side: Pacific 1985's Escort Flotilla 2 (blue played) gets
    // none, and Red Tide's red bastion patrols (red played) none; Red Tide's blue SSNs patrol exactly their campaign.json points, and the
    // flotilla, once the AI has no other task for it, takes its own.
    public static void BluePatrolsAreTheAis()
    {
        CampaignSim sim = NewSim();
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        foreach (PatrolDefinition patrol in Red.patrols.Where(p => Red.forces.First(f => f.name == p.force).side == "blue"))
        {
            TaskForce group = sim.State.TaskForces.First(t => t.Name == patrol.force);
            AiTask task = sim.AI.Memory("blue").TaskOf(group.Id);
            if (group.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)))
                Assert.True(task is PatrolTask p && p.Points.Select(x => (x.Lat, x.Lon)).SequenceEqual(patrol.points.Select(x => (x[0], x[1]))), $"{patrol.force}: its patrol");
            else
                Assert.True(task != null, $"{patrol.force}: a task of the AI's");
        }
        foreach (PatrolDefinition patrol in Red.patrols.Where(p => Red.forces.First(f => f.name == p.force).side == "red"))
            Assert.True(sim.AI.Memory("red").TaskOf(sim.State.TaskForces.First(t => t.Name == patrol.force).Id) == null, $"{patrol.force}: inert, the player's");
        // (The flotilla on its own: its AI task dropped, no landing to escort and no enemy at sea to meet, its standing patrol is assigned.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.State.Flights.RemoveAll(f => f.SideId == "red");
        sim.State.IntelOf("blue").Contacts.Clear();
        // ((0.25) Nor a submarine lead to search (SOSUS): with the Novorossiysk Group at Cam Ranh, the flotilla was the group free to hunt one.)
        sim.AI.Memory("blue").SubLeads.Clear();
        sim.AI.Memory("blue").Tasks.RemoveAll(t => t is LaneTask { Kind: LaneTask.Hunt });
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        foreach (TaskForce landing in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Ships.Any(s => Red.ground.lift.ContainsKey(s.UnitIni))).ToList())
            sim.State.TaskForces.Remove(landing);
        sim.AI.Memory("blue").Tasks.RemoveAll(t => t.MoverId == flotilla.Id);
        sim.AI.Memory("blue").NextPlan = sim.State.Now;
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        Assert.True(sim.AI.Memory("blue").TaskOf(flotilla.Id) is PatrolTask, $"Escort Flotilla 2: {sim.AI.Memory("blue").TaskOf(flotilla.Id)?.Describe(sim.State) ?? "no task"}");
        CampaignSim pacific = new CampaignSim(StateFactory.Create(Pacific, new FixedCatalog()), new NavGrid(Heightmap.Load(Pacific.bounds, TestPaths.Heightmap), Pacific.bounds), new FixedCatalog());
        pacific.Advance(pacific.State.Now.AddMinutes(1));
        Assert.True(pacific.AI.Memory("blue").TaskOf(pacific.State.TaskForces.First(t => t.Name == "Escort Flotilla 2").Id) == null, "Pacific 1985's: inert");
    }

    // The war plan never doubles another capture order (both were paid for one capture): with an operation's capture phase
    // on White Beach pending, the plan's White Beach waits, unmarked, until it closes; the Amphibious operation leaves the plan's bases to
    // it; one capture pays once.
    public static void TheWarPlanNeverDoublesAnOrder()
    {
        CampaignSim sim = NewSim();
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        var phase = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "red", Kind = OrderKind.CapturePort, BaseId = "white_beach", Status = OrderStatus.Pending,
                                         OperationId = 12345, Title = "test phase", RewardPoints = 7, RewardRenown = 7 };
        sim.State.AdmiraltyOrders.Add(phase);
        sim.Invasions.Capture(Red.Base("tsoying"), "red", new List<GroundUnit>());
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.WarPlan == 2) && !sim.State.WarPlanDealtWith.Contains(Red.warPlan[1].Key), "White Beach waits while the phase is open");
        phase.Status = OrderStatus.Cancelled;
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        AdmiraltyOrder okinawa = sim.State.AdmiraltyOrders.FirstOrDefault(o => o.WarPlan == 2);
        Assert.True(okinawa != null && okinawa.Status == OrderStatus.Offered, "then offered");
        Assert.True(sim.Admiralty.Accept(okinawa) == null, "accepted");
        // (No operation on a base the plan holds: White Beach under way, Chinhae, Subic Bay and Singapore not yet due.)
        for (int i = 0; i < 4; i++)
            if (sim.Admiralty.OfferOperation("red", OperationTemplate.Amphibious) is AdmiraltyOperation operation)
                Assert.True(sim.Admiralty.PhasesOf(operation).All(p => !new[] { "white_beach", "chinhae", "subic_bay", "singapore" }.Contains(p.BaseId)),
                            $"the operation's: {string.Join(", ", sim.Admiralty.PhasesOf(operation).Select(p => p.BaseId))}");
        int points = sim.State.PointsOf("red"), renown = sim.State.RenownOf("red");
        sim.Invasions.Capture(Red.Base("white_beach"), "red", new List<GroundUnit>());
        Assert.True(okinawa.Status == OrderStatus.Completed && sim.State.PointsOf("red") - points == okinawa.RewardPoints && sim.State.RenownOf("red") - renown == okinawa.RewardRenown,
                    $"paid once: {sim.State.PointsOf("red") - points} points, {sim.State.RenownOf("red") - renown} renown");
        Assert.True(sim.State.AdmiraltyOrders.Count(o => o.BaseId == "white_beach" && o.Status == OrderStatus.Completed) == 1, "one order done");
    }

    // Only a capture order holds the plan back: a raid on shipping bound for White Beach and a blockade of it, both under
    // way, don't delay the plan's White Beach order.
    public static void ARaidOrBlockadeDoesntHoldThePlanBack()
    {
        CampaignSim sim = NewSim();
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        foreach (OrderKind kind in new[] { OrderKind.Interdict, OrderKind.Blockade })
            sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "red", Kind = kind, BaseId = "white_beach", Status = OrderStatus.Active, Title = $"test {kind}",
                Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(5), DurationHours = 120, Required = 24,
                Area = sim.State.Position(Red.Base("white_beach")), AreaNm = 50,
            });
        sim.Invasions.Capture(Red.Base("tsoying"), "red", new List<GroundUnit>());
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        Assert.True(sim.State.AdmiraltyOrders.Any(o => o.WarPlan == 2 && o.Status == OrderStatus.Offered) && sim.State.WarPlanDealtWith.Contains(Red.warPlan[1].Key),
                    "White Beach offered beside the raid and the blockade");
    }

    // An entry comes once: declined, it isn't offered again; accepted and failed at its deadline, it costs its penalty; a base taken and
    // retaken by the enemy before the next update doesn't bring the next entry early; another side's entries are ignored.
    public static void TheWarPlansEntriesComeOnce()
    {
        CampaignDefinition red = CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
        red.warPlan.Add(new WarPlanEntry { side = "blue", target = "vladivostok", hours = 0, days = 4, points = 1, renown = 1 });
        var sim = new CampaignSim(StateFactory.Create(red, new FixedCatalog()), Nav, new FixedCatalog());
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.BaseId == "vladivostok"), "blue's entry ignored");
        AdmiraltyOrder taiwan = sim.State.AdmiraltyOrders.Single(o => o.WarPlan == 1);
        Assert.True(sim.Admiralty.Decline(taiwan) == null && taiwan.Status == OrderStatus.Declined, "declined");
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(sim.State.AdmiraltyOrders.Count(o => o.WarPlan == 1) == 1, "not offered again");
        // (Tsoying taken, then lost again before the next look: White Beach waits for its 24 hours.)
        sim.Invasions.Capture(Red.Base("tsoying"), "red", new List<GroundUnit>());
        sim.Invasions.Capture(Red.Base("tsoying"), "blue", new List<GroundUnit>());
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.WarPlan == 2), "no White Beach early");
        while (sim.State.Now < red.start.AddHours(24.2))
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(30));
        }
        AdmiraltyOrder okinawa = sim.State.AdmiraltyOrders.Single(o => o.WarPlan == 2);
        Assert.True(sim.Admiralty.Accept(okinawa) == null, "White Beach at 24 hours, accepted");
        sim.State.Renown["red"] = 500;
        okinawa.Deadline = sim.State.Now;
        TestWorld.Pass(sim);
        sim.State.PendingMerge = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(okinawa.Status == OrderStatus.Failed && sim.State.RenownOf("red") == 500 - okinawa.PenaltyRenown && okinawa.PenaltyRenown == 30,
                    $"failed: {okinawa.Status}, renown {sim.State.RenownOf("red")}");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.AdmiraltyOrders.Count(o => o.WarPlan == 2) == 1, "nor offered again");
    }

    // A Red Tide save an hour in reads back as it was: the war plan's entries dealt with, its orders, the allied squadrons' flags.
    public static void ARedTideSaveReadsBack()
    {
        CampaignSim sim = NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        var header = new CampaignSave.Header { CampaignId = Red.Id, CampaignName = Red.name, Name = "Test", SavedAt = new DateTime(2026, 10, 13), CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, Red, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.WarPlanDealtWith.SetEquals(sim.State.WarPlanDealtWith) && loaded.WarPlanDealtWith.Contains("red/tsoying/Taiwan"), "the entries dealt with");
        Assert.True(loaded.AdmiraltyOrders.Single(o => o.WarPlan == 1).WarPlanKey == "red/tsoying/Taiwan", "its order's entry, by key");
        Assert.True(loaded.AdmiraltyOrders.Single(o => o.WarPlan == 1).BaseId == "tsoying", "the war plan's order");
        Assert.True(loaded.Squadrons.First(s => s.Name == "427th TFW (ROCAF)").Nation == "RoC" && Flags.OfSquadron(loaded, loaded.Squadrons.First(s => s.Name == "427th TFW (ROCAF)")) == "RoC", "the allies' flags");
        // (A station's -0.0 reads back as 0.0, a Json.NET round trip that is no change.)
        string Same(string json) => System.Text.RegularExpressions.Regex.Replace(json, @":-0\.0([,}])", ":0.0$1");
        Assert.True(Same(CampaignSave.Write(loaded, header)) == Same(saved), "saved again: the same");
    }

    // AI-ordered aircraft never join an allied squadron: a US F-5E delivered at Ching Chuan Kang forms a squadron of
    // its own beside the RoC's (0.25, carrier air item 4: under the US flag, its Nation set, the field being Taiwan's).
    // ((1.0.1, the squadron rule for every side, the AI's too) The AI's side (blue here, red played)
    // keeps one squadron a type at a field as the player's does: the US F-5Es join the RoC's squadron of the type, each under the US flag
    // (Airframe.Nation), as an ally's aircraft in the player's squadron; no second F-5E squadron there.)
    public static void OrderedAircraftDontJoinAnAlliedSquadron()
    {
        CampaignSim sim = NewSim();
        Squadron roc = sim.State.Squadrons.First(s => s.Name == "427th TFW (ROCAF)");
        int before = roc.Airframes.Count;
        var deliver = typeof(Shipyards).GetMethod("DeliverAircraft", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        deliver.Invoke(sim.Shipyards, new object[] { new BuildOrder { SideId = "blue", Nation = "US", UnitIni = "usaf_f-5e", Count = 4, Aircraft = true }, Red.Base("ching_chuan_kang") });
        Assert.True(roc.Airframes.Count == before + 4 && roc.Airframes.Count(a => SquadronRule.NationOf(sim.State, roc, a) == "US") == 4
                    && roc.Airframes.Count(a => SquadronRule.NationOf(sim.State, roc, a) == "RoC") == before, "into the RoC's squadron of the type, each under its own flag");
        Assert.True(sim.State.Squadrons.Count(s => s.BaseId == "ching_chuan_kang" && s.SideId == "blue" && s.Airframes.Any(a => a.UnitIni == "usaf_f-5e")) == 1, "one F-5E squadron there");
    }

    // Two and a half days as red, headless, every contact passed over: no exception, both sides still in the war.
    public static void AShortRunAsRedRaisesNothing()
    {
        CampaignSim sim = NewSim();
        DateTime until = sim.State.Now.AddDays(2.5);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.Now >= until, "ran to the end");
        Assert.True(sim.State.TaskForces.Any(t => t.SideId == "red") && sim.State.TaskForces.Any(t => t.SideId == "blue"), "both sides afloat");
        Assert.True(sim.State.AdmiraltyOrders.Any(o => o.WarPlan == 1) && sim.State.AdmiraltyOrders.Any(o => o.WarPlan == 2), "Tsoying and, a day in, White Beach offered");
    }
}
