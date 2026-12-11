using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;

// (0.26, own ratings) dotnet run --project tools/Ratings: the approved table of the mod's own AAW / ASuW / ASW ratings (docs/ratings/
// ratings-table.csv, .md and surprises.txt) from the tests' unit snapshot and the game's ini files, compared with the game's. The generator
// that was approved (the Aegis bonus added with it), reading the ini files itself: the mod's own
// Core/Data/Ratings must give the same figures from the snapshot's facts (RatingsTests.EveryRowOfTheApprovedTable is the guard).
internal static class Program
{
    // (Baked in by the csproj, as tools/UnitSnapshot's.)
    static string Meta(string key) => typeof(Program).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>().First(a => a.Key == key).Value;
    static readonly string Repo = Path.GetFullPath(Meta("RepoDir"));
    static readonly string Original = Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original");
    static string Out;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---------------- ini ----------------
    sealed class Ini
    {
        public readonly Dictionary<string, Dictionary<string, string>> S = new(StringComparer.OrdinalIgnoreCase);
        public static Ini Load(string path)
        {
            var ini = new Ini();
            if (!File.Exists(path)) return ini;
            Dictionary<string, string> cur = null;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("["))
                {
                    int end = line.IndexOf(']');
                    string name = end > 0 ? line.Substring(1, end - 1).Trim() : line.Trim('[', ']');
                    if (!ini.S.TryGetValue(name, out cur)) ini.S[name] = cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }
                if (cur == null) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1);
                int c = val.IndexOf("//", StringComparison.Ordinal);
                if (c >= 0) val = val.Substring(0, c);
                c = val.IndexOf(" #", StringComparison.Ordinal);
                if (c >= 0) val = val.Substring(0, c);
                c = val.IndexOf("\t#", StringComparison.Ordinal);
                if (c >= 0) val = val.Substring(0, c);
                val = val.Trim();
                if (!cur.ContainsKey(key)) cur[key] = val;
            }
            return ini;
        }
        public bool Has(string s) => S.ContainsKey(s);
        public string Get(string s, string k, string d = "") => S.TryGetValue(s, out var sec) && sec.TryGetValue(k, out var v) ? v : d;
        public double Num(string s, string k, double d = 0) => double.TryParse(Get(s, k, ""), NumberStyles.Float, Inv, out double v) ? v : d;
        public bool HasKey(string s, string k) => S.TryGetValue(s, out var sec) && sec.ContainsKey(k);
    }

    static readonly Ini Sensors = Ini.Load(Path.Combine(Original, "systems", "sensors.ini"));
    static readonly Ini Weapons = Ini.Load(Path.Combine(Original, "systems", "weapons.ini"));
    static readonly Dictionary<string, Ini> AmmoInis = new();
    static Ini AmmoIni(string key)
    {
        if (!AmmoInis.TryGetValue(key, out Ini ini)) AmmoInis[key] = ini = Ini.Load(Path.Combine(Original, "ammunition", key + ".ini"));
        return ini;
    }
    static string UnitPath(string unit)
    {
        foreach (string f in new[] { "vessels", "aircraft", "land_units" })
        {
            string p = Path.Combine(Original, f, unit + ".ini");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    // ---------------- model ----------------
    sealed class Sys { public string Section, Type, Name; public List<string> Ammo = new(); public List<string> Sensors = new(); }
    sealed class Sensor { public string Id, Type, Name; public Ini Def => Sensors; public string Section => Name; }

    sealed class Result
    {
        public double Aaw, Asuw, Asw;                       // hull raw
        public double WingAaw, WingAsuw, WingAsw;           // air group raw (aloft share)
        public List<(string Cat, string Text, double Val)> Parts = new();
        public void Add(string cat, string text, double val) { if (val > 0.005) Parts.Add((cat, text, val)); }
        public string Why(string cat) => string.Join("; ", Parts.Where(p => p.Cat == cat).OrderByDescending(p => p.Val).Take(3).Select(p => $"{p.Text} {p.Val:0.#}"));
    }

    static UnitSnapshot Snap;
    static int Year;
    static WeaponSpec W(string key) => Snap.Weapons.TryGetValue(key, out WeaponSpec w) ? w : new WeaponSpec { Key = key };

    static string Resolve(Ini ini, string ammo)
    {
        ammo = (ammo ?? "").Trim();
        if (!ammo.StartsWith("DateBased_")) return ammo;
        var opts = ini.Get("WeaponSystems", ammo).Split('|').Select(o => o.Split(',')).Where(p => p.Length >= 2 && int.TryParse(p[0].Trim(), out _))
            .Select(p => (Y: int.Parse(p[0].Trim()), A: p[1].Trim())).OrderBy(p => p.Y).ToList();
        if (opts.Count == 0) return "";
        string r = opts.LastOrDefault(o => o.Y <= Year).A ?? opts[0].A;
        return r.Equals("None", StringComparison.OrdinalIgnoreCase) ? "" : r;
    }

    static string Section(Ini ini, int n, string loadout)
    {
        string section = "WeaponSystem" + n;
        string own = section + (string.IsNullOrEmpty(loadout) ? "Default" : loadout);
        if (!ini.Has(own)) return section;
        if (ini.HasKey(own, "SystemName")) return own;
        return ini.Get(section, "Type").Equals("Hardpoint", StringComparison.OrdinalIgnoreCase) ? section : null;
    }

    static List<Sys> Systems(Ini ini, string loadout)
    {
        var list = new List<Sys>();
        int count = (int)ini.Num("WeaponSystems", "NumberOfWeaponSystems", 0);
        for (int j = 1; j <= Math.Max(count, 30); j++)
        {
            string sec = Section(ini, j, loadout == "Default" ? null : loadout);
            if (sec == null || !ini.Has(sec)) continue;
            var s = new Sys { Section = sec, Type = ini.Get(sec, "Type"), Name = ini.Get(sec, "SystemName") };
            if (s.Type.Length == 0) continue;
            string mag = ini.Get(sec, "AssociatedMagazine");
            if (mag.Length > 0 && ini.Has(mag))
            {
                int types = (int)ini.Num(mag, "NumberOfAmmunitionTypes", 1);
                for (int i = 1; i <= types; i++) { string a = Resolve(ini, ini.Get(mag, $"Ammunition{i}")); if (a.Length > 0) s.Ammo.Add(a); }
            }
            string own = Resolve(ini, ini.Get(sec, "Ammunition"));
            if (own.Length > 0) s.Ammo.Add(own);
            s.Sensors.AddRange(ini.Get(sec, "AssociatedSensors").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            list.Add(s);
        }
        return list;
    }

    static Dictionary<string, Sensor> SensorsOf(Ini ini)
    {
        var d = new Dictionary<string, Sensor>(StringComparer.OrdinalIgnoreCase);
        int n = (int)ini.Num("SensorSystems", "NumberOfSensorSystems", 0);
        for (int i = 1; i <= Math.Max(n, 30); i++)
        {
            string sec = "SensorSystem" + i;
            if (!ini.Has(sec)) continue;
            d[sec] = new Sensor { Id = sec, Type = ini.Get(sec, "Type"), Name = ini.Get(sec, "SystemName") };
        }
        return d;
    }

    static double Pk(WeaponSpec w, double dflt) => w.GunKill > 0 ? w.GunKill : dflt;

    // A sonar's detection value: active range (km)/5 + passive range (km)/20, by its processing (SignalProcessing, 4 = 1).
    static double SonarValue(string name, out string type)
    {
        type = Sensors.Get(name, "Type");
        double a = Sensors.Num(name, "ActiveRange"), p = Sensors.Num(name, "PassiveRange");
        double sp = Sensors.Num(name, "SignalProcessing", 2);
        double cz = Sensors.Num(name, "MaxConvergenceZones", 0);
        return (a / 5 + p / 20) * Math.Sqrt(Math.Max(1, sp) / 4) * (1 + 0.1 * Math.Min(cz, 2));
    }

    // ---------------- weapons, common to ships and aircraft ----------------
    // Anti-ship missile: rounds x Pk x warhead (Power/25) x fast factor x range factor x ((0.26, auto-resolve step 7b, rule 5) its
    // penetration against a reference defence: its ECCM, evasiveness, defence bonus and height, the Harpoon A's 1; the snapshot's figures,
    // read as the game reads them, through Core/Data/Countermeasures, the auto-resolve's own).
    static double Ssm(WeaponSpec w, int n) =>
        n * Pk(w, 0.8) * Math.Pow(Math.Max(0.4, w.Power / 25.0), 0.75) * (w.SpeedKnots >= 1200 ? 1.67 : 1) * Math.Sqrt(Math.Min(Math.Max(w.RangeNm, 3), 300) / 30.0)
        * Countermeasures.Penetration(w);

    static bool AsrocType(string key) => AmmoIni(key).Get("General", "Type").Equals("ASROC", StringComparison.OrdinalIgnoreCase);

    // An anti-submarine weapon's kill value: guided (torpedo, ASROC-type) 0.5 a round, unguided (RBU, depth charges) 0.12; stand-off reach
    // (ASROC 6 nm, SS-N-14 30 nm) adds up to 2x; at most 16 rounds count (a magazine deeper than a battle's worth adds nothing).
    static double AswWeapon(WeaponSpec w, int n, out string kind)
    {
        bool torpedo = w.Category == AmmoCategory.Torpedo;
        bool asroc = !torpedo && (AsrocType(w.Key) || w.Category == AmmoCategory.Missile);
        bool guided = torpedo || asroc;
        kind = torpedo ? "torpedo" : asroc ? "stand-off" : "RBU/DC";
        double reach = asroc ? 1 + Math.Min(w.RangeNm, 30) / 30.0 : 1;
        return Math.Min(n, 16) * (guided ? 0.5 : 0.12) * reach * Math.Max(0.5, Math.Min(2, w.Power / 40.0));
    }

    // ---------------- aircraft ----------------
    static Result AircraftRaw(AircraftSpec a, LoadoutSpec l)
    {
        var r = new Result();
        string path = UnitPath(a.IniName);
        Ini ini = path != null ? Ini.Load(path) : new Ini();
        foreach (var (key, n) in l.Weapons.Where(e => e.Value > 0))
        {
            WeaponSpec w = W(key);
            if (w.Aaw && w.Missile)
            {
                double v = n * Pk(w, 0.5) * Math.Sqrt(Math.Min(Math.Max(w.RangeNm, 2), 100) / 10.0);
                r.Aaw += v; r.Add("AAW", $"{n}x{key}", v);
            }
            if (w.Missile && w.Asuw && (w.PrimaryAsuw || !w.Aaw))
            {
                double v = w.AntiRadiation ? n * 0.4 : Ssm(w, n);
                r.Asuw += v; r.Add("ASuW", $"{n}x{key}", v);
            }
            else if ((w.Category == AmmoCategory.Bomb || w.Category == AmmoCategory.Rocket) && w.Asuw)
            {
                // (BombHit 0.25 / RocketHit 0.12 x DefendedBombShare 0.6 = 0.15 / 0.07 a round; x2: nothing stops a bomb once released)
                double v = n * Math.Pow(Math.Max(0.2, w.Power / 25.0), 0.75) * (w.Category == AmmoCategory.Bomb ? 0.15 : 0.07) * 2;
                r.Asuw += v; r.Add("ASuW", $"{n}x{key}", v);
            }
            else if (w.Category == AmmoCategory.Torpedo && w.Asuw && w.PrimaryAsuw)
            {
                double v = n * 0.5 * w.Power / 25.0;
                r.Asuw += v; r.Add("ASuW", $"{n}x{key}", v);
            }
        }
        // ASW: sensors (sonobuoys carried, dipping sonar, MAD) x weapons.
        double sense = 0, kill = 0;
        foreach (var (key, n) in l.Weapons.Where(e => e.Value > 0))
        {
            WeaponSpec w = W(key);
            if (w.Category == AmmoCategory.Sonobuoy)
            {
                string sonar = AmmoIni(key).Get("OnBoardSystems", "Sonar");
                double v = Math.Min(n, 40) / 10.0 * SonarValue(sonar, out _) * 0.5;
                sense += v; r.Add("ASW", $"{n}x{key}", v);
            }
            else if (w.Asw && w.Category != AmmoCategory.Gun)
            {
                double v = AswWeapon(w, n, out _);
                kill += v; r.Add("ASW", $"{n}x{key}", v);
            }
        }
        foreach (Sensor s in SensorsOf(ini).Values)
        {
            if (s.Type.Equals("Sonar", StringComparison.OrdinalIgnoreCase))
            {
                double v = SonarValue(s.Name, out string t) * (t.Equals("Dipping", StringComparison.OrdinalIgnoreCase) ? 1 : 0.5);
                sense += v; r.Add("ASW", $"{s.Name} sonar", v);
            }
            else if (s.Type.Equals("MAD", StringComparison.OrdinalIgnoreCase))
            {
                sense += 0.5; r.Add("ASW", "MAD", 0.5);
            }
        }
        r.Asw = kill > 0 ? Math.Sqrt(Math.Max(sense, 0.5) * kill) * 2 : 0;
        return r;
    }

    // The best raw of a type in any of its loadouts, by category.
    static (double Aaw, double Asuw, double Asw) BestAircraft(string type)
    {
        if (!Snap.Aircraft.TryGetValue(type, out AircraftSpec a)) return (0, 0, 0);
        double aaw = 0, asuw = 0, asw = 0;
        foreach (LoadoutSpec l in a.Loadouts)
        {
            Result r = AircraftRaw(a, l);
            aaw = Math.Max(aaw, r.Aaw); asuw = Math.Max(asuw, r.Asuw); asw = Math.Max(asw, r.Asw);
        }
        return (aaw, asuw, asw);
    }

    // ---------------- ships ----------------
    static Result ShipRaw(ShipSpec spec, string loadout, out string notes)
    {
        var r = new Result();
        var sb = new List<string>();
        string path = UnitPath(spec.IniName);
        Ini ini = Ini.Load(path);
        Dictionary<string, int> ammo = spec.AmmoFor(loadout);
        List<Sys> systems = Systems(ini, loadout);
        Dictionary<string, Sensor> sensors = SensorsOf(ini);
        bool sub = Snap.Submarines.Contains(spec.IniName);
        bool helo = spec.AirGroup.Any(g => g.Count > 0);

        // --- AAW ---
        foreach (var (key, n) in ammo.Where(e => e.Value > 0))
        {
            WeaponSpec w = W(key);
            if (!(w.Aaw && w.Missile) || w.AirLaunched) continue;
            var serving = systems.Where(s => s.Type.Equals("Missile", StringComparison.OrdinalIgnoreCase) && s.Ammo.Contains(key)).ToList();
            var fc = serving.SelectMany(s => s.Sensors).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(id => sensors.ContainsKey(id)).Select(id => sensors[id]).Where(x => x.Type.Equals("Radar", StringComparison.OrdinalIgnoreCase)).ToList();
            double illum = 0, dl = 0;
            foreach (Sensor s in fc)
            {
                bool datalink = Sensors.Get(s.Name, "DatalinkGuidance").Equals("True", StringComparison.OrdinalIgnoreCase);
                string t = Sensors.Get(s.Name, "Type");
                if (datalink) dl = Math.Max(dl, Sensors.Num(s.Name, "TargetChannels", 1));
                else if (t.Equals("Targeting", StringComparison.OrdinalIgnoreCase)) illum += Math.Max(1, Sensors.Num(s.Name, "WeaponChannels", 1));
            }
            int guidance = (int)AmmoIni(key).Num("Guidance", "GuidanceType", 0);
            int mid = (int)AmmoIni(key).Num("Guidance", "MidCourseCorrection", 0);
            double launchers = Math.Max(1, serving.Count);
            double ch;
            string chWhy;
            if (mid == 3 && dl > 0) { ch = Math.Min(dl, Math.Max(1, illum) * 3); chWhy = $"datalink {dl:0}/illum {illum:0}"; }
            else if (illum > 0 && guidance != 1 && guidance != 3) { ch = illum; chWhy = $"FC {illum:0}"; }
            else { ch = launchers * (guidance == 1 || guidance == 3 ? 2 : 1); chWhy = $"self-guided x{launchers:0}"; }
            double R = Math.Max(1, w.RangeNm);
            double fires = Math.Min(n, ch * (1 + Math.Min(R, 60) / 10));
            double area = 0.5 + Math.Min(R, 80) / 40;
            // Aegis bonus: a datalink-midcourse SAM guided by SPY-1 x(1 + 1.1), by SYR-1 (or SYS-) x(1 + 0.55).
            double aegis = 0;
            if (mid == 3)
                foreach (Sensor s in fc)
                    if (Sensors.Get(s.Name, "DatalinkGuidance").Equals("True", StringComparison.OrdinalIgnoreCase))
                        aegis = Math.Max(aegis, s.Name.StartsWith("SPY-1", StringComparison.OrdinalIgnoreCase) ? 1
                            : s.Name.StartsWith("SYR-1", StringComparison.OrdinalIgnoreCase) || s.Name.StartsWith("SYS-", StringComparison.OrdinalIgnoreCase) ? 0.5 : 0);
            double v = Pk(w, 0.5) * fires * area * (1 + 1.1 * aegis);
            r.Aaw += v;
            r.Add("AAW", $"{key} {R:0}nm ch{ch:0.#}({chWhy}) n{n}" + (aegis > 0 ? $" aegis x{1 + 1.1 * aegis:0.##}" : ""), v);
            sb.Add($"{key}: ch {ch:0.#} ({chWhy})");
        }
        int ciws = 0;
        foreach (Sys s in systems)
        {
            if (s.Type.Equals("CIWS", StringComparison.OrdinalIgnoreCase))
            {
                // ((0.26, step 7b) The game's default, 0, for an entry without one.)
                double mic = Weapons.Num(s.Name, "MissileInterceptChance", 0);
                if (mic <= 0) continue;
                ciws++;
                double v = mic / 100 * 6;
                r.Aaw += v; r.Add("AAW", $"CIWS {s.Name}", v);
            }
            else if (s.Type.Equals("Gun", StringComparison.OrdinalIgnoreCase))
            {
                string a = s.Ammo.FirstOrDefault(x => W(x).Aaw);
                if (a != null)
                {
                    double rate = Weapons.Num(s.Name, "FireRate", 30);
                    double mic = Weapons.Num(s.Name, "MissileInterceptChance", 0);
                    double v = Math.Max(Pk(W(a), 0.1) * Math.Sqrt(Math.Min(rate, 240) / 60.0) * 1.2, mic > 0 ? mic / 100 * 4 : 0);
                    r.Aaw += v; r.Add("AAW", $"gun {s.Name}", v);
                }
                string g = s.Ammo.FirstOrDefault(x => W(x).Asuw);
                if (g != null && !sub)
                {
                    WeaponSpec gw = W(g);
                    double rate = Weapons.Num(s.Name, "FireRate", 30);
                    double v = Math.Max(0.1, gw.Power / 25.0) * Math.Sqrt(Math.Min(rate, 120) / 20.0) * Math.Min(1, Math.Max(gw.RangeNm, 1) / 10.0) * 0.8;
                    r.Asuw += v; r.Add("ASuW", $"gun {s.Name}", v);
                }
            }
        }
        // ((0.26, auto-resolve step 7b) The jammer that jams an attacking weapon: sensors.ini Type Defensive or Universal, the game's 0.15
        // without a JamChance; chaff by its rounds' SpoofChance (the snapshot's ShipSpec.ChaffSpoof, its chaff launchers' best; 0.4 when it
        // read none) x 2.5.)
        double jam = sensors.Values.Where(s => s.Type.Equals("ECM", StringComparison.OrdinalIgnoreCase)
                                               && (Sensors.Get(s.Name, "Type").Equals("Defensive", StringComparison.OrdinalIgnoreCase)
                                                   || Sensors.Get(s.Name, "Type").Equals("Universal", StringComparison.OrdinalIgnoreCase)))
            .Select(s => Sensors.Num(s.Name, "JamChance", 0.15)).DefaultIfEmpty(0).Max();
        if (jam > 0) { r.Aaw += jam * 5; r.Add("AAW", "ECM", jam * 5); }
        if (systems.Any(s => s.Type.Equals("Chaff", StringComparison.OrdinalIgnoreCase)))
        {
            double v = 2.5 * (spec.ChaffSpoof > 0 ? spec.ChaffSpoof : 0.4);
            r.Aaw += v; r.Add("AAW", $"chaff {spec.ChaffSpoof:0.##}", v);
        }
        double airRadar = sensors.Values.Where(s => s.Type.Equals("Radar", StringComparison.OrdinalIgnoreCase)
                                                    && Sensors.Get(s.Name, "Type").Contains("Search", StringComparison.OrdinalIgnoreCase)
                                                    && Sensors.Get(s.Name, "Role").Contains("Air", StringComparison.OrdinalIgnoreCase))
            .Select(s => Sensors.Num(s.Name, "MaxRange")).DefaultIfEmpty(0).Max();
        if (airRadar > 0 && r.Aaw > 0) { double v = Math.Min(airRadar, 450) / 150; r.Aaw += v; r.Add("AAW", $"air radar {airRadar:0}km", v); }

        // --- ASuW ---
        // A submarine's quietness: 2^((140 - BaseNoise) / 8), 1 for a surface ship (a Los Angeles 124 dB: 4.0; a Victor III 130: 2.4).
        double quiet = sub ? Math.Pow(2, (140 - ini.Num("SensorData", "BaseNoise", 135)) / 8.0) : 1;
        foreach (var (key, n) in ammo.Where(e => e.Value > 0))
        {
            WeaponSpec w = W(key);
            if (w.AirLaunched) continue;
            if (w.Missile && w.Asuw && w.PrimaryAsuw)
            {
                double v = Ssm(w, n) * (helo && w.RangeNm > 40 ? 1.1 : 1) * Math.Pow(quiet, 0.25);
                r.Asuw += v; r.Add("ASuW", $"{n}x{key} {w.RangeNm:0}nm", v);
            }
            else if (w.Missile && w.Asuw && w.Aaw)
            {
                double v = n * Pk(w, 0.5) * Math.Max(0.4, w.Power / 25.0) * Math.Sqrt(Math.Min(w.RangeNm, 30) / 30.0) * 0.15;
                r.Asuw += v; r.Add("ASuW", $"{n}x{key} (SAM)", v);
            }
            else if (w.Category == AmmoCategory.Torpedo && w.Asuw && (w.PrimaryAsuw || sub))
            {
                // (a submarine's torpedoes meet no SAM or CIWS and come unseen: x1.5 and its quietness^0.5; a surface ship's only close in: x0.5)
                double v = Math.Min(n, 24) * 0.5 * Math.Max(0.5, w.Power / 25.0) * (sub ? 1.5 * Math.Sqrt(quiet) : 0.5);
                r.Asuw += v; r.Add("ASuW", $"{n}x{key}", v);
            }
        }

        // --- ASW ---
        var sonars = sensors.Values.Where(s => s.Type.Equals("Sonar", StringComparison.OrdinalIgnoreCase))
            .Select(s => { double v = SonarValue(s.Name, out string t); return (s.Name, T: t, V: v); }).OrderByDescending(x => x.V).ToList();
        double sense = 0;
        var seenTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sonars)
        {
            double v = seenTypes.Add(s.T) ? (seenTypes.Count == 1 ? s.V : s.V * 0.6) : 0;
            if (v <= 0) continue;
            sense += v; r.Add("ASW", $"{s.Name} {s.T}", v);
        }
        double kill = 0;
        foreach (var (key, n) in ammo.Where(e => e.Value > 0))
        {
            WeaponSpec w = W(key);
            if (!w.Asw || w.Category == AmmoCategory.Gun || w.AirLaunched) continue;
            double v = AswWeapon(w, n, out string kind);
            kill += v; r.Add("ASW", $"{n}x{key} ({kind})", v);
        }
        if (sub)
        {
            double noise = ini.Num("SensorData", "BaseNoise", 135);
            r.Add("ASW", $"quiet {noise:0}dB x{quiet:0.0#}", quiet);
            sb.Add($"BaseNoise {noise:0}");
        }
        r.Asw = kill > 0 ? Math.Sqrt(Math.Max(sense, 0.5) * kill) * 2 * Math.Sqrt(quiet) : 0;

        // --- air group (as WeaponExchange flies it: AirWingShare of each type, at least one) ---
        foreach (var (type, count) in spec.AirGroup.Where(g => g.Count > 0))
        {
            int aloft = Math.Max(1, (int)Math.Ceiling(count * 0.25));
            var (aaw, asuw, asw) = BestAircraft(type);
            r.WingAaw += aloft * aaw; r.WingAsuw += aloft * asuw; r.WingAsw += aloft * asw;
            if (aaw > 0) r.Add("AAW", $"{aloft}x{type} aloft", aloft * aaw);
            if (asuw > 0) r.Add("ASuW", $"{aloft}x{type} aloft", aloft * asuw);
            if (asw > 0) r.Add("ASW", $"{aloft}x{type} aloft", aloft * asw);
        }
        notes = string.Join(", ", sb);
        return r;
    }

    // ---------------- scale ----------------
    // Absolute 0-9: 9 x sqrt(raw / ref), ref the best of the whole period (both snapshot years); 1 at least for anything above 0.
    // Logarithmic: each doubling of raw strength adds about the same; k = reference / 40 (a unit with 1/40 of the best rates about 2).
    static int Scale(double raw, double reference, double spread = 40)
    {
        if (raw <= 0.05) return 0;
        double k = reference / spread;
        return Math.Max(1, Math.Min(9, (int)Math.Round(9 * Math.Log(1 + raw / k) / Math.Log(1 + reference / k))));
    }

    static (int, int, int) GameAircraft(AircraftSpec aircraft, string loadout)
    {
        bool Has(string role) => aircraft.Roles.Any(r => r.Equals(role, StringComparison.OrdinalIgnoreCase));
        LoadoutSpec spec = aircraft.Loadouts.FirstOrDefault(l => string.Equals(l.Name, loadout, StringComparison.OrdinalIgnoreCase));
        if (spec != null && spec.Weapons.Values.Sum() <= 0) return (0, 0, 0);
        switch (AirRoles.Of(loadout))
        {
            case AirRole.AirSuperiority: return (6, 0, 0);
            case AirRole.AntiShip: return (0, Has("HeavyBomber") ? 8 : 7, 0);
            case AirRole.Strike: case AirRole.Sead: return (0, 4, 0);
            case AirRole.Asw: return (0, 0, 6);
            case AirRole.Other: case AirRole.Recon:
                return (Has("Fighter") ? 5 : 0, Has("Bomber") || Has("HeavyBomber") ? 5 : 0, Has("ASW") || Has("MPA") ? 5 : 0);
            default: return (0, 0, 0);
        }
    }

    sealed class Row
    {
        public string Kind, Unit, Name, Loadout, Campaigns, Notes;
        public int Year, LoadoutYear;
        public Result R;
        public double Aaw, Asuw, Asw; // raw incl. wing
        public int OA, OS, OW, GA, GS, GW;
        public int HA, HS, HW; // hull-only scaled (ships)
    }

    static void Main()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = Inv;
        Out = Path.Combine(Repo, "docs", "ratings");
        var rows = new List<Row>();
        var campaignUnits = new Dictionary<int, Dictionary<string, SortedSet<string>>>();
        foreach (string dir in Directory.GetDirectories(Path.Combine(Repo, "mod", "dynamic_campaigns")).OrderBy(d => d))
        {
            string file = Path.Combine(dir, "campaign.json");
            string text = File.ReadAllText(file);
            var m = Regex.Match(text, "\"start\"\\s*:\\s*\"(\\d{4})");
            if (!m.Success) continue;
            int year = int.Parse(m.Groups[1].Value) <= 1975 ? 1972 : 1985;
            if (!campaignUnits.TryGetValue(year, out var map)) campaignUnits[year] = map = new Dictionary<string, SortedSet<string>>();
            foreach (Match s in Regex.Matches(text, "\"([A-Za-z0-9_\\-\\.]+)\""))
            {
                string id = s.Groups[1].Value;
                if (!map.TryGetValue(id, out var set)) map[id] = set = new SortedSet<string>();
                set.Add(Path.GetFileName(dir));
            }
        }

        foreach (int year in campaignUnits.Keys.OrderBy(y => y))
        {
            Year = year;
            Snap = UnitSnapshot.Read(File.ReadAllText(Path.Combine(Repo, "tests", "Core.Tests", "fixtures", UnitSnapshot.FileName(year))));
            var named = campaignUnits[year];
            var ships = Snap.Ships.Keys.Where(named.ContainsKey).Where(k => UnitPath(k)?.Contains("vessels") == true && !k.StartsWith("civ_")).ToList();
            var aircraft = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (string k in Snap.Aircraft.Keys.Where(named.ContainsKey)) aircraft[k] = string.Join("+", named[k]);
            foreach (string s in ships)
                foreach (var g in Snap.Ships[s].AirGroup.Concat(Snap.Ships[s].HullAirGroups.Values.SelectMany(v => v)))
                    if (Snap.Aircraft.ContainsKey(g.Aircraft) && !aircraft.ContainsKey(g.Aircraft)) aircraft[g.Aircraft] = "air group of " + s;
            foreach (string s in ships)
            {
                ShipSpec spec = Snap.Ships[s];
                var loadouts = spec.Loadouts.Count > 0 ? spec.Loadouts.Select(l => (l.Name, l.Year)).ToList() : new List<(string, int)> { (spec.DefaultLoadout ?? "Default", 0) };
                foreach (var (name, ly) in loadouts)
                {
                    Result r = ShipRaw(spec, name, out string notes);
                    rows.Add(new Row
                    {
                        Kind = Snap.Submarines.Contains(s) ? "Sub" : "Ship", Unit = s, Name = Snap.Names.TryGetValue(s, out string dn) ? dn : s, Loadout = name, LoadoutYear = ly,
                        Year = year, Campaigns = string.Join("+", named[s]), R = r, Notes = notes + (name == spec.DefaultLoadout ? "" : $" (not default in {year})"),
                        Aaw = r.Aaw + r.WingAaw, Asuw = r.Asuw + r.WingAsuw, Asw = r.Asw + r.WingAsw, GA = spec.GameAaw, GS = spec.GameAsuw, GW = spec.GameAsw,
                    });
                }
            }
            foreach (var (a, from) in aircraft)
            {
                AircraftSpec spec = Snap.Aircraft[a];
                foreach (LoadoutSpec l in spec.Loadouts)
                {
                    if (l.Weapons.Values.Sum() <= 0 && AirRoles.Of(l.Name) != AirRole.Recon) continue;
                    Result r = AircraftRaw(spec, l);
                    var (ga, gs, gw) = GameAircraft(spec, l.Name);
                    rows.Add(new Row
                    {
                        Kind = spec.Helicopter ? "Helo" : "Air", Unit = a, Name = spec.DisplayName ?? a, Loadout = l.Name, Year = year, Campaigns = from, R = r, Notes = "",
                        Aaw = r.Aaw, Asuw = r.Asuw, Asw = r.Asw, GA = ga, GS = gs, GW = gw,
                    });
                }
            }
        }

        // References: the best of the whole period, ships (incl. air group) and aircraft separately.
        bool IsShip(Row x) => x.Kind == "Ship" || x.Kind == "Sub";
        double Ref(Func<Row, double> f, bool ships) => rows.Where(x => IsShip(x) == ships).Max(f);
        // (Frozen, as the mod has them, Core/Data/Ratings: the bests of the approved table before the Aegis bonus. An Aegis Late fit now
        // goes past the ships' AAW reference and rates 9, the ceiling.)
        double sA = 210.81880870907617, sS = 221.9028650055475, sW = 53.51396492642205;
        double aA = 15.4281344868228, aS = 30.991621169488464, aW = 4.404432758321447;
        Console.WriteLine($"(the bests now: ships AAW {Ref(x => x.Aaw, true):0.0} ASuW {Ref(x => x.Asuw, true):0.0} ASW {Ref(x => x.Asw, true):0.0})");
        foreach (Row x in rows)
        {
            bool sh = IsShip(x);
            x.OA = Scale(x.Aaw, sh ? sA : aA, sh ? 40 : 10); x.OS = Scale(x.Asuw, sh ? sS : aS, sh ? 40 : 10); x.OW = Scale(x.Asw, sh ? sW : aW, sh ? 40 : 10);
            if (sh) { x.HA = Scale(x.R.Aaw, sA); x.HS = Scale(x.R.Asuw, sS); x.HW = Scale(x.R.Asw, sW); }
        }
        Console.WriteLine($"refs ships AAW {sA:0.0} ASuW {sS:0.0} ASW {sW:0.0}; aircraft AAW {aA:0.0} ASuW {aS:0.0} ASW {aW:0.0}");
        foreach (var (cat, f, sh) in new (string, Func<Row, double>, bool)[] { ("ship AAW", x => x.Aaw, true), ("ship ASuW", x => x.Asuw, true), ("ship ASW", x => x.Asw, true),
                                                                                  ("air AAW", x => x.Aaw, false), ("air ASuW", x => x.Asuw, false), ("air ASW", x => x.Asw, false) })
        {
            var best = rows.Where(x => IsShip(x) == sh).OrderByDescending(f).First();
            Console.WriteLine($"best {cat}: {best.Unit} {best.Loadout} {best.Year} raw {f(best):0.0}");
        }

        string Csv(string s) => s == null ? "" : s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var csv = new StringBuilder();
        csv.AppendLine("kind,unit,name,year,campaigns,loadout,loadout_year,our_aaw,our_asuw,our_asw,game_aaw,game_asuw,game_asw,d_aaw,d_asuw,d_asw,hull_aaw,hull_asuw,hull_asw,raw_aaw,raw_asuw,raw_asw,aaw_why,asuw_why,asw_why,notes");
        foreach (Row x in rows.OrderBy(x => x.Kind == "Ship" ? 0 : x.Kind == "Sub" ? 1 : x.Kind == "Air" ? 2 : 3).ThenBy(x => x.Unit).ThenBy(x => x.Year).ThenBy(x => x.Loadout))
            csv.AppendLine(string.Join(",", x.Kind, x.Unit, Csv(x.Name), x.Year, x.Campaigns, Csv(x.Loadout), x.LoadoutYear, x.OA, x.OS, x.OW, x.GA, x.GS, x.GW,
                x.OA - x.GA, x.OS - x.GS, x.OW - x.GW, IsShip(x) ? x.HA.ToString() : "", IsShip(x) ? x.HS.ToString() : "", IsShip(x) ? x.HW.ToString() : "",
                x.Aaw.ToString("0.0", Inv), x.Asuw.ToString("0.0", Inv), x.Asw.ToString("0.0", Inv), Csv(x.R.Why("AAW")), Csv(x.R.Why("ASuW")), Csv(x.R.Why("ASW")), Csv(x.Notes)));
        File.WriteAllText(Path.Combine(Out, "ratings-table.csv"), csv.ToString());

        var md = new StringBuilder();
        md.AppendLine("# Proposed ratings: full table");
        md.AppendLine();
        md.AppendLine("**Aegis bonus:** a SAM with datalink midcourse guided by SPY-1 (Aegis) counts x2.1 (AegisFactor 1.1), by SYR-1 x1.55; the references stay frozen. Changed: Ticonderoga and Alaska Default AAW 7 -> 9; Belknap, Leahy, Long Beach (1983), Coontz Late 7 -> 8.");
        md.AppendLine();
        md.AppendLine($"Generated by tools/Ratings (dotnet run --project tools/Ratings) from tests/Core.Tests/fixtures/game_units_1972.json and _1985.json plus the game's ini files. Ours / game's, difference in brackets when 3 or more. Ships include their air group aloft (hull-only in the CSV). References (raw = 9): ships AAW {sA:0.0}, ASuW {sS:0.0}, ASW {sW:0.0}; aircraft AAW {aA:0.0}, ASuW {aS:0.0}, ASW {aW:0.0}.");
        string D(int o, int g) => Math.Abs(o - g) >= 3 ? $"**{o}** / {g} ({o - g:+0;-0})" : $"{o} / {g}";
        foreach (var (title, kinds) in new[] { ("Surface ships", new[] { "Ship" }), ("Submarines", new[] { "Sub" }), ("Aircraft", new[] { "Air" }), ("Helicopters", new[] { "Helo" }) })
        {
            md.AppendLine();
            md.AppendLine($"## {title}");
            md.AppendLine();
            md.AppendLine("| Unit | Year | Loadout | AAW | ASuW | ASW | Top factors (raw) |");
            md.AppendLine("|---|---|---|---|---|---|---|");
            foreach (Row x in rows.Where(x => kinds.Contains(x.Kind)).OrderBy(x => x.Unit).ThenBy(x => x.Year).ThenBy(x => x.Loadout))
            {
                string why = string.Join(" / ", new[] { ("AAW", x.R.Why("AAW")), ("ASuW", x.R.Why("ASuW")), ("ASW", x.R.Why("ASW")) }.Where(p => p.Item2.Length > 0)
                    .Select(p => $"{p.Item1}: {p.Item2}"));
                md.AppendLine($"| {x.Name} `{x.Unit}` | {x.Year} | {x.Loadout}{(x.LoadoutYear > 0 ? $" ({x.LoadoutYear})" : "")} | {D(x.OA, x.GA)} | {D(x.OS, x.GS)} | {D(x.OW, x.GW)} | {why.Replace("|", "/")} |");
            }
        }
        File.WriteAllText(Path.Combine(Out, "ratings-table.md"), md.ToString());

        // Surprises: 3+ apart, default loadouts.
        var sur = new StringBuilder();
        foreach (Row x in rows.Where(x => Math.Abs(x.OA - x.GA) >= 3 || Math.Abs(x.OS - x.GS) >= 3 || Math.Abs(x.OW - x.GW) >= 3).OrderBy(x => x.Kind).ThenBy(x => x.Unit))
            sur.AppendLine($"{x.Kind}\t{x.Unit}\t{x.Year}\t{x.Loadout}\tAAW {x.OA}/{x.GA}\tASuW {x.OS}/{x.GS}\tASW {x.OW}/{x.GW}\t| {x.R.Why("AAW")} | {x.R.Why("ASuW")} | {x.R.Why("ASW")} | {x.Notes}");
        File.WriteAllText(Path.Combine(Out, "surprises.txt"), sur.ToString());
        Console.WriteLine($"{rows.Count} rows; {sur.ToString().Split('\n').Length - 1} with a difference of 3+");
    }
}
