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
using DynamicCampaignMod.Game.Battle;

// Atlantic 1972: Hold the Gap, built section by section, now playable: loaded and validated as the game loads
// it.
internal static class AtlanticTests
{
    private const string Folder = "atlantic_1972_hold_the_gap";
    private static CampaignDefinition _gap;
    private static Heightmap _heights;
    private static NavGrid _nav;

    private static CampaignDefinition Gap => _gap ??= LoadPlayable();
    private static Heightmap Heights => _heights ??= Heightmap.Load(Gap.bounds, TestPaths.Heightmap).Carve(Gap.straits);
    private static NavGrid Nav => _nav ??= new NavGrid(Heights, Gap.bounds);

    // (Built while "comingSoon", it was loaded as a draft with that off; playable now, as it is.)
    private static CampaignDefinition LoadPlayable()
    {
        CampaignDefinition gap = CampaignDefinition.Load(TestPaths.Campaign(Folder));
        Assert.True(!gap.comingSoon && gap.PlayableSides().Single().id == "blue", "playable, as NATO");
        return gap;
    }

    private static GeoPoint At(BaseDefinition b) => new GeoPoint(b.lat, b.lon);

    // The bases of the base list as cut after the first look (28 removed, Sinop added, a port for
    // every airfield: 102 entries), each under one of its side's nations, the captured ones red: Norway but Oslo, West Germany, Jutland,
    // the Danish islands and the Straits (the Faroes stay NATO's); North America and the Warsaw Pact are home soil, Egypt and Syria are
    // not. Every airfield has its port. The depots are the plan's, Kaliningrad's for Baltiysk's (removed); red earns at least what
    // blue does, as in Pacific 1985 and Red Tide. ((Rework H1b: Spain removed from the campaign altogether) Less Ferrol, Cartagena
    // and Torrejón: 99. (Reykjavik Airport dropped) Less the empty Reykjavík Airport, so Keflavik is
    // Reykjavík's only airfield: 98. (Vasylkiv added) Plus the Soviet field at Vasylkiv, near Kiev, so Pact
    // fighters can rebase between the Baltic and the Black Sea: 99. ((1.0.1 package 7: ports removed) Less Rønne,
    // Gdynia, Liepāja and Świnoujście: 95. (1.0.2: the three airfields that served them removed) Less Rønne Airport, Babie Doły
    // and Peenemünde: 92. (1.0.3: both Rønne bases back in) Plus Rønne and Rønne Airport again: 94.)
    public static void TheBasesAreThePlans()
    {
        Assert.True(Gap.bases.Count == 94 && new[] { "gdynia", "liepaja", "swinoujscie", "babie_doly", "peenemunde" }.All(id => Gap.Base(id) == null) && Gap.Base("reykjavik_field") == null && Gap.Base("vasylkiv")?.homeland == true, $"{Gap.bases.Count} bases");
        Assert.True(Gap.ColocatedAirfield(Gap.Base("bornholm"))?.id == "ronne_field", "Rønne Airport is Rønne's airfield");
        Assert.True(Gap.ColocatedAirfield(Gap.Base("reykjavik"))?.id == "keflavik", "Keflavik is Reykjavík's airfield");
        foreach (BaseDefinition b in Gap.bases)
            Assert.True(Gap.Side(b.side).nations.Contains(b.nation), $"{b.id}: {b.nation} is one of {b.side}'s nations");
        string[] captured = { "tromso", "tromso_field", "bodo", "bodo_harbour", "haakonsvern", "sola", "trondheim", "orland", "kiel", "schleswig", "wilhelmshaven",
                              "nordholz", "frederikshavn", "aalborg", "copenhagen", "kastrup", "bornholm", "ronne_field", "istanbul", "yesilkoy" };
        Assert.True(Gap.bases.Where(b => b.captured).Select(b => b.id).OrderBy(x => x).SequenceEqual(captured.OrderBy(x => x)),
                    "captured: " + string.Join(", ", Gap.bases.Where(b => b.captured).Select(b => b.id)));
        Assert.True(captured.All(id => Gap.Base(id).side == "red"), "taken by red");
        Assert.True(new[] { "horten", "rygge", "torshavn", "vagar", "den_helder" }.All(id => Gap.Base(id).side == "blue"), "Oslo, the Faroes and the Netherlands NATO's");
        Assert.True(Gap.bases.Where(b => b.kind == BaseKind.AirBase).All(b => b.port != null && Gap.Base(b.port) is BaseDefinition p && p.side == b.side),
                    "every airfield tied to a port of its side: " + string.Join(", ", Gap.bases.Where(b => b.kind == BaseKind.AirBase && b.port == null).Select(b => b.id)));
        Assert.True(Gap.Base("sinop").side == "blue" && Gap.Base("sinop_field").port == "sinop", "Sinop on Turkey's Black Sea coast");
        foreach (string id in new[] { "alexandria", "tartus", "nouzha" })
            Assert.True(Gap.Base(id).side == "red" && !Gap.Base(id).homeland, $"{id}: red, an objective");
        Assert.True(Gap.bases.Where(b => b.homeland && b.side == "blue").All(b => b.nation == "US" || b.nation == "Canada"), "blue's home soil is North America");
        Assert.True(Gap.bases.Where(b => b.side == "red" && !b.captured && b.nation is "Soviet" or "DDR" or "Poland" or "Bulgaria" or "Romania").All(b => b.homeland), "the Warsaw Pact's own bases are home soil");
        Assert.True(Gap.bases.Where(b => b.depot).Select(b => b.id).OrderBy(x => x)
            .SequenceEqual(new[] { "leningrad", "norfolk", "sevastopol", "severodvinsk" }), "the depots (only in the rear; Faslane, Naples, Severomorsk, Kaliningrad, Alexandria no longer)");
        Assert.True(Gap.Base("halifax").supplyFrom == "norfolk" && (Gap.Base("halifax").topsUp?.Count ?? 0) == 0, "Halifax a port fed from Norfolk");
        Assert.True(Gap.Side("blue").nations[0] == "US" && Gap.Side("red").aiOnly && Gap.PlayableSides().Single().id == "blue", "NATO played, US first");
        int Income(string side) => Gap.bases.Where(b => b.side == side).Sum(b => b.income);
        Assert.True(Income("red") >= Income("blue"), $"red earns {Income("red")} a day, blue {Income("blue")}");
    }

    // Each side can win (Sim/Victory): every base it must take can be taken from the sea, a port or a portless airfield with water
    // within Invasions.InvadeNm that its ships reach from its first depot; an airfield with a port falls with that port, which must be
    // one of its objectives too. (Søndrestrøm, inland on Greenland, is no objective for red: as Hawaii's for red in Pacific 1985.)
    public static void EachSideCanTakeWhatItNeeds()
    {
        foreach (string side in new[] { "blue", "red" })
        {
            List<BaseDefinition> objectives = Gap.bases.Where(b => !(b.homeland && b.side != side) && !b.IsObjectiveExemptFor(side) && b.side != side).ToList();
            GeoPoint depot = At(Gap.bases.First(b => b.depot && b.side == side));
            var cut = new List<string>();
            foreach (BaseDefinition b in objectives)
            {
                if (b.kind == BaseKind.AirBase && b.port != null)
                {
                    if (!objectives.Contains(Gap.Base(b.port)))
                        cut.Add($"{b.id} (its port {b.port} is no objective)");
                    continue;
                }
                List<GeoPoint> way = Nav.FindPath(depot, At(b));
                if (way == null || GeoPoint.DistanceNm(way[way.Count - 1], At(b)) > Invasions.InvadeNm)
                    cut.Add(b.id);
            }
            Assert.True(cut.Count == 0, $"{side} can't take: {string.Join(", ", cut)}");
            Assert.True(objectives.Count > 0, $"{side} has objectives");
        }
        Assert.True(Gap.Base("sondrestrom").IsObjectiveExemptFor("red"), "Søndrestrøm, out of red's reach");
    }

    // Every port reaches water, and its egress (where its groups sail out to) is open water within reach by sea.
    public static void EveryPortReachesOpenWater()
    {
        foreach (BaseDefinition b in Gap.bases.Where(b => b.kind != BaseKind.AirBase))
        {
            Assert.True(Nav.TryNearestSea(At(b), out _, out _), $"{b.id}: no navigable water nearby");
            GeoPoint? egress = Orders.Egress(Nav, At(b), out double outNm);
            Assert.True(egress is GeoPoint e && Nav.IsOpenWater(e) && Nav.SameSea(At(b), e), $"{b.id}: its egress in open water ({egress?.Lat:0.00},{egress?.Lon:0.00})");
            Assert.True(outNm <= Orders.EgressSearchNm + 2, $"{b.id}: its egress {outNm:0.0} nm out");
        }
    }

    // One sea: every port reaches Norfolk by sea (the Black Sea through the Straits, the Baltic through the Danish straits), and the
    // convoy routes run (Norfolk to the Clyde, Norfolk to Naples and Souda Bay through Gibraltar).
    public static void EveryPortReachesNorfolk()
    {
        GeoPoint norfolk = At(Gap.Base("norfolk"));
        var none = Gap.bases.Where(b => b.kind != BaseKind.AirBase && b.id != "norfolk" && Nav.FindPath(At(b), norfolk) == null).Select(b => b.id).ToList();
        Assert.True(none.Count == 0, "no route to Norfolk: " + string.Join(", ", none));
        foreach (string to in new[] { "faslane", "naples", "souda_bay" })
            Assert.True(Nav.FindPath(norfolk, At(Gap.Base(to))) != null, $"Norfolk -> {to}");
    }

