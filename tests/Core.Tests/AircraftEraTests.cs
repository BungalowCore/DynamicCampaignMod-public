using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json.Linq;

// ((1.0.3: no Harpoons on the P-3 in 1972, and every other aircraft's loadouts checked the same way)
// No aircraft of a 1972 campaign is offered a loadout with a weapon that came later, on any path: the unit catalogue gives every path
// only the loadouts in service by the campaign's year (Data/WeaponDates.Offered: the game's LoadoutDate, the table's weapons; the rest are
// AircraftSpec.LaterLoadouts, which a battle's deck refuses too). Before, a P-3C's AntiShip, AntiShipHeavy and Recon (Harpoons, LoadoutDate 1979)
// stayed among its loadouts: AIR OPS left them out, but a field's stock and battle magazine held Harpoons for them, so the game's deck AI and the
// battle commander could arm them there, and auto-resolve armed a 1972 A-6E with its AntiShip's. The types are every aircraft a 1972 campaign
// names (lists, forces, carrier wings, airlifts, tankers ...) and those its ships carry, as EraTests reads them; the loadouts the unit snapshot's
// (all the file's, with their years), seen as the campaign sees them (CampaignView: UnitCatalog's rule over them). Every weapon an offered loadout
// still carries is one reviewed for 1972 (Period, Stores): a new one fails here until it is dated in WeaponDates or reviewed.
internal static class AircraftEraTests
{
    private static string CampaignsFolder => Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")));

