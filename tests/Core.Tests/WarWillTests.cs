using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;

// (Rework D1) War will under the new rules (Sim/WarWill, State/WarWillState): the
// rules switch, the meters from 100, what moves them (bases by weight and retaken, ships and aircraft lost in and out of battles, convoys,
// operations, AI landings, airliners, weariness), the fog of its causes, the messages, the save, and the classic rules untouched.
internal static class WarWillTests
{
    // The test world under the new rules (or the classic), calm weather; `edit` on a copy of the fixture.
    private static CampaignSim Sim(bool newRules = true, Action<CampaignDefinition> edit = null, IUnitCatalog catalog = null)
    {
        catalog ??= new FixedCatalog();
        CampaignDefinition campaign = TestWorld.Campaign;
        if (edit != null)
        {
            campaign = CampaignDefinition.Load(TestPaths.Fixture);
            edit(campaign);
        }
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog, new StartOptions { NewRules = newRules }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static double Will(CampaignSim sim, string side) => WarWill.Of(sim.State, side);

    private static List<WarWillChange> Changes(CampaignSim sim, string side, WarWillCause? kind = null) =>
        sim.State.WarWill.Changes.Where(c => c.SideId == side && (kind == null || c.Kind == kind)).ToList();

    private static List<string> Told(CampaignSim sim) => sim.State.Messages.Where(m => m.Text.Contains("war will")).Select(m => m.Text).ToList();

    // The three playable campaigns weigh every base (the depots and Petropavlovsk and Subic Bay key in the Pacific, the depots and
    // Keflavik in Hold the Gap; the listed air bases major with the naval bases; ports and other air bases minor); Red Storm Rising, coming
    // soon, has none. A campaign.json "warWill" block changes what it names and keeps the rest; "weight" reads in lower case.
    public static void TheCampaignsWeighTheirBases()
    {
        var keys = new Dictionary<string, string[]>
        {
            ["east_asia_1985"] = new[] { "cam_ranh", "pearl_harbor", "petropavlovsk", "shanghai", "subic_bay", "sydney", "vladivostok", "yokosuka" },
            ["pacific_1985_red_tide"] = new[] { "cam_ranh", "pearl_harbor", "petropavlovsk", "shanghai", "subic_bay", "sydney", "vladivostok", "yokosuka" },
            ["atlantic_1972_hold_the_gap"] = new[] { "alexandria", "faslane", "halifax", "kaliningrad", "keflavik", "naples", "norfolk", "sevastopol", "severomorsk" },
        };
        var majorAir = new Dictionary<string, string[]>
        {
            ["east_asia_1985"] = new[] { "andersen", "clark", "kadena", "knevichi", "misawa", "yelizovo" },
            ["pacific_1985_red_tide"] = new[] { "andersen", "clark", "kadena", "knevichi", "misawa", "yelizovo" },
            ["atlantic_1972_hold_the_gap"] = new[] { "bodo", "lajes", "severomorsk_3", "sigonella" },
        };
        foreach (string id in keys.Keys)
        {
            CampaignDefinition c = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(c.bases.All(b => b.weight != null), $"{id}: every base weighed ({string.Join(", ", c.bases.Where(b => b.weight == null).Select(b => b.id))})");
            string[] key = c.bases.Where(b => b.Weight == BaseWeight.Key).Select(b => b.id).OrderBy(x => x).ToArray();
            Assert.True(key.SequenceEqual(keys[id]), $"{id}: key {string.Join(", ", key)}");
            string[] air = c.bases.Where(b => b.kind == BaseKind.AirBase && b.Weight == BaseWeight.Major).Select(b => b.id).OrderBy(x => x).ToArray();
            Assert.True(air.SequenceEqual(majorAir[id]), $"{id}: major air bases {string.Join(", ", air)}");
            Assert.True(c.bases.Where(b => b.kind == BaseKind.NavalBase && !key.Contains(b.id)).All(b => b.Weight == BaseWeight.Major)
                        && c.bases.Where(b => b.kind == BaseKind.Port && !key.Contains(b.id)).All(b => b.Weight == BaseWeight.Minor), $"{id}: naval bases major, ports minor");
            // ((1.0.4, the statistics study's tuning) A key base 50 and a carrier 20: 15 and 10 before.)
            Assert.True(c.warWill.keyBase == 50 && c.warWill.wearinessPerDay == 2 && c.warWill.carrier == 20, $"{id}: the 1.0.4 numbers");
        }
        Assert.True(CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_red_storm_rising")).bases.Select(b => b.id).SequenceEqual(CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap")).bases.Select(b => b.id)), "Red Storm Rising: Hold the Gap's bases");
        var read = JsonConvert.DeserializeObject<CampaignDefinition>("{ \"warWill\": { \"carrier\": 12, \"wearinessPerDay\": 1.5 }, "
                                                                     + "\"bases\": [ { \"id\": \"x\", \"kind\": \"Port\", \"weight\": \"key\" }, { \"id\": \"y\", \"kind\": \"NavalBase\", \"depot\": true } ] }");
        Assert.True(read.warWill.carrier == 12 && read.warWill.wearinessPerDay == 1.5 && read.warWill.capitalShip == 8 && read.warWill.keyBase == 50, "the block over the defaults");
        Assert.True(read.bases[0].Weight == BaseWeight.Key && read.bases[1].weight == null && read.bases[1].Weight == BaseWeight.Key, "\"key\"; a depot left out guessed key");
        Assert.True(new WarWillDefinition { behindFactor = 0.5 }.Refused() != null && new WarWillDefinition { aircraftPerPoint = 0 }.Refused() != null
                    && new WarWillDefinition().Refused() == null, "nonsense refused at load");
    }

    // A new campaign under the new rules starts both sides at 100; under the classic ones it has no war will, and nothing moves it: a base
    // taken, a battle's losses, the test menu (the classic campaign as it was, Victory's conquest alone).
    public static void TheClassicRulesHaveNoWarWill()
    {
        CampaignSim fresh = Sim();
        Assert.True(fresh.State.NewRules && Will(fresh, "blue") == 100 && Will(fresh, "red") == 100 && fresh.State.WarWill.Will.Count == 2, "both at 100");
        CampaignSim classic = Sim(newRules: false);
        Assert.True(!classic.State.NewRules && classic.State.WarWill.Will.Count == 0 && !WarWill.On(classic.State), "classic: none");
        classic.Invasions.Capture(classic.State.Definition.Base("yokosuka"), "red", new List<GroundUnit>());
        var (plan, destroyed) = Losses(classic, ("blue", "usn_cv_kitty_hawk"), ("red", "sov_ssn_victor"));
        Recaps.Count(classic.State, classic.Catalog, plan, destroyed, happened: "Battle", place: "here");
        WarWill.TestShift(classic.State, "blue", -10);
        WarWill.TestWeariness(classic.State, 3);
        for (int i = 0; i < 30; i++)
            classic.Advance(classic.State.Now.AddMinutes(60));
        Assert.True(classic.State.WarWill.Changes.Count == 0 && classic.State.WarWill.Will.Count == 0 && Told(classic).Count == 0, "nothing moved, nothing told");
        Assert.True(WarWill.Summary(classic.State).StartsWith("Classic rules"), WarWill.Summary(classic.State));
    }

    // A base lost costs its holder its weight (the fixture's Yokosuka, a naval base: major, 6; made key: 15; a port: minor, 2); its own side
    // retaking it gets 3 (7 for a key one) back; the captor of another's base gains nothing more. Told: "Our war will -6 (Yokosuka lost)".
    public static void ABaseLostCostsItsWeightRetakenGivesSomeBack()
    {
        CampaignSim sim = Sim();
        BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
        Assert.True(yokosuka.weight == null && yokosuka.Weight == BaseWeight.Major, "(the fixture's: guessed, a naval base major)");
        sim.Invasions.Capture(yokosuka, "red", new List<GroundUnit>());
        Assert.True(Will(sim, "blue") == 94 && Will(sim, "red") == 100, $"lost: blue {Will(sim, "blue")}, red {Will(sim, "red")}");
        WarWillChange lost = Changes(sim, "blue").Single();
        Assert.True(lost.Kind == WarWillCause.BaseLost && lost.Amount == -6 && lost.After == 94 && lost.BaseId == "yokosuka" && lost.Known && lost.Cause == "Yokosuka lost", lost.Cause);
        Assert.True(Told(sim).Single() == "Our war will -6 (Yokosuka lost), now 94.", Told(sim).Single());
        sim.State.Messages.Clear();
        sim.Invasions.Capture(yokosuka, "blue", new List<GroundUnit>());
        Assert.True(Will(sim, "blue") == 97 && Will(sim, "red") == 94, $"retaken: blue {Will(sim, "blue")}, red {Will(sim, "red")}");
        Assert.True(Changes(sim, "blue", WarWillCause.BaseRetaken).Single().Amount == 3 && Told(sim).Contains("Our war will +3 (Yokosuka retaken), now 97.")
                    && Told(sim).Contains("Enemy war will -6 (Yokosuka lost), now 94."), string.Join(" | ", Told(sim)));
        // (Red taking a base of red's own back, Vladivostok, after blue took it: 3 back; blue taking a red one: nothing but red's loss.)
        sim.Invasions.Capture(sim.State.Definition.Base("vladivostok"), "blue", new List<GroundUnit>());
        Assert.True(Will(sim, "blue") == 97 && Will(sim, "red") == 88, "a red base taken: red -6, blue nothing");
        sim.Invasions.Capture(sim.State.Definition.Base("hakodate"), "red", new List<GroundUnit>());
        Assert.True(Will(sim, "blue") == 95 && Will(sim, "red") == 88, "a port: minor, 2");

        CampaignSim key = Sim(edit: c => c.Base("yokosuka").weight = BaseWeight.Key);
        key.Invasions.Capture(key.State.Definition.Base("yokosuka"), "red", new List<GroundUnit>());
        key.Invasions.Capture(key.State.Definition.Base("yokosuka"), "blue", new List<GroundUnit>());
        Assert.True(Will(key, "blue") == 92 && Will(key, "red") == 85, $"key: -15, +7 back ({Will(key, "blue")}, {Will(key, "red")})");
    }

    // A base already in the enemy's hands at the start (campaign.json "captured": held by its captor) cost its own side nothing; retaken by
    // it, its own side gets its share back and the captor loses it as any base.
    public static void ABaseLostBeforeTheStartCostsNothing()
    {
        CampaignSim sim = Sim(edit: c =>
        {
            c.Base("chinhae").side = "red";
            c.Base("chinhae").captured = true;
            c.Base("chinhae").nation = "China";
        });
        Assert.True(sim.State.OwnerOf("chinhae") == "red" && Will(sim, "blue") == 100 && sim.State.WarWill.Changes.Count == 0, "red's at the start, nothing lost");
        Assert.True(WarWill.HomeSide(sim.State, sim.State.Definition.Base("chinhae")) == "blue", "blue's own");
        sim.Invasions.Capture(sim.State.Definition.Base("chinhae"), "blue", new List<GroundUnit>());
        // (The top is 200, not the start: blue's +3 is recorded above its 100.)
        Assert.True(Will(sim, "blue") == 103 && Changes(sim, "blue", WarWillCause.BaseRetaken).Count == 1 && Will(sim, "red") == 94,
                    $"retaken: blue +3 (above its start, under the top of 200), red -6 ({Will(sim, "blue")}, {Will(sim, "red")})");
        WarWill.TestSet(sim.State, "blue", 90);
        sim.Invasions.Capture(sim.State.Definition.Base("chinhae"), "red", new List<GroundUnit>());
        sim.Invasions.Capture(sim.State.Definition.Base("chinhae"), "blue", new List<GroundUnit>());
        Assert.True(Will(sim, "blue") == 87 && Will(sim, "red") == 88, $"lost again -6, retaken +3; red -6 again ({Will(sim, "blue")}, {Will(sim, "red")})");
    }

    // The real campaign's Yokosuka (key) falls with NAF Atsugi (minor), the airfield it supplies: both in the war will, told in one line.
    public static void APlaceFallsWithItsAirfields()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(real.bounds, TestPaths.Heightmap), real.bounds);
        var sim = new CampaignSim(StateFactory.Create(real, new FixedCatalog(), new StartOptions { NewRules = true }), nav, new FixedCatalog());
        // ((F9) From 112, just above pressure: Island by Island's blue starts at 224.)
        sim.State.WarWill.Will["blue"] = 112;
        sim.Invasions.Capture(real.Base("yokosuka"), "red", new List<GroundUnit>());
        // ((1.0.4, the statistics study's tuning) A key base 50 and a minor one 6: 15 and 2 before, 95 left then.)
        Assert.True(Will(sim, "blue") == 56 && Changes(sim, "blue", WarWillCause.BaseLost).Count == 2, $"-50 -6: {Will(sim, "blue")}: {string.Join(" | ", sim.State.WarWill.Changes.Select(c => $"{c.SideId} {c.Amount} {c.Cause}"))}");
        // (Below pressure at 100 too: its staff message after the change, quoting the meter after the whole event, 56,
        // not the 62 between Yokosuka and Atsugi.)
        Assert.True(Told(sim).Count == 2 && Told(sim)[0] == "Our war will -56 (Yokosuka lost and NAF Atsugi lost), now 56." && Told(sim)[1].Contains("our war will is down to 56."),
                    string.Join(" | ", Told(sim)));
    }

    // A catalogue as FixedCatalog with Kiev-class aviation cruisers, and a Kirov ("_cgn_kirov") of 25,000 t: a capital ship, not a carrier.
    private sealed class WarCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _inner = new FixedCatalog { AviationCruisers = true };

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _inner.Ship(unitIni);
            if (unitIni.Contains("_cgn_kirov"))
                spec.DisplacementT = 25000;
            return spec;
        }

        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    private static int _hull = 90000;

    // A plan of the units given (side, unit), every one of them destroyed: ships with a hull each, aircraft ("_f-" or "_mig") as aircraft.
    private static (BattlePlan Plan, HashSet<string> Destroyed) Losses(CampaignSim sim, params (string Side, string Unit)[] units)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 4242, Point = new GeoPoint(33, 131), PlayerSideId = "blue", EnemySideId = "red" } };
        var destroyed = new HashSet<string>();
        foreach (var (side, unit) in units)
            destroyed.Add(Add(sim, plan, side, unit).Tag);
        return (plan, destroyed);
    }

    private static BattleUnit Add(CampaignSim sim, BattlePlan plan, string side, string unit, TaskForce group = null, Hull hull = null)
    {
        bool aircraft = unit.Contains("_f-") || unit.Contains("_mig");
        int id = ++_hull;
        var u = new BattleUnit
        {
            Tag = $"t{id}", SideId = side, UnitIni = unit, GroupId = group?.Id ?? id, TaskForce = group, GroupName = group?.Name ?? "test",
            Kind = aircraft ? BattleUnitKind.Aircraft : sim.Catalog.IsSubmarine(unit) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
            Hull = aircraft ? null : hull ?? new Hull { Id = id, UnitIni = unit, Name = unit == "usn_cv_kitty_hawk" ? "Kitty Hawk CV-63" : null },
        };
        plan.Units.Add(u);
        return u;
    }

    // A battle's losses, both sides, through the recap's count: a carrier 10, a Kiev 10, a capital ship 5, a warship 1, a nuclear submarine
    // 2, a diesel one 1, a merchant nothing by herself; aircraft one a 10, the remainder carried to the next battle. One change a side,
    // told; the enemy's as our report saw it (unidentified under the fog), ours as they are.
    public static void ShipsAndAircraftLostInABattle()
    {
        CampaignSim sim = Sim(catalog: new WarCatalog());
        WarWill.TestSet(sim.State, "blue", 80);
        WarWill.TestSet(sim.State, "red", 80);
        sim.State.Messages.Clear();
        var units = new List<(string, string)>
        {
            ("blue", "usn_cv_kitty_hawk"), ("blue", "usn_ff_knox"), ("blue", "civ_ms_cargo"),
            ("red", "sov_takr_kiev"), ("red", "sov_cgn_kirov"), ("red", "sov_ssn_victor"), ("red", "sov_ss_kilo"), ("red", "sov_dd_sovremenny"),
        };
        units.AddRange(Enumerable.Repeat(("blue", "usn_f-14a"), 12));
        units.AddRange(Enumerable.Repeat(("red", "sov_mig-23"), 9));
        var (plan, destroyed) = Losses(sim, units.ToArray());
        BattleUnit kiev = plan.Units.Single(u => u.UnitIni == "sov_takr_kiev");
        // (Our report identified the Kiev alone; the rest seen.)
        Recaps.Count(sim.State, sim.Catalog, plan, destroyed, sight: u => u == kiev ? Scoring.Sight.Identified : Scoring.Sight.Seen, happened: "Battle", place: "40 nm from Sasebo");
        Assert.True(Will(sim, "blue") == 80 - 10 - 1 - 1 && Will(sim, "red") == 80 - 10 - 5 - 2 - 1 - 1, $"blue {Will(sim, "blue")}, red {Will(sim, "red")}");
        WarWillChange ours = Changes(sim, "blue", WarWillCause.Losses).Single(), theirs = Changes(sim, "red", WarWillCause.Losses).Single();
        Assert.True(ours.Cause == "Battle, 40 nm from Sasebo: carrier Kitty Hawk, 1 warship sunk; 12 aircraft lost", ours.Cause);
        Assert.True(theirs.Cause == "Battle, 40 nm from Sasebo: carrier sov_takr_kiev, capital ship sov_cgn_kirov, 1 nuclear submarine, 1 submarine, 1 warship sunk; 9 aircraft lost", theirs.Cause);
        Assert.True(theirs.Known && theirs.CauseFor("blue") == "Battle, 40 nm from Sasebo: carrier (sov_takr_kiev), 2 unidentified ships, 2 unidentified submarines sunk; 9 aircraft lost",
                    theirs.CauseFor("blue"));
        Assert.True(Told(sim).Contains("Our war will -12 (Battle, 40 nm from Sasebo: carrier Kitty Hawk, 1 warship sunk; 12 aircraft lost), now 68.")
                    && Told(sim).Any(t => t.StartsWith("Enemy war will -19 (Battle, 40 nm from Sasebo: carrier (sov_takr_kiev), 2 unidentified ships")), string.Join(" | ", Told(sim)));
        Assert.True(sim.State.WarWill.AircraftUncounted["blue"] == 2 && sim.State.WarWill.AircraftUncounted["red"] == 9, "the remainders carried");
        // (8 more of ours: 10 with the 2 carried, a point; 1 more of theirs, a point.)
        units = Enumerable.Repeat(("blue", "usn_f-14a"), 8).Append(("red", "sov_mig-23")).ToList();
        (plan, destroyed) = Losses(sim, units.ToArray());
        Recaps.Count(sim.State, sim.Catalog, plan, destroyed, happened: "Battle", place: "here");
        Assert.True(Will(sim, "blue") == 67 && Will(sim, "red") == 60 && sim.State.WarWill.AircraftUncounted["blue"] == 0, $"blue {Will(sim, "blue")}, red {Will(sim, "red")}");
    }

    // A convoy is lost once half its merchants are sunk in battle (-3, once): a quarter is not; its escort is a warship lost; caught in port
    // when its base falls, nothing (the base's weight).
    public static void AConvoyIsLostWhenHalfItsMerchantsAreSunk()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 80);
        TaskForce convoy = Convoy(sim, "red", "Convoy 7");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 77, Point = new GeoPoint(33, 131), PlayerSideId = "blue", EnemySideId = "red" } };
        List<BattleUnit> merchants = convoy.Ships.Take(4).Select(h => Add(sim, plan, "red", h.UnitIni, convoy, h)).ToList();
        Recaps.Count(sim.State, sim.Catalog, plan, new HashSet<string> { merchants[0].Tag }, happened: "Battle", place: "here");
        convoy.Ships.Remove(merchants[0].Hull);
        Assert.True(Will(sim, "red") == 80 && sim.State.WarWill.ConvoysLost.Count == 0, "one of four: not lost");
        Recaps.Count(sim.State, sim.Catalog, plan, new HashSet<string> { merchants[1].Tag }, happened: "Battle", place: "here");
        convoy.Ships.Remove(merchants[1].Hull);
        Assert.True(Will(sim, "red") == 77 && Changes(sim, "red", WarWillCause.Losses).Single().Cause == "Battle, here: convoy Convoy 7 lost", $"two of four: lost ({Will(sim, "red")})");
        Assert.True(Changes(sim, "red", WarWillCause.Losses).Single().CauseFor("blue").EndsWith("a convoy lost"), "as we saw it");
        // (Another merchant and its escort: the escort a warship, the convoy not again.)
        BattleUnit escort = Add(sim, plan, "red", "sov_ff_krivak", convoy, convoy.Ships.Single(h => h.Id == convoy.Convoy.EscortId));
        Recaps.Count(sim.State, sim.Catalog, plan, new HashSet<string> { merchants[2].Tag, escort.Tag }, happened: "Battle", place: "here");
        Assert.True(Will(sim, "red") == 76, $"once; the escort 1 ({Will(sim, "red")})");
        // (A convoy caught in port when its base fell, the depot's idle ones among them: the base's weight is that loss, nothing more.)
        TaskForce other = Convoy(sim, "red", "Convoy 8");
        foreach (Hull ship in other.Ships)
            CampaignLogs.ShipLost(sim.State, sim.Catalog, other, ship, "Lost in port when Sasebo fell", "Sasebo");
        Assert.True(Will(sim, "red") == 76 && !sim.State.WarWill.ConvoysLost.Contains(other.Id), $"in port: {Will(sim, "red")}");
    }

    private static TaskForce Convoy(CampaignSim sim, string side, string name)
    {
        var convoy = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Position = new GeoPoint(33, 131) };
        for (int i = 0; i < 4; i++)
            convoy.Ships.Add(new Hull { Id = ++_hull, UnitIni = "civ_ms_cargo" });
        var escort = new Hull { Id = ++_hull, UnitIni = "sov_ff_krivak" };
        convoy.Ships.Add(escort);
        convoy.Convoy = new Convoy { FromBaseId = "vladivostok", ToBaseId = "nakhodka", Ships = 4, EscortId = escort.Id };
        sim.State.TaskForces.Add(convoy);
        return convoy;
    }

    // Losses outside battles, both sides, where the campaign's log takes them: aircraft run dry (one a 10, unknown to the other side: "cause
    // unknown"), a carrier trapped in a port that fell (10, seen), a squadron lost with its field.
    public static void LossesOutsideBattlesCount()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 90);
        sim.State.Messages.Clear();
        var flight = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = "sov_mig-23", Position = new GeoPoint(40, 135) };
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 9, "Ran out of fuel");
        Assert.True(Will(sim, "red") == 90 && sim.State.WarWill.AircraftUncounted["red"] == 9, "nine: no point yet");
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 21, "Ran out of fuel");
        WarWillChange dry = Changes(sim, "red", WarWillCause.Losses).Single();
        Assert.True(Will(sim, "red") == 87 && dry.Amount == -3 && !dry.Known && dry.CauseFor("blue") == WarWillChange.UnknownCause && dry.CauseFor("red") == "Ran out of fuel: 21 aircraft lost",
                    $"{Will(sim, "red")}: {dry.Cause}");
        Assert.True(Told(sim).Single() == "Enemy war will -3, cause unknown (enemy reports), now 87.", Told(sim).Single());
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue");
        CampaignLogs.ShipLost(sim.State, sim.Catalog, group, new Hull { Id = ++_hull, UnitIni = "usn_cv_kitty_hawk", Name = "Kitty Hawk CV-63" }, "Trapped when Sasebo fell", "Sasebo");
        Assert.True(Will(sim, "blue") == 90 && Changes(sim, "blue").Single().Cause == "Trapped when Sasebo fell: carrier Kitty Hawk lost", Changes(sim, "blue").Single().Cause);
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0);
        int count = squadron.Airframes.Count;
        CampaignLogs.SquadronLost(sim.State, sim.Catalog, squadron, "Misawa fell, no airfield left", "Misawa");
        Assert.True(sim.State.WarWill.AircraftUncounted["blue"] == count % 10 && Will(sim, "blue") == 90 - count / 10, $"a squadron of {count}: {Will(sim, "blue")}");
    }

    // The player's operations: accomplished +5, failed -5 (the Admiralty's own paths); not the enemy's to know.
    public static void OperationsMoveOurWarWill()
    {
        foreach (bool done in new[] { true, false })
        {
            CampaignSim sim = Sim();
            sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextIntelWatch = DateTime.MaxValue;
            WarWill.TestSet(sim.State, "blue", 80);
            var operation = new AdmiraltyOperation
            {
                Id = sim.State.NextId(), SideId = "blue", Name = "GRANITE", Template = OperationTemplate.SeaControl, Summary = "a test.",
                Status = OrderStatus.Offered, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12), BonusPoints = 160, BonusRenown = 120, PenaltyRenown = 40,
            };
            sim.State.Operations.Add(operation);
            var phase = new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Barrier, Title = "GRANITE phase 1: barrier", Briefing = "Hold.", Status = OrderStatus.Pending,
                Offered = sim.State.Now, DurationHours = 96, Area = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("sasebo")), 180, 400), AreaNm = 40,
                Required = 24, RewardPoints = 80, RewardRenown = 60, PenaltyRenown = 20, OperationId = operation.Id, Phase = 1,
            };
            sim.State.AdmiraltyOrders.Add(phase);
            operation.Phases.Add(phase.Id);
            Assert.True(sim.Admiralty.Accept(operation) == null, "accepted");
            if (done)
                phase.Progress = 24;
            else
                phase.Deadline = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            WarWillChange change = Changes(sim, "blue", WarWillCause.Operation).Single();
            Assert.True(operation.Status == (done ? OrderStatus.Completed : OrderStatus.Failed) && change.Amount == (done ? 5 : -5) && !change.Known
                        && change.Cause == $"Operation GRANITE {(done ? "accomplished" : "failed")}", $"{operation.Status}: {change.Amount} {change.Cause}");
        }
    }

    // Red Tide's war plan: an objective taken +5 to red (the player's side there), the base itself -6 and its airfield -2 to blue.
    public static void AWarPlanObjectiveTakenCounts()
    {
        CampaignDefinition red = CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
        var nav = new NavGrid(Heightmap.Load(red.bounds, TestPaths.Heightmap), red.bounds);
        var sim = new CampaignSim(StateFactory.Create(red, new FixedCatalog(), new StartOptions { NewRules = true }), nav, new FixedCatalog());
        WarWill.TestSet(sim.State, "red", 90);
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder taiwan = sim.State.AdmiraltyOrders.Single(o => o.WarPlan != 0);
        sim.Admiralty.Accept(taiwan);
        sim.Invasions.Capture(red.Base("tsoying"), "red", new List<GroundUnit>());
        WarWillChange objective = Changes(sim, "red", WarWillCause.Operation).Single();
        Assert.True(taiwan.Status == OrderStatus.Completed && objective.Amount == 5 && objective.Cause == "War plan, Taiwan: take Tsoying: taken", objective.Cause);
        // ((Rework H3) And Kaohsiung, a major city in Tsoying's cell of the Taiwan front its capture opens: -6; not Ching Chuan Kang, which
        // Tsoying supplies, standing on blue's ground of that front: the line decides it.) (1.0.1: the key cities halved,
        // rounded up: Kaohsiung -3, it was -6; the base's own -6 unchanged.)
        Assert.True(Changes(sim, "blue", WarWillCause.BaseLost).Select(c => c.BaseId).SequenceEqual(new[] { "tsoying" })
                    && Changes(sim, "blue", WarWillCause.Front).Select(c => c.Cause).SequenceEqual(new[] { "Kaohsiung lost" })
                    && Changes(sim, "blue", WarWillCause.Front).Single().Amount == -FrontOutcomes.MajorLoss && FrontOutcomes.MajorLoss == 3
                    && Will(sim, "blue") < 1000 - 20 - 3 + 1e-6 && Will(sim, "blue") > 1000 - 20 - 3 - 0.01, $"blue {Will(sim, "blue")} (from Red Tide's 1000: 400 until 1.0.1)");
    }

    // An AI landing beaten (its landing ships sunk below what it needs, turned back in a battle) or sunk whole: -5 to its side, once.
    public static void AnAiLandingBeatenCounts()
    {
        CampaignSim sim = Sim();
        SideAiState ai = sim.AI.Memory("red");
        // (No planning round meanwhile: the tasks are the test's.)
        ai.NextPlan = DateTime.MaxValue;
        TaskForce landing = sim.State.TaskForces.First(t => t.SideId == "red" && t.Convoy == null);
        ai.Tasks.RemoveAll(t => t.MoverId == landing.Id);
        var task = new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", TurnedBackInBattle = "beaten", Homeward = true };
        ai.Tasks.Add(task);
        for (int i = 0; i < 3; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        WarWillChange beaten = Changes(sim, "red", WarWillCause.Landing).Single();
        Assert.True(task.WarWillCounted && beaten.Amount == -5 && beaten.Cause == "Landing on Sasebo beaten off" && beaten.Known, beaten.Cause);
        WarWill.LandingFailed(sim.State, "red", task, "called off");
        Assert.True(Changes(sim, "red", WarWillCause.Landing).Count == 1, "once");
        // (Sunk to the last ship: its task ends, -5.)
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == "red" && t.Convoy == null && t != landing);
        ai.Tasks.RemoveAll(t => t.MoverId == other.Id);
        var sunk = new InvasionTask { MoverId = other.Id, BaseId = "kure" };
        ai.Tasks.Add(sunk);
        sim.State.TaskForces.Remove(other);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sunk.WarWillCounted && Changes(sim, "red", WarWillCause.Landing).Count == 2 && Changes(sim, "red", WarWillCause.Landing)[1].Cause == "Landing on Kure destroyed",
                    "sunk whole");
        // (One that landed: nothing.)
        var landed = new InvasionTask { MoverId = 0, BaseId = "kure", Landed = true };
        WarWill.LandingFailed(sim.State, "red", landed, "called off");
        Assert.True(!landed.WarWillCounted && Changes(sim, "red", WarWillCause.Landing).Count == 2, "taken: counts through the base");
    }

    // An airliner shot down: -8 to the side that fired.
    public static void AnAirlinerShotDownCostsTheShooter()
    {
        CampaignSim sim = Sim();
        var plan = new BattlePlan { Engagement = new Engagement { Id = 31, Point = new GeoPoint(35, 135), PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Airliner, Tag = "airliner-1", UnitIni = "civ_707" });
        sim.Battles.AirlinersDown(plan, new[] { ("airliner-1", "red", "Nippon 707") });
        WarWillChange change = Changes(sim, "red", WarWillCause.Airliner).Single();
        Assert.True(Will(sim, "red") == 92 && Will(sim, "blue") == 100 && change.Known && change.Cause.StartsWith("Nippon 707, an airliner, shot down"), change.Cause);
    }

    // War weariness: 2 a day both sides, by the clock, written as one change a side a day; half as much again for a side 15 or more
    // behind; however the steps fall over midnight, the same; at 0 it stops there. The test menu's 3 days at once.
    public static void WarWearinessWearsBothSides()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        DateTime start = state.Now;
        for (int i = 0; i < 48; i++)
        {
            state.Now = state.Now.AddMinutes(i % 3 == 0 ? 17 : 41.5);
            WarWill.Update(state);
        }
        double hours = (state.Now - start).TotalHours;
        Assert.True(Math.Abs(Will(sim, "blue") - (100 - 2 * hours / 24)) < 1e-9 && Math.Abs(Will(sim, "red") - Will(sim, "blue")) < 1e-12, $"{hours:0.0} h: {Will(sim, "blue")}");
        List<WarWillChange> days = Changes(sim, "blue", WarWillCause.Weariness);
        Assert.True(days.Count == (int)(hours / 24) && days.All(d => Math.Abs(d.Amount + 2) < 1e-9) && days[0].When == start.AddDays(1) && days[0].Known,
                    $"{days.Count} days written: {string.Join(", ", days.Select(d => $"{d.When:dd HH:mm} {d.Amount}"))}");
        Assert.True(Told(sim).Count == 0, "weariness not told");
        // (Blue 15 behind: 3 a day for blue.)
        WarWill.TestSet(state, "blue", Will(sim, "red") - 15);
        double blue = Will(sim, "blue"), red = Will(sim, "red");
        Assert.True(WarWill.WearinessRate(state, "blue") == 3 && WarWill.WearinessRate(state, "red") == 2, "the behind rate");
        state.Now = state.Now.AddHours(12);
        WarWill.Update(state);
        Assert.True(Math.Abs(blue - Will(sim, "blue") - 1.5) < 1e-9 && Math.Abs(red - Will(sim, "red") - 1) < 1e-9, $"half a day: {blue - Will(sim, "blue")}, {red - Will(sim, "red")}");
        // (The test menu: 3 days at once, a change a side.)
        int before = state.WarWill.Changes.Count;
        blue = Will(sim, "blue");
        red = Will(sim, "red");
        WarWill.TestWeariness(state, 3);
        Assert.True(Math.Abs(blue - Will(sim, "blue") - 9) < 1e-9 && Math.Abs(red - Will(sim, "red") - 6) < 1e-9 && state.WarWill.Changes.Count == before + 2,
                    $"3 days: {blue - Will(sim, "blue")}, {red - Will(sim, "red")}");
        // (At 0 it stays there: nothing breaks.)
        WarWill.TestSet(state, "blue", 1);
        WarWill.TestWeariness(state, 3);
        Assert.True(Will(sim, "blue") == 0 && Will(sim, "red") > 0, $"at 0: {Will(sim, "blue")}");
        // (Nothing left to take at 0, nothing to add at 100: no change recorded, nothing told (the day's weariness from
        // before it reached 0 is still written).)
        int ours = state.WarWill.Changes.Count(c => c.SideId == "blue" && c.Kind != WarWillCause.Weariness);
        sim.State.Messages.Clear();
        WarWill.TestShift(state, "blue", -10);
        state.Now = state.Now.AddDays(2);
        WarWill.Update(state);
        Assert.True(Will(sim, "blue") == 0 && state.WarWill.Changes.Last(c => c.SideId == "blue").After == 0
                    && state.WarWill.Changes.Count(c => c.SideId == "blue" && c.Kind != WarWillCause.Weariness) == ours && !Told(sim).Any(t => t.StartsWith("Our")), "still 0, nothing recorded");
        // ((Rework D2) At 0 the war is over: blue's collapse, the meters frozen.)
        Assert.True(state.Decided && state.Victor == "red" && state.EndedBy == WarEndKind.Collapse, "collapsed at 0");
        Assert.True(state.WarWill.Changes.All(c => c.Amount != 0), "no change of 0 anywhere");
        CampaignSim top = Sim();
        int atTop = top.State.WarWill.Changes.Count;
        // (At the top of 200, not the start's 100.)
        WarWill.TestSet(top.State, "red", WarWill.Max);
        atTop = top.State.WarWill.Changes.Count;
        WarWill.TestShift(top.State, "red", 10);
        // (1.0.1: the top 1000, it was 400.)
        Assert.True(top.State.WarWill.Changes.Count == atTop && Will(top, "red") == 1000 && !Told(top).Any(t => t.Contains("+0")), "at 1000: nothing recorded");
    }

    // (The gap at the start costs nothing: blue from 112, red from 180 (East Asia's) wear at 2 a day each
    // until red's lead has grown by 15 over its 68; red, ahead at the start, is behind only once blue leads it by 15, as before: losing part
    // of a head start is not being behind. The words say so too.)
    public static void TheGapAtTheStartIsNotBehind()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        state.WarWill.Starts["blue"] = 112;
        state.WarWill.Starts["red"] = 180;
        WarWill.TestSet(state, "blue", 112);
        WarWill.TestSet(state, "red", 180);
        Assert.True(WarWill.WearinessRate(state, "blue") == 2 && WarWill.WearinessRate(state, "red") == 2 && !WarWill.Behind(state, "blue"), "68 behind from the start: plain rate");
        WarWill.TestSet(state, "blue", 112 - 14);
        Assert.True(WarWill.WearinessRate(state, "blue") == 2, "14 more: still plain");
        WarWill.TestSet(state, "blue", 112 - 15);
        Assert.True(WarWill.WearinessRate(state, "blue") == 3 && WarWill.WearinessRate(state, "red") == 2, "15 more: behind");
        Assert.True(WarWillView.RateText(state, "blue") == "3 a day (15+ further behind than at the start: x1.5)", WarWillView.RateText(state, "blue"));
        WarWill.TestSet(state, "blue", 112);
        WarWill.TestSet(state, "red", 165);
        Assert.True(WarWill.WearinessRate(state, "red") == 2 && WarWill.WearinessRate(state, "blue") == 2, $"red's lead down from 68 to {WarWill.Of(state, "red") - WarWill.Of(state, "blue")}: still ahead, nobody behind");
        WarWill.TestSet(state, "red", 112 - 14);
        Assert.True(WarWill.WearinessRate(state, "red") == 2, "red 14 below blue: plain");
        WarWill.TestSet(state, "red", 112 - 15);
        Assert.True(WarWill.WearinessRate(state, "red") == 3 && WarWill.WearinessRate(state, "blue") == 2, "red 15 below blue: behind");
        Assert.True(WarWillView.RateText(state, "red") == "3 a day (15+ behind: x1.5)", WarWillView.RateText(state, "red"));
    }

    // Small changes are gathered until they reach 3, then told together; 3 or more are told at once; the test menu's are told.
    public static void SmallChangesAreToldTogether()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "blue", 90);
        sim.State.Messages.Clear();
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue");
        CampaignLogs.ShipLost(sim.State, sim.Catalog, group, new Hull { Id = ++_hull, UnitIni = "usn_ff_knox" }, "Trapped", "Sasebo");
        CampaignLogs.ShipLost(sim.State, sim.Catalog, group, new Hull { Id = ++_hull, UnitIni = "usn_ff_knox" }, "Trapped", "Sasebo");
        Assert.True(Told(sim).Count == 0 && Will(sim, "blue") == 88, "two frigates: not yet");
        CampaignLogs.ShipLost(sim.State, sim.Catalog, group, new Hull { Id = ++_hull, UnitIni = "usn_ff_knox" }, "Trapped", "Sasebo");
        Assert.True(Told(sim).Single().StartsWith("Our war will -3 (smaller changes since ") && Told(sim).Single().EndsWith("), now 87."), Told(sim).Single());
        Assert.True(sim.State.Messages.Single().Level == MessageLevel.Routine, "gathered: feed only");
        WarWill.TestShift(sim.State, "red", -10);
        Assert.True(Told(sim).Last() == "Enemy war will -10 (test menu), now 90." && sim.State.Messages.Last().Level == MessageLevel.Notice, Told(sim).Last());
    }

    // The war will is saved and loaded as it was (the rules, the meters, the changes, the remainders, the convoys counted, the day's
    // weariness), and runs on alike; a campaign on the classic rules (none of it) loads as such and stays so.
    public static void TheWarWillIsSavedAndOlderSavesAreClassic()
    {
        CampaignSim sim = Sim();
        sim.Invasions.Capture(sim.State.Definition.Base("hakodate"), "red", new List<GroundUnit>());
        var flight = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = "sov_mig-23", Position = new GeoPoint(40, 135) };
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 13, "Ran out of fuel");
        TaskForce convoy = Convoy(sim, "red", "Convoy 9");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 78, Point = new GeoPoint(33, 131), PlayerSideId = "blue", EnemySideId = "red" } };
        var sunk = new HashSet<string>(convoy.Ships.Take(2).Select(h => Add(sim, plan, "red", h.UnitIni, convoy, h).Tag));
        Recaps.Count(sim.State, sim.Catalog, plan, sunk, happened: "Battle", place: "here");
        sim.State.TaskForces.Remove(convoy);
        for (int i = 0; i < 30; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(60));
        }
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null && loaded.NewRules, $"loaded, new rules ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        Assert.True(WarWill.Of(loaded, "blue") == Will(sim, "blue") && WarWill.Of(loaded, "red") == Will(sim, "red") && loaded.WarWill.Changes.Count == sim.State.WarWill.Changes.Count
                    && loaded.WarWill.AircraftUncounted["red"] == 3 && loaded.WarWill.ConvoysLost.Count == 1 && loaded.WarWill.WearyToday.Count == 2
                    && loaded.WarWill.Changes.Any(c => c.Kind == WarWillCause.Weariness) && loaded.WarWill.Changes.Any(c => !c.Known), "as it was");

        // ((Rework P1) A classic campaign through a save: the 0.21.1 save this read went with the saves from before the enemy rework, refused now.)
        CampaignSim classic = TestWorld.NewSim();
        CampaignState old = CampaignSave.Read(CampaignSave.Write(classic.State, header), classic.State.Definition, out _, out refused);
        Assert.True(old != null && !old.NewRules && old.WarWill != null && old.WarWill.Will.Count == 0, $"a classic campaign saved and loaded: classic ({refused})");
        var run = new CampaignSim(old, TestWorld.Nav, new FixedCatalog());
        for (int i = 0; i < 12; i++)
        {
            run.State.PendingEngagement = null;
            run.Advance(run.State.Now.AddMinutes(60));
        }
        run.Invasions.Capture(run.State.Definition.Base("hakodate"), "red", new List<GroundUnit>());
        Assert.True(run.State.WarWill.Changes.Count == 0 && run.State.WarWill.Will.Count == 0, "and stays so");
    }

    // The three playable campaigns carry the "warWill" block, every number of it, at the original values (the code's
    // defaults): the data shows what the rules are.
    public static void TheCampaignsCarryTheWarWillBlock()
    {
        var defaults = new WarWillDefinition();
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            var root = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(TestPaths.Campaign(id)));
            var block = root["warWill"] as Newtonsoft.Json.Linq.JObject;
            Assert.True(block != null, $"{id}: a \"warWill\" block");
            WarWillDefinition loaded = CampaignDefinition.Load(TestPaths.Campaign(id)).warWill;
            // ((F9) Every number as the code's but the sides' starts, each campaign's own: TestBuildFeedbackTests.)
            foreach (System.Reflection.FieldInfo field in typeof(WarWillDefinition).GetFields().Where(f => !f.IsLiteral && f.Name != "starts"))
            {
                Assert.True(block[field.Name] != null, $"{id}: \"{field.Name}\" in the block");
                Assert.True(Equals(field.GetValue(loaded), field.GetValue(defaults)), $"{id}: {field.Name} {field.GetValue(loaded)}, the code's {field.GetValue(defaults)}");
            }
        }
    }

    // A landing whose base another landing of its side took is done, not beaten: sunk later on its way home, nothing.
    public static void ALandingWhoseBaseFellToAnotherCostsNothing()
    {
        CampaignSim sim = Sim();
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = DateTime.MaxValue;
        TaskForce landing = sim.State.TaskForces.First(t => t.SideId == "red" && t.Convoy == null);
        ai.Tasks.RemoveAll(t => t.MoverId == landing.Id);
        var task = new InvasionTask { MoverId = landing.Id, BaseId = "sasebo" };
        ai.Tasks.Add(task);
        sim.State.BaseOwner["sasebo"] = "red";
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(task.WarWillCounted && Changes(sim, "red", WarWillCause.Landing).Count == 0, "settled, no charge");
        sim.State.TaskForces.Remove(landing);
        ai.NextPlan = sim.State.Now;
        for (int i = 0; i < 3; i++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(1));
        }
        Assert.True(Changes(sim, "red", WarWillCause.Landing).Count == 0, "sunk on its way home: still nothing");
    }

    // (No points deducted if the AI retargets its invasion) A landing at sea called back to retake a port lost (Commander.Recall)
    // costs nothing, then or if sunk after; the new landing on the lost port is judged by its own outcome.
    public static void ALandingCalledBackToRetakeAPortCostsNothing()
    {
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.ground.lift["wp_bdk_ropucha"] = 2;
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog, new StartOptions { NewRules = true }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.TaskForces.RemoveAll(t => t.AtSea || t.Name == "Amphibious Group" || t.SideId == "red" && t.PortId == "cam_ranh");
        BaseDefinition camRanh = sim.State.Definition.Base("cam_ranh");
        TaskForce Group(string name, GeoPoint? at, params string[] units)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "red", Nation = camRanh.nation, PortId = "cam_ranh", Position = sim.State.Position(camRanh), InPortSince = sim.State.Now };
            foreach (string unit in units)
            {
                var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}", HomeId = "cam_ranh" };
                Logistics.Fill(ship, sim.Catalog.Ship(unit));
                group.Ships.Add(ship);
            }
            group.SpeedKnots = Logistics.SpeedOf(group, sim.Catalog);
            if (at is GeoPoint point)
            {
                group.PortId = null;
                group.SailedFrom = "cam_ranh";
                group.SailedAt = sim.State.Now;
                group.Position = point;
            }
            sim.State.TaskForces.Add(group);
            return group;
        }
        Group("Escort Group", null, Enumerable.Repeat("wp_skr_krivak1", 5).ToArray());
        TaskForce landing = Group("Landing Group", GeoPoint.Offset(sim.State.Position(camRanh), 90, 100), "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        SideAiState ai = sim.AI.Memory("red");
        var guam = new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "guam", Since = sim.State.Now };
        ai.Tasks.Add(guam);
        sim.State.BaseOwner["yulin"] = "blue";
        ai.NextPlan = sim.State.Now;
        TestWorld.Pass(sim);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(guam.Homeward && sim.State.Messages.Any(m => m.SideId == "red" && m.Text.Contains("breaks off its landing")), "(called back)");
        Assert.True(guam.WarWillCounted && Changes(sim, "red", WarWillCause.Landing).Count == 0, "called back: settled, no charge");
        sim.State.TaskForces.Remove(landing);
        ai.NextPlan = sim.State.Now;
        TestWorld.Pass(sim);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(Changes(sim, "red", WarWillCause.Landing).Count == 0, "sunk after: still nothing");
    }

    // Enemy aircraft lost to fuel as a battle's result is applied are named on its report ("The enemy lost N aircraft
    // to fuel after the battle"): known to us; run dry anywhere else, not.
    public static void AircraftLostToFuelAfterABattleAreKnown()
    {
        CampaignSim sim = Sim();
        var flight = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = "sov_mig-23", Position = new GeoPoint(40, 135) };
        CampaignLogs.Begin(sim.State, "Battle");
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 10, "Ran out of fuel");
        CampaignLogs.End(sim.State);
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 10, "Ran out of fuel");
        List<WarWillChange> lost = Changes(sim, "red", WarWillCause.Losses);
        Assert.True(lost.Count == 2 && lost[0].Known && lost[0].CauseFor("blue") == "Ran out of fuel: 10 aircraft lost" && !lost[1].Known,
                    string.Join(" | ", lost.Select(c => $"{c.Known} {c.CauseFor("blue")}")));
    }
}