    // (campaign.json "straits") The Bosporus and the Dardanelles are land at the heightmap's 0.05°: carved, the Black Sea Fleet reaches
    // the Aegean; uncarved, it doesn't. A strait must lie in the theatre.
    public static void TheStraitsOpenTheBlackSea()
    {
        GeoPoint sevastopol = At(Gap.Base("sevastopol")), aegean = new GeoPoint(39.0, 25.0);
        Assert.True(Nav.FindPath(sevastopol, aegean) != null, "through the Straits, carved");
        var uncarved = new NavGrid(Heightmap.Load(Gap.bounds, TestPaths.Heightmap), Gap.bounds);
        Assert.True(uncarved.FindPath(sevastopol, aegean) == null, "no way through uncarved (the reason for them)");
        Assert.True(Heights.At(41.03, 29.02) == Heightmap.ChannelDepthM, "the Bosporus (land in the heightmap at Rumelihisarı) carved at its depth");

        string bad = Path.Combine(Path.GetTempPath(), "dcm_atlantic_draft", "bad_strait.json");
        File.WriteAllText(bad, "{ \"name\": \"T\", \"bounds\": { \"latMin\": 30, \"latMax\": 40, \"lonMin\": 20, \"lonMax\": 30 },"
                               + " \"sides\": [ { \"id\": \"blue\", \"name\": \"B\" }, { \"id\": \"red\", \"name\": \"R\" } ],"
                               + " \"straits\": [ { \"name\": \"Nowhere\", \"points\": [ [35, 25], [45, 25] ] } ] }");
        try
        {
            CampaignDefinition.Load(bad);
            Assert.True(false, "a strait out of the theatre loaded");
        }
        catch (InvalidDataException e)
        {
            Assert.True(e.Message.Contains("strait \"Nowhere\""), e.Message);
        }
    }

    // Every airfield is one of the game's airbases in a variant it has, standing on its real runway, which is land in the game's own
    // battle terrain (its 1/120° DEM, Geo/Seabed: the coarse heightmap has some coastal runways as sea, and moving them onto its land
    // put them on hillsides). A wet one names the nearest DEM land to move it to.
    public static void EveryAirfieldIsOnLand()
    {
        var dem = new SeabedFiles(Path.GetDirectoryName(TestPaths.Heightmap), p => Nav.DepthM(p));
        var wet = new List<string>();
        foreach (BaseDefinition b in Gap.bases.Where(b => b.kind == BaseKind.AirBase))
        {
            string unit = b.field?.unit, variant = b.field?.variant ?? "Default";
            Assert.True(unit != null && FieldDefinition.Airbases.ContainsKey(unit), $"{b.id}: one of the game's airbases ({unit})");
            string variants = File.ReadAllText(Path.Combine(TestPaths.Units, "land_units", unit + "_variants.ini"));
            Assert.True(variants.Contains($"[{variant}]"), $"{b.id}: {unit} has a {variant}");
            GeoPoint at = BattleFields.PlaceOf(b);
            if (dem.Around(at).DepthM(at) < 0)
                continue;
            GeoPoint? land = null;
            for (int ring = 1; ring <= 30 && land == null; ring++)
                for (int i = -ring; i <= ring && land == null; i++)
                    for (int j = -ring; j <= ring && land == null; j++)
                    {
                        var p = new GeoPoint(at.Lat + i / 240.0, at.Lon + j / 240.0 / Math.Cos(at.Lat * Math.PI / 180));
                        if (Math.Max(Math.Abs(i), Math.Abs(j)) == ring && dem.Around(p).DepthM(p) < 0)
                            land = p;
                    }
            wet.Add($"{b.id} at {at.Lat:0.0000},{at.Lon:0.0000} ({dem.Around(at).DepthM(at):0} m deep; land at {land?.Lat:0.0000},{land?.Lon:0.0000})");
        }
        Assert.True(wet.Count == 0, "runways on water in the game's terrain: " + string.Join("; ", wet));
    }

    private static string GameIni(string folder, string file) => Path.Combine(TestPaths.Units, folder, file + ".ini");

    private static int IniInt(string path, string key) =>
        int.Parse(File.ReadLines(path).Select(l => l.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim())
            .First(l => l.StartsWith(key + "=", StringComparison.Ordinal)).Substring(key.Length + 1).Trim());

    // The order of battle (121 forces): every unit one of the game's; every group at sea on navigable water its
    // base reaches, its patrol's points too; every field holding its aircraft (the airbase's AircraftCapacity, large aircraft only where
    // its model takes them); an allied air force flying a squadron of its own nation (no other markings); and
    // Forrestal's 1972 wing (CVW-17) of the game's squadrons, within her deck.
    public static void TheOrderOfBattleIsThePlans()
    {
        // ((Rework H1b) Spain removed: its two destroyers and Escuadrón 202's F-5As with it.)
        // ((Game 0.9) The UK's three squadrons, one of each type as every nation here: Nimrods and Harriers at Lossiemouth, Vulcans at Akrotiri.)
        // ((Helicopters removed: they do not work on the campaign map) Flottille 32F's Super Frelons removed.)
        // ((1.0.1 data) El Nouzha's MiG-21s one squadron (Egyptian Fighters, 42: 72106e71); the new starting air forces with 404
        // Squadron and Esquadra 601 removed (459523f1): 108.) ((1.0.2, bf23175f, merged into 1.0.3) The Volksmarine Fighters merged into the Polish
        // Coastal Fighters at Chkalovsk: 107.)
        Assert.True(Gap.forces.Count == 107, $"{Gap.forces.Count} forces");
        int Ships(string side) => Gap.forces.Where(f => f.side == side && f.type == ForceType.Surface).SelectMany(f => f.units).Sum(u => ForceDefinition.ParseUnit(u).Count);
        // ((1.0.4: red's ocean submarines cut, about half) Nine of red's boats out in the ocean gone: 173.)
        Assert.True(Ships("blue") == 110 && Ships("red") == 173, $"ships: blue {Ships("blue")}, red {Ships("red")}");
        // (The cut: halved by class, but no navy's only ship of a kind: its cruiser, its replenishment ships, and a Sixth
        // Fleet submarine moved off La Maddalena, not lost with it.)
        string named = string.Join("; ", Gap.forces.SelectMany(f => f.units));
        string kept = string.Join(", ", new[] { "Colbert", "Vittorio Veneto", "De Zeven Provinciën", "HMCS Provider", "RFA Olmeda", "Pogy" }.Where(n => !named.Contains(n)));
        Assert.True(kept == "", "lost in the cut: " + kept);
        foreach (ForceDefinition f in Gap.forces)
            foreach (string u in f.units)
            {
                string unit = ForceDefinition.ParseUnit(u).Unit;
                Assert.True(File.Exists(GameIni(f.type == ForceType.Air ? "aircraft" : "vessels", unit)), $"{f.name}: {unit} is one of the game's");
            }
        string aground = string.Join("; ", Gap.forces.Where(f => f.at != null)
            .Where(f => !Nav.IsNavigable(new GeoPoint(f.at[0], f.at[1])) || Nav.FindPath(At(Gap.Base(f.@base)), new GeoPoint(f.at[0], f.at[1])) == null)
            .Select(f => $"{f.name} at {f.at[0]}, {f.at[1]}")
            .Concat(Gap.patrols.SelectMany(p => p.points
                .Where(pt => !Nav.IsNavigable(new GeoPoint(pt[0], pt[1])) || Nav.FindPath(At(Gap.Base(Gap.forces.First(f => f.name == p.force).@base)), new GeoPoint(pt[0], pt[1])) == null)
                .Select(pt => $"{p.force}'s patrol at {pt[0]}, {pt[1]}"))));
        Assert.True(aground == "", "not on navigable water its base reaches: " + aground);
        foreach (var field in Gap.forces.Where(f => f.type == ForceType.Air).GroupBy(f => Gap.Base(f.@base)))
        {
            var based = field.SelectMany(f => f.units.Select(ForceDefinition.ParseUnit)).ToList();
            string model = field.Key.field.unit;
            int capacity = IniInt(GameIni("land_units", model), "AircraftCapacity");
            Assert.True(based.Sum(u => u.Count) <= capacity, $"{field.Key.id}: room for {based.Sum(u => u.Count)} aircraft ({capacity})");
            foreach (var (unit, _) in based)
            {
                string size = File.ReadLines(GameIni("aircraft", unit)).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Size=", StringComparison.Ordinal))?.Substring(5);
                Assert.True(size is not ("Large" or "VeryLarge") || FieldDefinition.TakesLarge(model), $"{field.Key.id}: {model} takes the {unit}");
            }
        }
        foreach (ForceDefinition f in Gap.forces.Where(f => f.nation != null && f.type == ForceType.Air))
            foreach (string u in f.units)
            {
                string unit = ForceDefinition.ParseUnit(u).Unit;
                Assert.True(File.ReadLines(GameIni("aircraft", unit + "_squadrons")).Any(l => l.Trim() == "Nation=" + f.nation), $"{f.name}: the game has a {f.nation} squadron of {unit}");
            }
        var wing = Gap.airWings["usn_cv_forrestal_75"];
        int aboard = 0;
        foreach (var line in wing.Where(l => l.Value != ""))
            foreach (string part in line.Value.Split('|'))
            {
                string[] sq = part.Split(',');
                Assert.True(File.ReadLines(GameIni("aircraft", line.Key + "_squadrons")).Any(l => l.Trim().StartsWith($"[{sq[0]}]", StringComparison.Ordinal)), $"{line.Key} {sq[0]}");
                aboard += int.Parse(sq[1]);
            }
        Assert.True(aboard == 79 && aboard <= IniInt(GameIni("vessels", "usn_cv_forrestal_75"), "AircraftCapacity"), $"Forrestal's wing: {aboard}");
        Assert.True(wing["usn_s-3a"] == "" && wing["usn_ea-6b"] == "", "no S-3A or EA-6B in 1972");
        // (Enterprise does not start with F-14s.) Enterprise, when ordered, comes with Forrestal's 1972 wing.
        var enterprise = Gap.airWings["usn_cvn_enterprise"];
        Assert.True(enterprise["usn_f-14a"] == "" && enterprise["usn_s-3a"] == "" && enterprise["usn_ea-6b"] == "" && enterprise["usn_f-4j"] != "", "Enterprise: F-4Js, no F-14A");
        // (The F-15A at Fleet Admiral; (1.0.3, d23-era, in service only from 1976) kept at a higher
        // price, 160 an aircraft like the F-14A: a top-rank reward, EraTests' one exception.)
        Assert.True(Gap.catalogue.Single(e => e.unit == "usaf_f-15a").tier == Gap.ranks["blue"].Count - 1 && Gap.values["usaf_f-15a"] == 160, "the F-15A at Fleet Admiral, 160");
        // (NATO's air cut to 1/3, ships to 1/2 while keeping the same diversity, the US ships at Norfolk left alone.) One squadron of
        // each aircraft type and nation, about a third of the 257 aircraft; Norfolk's 30 ships as they were.
        // ((The new start) 16 squadrons: Flottille 32F's helicopters removed.)
        var squadrons = Gap.forces.Where(f => f.side == "blue" && f.type == ForceType.Air).ToList();
        int aircraft = squadrons.SelectMany(f => f.units).Sum(u => ForceDefinition.ParseUnit(u).Count);
        // ((1.0.1, the new starting air forces: NATO 90 to 26, 404 Squadron and Esquadra 601 removed) 26 aircraft in 14 squadrons.)
        Assert.True(aircraft == 26, $"{aircraft} land aircraft");
        Assert.True(squadrons.GroupBy(f => (ForceDefinition.ParseUnit(f.units[0]).Unit, f.nation ?? "US")).All(g => g.Count() == 1) && squadrons.Count == 14, $"{squadrons.Count} squadrons, one of each type and nation");
        Assert.True(Gap.forces.Where(f => f.side == "blue" && f.type == ForceType.Surface && f.@base == "norfolk").SelectMany(f => f.units).Sum(u => ForceDefinition.ParseUnit(u).Count) == 30, "Norfolk's ships untouched");
    }