    private static readonly string[] Campaigns1972 = { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" };

    // The weapons the 1972 types' loadouts in service still carry, reviewed against their real years (Wikipedia): in service by 1972,
    // or the game's period stand-in where it has no period model (Data/WeaponDates' comment names those).
    private static readonly HashSet<string> Period = new HashSet<string>(StringComparer.Ordinal)
    {
        // US and UK bombs, rockets, missiles and torpedoes of the 1950s and 1960s.
        "usn_mk-82", "usn_mk-82_snakeye", "usn_mk-83", "usn_mk-84", "usaf_m117", "usaf_m118", "usn_rockeye", "usaf_cbu-24", "rn_mk13_1000lb",
        "rn_dc_mk11", "usn_mk54_dc", "usn_zuni", "fr_sneb", "fr_as11", "fr_as12", "usn_agm-45", "usn_agm-12b", "usn_mk44_air", "usn_mk46_air",
        "usaf_aim-9e", "usn_aim-9g", "usn_aim-7e2", "usaf_gbu-2",
        // 1972 itself: the AIM-9J (combat use approved 31 July 1972), the Walleye II (over Vietnam from April 1972).
        "usaf_aim-9j", "usn_walleye2",
        // The game's date wrong: AGM-78 Standard ARM (1968; the game 1973), GBU-10 Paveway (1968; the game 1977).
        "usn_agm-78", "usn_gbu-10",
        // Stand-ins: the AIM-7E-4 for the E-2 (the F-15A's, the Fleet Admiral reward), the Hydra 70 for the 2.75 in FFAR.
        "usn_aim-7e4", "usn_hydra",
        // Soviet: FAB, RBK and PLAB bombs, S-5 and S-24 rockets, R-3S and R-3R (1960s), R-40R/T (the MiG-25P's, 1972), the K-10S family and the
        // Kh-26 for the KSR-5 (1969), AT-1 and AT-2 torpedoes, the R-98M for the R-98 (1965).
        "wp_fab-100", "wp_fab-250", "wp_fab-500", "wp_fab-500_m54", "wp_fab-1500_m54", "wp_fab-9000_m54", "wp_rbk-250", "wp_rbk-500", "wp_plab-100",
        "wp_s-5", "wp_s-24", "wp_aa-2a", "wp_aa-2c", "wp_aa-6a", "wp_aa-6b", "wp_as-2", "wp_as-2b", "wp_as-6", "wp_at-1", "wp_at-2",
        "wp_aa-3e", "wp_aa-3f",
    };

    // Later than 1972 but allowed in the 1972 campaigns (AGM-65B Maverick on the F-4E AntiArmor, BL755 on
    // the Harrier GR.1 SEAD/CAS, R-60 on Su-15, MiG-27 and the Soviet MiG-21, Kh-23 on MiG-27 StrikePrecision, S-25 rockets on MiG-27 and Su-24A
    // AntiArmor): WeaponDates dates them 1972. (Left out: Kh-25MP, Kh-29, Kh-58, S-8, Harpoon, Skipper, Sidearm, AIM-9L.)
    private static readonly HashSet<string> AllowedByTheAuthor = new HashSet<string>(StringComparer.Ordinal)
    {
        "usn_agm-65b", "raf_bl755", "wp_aa-8", "wp_as-7", "wp_s-25",
    };

    // Not weapons, kept as they are: sonobuoys, pods and adapters (kept too where one is later: AN/SSQ-62 DICASS, the Pave Spike pod
    // for Pave Knife, the Tangazh ELINT pod on the Su-24A's Recon; the Delta guidance pod goes with the Kh-23 allowed).
    private static readonly HashSet<string> Stores = new HashSet<string>(StringComparer.Ordinal)
    {
        "usn_ssq-41", "usn_ssq-47", "usn_ssq-53", "usn_ssq-62", "wp_rgb-1", "wp_rgb-3", "wp_rgb-nm1",
        "usaf_alq-119", "usaf_suu-23", "usaf_pave_spike", "usn_pod_aww-9", "wp_pod_rfk-t_vrecon", "wp_pod_kkrm_vrecon", "wp_pod_tangazh_elint",
        "wp_upk_23-250", "wp_ua", "wp_pod_delta_fcr",
    };

    // Every aircraft type a campaign can fly: its lists, its forces, its carriers' wings (a line "" taken off), any aircraft it names elsewhere
    // (airlifts, tankers, yards) and the wings its ships carry (as EraTests reads them).
    internal static SortedSet<string> TypesOf(string id, SnapshotCatalog catalog)
    {
        string folder = Path.Combine(CampaignsFolder, id);
        CampaignDefinition d = CampaignDefinition.Load(Path.Combine(folder, "campaign.json"));
        var named = new List<string>();
        named.AddRange(d.catalogue.Select(e => e.unit));
        foreach (ForceDefinition force in d.forces)
            named.AddRange(force.units.Select(spec => ForceDefinition.ParseNamed(spec).Unit));
        foreach (var wing in d.airWings)
            named.AddRange(wing.Value.Where(line => !string.IsNullOrEmpty(line.Value)).Select(line => line.Key));
        JObject raw = JObject.Parse(File.ReadAllText(Path.Combine(folder, "campaign.json")));
        foreach (JProperty classes in raw.Descendants().OfType<JProperty>().Where(p => p.Name == "classes" && p.Value is JObject))
            named.AddRange(((JObject)classes.Value).Properties().Select(p => p.Name));
        foreach (JValue value in raw.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.String))
            foreach (string word in ((string)value).Split(' ', ':', '|', ','))
                if (catalog.Data.Aircraft.ContainsKey(word))
                    named.Add(word);
        foreach (string unit in named.Where(u => u != null && catalog.Data.Ships.ContainsKey(u)).Distinct().ToList())
        {
            ShipSpec ship = catalog.Data.Ships[unit];
            Dictionary<string, string> changes = d.airWings.TryGetValue(unit, out var change) ? change : new Dictionary<string, string>();
            var wings = ship.WingLines.Select(w => AirWings.Apply(w.Value, changes)).ToList();
            foreach (var hull in AirWings.Named(unit, ship.WingLines, d.airWings))
                wings.Add(hull.Value);
            foreach (var lines in wings)
                named.AddRange(AirWings.Counts(lines).Select(c => c.Aircraft));
        }
        return new SortedSet<string>(named.Where(u => u != null && catalog.Data.Aircraft.ContainsKey(u)), StringComparer.Ordinal);
    }

