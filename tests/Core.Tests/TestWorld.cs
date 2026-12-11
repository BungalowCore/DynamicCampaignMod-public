using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// The test campaign (a frozen East Asia 1985, TestPaths.Fixture) with its real sea routing, loaded once, and a
// fixed unit catalogue.
internal static class TestWorld
{
    private static CampaignDefinition _campaign;
    private static NavGrid _nav;

    // ((Rework F4) The commanders' lists (mod/commanders, mod/portraits) for the frozen campaign, which isn't in the mod's folder.)
    static TestWorld() => CommanderBook.Fallback = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985"))));

    public static CampaignDefinition Campaign => _campaign ??= CampaignDefinition.Load(TestPaths.Fixture);
    public static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Campaign.bounds, TestPaths.Heightmap), Campaign.bounds);

    // A fresh simulation at the campaign start. With `edit`, on a copy of the campaign changed by it first (the
    // shared one must not change under other tests); with `catalog`, on that one (FixedCatalog.AviationCruisers).
    // ((Rework F4, F4a) `commanderTraits` false (the default): commanders drawn without traits from here on
    // (Commanders.DrawTraits, until the next NewSim), so the rules' tests from before F4 see the rules as set, not a drawn personality's take
    // on them; CommanderPeopleTests draw them.)
    // ((1.0.1 package 5, item 20) `evenOdds`: his side's commanders by "1. Count what joins, never below even"; off by default here, these being
    // the older rules' tests (CampaignState.OldCommandOdds), on in every game and in CommanderOddsTests.)
    public static CampaignSim NewSim(System.Action<CampaignDefinition> edit = null, FixedCatalog catalog = null, bool commanderTraits = false, bool evenOdds = false)
    {
        Commanders.DrawTraits = commanderTraits;
        catalog ??= new FixedCatalog();
        CampaignDefinition campaign = Campaign;
        if (edit != null)
        {
            campaign = CampaignDefinition.Load(TestPaths.Fixture);
            edit(campaign);
        }
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), Nav, catalog);
        // ((Rework C3) Calm weather: these are the rules' tests from before the weather mattered on the map (ranges at 60 of 70 nm, speeds,
        // launches), which the fixture's real weather would cut at random (rain over the Sea of Japan on 1 June); the weather's own effects
        // are WeatherEffectsTests', with the weather pinned. Sims built from a campaign directly keep the model's weather.)
        sim.Weather.Sample = (p, utc) => default;
        sim.State.OldCommandOdds = !evenOdds;
        return sim;
    }

    // A contact passed over unfought (0.22: a landing's approach, whose sortied ships would stay out off their
    // port and stop the hold's clock, N12: sent back in, as after a battle with the landing gone).
    public static void Pass(CampaignSim sim)
    {
        if (sim.State.PendingEngagement?.Landing is DynamicCampaignMod.Core.State.Landing landing)
            sim.Invasions.SendBack(landing);
        sim.State.PendingEngagement = null;
    }

    // `span` of campaign time, each contact that stops the clock passed over (Pass): Red Tide's opening makes one in its first hour at 3x, and with
    // it pending nothing after it would run.
    public static void Run(CampaignSim sim, System.TimeSpan span)
    {
        System.DateTime until = sim.State.Now + span;
        for (int i = 0; i < 1000 && sim.State.Now < until; i++)
        {
            Pass(sim);
            sim.Advance(until);
        }
        Pass(sim);
    }

    // Every land unit of a base's place (and of the airfields its port supplies) destroyed lately (Invasions.LandLossHours): the
    // capture's clock may start (the player needs to destroy all land units to start the base capture).
    public static void DestroyDefences(CampaignSim sim, string baseId)
    {
        foreach (BaseDefinition x in sim.Invasions.CapturePlace(sim.State.Definition.Base(baseId)))
        {
            // (The stored ones gone for good, the troops down 48 h.)
            if (sim.State.Defenders.TryGetValue(sim.Invasions.PlaceKey(x), out var stored))
                stored.Clear();
            foreach (string unit in sim.Invasions.DefendersOf(x))
                sim.State.LandUnitsLost.Add(new DynamicCampaignMod.Core.State.LandUnitLoss { BaseId = x.id, UnitIni = unit, Until = sim.State.Now.AddHours(Invasions.LandLossHours) });
        }
    }
}