    // The opening landings: the Northern Fleet's for Reykjavík (Keflavik falls with it) with the Kresta I Group,
    // the Black Sea Fleet's for Souda Bay with the Moskva Group, at sea and loaded, each with the battalions the AI needs.
    public static void TheOpeningLandingsSailForIcelandAndCrete()
    {
        CampaignState state = StateFactory.Create(Gap, new FixedCatalog());
        var sim = new CampaignSim(state, Nav, new FixedCatalog());
        foreach (var (landing, escort, target) in new[] { ("Northern Fleet Landing Group", "Kresta I Group", "reykjavik"), ("Black Sea Landing Group", "Moskva Group", "souda_bay") })
        {
            TaskForce group = state.TaskForces.First(t => t.Name == landing);
            Assert.True(group.AtSea && group.SideId == "red", $"{landing}: at sea");
            Assert.True(!state.TaskForces.Any(t => t.Name == escort), $"{escort} joined it");
            Assert.True(sim.Invasions.Battalions(group) >= Invasions.AiBattalions, $"{landing}: {sim.Invasions.Battalions(group)} battalions");
            Assert.True(Gap.invasions.Any(i => i.landing == landing && i.target == target), $"{landing} for {target}");
        }
        Assert.True(Gap.Base("keflavik").port == "reykjavik", "Keflavik falls with Reykjavík");
    }

    // (1.0.1 rq-data, a player's request: East German, Polish and Egyptian MiG-21 liveries) The game has them (wp_mig-21_squadrons.ini: JG 1 in
    // East German camouflage, 11. PLM in Polish colours, Egyptian No. 2 Squadron), and the 1972 campaigns' Volksmarine, Polish and Egyptian MiG-21
    // squadrons fly them in a battle: their flag is their nation's (the squadron's own "nation"), and that nation's first squadron of the type is
    // their livery (AircraftSpec.SquadronOf, written as SquadronReference and on a field's parked aircraft); the Soviet ones keep the Default.
    public static void ThePactsMigsFlyTheirNationsLiveries()
    {
        var catalog = new RedTideTests.LandFlags();
        AircraftSpec mig = catalog.Aircraft("wp_mig-21");
        Assert.True(mig.SquadronOf("DDR") == "Squadron15" && mig.SquadronOf("Poland") == "Squadron20" && mig.SquadronOf("Egypt") == "Squadron24"
                    && mig.SquadronOf("Soviet") == null, "the game's squadrons: " + string.Join(", ", new[] { "DDR", "Poland", "Egypt", "Soviet" }.Select(n => $"{n} {mig.SquadronOf(n)}")));
        foreach (string folder in new[] { Folder, "atlantic_1972_red_storm_rising" })
        {
            CampaignState state = StateFactory.Create(CampaignDefinition.Load(TestPaths.Campaign(folder)), catalog);
            // ((1.0.2: merged at Chkalovsk) The Volksmarine Fighters' MiG-21s are the Polish Coastal Fighters' now: one MiG-21 squadron
            // at Chkalovsk, and Ämari empty (Red Storm Rising's Career air start there: "Ämari stands empty").)
            Assert.True(state.Squadrons.All(s => s.Name != "Volksmarine Fighters" && s.BaseId != "amari")
                        && state.Squadrons.Count(s => s.BaseId == "chkalovsk" && s.Airframes.Any(a => a.UnitIni == "wp_mig-21")) == 1, $"{folder}: one MiG-21 squadron at Chkalovsk, Ämari empty");
            foreach (var (name, nation, livery) in new[] { ("Polish Coastal Fighters", "Poland", "Squadron20"), ("Egyptian Fighters", "Egypt", "Squadron24") })
            {
                Squadron squadron = state.Squadrons.FirstOrDefault(s => s.Name == name);
                Assert.True(squadron != null, $"{folder}: {name}");
                List<Airframe> migs = squadron.Airframes.Where(a => a.UnitIni == "wp_mig-21").ToList();
                Assert.True(migs.Count > 0 && Flags.OfAirframes(state, squadron, "wp_mig-21", migs) == nation
                            && mig.SquadronOf(Flags.OfAirframes(state, squadron, "wp_mig-21", migs)) == livery, $"{folder}: {name}'s MiG-21s fly {livery}");
            }
            foreach (Squadron soviet in state.Squadrons.Where(s => s.SideId == "red" && s.Airframes.Any(a => a.UnitIni == "wp_mig-21") && string.IsNullOrEmpty(s.Nation)))
                Assert.True(mig.SquadronOf(Flags.OfAircraft(state, soviet, "wp_mig-21")) == null, $"{folder}: {soviet.Name} keeps the Default");
        }
    }