    // The unit snapshot as a campaign of its year sees it: each type's loadouts as Game/Units/UnitCatalog gives them (each loadout's year from the
    // game's own LoadoutDate in its unit file, not the snapshot's year, which already has the Harpoon's in it: WeaponDates.
    // LoadoutYear over its weapons, then WeaponDates.Offered; a type with none in service keeps all, as UnitCatalog does).
    private sealed class CampaignView : IUnitCatalog
    {
        private readonly SnapshotCatalog _data;
        private readonly int _year;
        private readonly Dictionary<string, AircraftSpec> _aircraft = new Dictionary<string, AircraftSpec>();

        public CampaignView(int year)
        {
            _year = year;
            _data = SnapshotCatalog.Load(year);
        }

        public SnapshotCatalog Data => _data;

        public AircraftSpec Aircraft(string unitIni)
        {
            if (_aircraft.TryGetValue(unitIni, out AircraftSpec view))
                return view;
            view = _data.Aircraft(unitIni);
            var read = view.Loadouts.Select(l => (Loadout: l, Unheld: GameYear(unitIni, l.Name) ?? l.Year)).ToList();
            foreach (var (loadout, unheld) in read)
                loadout.Year = WeaponDates.LoadoutYear(unheld, loadout.Weapons.Keys);
            List<LoadoutSpec> offered = WeaponDates.Offered(read, _year, out List<LoadoutSpec> later);
            if (offered.Count > 0)
            {
                view.Loadouts = offered;
                view.LaterLoadouts = later;
            }
            return _aircraft[unitIni] = view;
        }

        // A loadout's LoadoutDate_<name> in its unit file's [WeaponSystems] (the first line, as the game reads a key; 0 without one), null when
        // the file can't be read here (one made from another, #!copy: the snapshot's year then).
        private static int? GameYear(string unitIni, string loadout)
        {
            string file = Path.Combine(TestPaths.Units, "aircraft", unitIni + ".ini");
            if (!File.Exists(file))
                return null;
            string[] lines = File.ReadAllLines(file);
            if (lines.Any(l => l.TrimStart().StartsWith("#!", StringComparison.Ordinal)))
                return null;
            var key = new System.Text.RegularExpressions.Regex(@"^\s*LoadoutDate_" + System.Text.RegularExpressions.Regex.Escape(loadout) + @"\s*=\s*(\d+)");
            foreach (string line in lines)
                if (key.Match(line) is var m && m.Success)
                    return int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            return 0;
        }

        public WeaponSpec Weapon(string ammo) => _data.Weapon(ammo);
        public ShipSpec Ship(string unitIni) => _data.Ship(unitIni);
        public string DisplayName(string unitIni) => _data.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _data.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _data.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _data.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _data.AmmoCategory(ammo);
    }

