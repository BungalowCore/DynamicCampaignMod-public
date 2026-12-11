using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DynamicCampaignMod.Core.Data
{
    // (0.26, own ratings) What the mod's own AAW / ASuW / ASW ratings are computed from, as the game adapter reads it from the game's
    // files (Game/Units/RatingFactsReader: the unit ini's [SensorSystemN] and [WeaponSystemN], systems/sensors.ini, systems/weapons.ini;
    // tools/UnitSnapshot writes the same into the tests' snapshot). Raw facts, not figures made from them: the formula is Ratings', here
    // in Core, where it is tested against the approved table (docs/ratings/ratings-table.csv, RatingsTests). A value the file doesn't give
    // is null: each use has its own default, as the approved generator had (a CIWS's MissileInterceptChance 20, a gun's 0).

    // One of a unit's [SensorSystemN] (only its radars, sonars, ECM and MAD: what a rating reads), with its system's sensors.ini entry.
    internal sealed class SensorFact
    {
        // The unit's section ("SensorSystem6", what a weapon system's AssociatedSensors names), its Type there (Radar, Sonar, ECM, MAD)
        // and its SystemName (the sensors.ini section).
        public string Slot, Kind, Name;
        // sensors.ini: Type (Search, DirectedSearch, Targeting; Hull, Towed, VDS, Dipping for a sonar), Role (Air, AirAndSurface ...),
        // MaxRange (km), ActiveRange and PassiveRange (km), SignalProcessing, MaxConvergenceZones, JamChance, TargetChannels,
        // WeaponChannels; DatalinkGuidance=True (Aegis SPY-1, SYR-1: guides missiles with midcourse updates).
        public string Type = "", Role = "";
        public double? MaxRangeKm, ActiveKm, PassiveKm, SignalProcessing, ConvergenceZones, JamChance, TargetChannels, WeaponChannels;
        public bool Datalink;
        // ((0.26, auto-resolve step 7b: escort jamming as the game does it) For the game's burn-through (ECM.JamUnit): a
        // radar's or a jammer's PeakPower (kW) and Gain (dB), a radar's Frequency band and JamResistance (the game's 0 when none), a jammer's
        // Frequencies (the bands it jams) and JamEffectiveness (the game's 1 when none).)
        public double? PeakPowerKw, GainDb, JamResistance, JamEffectiveness;
        public string Frequency = "", Frequencies = "";
        // ((Rework O1: the campaign map's real sensors, Intel/SensorSuite) A radar's MinAltitude and MaxAltitude (m, the game's
        // RadarRecord 0 and 30,480 when none), its SubClutterVisibility (dB; none: no MTI) and LookDownMultiplier (an airborne radar's range
        // against a target on the sea's background; 1 when none); a visual sensor's VIDRangeMultiplier and MaxRangeMultiplier (the target's
        // VisualIdentificationRange times them: how far it identifies and sees; 1 when none, the second at least the first, as the game's
        // SensorSystemVisual) and LookDownMultiplier. Only in SightFacts' lists: what the ratings read (Sensors) leaves them null.)
        public double? MinAltitudeM, MaxAltitudeM, SubClutterDb, LookDown, VidMultiplier, RangeMultiplier;
        // ((Rework O2: ESM on the player's side reads each unit's game ESM) An ESM's AngularResolution (degrees: the game's
        // whole bearing bucket, ESM.cs matching a reading within half of it each side) and OverHorizonMultiplier (an OTH-capable one's, 1.5-6;
        // null: none); its Type (RWR, Targeting or none), Gain and Frequencies (the bands it hears, or All) in the fields above. Only in
        // SightFacts.Esm.)
        public double? AngularResolutionDeg, OverHorizon;
    }

    // One of a ship's [WeaponSystemN] in a loadout (the game's loader's section for it, WeaponLoad.Section), only those a rating reads:
    // missile launchers, CIWS, guns and chaff launchers.
    internal sealed class SystemFact
    {
        // Its Type (Missile, CIWS, Gun, Chaff) and SystemName (the weapons.ini section).
        public string Type, Name;
        // The ammunition it fires (its magazine's Ammunition<i> and its own Ammunition, date-based ones named for the year) and the
        // sensors guiding it (AssociatedSensors: SensorFact.Slot).
        public List<string> Ammo = new List<string>();
        public List<string> Sensors = new List<string>();
        // weapons.ini: MissileInterceptChance (%), FireRate (rounds a minute); ((0.26, auto-resolve step 7b) AircraftInterceptChance (%), the
        // MissileInterceptChance when it gives none, as the game's WeaponSystemRecord).
        public double? MissileIntercept, FireRate, AircraftIntercept;
    }

    // A ship class's facts: its sensors, its weapon systems by loadout (every loadout of ShipSpec.Loadouts and its DefaultLoadout), and
    // its [SensorData] BaseNoise (dB at 1 m: a submarine's quietness).
    internal sealed class RatingFacts
    {
        public List<SensorFact> Sensors = new List<SensorFact>();
        public Dictionary<string, List<SystemFact>> Systems = new Dictionary<string, List<SystemFact>>();
        public double? BaseNoise;
        // (0.26, auto-resolve step 6) Its launchers by loadout (as Systems): what the auto-resolve's fire rates come from
        // (Sim/WeaponExchange.Launch). Empty in a snapshot made before step 6.
        public Dictionary<string, List<LauncherFact>> Launchers = new Dictionary<string, List<LauncherFact>>();
    }

    // (0.26, auto-resolve step 6: fire rates from the game's launcher data, launchers x their reload/fire rate from the game
    // files) One of a ship's or a unit ashore's [WeaponSystemN] that launches (Type Missile, Torpedo, RBU, MLRS: not guns, CIWS, chaff,
    // noisemakers), as the game's loader reads it (ObjectBaseLoader.initWeaponParameters, WeaponSystemRecord):
    // - Containers: the unit section's NumberOfContainers (1 when none; a Kirov's SS-N-19 20, a Ticonderoga's Mk 26 1 each);
    // - Rails: weapons.ini's NumberOfAttachments for its SystemName (rounds on each container ready to fire; the game's 1 when none);
    // - Reloads: it has an AssociatedMagazine (the game's LoadWhenNeeded); without one (Ammunition= only: Harpoon canisters, SS-N-19 cells)
    //   it is NotReloadable, its rails all it fires;
    // - ReloadS: the unit section's ReloadTime, else weapons.ini's, else the game's default 10 s (WeaponSystemRecord.ReloadTime);
    // - FireRate: the unit section's or weapons.ini's FireRate (rounds a minute), else the game's default 60 (WeaponSystemRecord.FireRate).
    //   (The game's defaults are kept for the launchers whose entry gives neither: SS-N-12, SS-N-19, SS-N-19_Sub,
    //   SS-N-22, SS-N-9_Ship and the tubes 4x533mm_UK, ChTA-53, DTA-53, OTA-40, OTA-53, PTA-40, PTA-53, TTA-53.)
    // - Salvo: weapons.ini's SalvoFireAmount (an RBU-6000's pattern of 12 rockets a launch), 1 when none;
    // - Defaulted: neither a ReloadTime nor a FireRate given anywhere (the game's defaults stood in).
    internal sealed class LauncherFact
    {
        public string Type, Name;
        public List<string> Ammo = new List<string>();
        public int Containers = 1, Rails = 1, Salvo = 1;
        public bool Reloads, Defaulted;
        public double ReloadS = 10, FireRate = 60;
    }

    internal enum RatingPartKind
    {
        Aaw,
        Asuw,
        // ASW is a product: the sensors that find a submarine (static) and the weapons that kill it (each with its ammunition).
        AswSense,
        AswKill,
    }

    // (0.26, own ratings) One term of a unit's rating: what it is for, its raw strength (rough "kills per engagement"), the ammunition it
    // stands on (null: none, it always counts) and a few words for a message ("usn_rim-66b 25nm ch2").
    internal sealed class RatingPart
    {
        public RatingPartKind Kind;
        public string Ammo;
        public double Raw;
        public string What;
        // The air-search radar's AAW term: counts while any other AAW term does.
        public bool Radar;
    }

    // (0.26, own ratings) The mod's own anti-air, anti-surface
    // and anti-submarine ratings, 0-9 on one absolute scale for the whole period, per ship class and loadout and per aircraft loadout,
    // computed from the game's files (RatingFacts, WeaponSpec, AircraftSpec) by the approved formula:
    // - AAW: SAMs by Pk x fires x area, fires from their fire-control channels and reach (datalink midcourse: time-shared illumination),
    //   capped by the magazine; CIWS (MissileInterceptChance x 6), AA guns, ECM (JamChance x 5), chaff (+1), the air-search radar (up to
    //   +3, while any other AAW term counts); a ship's air group aloft (WingShare of each type, at least one) at its best AAW loadout.
    // - ASuW: anti-ship missiles by rounds, Pk, warhead, speed and reach; a SAM's anti-ship mode at 0.15; guns; torpedoes (a submarine's
    //   at 1.5 x its quietness^0.5, a surface ship's at 0.5); the air group's best ASuW loadout.
    // - ASW: 2 x sqrt(sensors x weapons) (no sonar or no weapon: next to nothing), a submarine's x sqrt(quietness), quietness
    //   2^((140 - BaseNoise)/8); the air group's helicopters and S-3s at their best ASW loadout.
    // - aircraft by loadout: air-to-air missiles; anti-ship missiles, bombs, rockets, anti-radiation missiles, torpedoes; sonobuoys,
    //   dipping sonar and MAD with torpedoes and depth charges.
    // The raw sum goes on the scale (Scale): 9 x ln(1 + raw/k) / ln(1 + ref/k), ref the best raw of the period (frozen here, so adding
    // units later moves no one), k = ref/40 for ships and ref/10 for aircraft (their own scale: one aircraft is not one ship); at least 1
    // for anything above 0.05, at most 9.
    // The ammunition rule: a term counts whole while the unit has one round of its ammunition left (`has`), and
    // drops once it has none; terms without a stock (ECM, chaff, sonar) stay; battle damage changes nothing.
    // A spec not read from the game's files (Facts null: a test's hand-written catalogue) keeps its hand-set HandAaw/HandAsuw/HandAsw.
    // (0.26, auto-resolve step 7b, rule 5: "the ratings use them too") The countermeasures as the auto-resolve fights them (Countermeasures):
    // the ECM term the best jammer that jams an attacking weapon (Defensive or Universal; the game's 0.15 for one whose file gives none, not
    // 0.2; an Offensive one no longer), the chaff term by its rounds' SpoofChance (ChaffWeight x it: the common 0.4 round the approved +1),
    // the CIWS's own MissileInterceptChance as before (its game default 0 for one that gives none, not 20); and on the attack side an
    // anti-ship missile's penetration (Countermeasures.Penetration: its ECCM, evasiveness, defence bonus and height against a reference
    // defence, the Harpoon A's 1).
    internal static class Ratings
    {
        // The best raw of the whole period (1972 and 1985 together; the generator of the approved table): ships with their air groups
        // and submarines on one scale (America 1985 with its F-14s aloft, Oscar I, Los Angeles Late), aircraft on another (F-14A
        // AirToAirIntercept, Tu-22M2 AntiShipHeavy, P-3C ASW).
        public const double ShipAawRef = 210.81880870907617, ShipAsuwRef = 221.9028650055475, ShipAswRef = 53.51396492642205;
        public const double AirAawRef = 15.4281344868228, AirAsuwRef = 30.991621169488464, AirAswRef = 4.404432758321447;
        public const double ShipSpread = 40, AirSpread = 10;
        // The share of a ship's air group aloft in a fight, at least one of each type (WeaponExchange.AirWingShare: as the auto-resolve
        // flies it).
        public const double WingShare = 0.25;
        // (0.26, own ratings) A ship's escort role is its best category when that is RoleLeast or more (1972's escorts have
        // roles); StrongLeast or more marks a strong one (CommanderGroups.StrongEscort).
        public const int RoleLeast = 3, StrongLeast = 5;

        // A raw strength on the 0-9 scale.
        public static int Scale(double raw, double reference, double spread)
        {
            if (raw <= 0.05)
                return 0;
            double k = reference / spread;
            return Math.Max(1, Math.Min(9, (int)Math.Round(9 * Math.Log(1 + raw / k) / Math.Log(1 + reference / k))));
        }

        public static (int Aaw, int Asuw, int Asw) ShipScale((double Aaw, double Asuw, double Asw) raw) =>
            (Scale(raw.Aaw, ShipAawRef, ShipSpread), Scale(raw.Asuw, ShipAsuwRef, ShipSpread), Scale(raw.Asw, ShipAswRef, ShipSpread));

        public static (int Aaw, int Asuw, int Asw) AirScale((double Aaw, double Asuw, double Asw) raw) =>
            (Scale(raw.Aaw, AirAawRef, AirSpread), Scale(raw.Asuw, AirAsuwRef, AirSpread), Scale(raw.Asw, AirAswRef, AirSpread));

        // --- Ships ------------------------------------------------------------------------------------------------------------

        // A ship's rating in `loadout` (null: its DefaultLoadout), its terms counted while `has` its ammunition (null: full), with the
        // air group `wing` aloft (by type, aboard; null: the hull alone), each type at its best loadout `armable` (null: any).
        // ((Custom weapons, CS-rules R10) `fit`: her fit (null: the standard one of the loadout, rated exactly as before): its full load stands for
        // the loadout's (Sim/Fits.FullLoad), a weapon of it the loadout's facts don't know fired from its pool's launchers (FitFacts).)
        public static (int Aaw, int Asuw, int Asw) Ship(IUnitCatalog catalog, ShipSpec spec, string loadout = null, Func<string, bool> has = null,
                                                         IEnumerable<(string Aircraft, int Count)> wing = null, Func<LoadoutSpec, bool> armable = null, ShipFit fit = null)
        {
            if (Merchant(spec))
                return (0, 0, 0);
            var air = wing == null ? (0.0, 0.0, 0.0) : WingRaw(catalog, wing, armable);
            var hull = spec.Facts == null ? HandRaw(catalog, spec, loadout, has, fit) : HullRaw(catalog, spec, loadout, has, fit);
            return ShipScale((hull.Aaw + air.Item1, hull.Asuw + air.Item2, hull.Asw + air.Item3));
        }

        // A hand-rated spec's raw strength (a test's catalogue: no Facts): the raw its HandAaw/HandAsuw/HandAsw stand for on the ships'
        // scale (Unscale), each counted, by the ammunition rule at the grain it has, while it has a round of any weapon of that kind
        // aboard (a kind its full load has no weapon of always). ((Custom weapons, CS-rules R10) With a fit: a kind the loadout's standard load
        // has and her fit leaves out counts for nothing, a kind she carries while she has a round of it; its HandAaw, HandAsuw and HandAsw stay
        // the class's. No fit: as before.)
        private static (double Aaw, double Asuw, double Asw) HandRaw(IUnitCatalog catalog, ShipSpec spec, string loadout, Func<string, bool> has, ShipFit fit = null)
        {
            List<(string Key, WeaponSpec Weapon)> load = spec.AmmoFor(loadout).Where(e => e.Value > 0).Select(e => (e.Key, catalog.Weapon(e.Key))).ToList();
            List<(string Key, WeaponSpec Weapon)> carried = fit == null ? load
                : Sim.Fits.FullLoad(spec, loadout, fit).Where(e => e.Value > 0).Select(e => (e.Key, catalog.Weapon(e.Key))).ToList();
            bool Counts(Func<WeaponSpec, bool> kind) => !load.Any(w => kind(w.Weapon)) || carried.Any(w => kind(w.Weapon) && (has == null || has(w.Key)));
            return (Counts(w => w.Aaw) ? Unscale(spec.HandAaw, ShipAawRef, ShipSpread) : 0,
                    Counts(w => w.Asuw) ? Unscale(spec.HandAsuw, ShipAsuwRef, ShipSpread) : 0,
                    Counts(w => w.Asw) ? Unscale(spec.HandAsw, ShipAswRef, ShipSpread) : 0);
        }

        // The raw a rating stands for on a scale (Scale's inverse; 0 for 0).
        public static double Unscale(int rating, double reference, double spread)
        {
            if (rating <= 0)
                return 0;
            double k = reference / spread;
            return k * (Math.Exp(rating * Math.Log(1 + reference / k) / 9) - 1);
        }

        // The game's civilian units (merchants, liners: civ_) rate nothing (the approved table leaves them out).
        public static bool Merchant(ShipSpec spec) => spec.IniName != null && spec.IniName.StartsWith("civ_", StringComparison.Ordinal);

        // A hull's raw strength in each category (its air group not counted), its terms counted while `has` their ammunition.
        public static (double Aaw, double Asuw, double Asw) HullRaw(IUnitCatalog catalog, ShipSpec spec, string loadout = null, Func<string, bool> has = null, ShipFit fit = null)
        {
            if (spec.Facts == null || Merchant(spec))
                return (0, 0, 0);
            return Sum(PartsOf(catalog, spec, loadout, fit), has, Quiet(catalog, spec));
        }

        // The sum of `parts` counted (has their ammunition), ASW as 2 sqrt(max(sense, 0.5) x kill) x sqrt(quiet), the radar term while
        // any other AAW term counts.
        public static (double Aaw, double Asuw, double Asw) Sum(IReadOnlyList<RatingPart> parts, Func<string, bool> has, double quiet = 1)
        {
            double aaw = 0, asuw = 0, sense = 0, kill = 0;
            foreach (RatingPart p in parts)
            {
                if (p.Radar || p.Ammo != null && has != null && !has(p.Ammo))
                    continue;
                switch (p.Kind)
                {
                    case RatingPartKind.Aaw: aaw += p.Raw; break;
                    case RatingPartKind.Asuw: asuw += p.Raw; break;
                    case RatingPartKind.AswSense: sense += p.Raw; break;
                    default: kill += p.Raw; break;
                }
            }
            // (As the approved generator: the radar after every other AAW term, while they come to more than 0.)
            foreach (RatingPart p in parts.Where(p => p.Radar))
                if (aaw > 0)
                    aaw += p.Raw;
            double asw = kill > 0 ? Math.Sqrt(Math.Max(sense, 0.5) * kill) * 2 * Math.Sqrt(quiet) : 0;
            return (aaw, asuw, asw);
        }

        // A submarine's quietness, 2^((140 - BaseNoise)/8) (a Los Angeles at 124 dB 4.0, a Victor III at 130 2.4; 135 when the file
        // gives none); 1 for a surface ship.
        public static double Quiet(IUnitCatalog catalog, ShipSpec spec) =>
            catalog.IsSubmarine(spec.IniName) ? Math.Pow(2, (140 - (spec.Facts?.BaseNoise ?? 135)) / 8.0) : 1;

        // (Each class's terms by loadout, made once: a spec is the catalogue's own and never changes once read.)
        private static readonly ConditionalWeakTable<ShipSpec, Dictionary<string, List<RatingPart>>> ShipParts = new ConditionalWeakTable<ShipSpec, Dictionary<string, List<RatingPart>>>();

        // ((Custom weapons, CS-rules R10) A fit's terms, by class and loadout, kept with the fit: a stored fit is never changed in place.)
        private static readonly ConditionalWeakTable<ShipFit, Dictionary<(ShipSpec, string), List<RatingPart>>> FitParts =
            new ConditionalWeakTable<ShipFit, Dictionary<(ShipSpec, string), List<RatingPart>>>();

        // A ship's terms in `loadout` (null: its DefaultLoadout), from its full load in it. ((Custom weapons) With `fit`, from the fit's full load.)
        public static List<RatingPart> PartsOf(IUnitCatalog catalog, ShipSpec spec, string loadout = null, ShipFit fit = null)
        {
            loadout = loadout ?? spec.DefaultLoadout ?? "Default";
            if (fit != null && spec.PoolsFor(loadout).Count > 0)
            {
                Dictionary<(ShipSpec, string), List<RatingPart>> byClass = FitParts.GetValue(fit, _ => new Dictionary<(ShipSpec, string), List<RatingPart>>());
                lock (byClass)
                {
                    if (!byClass.TryGetValue((spec, loadout), out List<RatingPart> own))
                        byClass[(spec, loadout)] = own = MakeParts(catalog, spec, loadout, fit);
                    return own;
                }
            }
            Dictionary<string, List<RatingPart>> byLoadout = ShipParts.GetValue(spec, _ => new Dictionary<string, List<RatingPart>>());
            lock (byLoadout)
            {
                if (!byLoadout.TryGetValue(loadout, out List<RatingPart> parts))
                    byLoadout[loadout] = parts = MakeParts(catalog, spec, loadout, null);
                return parts;
            }
        }

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool Contains(string text, string part) => (text ?? "").IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        // The systems of a loadout (an unknown one: none, as the game's loader has none of it).
        public static List<SystemFact> SystemsOf(ShipSpec spec, string loadout) =>
            spec.Facts != null && spec.Facts.Systems.TryGetValue(loadout ?? spec.DefaultLoadout ?? "Default", out List<SystemFact> systems) ? systems : new List<SystemFact>();

        private static List<RatingPart> MakeParts(IUnitCatalog catalog, ShipSpec spec, string loadout, ShipFit fit)
        {
            var parts = new List<RatingPart>();
            void Add(RatingPartKind kind, string ammo, double raw, string what, bool radar = false)
            {
                parts.Add(new RatingPart { Kind = kind, Ammo = ammo, Raw = raw, What = what, Radar = radar });
            }
            // ((Custom weapons) A fit's full load, its weapons on its pools' systems: FitFacts.)
            Dictionary<string, int> ammo = Sim.Fits.FullLoad(spec, loadout, fit);
            List<SystemFact> systems = FitFacts.Systems(spec, loadout, fit);
            var sensors = new Dictionary<string, SensorFact>(StringComparer.OrdinalIgnoreCase);
            foreach (SensorFact s in spec.Facts.Sensors)
                sensors[s.Slot] = s;
            bool sub = catalog.IsSubmarine(spec.IniName);
            bool helo = spec.AirGroup.Any(g => g.Count > 0);

            // --- AAW ---
            foreach (var entry in ammo.Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                if (!(w.Aaw && w.Missile) || w.AirLaunched)
                    continue;
                double ch = SamChannel(spec, systems, sensors, entry.Key, w);
                double range = Math.Max(1, w.RangeNm);
                double fires = Math.Min(entry.Value, ch * (1 + Math.Min(range, 60) / 10));
                double area = 0.5 + Math.Min(range, 80) / 40;
                // ((0.26, Aegis bonus) A SAM its ship's Aegis guides at AegisFactor more, one its SYR-1 guides at half that.)
                double aegis = AegisShare(systems, sensors, entry.Key, w);
                Add(RatingPartKind.Aaw, entry.Key, Pk(w, 0.5) * fires * area * (1 + AegisFactor * aegis),
                    $"{entry.Key} {range:0}nm ch{ch:0.#} n{entry.Value}" + (aegis > 0 ? $" aegis x{1 + AegisFactor * aegis:0.##}" : ""));
            }
            var gunAsuw = new List<RatingPart>();
            foreach (SystemFact s in systems)
            {
                if (Is(s.Type, "CIWS"))
                {
                    // ((0.26, step 7b) The game's default, 0, for a mount whose entry gives none: it engages no missile.)
                    double mic = s.MissileIntercept ?? 0;
                    if (mic <= 0)
                        continue;
                    // (Its own rounds are what it stands on: a CIWS out of them is gone.)
                    Add(RatingPartKind.Aaw, s.Ammo.FirstOrDefault(), mic / 100 * 6, $"CIWS {s.Name}");
                }
                else if (Is(s.Type, "Gun"))
                {
                    string a = s.Ammo.FirstOrDefault(x => catalog.Weapon(x).Aaw);
                    if (a != null)
                    {
                        double rate = s.FireRate ?? 30, mic = s.MissileIntercept ?? 0;
                        Add(RatingPartKind.Aaw, a, Math.Max(Pk(catalog.Weapon(a), 0.1) * Math.Sqrt(Math.Min(rate, 240) / 60.0) * 1.2, mic > 0 ? mic / 100 * 4 : 0), $"gun {s.Name}");
                    }
                    string g = s.Ammo.FirstOrDefault(x => catalog.Weapon(x).Asuw);
                    if (g != null && !sub)
                    {
                        WeaponSpec gw = catalog.Weapon(g);
                        double rate = s.FireRate ?? 30;
                        gunAsuw.Add(new RatingPart
                        {
                            Kind = RatingPartKind.Asuw, Ammo = g, What = $"gun {s.Name}",
                            Raw = Math.Max(0.1, gw.Power / 25.0) * Math.Sqrt(Math.Min(rate, 120) / 20.0) * Math.Min(1, Math.Max(gw.RangeNm, 1) / 10.0) * 0.8,
                        });
                    }
                }
            }
            // ((0.26, step 7b) The jammer the auto-resolve fights with (Countermeasures.DefensiveJam), and chaff by its rounds' spoof chance.)
            double jam = Countermeasures.DefensiveJam(spec.Facts.Sensors);
            if (jam > 0)
                Add(RatingPartKind.Aaw, null, jam * 5, "ECM");
            if (systems.Any(s => Is(s.Type, "Chaff")))
                Add(RatingPartKind.Aaw, null, ChaffWeight * (spec.ChaffSpoof > 0 ? spec.ChaffSpoof : Countermeasures.RefChaff), $"chaff {spec.ChaffSpoof:0.##}");
            double airRadar = spec.Facts.Sensors.Where(s => Is(s.Kind, "Radar") && Contains(s.Type, "Search") && Contains(s.Role, "Air"))
                .Select(s => s.MaxRangeKm ?? 0).DefaultIfEmpty(0).Max();
            if (airRadar > 0)
                Add(RatingPartKind.Aaw, null, Math.Min(airRadar, 450) / 150, $"air radar {airRadar:0}km", radar: true);

            // --- ASuW --- (the guns' first, as the approved generator added them)
            parts.AddRange(gunAsuw);
            double quiet = Quiet(catalog, spec);
            foreach (var entry in ammo.Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                int n = entry.Value;
                if (w.AirLaunched)
                    continue;
                if (w.Missile && w.Asuw && w.PrimaryAsuw)
                    Add(RatingPartKind.Asuw, entry.Key, Ssm(w, n) * (helo && w.RangeNm > 40 ? 1.1 : 1) * Math.Pow(quiet, 0.25), $"{n}x{entry.Key} {w.RangeNm:0}nm");
                else if (w.Missile && w.Asuw && w.Aaw)
                    Add(RatingPartKind.Asuw, entry.Key, n * Pk(w, 0.5) * Math.Max(0.4, w.Power / 25.0) * Math.Sqrt(Math.Min(w.RangeNm, 30) / 30.0) * 0.15, $"{n}x{entry.Key} (SAM)");
                else if (w.Category == AmmoCategory.Torpedo && w.Asuw && (w.PrimaryAsuw || sub))
                    // (A submarine's torpedoes meet no SAM or CIWS and come unseen: x1.5 and its quietness^0.5; a surface ship's only
                    // close in: x0.5.)
                    Add(RatingPartKind.Asuw, entry.Key, Math.Min(n, 24) * 0.5 * Math.Max(0.5, w.Power / 25.0) * (sub ? 1.5 * Math.Sqrt(quiet) : 0.5), $"{n}x{entry.Key}");
            }

            // --- ASW ---
            var sonars = spec.Facts.Sensors.Where(s => Is(s.Kind, "Sonar")).Select(s => (s.Name, s.Type, Value: SonarValue(s))).OrderByDescending(s => s.Value).ToList();
            var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sonars)
            {
                double v = types.Add(s.Type) ? (types.Count == 1 ? s.Value : s.Value * 0.6) : 0;
                if (v > 0)
                    Add(RatingPartKind.AswSense, null, v, $"{s.Name} {s.Type}");
            }
            foreach (var entry in ammo.Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                if (!w.Asw || w.Category == AmmoCategory.Gun || w.AirLaunched)
                    continue;
                Add(RatingPartKind.AswKill, entry.Key, AswWeapon(w, entry.Value), $"{entry.Value}x{entry.Key}");
            }
            return parts;
        }

        // A SAM's fire channels on its ship: the fire-control radars of the launchers that hold it (Targeting radars' WeaponChannels);
        // a missile with datalink midcourse (MidCourseCorrection 3) on a ship with a DatalinkGuidance radar min(its TargetChannels,
        // 3 x illuminators) (time-shared terminal illumination: Ticonderoga 12); an IR or active-radar missile, or a launcher without a
        // radar, its launchers (x2 for IR and ARH).
        // (0.26, Aegis bonus: reaction time and saturation handling) A datalink fire-control radar's quality: SPY-1
        // (Aegis) the full AegisFactor, SYR-1 (the Belknap, Leahy, Coontz, Virginia and Long Beach refits' NTDS integration, and the
        // SYS-1/-2 it replaced in the files) half, any other none. AegisFactor sized so that the 1985 Ticonderoga (Default, RIM-66C) rates
        // AAW 9 (its SM-2 term x2.1: 7 before); the Kirov, without one, stays 8.
        public const double AegisFactor = 1.1;

        public static double AegisOf(SensorFact radar) =>
            radar == null || !radar.Datalink ? 0
            : (radar.Name ?? "").StartsWith("SPY-1", StringComparison.OrdinalIgnoreCase) ? 1
            : (radar.Name ?? "").StartsWith("SYR-1", StringComparison.OrdinalIgnoreCase) || (radar.Name ?? "").StartsWith("SYS-", StringComparison.OrdinalIgnoreCase) ? 0.5 : 0;

        // A SAM's Aegis share on its ship (1 SPY-1, 0.5 SYR-1, 0): a missile with datalink midcourse (MidCourseCorrection 3) from launchers
        // a datalink radar serves, the best of them.
        public static double AegisShare(IReadOnlyList<SystemFact> systems, IReadOnlyDictionary<string, SensorFact> sensors, string key, WeaponSpec w)
        {
            if (w.MidCourse != 3)
                return 0;
            return systems.Where(s => Is(s.Type, "Missile") && s.Ammo.Contains(key)).SelectMany(s => s.Sensors).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(sensors.ContainsKey).Select(id => sensors[id]).Where(x => Is(x.Kind, "Radar")).Select(AegisOf).DefaultIfEmpty(0).Max();
        }

        // Each SAM type's Aegis share in a loadout (WeaponExchange: an Aegis ship's SAMs against missiles); a hand-rated spec none.
        // ((Custom weapons, CS-rules R10) `fit`: her fit's SAMs on its pools' systems (FitFacts); null: as before.)
        public static Dictionary<string, double> AegisBySam(IUnitCatalog catalog, ShipSpec spec, string loadout = null, ShipFit fit = null)
        {
            var shares = new Dictionary<string, double>();
            if (spec.Facts == null || Merchant(spec))
                return shares;
            loadout = loadout ?? spec.DefaultLoadout ?? "Default";
            List<SystemFact> systems = FitFacts.Systems(spec, loadout, fit);
            var sensors = new Dictionary<string, SensorFact>(StringComparer.OrdinalIgnoreCase);
            foreach (SensorFact s in spec.Facts.Sensors)
                sensors[s.Slot] = s;
            foreach (var entry in Sim.Fits.FullLoad(spec, loadout, fit).Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                if (w.Aaw && w.Missile && !w.AirLaunched && AegisShare(systems, sensors, entry.Key, w) is double share && share > 0)
                    shares[entry.Key] = share;
            }
            return shares;
        }

        public static double SamChannel(ShipSpec spec, IReadOnlyList<SystemFact> systems, IReadOnlyDictionary<string, SensorFact> sensors, string key, WeaponSpec w)
        {
            List<SystemFact> serving = systems.Where(s => Is(s.Type, "Missile") && s.Ammo.Contains(key)).ToList();
            List<SensorFact> fc = serving.SelectMany(s => s.Sensors).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(sensors.ContainsKey).Select(id => sensors[id]).Where(x => Is(x.Kind, "Radar")).ToList();
            double illum = 0, datalink = 0;
            foreach (SensorFact s in fc)
            {
                if (s.Datalink)
                    datalink = Math.Max(datalink, s.TargetChannels ?? 1);
                else if (Is(s.Type, "Targeting"))
                    illum += Math.Max(1, s.WeaponChannels ?? 1);
            }
            double launchers = Math.Max(1, serving.Count);
            bool selfGuided = w.GuidanceType == 1 || w.GuidanceType == 3;
            if (w.MidCourse == 3 && datalink > 0)
                return Math.Min(datalink, Math.Max(1, illum) * 3);
            if (illum > 0 && !selfGuided)
                return illum;
            return launchers * (selfGuided ? 2 : 1);
        }

        // (0.26, own ratings: the real fire-control channels from the game data, raw) A ship's SAM fire channels: the sum of
        // SamChannel over the SAM types of its loadout it `has` rounds of (Ticonderoga 12, Kirov 16, Nimitz 24); a hand-rated spec as
        // before 0.26, half its HandAaw rounded up (at least 1) when it carries a SAM. 0 without SAMs.
        // ((Custom weapons, CS-rules R10) `fit`: her fit's SAMs (a hand-rated spec: whether its fit carries one); null: as before.)
        public static double SamChannels(IUnitCatalog catalog, ShipSpec spec, string loadout = null, Func<string, bool> has = null, ShipFit fit = null)
        {
            if (spec.Facts == null && fit != null)
                return Sim.Fits.FullLoad(spec, loadout, fit).Any(e => e.Value > 0 && catalog.Weapon(e.Key) is WeaponSpec w && w.Aaw && w.Missile) ? Math.Max(1, (spec.HandAaw + 1) / 2) : 0;
            if (spec.Facts == null)
                return spec.Ammo.Keys.Any(ammo => catalog.Weapon(ammo) is WeaponSpec w && w.Aaw && w.Missile) ? Math.Max(1, (spec.HandAaw + 1) / 2) : 0;
            return ChannelsBySam(catalog, spec, loadout, fit).Where(c => has == null || has(c.Key)).Sum(c => c.Value);
        }

        // Each SAM type's fire channels in a loadout (a hand-rated spec: none). ((Custom weapons) `fit`: her fit's SAMs, FitFacts.)
        public static Dictionary<string, double> ChannelsBySam(IUnitCatalog catalog, ShipSpec spec, string loadout = null, ShipFit fit = null)
        {
            var channels = new Dictionary<string, double>();
            if (spec.Facts == null || Merchant(spec))
                return channels;
            loadout = loadout ?? spec.DefaultLoadout ?? "Default";
            List<SystemFact> systems = FitFacts.Systems(spec, loadout, fit);
            var sensors = new Dictionary<string, SensorFact>(StringComparer.OrdinalIgnoreCase);
            foreach (SensorFact s in spec.Facts.Sensors)
                sensors[s.Slot] = s;
            foreach (var entry in Sim.Fits.FullLoad(spec, loadout, fit).Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                if (w.Aaw && w.Missile && !w.AirLaunched)
                    channels[entry.Key] = SamChannel(spec, systems, sensors, entry.Key, w);
            }
            return channels;
        }

        // --- Air groups -------------------------------------------------------------------------------------------------------

        // An air group's raw strength aloft: of each type WingShare of those aboard (at least one), each at its best loadout's raw in
        // each category (among those `armable`).
        public static (double Aaw, double Asuw, double Asw) WingRaw(IUnitCatalog catalog, IEnumerable<(string Aircraft, int Count)> wing, Func<LoadoutSpec, bool> armable = null)
        {
            double aaw = 0, asuw = 0, asw = 0;
            foreach (var (type, count) in wing.Where(g => g.Count > 0))
            {
                int aloft = Math.Max(1, (int)Math.Ceiling(count * WingShare));
                var best = BestAircraft(catalog, catalog.Aircraft(type), armable);
                aaw += aloft * best.Aaw;
                asuw += aloft * best.Asuw;
                asw += aloft * best.Asw;
            }
            return (aaw, asuw, asw);
        }

        // An aircraft type's best raw in each category over its loadouts (`armable` ones).
        public static (double Aaw, double Asuw, double Asw) BestAircraft(IUnitCatalog catalog, AircraftSpec aircraft, Func<LoadoutSpec, bool> armable = null)
        {
            double aaw = 0, asuw = 0, asw = 0;
            foreach (LoadoutSpec l in aircraft.Loadouts.Where(l => armable == null || armable(l)))
            {
                var r = AircraftRaw(catalog, aircraft, l);
                aaw = Math.Max(aaw, r.Aaw);
                asuw = Math.Max(asuw, r.Asuw);
                asw = Math.Max(asw, r.Asw);
            }
            return (aaw, asuw, asw);
        }

        // --- Aircraft ---------------------------------------------------------------------------------------------------------

        // An aircraft's rating in a loadout, its weapons counted while `has` them (null: the loadout full).
        public static (int Aaw, int Asuw, int Asw) Aircraft(IUnitCatalog catalog, AircraftSpec aircraft, LoadoutSpec loadout, Func<string, bool> has = null) =>
            loadout == null ? (0, 0, 0) : AirScale(AircraftRaw(catalog, aircraft, loadout, has));

        private static readonly ConditionalWeakTable<LoadoutSpec, List<RatingPart>> AircraftParts = new ConditionalWeakTable<LoadoutSpec, List<RatingPart>>();

        public static (double Aaw, double Asuw, double Asw) AircraftRaw(IUnitCatalog catalog, AircraftSpec aircraft, LoadoutSpec loadout, Func<string, bool> has = null) =>
            Sum(AircraftParts.GetValue(loadout, l => MakeAircraftParts(catalog, aircraft, l)), has);

        private static List<RatingPart> MakeAircraftParts(IUnitCatalog catalog, AircraftSpec aircraft, LoadoutSpec l)
        {
            var parts = new List<RatingPart>();
            void Add(RatingPartKind kind, string ammo, double raw, string what) => parts.Add(new RatingPart { Kind = kind, Ammo = ammo, Raw = raw, What = what });
            foreach (var entry in l.Weapons.Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                int n = entry.Value;
                if (w.Aaw && w.Missile)
                    Add(RatingPartKind.Aaw, entry.Key, n * Pk(w, 0.5) * Math.Sqrt(Math.Min(Math.Max(w.RangeNm, 2), 100) / 10.0), $"{n}x{entry.Key}");
                if (w.Missile && w.Asuw && (w.PrimaryAsuw || !w.Aaw))
                    Add(RatingPartKind.Asuw, entry.Key, w.AntiRadiation ? n * 0.4 : Ssm(w, n), $"{n}x{entry.Key}");
                else if ((w.Category == AmmoCategory.Bomb || w.Category == AmmoCategory.Rocket) && w.Asuw)
                    // (BombHit 0.25 / RocketHit 0.12 x DefendedBombShare 0.6 = 0.15 / 0.07 a round; x2: nothing stops a bomb once released.)
                    Add(RatingPartKind.Asuw, entry.Key, n * Math.Pow(Math.Max(0.2, w.Power / 25.0), 0.75) * (w.Category == AmmoCategory.Bomb ? 0.15 : 0.07) * 2, $"{n}x{entry.Key}");
                else if (w.Category == AmmoCategory.Torpedo && w.Asuw && w.PrimaryAsuw)
                    Add(RatingPartKind.Asuw, entry.Key, n * 0.5 * w.Power / 25.0, $"{n}x{entry.Key}");
            }
            // ASW: sensors (sonobuoys carried, its dipping sonar, MAD) x weapons.
            foreach (var entry in l.Weapons.Where(e => e.Value > 0))
            {
                WeaponSpec w = catalog.Weapon(entry.Key);
                if (w.Category == AmmoCategory.Sonobuoy)
                    Add(RatingPartKind.AswSense, entry.Key, Math.Min(entry.Value, 40) / 10.0 * (w.BuoySonar == null ? 0 : SonarValue(w.BuoySonar)) * 0.5, $"{entry.Value}x{entry.Key}");
                else if (w.Asw && w.Category != AmmoCategory.Gun)
                    Add(RatingPartKind.AswKill, entry.Key, AswWeapon(w, entry.Value), $"{entry.Value}x{entry.Key}");
            }
            foreach (SensorFact s in aircraft.Sensors)
            {
                if (Is(s.Kind, "Sonar"))
                    Add(RatingPartKind.AswSense, null, SonarValue(s) * (Is(s.Type, "Dipping") ? 1 : 0.5), $"{s.Name} sonar");
                else if (Is(s.Kind, "MAD"))
                    Add(RatingPartKind.AswSense, null, 0.5, "MAD");
            }
            return parts;
        }

        // --- Weapons and sensors ----------------------------------------------------------------------------------------------

        // Its KillProbability, else `usual`.
        private static double Pk(WeaponSpec w, double usual) => w.GunKill > 0 ? w.GunKill : usual;

        // Anti-ship missiles: rounds x Pk x warhead (Power/25)^0.75 x fast (1.67 at 1,200 kn or more: the engine's FastMissileFactor 0.6
        // inverted) x reach sqrt(min(range, 300)/30) x ((0.26, auto-resolve step 7b) its penetration: Countermeasures.Penetration, the
        // Harpoon A's 1, the D's 1.9).
        public static double Ssm(WeaponSpec w, int n) =>
            n * Pk(w, 0.8) * Math.Pow(Math.Max(0.4, w.Power / 25.0), 0.75) * (w.SpeedKnots >= 1200 ? 1.67 : 1) * Math.Sqrt(Math.Min(Math.Max(w.RangeNm, 3), 300) / 30.0)
            * Countermeasures.Penetration(w);

        // (0.26, auto-resolve step 7b) The chaff term's weight on its rounds' SpoofChance: the common round (0.4) the approved +1.
        public const double ChaffWeight = 2.5;

        // An anti-submarine weapon's kill value: guided (torpedo, ASROC-type) 0.5 a round, unguided (RBU, depth charges) 0.12; stand-off
        // reach (ASROC 6 nm, SS-N-14 30 nm) up to 2x; at most 16 rounds count; warhead clamp(Power/40, 0.5, 2).
        public static double AswWeapon(WeaponSpec w, int n)
        {
            bool torpedo = w.Category == AmmoCategory.Torpedo;
            bool asroc = !torpedo && (w.Asroc || w.Category == AmmoCategory.Missile);
            double reach = asroc ? 1 + Math.Min(w.RangeNm, 30) / 30.0 : 1;
            return Math.Min(n, 16) * (torpedo || asroc ? 0.5 : 0.12) * reach * Math.Max(0.5, Math.Min(2, w.Power / 40.0));
        }

        // A sonar's detection value: active range (km)/5 + passive range (km)/20, by its processing (SignalProcessing 4 = 1; 2 when the
        // file gives none) and up to 2 convergence zones (+10 % each).
        public static double SonarValue(SensorFact s)
        {
            double sp = s.SignalProcessing ?? 2, cz = s.ConvergenceZones ?? 0;
            return ((s.ActiveKm ?? 0) / 5 + (s.PassiveKm ?? 0) / 20) * Math.Sqrt(Math.Max(1, sp) / 4) * (1 + 0.1 * Math.Min(cz, 2));
        }

        // --- Roles ------------------------------------------------------------------------------------------------------------

        // (0.26, own ratings: a ship's escort role is its best category if that is 3 or more) Whether `category` (0 AAW, 1
        // ASuW, 2 ASW) is a rating's role: its best, RoleLeast or more.
        public static bool RoleIs((int Aaw, int Asuw, int Asw) rating, int category)
        {
            int[] r = { rating.Aaw, rating.Asuw, rating.Asw };
            return r[category] >= RoleLeast && r[category] == r.Max();
        }
    }
}