    // The game's service dates of a unit for a nation: each [Variant]/[Squadron] of its _variants/_squadrons ini of that nation (the
    // [Default]'s nation and dates where it gives none), as (start, end) years; none: the game gives no date.
    private static List<(int Start, int? End)> ServiceDates(string unit, bool aircraft, string nation)
    {
        string file = GameIni(aircraft ? "aircraft" : "vessels", unit + (aircraft ? "_squadrons" : "_variants"));
        var sections = new List<Dictionary<string, string>>();
        Dictionary<string, string> current = null, fallback = new Dictionary<string, string>();
        foreach (string raw in File.ReadLines(file))
        {
            string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
            if (line.StartsWith("["))
            {
                string name = line.Substring(1, line.IndexOf(']') - 1);
                current = new Dictionary<string, string>();
                if (name == "Default")
                    fallback = current;
                else if (name.StartsWith("Variant") || name.StartsWith("Squadron"))
                    sections.Add(current);
                continue;
            }
            int eq = line.IndexOf('=');
            if (current != null && eq > 0 && !line.StartsWith("#"))
                current[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Split('#')[0].Trim();
        }
        string Of(Dictionary<string, string> s, string key) => s.TryGetValue(key, out string v) && v != "" ? v : fallback.TryGetValue(key, out string w) ? w : null;
        return sections.Concat(new[] { fallback }).Where(s => Of(s, "Nation") == nation && Of(s, "ServiceDate") != null)
            .Select(s => Of(s, "ServiceDate").Split('|'))
            .Select(p => (int.Parse(p[0].Trim().Substring(0, 4)), p.Length > 1 && p[1].Trim() != "" ? int.Parse(p[1].Trim().Substring(0, 4)) : (int?)null))
            .ToList();
    }

    // Section 3: what each side can order, by rank tier. Every class and aircraft is its nation's in the game and in
    // service in July 1972 by the game's own dates, but the stand-ins for aircraft the game lacks (the
    // E-2C for the E-2B, the P-3C for the P-3A/B, the A-6E for the A-6A). One entry a unit (a carrier's lost aircraft are replaced by the
    // first: CarrierWings). Ships are built at their nation's yard, a depot of its side (Sim/Shipyards.YardFor); every unit on the map or
    // for sale has its price, the game's point value; the ranks name each side's six.
    public static void TheCatalogueIs1972s()
    {
        string[] standIns = { "usn_e-2c", "usn_p-3c", "usn_a-6e" };
        // ((1.0.3, d23 data: Hermes as a carrier) Allowed on purpose: HMS Hermes, whom the game dates from 1973 (she
        // served from 1959; a commando carrier in 1972), her FRS.1s replaced by Harrier GR.1s in 1972 (airWings). ((The
        // C-class added as an exception) And the C-class destroyers, whose Royal Navy hull the game dates 1945-71: Cavalier and Caprice
        // served into 1972 and 1973.)
        string[] allowed = { "rn_cv_centaur", "rn_dd_c-class" };
        var late = new List<string>();
        foreach (CatalogueEntry e in Gap.catalogue)
        {
            if (standIns.Contains(e.unit) || allowed.Contains(e.unit))
                continue;
            var dates = ServiceDates(e.unit, e.aircraft, e.nation);
            // (Undated in the game: only the Alligator, 1966 by history.)
            if (dates.Count == 0 ? e.unit != "wp_bdk_alligator" : !dates.Any(t => t.Start <= 1972 && (t.End == null || t.End >= 1972)))
                late.Add($"{e.unit} ({e.nation}: {string.Join(", ", dates.Select(t => $"{t.Start}-{t.End}"))})");
        }
        Assert.True(late.Count == 0, "not in service in 1972: " + string.Join("; ", late));
        Assert.True(Gap.catalogue.GroupBy(e => (e.side, e.unit)).All(g => g.Count() == 1), "one entry a unit");
        // ((1.0.1: unit lists back to 1.0, only the British units added to the 1972 Atlantic campaigns, cd376c59) And the
        // British units: the Vulcan, Victor B.2 and K.2, Canberra, Harrier GR.1, Battle, Churchill, Leaf, Fearless, Round Table; ((1.0.1 package 7)
        // the Sea Harrier FRS.1 out again, in service 1980; the Churchill removed.) ((1.0.3: Hermes as a carrier; the C-class
        // as an exception) And Hermes and the C-class.
        Assert.True(Gap.catalogue.Count(e => e.side == "blue") == 58 && Gap.catalogue.All(e => e.unit != "rn_ssn_churchill") && Gap.catalogue.Count(e => e.side == "red") == 32 && Gap.catalogue.All(e => e.unit != "rn_frs1"),
                    "the plan's entries, (game 0.9) the UK's six and (1.0.1) nine British units and (1.0.3) Hermes and the C-class, no FRS.1 nor Churchill");
        // (Before, with the AI starting at its catalogue's top tier, it ordered Alfas and Su-24s on day one.) The Su-24, Victor II and Alfa
        // (1972 prototypes and first units) in red's last tiers. ((Rework P2) The AI's own starting tier went with its orders.) ((1.0.1 package 7: its tier
        // lowered) The MiG-27 at tier 2.)
        Assert.True(new[] { "wp_su-24a", "wp_ssn_victor2", "wp_ssn_alfa" }.All(u => Gap.catalogue.First(e => e.side == "red" && e.unit == u).tier >= 4), "the newest last");
        Assert.True(Gap.catalogue.First(e => e.side == "red" && e.unit == "wp_mig-27").tier == 2, "the MiG-27 at tier 2");
        // (Before, a list of US yards rotated every order without a pick among them, so a Forrestal could join at Naples.) One US yard,
        // Norfolk; the small ships pick theirs (yardChoices), the aircraft theirs (aircraftYards).
        Assert.True(Gap.YardsOf("US").SequenceEqual(new[] { "norfolk" }) && Gap.YardChoicesOf("usn_ff_knox_72").Count == 3, "US ships at Norfolk, the small ones where picked");
        foreach (var yard in Gap.yards)
            foreach (string id in Gap.YardsOf(yard.Key))
                Assert.True(Gap.Base(id) is BaseDefinition b && b.kind != BaseKind.AirBase && Gap.Side(b.side).nations.Contains(yard.Key), $"{yard.Key}'s yard {id}: a port of its side (no longer always a depot)");
        Assert.True(Gap.catalogue.All(e => Gap.YardsOf(e.nation).Count > 0), "every nation that orders has a yard");
        var unpriced = Gap.forces.SelectMany(f => f.units.Select(u => ForceDefinition.ParseUnit(u).Unit)).Concat(Gap.catalogue.Select(e => e.unit))
            .Concat(Gap.airWings.Values.SelectMany(w => w.Keys)).Distinct().Where(u => !Gap.values.ContainsKey(u)).ToList();
        Assert.True(unpriced.Count == 0, "no price: " + string.Join(", ", unpriced));
        Assert.True(Gap.values["usn_cv_forrestal_75"] == 1250 && Gap.values["wp_bdk_alligator"] > 200, "the carrier ladder and the lift term");
        Assert.True(Gap.ranks["blue"].Count == 6 && Gap.ranks["red"].Count == 6, "six ranks a side");
    }

    // ((1.0.3, d23 data: Hermes as a carrier; every carrier gets the new treatment, the older
    // Harriers fitting the carrier) HMS Hermes in the UK's Shipyard as the game lists her: the carriers' lowest tier (the Forrestal's), one hull
    // (the game has her alone), on the carrier ladder at the Kiev's rung, 750 (a Harrier carrier; the ladder is the campaigns' own, her game
    // value 155). Her 1972 wing: the game's 12 Sea Harrier FRS.1 (in service from 1980) replaced by 12 Harrier GR.1 (in service 1969, VTOL
    // and CarrierCapable as the game's flight deck asks, her launch point 5 "Plane,VTOL"), her 9 Sea Kings. So she gets the new treatment:
    // sold empty at 375, her Air wing table offering the GR.1s at their Shipyard price, the Sea Kings aboard free. The hull: Hermes R12.
    public static void HermesJoinsTheBritishShipyard()
    {
        var catalog = SnapshotCatalog.Load(1972);
        // (The game applies the campaign's airWings to her spec as it reads it, Game/Units/UnitCatalog; the tests' snapshot doesn't: done here.)
        ShipSpec spec = catalog.Ship("rn_cv_centaur");
        Assert.True(spec.AirGroup.Any(g => g.Aircraft == "rn_frs1"), "(the game's wing: FRS.1s)");
        Dictionary<string, string> lines = AirWings.Apply(spec.WingLines[""], Gap.airWings["rn_cv_centaur"]);
        spec.WingLines[""] = lines;
        spec.AirGroup = AirWings.Counts(lines);
        Assert.True(spec.AirGroup.OrderBy(g => g.Aircraft).SequenceEqual(new[] { ("raf_gr1", 12), ("rn_sea_king_has5", 9) }) && !catalog.Aircraft("raf_gr1").Helicopter
                    && catalog.Aircraft("rn_sea_king_has5").Helicopter, $"her 1972 wing: {string.Join(", ", spec.AirGroup.Select(g => $"{g.Count} {g.Aircraft}"))}");
        var sim = new CampaignSim(StateFactory.Create(Gap, catalog), Nav, catalog);
        Shipyards yards = sim.Shipyards;
        CatalogueEntry hermes = yards.CatalogueOf("blue").Single(e => e.unit == "rn_cv_centaur"), forrestal = Gap.catalogue.Single(e => e.unit == "usn_cv_forrestal_75");
        Assert.True(hermes.nation == "UK" && !hermes.aircraft && hermes.tier == forrestal.tier && hermes.Limit == 1 && Gap.values["rn_cv_centaur"] == 750 && Gap.YardsOf("UK").Count > 0,
                    $"her entry: tier {hermes.tier}, limit {hermes.Limit}, {Gap.values["rn_cv_centaur"]} points");
        // (Her price in the game is her campaign value, 750; the snapshot keeps its own value, so the 50 % is checked on the campaign's.)
        Assert.True(yards.SellsWing(hermes) && yards.CostOf(new CatalogueEntry { side = "blue", unit = "rn_cv_centaur", nation = "UK", cost = (int)Gap.values["rn_cv_centaur"] }) == 375,
                    "sold empty: 750 → 375");
        List<Shipyards.WingType> wing = yards.WingFor(hermes);
        Assert.True(wing.Any(t => t.Type == "raf_gr1" && t.Full == 12 && !t.Helicopter && t.Squadrons.SequenceEqual(new[] { 12 })) && wing.Any(t => t.Type == "rn_sea_king_has5" && t.Helicopter)
                    && yards.WingPriceOf("blue", "raf_gr1", out CatalogueEntry gr1) > 0 && gr1 != null && yards.WingCostOf(hermes, new Dictionary<string, int> { ["raf_gr1"] = 12 }) == 12 * yards.CostOf(gr1),
                    $"her Air wing table: {string.Join(", ", wing.Select(t => $"{t.Full} {t.Type}"))}");
        var next = new Hull { UnitIni = "rn_cv_centaur" };
        Shipyards.NameHull(sim.State, catalog, next, "blue", preview: true);
        Assert.True(next.Name == "Hermes R12" && ClassLimits.InService(sim.State, catalog, hermes) == 0, $"the hull she would be: {next.Name}");
        // ((Added as an exception) The C-class: tier 0 as the Gearing (an old gun destroyer), two hulls (Cavalier and
        // Caprice, the Royal Navy's last in 1972), the game's value 49. (Named after them, hull_names.json from
        // docs/caps/names.csv: Cavalier D73, then Caprice D01; never the game's Crescent, scrapped in 1971 (its row not used).)
        CatalogueEntry c = yards.CatalogueOf("blue").Single(e => e.unit == "rn_dd_c-class");
        Assert.True(c.nation == "UK" && c.tier == 0 && Gap.catalogue.Single(e => e.unit == "usn_dd_gearing").tier == 0 && c.Limit == 2 && Gap.values["rn_dd_c-class"] == 49
                    && ClassLimits.InService(sim.State, catalog, c) == 0, $"the C-class: tier {c.tier}, limit {c.Limit}");
        Assert.True(Gap.hullNames.For("rn_dd_c-class", "UK").SequenceEqual(new[] { "Cavalier D73", "Caprice D01" }), "the C-class's names");
        var first = new Hull { UnitIni = "rn_dd_c-class" };
        var second = new Hull { UnitIni = "rn_dd_c-class" };
        Shipyards.NameHull(sim.State, catalog, first, "blue");
        Shipyards.NameHull(sim.State, catalog, second, "blue");
        Assert.True(first.Name == "Cavalier D73" && second.Name == "Caprice D01", $"the first two bought: {first.Name}, {second.Name}");
    }

    // ((Review DATA-2 and DATA-15) Both Atlantic campaigns: the Soviet replenishment ships at Red Tide's prices (Boris Chilikin
    // 150, Kazbek 100), not the placeholder 10; every home-soil polygon inside the map's bounds (the United States' was 1.4 degrees west).)
    public static void TheAtlanticsPriceTheirOilersAndStayOnTheMap()
    {
        foreach (string id in new[] { Folder, "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition c = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(c.values["wp_vt_boris_chilikin"] == 150 && c.values["wp_vt_kazbek"] == 100, $"{id}: {c.values["wp_vt_boris_chilikin"]}, {c.values["wp_vt_kazbek"]}");
            var outside = c.territories.Values.SelectMany(l => l).SelectMany(t => t.polygon.Where(p => p[0] < c.bounds.latMin || p[0] > c.bounds.latMax || p[1] < c.bounds.lonMin || p[1] > c.bounds.lonMax)
                .Select(p => $"{t.name} [{p[0]}, {p[1]}]")).ToList();
            Assert.True(outside.Count == 0, $"{id}: outside the map: {string.Join("; ", outside)}");
        }
    }

    // No battle in the war's first minutes (DESRON 12 once began 31 nm from the 5th Eskadra). ((The new start) The
    // rule now, over the old 100 nm at sea, 60 nm with one in port and 25 nm for submarines: no blue and red naval groups (surface or
    // submarine) within 200 nm of each other at the start, at sea or in port, the one pair excepted: the Turkish Destroyer Flotilla in port
    // at Izmir and the Straits Guard in port at Istanbul, 177 nm apart.)
    public static void NoBattleAtTheStart()
    {
        GeoPoint Where(ForceDefinition f) => f.at != null ? new GeoPoint(f.at[0], f.at[1]) : At(Gap.Base(f.@base));
        var ships = Gap.forces.Where(f => f.type == ForceType.Surface).ToList();
        var close = new List<string>();
        foreach (ForceDefinition b in ships.Where(f => f.side == "blue"))
            foreach (ForceDefinition r in ships.Where(f => f.side == "red"))
            {
                double nm = GeoPoint.DistanceNm(Where(b), Where(r));
                if (nm < 200 && !(b.name == "Turkish Destroyer Flotilla" && r.name == "Straits Guard"))
                    close.Add($"{b.name} and {r.name}, {nm:0} nm");
            }
        Assert.True(close.Count == 0, "met at the start: " + string.Join("; ", close));
        ForceDefinition flotilla = ships.Single(f => f.name == "Turkish Destroyer Flotilla"), guard = ships.Single(f => f.name == "Straits Guard");
        Assert.True(flotilla.at == null && flotilla.@base == "izmir" && guard.at == null && guard.@base == "istanbul", "the exception: both in port, Izmir and Istanbul");
    }

    // Section 4: the land units, convoys and traffic of 1972. Every garrison, air defence and troop unit of each
    // nation is one of the game's land units and none of those that came later (land units have no dates in the game: by history, no
    // Rubezh, SA-8, T-72, M270, Bradley, Abrams, AAV-7, Skyguard or S-300 family). Every nation of either side has its own or falls back
    // on its side's first (the US, the Soviet Union). Convoy merchants and the traffic's merchants are in service in 1972 by the game's
    // dates; every shipping lane runs on navigable water; every airliner is a squadron of the game's dated by 1972; Soviet AGIs shadow.
    public static void TheLandUnitsAndTrafficAre1972s()
    {
        string[] later = { "wp_asc_rubezh", "wp_sa-8_launcher", "wp_mbt_t-72a", "usa_mlrs_m270", "usa_ifv_bradley", "usa_mbt_abrams", "usa_apc_aav7",
                           "nato_sam_skyguard", "nato_aaa_gdf", "wp_sam_site_sa-10", "wp_sam_site_sa-11", "wp_sa-13_launcher" };
        var ground = new[] { Gap.ground.garrisons, Gap.ground.airDefence, Gap.ground.troops };
        foreach (var list in ground)
            foreach (var nation in list)
                foreach (string unit in nation.Value)
                {
                    Assert.True(File.Exists(GameIni("land_units", unit)), $"{nation.Key}: {unit} is one of the game's land units");
                    Assert.True(!later.Contains(unit), $"{nation.Key}: {unit} came after 1972");
                }
        // (Before, only the first nations were checked, and Bulgaria and Romania had none.) Every base's nation has its own, but Iceland,
        // which had no army: its bases stand as the US's, the Iceland Defense Force's.
        foreach (string nation in Gap.bases.Select(b => b.nation).Distinct().Where(n => n != "Iceland"))
            Assert.True(ground.All(list => list.ContainsKey(nation)), $"{nation} has its own garrisons, air defence and troops");
        Assert.True(ground.All(list => !list.ContainsKey("Iceland")), "Iceland's bases stand as the US's");
        // (Before, the ERSTA rated nothing and the KS-19 rated as an anti-aircraft gun.) A garrison fires at ships, an air defence at
        // aircraft, as the sim rates them (Invasions.LandRating, LandReachNm).
        foreach (var nation in Gap.ground.garrisons)
            Assert.True(nation.Value.All(u => Invasions.LandRating(u).Asuw > 0 && Invasions.LandReachNm(u).AsuwNm > 0), $"{nation.Key}'s garrison fires at ships");
        foreach (var nation in Gap.ground.airDefence)
            Assert.True(nation.Value.All(u => Invasions.LandRating(u).Aaw > 0), $"{nation.Key}'s air defence fires at aircraft");

        bool InService(string unit) => File.ReadLines(GameIni("vessels", unit + "_variants")).Select(l => l.Trim()).Where(l => l.StartsWith("ServiceDate=", StringComparison.Ordinal))
            .Select(l => int.Parse(l.Substring(12, 4))).DefaultIfEmpty(0).Min() <= 1972;
        var merchants = Gap.convoys.merchants.Values.SelectMany(m => m).Concat(Gap.traffic.merchants).Distinct().ToList();
        Assert.True(merchants.All(m => File.Exists(GameIni("vessels", m))) && merchants.All(InService), "merchants in service in 1972: "
                    + string.Join(", ", merchants.Where(m => !File.Exists(GameIni("vessels", m)) || !InService(m))));
        Assert.True(Gap.convoys.escorts.Values.All(e => File.Exists(GameIni("vessels", e))), "convoy escorts are the game's ships");
        // (Before, the points were on water, the legs between them over Norway, Spain and Kola.) Every leg sampled each nautical mile:
        // at most 3 % of a lane's samples on land (the coarse heightmap's coasts), its points all at sea.
        var overLand = new List<string>();
        foreach (ShippingLane lane in Gap.traffic.lanes)
        {
            int samples = 0, land = 0;
            var where = new List<string>();
            for (int i = 1; i < lane.points.Count; i++)
            {
                GeoPoint a = new GeoPoint(lane.points[i - 1][0], lane.points[i - 1][1]), b = new GeoPoint(lane.points[i][0], lane.points[i][1]);
                int n = Math.Max(1, (int)GeoPoint.DistanceNm(a, b));
                for (int k = 0; k <= n; k++)
                {
                    var p = new GeoPoint(a.Lat + (b.Lat - a.Lat) * k / n, a.Lon + (b.Lon - a.Lon) * k / n);
                    samples++;
                    if (!Nav.IsNavigable(p))
                    {
                        land++;
                        if (where.Count < 4 && (where.Count == 0 || k % 10 == 0))
                            where.Add($"{p.Lat:0.00},{p.Lon:0.00}");
                    }
                }
            }
            if (land > samples * 0.03 || lane.points.Any(p => !Nav.IsNavigable(new GeoPoint(p[0], p[1]))))
                overLand.Add($"{lane.name} {land}/{samples} ({string.Join(" ", where)})");
        }
        Assert.True(overLand.Count == 0, "lanes over land: " + string.Join("; ", overLand));
        Assert.True(!Gap.traffic.lanes.Any(l => l.points.Any(p => p[0] < 32 && p[1] > 32)), "no lane to Suez (closed 1967-1975)");
        foreach (string airliner in Gap.traffic.airliners.Concat(Gap.traffic.airways.SelectMany(a => a.airliners ?? new List<string>())).Distinct())
        {
            string[] parts = airliner.Split('/');
            Assert.True(File.ReadLines(GameIni("aircraft", parts[0] + "_squadrons")).Any(l => l.Trim().StartsWith($"[{parts[1]}]", StringComparison.Ordinal)),
                        $"{airliner}: a squadron of the game's");
            int from = File.ReadLines(GameIni("aircraft", parts[0] + "_squadrons")).Select(l => l.Trim()).Where(l => l.StartsWith("ServiceDate=", StringComparison.Ordinal))
                .Select(l => int.Parse(l.Substring(12, 4))).DefaultIfEmpty(0).Min();
            Assert.True(from <= 1972, $"{airliner}: flying by 1972 ({from})");
        }
        // ((0.25.1 TEST 3) No airway suspended (each flies half its traffic at the front); northern Europe's, the north
        // Atlantic's, the Mediterranean's and central Europe's own routes added, every point inside the theatre.)
        Assert.True(Gap.traffic.airways.All(a => !a.suspended) && Gap.traffic.airways.Count >= 23
                    && new[] { "London - Oslo - Bergen", "Gander - Shannon", "Athens - Beirut", "Frankfurt - Berlin" }.All(n => Gap.traffic.airways.Any(a => a.name == n))
                    && Gap.traffic.airways.SelectMany(a => a.points).All(p => p[0] >= Gap.bounds.latMin && p[0] <= Gap.bounds.latMax && p[1] >= Gap.bounds.lonMin && p[1] <= Gap.bounds.lonMax),
                    "the airways: none suspended, Europe's and the north Atlantic's own, all in the theatre");
        Assert.True(Gap.spyShips?.side == "red" && Gap.spyShips.units.All(u => File.Exists(GameIni("vessels", u))), "Soviet AGIs");
    }

    // Section 5: the words. Every one of Pacific 1985's Guide and victory texts has the Atlantic's own, each a key the code reads; none
    // speaks of the Pacific; the numbers they quote are the campaign's (its incomes, its ships, its prices); the opening SITREP comes from
    // CINCLANTFLT and tells of both landings.
    public static void TheGuideAndTheOpeningAreTheAtlantics()
    {
        var pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        HashSet<string> read = SingleSideTests.KeysTheCodeReads();
        Assert.True(pacific.texts.Keys.All(Gap.texts.ContainsKey), "missing: " + string.Join(", ", pacific.texts.Keys.Where(k => !Gap.texts.ContainsKey(k))));
        Assert.True(Gap.texts.Keys.All(read.Contains), "nothing reads: " + string.Join(", ", Gap.texts.Keys.Where(k => !read.Contains(k))));
        string[] pacificWords = { "Pacific", "Sasebo", "Yokosuka", "Midway", "Kyushu", "Pearl Harbor", "Okinawa", "Taiwan", "China", "Australia", "Nimitz", "Kitty Hawk", "KC-10A" };
        var leaks = Gap.texts.Where(t => pacificWords.Any(w => t.Value.Contains(w))).Select(t => t.Key).Concat(pacificWords.Where(Gap.description.Contains)).ToList();
        Assert.True(leaks.Count == 0, "Pacific words in: " + string.Join(", ", leaks));
        // ((1.0 audit) The enemy's game master earns and builds nothing by points: its text quotes no income and no yards, only
        // its start and its landings.)
        Assert.True(!Gap.texts["guideEnemy"].Contains(" a day against your ") && !Gap.texts["guideEnemy"].Contains("builds"), "no income or builds quoted");
        int redShips = Gap.forces.Where(f => f.side == "red" && f.type == ForceType.Surface).SelectMany(f => f.units).Sum(u => ForceDefinition.ParseUnit(u).Count);
        Assert.True(Gap.texts["guideEnemy"].Contains($"{redShips} ships"), $"the enemy's {redShips} ships quoted");
        // ((Game 0.9.2's prices: every number moved to the new ones) The Gearing 56 (41), the Knox 89 (76), the Belknap 184 (144).
        // (Game 0.9.3's) The Knox 87, the Belknap 181, the F-4J 46 (47).)
        foreach (var (unit, price) in new[] { ("usn_dd_gearing", 56), ("usn_ff_knox_72", 87), ("usn_cg_belknap_72", 181), ("usn_ssn_sturgeon_72", 137), ("usn_f-4j", 46) })
            Assert.True(Gap.values[unit] == price, $"{unit} quoted at {price}, is {Gap.values[unit]}");
        Assert.True(Gap.story.opening.ContainsKey("blue") && Gap.story.opening["blue"].intent.Count == 4, "the commander's intent");

        CampaignState state = StateFactory.Create(Gap, new FixedCatalog());
        string sitrep = Story.Opening(state, new FixedCatalog()).Text();
        Assert.True(sitrep.Contains("CINCLANTFLT NORFOLK") && sitrep.Contains("Iceland") && sitrep.Contains("Crete"), sitrep);
    }

    // (Before, only one urgent order could stand, so the Souda Bay landing got none until Reykjavík's closed.) An hour into the war
    // the Admiralty orders both bases defended, Reykjavík and Souda Bay, each landing its own order.
    public static void BothLandingsGetTheirOrders()
    {
        var sim = new CampaignSim(StateFactory.Create(Gap, new FixedCatalog()), Nav, new FixedCatalog());
        DateTime until = sim.State.Now.AddHours(2);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        List<AdmiraltyOrder> defend = sim.State.AdmiraltyOrders.Where(o => o.SideId == "blue" && o.Kind == OrderKind.DefendBase).ToList();
        Assert.True(defend.Select(o => o.BaseId).OrderBy(b => b).SequenceEqual(new[] { "reykjavik", "souda_bay" }),
                    $"orders to defend: {string.Join(", ", defend.Select(o => o.BaseId))}");
        Assert.True(Admiralty.MaxUrgentOrders == 2, "two urgent orders at most");
    }

    // Two days of the war run headless with the order of battle as it stands (the catalogue, yards and texts come later; the test
    // catalogue's speeds): no engagement in the first minutes, nothing raised, both sides still afloat; the Black Sea landing, held
    // 24 h, has sailed from the Sea of Marmara and taken Souda Bay or is still bound for it; the Iceland landing is under way.
    public static void TwoDaysRunWithTheOrderOfBattle()
    {
        var sim = new CampaignSim(StateFactory.Create(Gap, new FixedCatalog()), Nav, new FixedCatalog());
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement == null, $"no battle at the start ({sim.State.PendingEngagement?.Announcement} at {sim.State.PendingEngagement?.Point})");
        DateTime until = sim.State.Now.AddDays(2);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.Now >= until, "ran to the end");
        Assert.True(sim.State.TaskForces.Any(t => t.SideId == "red" && t.AtSea) && sim.State.TaskForces.Any(t => t.SideId == "blue"), "both sides afloat");
        TaskForce crete = sim.State.TaskForces.FirstOrDefault(t => t.Name == "Black Sea Landing Group");
        Assert.True(crete != null && GeoPoint.DistanceNm(crete.Position, new GeoPoint(40.7, 27.8)) > 30, $"the Crete landing sailed ({crete?.Position})");
        // (Every battle is passed here, so nothing stops it: it takes Souda Bay by the second day, as it would if the player didn't sail.)
        Assert.True(sim.State.OwnerOf("souda_bay") == "red"
                    || sim.State.AiSides.Values.SelectMany(a => a.Tasks).OfType<InvasionTask>().Any(t => t.BaseId == "souda_bay" && !t.Homeward),
                    "still bound for Souda Bay, or landed there unopposed");
        Assert.True(sim.State.AiSides.Values.SelectMany(a => a.Tasks).OfType<InvasionTask>().Any(t => t.BaseId == "reykjavik" && !t.Homeward), "the Iceland landing under way");
    }