// (0.26, auto-resolve step 3, D7: an air-to-air missile fires only in the bands it reaches, and the fixture's "aam" reaches 20 nm, the 12
// and 3 nm bands alone) A catalogue as `inner`, its "aam" reaching AamNm 110 (an AIM-54A's): for the tests of air combat's arrivals, going
// home, self-defence and air wings, which fight from the 100 nm band and are about those rules, not about a missile's reach. `inner` must
// give a new WeaponSpec on each call (FixedCatalog and the tests' catalogues over it do).
internal sealed class LongAamCatalog : IUnitCatalog
{
    public const double AamNm = 110;
    private readonly IUnitCatalog _inner;

    public LongAamCatalog(IUnitCatalog inner) => _inner = inner;

    public WeaponSpec Weapon(string ammo)
    {
        WeaponSpec spec = _inner.Weapon(ammo);
        if (ammo == "aam" && spec != null)
            spec.RangeNm = AamNm;
        return spec;
    }

    // ((0.26, auto-resolve step 5) And its aircraft see as far as that missile: the map's reconnaissance profile (MPA role, 200 nm,
    // SensorProfile.ReconAircraft) for the tests about arrivals and going home, as an intercept the campaign vectors onto its target; a
    // fighter's own is the map's 50 nm, AutoResolveStep5Tests.) (Narrowly) Only aircraft with an air-to-air loadout
    // of the "aam" these tests stretch (the fixture's fighters, and its bombers, which fly one too), and on a copy: the inner catalogue's
    // object is left as it is; transports and anything else as the inner catalogue has them.
    public AircraftSpec Aircraft(string unitIni)
    {
        AircraftSpec spec = _inner.Aircraft(unitIni);
        if (spec == null || spec.Roles.Contains("MPA") || !spec.Loadouts.Any(l => l.Weapons.Count > 0 && l.Weapons.Keys.All(w => w == "aam")))
            return spec;
        var copy = (AircraftSpec)typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(spec, null);
        copy.Roles = new List<string>(spec.Roles) { "MPA" };
        return copy;
    }

    public ShipSpec Ship(string unitIni) => _inner.Ship(unitIni);
    public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
    public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
    public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
    public string AmmoName(string ammo) => _inner.AmmoName(ammo);
    public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
}

// Every aircraft (but transports: C-141, Il-62, Il-18, one "Transport" loadout, no weapons, 60 t of fuel, 2,500 nm at
// 430 kn): cruise 540 kn, 1,200 nm clean, one loadout "AirToAir" (15 min ready-up, 120 min
// maintenance, tanks worth +25 %, 4 "aam" and 6 t of fuel per aircraft); bombers (Tu-22M, Tu-16, H-6, Q-5) also "AntiShip"
// (2 "asm", 20 t). Every ship: 20 kn; 40 "sam",
// 8 "ssm", 600 "shell" and 20 "chaff" aboard; 1,000 t of fuel for 5,000 nm (nuclear: "cvn", "cgn", "ssn", "ssbn", "ssgn"
// types). Merchants ("civ_ms_") are unarmed, with variants under US (Default, Variant2, Variant4), Soviet (Variant1) and
// Liberian (Variant3) flags. Named hulls only for the Kitty Hawk class (Constellation listed first) and the Knox class
// (which also has loadouts: Default, Late 1986, LandAttack). Ratings
// (AAW/ASuW/ASW): ships 3/4/3, carriers 5/4/3, submarines 0/6/6; every unit worth 3000 (150 points).
internal sealed class FixedCatalog : IUnitCatalog, ITelegraphSteps
{
    // ((Rework O1) A test's real sensors for some aircraft (ExtraAircraftSight), on the spec made below.)
    public AircraftSpec Aircraft(string unitIni)
    {
        AircraftSpec spec = MakeAircraft(unitIni);
        spec.Sight = ExtraAircraftSight?.Invoke(unitIni);
        EditAircraft?.Invoke(spec);
        return spec;
    }

    // ((1.0.1 loadouts) A test's change to every aircraft spec made (a loadout's year).)
    public System.Action<AircraftSpec> EditAircraft;

