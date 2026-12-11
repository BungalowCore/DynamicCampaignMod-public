using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;

// (0.26, auto-resolve step 1) The game unit snapshot (fixtures/game_units_<year>.json, tools/UnitSnapshot): it loads whole, covers the
// units and weapons the auto-resolve benchmarks and the campaigns name, agrees with the unit files read independently, and has the
// game's figures where the old hand-written calibration fixture had others (docs/AUTO-RESOLVE-BENCHMARKS.md, "Fixture discrepancies").
internal static class UnitSnapshotTests
{
    private static readonly int[] Years = { 1985, 1972 };

    // Both years load, as written: read and written back, the file is unchanged (no field of a spec lost by the reader).
    public static void SnapshotsLoad()
    {
        foreach (int year in Years)
        {
            SnapshotCatalog catalog = SnapshotCatalog.Load(year);
            UnitSnapshot data = catalog.Data;
            Assert.True(data.Year == year && data.Source == "StreamingAssets/original", $"{year}: the snapshot of {data.Year} from {data.Source}");
            Assert.True(data.Ships.Count >= 200 && data.Aircraft.Count >= 60 && data.Weapons.Count >= 200,
                $"{year}: {data.Ships.Count} ships and land units, {data.Aircraft.Count} aircraft, {data.Weapons.Count} weapons");
            string path = Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), UnitSnapshot.FileName(year));
            string text = File.ReadAllText(path);
            Assert.True(UnitSnapshot.Read(text).Write() == text, $"{year}: the snapshot read and written back differs from the file");
            // (A unit or weapon it hasn't is an error, never made-up figures.)
            bool threw = false;
            try
            {
                catalog.Ship("no_such_ship");
            }
            catch (KeyNotFoundException)
            {
                threw = true;
            }
            Assert.True(threw && catalog.Weapon("").Key == "", "a unit not in the snapshot throws; no ammunition is an empty weapon, as in game");
        }
    }

    // A snapshot is stale when the game's data files it was made from changed (UnitSnapshot.HashOf, the same
    // hash the generator stored): regenerate it, README "Regenerating the unit snapshot". A game update that changes none of them
    // leaves it valid; the build is only named in the message.
    public static void SnapshotIsOfTheInstalledGame()
    {
        string hash = UnitSnapshot.HashOf(TestPaths.Units), build = UnitSnapshot.GameBuild(Path.Combine(TestPaths.Units, ".."));
        foreach (int year in Years)
        {
            UnitSnapshot data = SnapshotCatalog.Load(year).Data;
            Assert.True(data.DataHash == hash,
                $"the {year} snapshot was made from other game data ({data.Game}) than the installed game's ({build}): run tools/UnitSnapshot and review the diff");
        }
    }

    // Every unit and weapon the benchmarks name (their `ids` that are game files), every unit of the campaigns' catalogues, the
    // aircraft their ships carry and every weapon any of them carries in any loadout.
    public static void SnapshotCoversTheBenchmarksAndCampaigns()
    {
        string doc = File.ReadAllText(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", "..", "docs", "AUTO-RESOLVE-BENCHMARKS.md"));
        var ids = Regex.Matches(doc, "`([a-z0-9][a-z0-9_.\\-]*)`").Select(m => m.Groups[1].Value).Distinct().ToList();
        bool Unit(string id) => new[] { "aircraft", "land_units", "vessels", "biologic" }.Any(f => File.Exists(Path.Combine(TestPaths.Units, f, id + ".ini")));
        bool Ammo(string id) => File.Exists(Path.Combine(TestPaths.Units, "ammunition", id + ".ini"));
        var campaigns = new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" }
            .SelectMany(id => CampaignDefinition.Load(TestPaths.Campaign(id)).catalogue.Where(e => !e.ground).Select(e => e.unit)).Distinct().ToList();
        Assert.True(ids.Count(Unit) >= 40 && ids.Count(Ammo) >= 40 && campaigns.Count >= 50, $"{ids.Count(Unit)} benchmark units, {ids.Count(Ammo)} weapons, {campaigns.Count} catalogue units");
        foreach (int year in Years)
        {
            UnitSnapshot data = SnapshotCatalog.Load(year).Data;
            bool Has(string unit) => data.Ships.ContainsKey(unit) || data.Aircraft.ContainsKey(unit);
            string missing = string.Join(", ", ids.Where(Unit).Concat(campaigns).Where(u => !Has(u))
                .Concat(ids.Where(Ammo).Where(a => !data.Weapons.ContainsKey(a))).Distinct());
            Assert.True(missing.Length == 0, $"{year}: not in the snapshot: {missing}");
            var carried = data.Ships.Values.SelectMany(s => s.Ammo.Keys.Concat(s.Loadouts.SelectMany(l => l.Ammo.Keys)))
                .Concat(data.Aircraft.Values.SelectMany(a => a.Loadouts.SelectMany(l => l.Weapons.Keys)));
            string unarmed = string.Join(", ", carried.Where(a => !data.Weapons.ContainsKey(a) || !data.AmmoCategories.ContainsKey(a)).Distinct());
            Assert.True(unarmed.Length == 0, $"{year}: weapons carried but not in the snapshot: {unarmed}");
            string flown = string.Join(", ", data.Ships.Values.SelectMany(s => s.AirGroup.Concat(s.HullAirGroups.Values.SelectMany(g => g)))
                .Select(a => a.Aircraft).Where(a => !data.Aircraft.ContainsKey(a)).Distinct());
            Assert.True(flown.Length == 0, $"{year}: aircraft carried but not in the snapshot: {flown}");
            Assert.True(data.Ships.Keys.All(data.SpeedKnots.ContainsKey) && data.Ships.Keys.Concat(data.Aircraft.Keys).All(data.Names.ContainsKey),
                $"{year}: every unit has its speed and name");
        }
    }

    // The snapshot against the unit and ammunition files read here on their own (Core/Data/IniText.AsGameReads, a key's first line):
    // every ship's displacement, AAW rating and CIWS mounts, every weapon's launch range and warhead. A check of tools/UnitSnapshot's
    // port of the game's ini reader, by a reader of its own. What it shares with UnitCatalog: the rules for a value
    // the file doesn't give (3,000 t, at least 10; AAW 0; Type=CIWS in [WeaponSystem1] to [WeaponSystemN], at least 30 looked at), and
    // for a weapon only the files' MaxLaunchRange and Power above 0 are compared (UnitCatalog's fallbacks, a shell's MaxRange or a
    // torpedo's fuel, the kind's usual Power, aren't re-derived). So that the check isn't of those shared defaults, most ships and
    // weapons must give the values themselves.
    public static void SnapshotAgreesWithTheUnitFiles()
    {
        UnitSnapshot data = SnapshotCatalog.Load(1985).Data;
        int ships = 0, vessels = 0, weapons = 0, displacements = 0, ranges = 0, powers = 0;
        foreach (var (unit, spec) in data.Ships)
        {
            string file = new[] { "vessels", "land_units", "biologic" }.Select(f => Path.Combine(TestPaths.Units, f, unit + ".ini")).FirstOrDefault(File.Exists);
            if (file == null)
                continue;
            var ini = Read(file);
            displacements += Number(ini, "Physics", "Displacement") is > 0 ? 1 : 0;
            // (A land unit's file gives no displacement: the share below is of the vessels. The campaigns' base defences, radars and SAM sites
            // put many land units in the snapshot since the fixtures were last made.)
            vessels += file.Contains(Path.DirectorySeparatorChar + "vessels" + Path.DirectorySeparatorChar) ? 1 : 0;
            double displacement = Math.Max(10, Number(ini, "Physics", "Displacement") ?? 3000);
            int aaw = (int)(Number(ini, "AI", "AAW_Capability") ?? 0);
            int systems = (int)(Number(ini, "WeaponSystems", "NumberOfWeaponSystems") ?? 0);
            int ciws = Enumerable.Range(1, Math.Max(systems, 30)).Count(i => Text(ini, $"WeaponSystem{i}", "Type").Equals("CIWS", StringComparison.OrdinalIgnoreCase));
            Assert.True(Math.Abs(spec.DisplacementT - displacement) < 0.5 && spec.GameAaw == aaw && spec.Ciws == ciws,
                $"{unit}: snapshot {spec.DisplacementT} t, AAW {spec.GameAaw}, {spec.Ciws} CIWS; its file {displacement} t, AAW {aaw}, {ciws} CIWS");
            ships++;
        }
        foreach (var (ammo, weapon) in data.Weapons)
        {
            var ini = Read(Path.Combine(TestPaths.Units, "ammunition", ammo + ".ini"));
            double? range = Number(ini, "Guidance", "MaxLaunchRange"), power = Number(ini, "WarheadData", "Power");
            Assert.True(range is not > 0 || Math.Abs(weapon.RangeNm - range.Value) < 1e-3, $"{ammo}: snapshot {weapon.RangeNm} nm, its file's MaxLaunchRange {range}");
            Assert.True(power is not > 0 || Math.Abs(weapon.Power - power.Value) < 1e-3, $"{ammo}: snapshot Power {weapon.Power}, its file {power}");
            weapons++;
            ranges += range is > 0 ? 1 : 0;
            powers += power is > 0 ? 1 : 0;
        }
        Assert.True(ships >= 200 && weapons >= 200, $"{ships} ships and {weapons} weapons checked");
        Assert.True(displacements >= vessels * 0.8 && ranges >= weapons / 2 && powers >= weapons / 2,
            $"values from the files themselves: {displacements} of {vessels} vessels' displacements ({ships} ships and land units), {ranges} and {powers} of {weapons} ranges and warheads");
    }

    // --- The old fixture's discrepancies, pinned to the game's figures (1985) ------------------------------------------------------

    // The Ticonderoga sails in 1985 with her Default loadout: RIM-66C (SM-2MR Block I), 40 nm; the 90 nm RIM-66G is the Late loadout's,
    // from 1986.
    public static void TiconderogaSailsWithTheRim66cIn1985()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        ShipSpec tico = catalog.Ship("usn_cg_ticonderoga");
        Assert.True(tico.DefaultLoadout == "Default" && tico.Ammo.TryGetValue("usn_rim-66c", out int rounds) && rounds == 68 && !tico.Ammo.ContainsKey("usn_rim-66g"),
            $"Ticonderoga 1985: {tico.DefaultLoadout} loadout, {string.Join(", ", tico.Ammo.Select(a => $"{a.Key} {a.Value}"))}");
        Assert.True(catalog.Weapon("usn_rim-66c").RangeNm == 40 && catalog.Weapon("usn_rim-66c").Aaw, $"RIM-66C reaches {catalog.Weapon("usn_rim-66c").RangeNm} nm (40)");
        ShipLoadout late = tico.Loadouts.Single(l => l.Name == "Late");
        Assert.True(late.Year == 1986 && late.Ammo.ContainsKey("usn_rim-66g") && catalog.Weapon("usn_rim-66g").RangeNm == 90,
            "her Late loadout (1986) has the 90 nm RIM-66G");
        Assert.True(tico.GameAaw == 9 && tico.Ciws == 2 && tico.DisplacementT == 9600, $"Ticonderoga: AAW {tico.GameAaw}, {tico.Ciws} CIWS, {tico.DisplacementT} t");
    }

    // The SS-N-19: Power 82 and 1,100 kn (not 150 and 1,500), from 30 to 270 nm; the Kirov 25,860 t.
    public static void SsN19IsPower82()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec granit = catalog.Weapon("wp_ss-n-19");
        Assert.True(granit.Power == 82 && granit.SpeedKnots == 1100 && granit.RangeNm == 270 && granit.MinRangeNm == 30 && granit.Asuw,
            $"SS-N-19: Power {granit.Power}, {granit.SpeedKnots} kn, {granit.MinRangeNm}-{granit.RangeNm} nm");
        ShipSpec kirov = catalog.Ship("wp_rkr_kirov");
        Assert.True(kirov.DisplacementT == 25860 && kirov.Ammo["wp_ss-n-19"] == 20 && kirov.Ammo["wp_sa-n-6"] == 96 && kirov.Ciws == 8 && kirov.GameAaw == 9,
            $"Kirov: {kirov.DisplacementT} t, {kirov.Ammo["wp_ss-n-19"]} SS-N-19, {kirov.Ammo["wp_sa-n-6"]} SA-N-6, {kirov.Ciws} CIWS");
    }

    // Kitty Hawk: 83,000 t, her Sea Sparrows (48 RIM-7M) and no CIWS in her file.
    public static void KittyHawkHasNoCiws()
    {
        ShipSpec hawk = SnapshotCatalog.Load(1985).Ship("usn_cv_kitty_hawk");
        Assert.True(hawk.Ciws == 0 && hawk.DisplacementT == 83000 && hawk.Ammo.Count == 1 && hawk.Ammo["usn_rim-7m"] == 48,
            $"Kitty Hawk: {hawk.Ciws} CIWS, {hawk.DisplacementT} t, {string.Join(", ", hawk.Ammo.Select(a => $"{a.Key} {a.Value}"))}");
        Assert.True(hawk.AirGroup.Any(a => a.Aircraft == "usn_f-14a"), "her air group has her F-14As");
    }

    // The 1984 Knox: no Sea Sparrow (no anti-air missile at all), Harpoons from her ASROC launcher; the 1972 Knox has her BPDMS.
    public static void Knox84HasNoSeaSparrow()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        ShipSpec knox = catalog.Ship("usn_ff_knox_84");
        Assert.True(!knox.Ammo.Keys.Any(a => catalog.Weapon(a).Missile && catalog.Weapon(a).Aaw) && knox.Ammo["usn_rgm-84c"] == 4 && knox.Ciws == 1,
            $"Knox 1984: {string.Join(", ", knox.Ammo.Select(a => $"{a.Key} {a.Value}"))}, {knox.Ciws} CIWS");
        ShipSpec early = SnapshotCatalog.Load(1972).Ship("usn_ff_knox_72");
        Assert.True(early.Ammo.TryGetValue("usn_rim-7", out int sparrows) && sparrows == 8, "the 1972 Knox has her 8 Sea Sparrows");
    }

    // A Redut coastal battery: one SS-N-3B on its launcher (its magazine is the launcher's one round).
    public static void RedutHasOneMissile()
    {
        ShipSpec redut = SnapshotCatalog.Load(1985).Ship("wp_asc_redut");
        Assert.True(redut.Ammo.Count == 1 && redut.Ammo["wp_ss-n-3b"] == 1, $"Redut: {string.Join(", ", redut.Ammo.Select(a => $"{a.Key} {a.Value}"))}");
    }

    // Launchers without a magazine hold NumberOfContainers x weapons.ini NumberOfAttachments (ShipStores): the .ini lists one container
    // a Mk 141 (4 Harpoons each) or armored box launcher. Spruance: 2 Mk 141, 8 Harpoons; Iowa: 8 RGM-109B, 24 RGM-109C, 16 Harpoons.
    public static void LauncherRoundsAreContainersTimesAttachments()
    {
        var weaponsIni = Read(Path.Combine(TestPaths.Units, "systems", "weapons.ini"));
        Assert.True(Number(weaponsIni, "MK141", "NumberOfAttachments") == 4, "a Mk 141 holds 4 Harpoons a container");
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        ShipSpec spruance = catalog.Ship("usn_dd_spruance"), iowa = catalog.Ship("usn_bb_iowa");
        Assert.True(spruance.Ammo["usn_rgm-84c"] == 8, $"Spruance: {spruance.Ammo["usn_rgm-84c"]} Harpoons (8)");
        Assert.True(iowa.Ammo["usn_rgm-109b"] == 8 && iowa.Ammo["usn_rgm-109c"] == 24 && iowa.Ammo["usn_rgm-84c"] == 16,
            $"Iowa: {iowa.Ammo["usn_rgm-109b"]} RGM-109B (8), {iowa.Ammo["usn_rgm-109c"]} RGM-109C (24), {iowa.Ammo["usn_rgm-84c"]} Harpoons (16)");
    }

    // Loadouts and date-based weapons follow the year: a 1985 Los Angeles sails her Late loadout (14 ADCAPs), a 1972 one her Default,
    // its DateBased_HWT the Mk 48 of then (0,usn_mk48|1982,usn_mk48_mod4|1986,...).
    public static void DateBasedWeaponsFollowTheYear()
    {
        ShipSpec late = SnapshotCatalog.Load(1985).Ship("usn_ssn_los_angeles"), early = SnapshotCatalog.Load(1972).Ship("usn_ssn_los_angeles");
        Assert.True(late.DefaultLoadout == "Late" && late.Ammo["usn_mk48_mod4_adcap"] == 14, $"1985: {late.DefaultLoadout}, {string.Join(", ", late.Ammo.Keys)}");
        Assert.True(early.DefaultLoadout == "Default" && early.Ammo["usn_mk48"] == 12 && !early.Ammo.ContainsKey("usn_mk48_mod4"),
            $"1972: {early.DefaultLoadout}, {string.Join(", ", early.Ammo.Keys)}");
        Assert.True(SnapshotCatalog.Load(1985).IsSubmarine("usn_ssn_los_angeles") && !SnapshotCatalog.Load(1985).IsSubmarine("usn_dd_spruance"), "a submarine is one");
    }

    // A unit file read on its own: sections, each key's first line, comments cut as the game cuts them. ((Game 0.9) And what a file it
    // names with #!alias gives where it gives nothing itself: the Hai Shih's displacement is the Santa Fe's. Aliases of aliases are
    // followed one after the other here, where the game reads them in the order met: the same for every file the game has today.)
    private static Dictionary<string, Dictionary<string, string>> Read(string path)
    {
        var ini = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string> section = null;
        var aliases = new List<string>();
        foreach (string line in File.ReadLines(path))
        {
            if (line.Trim().StartsWith("#!alias", StringComparison.Ordinal))
                aliases.Add(line.Trim().Substring("#!alias".Length).Trim());
            // ((1.0.1, game 0.9's #!copy, as tools/UnitSnapshot now reads it) A file made from another's: the Leaf's displacement is the
            // sealift tanker's it is copied from. Read after the file, before its aliases, as the game reads it.)
            if (line.Trim().StartsWith("#!copy", StringComparison.OrdinalIgnoreCase))
                aliases.InsertRange(0, line.Trim().Substring("#!copy".Length).Split(',').Select(c => c.Trim()).Where(c => c.Length > 0));
            string text = IniText.AsGameReads(line.Trim()).Trim();
            Match header = Regex.Match(text, "^\\[(.+)\\]");
            if (header.Success)
            {
                if (!ini.TryGetValue(header.Groups[1].Value, out section))
                    ini[header.Groups[1].Value] = section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int equals = text.IndexOf('=');
            if (section != null && equals > 0)
                section.TryAdd(text.Substring(0, equals).Trim(), text.Substring(equals + 1).Trim());
        }
        foreach (string alias in aliases)
        {
            string other = Path.Combine(TestPaths.Units, alias.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(other))
                continue;
            foreach (var (name, keys) in Read(other))
            {
                if (!ini.TryGetValue(name, out var mine))
                    ini[name] = mine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in keys)
                    mine.TryAdd(key, value);
            }
        }
        return ini;
    }

    private static string Text(Dictionary<string, Dictionary<string, string>> ini, string section, string key) =>
        ini.TryGetValue(section, out var keys) && keys.TryGetValue(key, out string value) ? value : "";

    private static double? Number(Dictionary<string, Dictionary<string, string>> ini, string section, string key) =>
        double.TryParse(Text(ini, section, key), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double n) ? n : null;
}