    // The game's flags and named hulls (vessels/*_variants.ini Nation; UnitCatalog.Hulls: the named hulls of the class Default's navy),
    // as the game has them for the classes these tests need.
    private sealed class FlagCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            (string, string)[] flags = unitIni switch
            {
                "jmsdf_dd_yamagumo" => new[] { ("Default", "Japan"), ("Variant1", "Japan"), ("Variant2", "Japan") },
                "usn_clg_oklahoma_city" => new[] { ("Default", "US"), ("Variant1", "US"), ("Variant2", "US") },
                "ran_ddg_perth" => new[] { ("Default", "Australia"), ("Variant1", "Australia") },
                // ((Game 0.9) The Royal Navy's own classes, and a Tribal's stand-in.)
                "rn_ddg_county_batch2" => new[] { ("Default", "UK"), ("Variant1", "UK") },
                "rn_ff_leander" => new[] { ("Default", "UK"), ("Variant3", "UK"), ("Variant21", "UK") },
                "ir_ffg_alvand" => new[] { ("Default", "Iran"), ("Variant1", "Iran") },
                "wp_ptg_osa1" => new[] { ("Default", "Soviet"), ("Variant1", "Soviet"), ("Variant2", "Soviet"), ("Variant3", "Egypt"), ("Variant4", "Egypt"), ("Variant5", "DDR") },
                "usn_dd_gearing" => new[] { ("Default", "US"), ("Variant1", "US"), ("Variant2", "US"), ("Variant5", "Turkey"), ("Variant6", "Turkey") },
                "fgs_ss_type_205" => new[] { ("Default", "Germany"), ("Variant1", "Germany"), ("Variant7", "Denmark"), ("Variant8", "Denmark") },
                "rn_dd_z-class" => new[] { ("Default", "UK"), ("Variant1", "UK"), ("Variant4", "Egypt") },
                "ins_pt_saar" => new[] { ("Default", "Israel"), ("Variant1", "Israel"), ("Variant2", "Israel") },
                _ => null,
            };
            if (flags != null)
                spec.Flags.AddRange(flags);
            (string, string, string)[] hulls = unitIni switch
            {
                "wp_ptg_osa1" => new[] { ("Variant1", "R-36", "R-36"), ("Variant2", "R-73", "R-73") },
                "usn_dd_gearing" => new[] { ("Variant1", "Gearing DD-710", "Gearing"), ("Variant2", "Higbee DD-806", "Higbee") },
                "fgs_ss_type_205" => new[] { ("Variant1", "U 1 S180", "U 1") },
                "rn_dd_z-class" => new[] { ("Variant1", "HMS Zest R02", "Zest") },
                "rn_ddg_county_batch2" => new[] { ("Variant1", "Fife D20", "Fife") },
                "rn_ff_leander" => new[] { ("Variant3", "Penelope F127", "Penelope"), ("Variant21", "Andromeda F57", "Andromeda") },
                "ins_pt_saar" => new[] { ("Variant1", "INS Mivtach", "Mivtach"), ("Variant2", "INS Hanit", "Hanit") },
                _ => null,
            };
            if (hulls != null)
                spec.Hulls.AddRange(hulls);
            return spec;
        }
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _fixed.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // The engine item: a surface force's "nation" is its ships' flag (Hull.Nation), so a
    // stand-in hull flies its ally's (HMS Blake on a Galveston hull: British, not American; (game 0.9) HMS Fife and Andromeda are on
    // their own classes since the game has them, and sail their own hulls). In battle a class with no variant of that
    // flag sails its Default under the mission's Nation key (FlagOverride), its group speaking with that nation's voice (Taskforce
    // Nation); a class with a variant of it sails that (the Egyptian Osas); two flags of one class in one battle (Little Rock and HMS
    // Blake, both Galvestons) keep their variants', the game painting one flag on a class's shared material.
    public static void TheAlliesFlyTheirOwnFlags()
    {
        var catalog = new FlagCatalog();
        CampaignState state = StateFactory.Create(Gap, catalog);
        var sim = new CampaignSim(state, Nav, catalog);
        TaskForce faslane = state.TaskForces.First(t => t.Name == "Faslane Task Group"), littleRock = state.TaskForces.First(t => t.Name == "Cruiser Group Little Rock");
        Assert.True(faslane.Ships.All(s => s.Nation == "UK" && Flags.OfShip(state, catalog, "blue", s, null) == "UK") && faslane.Nation == "UK", "the Faslane Task Group: British");
        Assert.True(state.TaskForces.First(t => t.Name == "Egyptian Navy").Ships.All(s => Flags.OfShip(state, catalog, "red", s, null) == "Egypt"), "the Egyptian Navy: Egyptian");
        Assert.True(littleRock.Ships.All(s => s.Nation == null && Flags.OfShip(state, catalog, "blue", s, null) == "US"), "the Sixth Fleet: its classes' own");

        BattlePlan Battle(params TaskForce[] ours)
        {
            var engagement = new Engagement { Id = 7001, Point = new GeoPoint(60.0, -5.0), PlayerSideId = "blue", EnemySideId = "red", At = state.Now };
            var deployment = new Deployment();
            foreach (TaskForce t in ours)
            {
                if (!t.AtSea)
                    sim.Orders.Sortie(t);
                t.Position = GeoPoint.Offset(engagement.Point, 5, 90 * deployment.TaskForces.Count);
                deployment.TaskForces.Add(t);
            }
            TaskForce enemy = state.TaskForces.First(t => t.Name == "Northern Fleet Strike Group");
            enemy.Position = GeoPoint.Offset(engagement.Point, 40, 0);
            return sim.Battles.Plan(engagement, deployment);
        }
        BattlePlan alone = Battle(faslane);
        BattleUnit andromeda = alone.Units.First(u => u.Hull?.Name == "Andromeda F57"), fife = alone.Units.First(u => u.Hull?.Name == "Fife D20"), blake = alone.Units.First(u => u.Hull?.Name == "HMS Blake C99");
        Assert.True(blake.Nation == "UK" && blake.FlagOverride, "the stand-in flies the British flag");
        Assert.True(andromeda.Nation == "UK" && !andromeda.FlagOverride && andromeda.VariantWritten == "Variant21" && !fife.FlagOverride && fife.VariantWritten == "Variant1",
                    $"the Royal Navy's own classes sail their own hulls, no Nation key: {andromeda.VariantWritten}, {fife.VariantWritten}");
        string path = MissionWriter.Write(alone, "Flags", Path.Combine(Path.GetTempPath(), "dcm-tests", "atlantic"), new MissionWriterTests.Stores { Catalog = catalog });
        string[] lines = File.ReadAllLines(path);
        Assert.True(lines.Count(l => l == "Nation=UK") >= 1 && lines.Contains("Taskforce1_Nation=UK"), "the mission's Nation key for the stand-in and the group's British voice");

        BattlePlan both = Battle(faslane, littleRock, state.TaskForces.First(t => t.Name == "Western Approaches Escort"));
        Assert.True(both.Units.Where(u => u.UnitIni == "usn_clg_oklahoma_city").All(u => !u.FlagOverride)
                    && both.Units.First(u => u.Hull?.Name == "HMS Ashanti F117").FlagOverride, "two flags of one class: their variants'; the other stand-ins still British");

        var synthetic = new BattlePlan();
        foreach (var (unit, nation) in new[] { ("wp_ptg_osa1", "Egypt"), ("jmsdf_dd_yamagumo", "Denmark"), ("jmsdf_dd_yamagumo", "Canada"), ("ran_ddg_perth", "Italy") })
            synthetic.Units.Add(new BattleUnit { UnitIni = unit, Nation = nation, Kind = BattleUnitKind.Ship, Hull = new Hull { UnitIni = unit, Nation = nation },
                                                 Variant = unit == "wp_ptg_osa1" ? "Variant3" : null });
        sim.Battles.OneFlagAClass(synthetic);
        Assert.True(synthetic.Units.Select(u => u.FlagOverride).SequenceEqual(new[] { false, false, false, true }), "an Egyptian Osa on its Egyptian variant (Battles.FlagVariant's pick) needs none; two flags on Yamagumos none; Impavido's Italian");
    }

    // (With the game's hulls: the class's named hulls are its Default navy's.) A ship of another flag than its class
    // Default's takes none of them (numbered: the Egyptian Osas aren't "R-36", the German S-boats not "INS Mivtach"), and in battle sails
    // one of its own flag's variants where the class has one, renamed or not: the Turkish Gearings, the Danish Type 205s, the Egyptian Osas
    // and El Fateh fly their own flags by their own hulls, no Nation key; the S-boats, with none, their Default under West Germany's.
    public static void TheAlliesSailTheirOwnNavysHulls()
    {
        var catalog = new FlagCatalog();
        CampaignState state = StateFactory.Create(Gap, catalog);
        var sim = new CampaignSim(state, Nav, catalog);
        TaskForce egypt = state.TaskForces.First(t => t.Name == "Egyptian Navy"), sBoats = state.TaskForces.First(t => t.Name == "S-Boat Flotilla");
        // ((The naval groups have names, not 'dutch submarines') The groups' formation names.)
        TaskForce turks = state.TaskForces.First(t => t.Name == "Turkish Destroyer Flotilla"), danes = state.TaskForces.First(t => t.Name == "Ubådseskadren");
        Assert.True(egypt.Ships.Where(s => s.UnitIni == "wp_ptg_osa1").All(s => s.Variant == null && !s.Name.StartsWith("R-")), "no Soviet hull for an Egyptian Osa");
        Assert.True(sBoats.Ships.All(s => s.Variant == null && !s.Name.StartsWith("INS")), "no Israeli hull for a German S-boat");
        Assert.True(turks.Ships.All(s => s.Renamed && s.Nation == "Turkey"), "the Turkish Gearings named, under their flag");

        var engagement = new Engagement { Id = 7002, Point = new GeoPoint(36.0, 26.0), PlayerSideId = "blue", EnemySideId = "red", At = state.Now };
        var deployment = new Deployment();
        foreach (TaskForce t in new[] { turks, danes, sBoats })
        {
            if (!t.AtSea)
                sim.Orders.Sortie(t);
            t.Position = GeoPoint.Offset(engagement.Point, 4, 120 * deployment.TaskForces.Count);
            deployment.TaskForces.Add(t);
        }
        egypt.PortId = null;
        egypt.Position = GeoPoint.Offset(engagement.Point, 20, 180);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        string NationOf(BattleUnit u) => catalog.Ship(u.UnitIni).Flags.First(f => f.Variant == u.VariantWritten).Nation;
        foreach (string cls in new[] { "usn_dd_gearing", "fgs_ss_type_205", "wp_ptg_osa1", "rn_dd_z-class" })
        {
            List<BattleUnit> units = plan.Units.Where(u => u.UnitIni == cls).ToList();
            Assert.True(units.Count > 0 && units.All(u => NationOf(u) == u.Nation && !u.FlagOverride),
                        $"{cls}: their own navy's hulls ({string.Join(", ", units.Select(u => $"{u.VariantWritten} for {u.Nation}"))})");
        }
        List<BattleUnit> saar = plan.Units.Where(u => u.UnitIni == "ins_pt_saar").ToList();
        Assert.True(saar.Count == 4 && saar.All(u => u.VariantWritten == "Default" && u.FlagOverride && u.Nation == "Germany"), "the S-boats: their Default under the West German flag");
    }

    // The AI's fronts are the campaign's (campaign.json ai.frontLat): at 47°N here, the Norwegian Sea and the Baltic in the north, the
    // Mediterranean and the Black Sea (Nikolayev, Sevastopol, Alexandria) in the south, so it keeps landing ships in both; Pacific 1985's
    // stay at 25°N.
    public static void TheAisFrontsAreTheCampaigns()
    {
        Assert.True(Gap.ai.frontLat == 47 && Gap.bases.All(b => b.FrontLat == 47), "47°N");
        Assert.True(new[] { "severomorsk", "kaliningrad", "leningrad", "copenhagen", "tromso", "kiel", "haakonsvern" }.All(id => AiFronts.North(Gap.Base(id))), "the north");
        Assert.True(new[] { "sevastopol", "nikolayev", "istanbul", "alexandria", "tartus", "sinop" }.All(id => !AiFronts.North(Gap.Base(id))), "the south");
        var pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        Assert.True(pacific.ai.frontLat == AiDefinition.DefaultFrontLat && AiFronts.North(pacific.Base("sasebo")) && !AiFronts.North(pacific.Base("cam_ranh")), "the Pacific's 25°N");
    }

    // Heightmap.Carve: the pixels along a strait's line, a band two pixels wide, made ChannelDepthM deep, deeper water kept, land a pixel
    // and a half off untouched; across the date line too (a theatre whose longitudes run on past 180).
    public static void CarvingMakesABandOfWater()
    {
        var bounds = new GeoBounds { latMin = -1, latMax = 1, lonMin = 178, lonMax = 182 };
        Heightmap map = Heightmap.Made(bounds, (lat, lon) => (short)(lon > 180.7 ? -100 : 10)).Carve(new[]
        {
            new StraitDefinition { name = "Across", points = new List<double[]> { new[] { 0.0, 179.5 }, new[] { 0.0, 180.5 }, new[] { 0.0, 181.0 } } },
        });
        foreach (double lon in new[] { 179.5, 179.9, 180.0, 180.1, 180.5 })
            Assert.True(map.At(0.01, lon) == Heightmap.ChannelDepthM && map.At(-0.01, lon) == Heightmap.ChannelDepthM, $"carved at {lon}");
        Assert.True(map.At(0.01, -179.9) == Heightmap.ChannelDepthM, "the same water by the game's longitude");
        Assert.True(map.At(0.01, 180.9) == -100, "deeper water kept");
        Assert.True(map.At(0.09, 180.0) == 10 && map.At(-0.09, 180.0) == 10 && map.At(0.0, 179.4) == 10, "land beside the band untouched");
    }
    // (A tool in the cheat menu to inspect the enemy forces and ports, per base on click.) The test menu's
    // inspector of an enemy base reads it past the fog: Severomorsk, the Northern Fleet's depot, with its place's airfield, its ships in
    // port and their tasks, its aircraft, land units and stocks against its target; Kiel, taken in the war's first days, says so.
    public static void TheInspectorShowsAnEnemyBaseAsItStands()
    {
        var sim = new CampaignSim(StateFactory.Create(Gap, new FixedCatalog()), Nav, new FixedCatalog());
        BaseDefinition severomorsk = Gap.Base("severomorsk");
        List<BaseInspection.Section> sections = BaseInspection.Of(sim.State, sim.Catalog, sim.Invasions, severomorsk);
        Assert.True(sections.Select(s => s.Heading).SequenceEqual(new[] { "Held", "Ships in port", "Aircraft", "Land units", "Stocks (held / should hold)" }),
                    string.Join(", ", sections.Select(s => s.Heading)));
        string Text(string heading) => string.Join("\n", sections.First(s => s.Heading == heading).Lines);
        Assert.True(Text("Held").StartsWith("Severomorsk: naval base, ") && !Text("Held").Contains("a depot"), Text("Held"));
        int inPort = sim.State.TaskForces.Where(t => !t.AtSea && sim.Invasions.CapturePlace(severomorsk).Any(p => p.id == t.PortId)).Sum(t => t.Ships.Count);
        Assert.True(inPort > 0 && Text("Ships in port").Split('\n').Count(l => l.StartsWith("    ")) == inPort, $"{inPort} ships in port:\n{Text("Ships in port")}");
        Assert.True(Text("Ships in port").Contains("task: "), Text("Ships in port"));
        Assert.True(Text("Stocks (held / should hold)").Contains("Severomorsk: ship fuel "), Text("Stocks (held / should hold)"));
        Assert.True(Text("Land units") != "None standing.", Text("Land units"));
        List<BaseInspection.Section> kiel = BaseInspection.Of(sim.State, sim.Catalog, sim.Invasions, Gap.Base("kiel"));
        Assert.True(kiel[0].Lines[0].Contains("taken in the war's first days"), kiel[0].Lines[0]);
    }

    // (Rework H1b: Spain removed from the campaign altogether) No Spanish nation, base, force, delivery yard or garrison; Ferrol,
    // Cartagena and Torrejón gone with the Spanish Escort, the Cartagena Flotilla and Escuadrón 202; Spain's land neutral (no cell at
    // Madrid), blue's home outline round Spain (Portugal and Gibraltar their own); and a new campaign (new rules) still starts, its fronts'
    // cells and the whole map's land loaded side by side.
    public static void SpainIsGoneAndTheCampaignStarts()
    {
        string[] gone = { "ferrol", "cartagena", "torrejon" };
        Assert.True(Gap.sides.All(s => !s.nations.Contains("Spain")) && Gap.bases.All(b => b.nation != "Spain" && !gone.Contains(b.id)), "no Spanish nation or base");
        Assert.True(Gap.forces.All(f => f.nation != "Spain" && !gone.Contains(f.@base) && f.name != "Spanish Escort" && f.name != "Cartagena Flotilla" && f.name != "Escuadrón 202"),
                    "no Spanish force");
        Assert.True(!Gap.yards.ContainsKey("Spain") && !Gap.ground.garrisons.ContainsKey("Spain") && !Gap.ground.airDefence.ContainsKey("Spain") && !Gap.ground.troops.ContainsKey("Spain"),
                    "no Spanish delivery yard or garrison");
        Assert.True(Gap.landNations["Spain"] == CampaignDefinition.NeutralLand, "Spain's land neutral");
        Assert.True(!Gap.IsHomeOf("blue", 40.42, -3.70) && !Gap.IsHomeOf("blue", 37.59, -0.98) && Gap.IsHomeOf("blue", 38.72, -9.14) && Gap.IsHomeOf("blue", 36.14, -5.35)
                    && Gap.IsHomeOf("blue", 48.86, 2.35), "blue's home: France, Portugal and Gibraltar, not Spain");
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(Gap, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        Assert.True(sim.Land != null && sim.LandWarnings.Count == 0 && sim.Land.CellAt(40.42, -3.70) == null, "the land map loaded, Madrid no cell: " + string.Join("; ", sim.LandWarnings));
        Assert.True(sim.Fronts.On && sim.Fronts.Map == sim.Land, "the land war on the land map");
        sim.Advance(sim.State.Now.AddHours(6));
        Assert.True(sim.State.TaskForces.Count > 0, "six hours on");
    }
}