    private AircraftSpec MakeAircraft(string unitIni) => unitIni.Contains("kc-10") ? new AircraftSpec
    {
        // (0.22 R5) The KC-10A as the game's file makes it: Role Airliner, one Default loadout, no weapons, 57 t of fuel, 6,000 nm at
        // 0.8 Mach.
        IniName = unitIni,
        DisplayName = "KC-10A",
        CruiseKnots = 460,
        CruiseRangeNm = 6000,
        LoiterKnots = 230,
        LoiterRangeFactor = 0.6,
        Loadouts = new List<LoadoutSpec> { new LoadoutSpec { Name = "Default", ReadyUpMinutes = 30, CoolDownMinutes = 60, RangeFactor = 1, FuelKg = 57000 } },
        Roles = new List<string> { "Airliner" },
        Large = true,
    } : Transport(unitIni) ? new AircraftSpec
    {
        // Transports, as the game's files make them: one loadout, no weapons, a long range.
        IniName = unitIni,
        DisplayName = unitIni,
        CruiseKnots = 430,
        CruiseRangeNm = 2500,
        LoiterKnots = 250,
        LoiterRangeFactor = 0.6,
        Loadouts = new List<LoadoutSpec> { new LoadoutSpec { Name = "Transport", ReadyUpMinutes = 60, CoolDownMinutes = 120, RangeFactor = 1, FuelKg = 60000 } },
        Roles = new List<string>(),
        Large = true,
    } : new AircraftSpec
    {
        IniName = unitIni,
        DisplayName = unitIni,
        CruiseKnots = 540,
        CruiseRangeNm = 1200,
        LoiterKnots = 300,
        LoiterRangeFactor = 0.6,
        Loadouts = new List<LoadoutSpec>
        {
            new LoadoutSpec { Name = "AirToAir", ReadyUpMinutes = 15, CoolDownMinutes = 120, RangeFactor = 1.25, Weapons = { ["aam"] = 4 }, FuelKg = 6000 },
        }.Concat(Bomber(unitIni)
            ? new[] { new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 180, RangeFactor = 1, Weapons = { ["asm"] = 2 }, FuelKg = 20000 } }
            : new LoadoutSpec[0])
        // Patrol aircraft also hunt submarines (torpedoes; only such a loadout meets a submarine group, Battles.AswLoadout).
        .Concat(unitIni.Contains("p-3") || unitIni.Contains("tu-142")
            ? new[] { new LoadoutSpec { Name = "ASW", ReadyUpMinutes = 30, CoolDownMinutes = 180, RangeFactor = 1, Weapons = { ["mk46"] = 8 }, FuelKg = 20000 } }
            : new LoadoutSpec[0])
        // A test's own (ExtraLoadouts), for the units it names.
        .Concat(ExtraLoadouts?.Invoke(unitIni) ?? new LoadoutSpec[0]).ToList(),
        // Patrol aircraft are MPA (they search with whatever they carry).
        Roles = (unitIni.Contains("tu-95") || unitIni.Contains("tu-142") || unitIni.Contains("p-3") ? new List<string> { "MPA" } : new List<string>())
            .Concat(ExtraRoles?.Invoke(unitIni) ?? new string[0]).ToList(),
        // ((Package K) The EA-6B's and Tu-16P's offensive jammers (the KA-3B has none).)
        Jammer = unitIni.Contains("ea-6b") || unitIni.Contains("tu-16p"),
        // (0.23) Helicopters: the Ka-25s and Ka-27s, the SH-2, SH-3 and SH-60.
        Helicopter = new[] { "ka-2", "sh-2", "sh-3", "sh-60" }.Any(unitIni.Contains),
        // (0.25, audit F68) The Yak-38 a VTOL, its range 0.64 after a vertical take-off (wp_yak-38.ini VTOL_RangeMultiplier).
        Vtol = unitIni.Contains("yak-38"),
        VtolRangeFactor = unitIni.Contains("yak-38") ? 0.64 : 1,
        // (0.23) Large: the bombers, the B-52, the Bears and the P-3s (and the transports and the KC-10, above).
        Large = Bomber(unitIni) || new[] { "b-52", "tu-95", "tu-142", "p-3" }.Any(unitIni.Contains),
    };

    private static bool Transport(string unitIni) => new[] { "c-141", "il-62", "il-18" }.Any(unitIni.Contains);

    // More loadouts for some aircraft, set by a test for its own world and cleared after it (0.22: the strikes on bases'
    // StrikeHeavy, so that no other test's stocks change).
    public static System.Func<string, LoadoutSpec[]> ExtraLoadouts;
    // ((Package K) More roles for some aircraft, set by a test and cleared after it.)
    public static System.Func<string, string[]> ExtraRoles;
    // ((Rework O1) Real sensors for some ships (Intel/SensorSuite), set by a test and cleared after it; none: every ship sees by its flat
    // SensorProfile table, as the fixture always did.)
    public static System.Func<string, SightFacts> ExtraSight, ExtraAircraftSight;

    // A strike loadout for the B-52s and Tu-16s, the strikes on bases' (BaseStrikeTests): 12 bombs (Power 28 each), 20 t of fuel.
    public static LoadoutSpec[] HeavyStrike(string unitIni) => unitIni.Contains("b-52") || unitIni.Contains("tu-16")
        ? new[] { new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    private static bool Bomber(string unitIni) => new[] { "tu-22m", "tu-16", "h-6", "q-5" }.Any(unitIni.Contains);

    public ShipSpec Ship(string unitIni)
    {
        bool nuclear = unitIni.Contains("_cvn") || unitIni.Contains("_cgn") || unitIni.Contains("_ssn") || unitIni.Contains("_ssbn") || unitIni.Contains("_ssgn");
        var spec = new ShipSpec
        {
            IniName = unitIni,
            TypeAbbr = unitIni.Split('_').Length > 1 ? unitIni.Split('_')[1].ToUpperInvariant() : "",
            Ammo = { ["sam"] = 40, ["ssm"] = 8, ["shell"] = 600 },
            FuelT = nuclear ? 0 : 1000,
            EnduranceNm = nuclear ? double.PositiveInfinity : 5000,
            HandAaw = unitIni.Contains("_ss") ? 0 : unitIni.Contains("_cv") ? 5 : 3,
            HandAsuw = unitIni.Contains("_ss") ? 6 : 4,
            HandAsw = unitIni.Contains("_ss") ? 6 : 3,
        };
        // ((0.26, own ratings) A test's own hand-set ratings for the units it names (a strong escort), set and cleared after it.)
        if (HandRated?.Invoke(unitIni) is (int, int, int) own)
            (spec.HandAaw, spec.HandAsuw, spec.HandAsw) = own;
        if (unitIni == "usn_cv_kitty_hawk")
            spec.Hulls.AddRange(new[] { ("Variant1", "Constellation CV-64", "Constellation"), ("Variant2", "Kitty Hawk CV-63", "Kitty Hawk") });
        if (unitIni.StartsWith("usn_ff_knox"))
        {
            spec.Hulls.AddRange(new[] { ("Variant1", "Knox FF-1052", "Knox"), ("Variant2", "Roark FF-1053", "Roark") });
            // ((1.0.5 fix, a game not in English) A test's own names of her hulls as a game in another language has them
            // (ShipSpec.LocalHullNames), set and cleared after it.
            foreach (var local in LocalKnoxNames)
                spec.LocalHullNames[local.Key] = local.Value;
            // Loadouts: Default, Late (1986, twice the missiles), LandAttack (undated, "tlam").
            spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = new Dictionary<string, int>(spec.Ammo) });
            spec.Loadouts.Add(new ShipLoadout { Name = "Late", Year = 1986, Ammo = { ["sam"] = 80, ["ssm"] = 16, ["shell"] = 600 } });
            spec.Loadouts.Add(new ShipLoadout { Name = "LandAttack", Ammo = { ["sam"] = 40, ["tlam"] = 8, ["shell"] = 600 } });
            // ((Custom weapons, CS-rules R1, R2) Its pools: Default a 44-cell Mk 16 magazine (40 "sam", 4 "ssm"; "tlam" allowed) and two Mk 141 mounts of
            // 4 "ssm"; Late the magazine at 88 cells (80 + 8) and the mounts at 8 (other launchers); LandAttack the 44-cell magazine (40 "sam"; "ssm" and
            // "tlam" allowed) and a Mk 143 ABL of 8 "tlam" (other launchers). A round: "sam" 1.5 points, "ssm" 3, "tlam" 5. Standard values: Default 84,
            // Late 168, LandAttack 100.)
            StorePool Magazine(int cells, params (string, int)[] standard) => new StorePool { Id = "Magazine1", Kind = PoolKind.Magazine, System = "Mk 16", Sections = { "WeaponSystem1" }, Cells = cells,
                                                                                               Standard = standard.ToList(), Allowed = { "ssm", "tlam" } };
            spec.Pools["Default"] = new List<StorePool>
            {
                Magazine(44, ("sam", 40), ("ssm", 4)),
                new StorePool { Id = "WeaponSystem3", Kind = PoolKind.Launcher, System = "Mk 141", Sections = { "WeaponSystem3", "WeaponSystem4" }, Cells = 4, Standard = { ("ssm", 4) } },
            };
            spec.Pools["Late"] = new List<StorePool>
            {
                Magazine(88, ("sam", 80), ("ssm", 8)),
                new StorePool { Id = "WeaponSystem3", Kind = PoolKind.Launcher, System = "Mk 141", Sections = { "WeaponSystem3", "WeaponSystem4" }, Cells = 8, Standard = { ("ssm", 8) } },
            };
            spec.Pools["LandAttack"] = new List<StorePool>
            {
                Magazine(44, ("sam", 40)),
                new StorePool { Id = "WeaponSystem5", Kind = PoolKind.Launcher, System = "Mk 143 ABL", Sections = { "WeaponSystem5" }, Cells = 8, Standard = { ("tlam", 8) } },
            };
            spec.RoundPrice["sam"] = 1.5;
            spec.RoundPrice["ssm"] = 3;
            spec.RoundPrice["tlam"] = 5;
            // ((Custom weapons, prices as the game's, P1) The game's cost of each named fit over the default one's: Late 90 more, LandAttack 20 more
            // (on the class's 150: 240 and 170, so 72 and 70 empty). The same prices a round in each, from RoundPrice.)
            spec.LoadoutCost["Late"] = 90;
            spec.LoadoutCost["LandAttack"] = 20;
        }
        // ((Custom weapons, CS-rules R1, R2) A frigate of one loadout for the fits' own tests: a 40-cell Mk 13 magazine shared by 6 "ssm" and 34 "sam"
        // ("essm" allowed, 4 to a cell), and two Mk 32 tube mounts of 6 "mk46s" with no magazine ("mk46" allowed); 600 "shell" not in a pool. A round:
        // "sam" 2, "ssm" 4, "essm" 0.75, "mk46s" 1, "mk46" 0.5. Standard value 98. Every other class has no pools.)
        if (unitIni == "usn_ffg_stores")
        {
            spec.Ammo.Clear();
            spec.Ammo["ssm"] = 6;
            spec.Ammo["sam"] = 34;
            spec.Ammo["mk46s"] = 6;
            spec.Ammo["shell"] = 600;
            spec.Pools["Default"] = new List<StorePool>
            {
                new StorePool { Id = "Magazine1", Kind = PoolKind.Magazine, System = "Mk 13", Sections = { "WeaponSystem1" }, Cells = 40, Standard = { ("ssm", 6), ("sam", 34) },
                                Allowed = { "essm" }, Density = { ["essm"] = 4 } },
                new StorePool { Id = "WeaponSystem4", Kind = PoolKind.Launcher, System = "Mk 32", Sections = { "WeaponSystem4", "WeaponSystem5" }, Cells = 6, Standard = { ("mk46s", 6) },
                                Allowed = { "mk46" } },
            };
            foreach (var (weapon, price) in new[] { ("sam", 2.0), ("ssm", 4.0), ("essm", 0.75), ("mk46s", 1.0), ("mk46", 0.5) })
                spec.RoundPrice[weapon] = price;
        }
        // (0.23) The game's airbases take 48 aircraft (their [FlightDeck] AircraftCapacity).
        if (unitIni.Contains("airfield") || unitIni.Contains("airbase"))
            spec.AircraftCapacity = 48;
        // Sizes and defences: carriers 80,000 t with two CIWS, merchants 15,000 t with nothing, warships 4,000 t with ECM.
        spec.DisplacementT = unitIni.Contains("_cv") ? 80000 : spec.Merchant ? 15000 : 4000;
        spec.Ciws = unitIni.Contains("_cv") ? 2 : 0;
        spec.Ecm = !spec.Merchant && !unitIni.Contains("_ss");
        if (unitIni.Contains("_cv"))
            spec.Roles.Add("Carrier");
        if (unitIni.Contains("_lha"))
            spec.Roles.AddRange(new[] { "Landing", "CVS" });
        if (unitIni.Contains("_ff") || unitIni.Contains("_dd"))
            spec.Roles.Add("ASW");
        if (spec.Merchant)
            spec.Roles.Add("Merchant");
        if (spec.Merchant)
        {
            spec.Ammo.Clear();
            spec.Flags.AddRange(new[] { ("Default", "US"), ("Variant1", "Soviet"), ("Variant2", "US"), ("Variant3", "Liberia"), ("Variant4", "US") });
        }
        // (0.25, after the carrier air test) An export class: its Default Egyptian, its other variants Soviet.
        if (unitIni == "wp_ptg_osa_export")
        {
            spec.Flags.AddRange(new[] { ("Default", "Egypt"), ("Variant1", "Soviet"), ("Variant2", "Soviet") });
        }
        if (AviationCruisers && unitIni.Contains("_takr"))
        {
            spec.Roles.Add("CVS");
            // (0.25, audit F68) Its launch points as wp_takr_kiev.ini has them: 1 to 6 vertical for AirToAir and Strike, 7 rolling.
            spec.VtolVertical = spec.VtolRolling = true;
            spec.VtolVerticalLoadouts.UnionWith(new[] { "AirToAir", "Strike" });
            foreach (var (variant, squadron) in new[] { ("", "Squadron1"), ("Variant2", "Squadron3"), ("Variant3", "Squadron4") })
            {
                spec.WingLines[variant] = new Dictionary<string, string>
                {
                    ["wp_yak-38"] = $"{squadron},16", ["wp_ka-25ts"] = $"{(variant == "" ? "Default" : squadron)},2", ["wp_ka-27"] = $"{squadron},16",
                };
                if (variant == "")
                    spec.AirGroup = AirWings.Counts(spec.WingLines[variant]);
                else
                    spec.HullAirGroups[variant] = AirWings.Counts(spec.WingLines[variant]);
            }
        }
        if (AviationCruisers && unitIni.Contains("_pkr"))
        {
            spec.Roles.Add("CVS");
            spec.WingLines[""] = new Dictionary<string, string> { ["wp_ka-25"] = "Squadron1,12" };
            spec.AirGroup = AirWings.Counts(spec.WingLines[""]);
        }
        spec.Sight = ExtraSight?.Invoke(unitIni);
        EditShip?.Invoke(spec);
        return spec;
    }

    // ((1.0.5, B6 step 0) A test's change to every ship spec made (a battleship's tonnage), set and cleared by it.)
    public static System.Action<ShipSpec> EditShip;

    // (0.23) Soviet aviation cruisers, for a test that asks (the fixture's Minsk Group sails as before in every other test): the Kiev
    // class ("takr", CVS) with 16 Yak-38s, 2 Ka-25Ts and 16 Ka-27s, its [AirGroup] in Squadron1 and its Variant2 (the Minsk) and
    // Variant3 in their own squadrons, as the game's files have them; the Moskva class ("pkr", CVS) with 12 Ka-25s.
    public bool AviationCruisers;

    public string DisplayName(string unitIni) => unitIni;
    // A test's own speeds for the units it names (a slow escort), set for its own world and cleared after it; every other ship 20 kn.
    public static System.Func<string, double?> ShipSpeeds;
    public static System.Func<string, (int, int, int)?> HandRated;
    public static readonly Dictionary<string, string> LocalKnoxNames = new Dictionary<string, string>();

    public double ShipSpeedKnots(string unitIni) => ShipSpeeds?.Invoke(unitIni) ?? 20;
    // ((1.0.1 rq-speed) The telegraph steps as the game's ladder makes them (2/5, 3/5, 4/5 of the top): Half 2/3, Full 4/3 of Standard (no
    // Flank on the map since 1.0.1). Asked only for a group the player set off Standard.)
    public double ShipStepKnots(string unitIni, DynamicCampaignMod.Core.State.SpeedStep step) => ShipSpeedKnots(unitIni) * step switch
    {
        DynamicCampaignMod.Core.State.SpeedStep.Half => 2.0 / 3,
        DynamicCampaignMod.Core.State.SpeedStep.Full => 4.0 / 3,
        _ => 1,
    };
    public bool IsSubmarine(string unitIni) => unitIni.Contains("_ss");
    public string AmmoName(string ammo) => ammo;

    public AmmoCategory AmmoCategory(string ammo) => ammo switch
    {
        "shell" => DynamicCampaignMod.Core.Data.AmmoCategory.Gun,
        "chaff" => DynamicCampaignMod.Core.Data.AmmoCategory.Countermeasure,
        "bomb" => DynamicCampaignMod.Core.Data.AmmoCategory.Bomb,
        "torp" => DynamicCampaignMod.Core.Data.AmmoCategory.Torpedo,
        _ => DynamicCampaignMod.Core.Data.AmmoCategory.Missile,
    };

    // The fixture's weapons, shaped as the game's files make them (UnitCatalog.Weapon): a SAM with a secondary anti-ship
    // mode (Standard SM-1MR: TargetType AAW, SecondaryTargetType ASuW, KillProbability 0.75), a ship's
    // anti-ship missile (Harpoon), an aircraft's (Harpoon) and air-to-air missile (Sparrow) and a Soviet one (AA-11: supply
    // by class, SupplyClassTests), a 5-inch gun, a land-attack
    // Tomahawk (ASuW but CanNotAttackTypes Vessel: land only), a bomb (Mk-82), a heavy torpedo (Mk 48: TargetType ASW,
    // secondary ASuW, no MaxLaunchRange: its 20 nm from SpeedSettingRanges) and light ones (Mk 46 air-dropped: ASW only;
    // Mk 46 Mod 5 from ships: ASW first, ASuW second, 8 nm). (0.23) Each with its file's MinLaunchRange (the Tomahawk's 40 nm;
    // a shell has none). (Allied battle AI, package 2) The Harpoons with their file's seeker: on 8 nm from the aim, seeing 20 nm.
    public WeaponSpec Weapon(string ammo) => ammo switch
    {
        "sam" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, Asuw = true, RangeNm = 25, MinRangeNm = 2.5, SpeedKnots = 1500, Power = 10, GunKill = 0.75 },
        "ssm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 65, MinRangeNm = 3.5, SpeedKnots = 540, Power = 45, SeaSkimming = true, SeekerOnNm = 8, SeekerNm = 20 },
        "asm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 60, MinRangeNm = 3.5, SpeedKnots = 540, Power = 45, SeaSkimming = true, AirLaunched = true, SeekerOnNm = 8, SeekerNm = 20 },
        "aam" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 20, MinRangeNm = 0.8, SpeedKnots = 2000, Power = 5, AirLaunched = true },
        "aa11" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 10, MinRangeNm = 0.1, SpeedKnots = 1900, Power = 5, AirLaunched = true },
        "shell" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Gun, Primary = "ASuW", Asuw = true, Aaw = true, Land = true, RangeNm = 12, Power = 5, GunKill = 0.015 },
        "tlam" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Land = true, RangeNm = 675, MinRangeNm = 40, SpeedKnots = 550, Power = 64 },
        "bomb" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Bomb, Primary = "ASuW", Asuw = true, Land = true, RangeNm = 10, MinRangeNm = 0.01, Power = 28 },
        // (0.25, Battle AI package J) Anti-radiation missiles: a HARM (80 nm, 2,100 kn) and a Shrike (21 nm).
        "harm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 80, MinRangeNm = 5, SpeedKnots = 2100, Power = 20, AirLaunched = true, AntiRadiation = true },
        "shrike" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 21, MinRangeNm = 3, SpeedKnots = 1000, Power = 15, AirLaunched = true, AntiRadiation = true },
        // (Air-launched land-attack missiles: one able to strike an installation, one for targets near the shore only.)
        "slam" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, Land = true, LandInstallation = true, RangeNm = 50, MinRangeNm = 3, SpeedKnots = 500, Power = 40, AirLaunched = true },
        "shoreasm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, Land = true, LandInstallation = true, ShoreTargetsOnly = true, RangeNm = 50, MinRangeNm = 3, SpeedKnots = 500, Power = 40, AirLaunched = true },
        "torp" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Torpedo, Primary = "ASW", Asuw = true, Asw = true, RangeNm = 20, MinRangeNm = 0.5, Power = 68 },
        "mk46" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Torpedo, Primary = "ASW", Asw = true, RangeNm = 5, MinRangeNm = 0.5, SpeedKnots = 45, Power = 27 },
        // ((Custom weapons) A small SAM packed four to a cell, for the fits' tests: surface-to-air as "sam".)
        "essm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 14, MinRangeNm = 1, SpeedKnots = 2000, Power = 8 },
        "mk46s" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Torpedo, Primary = "ASW", Asw = true, Asuw = true, RangeNm = 8, MinRangeNm = 0.5, SpeedKnots = 45, Power = 27 },
        _ => new WeaponSpec { Key = ammo, Category = AmmoCategory(ammo) },
    };
}