    // No loadout a 1972 campaign offers carries a weapon dated after 1972, and every weapon one carries is reviewed; nor does any path's own pick
    // from those loadouts (auto-resolve's AirWingLoadout against each kind of enemy, a carrier's search pair) or an older save's flight armed with
    // a loadout withheld now (DatedWeapons.PeriodLoadout).
    public static void No1972LoadoutOfferedCarriesALaterWeapon()
    {
        var view = new CampaignView(1972);
        var problems = new List<string>();
        int loadouts = 0;
        var types = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string id in Campaigns1972)
            types.UnionWith(TypesOf(id, view.Data));
        Assert.True(types.Count >= 35 && types.Contains("usn_p-3c") && types.Contains("wp_mig-27") && types.Contains("usn_sh-2f"), $"the 1972 types ({types.Count}): {string.Join(" ", types)}");
        bool Late(string ammo) => WeaponDates.FirstYear(ammo) > 1972;
        foreach (string type in types)
        {
            AircraftSpec spec = view.Aircraft(type);
            foreach (LoadoutSpec loadout in spec.Loadouts)
            {
                loadouts++;
                foreach (string ammo in loadout.Weapons.Where(w => w.Value > 0).Select(w => w.Key))
                {
                    if (Late(ammo))
                        problems.Add($"{type} {loadout.Name}: {ammo} (from {WeaponDates.FirstYear(ammo)})");
                    else if (!Period.Contains(ammo) && !AllowedByTheAuthor.Contains(ammo) && !Stores.Contains(ammo))
                        problems.Add($"{type} {loadout.Name}: {ammo} not reviewed for 1972 (date it in WeaponDates or review it here)");
                }
                if (!loadout.InService(1972))
                    problems.Add($"{type} {loadout.Name}: offered though in service from {loadout.Year}");
            }
            Assert.True(spec.LaterLoadouts.All(l => !l.InService(1972)), $"{type}: a later loadout in service");
            foreach (bool air in new[] { false, true })
                foreach (bool ships in new[] { false, true })
                    foreach (bool subs in new[] { false, true })
                        foreach (bool land in new[] { false, true })
                            if (WeaponExchange.AirWingLoadout(spec, air, ships, subs, land, view, bombers: air) is LoadoutSpec picked && picked.Weapons.Keys.Any(Late))
                                problems.Add($"{type}: auto-resolve picks {picked.Name}");
            if (CarrierSearch.Pick(view, new[] { (type, 4) }) is var (_, search, _) && spec.Loadout(search).Weapons.Keys.Any(Late))
                problems.Add($"{type}: a carrier's search flies {search}");
            foreach (LoadoutSpec withheld in spec.LaterLoadouts)
                if (DatedWeapons.PeriodLoadout(view, type, withheld.Name, withheld.Weapons, 1972, Late) is LoadoutSpec period && (period.Weapons.Keys.Any(Late) || !period.InService(1972)))
                    problems.Add($"{type}: a flight armed with {withheld.Name} takes {period.Name}");
        }
        Assert.True(loadouts > 120, $"({loadouts} loadouts checked)");
        Assert.True(problems.Count == 0, string.Join("; ", problems.Distinct()));
    }

    // The P-3C's Harpoon loadouts (AntiShip, AntiShipHeavy, Recon: LoadoutDate 1979, the AGM-84A from 1977) are not its loadouts in 1972, where it
    // flies Empty, Ferry, ASW and Strike, and a flight of an older save armed with AntiShip takes a period one; in 1985 they are offered again.
    public static void TheP3CsHarpoonLoadoutsWaitTheirYear()
    {
        var early = new CampaignView(1972);
        AircraftSpec p3 = early.Aircraft("usn_p-3c");
        string Names(IEnumerable<LoadoutSpec> l) => string.Join(",", l.Select(x => x.Name));
        Assert.True(Names(p3.Loadouts) == "Empty,Ferry,ASW,Strike", "1972: " + Names(p3.Loadouts));
        Assert.True(Names(p3.LaterLoadouts) == "AntiShip,AntiShipHeavy,Recon" && p3.LaterLoadouts.All(l => l.Year == 1979), "1972, later: " + Names(p3.LaterLoadouts));
        Assert.True(!p3.Loadouts.SelectMany(l => l.Weapons.Keys).Any(w => w.StartsWith("usn_agm-84", StringComparison.Ordinal)), "1972: no Harpoon in any loadout of it");
        LoadoutSpec period = DatedWeapons.PeriodLoadout(early, "usn_p-3c", "AntiShip", new Dictionary<string, int> { ["usn_agm-84a"] = 4 }, 1972, w => !WeaponDates.InService(w, 1972));
        Assert.True(period != null && period.Name == "Empty", "an older save's 1972 P-3C armed with AntiShip: " + period?.Name);

        AircraftSpec later = new CampaignView(1985).Aircraft("usn_p-3c");
        LoadoutSpec antiShip = later.Loadouts.FirstOrDefault(l => l.Name == "AntiShip");
        Assert.True(antiShip != null && antiShip.Weapons.Keys.Any(w => w.StartsWith("usn_agm-84", StringComparison.Ordinal)) && later.LaterLoadouts.Count == 0,
                    "1985: " + Names(later.Loadouts));
    }

    // A type the table would leave with no armed loadout in service keeps those its own dates give it (at those years); one with another armed
    // loadout in service loses the late one. A loadout's own later date stays (the table never brings one forward, but for the HARM's).
    public static void ATypeKeepsWhatItCouldFly()
    {
        LoadoutSpec L(string name, int year, params string[] weapons) => new LoadoutSpec { Name = name, Year = year, Weapons = weapons.ToDictionary(w => w, w => 2) };
        List<(LoadoutSpec, int)> Read(params LoadoutSpec[] l) => l.Select(x => (x, x.Year)).Select(r => { r.x.Year = WeaponDates.LoadoutYear(r.Item2, r.x.Weapons.Keys); return (r.x, r.Item2); }).ToList();

        var onlyLate = Read(L("Ferry", 0), L("AntiShip", 0, "wp_as-14b"), L("Later", 1985, "wp_as-14b"));
        List<LoadoutSpec> kept = WeaponDates.Offered(onlyLate, 1972, out List<LoadoutSpec> later);
        Assert.True(string.Join(",", kept.Select(l => l.Name)) == "Ferry,AntiShip" && kept[1].Year == 0 && later.Single().Name == "Later" && later[0].Year == 1985,
                    "nothing else armed: its AntiShip kept (" + string.Join(",", kept.Select(l => $"{l.Name} {l.Year}")) + ")");

        var withOther = Read(L("Ferry", 0), L("AntiShip", 0, "wp_as-14b"), L("Strike", 0, "wp_fab-500"));
        kept = WeaponDates.Offered(withOther, 1972, out later);
        Assert.True(string.Join(",", kept.Select(l => l.Name)) == "Ferry,Strike" && later.Single().Name == "AntiShip" && later[0].Year == 1980,
                    "another armed: the Kh-29 one waits for 1980");
        kept = WeaponDates.Offered(Read(L("Ferry", 0), L("AntiShip", 0, "wp_as-14b"), L("Strike", 0, "wp_fab-500")), 1985, out later);
        Assert.True(kept.Count == 3 && later.Count == 0, "1985: all");

        // (HARM allowed in 1985.) A HARM loadout takes the HARM's year, before the game's; a Sidearm one keeps the later of the two.
        Assert.True(WeaponDates.LoadoutYear(1988, new[] { "usn_aim-9g", "usn_agm-88a", "usn_rockeye" }) == 1985
                    && WeaponDates.LoadoutYear(1986, new[] { "usn_agm-122a", "usn_rockeye" }) == 1986
                    && WeaponDates.LoadoutYear(1979, new[] { "usn_agm-84a" }) == 1979 && WeaponDates.LoadoutYear(0, new[] { "usn_agm-84a" }) == 1977,
                    "the HARM's year rules its loadouts; the others the later of the game's and the table's");
    }

    // (HARM allowed in 1985.) The A-7E's and EA-6B's SEADAdvanced (HARM; the game dates them 1988 and 1986) are offered in
    // the 1985 campaigns; the AV-8A's and AH-1T's (Sidearm, 1986) are not; in 1972 none of them.
    public static void HarmIn1985SidearmNot()
    {
        var later = new CampaignView(1985);
        foreach (string type in new[] { "usn_a-7e", "usn_ea-6b" })
            Assert.True(later.Aircraft(type).Loadouts.FirstOrDefault(l => l.Name == "SEADAdvanced") is LoadoutSpec l && l.Year == 1985
                        && l.Weapons.Keys.Any(w => w.StartsWith("usn_agm-88", StringComparison.Ordinal)), type + "'s SEADAdvanced in 1985");
        foreach (string type in new[] { "usmc_av-8a", "usmc_ah-1t" })
            Assert.True(later.Aircraft(type).LaterLoadouts.Any(l => l.Name == "SEADAdvanced") && later.Aircraft(type).Loadouts.All(l => l.Name != "SEADAdvanced"),
                        type + "'s SEADAdvanced (Sidearm) not in 1985");
        var early = new CampaignView(1972);
        Assert.True(early.Aircraft("usn_a-7e").LaterLoadouts.Any(l => l.Name == "SEADAdvanced" && l.Year == 1985), "the A-7E's SEADAdvanced not in 1972");
    }

    // (An older save's orders that arm a withheld loadout by name take a period one as it loads (DatedWeapons.Withhold): an
    // alert line, a standing patrol's relief, a front support, the AI's air mission. And a withheld name is found as it is (AircraftSpec.Loadout),
    // not swapped for the type's first loadout, so arming it is refused (AirOperations.Prepare: not in service).)
    public static void AnOlderSavesOrdersTakePeriodLoadouts()
    {
        var view = new CampaignView(1972);
        AircraftSpec p3 = view.Aircraft("usn_p-3c");
        Assert.True(p3.Loadout("AntiShip") is LoadoutSpec own && own.Name == "AntiShip" && !own.InService(1972), "the withheld AntiShip found as it is, not in service");

        var state = new DynamicCampaignMod.Core.State.CampaignState { Now = new DateTime(1972, 7, 15) };
        state.AlertLines.Add(new DynamicCampaignMod.Core.State.AlertLine { Id = 1, BaseId = "x", UnitIni = "wp_mig-27", LoadoutName = "SEADLongRange", Count = 2 });
        state.ReliefStations.Add(new DynamicCampaignMod.Core.State.ReliefStation { Id = 2, BaseId = "x", UnitIni = "usn_p-3c", LoadoutName = "Recon", Count = 1 });
        state.FrontSupports.Add(new DynamicCampaignMod.Core.State.FrontSupport { Id = 3, BaseId = "x", UnitIni = "wp_su-24a", LoadoutName = "AntiShip", Count = 2 });
        var ai = new DynamicCampaignMod.Core.AI.SideAiState { SideId = "red" };
        ai.Tasks.Add(new DynamicCampaignMod.Core.AI.AirMissionTask { UnitIni = "wp_su-24a", LoadoutName = "SEAD", Count = 2 });
        state.AiSides["red"] = ai;
        DatedWeapons.Withhold(state, view);

        bool Period(string type, string name) => view.Aircraft(type).Loadouts.FirstOrDefault(l => l.Name == name) is LoadoutSpec l && l.InService(1972)
                                                 && !l.Weapons.Keys.Any(w => WeaponDates.FirstYear(w) > 1972);
        var task = (DynamicCampaignMod.Core.AI.AirMissionTask)ai.Tasks[0];
        Assert.True(Period("wp_mig-27", state.AlertLines[0].LoadoutName) && Period("usn_p-3c", state.ReliefStations[0].LoadoutName)
                    && Period("wp_su-24a", state.FrontSupports[0].LoadoutName) && Period("wp_su-24a", task.LoadoutName),
                    $"period loadouts: {state.AlertLines[0].LoadoutName}, {state.ReliefStations[0].LoadoutName}, {state.FrontSupports[0].LoadoutName}, {task.LoadoutName}");
        Assert.True(state.ReliefStations[0].LoadoutName == "ASW", "a P-3C relief on Recon (torpedoes, sonobuoys) flies ASW: " + state.ReliefStations[0].LoadoutName);
    }
}
