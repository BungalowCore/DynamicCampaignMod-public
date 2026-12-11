using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The real campaign's historical start (0.17): the forces of mid-1985, most in port and a few at sea, named as the game
// names its hulls, Red not yet playable.
internal static class HistoricalStartTests
{
    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    // ((1.0.1, game master takeover, package 1) The old commander's passes the game master's own round never calls (submarine barriers and
    // blockades, boxes off captured ports, lone ships sailing to join): their tests ask for a copy of the campaign with "gameMaster": false, the
    // old round, as a side the game master does not own.) ((Package 3, row 31) So do the doctrine's (the groups it forms in port): on a side the game
    // master owns it only mends.)
    private static CampaignDefinition _oldRound;
    private static CampaignDefinition OldRound => _oldRound ??= OldRoundOf();

    private static CampaignDefinition OldRoundOf()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.ai.gameMaster = false;
        return definition;
    }
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap), Real.bounds);

    // The fixed catalogue, but with the game's named hulls, as the game's UnitCatalog gives them: its variants' names
    // (language_en/vessel_names.ini) of the class's nation, those in service in 1985 if any are.
    internal sealed class GameHulls : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        private static Dictionary<string, List<(string Variant, string Name, string Short)>> _hulls;
        // ((Rework A4) The campaign's year: those in service then, as the game's UnitCatalog takes them; Atlantic 1972's for its caps.)
        private readonly int _year;

        public GameHulls(int year = 1985) => _year = year;

        // ((Test speed) Each class's spec made once, as the game's UnitCatalog caches it: made anew each call, it read
        // the variants' .ini files twice, 8 s an AI round on the real campaign. No test changes a spec it is given.)
        private readonly Dictionary<string, ShipSpec> _specs = new Dictionary<string, ShipSpec>();

        public ShipSpec Ship(string unitIni)
        {
            if (unitIni != null && _specs.TryGetValue(unitIni, out ShipSpec known))
                return known;
            ShipSpec made = Make(unitIni);
            if (unitIni != null)
                _specs[unitIni] = made;
            return made;
        }

        private ShipSpec Make(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            // (0.23.1) The real campaign's prices, as the game's catalogue gives them (campaign.json "values").
            spec.Value = Real.values.TryGetValue(unitIni, out double value) ? value : 0;
            spec.Hulls.Clear();
            spec.Hulls.AddRange(Hulls(unitIni, _year));
            // ((Rework A4) Every year's, as UnitCatalog's ShipSpec.AllHulls.)
            spec.AllHulls.Clear();
            spec.AllHulls.AddRange(Hulls(unitIni, 0));
            // (The flag each variant flies, as the game's catalogue reads it: Core/Sim/Flags.)
            spec.Flags.Clear();
            spec.Flags.AddRange(Nations(unitIni));
            // (The game's displacement and roles, as the game's catalogue reads them: the AI's doctrine sorts ships by them.)
            var (tonnes, roles) = Physics(unitIni);
            if (tonnes > 0)
                spec.DisplacementT = tonnes;
            if (roles != null)
            {
                spec.Roles.Clear();
                spec.Roles.AddRange(roles);
            }
            return spec;
        }

        private static readonly Dictionary<string, List<(string, string)>> _nations = new Dictionary<string, List<(string, string)>>();

        private static List<(string, string)> Nations(string unitIni) =>
            _nations.TryGetValue(unitIni, out var known) ? known
                : _nations[unitIni] = ReadVariants(unitIni).Where(v => !string.IsNullOrEmpty(v.Value.Item3)).Select(v => (v.Key, v.Value.Item3)).ToList();

        private static readonly Dictionary<string, (double, List<string>)> _physics = new Dictionary<string, (double, List<string>)>();

        // A vessel ini's displacement and roles (read once).
        private static (double Tonnes, List<string> Roles) Physics(string unitIni)
        {
            if (_physics.TryGetValue(unitIni, out var known))
                return known;
            double tonnes = 0;
            List<string> roles = null;
            string ini = Path.Combine(TestPaths.Units, "vessels", unitIni + ".ini");
            if (File.Exists(ini))
                foreach (string raw in File.ReadLines(ini))
                {
                    string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
                    if (line.StartsWith("Displacement=") && double.TryParse(line.Substring(13), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double t))
                        tonnes = t;
                    else if (line.StartsWith("Role=") && roles == null)
                        roles = line.Substring(5).Split(',').Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
                }
            return _physics[unitIni] = (tonnes, roles);
        }

        // (Year 0: all of them, whatever their years.)
        private static List<(string, string, string)> Hulls(string unitIni, int year)
        {
            _hulls ??= ReadNames();
            if (!_hulls.TryGetValue(unitIni, out var all))
                return new List<(string, string, string)>();
            Dictionary<string, (int From, int To, string Nation)> variants = ReadVariants(unitIni);
            string nation = variants.TryGetValue("Default", out var main) ? main.Nation : "";
            var named = all.Where(h => !variants.TryGetValue(h.Variant, out var v) || string.IsNullOrEmpty(v.Nation) || string.IsNullOrEmpty(nation) || v.Nation == nation).ToList();
            bool InService((string Variant, string, string) h) => !variants.TryGetValue(h.Variant, out var v) || (v.From <= 0 || v.From <= year) && (v.To <= 0 || v.To >= year);
            if (year > 0 && named.Any(InService))
                named = named.Where(InService).ToList();
            var seen = new HashSet<string>();
            return named.Where(h => seen.Add(h.Name)).Select(h => (h.Variant, h.Name, h.Short)).ToList();
        }

        private static Dictionary<string, List<(string Variant, string Name, string Short)>> ReadNames()
        {
            var names = new Dictionary<string, List<(string, string, string)>>();
            List<(string, string, string)> current = null;
            foreach (string raw in File.ReadLines(Path.Combine(TestPaths.Units, "language_en", "vessel_names.ini")))
            {
                string line = raw.Trim().TrimStart('﻿');
                if (line.StartsWith("["))
                {
                    names[line.Trim('[', ']')] = current = new List<(string, string, string)>();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (current == null || eq < 0 || !line.StartsWith("Variant"))
                    continue;
                string[] parts = line.Substring(eq + 1).Split(',');
                string name = parts[0].Trim();
                current.Add((line.Substring(0, eq), name, parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : name));
            }
            return names;
        }

        private static Dictionary<string, (int, int, string)> ReadVariants(string unitIni)
        {
            var variants = new Dictionary<string, (int, int, string)>();
            string path = Path.Combine(TestPaths.Units, "vessels", unitIni + "_variants.ini");
            if (!File.Exists(path))
                return variants;
            string section = null;
            int from = 0, to = 0;
            string nation = "";
            void Close()
            {
                if (section != null)
                    variants[section] = (from, to, nation);
            }
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
                if (line.StartsWith("["))
                {
                    Close();
                    // (The header up to its first ']': "[Variant6]  #Odarennyy" carries a comment; trimmed whole it was never a variant's
                    // key, so no service dates were found and every hull counted as in service.)
                    int close = line.IndexOf(']');
                    section = (close > 0 ? line.Substring(1, close - 1) : line.Trim('[', ']')).Trim();
                    from = to = 0;
                    nation = "";
                }
                else if (line.StartsWith("ServiceDate="))
                {
                    string[] years = line.Substring(12).Split('|');
                    int.TryParse(years[0].Trim(), out from);
                    if (years.Length > 1)
                        int.TryParse(years[1].Trim(), out to);
                }
                else if (line.StartsWith("Nation="))
                    nation = line.Substring(7).Trim();
            }
            Close();
            return variants;
        }

        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            spec.Value = Real.values.TryGetValue(unitIni, out double value) ? value : 0;
            return spec;
        }
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // (0.22 R4: warships and landing ships, not the replenishment ships blue starts with: a few supply ships added for the blue side.)
    private static int Ships(string side) => Real.forces.Where(f => f.side == side && f.type == ForceType.Surface)
        .Sum(f => f.units.Sum(u => ForceDefinition.ParseUnit(u) is var (unit, count) && !Real.replenishment.ContainsKey(unit) ? count : 0));

    // (0.22 R4: about 25 Soviet small ships added, spread out in China and in the south so that they can perform
    // coastal patrol) Red's coastal patrol groups of Soviet small combatants, in port at the start.
    private static readonly string[] SmallCombatants = { "wp_ptg_tarantul_re", "wp_ptg_osa1", "wp_pt_turya", "wp_pt_stenka", "wp_pt_shershen", "wp_skr_petya2" };

    private static bool Coastal(ForceDefinition f) => f.side == "red" && f.units.All(u => SmallCombatants.Contains(ForceDefinition.ParseUnit(u).Unit));

    // Allied core ~30-35 ships, and Pearl Harbor's surface action group and two Sturgeons (0.19.1), two LSTs at Darwin and two Hatsuyukis (0.20); Red, as
    // in 1985, larger (65 since 0.20: the Soviet Pacific Fleet and a PLAN share; 83 since 0.22: ships
    // only increased, by 28%, two surface action groups and four landing ships in the south among them, the aircraft as they were; 108 since R4:
    // about 25 Soviet small ships added; and blue's three replenishment ships, 2 at Darwin and one at Pearl, aside;
    // 120 since 0.25.0's follow-ups: a surface action group and two submarines off Java against Darwin, four more submarine pairs far
    // out in the Pacific, the Kamchatka Flotilla's two surface ships taken off).
    public static void FleetsAreTheirHistoricalSize()
    {
        // ((Game 0.9: Taiwan and Australian frigates) And Australia's five River-class destroyer escorts, on the Ikara Leander's hull: 49.)
        Assert.InRange(Ships("blue"), 47, 51, "Allied ships");
        // ((1.0.1 rq-data) And the cruiser Admiral Senyavin with the Pacific Fleet Surface Group: 121.) ((1.0.1 package 7: SSBNs
        // removed, their escort kept) The two Delta IIIs gone: 119.) ((1.0.4: red's ocean presence, as drawn, about
        // half) Ten of red's boats out in the ocean gone: 109.)
        Assert.InRange(Ships("red"), 109, 109, "Red ships");
        Assert.True(Real.forces.Where(Coastal).Sum(f => f.units.Sum(u => ForceDefinition.ParseUnit(u).Count)) == 25, "25 of them small combatants");
        Assert.True(Real.forces.Count(f => f.side == "blue" && f.units.Any(u => Real.replenishment.ContainsKey(ForceDefinition.ParseUnit(u).Unit))) == 2, "blue's two replenishment groups");
        int Aircraft(string side) => Real.forces.Where(f => f.side == side && f.type == ForceType.Air).Sum(f => f.units.Sum(u => ForceDefinition.ParseUnit(u).Count));
        // ((1.0.1, the new starting air forces, about a third: the Soviets' 108 now 37) The new numbers.)
        Assert.True(Aircraft("red") == 37, $"red's aircraft as the data sets them ({Aircraft("red")})");
        // The south's (0.22: more red ships in the south): two surface action groups and four landing ships
        // at Cam Ranh and Subic Bay.
        List<ForceDefinition> south = Real.forces.Where(f => f.side == "red" && f.type == ForceType.Surface && (f.@base == "cam_ranh" || f.@base == "subic_bay")).ToList();
        int lift = south.Sum(f => f.units.Sum(u => ForceDefinition.ParseUnit(u) is var (unit, count) && Real.ground.lift.TryGetValue(unit, out int n) && n > 0 ? count : 0));
        Assert.True(lift == 4 && south.Count(f => f.name.Contains("Surface Action Group")) == 2, $"the south: {lift} landing ships, {string.Join(", ", south.Select(f => f.name))}");
        // (The coastal patrol groups Soviet wherever they are based.)
        int soviet = Real.forces.Where(f => f.side == "red" && f.type == ForceType.Surface && (Real.Base(f.@base).nation == "Soviet" || Coastal(f))).Sum(f => f.units.Sum(u => ForceDefinition.ParseUnit(u).Count));
        Assert.True(soviet > Ships("red") / 2, $"mostly Soviet ({soviet})");
        // (Squadrons at the game's usual scale: 2-12 aircraft each.)
        Assert.True(Real.forces.Where(f => f.type == ForceType.Air).All(f => f.units.Sum(u => ForceDefinition.ParseUnit(u).Count) <= 12), "no squadron over 12");
    }

    // Every unit is one of the game's (its file under vessels/ or aircraft/), or a ground template.
    public static void EveryUnitIsTheGames()
    {
        var missing = new List<string>();
        foreach (ForceDefinition force in Real.forces.Where(f => f.type != ForceType.Ground))
            foreach (string spec in force.units)
            {
                string unit = ForceDefinition.ParseUnit(spec).Unit;
                if (!new[] { "vessels", "aircraft" }.Any(d => File.Exists(Path.Combine(TestPaths.Units, d, unit + ".ini"))))
                    missing.Add($"{force.name}: {unit}");
            }
        Assert.True(missing.Count == 0, "not in the game: " + string.Join(", ", missing));
    }

    // Every ship campaign.json names is one of the game's hulls of its class in service in 1985, but for those the game
    // hasn't got (USS Midway on a Kitty Hawk-class hull, Shirane and Kurama on Haruna-class hulls; (game 0.9) Australia's five
    // River-class destroyer escorts on the Ikara Leander's); no name twice.
    public static void EveryNamedShipIsTheGames()
    {
        CampaignState state = StateFactory.Create(Real, new GameHulls());
        List<Hull> ships = state.TaskForces.SelectMany(t => t.Ships).ToList();
        // ((Rework A4) Not the real hulls our lists give the unnamed ones, hull_names.json: the Grisha IIIs of 1985 the game lacks.)
        var renamed = ships.Where(s => s.Renamed && !(Real.hullNames?.For(s.UnitIni, null)?.Contains(s.Name) ?? false)).Select(s => s.Name).OrderBy(n => n).ToList();
        Assert.True(renamed.SequenceEqual(new[] { "Kurama DDH-144", "Midway CV-41", "Parramatta DE-46", "Shirane DDH-143", "Stuart DE-48", "Swan DE-50", "Torrens DE-53", "Yarra DE-45" }),
                    "renamed: " + string.Join(", ", renamed));
        Assert.True(ships.Where(s => s.Renamed).All(s => s.Variant == null), "renamed ships take no hull of the game's");
        foreach (var side in state.TaskForces.GroupBy(t => t.SideId))
        {
            var twice = side.SelectMany(t => t.Ships).GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(twice.Count == 0, $"{side.Key}: named twice: {string.Join(", ", twice)}");
        }
        Hull kirk = ships.Single(s => s.Name == "Kirk FF-1087");
        Assert.True(!kirk.Renamed && kirk.Variant == "Variant36", $"Kirk her own hull ({kirk.Variant})");
    }

    // A ship built later never takes a hull whose name is afloat already (a Kynda for Red: neither Fokin nor Varyag).
    public static void LaterShipsTakeFreeNames()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(Real, catalog);
        var kynda = new Hull { Id = state.NextShipId(), UnitIni = "wp_rkr_kynda" };
        Shipyards.NameHull(state, catalog, kynda, "red");
        Assert.True(kynda.Name != "Admiral Fokin RKR-118" && kynda.Name != "Varyag RKR-120", kynda.Name);
    }

    // Most in port, a few deployed (mixed peacetime): those at sea are on open water, away from the coast.
    public static void AFewAreDeployedOnOpenWater()
    {
        // (0.22 R4: red's coastal patrol groups in port, not counted for its war footing.)
        List<ForceDefinition> surface = Real.forces.Where(f => f.type == ForceType.Surface && !Coastal(f)).ToList();
        List<ForceDefinition> deployed = surface.Where(f => f.at != null).ToList();
        Assert.True(Real.forces.Where(Coastal).All(f => f.at == null), "the coastal patrol groups in port");
        // (0.19: red on a war footing, about two thirds of its groups at sea; blue's submarines behind its lines, and a few more.)
        int red = surface.Count(f => f.side == "red"), redOut = deployed.Count(f => f.side == "red");
        int blue = surface.Count(f => f.side == "blue"), blueOut = deployed.Count(f => f.side == "blue");
        Assert.True(redOut >= red * 0.6 && redOut <= red * 0.8, $"{redOut} of {red} red forces at sea");
        Assert.True(blueOut >= 4 && blueOut < blue, $"{blueOut} of {blue} blue forces at sea (its submarines behind the lines among them)");
        foreach (ForceDefinition force in deployed)
        {
            var at = new GeoPoint(force.at[0], force.at[1]);
            Assert.True(Nav.IsNavigable(at), $"{force.name} on navigable water ({at.Lat}, {at.Lon})");
            Assert.True(new[] { 0.0, 90, 180, 270 }.All(b => Nav.IsWater(GeoPoint.Offset(at, b, 10))), $"{force.name} at least 10 nm from land");
        }
        Assert.True(Real.forces.Any(f => f.side == "blue" && f.at != null) && Real.forces.Any(f => f.side == "red" && f.at != null), "both sides have some out");
    }

    // Red is the AI's in this campaign (0.25: it is played in its own, not here): "aiOnly", so that the start screen doesn't show
    // it (not even as a "Coming soon" card), and a campaign started for it is the Allies' all the same.
    public static void RedIsAiOnly()
    {
        Assert.True(Real.Side("red").aiOnly && !Real.Side("red").comingSoon && !Real.Side("red").Playable && Real.Side("blue").Playable, "Red AI-only");
        Assert.True(Real.OfferedSides().Select(s => s.id).SequenceEqual(new[] { "blue" }), "only blue offered");
        CampaignState state = StateFactory.Create(Real, new FixedCatalog(), new StartOptions { PlayerSideId = "red" });
        Assert.True(state.PlayerSideId == "blue", $"started as {state.PlayerSideId}");
    }

    // 0.18's campaign: its name; the five air bases shown with their port as one marker (colocated, however far apart);
    // the last rank at 4000 renown (7500 since 0.22, 22500 since 0.23.1: every rank tripled; 11000 since 0.23.2: the last rank reached near the end of a full campaign, about 11,000 at the game's prices); a second carrier (Enterprise) at Admiral, the Nimitz kept at the top.
    public static void TheCampaignAsDesigned()
    {
        // (0.25: renamed "DCM Pacific 1985: Island by Island"; its id unchanged, so saves keep working.)
        Assert.True(Real.name == "DCM Pacific 1985: Island by Island" && Real.Id == "bungalow.east_asia_1985", Real.name);
        var merged = new Dictionary<string, string>
        {
            ["lingshui"] = "yulin", ["williamtown"] = "sydney", ["misawa"] = "ominato", ["sokol"] = "korsakov", ["clark"] = "subic_bay",
        };
        foreach (var pair in merged)
        {
            BaseDefinition airfield = Real.Base(pair.Key), port = Real.Base(pair.Value);
            Assert.True(Real.ColocatedPort(airfield) == port && Real.ColocatedAirfield(port) == airfield, $"{airfield.name} and {port.name} as one");
        }
        Assert.True(Real.ColocatedPort(Real.Base("amberley")) == null, "Amberley stays apart from Fleet Base East");
        // (0.22: rank thresholds 400/1,200/2,500/4,500/7,500, both sides.)
        foreach (var side in Real.ranks)
            Assert.True(side.Value.Select(r => r.renown).SequenceEqual(new[] { 0, 1200, 3000, 5500, 8000, 11000 }), $"{side.Key}'s ranks");
        // (The America class and the Enterprise class switched: tier and price.)
        Assert.True(Real.catalogue.Any(e => e.unit == "usn_cvn_enterprise" && e.tier == 3) && Real.catalogue.Any(e => e.unit == "usn_cv_america_79" && e.tier == 4)
                    && Real.catalogue.Any(e => e.unit == "usn_cvn_nimitz" && e.tier == 5),
            "Enterprise and America switched, Nimitz kept");
    }

    // The start as the campaign begins (0.19: the war's first weeks lost): deployed forces at sea where campaign.json puts
    // them (sailed two days before, bunkers part used), the rest in port; the bases red took, red's, half garrisoned; the
    // opening landings at sea with their troops aboard and their escorts joined, the enemy's landings to go in together
    // once their hours are up; the player's intelligence holds the enemy's landing forces at sea, nothing else (0.21).
    public static void TheCampaignStartsAsIn1985()
    {
        CampaignState state = StateFactory.Create(Real, new GameHulls());
        // (0.22: the Midway carrier group at sea and closer to Sasebo: off southern Kyushu, Yokosuka its
        // home.)
        TaskForce midway = state.TaskForces.Single(t => t.Name == "CVBG Midway");
        Assert.True(midway.AtSea && GeoPoint.DistanceNm(midway.Position, new GeoPoint(31.0, 131.6)) < 0.1 && midway.Ships[0].Name == "Midway CV-41",
                    $"Midway at sea off southern Kyushu ({midway.Ships[0].Name})");
        // (JMSDF Sasebo ships start beside the Midway) No Japanese group in port at Sasebo: Escort Flotilla 2 (Sasebo still
        // its base in campaign.json) at sea near Midway's group, in open water. (About 50 nm from Midway: 5 nm puts them
        // on top of each other on the map.)
        TaskForce flotilla = state.TaskForces.Single(t => t.Name == "Escort Flotilla 2");
        double apart = GeoPoint.DistanceNm(flotilla.Position, midway.Position);
        Assert.True(flotilla.AtSea && Real.forces.Single(f => f.name == flotilla.Name).@base == "sasebo" && apart >= 40 && apart <= 60 && Nav.IsNavigable(flotilla.Position) && Nav.CoastDistanceNm(flotilla.Position) >= 10
                    && !state.TaskForces.Any(t => t.SideId == "blue" && t.Nation == "Japan" && !t.AtSea && t.PortId == "sasebo"),
                    $"Escort Flotilla 2 about 50 nm from Midway ({apart:0.0} nm, {Nav.CoastDistanceNm(flotilla.Position):0} nm off the coast), none Japanese in Sasebo");
        var escorts = Real.invasions.Select(i => i.escort).ToList();
        foreach (ForceDefinition force in Real.forces.Where(f => f.type == ForceType.Surface && !escorts.Contains(f.name)))
        {
            // ((Rework B1) Red's starting groups are re-formed by its group templates: one gone by its name, each of its ships
            // is in a red group where it was: a ship it names by her name, the others by class, as many as the forces there have.)
            bool There(TaskForce group) => force.at == null ? group.PortId == force.@base
                : group.AtSea && GeoPoint.DistanceNm(group.Position, new GeoPoint(force.at[0], force.at[1])) < 0.1 && group.SailedAt == Real.start.AddDays(-StateFactory.DeployedDays);
            TaskForce named = state.TaskForces.SingleOrDefault(t => t.Name == force.name);
            if (named != null || force.side != "red")
            {
                Assert.True(named != null && There(named), $"{force.name} {(force.at == null ? "in port" : "at sea")}");
                continue;
            }
            List<Hull> here = state.TaskForces.Where(t => t.SideId == "red" && There(t)).SelectMany(t => t.Ships).ToList();
            List<ForceDefinition> alike = Real.forces.Where(f => f.side == "red" && f.type == ForceType.Surface && f.@base == force.@base && (f.at == null) == (force.at == null)
                                                                 && (f.at == null || f.at[0] == force.at[0] && f.at[1] == force.at[1])).ToList();
            foreach (string spec in force.units)
            {
                var (unit, count, names) = ForceDefinition.ParseNamed(spec);
                foreach (string name in names)
                    Assert.True(here.Any(s => s.UnitIni == unit && s.Name != null && Hull.ShortName(s.Name) == Hull.ShortName(name)), $"{force.name}: {name} re-formed where it was");
                int wanted = alike.SelectMany(f => f.units).Select(ForceDefinition.ParseUnit).Where(u => u.Unit == unit).Sum(u => u.Count);
                Assert.True(here.Count(s => s.UnitIni == unit) >= wanted, $"{force.name}: its {unit} re-formed where it was ({here.Count(s => s.UnitIni == unit)} of {wanted})");
            }
        }
        TaskForce destroyers = state.TaskForces.Single(t => t.Name == "DESRON 15");
        Assert.True(destroyers.Ships.All(s => Math.Abs(s.Fuel - StateFactory.DeployedFuel) < 1e-9), "DESRON 15's bunkers part used");
        foreach (string taken in new[] { "chinhae", "white_beach", "kadena", "tsoying", "subic_bay", "clark", "singapore", "surabaya" })
            Assert.True(state.OwnerOf(taken) == "red" && state.GarrisonOf(taken) <= Invasions.FullGarrison(Real, Real.Base(taken)) / 2 + 1e-9, $"{taken}: red's, half garrisoned");
        foreach (InvasionDefinition invasion in Real.invasions)
        {
            TaskForce landing = state.TaskForces.Single(t => t.Name == invasion.landing);
            // (0.20: its battalions are its landing ships' lift, 2 each for red's.)
            int troops = landing.Ships.Sum(s => Real.ground.lift.TryGetValue(s.UnitIni, out int n) ? n : 0);
            int own = Real.forces.Single(f => f.name == invasion.landing).units.Sum(u => ForceDefinition.ParseUnit(u).Count);
            // ((Rework B2) The Minsk Group, a Kiev's, covers its landing as its own group; the East Sea Fleet's destroyers join theirs.)
            TaskForce cover = state.TaskForces.SingleOrDefault(t => t.Name == invasion.escort);
            if (cover != null)
                Assert.True(landing.AtSea && troops >= 4 && landing.Ships.Count == own && cover.AtSea && cover.Ships.Any(s => s.UnitIni == "wp_takr_kiev")
                            && state.AiSides["red"].TaskOf(cover.Id) is DynamicCampaignMod.Core.AI.CoverLandingTask covering && covering.LandingId == landing.Id,
                    $"{invasion.landing}: at sea, {troops} battalions aboard, {invasion.escort} covering it");
            else
                Assert.True(landing.AtSea && troops >= 4 && landing.Ships.Count > own, $"{invasion.landing}: at sea, {troops} battalions aboard, {invasion.escort} with it");
            var task = state.AiSides["red"].Tasks.OfType<DynamicCampaignMod.Core.AI.InvasionTask>().Single(t => t.MoverId == landing.Id);
            Assert.True(task.BaseId == "sasebo" && task.Opening && task.NotBefore == Real.start.AddHours(invasion.sailHours), $"{invasion.landing}: for Sasebo after {invasion.sailHours} h");
        }
        SideIntel intel = state.IntelOf("blue");
        TaskForce landingGroup = state.TaskForces.Single(t => t.Name == "Pacific Fleet Landing Group"), surfaceGroup = state.TaskForces.Single(t => t.Name == "Pacific Fleet Surface Group");
        Assert.True(intel.Contacts.TryGetValue(landingGroup.Id, out Contact c) && c.Identified, "the landing forces tracked");
        // ((Rework B2) The landings and the capital group covering one: the Minsk Group.)
        Assert.True(!intel.Contacts.ContainsKey(surfaceGroup.Id) && intel.Contacts.Count == Real.invasions.Count + 1
                    && intel.Contacts.ContainsKey(state.TaskForces.Single(t => t.Name == "Minsk Group").Id),
            $"nothing else known at the outbreak ({intel.Contacts.Count} contacts)");
        Assert.True(state.Messages.Any(m => m.Text.StartsWith("Intelligence at the outbreak") && m.Text.Contains("Pacific Fleet Landing Group")), "told of the landing forces");
    }

    // The game's hulls, at the game's speeds: Ahead Standard, three fifths of a ship's MaxForwardVelocity (the game's telegraph
    // ladder, SimpleObjectParameters.BuildTelegraphLadder; UnitCatalog.ShipSpeedKnots).
    private sealed class GameSpeeds : IUnitCatalog
    {
        private readonly GameHulls _hulls = new GameHulls();
        private readonly Dictionary<string, double> _speeds = new Dictionary<string, double>();

        public double ShipSpeedKnots(string unitIni)
        {
            if (_speeds.TryGetValue(unitIni, out double known))
                return known;
            double max = 0;
            string ini = Path.Combine(TestPaths.Units, "vessels", unitIni + ".ini");
            if (File.Exists(ini))
                foreach (string raw in File.ReadLines(ini))
                {
                    string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
                    if (line.StartsWith("MaxForwardVelocity=") && double.TryParse(line.Substring(19), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out max))
                        break;
                }
            return _speeds[unitIni] = max > 0 ? max * 3 / 5 : _hulls.ShipSpeedKnots(unitIni);
        }

        public ShipSpec Ship(string unitIni) => _hulls.Ship(unitIni);
        public WeaponSpec Weapon(string ammo) => _hulls.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _hulls.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _hulls.DisplayName(unitIni);
        public bool IsSubmarine(string unitIni) => _hulls.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _hulls.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _hulls.AmmoCategory(ammo);
    }

    // The combined assault on Sasebo (0.19; 0.22: the landing arrives 12 h in, the Admiralty warning at 1 h): the landing
    // forces sail for it at once, straight (they once waited two days in strike range), and are off it
    // (within Invasions.InvadeNm) some 12 h in, at the game's speeds; (0.22: the player needs to destroy
    // all land units to start the base capture) there its defences ashore still stand: no hold, a battle at the beach instead;
    // once they are destroyed it is taken after holding there InvadeHours. The Admiralty warns of it an hour into the war (the
    // landing forces tracked since the outbreak), not before. ((Rework A: arrives about 4 h in) At 6x on the map the landing sails 2 h in
    // (campaign.json sailHours 2, 0 before) and is off it some 4 h in; it holds at sea where it starts until then.)
    // ((1.0.1 ibi-start: Soviet force moved beside the Chinese one) The Minsk Group and the Pacific Fleet Landing Group start
    // beside the Chinese groups off the Goto Islands (32.30°N 128.45°E, was 34.16°N 129.80°E east of Tsushima), in open water, their sail
    // orders kept: the Chinese landing is off Sasebo 3.7 h in as before, the Soviet one 4.0 h in (4.3 h from east of Tsushima).)
    public static void TheAssaultOnSaseboComesTwelveHoursIn()
    {
        var catalog = new GameSpeeds();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Open();
        double? offHours = null, takenHours = null, beachHours = null, destroyedHours = null;
        List<TaskForce> landings = Real.invasions.Select(i => sim.State.TaskForces.Single(t => t.Name == i.landing)).ToList();
        GeoPoint sasebo = sim.State.Position(Real.Base("sasebo"));
        TaskForce soviet = landings.Single(t => t.Name == "Pacific Fleet Landing Group"), chinese = landings.Single(t => t.Name == "South Sea Fleet Landing Squadron");
        TaskForce minsk = sim.State.TaskForces.Single(t => t.Name == "Minsk Group");
        Assert.True(GeoPoint.DistanceNm(soviet.Position, chinese.Position) <= 10 && GeoPoint.DistanceNm(minsk.Position, chinese.Position) <= 10
                    && new[] { soviet, minsk }.All(t => t.AtSea && Nav.IsNavigable(t.Position) && Nav.CoastDistanceNm(t.Position) >= 5),
                    $"the Soviet force beside the Chinese one, in open water ({GeoPoint.DistanceNm(soviet.Position, chinese.Position):0} nm, {Nav.CoastDistanceNm(soviet.Position):0} nm off the coast)");
        var offEach = new Dictionary<string, double>();
        for (int step = 0; step < 2 * 24 * 6 && takenHours == null; step++)
        {
            double hours = (sim.State.Now - Real.start).TotalHours;
            if (offHours == null && landings.Any(t => sim.State.TaskForces.Contains(t) && GeoPoint.DistanceNm(t.Position, sasebo) <= Invasions.InvadeNm))
                offHours = hours;
            foreach (TaskForce t in landings.Where(t => !offEach.ContainsKey(t.Name) && sim.State.TaskForces.Contains(t) && GeoPoint.DistanceNm(t.Position, sasebo) <= Invasions.InvadeNm))
                offEach[t.Name] = hours;
            if (sim.State.OwnerOf("sasebo") == "red")
                takenHours = hours;
            if (step == 3)
                Assert.True(landings.All(t => t.AtSea && t.Route.Count == 0), "both at sea, holding until 2 h in");
            if (step == 15)
                Assert.True(landings.All(t => t.AtSea && t.Route.Count > 0), "both sailing 2 h in");
            if (beachHours == null && sim.State.PendingEngagement?.Landing?.Beach == true)
                beachHours = hours;
            if (offHours != null && destroyedHours == null && hours >= offHours + 1)
            {
                Assert.True(sim.AI.Memory("red").Tasks.OfType<InvasionTask>().All(t => t.HoldSince == null), "no hold while its defences ashore stand");
                TestWorld.DestroyDefences(sim, "sasebo");
                destroyedHours = hours;
            }
            // ((Rework A) Arriving 4 h in, the landing meets Yokosuka's convoys unloading at Sasebo (at 6x they are there by then): their
            // missiles man a battery again before the hold's clock has started. Destroyed again, as a player would; the capture is timed from
            // the last time.)
            else if (destroyedHours != null && sim.AI.Memory("red").Tasks.OfType<InvasionTask>().All(t => t.HoldSince == null)
                     && sim.Invasions.LandUnitsLeft(Real.Base("sasebo")) > 0)
            {
                TestWorld.DestroyDefences(sim, "sasebo");
                destroyedHours = hours;
            }
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
            bool warned = sim.State.AdmiraltyOrders.Any(o => o.Kind == OrderKind.DefendBase && o.BaseId == "sasebo");
            if (step == 3)
                Assert.True(!warned, "not warned in the first half hour");
            if (step == 8)
                Assert.True(warned, $"warned 1 h in ({string.Join(", ", sim.State.AdmiraltyOrders.Select(o => o.Title))})");
        }
        Assert.True(Admiralty.OpeningWarningHours == 1, "the warning at 1 h");
        Assert.True(offHours != null && offHours >= 3.5 && offHours <= 4.5, $"off Sasebo {offHours:0.0} h in");
        Assert.True(offEach.TryGetValue(soviet.Name, out double sovietOff) && sovietOff >= 3.5 && sovietOff <= 4.5, $"the Soviet landing off Sasebo {sovietOff:0.0} h in");
        Assert.True(beachHours != null && beachHours >= offHours - 0.2 && beachHours <= offHours + 0.5, $"a battle at the beach once off it ({beachHours:0.0} h in)");
        Assert.True(takenHours != null && takenHours >= destroyedHours + Invasions.InvadeHours - 0.2 && takenHours <= destroyedHours + Invasions.InvadeHours + 0.5,
            $"taken {takenHours:0.0} h in, after {Invasions.InvadeHours} h off it with its defences down ({destroyedHours:0.0} h in; "
            + string.Join("; ", sim.AI.Memory("red").Tasks.OfType<InvasionTask>().Select(t => t.Describe(sim.State))) + "; "
            + string.Join("; ", landings.Select(t => $"{t.Name} {(sim.State.TaskForces.Contains(t) ? $"{GeoPoint.DistanceNm(t.Position, sasebo):0} nm" : "gone")}")) + ")");
        Console.WriteLine($"        (off Sasebo {offHours:0.0} h in, defences down {destroyedHours:0.0} h in, taken {takenHours:0.0} h in; "
                          + string.Join(", ", landings.Select(t => $"{t.Name} {(offEach.TryGetValue(t.Name, out double h) ? $"off {h:0.0} h in" : "not off by then")}")) + ")");
    }

    // (R1: doubling the carriers' prices shortened every other ship's build; 0.23.1: carriers
    // longest, the game's prices putting an Alaska or a Ticonderoga above a Kitty Hawk) The carriers have their own days,
    // 16 to ScaleMaxDays, the Nimitz and the Orel the longest; every other ship of both sides is built on the price spread, 5 to
    // ScaleSpreadDays, under every carrier but the Moskva (a helicopter cruiser, 14 days). (Rework A; later all mapped onto
    // 1 to 6 days, the order kept: the Nimitz and the Orel 6, a Forrestal 4.5, every other ship 4.5 at most, in the half-day steps level with her.)
    public static void CarriersAreTheLongestBuilds()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        List<CatalogueEntry> ships = Real.catalogue.Where(e => !e.aircraft && !e.ground).ToList();
        List<CatalogueEntry> carriers = ships.Where(e => e.days > 0).ToList();
        Assert.True(carriers.Count == 8 && carriers.All(e => e.days >= 14 && e.days <= Shipyards.ScaleMaxDays) && Real.catalogue.All(e => e.buildCost == 0),
            $"the eight carriers' own days: {string.Join(", ", carriers.Select(e => $"{e.unit} {e.days}"))}");
        double Days(string unit) => sim.Shipyards.DaysOf(Real.catalogue.First(e => e.unit == unit));
        Assert.True(Days("usn_cvn_nimitz") == Shipyards.MaxShipDays && Days("wp_cv_orel") == Shipyards.MaxShipDays && Shipyards.MaxShipDays == 6 && Days("usn_cv_forrestal_75") == 4.5, "the Nimitz and the Orel longest, 6 days");
        double others = ships.Where(e => e.days <= 0).Max(sim.Shipyards.DaysOf), othersScale = ships.Where(e => e.days <= 0).Max(sim.Shipyards.ScaleDaysOf);
        // (A Forrestal's 16 and the longest other ship's 15 both round to 4.5: never under it, and longer before the rounding.)
        Assert.True(others <= 4.5 && carriers.Where(e => e.unit != "wp_pkr_moskva").All(e => sim.Shipyards.DaysOf(e) >= others && sim.Shipyards.ScaleDaysOf(e) > othersScale),
            $"every other ship under the carriers ({others} days at most: an Alaska {Days("usn_cgn_alaska")}, a Ticonderoga {Days("usn_cg_ticonderoga")}, a Kirov {Days("wp_rkr_kirov")})");
        Assert.True(Days("usn_ff_knox_84") < Days("usn_dd_spruance") && Days("usn_dd_spruance") < Days("usn_cg_ticonderoga"), "the rest by price");
    }

    // (Rework A: ship builds 1-5 days in half-day steps, aircraft x0.3, min 0.5 day) Pacific 1985's catalogue at the game's
    // prices (later stretched to 6 days): a Knox 1.5 days, a Spruance 2, a Los Angeles or a Tarawa 3, a Ticonderoga 3.5, a Kirov 4.5, a
    // Forrestal 4.5, a Kiev 5, a Nimitz or an Orel 6; an F-4E a day, an F/A-18 1.5, a P-3C 2, an F-14 2.5, an E-2C, a B-52 or a Tu-22M 3.
    // Every ship 1 to 6 days, every flight half a day to 3, all in half days.
    public static void BuildTimesAsSet()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        double Days(string unit) => sim.Shipyards.DaysOf(Real.catalogue.First(e => e.unit == unit));
        var expected = new Dictionary<string, double>
        {
            ["usn_ff_knox_84"] = 1.5, ["usn_dd_spruance"] = 2, ["usn_lha_tarawa"] = 3, ["usn_cg_ticonderoga"] = 3.5, ["wp_rkr_kirov"] = 4.5,
            ["usn_cv_forrestal_75"] = 4.5, ["wp_takr_kiev"] = 5, ["usn_cvn_nimitz"] = 6, ["wp_cv_orel"] = 6,
            ["usaf_f-4e"] = 1, ["usn_fa-18a"] = 1.5, ["usn_p-3c"] = 2, ["usn_f-14a"] = 2.5, ["usn_e-2c"] = 3, ["usaf_b-52g"] = 3, ["wp_tu-22m2"] = 3,
        };
        if (Real.catalogue.FirstOrDefault(e => e.unit.StartsWith("usn_ssn_los_angeles")) is CatalogueEntry la)
            expected[la.unit] = 3;
        List<string> wrong = expected.Where(e => Days(e.Key) != e.Value).Select(e => $"{e.Key} {Days(e.Key)} ({e.Value} expected)").ToList();
        Assert.True(wrong.Count == 0, "as approved: " + string.Join(", ", wrong));
        List<CatalogueEntry> ships = Real.catalogue.Where(e => !e.aircraft && !e.ground).ToList(), aircraft = Real.catalogue.Where(e => e.aircraft).ToList();
        Assert.True(ships.All(e => Days(e.unit) >= 1 && Days(e.unit) <= 6 && Days(e.unit) * 2 == Math.Round(Days(e.unit) * 2))
                    && aircraft.All(e => Days(e.unit) >= 0.5 && Days(e.unit) <= 3 && Days(e.unit) * 2 == Math.Round(Days(e.unit) * 2)),
            "ships 1 to 6 days, aircraft half a day to 3, in half days");
    }

    // The game's hulls with the game's ship loadouts: AvailableLoadouts and each LoadoutDate_<name> of the class's ini, as
    // Game/Units/ShipStores.LoadoutsOf reads them; its default the latest in service by 1985.
    private sealed class GameLoadouts : IUnitCatalog
    {
        private readonly GameHulls _hulls = new GameHulls();

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _hulls.Ship(unitIni);
            var available = new List<string>();
            var years = new Dictionary<string, int>();
            string ini = Path.Combine(TestPaths.Units, "vessels", unitIni + ".ini");
            if (File.Exists(ini))
                foreach (string raw in File.ReadLines(ini))
                {
                    string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
                    int eq = line.IndexOf('=');
                    if (line.StartsWith("AvailableLoadouts="))
                        available = line.Substring(eq + 1).Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
                    else if (line.StartsWith("LoadoutDate_") && eq > 12 && int.TryParse(line.Substring(eq + 1).Trim(), out int year))
                        years[line.Substring(12, eq - 12)] = year;
                }
            if (available.Count > 1)
            {
                spec.Loadouts.Clear();
                foreach (string name in available)
                    spec.Loadouts.Add(new ShipLoadout { Name = name, Year = years.TryGetValue(name, out int y) ? y : 0, Ammo = new Dictionary<string, int>(spec.Ammo) });
                spec.DefaultLoadout = spec.Loadouts.Where(l => l.Year <= 1985).OrderByDescending(l => l.Year).Select(l => l.Name).FirstOrDefault() ?? "Default";
            }
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => _hulls.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _hulls.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _hulls.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _hulls.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _hulls.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _hulls.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _hulls.AmmoCategory(ammo);
    }

    // (0.23.1: price from the game's values, kill value = price) Every catalogue entry and every unit of the opening order
    // of battle has a value in campaign.json; a unit's price is its kill value; the values keep the game's order (F-14A > F-15C >
    // F-4E > F-5E, Kidd > Spruance > Adams, Kirov > Slava > Kara) and a landing ship carries 100 a battalion it lifts.
    public static void PricesAreTheGamesValues()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        double V(string unit) => Real.values[unit];
        List<string> unpriced = Real.catalogue.Where(e => !e.ground && !Real.values.ContainsKey(e.unit)).Select(e => e.unit)
            .Concat(Real.forces.SelectMany(f => f.units).Select(u => ForceDefinition.ParseUnit(u).Unit).Where(u => !Real.values.ContainsKey(u) && !catalog.Ship(u).Merchant))
            // (Convoys' escorts and the airlifts' transports too.)
            .Concat(Real.convoys.escorts.Values.Concat(Real.convoys.airlifts.Values).Where(u => !Real.values.ContainsKey(u)))
            .Distinct().ToList();
        Assert.True(unpriced.Count == 0, "every unit priced: " + string.Join(", ", unpriced));
        List<string> apart = Real.catalogue.Where(e => !e.ground && sim.Shipyards.CostOf(e)
                                                        != (int)Math.Round(e.aircraft ? Scoring.AircraftValue(catalog.Aircraft(e.unit)) : Scoring.ShipValue(catalog.Ship(e.unit))))
            .Select(e => e.unit).ToList();
        Assert.True(apart.Count == 0 && Real.catalogue.All(e => e.cost == 0), "price = kill value, no catalogue cost left: " + string.Join(", ", apart));
        Assert.True(V("usn_f-14a") > V("usaf_f-15c") && V("usaf_f-15c") > V("usaf_f-4e") && V("usaf_f-4e") > V("usaf_f-5e"), "fighters in the game's order");
        Assert.True(V("usn_ddg_kidd") > V("usn_dd_spruance") && V("usn_dd_spruance") > V("usn_ddg_adams_late"), "destroyers");
        Assert.True(V("wp_rkr_kirov") > V("wp_rkr_slava") && V("wp_rkr_slava") > V("wp_bpk_kara"), "cruisers");
        Assert.True(V("wp_bdk_ropucha") >= 100 * Real.ground.lift["wp_bdk_ropucha"], $"a Ropucha's lift counted ({V("wp_bdk_ropucha")})");
    }

    // (0.23: tier 3 (Vice Admiral), 350 then, re-priced by 0.24's price table) USS Alaska, the
    // game's what-if CGN-42 (in service from 1982 in its files), in blue's catalogue: under Vice Admiral at 350 points (826 since
    // 0.23.1, the game's value; 878 at game 0.9.2, 860 at 0.9.3), about 35 days to build (15 since 0.23.1, 3.5 since rework A), its Late loadout (1986 in the game's file) a rank higher, at Admiral; refused below Vice Admiral, then
    // built and commissioned at Pearl Harbor as one of the game's hulls, Alaska CGN-42.
    public static void TheAlaskaIsInTheShipyard()
    {
        CatalogueEntry alaska = Real.catalogue.SingleOrDefault(e => e.unit == "usn_cgn_alaska");
        Assert.True(alaska != null && alaska.side == "blue" && alaska.nation == "US" && alaska.tier == 3 && !alaska.aircraft && !alaska.ground && alaska.days == 0,
            "the Alaska in blue's catalogue, US, tier 3");
        Assert.True(File.Exists(Path.Combine(TestPaths.Units, "vessels", "usn_cgn_alaska.ini")), "one of the game's ships");
        var catalog = new GameLoadouts();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        Shipyards yards = sim.Shipyards;
        double days = yards.DaysOf(alaska);
        // (Its old 15 days, the longest on the price spread: 3.5 since rework A, 4.5 now.)
        Assert.True(yards.UnlockedAt(alaska).name == "Vice Admiral" && yards.CostOf(alaska) == 860 && yards.ScaleDaysOf(alaska) == Shipyards.ScaleSpreadDays && days == 4.5,
            $"under {yards.UnlockedAt(alaska).name} at {yards.CostOf(alaska)} points, {days} days to build");
        Assert.True(yards.LoadoutsOf(alaska).Select(l => l.Name).SequenceEqual(new[] { "Default", "Late" }) && yards.LoadoutTier(alaska, "Default") == 3
                    && yards.LoadoutTier(alaska, "Late") == 4 && yards.LoadoutUnlockedAt(alaska, "Late").name == "Admiral",
            $"its Late loadout at {yards.LoadoutUnlockedAt(alaska, "Late").name} ({string.Join(", ", yards.LoadoutsOf(alaska).Select(l => $"{l.Name} {l.Year}"))})");
        Assert.True(yards.YardFor(alaska)?.id == "pearl_harbor", $"built at {yards.YardFor(alaska)?.name}");
        sim.State.Points["blue"] = 1000;
        sim.State.Ranks["blue"] = 2;
        string refused = yards.Order(alaska);
        // ((ECONOMY-4) Theatre Commander: the Vice Admiral tier's renown, no rank name.)
        Assert.True(refused != null && refused.EndsWith($"opens at {yards.UnlockedAt(alaska).renown:N0} renown.") && sim.State.PointsOf("blue") == 1000, refused ?? "ordered as Rear Admiral");
        sim.State.Ranks["blue"] = 3;
        string ordered = yards.Order(alaska);
        Assert.True(ordered == null && sim.State.PointsOf("blue") == 1000 - 860, ordered ?? $"{sim.State.PointsOf("blue")} points left");
        BuildOrder order = sim.State.BuildOrders.Single(o => o.UnitIni == "usn_cgn_alaska");
        sim.State.Now = order.Due.Value;
        yards.Update();
        TaskForce built = sim.State.TaskForces.SingleOrDefault(t => t.SideId == "blue" && t.Ships.Any(s => s.UnitIni == "usn_cgn_alaska"));
        Assert.True(built != null && built.PortId == "pearl_harbor" && built.Ships.Single().Name == "Alaska CGN-42" && built.Nation == "US",
            $"commissioned at {built?.PortId}: {built?.Ships.Single().Name} ({built?.Nation})");
    }

    // (0.22: the Midway carrier group at sea and closer to Sasebo) CVBG Midway starts at sea
    // off southern Kyushu (31.0°N 131.6°E; 32.6°N 133.6°E, south of Shikoku, was 344 nm by sea, 21 h at its 16 kn), some 210 nm by sea from
    // Sasebo: in open water, and able to be off Sasebo about as the landing gets there (some 12 h in) at the game's speeds.
    public static void MidwayCanReachSaseboWithTheLanding()
    {
        var catalog = new GameSpeeds();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        TaskForce midway = sim.State.TaskForces.Single(t => t.Name == "CVBG Midway");
        Assert.True(midway.AtSea && Nav.IsNavigable(midway.Position) && Nav.CoastDistanceNm(midway.Position) >= 20, $"at sea, in open water ({Nav.CoastDistanceNm(midway.Position):0} nm off the coast)");
        Assert.True(sim.Orders.SetCourse(midway, sim.State.Position(Real.Base("sasebo")), append: false) == null, "a way to Sasebo");
        double nm = 0;
        GeoPoint at = midway.Position;
        foreach (RoutePoint p in midway.Route)
        {
            nm += GeoPoint.DistanceNm(at, p.Point);
            at = p.Point;
        }
        double hours = nm / Math.Max(1, midway.SpeedKnots);
        Assert.True(nm >= 150 && nm <= 250 && hours <= 14, $"{nm:0} nm by sea, {hours:0.0} h at {midway.SpeedKnots:0} kn");
    }

    // The counter-offensive's port is one of ours the enemy took (0.19: a base "captured" at the start, red's in
    // campaign.json). ((Rework P2) Red's catalogue opening by days of war went with its orders: that half of this test with it.)
    public static void TheCounterOffensiveAndRedsUnlocks()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        AdmiraltyOrder capture = sim.Invasions.CaptureOffer(sim.AI.View("blue"));
        Assert.True(capture != null && Real.Base(capture.BaseId).captured, $"retake {capture?.BaseId}");
    }

    // A red submarine group of one boat, new in port at Vladivostok, full.
    private static TaskForce NewBoat(CampaignState state, IUnitCatalog catalog, string unit)
    {
        var boat = new TaskForce { Id = state.NextId(), Name = "New " + unit, SideId = "red", PortId = "vladivostok", Position = state.Position(Real.Base("vladivostok")) };
        var hull = new Hull { Id = state.NextShipId(), UnitIni = unit, Fuel = 1 };
        foreach (var load in Logistics.FullLoad(catalog.Ship(unit), hull))
            hull.Ammo[load.Key] = load.Value;
        boat.Ships.Add(hull);
        state.TaskForces.Add(boat);
        return boat;
    }

    // ((1.0.1, game master takeover, package 2) FarLanesTakeAQuarterOfTheBoats went: the far-sea weight of the submarine barriers (PatrolLanes)
    // holds only on a side the game master runs whose round is still the old one, which no shipped campaign has (every one has sea regions:
    // GameMasterRoundTests.EveryGameMasterCampaignHasSeaRegions). The game master's own lane raiders take the far-sea roll instead
    // (GameMasterLanesTests.LaneRaidersComeOneARegionAWeek).)

    // Red's submarines on blue's supply lanes (0.19: lane patrols): of new boats at Vladivostok (two nuclear, two
    // diesels; red's others hold standing patrols), one nuclear blockades a port; up to half go out, a lane each: the
    // other nuclear one to a far lane (all of
    // blue's are, from red's ports: Pearl Harbor's, Sydney's), the diesels only to a near one: none, they stay, though
    // the cap has room. Out of torpedoes, the boat goes home; one built 40 days in takes the lane up, its course plotted
    // to the lane's barrier.
    public static void RedSubmarinesPatrolBluesLanes()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(OldRound, catalog);
        // ((1.0.1 package 7) Blue's lanes lie far from red's ports, where the far-sea rule sends a quarter (AI/RhythmFar, FarSeaTests); and
        // the four boats added put red past its submarine share (package 6, GameMasterCapTests), which would trim them: both off here, the
        // lanes' own rules under test.)
        state.NoFarSea = true;
        state.NoShipCap = true;
        foreach (string unit in new[] { "wp_ssn_victor3", "wp_ssn_victor3", "wp_ss_kilo", "wp_ss_kilo" })
            NewBoat(state, catalog, unit);
        var sim = new CampaignSim(state, Nav, catalog);
        SideAiState red = sim.AI.Memory("red");
        sim.Advance(sim.State.Now.AddHours(1));
        List<LaneTask> lanes = red.Tasks.OfType<LaneTask>().Where(l => l.Kind == null).ToList();
        TaskForce Boat(LaneTask l) => sim.State.TaskForces.First(t => t.Id == l.MoverId);
        string Said() => string.Join("; ", lanes.Select(l => $"{Boat(l).Name} on {l.Name}"));
        // (Boats of a kind sail together, 0.20: CommanderGroups. One group blockades a port, Blockade: a supply hub (a depot or, rework F3b,
        // a fleet base) feeding the most bases near red's ports: since F3b Darwin, the Australian Fleet's base by Indonesia's
        // red ports, by whichever kind is free first; the other kind takes blue's lanes.)
        LaneTask blockade = red.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.SubBlockade);
        Assert.True(blockade != null && sim.State.Base(blockade.Lane.Substring(blockade.Lane.IndexOf(':') + 1)) is BaseDefinition hub
                    && (sim.State.IsDepot(hub) || SupplyChain.IsHub(sim.State, hub)),
            $"a submarine group blockading a supply hub ({string.Join("; ", red.Tasks.OfType<LaneTask>().Select(l => $"{l.Kind ?? "lane"} {l.Lane} by {Boat(l).Name}"))})");
        string blockading = Boat(blockade).Ships[0].UnitIni;
        // ((Rework N4) On blue's lane segments now, the busiest trunks first (Commander.EnemyTrunks): keyed by segment.)
        Assert.True(lanes.Count >= 1 && lanes.All(l => Boat(l).Ships.All(s => s.UnitIni != blockading)) && lanes.All(l => l.Lane.StartsWith("blue/"))
                    && lanes.All(l => sim.Lanes.Network.Segment(l.Lane) != null),
            $"the other boats on blue's lane segments: {Said()}");
        // Out of torpedoes: home.
        LaneTask first = lanes[0];
        foreach (Hull s in Boat(first).Ships)
            foreach (string ammo in Logistics.FullLoad(catalog.Ship(s.UnitIni), s).Keys)
                s.Ammo[ammo] = 0;
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(red.TaskOf(first.MoverId) is ReturnTask, $"home ({red.TaskOf(first.MoverId)?.Describe(sim.State)})");
        // A boat built 40 days in (in port: its days at sea all left) takes the lane.
        TaskForce alfa = NewBoat(sim.State, catalog, "wp_ssn_alfa");
        sim.State.Now = sim.State.Now.AddDays(40);
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        // ((Rework F3b) A lane of blue's, the one let go if it suits its kind: a nuclear boat's far from red's bases.)
        Assert.True(red.TaskOf(alfa.Id) is LaneTask next && next.Kind == null && next.Lane.StartsWith("blue/") && (next.Lane == first.Lane || Boat(first).Ships[0].UnitIni == "wp_ss_kilo"),
                    $"the next on {first.Name} or, a diesel's, another ({red.TaskOf(alfa.Id)?.Describe(sim.State)})");
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(alfa.AtSea && alfa.Route.Count > 0 && GeoPoint.DistanceNm(alfa.Route.Last().Point, ((LaneTask)red.TaskOf(alfa.Id)).Points.Last()) < 5,
            "out, for the lane's barrier");
    }

    // A submarine standing patrol whose group is sunk (0.19: refill first, the Delta III to red's catalogue): a free diesel
    // boat near the patrol takes it over, its name and its patrol. ((Rework P2) Red no longer builds for an empty patrol: its wishes'
    // half of this test went with them. ((1.0.1 package 7: SSBNs removed, their escort kept) The Delta IIIs and their patrol gone.)
    public static void RedRefillsItsSubmarinePatrols()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(Real, catalog);
        var sim = new CampaignSim(state, Nav, catalog);
        sim.State.TaskForces.RemoveAll(t => t.Name == "Sea of Japan Submarine Patrol");
        TaskForce kiloBoat = NewBoat(sim.State, catalog, "wp_ss_kilo");
        // ((1.0.1 package 5, item 21: take over at once) The classic commander's refill, as before the takeover: from day 0 the
        // game master's share takes the free Kilo at Vladivostok first ("intercepting the enemy"), as it did from the takeover on before.)
        Cast.TakeOverAtOnce = false;
        try
        {
            sim.Advance(sim.State.Now.AddHours(1));
        }
        finally
        {
            Cast.TakeOverAtOnce = true;
        }
        SideAiState red = sim.AI.Memory("red");
        Assert.True(kiloBoat.Name == "Sea of Japan Submarine Patrol" && red.TaskOf(kiloBoat.Id) is PatrolTask, $"the Kilo on the Sea of Japan patrol ({kiloBoat.Name}: {red.TaskOf(kiloBoat.Id)?.Describe(sim.State)})");
    }

    // Red at the front from its first plan (0.19): the approaches to the ports it took patrolled (a third of its
    // warship groups at most, each a port it took), no surface blockade of a depot of blue's, and strike or fighter
    // squadrons out of reach of blue flown to fields nearer it.
    public static void RedTakesUpTheFront()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(OldRound, catalog), Nav, catalog);
        sim.Advance(sim.State.Now.AddMinutes(10));
        SideAiState red = sim.AI.Memory("red");
        string Said() => string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State)));
        List<LaneTask> approaches = red.Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Approach).ToList();
        int warshipGroups = sim.State.TaskForces.Count(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(s => catalog.IsSubmarine(s.UnitIni)));
        Assert.True(approaches.Count > 0 && approaches.Count <= warshipGroups / 3 + 1
                    && approaches.All(l => Real.Base(l.Lane.Split(':')[1]) is BaseDefinition b && (b.side != "red" || b.captured) && sim.State.OwnerOf(b.id) == "red"),
            $"approaches to the ports it took: {Said()}");
        LaneTask blockade = red.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.Blockade);
        Assert.True(blockade == null || !sim.State.IsDepot(Real.Base(blockade.Lane.Split(':')[1])), $"no surface blockade of a depot: {Said()}");
        double Front(GeoPoint p) => Real.bases.Where(b => sim.State.OwnerOf(b.id) == "blue").Min(b => GeoPoint.DistanceNm(sim.State.Position(b), p));
        foreach (AirMissionTask ferry in red.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Ferry))
        {
            Squadron squadron = sim.State.Squadron(ferry.SquadronId);
            Assert.True(Front(ferry.Point) < Front(sim.State.Position(Real.Base(squadron.BaseId))), $"{squadron.Name} flies nearer the front");
        }
        // And lands there, based there now.
        List<(AirMissionTask Task, string To)> ferries = red.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Ferry)
            .Select(t => (t, Real.bases.OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), t.Point)).First().id)).ToList();
        Assert.True(ferries.Count > 0, $"a squadron moving up: {Said()}");
        for (int step = 0; step < 12 * 6; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        foreach (var (task, to) in ferries)
            Assert.True(sim.State.Squadrons.Any(s => s.BaseId == to && s.Airframes.Any(a => a.UnitIni == task.UnitIni)), $"{task.UnitIni} based at {to}");
    }

    // Darwin and Apra (0.19.1: stocks increased, especially for Harpoons): their campaign.json stores in
    // their targets and stocks, 90 % at the start; and six hours on, their airfields (Tindal, Andersen) haven't drained
    // the ports' ship weapons, nor Misawa Ominato's: a port and its field share a class they both keep (Supply.Spare).
    public static void PortsKeepTheirShipWeapons()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        foreach (string id in new[] { "darwin", "guam" })
        {
            BaseDefinition b = Real.Base(id);
            int target = sim.State.TargetOf(id).AmmoOf("AntiShip");
            Assert.True(target >= b.stores["AntiShip"] && sim.State.StockOf(id).AmmoOf("AntiShip") >= (int)(target * 0.9) - 1,
                $"{b.name}: {sim.State.StockOf(id).AmmoOf("AntiShip")} of {target} anti-ship missiles");
        }
        for (int step = 0; step < 6 * 6; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        foreach (var (port, field) in new[] { ("darwin", "tindal"), ("guam", "andersen"), ("ominato", "misawa") })
            foreach (string key in new[] { "AntiShip", "Torpedo", "AntiSubmarine" })
            {
                int target = sim.State.TargetOf(port).AmmoOf(key), fieldTarget = sim.State.TargetOf(field).AmmoOf(key);
                if (target == 0 || fieldTarget == 0)
                    continue;
                double portShare = (double)sim.State.StockOf(port).AmmoOf(key) / target, fieldShare = (double)sim.State.StockOf(field).AmmoOf(key) / fieldTarget;
                Assert.True(portShare > 0 && portShare >= fieldShare - 0.05, $"{port} {key}: {portShare:P0} kept ({field} {fieldShare:P0})");
            }
        Assert.True(Supply.Spare(40, 100, 0, 200) == 26 && Supply.Spare(40, 0, 0, 200) == 40 && Supply.Spare(10, 100, 50, 100) == 0, "the fair share");
    }

    // A ship's short name drops its hull number; campaign.json's "named" lists parse.
    public static void NamesParse()
    {
        Assert.True(Hull.ShortName("Midway CV-41") == "Midway" && Hull.ShortName("TAVKR Minsk") == "TAVKR Minsk" && Hull.ShortName("B-260") == "B-260", "short names");
        var (unit, count, names) = ForceDefinition.ParseNamed("usn_ff_knox_84 x2 named Kirk FF-1087;  Knox FF-1052 ");
        Assert.True(unit == "usn_ff_knox_84" && count == 2 && names.SequenceEqual(new[] { "Kirk FF-1087", "Knox FF-1052" }), string.Join("|", names));
        Assert.True(ForceDefinition.ParseNamed("wp_takr_kiev named Minsk").Names.Single() == "Minsk" && ForceDefinition.ParseNamed("usn_f-15c x12").Names.Count == 0, "one name, none");
    }

    // A campaign.json naming a ship twice, naming aircraft, or with no side to play is refused.
    public static void BadNamesAreRefused()
    {
        string Refused(Action<string> edit)
        {
            string text = TestPaths.CampaignForACopy("east_asia_1985");
            string path = Path.Combine(Path.GetTempPath(), $"dcm_bad_{Guid.NewGuid():N}.json");
            File.WriteAllText(path, text);
            try
            {
                edit(path);
                CampaignDefinition.Load(path);
                return null;
            }
            catch (InvalidDataException e)
            {
                return e.Message;
            }
            finally
            {
                File.Delete(path);
            }
        }
        void Replace(string path, string from, string to) => File.WriteAllText(path, File.ReadAllText(path).Replace(from, to));
        string twice = Refused(p => Replace(p, "\"usn_ff_knox_84 x2 named Francis Hammond FF-1067; Lockwood FF-1064\"", "\"usn_ff_knox_84 x2 named Knox FF-1052; Lockwood FF-1064\""));
        Assert.True(twice != null && twice.Contains("named twice"), twice ?? "accepted");
        // ((1.0.1, the new starting air forces) The 18th TFW's F-15Cs: two now.)
        string air = Refused(p => Replace(p, "\"usaf_f-15c x2\"", "\"usaf_f-15c x2 named Eagle\""));
        Assert.True(air != null && air.Contains("only ships"), air ?? "accepted");
        // (Blue "comingSoon" with red "aiOnly", and blue "aiOnly" with red: no side to play, either way.)
        string none = Refused(p => Replace(p, "\"startingPoints\": 400 }", "\"startingPoints\": 400, \"comingSoon\": true }"));
        Assert.True(none != null && none.Contains("none to play"), none ?? "accepted");
        string noneAi = Refused(p => Replace(p, "\"startingPoints\": 400 }", "\"startingPoints\": 400, \"aiOnly\": true }"));
        Assert.True(noneAi != null && noneAi.Contains("none to play"), noneAi ?? "accepted");
    }

    // (0.23.1: opening subs and surveillance) the player's opening submarines start clear of red: each
    // at least 70 nm from every red group's way an hour in (where it is and the route it was given) and from red's patrols, and
    // at least 100 nm from where every red group with an ASW ship starts and patrols; none within red's ocean surveillance (300 nm
    // of its pre-war naval bases and bastions).
    // ((Rework P1) Red's ordinary ways: blind, F7's override (CampaignState.EnemyBlind). Knowing, its plan steers ASW groups onto our boats'
    // true places within the hour (known until P3: every boat near its bases is hunted), so its ways reach them by design.)
    public static void TheOpeningSubmarinesKeepClear()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.State.EnemyBlind = true;
        bool Asw(TaskForce t) => t.Ships.Any(s => catalog.Ship(s.UnitIni).HasRole("ASW"));
        // Where red's groups start (all of them, and those with an ASW ship) and patrol.
        List<TaskForce> red = sim.State.TaskForces.Where(t => t.SideId == "red").ToList();
        var aswPoints = red.Where(t => t.AtSea && Asw(t)).Select(t => t.Position).ToList();
        var redPoints = red.Where(t => t.AtSea).Select(t => t.Position).ToList();
        foreach (PatrolDefinition patrol in Real.patrols.Where(p => Real.forces.Any(f => f.name == p.force && f.side == "red")))
        {
            List<GeoPoint> points = patrol.points.Select(x => new GeoPoint(x[0], x[1])).ToList();
            redPoints.AddRange(points);
            if (red.FirstOrDefault(t => t.Name == patrol.force) is TaskForce group && Asw(group))
                aswPoints.AddRange(points);
        }
        List<TaskForce> boats = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.AtSea && t.Convoy == null && t.Ships.All(s => catalog.IsSubmarine(s.UnitIni))).ToList();
        var start = boats.ToDictionary(b => b.Id, b => b.Position);
        sim.Open();
        sim.Advance(sim.State.Now.AddHours(1));
        // Red's ways an hour in: each group at sea from where it is along its route, every 5 nm.
        var ways = new List<GeoPoint>(redPoints);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "red" && t.AtSea))
        {
            List<GeoPoint> legs = new[] { t.Position }.Concat(t.Route.Select(r => r.Point)).ToList();
            ways.Add(t.Position);
            for (int i = 1; i < legs.Count; i++)
            {
                double nm = GeoPoint.DistanceNm(legs[i - 1], legs[i]);
                for (double d = 5; d < nm + 5; d += 5)
                    ways.Add(GeoPoint.Offset(legs[i - 1], GeoPoint.BearingDeg(legs[i - 1], legs[i]), Math.Min(nm, d)));
            }
        }
        List<GeoPoint> watched = Real.bases.Where(b => b.side == "red" && !b.captured && b.kind == BaseKind.NavalBase).Select(b => new GeoPoint(b.lat, b.lon))
            .Concat(Real.patrols.Where(p => p.hold && Real.forces.Any(f => f.name == p.force && f.side == "red")).SelectMany(p => p.points.Select(x => new GeoPoint(x[0], x[1]))))
            .ToList();
        Assert.True(boats.Count >= 6, $"the opening boats ({boats.Count})");
        var failed = new List<string>();
        foreach (TaskForce boat in boats)
        {
            GeoPoint at = start[boat.Id];
            double way = ways.Min(p => GeoPoint.DistanceNm(p, at)), asw = aswPoints.Min(p => GeoPoint.DistanceNm(p, at)), seen = watched.Min(p => GeoPoint.DistanceNm(p, at));
            Console.WriteLine($"        ({boat.Name} at {at.Lat:0.0}, {at.Lon:0.0}: {way:0} nm from red's ways, {asw:0} from its ASW groups, {seen:0} from its watched waters)");
            if (!(way >= 70 && asw >= 100 && seen > Commander.SurveillanceNm))
                failed.Add($"{boat.Name} ({way:0} nm from its ways, {asw:0} from its ASW groups, {seen:0} from its watched waters)");
        }
        Assert.True(failed.Count == 0, "clear of red: " + string.Join(", ", failed));
    }

    // It runs, quietly at first: no contact in the first hour (no force placed within 70 nm of an enemy's way: 0.19.1,
    // Escort Flotilla 2 in port at Sasebo, off the Shanghai-Chinhae convoys' route; then red goes looking, 0.19); three
    // days on, the Okhotsk SSBNs still hold their bastion (a standing patrol "hold": the enemy AI sends them nowhere else).
    // (JMSDF Sasebo ships start beside the Midway: Escort Flotilla 2 starts at sea off southern Kyushu, about 50 nm north-east
    // of CVBG Midway, still no contact in the first hour.)
    public static void TheHistoricalStartRuns()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Open();
        // ((Rework A) The first 10 min: the hour's miles at 6x, Movement.ShipMapFactor; the Sasebo landing is off it some 2 h in.)
        for (int step = 0; step < 6 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(10 / Movement.ShipMapFactor));
        Assert.True(sim.State.PendingEngagement == null, $"no contact before {sim.State.Now:HH:mm}Z: "
            + string.Join(", ", sim.State.PendingEngagement?.Contacts.Select(m => m.Name) ?? Enumerable.Empty<string>()));
        for (int step = 0; step < 3 * 24 * 6; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        foreach (string name in new[] { "Okhotsk Bastion Escort" })
        {
            TaskForce group = sim.State.TaskForces.Single(t => t.Name == name);
            Assert.True(group.AtSea && group.Position.Lat > 46 && group.Position.Lat < 58 && group.Position.Lon > 143 && group.Position.Lon < 156,
                $"{name} in the Okhotsk ({group.Position.Lat:0.0}, {group.Position.Lon:0.0})");
        }
    }

    // --- The AI's group doctrine (0.20: AI/CommanderGroups) ---------------------------------------------------

    private static TaskForce NewShip(CampaignState state, IUnitCatalog catalog, string unit, string port)
    {
        TaskForce ship = NewBoat(state, catalog, unit);
        ship.PortId = port;
        ship.Position = state.Position(Real.Base(port));
        return ship;
    }

    // One planning round (the doctrine runs in it), the AI's other plans for later.
    private static void Plan(CampaignSim sim)
    {
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
    }

    // Capital ships: the carriers (Kiev, Orel, Moskva) and the big cruisers (Kirov, Slava), not the other cruisers;
    // patrol craft the missile boats; submarines, ballistic boats and landing ships apart.
    public static void RedClassifiesItsShips()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        Commander.ShipRole Role(string unit) => sim.AI.Commander.RoleOf(new Hull { UnitIni = unit });
        foreach (string unit in new[] { "wp_takr_kiev", "wp_cv_orel", "wp_pkr_moskva", "wp_rkr_kirov", "usn_bb_iowa" })
            Assert.True(Role(unit) == Commander.ShipRole.Capital, $"{unit}: capital ({Role(unit)}, {catalog.Ship(unit).DisplacementT} t)");
        foreach (string unit in new[] { "wp_rkr_slava", "usn_cgn_alaska", "usn_cgn_long_beach_83", "usn_cgn_virginia", "usn_cgn_california", "wp_bpk_kara", "wp_rkr_kresta1", "wp_bpk_kresta2", "wp_rkr_kynda", "wp_bpk_udaloy", "wp_em_sovremenny", "wp_skr_krivak1", "plan_dd_luda1", "plan_ff_jianghu1" })
            Assert.True(Role(unit) == Commander.ShipRole.Escort, $"{unit}: escort ({Role(unit)}, {catalog.Ship(unit).DisplacementT} t)");
        foreach (string unit in new[] { "wp_ptg_osa2", "wp_ptg_tarantul", "wp_mrk_nanuchka", "plan_ptg_type_024" })
            Assert.True(Role(unit) == Commander.ShipRole.PatrolCraft, $"{unit}: patrol craft ({Role(unit)}, {catalog.Ship(unit).DisplacementT} t)");
        Assert.True(Role("wp_ss_kilo") == Commander.ShipRole.Submarine && Role("wp_ssbn_delta3") == Commander.ShipRole.Ballistic && Role("wp_bdk_ropucha") == Commander.ShipRole.Landing,
            "submarines, ballistic boats, landing ships");
    }

    // A capital group forms round a lone Kirov from the ships in its port: an AAW escort, two ASW escorts and a nuclear
    // submarine first, then escorts up to five; the patrol boat and the diesel boat left out of it. ((Rework B1) By its template, a
    // Kirov group: a Sovremenny (its AAW escort), an Udaloy, a Krivak, a Victor III; unnamed, it is "KUG-n".)
    public static void RedFormsACapitalGroup()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(OldRound, catalog);
        TaskForce kirov = NewShip(state, catalog, "wp_rkr_kirov", "magadan");
        foreach (string unit in new[] { "wp_em_sovremenny", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak1", "wp_ssn_victor3", "wp_ss_kilo", "wp_ptg_osa2" })
            NewShip(state, catalog, unit, "magadan");
        var sim = new CampaignSim(state, Nav, catalog);
        Plan(sim);
        Commander commander = sim.AI.Commander;
        string Said() => string.Join("; ", sim.State.TaskForces.Where(t => t.PortId == "magadan").Select(t => $"{t.Name}: {string.Join(", ", t.Ships.Select(s => s.UnitIni))}"));
        Assert.True(sim.State.TaskForces.Contains(kirov) && commander.KindOf(kirov) == Commander.GroupKind.Capital && kirov.TemplateId == "sov_kirov"
                    && System.Text.RegularExpressions.Regex.IsMatch(kirov.Name, "^KUG-\\d+$"), Said());
        Assert.True(kirov.Ships.Count >= 5 && kirov.Ships.Any(s => s.UnitIni == "wp_em_sovremenny") && kirov.Ships.Any(s => s.UnitIni == "wp_bpk_udaloy")
                    && kirov.Ships.Any(s => s.UnitIni == "wp_skr_krivak1") && kirov.Ships.Any(s => s.UnitIni == "wp_ssn_victor3"),
            $"the Kirov, its escorts and a nuclear boat: {Said()}");
        Assert.True(!kirov.Ships.Any(s => s.UnitIni == "wp_ss_kilo" || s.UnitIni == "wp_ptg_osa2"), $"not the diesel boat nor the patrol boat: {Said()}");
    }

    // Groups of a kind: patrol craft leave an escort group for a patrol group of their own; submarines sail in groups of
    // up to three of a kind (nuclear with nuclear, diesel with diesel). ((Rework B1) By template: SSN pairs and diesel pairs (1-2 a
    // group), never mixed; the Grishas a corvette division of their own (Grishas keep apart).)
    public static void RedGroupsByKind()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(OldRound, catalog);
        var ids = new HashSet<int>();
        foreach (string unit in new[] { "wp_ss_kilo", "wp_ss_kilo", "wp_ss_kilo", "wp_ss_kilo", "wp_ssn_victor3", "wp_ssn_victor3" })
            ids.Add(NewShip(state, catalog, unit, "korsakov").Ships[0].Id);
        var sim = new CampaignSim(state, Nav, catalog);

        Plan(sim);
        Commander commander = sim.AI.Commander;
        List<TaskForce> boats = sim.State.TaskForces.Where(t => t.Ships.Any(s => ids.Contains(s.Id))).ToList();
        string Said() => string.Join("; ", boats.Select(t => $"{t.Name}: {string.Join(", ", t.Ships.Select(s => s.UnitIni))}"));
        Assert.True(boats.All(t => t.Ships.Count <= 2 && t.Ships.Select(s => s.UnitIni).Distinct().Count() == 1) && boats.Count(t => t.Ships.All(s => s.UnitIni == "wp_ss_kilo")) == 2
                    && boats.Any(t => t.Ships.Count == 2 && t.Ships.All(s => s.UnitIni == "wp_ssn_victor3") && t.TemplateId == "sov_ssn"), $"two Kilo pairs, the two Victors: {Said()}");
        // (0.22 R4: in port there, or out on its coastal patrol off it, Commander.CoastalPatrols.)
        List<TaskForce> petropavlovsk = sim.State.TaskForces.Where(t => t.SideId == "red" && (t.PortId ?? t.SailedFrom) == "petropavlovsk" && t.Ships.Any(s => s.UnitIni == "wp_mpk_grisha3" || s.UnitIni == "wp_skr_krivak1")).ToList();
        Assert.True(petropavlovsk.Any(t => commander.KindOf(t) == Commander.GroupKind.Patrol && t.TemplateId == "sov_ovr" && t.Ships.Count(s => s.UnitIni == "wp_mpk_grisha3") == 2)
                    && !petropavlovsk.Any(t => t.Ships.Any(s => s.UnitIni == "wp_skr_krivak1") && t.Ships.Any(s => s.UnitIni == "wp_mpk_grisha3")),
            $"the Grishas a corvette division of their own: {string.Join("; ", petropavlovsk.Select(t => $"{t.Name}: {string.Join(", ", t.Ships.Select(s => s.UnitIni))}"))}");
    }

    // ((Rework B1) A group's room is the size drawn for it by its template: every red group of two or more full as it is; Petropavlovsk's
    // Krivak, alone since her Grishas formed their own corvette division at the start (Grishas keep apart), the one with room.)
    private static void RoomAtPetropavlovsk(CampaignState state)
    {
        foreach (TaskForce group in state.TaskForces.Where(t => t.SideId == "red" && t.TemplateId != null && t.Ships.Count > 1))
            group.TemplateSize = group.Ships.Count;
    }
    // A lone escort with no group to join in its port sails for a port where one has room. (Vladivostok's Novorossiysk Group had room
    // for it until 0.25.0's follow-ups moved that group to Cam Ranh Bay: now a group at Petropavlovsk, the nearest with room.)
    public static void RedLoneShipsSailToJoinAGroup()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(OldRound, catalog);
        TaskForce udaloy = NewShip(state, catalog, "wp_bpk_udaloy", "korsakov");
        RoomAtPetropavlovsk(state);
        var sim = new CampaignSim(state, Nav, catalog);
        Plan(sim);
        SideAiState red = sim.AI.Memory("red");
        Assert.True(red.TaskOf(udaloy.Id) is RegroupTask regroup && regroup.PortId == "petropavlovsk" && udaloy.AtSea && udaloy.DestinationPortId == "petropavlovsk",
            $"to Petropavlovsk ({red.TaskOf(udaloy.Id)?.Describe(sim.State)})");
    }

    // Organised once, the groups stay as they are: a second round splits, merges and renames nothing (no churn).
    public static void RedGroupsStayPut()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(Real, catalog);
        foreach (string unit in new[] { "wp_rkr_kirov", "wp_em_sovremenny", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak1", "wp_ssn_victor3", "wp_ss_kilo", "wp_ptg_osa2", "wp_ptg_osa2" })
            NewShip(state, catalog, unit, "magadan");
        // ((1.0.1 package 5, item 19) The groups' make-up, not the game master's cap: East Asia's start stands over it, and the trim takes idle
        // groups off between the two rounds (GameMasterCapTests).)
        state.NoShipCap = true;
        state.NoFarSea = true;
        var sim = new CampaignSim(state, Nav, catalog);
        Plan(sim);
        SideAiState red = sim.AI.Memory("red");
        Assert.True(sim.State.TaskForces.Where(t => t.PortId == "magadan").All(t => red.TaskOf(t.Id) == null), "(the groups at Magadan idle: the doctrine sees them again)");
        string Groups() => string.Join("; ", sim.State.TaskForces.Where(t => t.SideId == "red" && !t.AtSea && t.Convoy == null).OrderBy(t => t.Id)
            .Select(t => $"{t.Id} {t.Name}: {string.Join(",", t.Ships.Select(s => s.Id))}"));
        string before = Groups();
        sim.State.Now = sim.State.Now.AddHours(Commander.ReorganiseHours);
        Plan(sim);
        Assert.True(Groups() == before, $"unchanged: {before} | {Groups()}");
    }

    // (0.26, own ratings: 5+ marks a strong escort the AI prefers) A capital group completing itself takes a strong ASW escort
    // (ASW 5 or more) before weaker ones that came first: a Kirov at Magadan with four Krivaks rated ASW 3 and an Udaloy rated 7, the
    // Udaloy last in port; without the preference the Krivaks filled its ASW places and the Udaloy stayed out.
    public static void TheAiPrefersStrongEscorts()
    {
        FixedCatalog.HandRated = u => u == "wp_bpk_udaloy" ? (3, 3, 7) : u == "wp_skr_krivak1" ? (2, 1, 3) : ((int, int, int)?)null;
        try
        {
            var catalog = new GameHulls();
            CampaignState state = StateFactory.Create(OldRound, catalog);
            NewShip(state, catalog, "wp_rkr_kirov", "magadan");
            for (int i = 0; i < 4; i++)
                NewShip(state, catalog, "wp_skr_krivak1", "magadan");
            TaskForce udaloy = NewShip(state, catalog, "wp_bpk_udaloy", "magadan");
            Hull strong = udaloy.Ships[0];
            var sim = new CampaignSim(state, Nav, catalog);
            Plan(sim);
            TaskForce capital = sim.State.TaskForces.Single(t => t.Ships.Any(s => s.UnitIni == "wp_rkr_kirov"));
            Assert.True(capital.Ships.Contains(strong) && Commander.StrongEscort(catalog, strong, 2) && !Commander.StrongEscort(catalog, capital.Ships.First(s => s.UnitIni == "wp_skr_krivak1"), 2),
                $"the Udaloy with the Kirov: {string.Join(", ", capital.Ships.Select(s => s.UnitIni))}");
        }
        finally
        {
            FixedCatalog.HandRated = null;
        }
    }

    // A lone ship sailing to join a group gives up once that group has sailed (free again for the AI's next task).
    public static void RedRegroupEndsWhenTheGroupSails()
    {
        var catalog = new GameHulls();
        CampaignState state = StateFactory.Create(OldRound, catalog);
        TaskForce udaloy = NewShip(state, catalog, "wp_bpk_udaloy", "korsakov");
        RoomAtPetropavlovsk(state);
        var sim = new CampaignSim(state, Nav, catalog);
        Plan(sim);
        SideAiState red = sim.AI.Memory("red");
        Assert.True(red.TaskOf(udaloy.Id) is RegroupTask, "(sailing to join)");
        TaskForce group = sim.State.TaskForces.Single(t => t.Id == ((RegroupTask)red.TaskOf(udaloy.Id)).GroupId);
        sim.Orders.Sortie(group);
        Plan(sim);
        Assert.True(!(red.TaskOf(udaloy.Id) is RegroupTask), $"given up ({red.TaskOf(udaloy.Id)?.Describe(sim.State)})");
    }

    // Red keeps three fighter patrols of two up (0.20), apart from each other.
    public static void RedFliesThreeFighterPatrols()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        Plan(sim);
        List<AirMissionTask> caps = sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Where(t => t.Standing).ToList();
        Assert.True(caps.Count == Commander.StandingCaps && caps.All(t => t.Mission == AirMission.Cap && t.Count == 2)
                    && caps.All(a => caps.All(b => a == b || GeoPoint.DistanceNm(a.Point, b.Point) >= Commander.CapApartNm)),
            $"three patrols of two, apart: {string.Join("; ", caps.Select(t => $"{t.Callsign} x{t.Count} at {t.Point.Lat:0.0},{t.Point.Lon:0.0}"))}");
    }

    // Flags (0.21: the Japanese ships and the Constellation task force once flew wrong flags): a group flies
    // its ships' nation, not its home base's (JMSDF Escort Flotilla 2 at US-run Sasebo, the Constellation group at Darwin);
    // a squadron its aircraft's (the JASDF at US-run Misawa); a group formed at sea from Japanese ships, Japan's.
    public static void UnitsFlyTheirOwnFlag()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        string Flag(string name) => sim.State.TaskForces.Single(t => t.Name == name).Nation;
        Assert.True(Flag("Escort Flotilla 2") == "Japan" && Flag("CVBG Constellation") == "US" && Flag("CVBG Midway") == "US", $"{Flag("Escort Flotilla 2")}, {Flag("CVBG Constellation")}");
        Assert.True(Real.Base("sasebo").nation == "US" && Real.Base("darwin").nation == "Australia", "(their bases' nations)");
        Squadron jasdf = sim.State.Squadrons.Single(s => s.Name == "2nd Air Wing");
        Assert.True(jasdf.BaseId == "misawa" && Flags.OfSquadron(sim.State, jasdf) == "Japan", Flags.OfSquadron(sim.State, jasdf));
        // ((1.0.1, the new starting air forces: the 432nd TFW removed) The US Navy's VP-40 at Misawa.)
        Assert.True(Flags.OfSquadron(sim.State, sim.State.Squadrons.Single(s => s.Name == "VP-40")) == "US", "the US Navy at Misawa");
        // An older save's groups took their home base's flag: set right on loading (CampaignSim, Flags.Fix).
        sim.State.TaskForces.Single(t => t.Name == "Escort Flotilla 2").Nation = "US";
        sim.State.FlagsSet = false;
        var loaded = new CampaignSim(sim.State, Nav, catalog);
        Assert.True(loaded.State.TaskForces.Single(t => t.Name == "Escort Flotilla 2").Nation == "Japan", "fixed on loading");
    }

    // Chitose and Otaru gone (0.21): their F-4EJs split between Misawa and Atsugi, eight F/A-18s at Atsugi; a depot's
    // maximum is its own target and its production cap (Supply.CapacityOf, 0.21: depots showed more than their maximum).
    public static void JapanAndTheDepotsAsSet()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        Assert.True(Real.Base("chitose") == null && Real.Base("otaru") == null, "Chitose and Otaru gone");
        int F4ej(string field) => sim.State.Squadrons.Where(s => s.BaseId == field).SelectMany(s => s.Airframes).Count(a => a.UnitIni == "jasdf_f-4ej");
        // ((1.0.1, the new starting air forces) Two F-4EJs at each, two F/A-18s at Atsugi.)
        Assert.True(F4ej("misawa") == 2 && F4ej("atsugi") == 2, $"F-4EJs: {F4ej("misawa")} at Misawa, {F4ej("atsugi")} at Atsugi");
        Assert.True(sim.State.Squadrons.Where(s => s.BaseId == "atsugi").SelectMany(s => s.Airframes).Count(a => a.UnitIni == "usn_fa-18a") == 2, "two F/A-18s at Atsugi");
        foreach (BaseDefinition depot in Real.bases.Where(b => sim.State.IsDepot(b)))
        {
            BaseStock stock = sim.State.StockOf(depot.id), capacity = sim.Supply.CapacityOf(depot), target = sim.State.TargetOf(depot.id);
            Assert.True(stock.Ammo.All(a => a.Value <= capacity.AmmoOf(a.Key)) && stock.ShipFuelT <= capacity.ShipFuelT + 0.01 && stock.JetFuelT <= capacity.JetFuelT + 0.01,
                $"{depot.name}: within its maximum at the start");
            Assert.True(capacity.ShipFuelT > target.ShipFuelT, $"{depot.name}: more than its own target");
        }
        BaseDefinition sasebo = Real.Base("sasebo");
        Assert.True(sim.Supply.CapacityOf(sasebo).ShipFuelT == sim.State.TargetOf("sasebo").ShipFuelT, "another base: its target");
        // A minor port holds weapons too (0.21: minor ports also hold weapon stocks).
        Assert.True(sim.State.TargetOf("cairns").Ammo.Values.Sum() > 0, "Cairns holds weapons");
    }

    // JASDF Tsuiki (0.24.1: a new airbase in north Kyushu): blue's and Japan's, supplied from Sasebo (not beside it), with
    // the 8th Air Wing's four F-1s and the 304th Squadron's four F-4EJs, on land by the heightmap; an objective of both sides like
    // any air base; it falls with Sasebo (an airfield with a port is not invadable alone: Invasions.CapturePlace); and one of the
    // fields red may strike (Commander.StrikeBases: every airfield held by the other side, here a flight it saw near it).
    public static void JasdfTsuikiStartsBlueSuppliedFromSasebo()
    {
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        BaseDefinition tsuiki = Real.Base("tsuiki"), sasebo = Real.Base("sasebo");
        Assert.True(tsuiki != null && tsuiki.kind == BaseKind.AirBase && tsuiki.side == "blue" && tsuiki.nation == "Japan" && tsuiki.port == "sasebo" && tsuiki.income == 1
                    && sim.State.OwnerOf("tsuiki") == "blue", "an air base of blue's, Japan's, supplied from Sasebo");
        Assert.True(!tsuiki.colocated && Real.ColocatedPort(tsuiki) == null && GeoPoint.DistanceNm(sim.State.Position(tsuiki), sim.State.Position(sasebo)) > DynamicCampaignMod.Core.Data.CampaignDefinition.ColocatedNm,
                    "apart from Sasebo: a marker of its own");
        List<Squadron> there = sim.State.Squadrons.Where(s => s.BaseId == "tsuiki").ToList();
        int Count(string unit) => there.SelectMany(s => s.Airframes).Count(a => a.UnitIni == unit);
        // ((1.0.1, the new starting air forces) Two of each now.)
        Assert.True(there.Count == 2 && Count("jasdf_f-1") == 2 && Count("jasdf_f-4ej") == 2 && there.Sum(s => s.Airframes.Count) == 4 && there.All(s => s.SideId == "blue"),
                    $"four aircraft in two squadrons ({string.Join(", ", there.Select(s => s.Name))})");
        GeoPoint field = BattleFields.PlaceOf(tsuiki);
        Assert.True(!Nav.IsWater(field) && tsuiki.field.unit == "airfield_small_1" && tsuiki.field.heading is double h && h >= 60 && h <= 68, $"its runway on land ({field.Lat:0.0000}, {field.Lon:0.0000})");
        BaseStock stock = sim.State.StockOf("tsuiki");
        Assert.True(stock.JetFuelT > 0 && stock.Ammo.Values.Sum() > 0, "stocked as the other air bases are (jet fuel and its aircraft's weapons)");
        // Both sides have it among their objectives: red must take it, blue must keep it.
        Assert.True(Victory.Objectives(sim.State, "red").Contains(tsuiki) && Victory.Objectives(sim.State, "blue").Contains(tsuiki), "a victory objective of both sides");
        // It can't be invaded alone; it changes hands with Sasebo.
        Assert.True(!sim.Invasions.Invadable(tsuiki, "red") && sim.Invasions.Invadable(sasebo, "red") && sim.Invasions.CapturePlace(sasebo).Contains(tsuiki), "falls with Sasebo");
        // One of red's strike candidates: every airfield held by the other side; a flight it saw near it counts as aircraft there.
        Assert.True(Real.bases.Any(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) is string owner && owner != "red" && b == tsuiki), "an airfield of the other side");
        // ((Rework P1) Its plan counts the eight really there; what a flight saw near it counts only blind, F7's override, CampaignState.EnemyBlind.)
        Assert.True(sim.AI.Commander.KnownAircraft(sim.AI.View("red"), tsuiki) == 4, "red knows the four aircraft at Tsuiki");
        sim.State.EnemyBlind = true;
        sim.State.IntelOf("red").Contacts[99001] = new Contact { MoverId = 99001, Kind = ContactKind.Air, Position = GeoPoint.Offset(field, 0, 20), LastSeen = sim.State.Now, Count = 3 };
        Assert.True(sim.AI.Commander.KnownAircraft(sim.AI.View("red"), tsuiki) == 3, "blind: red counts the aircraft it saw at Tsuiki");
    }

    // (0.25.0's follow-ups: a force threatening Australia between Java and the Banda Sea, a surface action group and submarines;
    // more subs deployed further in the Pacific, 8-10 in pairs over the central and south Pacific lanes; the Kamchatka Flotilla's
    // surface ships taken off) Red opens with them at sea where campaign.json puts them, on open water, each with a standing patrol on
    // open water (so the AI keeps them on station: a patrol it takes up again after any mission, never reorganised, refilled if sunk);
    // the far pairs all nuclear (30 days at sea, not 10); and a day in, none is on its way home: each on its patrol, out at sea, near it.
    // (After that: the second Kiev group, Novorossiysk's, starts at Cam Ranh Bay, not Vladivostok.)
    // ((1.0.4: red's ocean presence, as drawn on the map, about half) Each far pair is one
    // boat now, still nuclear, still on its patrol: five boats far out, ten before.)
    public static void RedOpensWithTheJavaForceAndTheSubmarineOffensive()
    {
        var expected = new Dictionary<string, (string Base, string[] Units)>
        {
            ["Surabaya Surface Action Group"] = ("surabaya", new[] { "wp_bpk_kara", "wp_bpk_kashin", "wp_skr_krivak1", "wp_skr_krivak2" }),
            ["Timor Sea Submarine Patrol"] = ("surabaya", new[] { "wp_ss_kilo" }),
            ["Arafura Sea Submarine Patrol"] = ("surabaya", new[] { "wp_ss_foxtrot" }),
            ["Kamchatka Flotilla"] = ("petropavlovsk", new[] { "wp_ssgn_echo2" }),
            ["Hawaiian Approaches Submarine Patrol"] = ("petropavlovsk", new[] { "wp_ssn_victor3" }),
            ["Midway Submarine Patrol"] = ("petropavlovsk", new[] { "wp_ssn_victor1" }),
            ["Marianas Submarine Patrol"] = ("cam_ranh", new[] { "wp_ssgn_charlie1" }),
            ["South Pacific Submarine Patrol"] = ("cam_ranh", new[] { "wp_ssgn_echo2" }),
        };
        string[] far = { "Kamchatka Flotilla", "Hawaiian Approaches Submarine Patrol", "Midway Submarine Patrol", "Marianas Submarine Patrol", "South Pacific Submarine Patrol" };
        var catalog = new GameHulls();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        var groups = new Dictionary<string, TaskForce>();
        // (And the second Kiev group moved from Vladivostok to Cam Ranh: the Novorossiysk Group in port there, the
        // Minsk Group still Vladivostok's, at sea with the Sasebo landing.)
        TaskForce novorossiysk = sim.State.TaskForces.Single(t => t.Name == "Novorossiysk Group");
        Assert.True(!novorossiysk.AtSea && novorossiysk.PortId == "cam_ranh" && Real.forces.Single(f => f.name == "Novorossiysk Group").@base == "cam_ranh"
                    && novorossiysk.Ships.Any(s => s.UnitIni == "wp_takr_kiev") && Real.forces.Single(f => f.name == "Minsk Group").@base == "vladivostok",
            $"the Novorossiysk Group at Cam Ranh Bay ({novorossiysk.PortId})");
        foreach (var (name, (home, units)) in expected)
        {
            ForceDefinition force = Real.forces.Single(f => f.name == name);
            TaskForce group = sim.State.TaskForces.Single(t => t.Name == name);
            groups[name] = group;
            Assert.True(force.side == "red" && force.@base == home && group.SideId == "red" && group.AtSea
                        && group.Ships.Select(s => s.UnitIni).OrderBy(u => u, StringComparer.Ordinal).SequenceEqual(units),
                $"{name}: red's, from {force.@base}, at sea: {string.Join(", ", group.Ships.Select(s => s.UnitIni))}");
            var at = new GeoPoint(force.at[0], force.at[1]);
            Assert.True(Nav.IsNavigable(at) && new[] { 0.0, 90, 180, 270 }.All(b => Nav.IsWater(GeoPoint.Offset(at, b, 10))), $"{name} on open water ({at.Lat}, {at.Lon})");
            PatrolDefinition patrol = Real.patrols.SingleOrDefault(p => p.force == name);
            Assert.True(patrol != null && !patrol.hold && patrol.points.Count >= 3 && patrol.points.All(p => Nav.IsNavigable(new GeoPoint(p[0], p[1]))),
                $"{name}: a standing patrol on open water");
        }
        // Five nuclear boats far out (five pairs before 1.0.4), the Java force's two diesel boats nearer home.
        Assert.True(far.All(n => groups[n].Ships.Count == 1 && groups[n].Ships.All(s => catalog.Ship(s.UnitIni).Nuclear)
                                 && AiTask.SeaDaysLeft(sim.State, catalog, groups[n]) > AiTask.NuclearSeaDays - 3), "the far boats nuclear, 30 days at sea");
        // (Where they lie: across the lanes out of Pearl Harbor and south of the equator; the Java force between Java and the Banda Sea, its
        // boats nearer Darwin.)
        GeoPoint Of(string id) => sim.State.Position(Real.Base(id));
        Assert.True(GeoPoint.DistanceNm(groups["Hawaiian Approaches Submarine Patrol"].Position, Of("pearl_harbor")) < 500
                    && groups["South Pacific Submarine Patrol"].Position.Lat < 0 && groups["Midway Submarine Patrol"].Position.Lon > 180
                    && GeoPoint.DistanceNm(groups["Marianas Submarine Patrol"].Position, Of("guam")) < 600, "spread over the central and south Pacific");
        TaskForce sag = groups["Surabaya Surface Action Group"];
        Assert.True(sag.Position.Lon > 115 && sag.Position.Lon < 128 && GeoPoint.DistanceNm(sag.Position, Of("darwin")) < 700
                    && new[] { "Timor Sea Submarine Patrol", "Arafura Sea Submarine Patrol" }.All(n => GeoPoint.DistanceNm(groups[n].Position, Of("darwin")) < GeoPoint.DistanceNm(sag.Position, Of("darwin"))),
            "the Java force threatens Darwin, its boats ahead of it");

        sim.Open();
        SideAiState red = sim.AI.Memory("red");
        // ((Rework A: time on station a sixth, fuel by the mile) 4 h in: a day's miles at 6x, Movement.ShipMapFactor; a day in, the SAG
        // has sailed six days' worth and turns home to refuel.)
        for (int step = 0; step < 24 * 6 / Movement.ShipMapFactor; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        foreach (var (name, group) in groups)
        {
            AiTask task = red.TaskOf(group.Id);
            PatrolDefinition patrol = Real.patrols.Single(p => p.force == name);
            double fromPatrol = patrol.points.Min(p => GeoPoint.DistanceNm(group.Position, new GeoPoint(p[0], p[1])));
            Assert.True(sim.State.TaskForces.Contains(group) && group.AtSea && group.DestinationPortId == null && task is PatrolTask { Resupplying: false } && group.Route.Count > 0
                        && fromPatrol < 250 && AiTask.NeedsPort(sim.State, catalog, group) == null,
                $"{name} 4 h in: on its patrol, not homeward ({task?.Describe(sim.State)}; {fromPatrol:0} nm from it, port {group.DestinationPortId})");
        }
    }
}
