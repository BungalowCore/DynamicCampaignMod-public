using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 3) The clear bugs the auto-resolve investigation found,
// each with the test that reproduces it: what the investigation measured (ArInvestigationTests, branch ar-investigate)
// now held to what the fix gives. On the game's own unit data where a real unit shows the bug (SnapshotCatalog, the 1985 snapshot), on the
// test catalogue where a rule is easier to isolate; 40 seeds a battle unless said.
internal static class AutoResolveStep3Tests
{
    private const string B = "blue", R = "red";
    private const int Seeds = 40;

    private static List<AutoResolve.Outcome> Fights(BattlePlan plan, IUnitCatalog catalog, int firstBand = 0, int bands = AutoResolve.Rounds, bool launch = true,
                                                    int seeds = Seeds, bool fightToEnd = false) =>
        Enumerable.Range(0, seeds).Select(seed => AutoResolve.Resolve(plan, catalog, seed, firstBand: firstBand, bands: bands, launch: launch, fightToEnd: fightToEnd)).ToList();

    private static int Fired(AutoResolve.Outcome o, string tag, string ammo) =>
        o.Fired.TryGetValue(tag, out Dictionary<string, int> f) && f.TryGetValue(ammo, out int n) ? n : 0;

    private static int Fired(AutoResolve.Outcome o, string tag, Func<string, bool> which) =>
        o.Fired.TryGetValue(tag, out Dictionary<string, int> f) ? f.Where(a => which(a.Key)).Sum(a => a.Value) : 0;

    // --- 1. Report 3: "one launcher with one missile damages three ships" ------------------------------------------------------

    // A coastal battery fires what its file carries (WeaponExchange.BatteryMissiles): a Redut's one SS-N-3B (248 nm, Power 95), a Rubezh's
    // four SS-N-2C, never the six generic 50 nm missiles of Power 40 its rating made (before: two of three Knox hurt in 34 % of battles by
    // one Redut that can't be shot back at, C2_RedutSpread). Against three Knox, a Redut hurts one ship at most in every battle; a battery
    // whose file can't be read still fights with the rating's missiles.
    public static void CoastalBatteriesFireWhatTheirFileCarries()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        Assert.True(WeaponExchange.BatteryMissiles(catalog, "wp_asc_redut").SequenceEqual(new Dictionary<string, int> { ["wp_ss-n-3b"] = 1 })
                    && WeaponExchange.BatteryMissiles(catalog, "wp_asc_rubezh").SequenceEqual(new Dictionary<string, int> { ["wp_ss-n-2c"] = 4 })
                    && WeaponExchange.BatteryMissiles(catalog, "pla_hy-2_launcher").SequenceEqual(new Dictionary<string, int> { ["plan_hy-2"] = 4 }),
            "the batteries' files: Redut 1 SS-N-3B, Rubezh 4 SS-N-2C, HY-2 site 4 HY-2");
        Assert.True(WeaponExchange.BatteryMissiles(catalog, "usa_spa_m110a1").Count == 0 && WeaponExchange.BatteryMissiles(catalog, "wp_sam_site_sa-3").Count == 0,
            "(no anti-ship missile in a howitzer's or a SAM site's file)");

        BattlePlan redut = new PlanBuilder(catalog).Land(R, "wp_asc_redut").Ships(B, "usn_ff_knox_84", 3).Plan;
        string battery = redut.Units.Single(u => u.Kind == BattleUnitKind.Land).Tag;
        List<AutoResolve.Outcome> outcomes = Fights(redut, catalog, launch: false);
        Assert.True(outcomes.All(o => Fired(o, battery, "wp_ss-n-3b") <= 1 && Fired(o, battery, "ground-ssm") == 0) && outcomes.Any(o => Fired(o, battery, "wp_ss-n-3b") == 1),
            "the Redut fires its one SS-N-3B, never a rating-made missile");
        Assert.True(outcomes.All(o => redut.Units.Count(u => u.SideId == B && (o.Destroyed.Contains(u.Tag) || o.Damage.ContainsKey(u.Tag))) <= 1),
            $"one missile hurts one ship at most (most hurt in a battle: {outcomes.Max(o => redut.Units.Count(u => u.SideId == B && (o.Destroyed.Contains(u.Tag) || o.Damage.ContainsKey(u.Tag))))})");

        // (Its real missile, its real minimum: an SS-N-3B not inside 23.5 nm, so not in the 12 nm band.)
        Assert.True(Fights(redut, catalog, firstBand: WeaponExchange.Band(12), launch: false).All(o => Fired(o, battery, "wp_ss-n-3b") == 0), "not inside its missile's minimum range");

        BattlePlan rubezh = new PlanBuilder(catalog).Land(R, "wp_asc_rubezh").Ships(B, "usn_ff_knox_84").Plan;
        string four = rubezh.Units.Single(u => u.Kind == BattleUnitKind.Land).Tag;
        Assert.True(Fights(rubezh, catalog, launch: false).All(o => Fired(o, four, "wp_ss-n-2c") <= 4 && Fired(o, four, "ground-ssm") == 0), "a Rubezh: four SS-N-2C at most");

        // A battery the catalogue doesn't know (its file not read): its rating's missiles, as before.
        var unknown = new BattleUnit { Tag = "unknown", SideId = R, UnitIni = "wp_asc_unknown", Kind = BattleUnitKind.Land, BaseId = "test" };
        BattlePlan fallback = new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84").With(p => p.Units.Add(unknown)).Plan;
        Assert.True(Fights(fallback, catalog, firstBand: WeaponExchange.Band(40), launch: false).Any(o => Fired(o, "unknown", "ground-ssm") > 0), "a file that can't be read: the rating's missiles");
    }

    // (Coastal missiles are used up across battles and reload in 1 day from the base's stocks.) What a base's
    // batteries fire stays fired (CampaignState.BatteryReloads): the next battle's battery of that type comes in short of it (Battles puts
    // it on BattleUnit.LandSpent, the exchange arms it so); one destroyed isn't kept. A day after, they reload from their place's anti-ship
    // missiles in stock, or wait for them; a base taken drops what its old holder's batteries had to reload. An older save has none: full.
    public static void BatteryMissilesAreUsedUpAndReloadFromStock()
    {
        CampaignSim sim = BaseDefenceTests.World();
        IUnitCatalog catalog = sim.Catalog;
        BaseDefinition fuzhou = sim.State.Base("fuzhou");
        List<string> units = sim.Invasions.DefendersOf(fuzhou);
        int first = units.IndexOf("pla_hy-2_launcher");
        Assert.True(first >= 0 && sim.Invasions.Batteries(fuzhou) > 0, $"(Fuzhou's batteries: {string.Join(", ", units)})");
        int full = WeaponExchange.BatteryMissiles(catalog, "pla_hy-2_launcher")["ssm"];

        BattlePlan fought = new BattlePlan { Engagement = new Engagement { Id = 9601, Point = sim.State.Position(fuzhou), PlayerSideId = B, EnemySideId = R } };
        fought.Units.Add(new BattleUnit { Tag = "hy2", SideId = R, UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, BaseId = "fuzhou" });
        fought.Units.Add(new BattleUnit { Tag = "lost", SideId = R, UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, BaseId = "fuzhou" });
        var fired = new Dictionary<string, Dictionary<string, int>> { ["hy2"] = new Dictionary<string, int> { ["ssm"] = 5 }, ["lost"] = new Dictionary<string, int> { ["ssm"] = 8 } };
        sim.Invasions.SpendBatteries(fought, new HashSet<string> { "lost" }, fired);
        BatteryReload entry = sim.State.BatteryReloads.SingleOrDefault();
        Assert.True(entry != null && entry.Spent == 5 && entry.SideId == R && entry.UnitIni == "pla_hy-2_launcher" && entry.Ammo == "ssm"
                    && entry.Due == sim.State.Now.AddHours(Invasions.BatteryReloadHours), "the survivor's 5 kept, due in a day; the destroyed one's not");

        List<Dictionary<string, int>> spent = sim.Invasions.BatterySpent(fuzhou, units);
        Assert.True(spent[first] != null && spent[first]["ssm"] == 5 && spent.Where((s, i) => i != first).All(s => s == null), "the first of that type comes in short of them");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Offset(sim.State.Position(fuzhou), 90, 10), At = sim.State.Now, PlayerSideId = B, EnemySideId = R };
        BattlePlan next = sim.Battles.Plan(engagement, new Deployment());
        List<BattleUnit> ashore = next.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "fuzhou" && u.UnitIni == "pla_hy-2_launcher").ToList();
        Assert.True(ashore.Count > 0 && ashore[0].LandSpent?["ssm"] == 5 && ashore.Skip(1).All(u => u.LandSpent == null),
            $"the next battle's plan has it short ({string.Join(", ", ashore.Select(u => u.LandSpent == null ? "full" : u.LandSpent["ssm"].ToString()))})");
        Assert.True(ashore[0].LandAboard?["ssm"] == full - 5 && ashore.Skip(1).All(u => u.LandAboard?["ssm"] == full) && ashore.All(u => u.LandMissileNm == catalog.Weapon("ssm").RangeNm && !u.LandDry),
            "what it has aboard, for a played battle's mission; its reach by its missile");

        // A played battle: the mission loads it short (its weapon system's section, as a ship's).
        var stores = new BatteryStores();
        string mission = System.IO.File.ReadAllText(DynamicCampaignMod.Game.Battle.MissionWriter.Write(next, "step 3",
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcm-tests", "battles"), stores, new List<string>()));
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(mission, $@"\[Taskforce\dLandUnit\d+_WeaponSystem1\]\r?\nAmmunition1_Count={full - 5}\r?\n"),
            "the mission writes the battery's magazine short");

        // Leaving a played battle: a battery reaches ships by its missile (a Redut's 248 nm), not by MissileRangeNm's 50.
        var redut = new BattleUnit { Tag = "redut", SideId = R, UnitIni = "wp_asc_redut", Kind = BattleUnitKind.Land, Position = new GeoPoint(43, 132), LandMissileNm = 248 };
        var ship = new BattleUnit { Tag = "ship", SideId = B, UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship };
        var alive = new Dictionary<string, GeoPoint> { ["ship"] = GeoPoint.Offset(redut.Position, 180, 100) };
        Assert.True(BattleExit.Threat(redut, redut.Position, new[] { ship }, alive), "100 nm off: within the Redut's reach");
        redut.LandMissileNm = 0;
        Assert.True(!BattleExit.Threat(redut, redut.Position, new[] { ship }, alive), "(by its kind, 50 nm, it wasn't)");
        // An empty battery holds nothing: one that has fired its one missile in the battle (the readback's Fired:
        // BattleExit.Dry, from any entry point that reads the battle) no longer reaches the ship 100 nm off, nor one 30 nm off.
        redut.LandMissileNm = 248;
        redut.LandAboard = new Dictionary<string, int> { ["wp_ss-n-3b"] = 1 };
        var leaving = new BattlePlan { Engagement = new Engagement { Id = 9603, Point = redut.Position, PlayerSideId = B, EnemySideId = R } };
        leaving.Units.Add(redut);
        leaving.Units.Add(ship);
        var at = new Dictionary<string, GeoPoint> { ["redut"] = redut.Position, ["ship"] = alive["ship"] };
        BattleExit.Engaged(leaving, new BattleExit.Readback { Hours = 1, Alive = at });
        Assert.True(!redut.LandDry && BattleExit.Threat(redut, redut.Position, new[] { ship }, alive), "(nothing fired yet: it still reaches)");
        BattleExit.Engaged(leaving, new BattleExit.Readback { Hours = 1, Alive = at,
                                                               Fired = new Dictionary<string, Dictionary<string, int>> { ["redut"] = new Dictionary<string, int> { ["wp_ss-n-3b"] = 1 } } });
        alive["ship"] = GeoPoint.Offset(redut.Position, 180, 30);
        Assert.True(redut.LandDry && !BattleExit.Threat(redut, redut.Position, new[] { ship }, alive), "its one missile fired: it reaches no ship");

        // In the exchange: three left of eight.
        var shortOne = new BattleUnit { Tag = "short", SideId = R, UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, BaseId = "fuzhou", LandSpent = new Dictionary<string, int> { ["ssm"] = 5 } };
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9602, PlayerSideId = B, EnemySideId = R } };
        plan.Units.Add(shortOne);
        for (int i = 0; i < 4; i++)
        {
            var hull = new Hull { Id = 9700 + i, UnitIni = "wp_bpk_kara", Name = $"Kara {i}" };
            Logistics.Fill(hull, catalog.Ship(hull.UnitIni));
            plan.Units.Add(new BattleUnit { Tag = $"ship{i}", SideId = B, UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, Hull = hull });
        }
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, firstBand: WeaponExchange.Band(40), launch: false);
        Assert.True(outcomes.All(o => Fired(o, "short", "ssm") <= full - 5) && outcomes.Any(o => Fired(o, "short", "ssm") == full - 5),
            $"it fires the {full - 5} it has left at most");

        // Reload: not before a day; then from the place's stock of anti-ship missiles, or not at all without them.
        string antiShip = SupplyClasses.Key(SupplyClass.AntiShip);
        List<BaseStock> stocks = sim.Invasions.Place(fuzhou).Select(x => sim.State.StockOf(x.id)).ToList();
        foreach (BaseStock stock in stocks)
            stock.Ammo[antiShip] = 0;
        sim.State.Now = sim.State.Now.AddHours(Invasions.BatteryReloadHours - 1);
        sim.Invasions.Update();
        Assert.True(sim.State.BatteryReloads.Single().Spent == 5, "not before a day");
        sim.State.Now = sim.State.Now.AddHours(2);
        sim.Invasions.Update();
        Assert.True(sim.State.BatteryReloads.Single().Spent == 5 && sim.State.BatteryReloads.Single().Told, "no anti-ship missiles in stock: it can't reload");
        sim.State.StockOf("fuzhou").Add(antiShip, 3);
        sim.Invasions.Update();
        Assert.True(sim.State.BatteryReloads.Single().Spent == 2 && sim.State.StockOf("fuzhou").AmmoOf(antiShip) == 0, "three come in: three reloaded");
        sim.State.StockOf("fuzhou").Add(antiShip, 10);
        sim.Invasions.Update();
        Assert.True(sim.State.BatteryReloads.Count == 0 && sim.State.StockOf("fuzhou").AmmoOf(antiShip) == 8, "the rest reloaded from the stock, the battery full again");

        // A battery that fired all it had comes into the next battle dry: no reach, none to hold a battle open.
        sim.Invasions.SpendBatteries(fought, new HashSet<string>(), new Dictionary<string, Dictionary<string, int>> { ["hy2"] = new Dictionary<string, int> { ["ssm"] = full } });
        BattleUnit dry = sim.Battles.Plan(new Engagement { Id = sim.State.NextId(), Point = engagement.Point, At = sim.State.Now, PlayerSideId = B, EnemySideId = R }, new Deployment())
            .Units.First(u => u.Kind == BattleUnitKind.Land && u.BaseId == "fuzhou" && u.UnitIni == "pla_hy-2_launcher");
        Assert.True(dry.LandAboard["ssm"] == 0 && dry.LandDry && dry.LandMissileNm == 0 && Invasions.LandReachNm(dry).AsuwNm == 0, "an empty battery: dry, no reach");
        // A destroyed battery takes its shortfall with it (it comes back full): none of it passes to a surviving one of its type.
        var lostShort = new BattlePlan { Engagement = fought.Engagement };
        lostShort.Units.Add(new BattleUnit { Tag = "gone", SideId = R, UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, BaseId = "fuzhou",
                                             LandSpent = new Dictionary<string, int> { ["ssm"] = full } });
        sim.Invasions.SpendBatteries(lostShort, new HashSet<string> { "gone" }, new Dictionary<string, Dictionary<string, int>>());
        Assert.True(sim.State.BatteryReloads.Count == 0 && sim.Invasions.BatterySpent(fuzhou, units).All(s => s == null), "destroyed: its shortfall gone with it");

        // A base taken: its old holder's batteries' missiles to reload are dropped (the captor's stand full).
        sim.Invasions.SpendBatteries(fought, new HashSet<string>(), fired);
        Assert.True(sim.State.BatteryReloads.Count == 1, "(spent again)");
        sim.Invasions.Capture(fuzhou, B, new List<GroundUnit>());
        Assert.True(sim.State.BatteryReloads.Count == 0, "taken: dropped");

        // Kept through a save. ((Rework P1) The 0.22.1 save's "none" went with the saves from before the enemy rework: refused now.)
        sim.State.BatteryReloads.Add(new BatteryReload { BaseId = "vladivostok", SideId = R, UnitIni = "wp_asc_rubezh", Ammo = "ssm", Spent = 3, Due = sim.State.Now });
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "step 3", CampaignTime = sim.State.Now,
                                               PlayerSideId = sim.State.PlayerSideId };
        CampaignState again = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(again?.BatteryReloads.SingleOrDefault() is BatteryReload kept && kept.Spent == 3 && kept.UnitIni == "wp_asc_rubezh" && kept.Due == sim.State.Now, $"kept through a save ({refused})");
    }

    // --- 2. Report 4a: "convoy frigates kill what they shouldn't reach" -------------------------------------------------------------

    // A ship's anti-submarine weapons only in the bands they reach: two Knox (1984: ASROC 6 nm, Mk 46 Mod 5 8 nm) fire nothing at a
    // Victor III in the 12 nm band (before: "reaches 3 nm" was the check, and they killed it in 40 % of battles there,
    // D2_WhereTheSubmarineDies); in the 3 nm band they do. A Udaloy's RBU-6000 (exactly 3 nm) likewise waits for the 3 nm band.
    public static void AswWeaponsOnlyInTheBandsTheyReach()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84", 2).Ships(R, "wp_ssn_victor3").Plan;
        bool Asw(string ammo) => catalog.Weapon(ammo).Asw && !catalog.Weapon(ammo).Missile && catalog.Weapon(ammo).Category != AmmoCategory.Gun;
        List<BattleUnit> knoxes = plan.Units.Where(u => u.SideId == B).ToList();
        List<AutoResolve.Outcome> at12 = Fights(plan, catalog, firstBand: WeaponExchange.Band(12), bands: 1, launch: false);
        Assert.True(at12.All(o => knoxes.Sum(k => Fired(o, k.Tag, Asw)) == 0 && !o.Destroyed.Contains(plan.Units.Single(u => u.SideId == R).Tag)),
            "12 nm: no ASROC nor Mk 46 fired, the Victor never killed by them");
        Assert.True(Fights(plan, catalog, firstBand: WeaponExchange.Band(3), bands: 1, launch: false).Any(o => knoxes.Sum(k => Fired(o, k.Tag, Asw)) > 0), "3 nm: they fire");

        // (Its SS-N-14s and SET-65s spent: they go first, the longest-ranged.)
        BattlePlan udaloy = new PlanBuilder(catalog).Ships(R, "wp_bpk_udaloy", 1, h => { h.Ammo["wp_ss-n-14b"] = 0; h.Ammo["wp_set-65"] = 0; }).Ships(B, "usn_ssn_los_angeles").Plan;
        string hunter = udaloy.Units.Single(u => u.SideId == R).Tag;
        Assert.True(Fights(udaloy, catalog, firstBand: WeaponExchange.Band(12), bands: 1, launch: false).All(o => Fired(o, hunter, "wp_rgb-60") == 0), "an RBU-6000 (3 nm) not at 12 nm");
        Assert.True(Fights(udaloy, catalog, firstBand: WeaponExchange.Band(3), bands: 1, launch: false).Any(o => Fired(o, hunter, "wp_rgb-60") > 0), "but close in");
    }

    // --- 3. Report 2: "an F-14 can't kill a Tu-142" ----------------------------------------------------------------------------------

    // An aircraft enemy fighters are on stays in the fight: a Tu-142M with nothing to do (no submarine about), two F-14As coming from
    // 200 nm (a band late). Before, the Bear went home after the first band and the F-14s never met it (0 %, B2_LateF14VsTu142); now it is
    // shot down in most battles. With the F-14s there from the start, they keep shooting at the lone Bear until it is down or they are
    // dry: in no battle does it escape while they have missiles that reach (A1: 88.6 % before).
    public static void AircraftChasedByFightersStayInTheFight()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var point = new GeoPoint(30, 140);
        BattlePlan Late(double nm)
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = 9610, Point = point, PlayerSideId = B, EnemySideId = R } };
            // (The Bear shadows our Spruance, B2's set-up: in the fight from the first band; her SAMs don't fire at it until step 6.)
            plan.Units.Add(new BattleUnit { Tag = "spruance", SideId = B, UnitIni = "usn_dd_spruance", Kind = BattleUnitKind.Ship, Position = point });
            plan.Units.Add(new BattleUnit { Tag = "bear", SideId = R, UnitIni = "wp_tu-142m", Kind = BattleUnitKind.Aircraft, LoadoutName = "ASW", Position = point });
            for (int i = 0; i < 2; i++)
                plan.Units.Add(new BattleUnit { Tag = $"tomcat{i}", SideId = B, UnitIni = "usn_f-14a", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAirLongRange",
                                                Position = GeoPoint.Offset(point, 180, nm) });
            return plan;
        }
        BattlePlan late = Late(200);
        Assert.True(Fights(late, catalog, bands: 1, launch: false).All(o => !o.Fired.Keys.Any(t => t.StartsWith("tomcat"))), "(200 nm off: the F-14s a band late)");
        List<AutoResolve.Outcome> outcomes = Fights(late, catalog, launch: false);
        double killed = outcomes.Count(o => o.Destroyed.Contains("bear")) / (double)outcomes.Count;
        Assert.True(killed >= 0.6, $"the Bear waits for them and is shot down in {killed:P0} of battles (0 % before)");

        BattlePlan near = new PlanBuilder(catalog).Aircraft(B, "usn_f-14a", 2, "AirToAirLongRange").Aircraft(R, "wp_tu-142m", 1, "ASW").Plan;
        string bear = near.Units.Single(u => u.SideId == R).Tag;
        List<BattleUnit> tomcats = near.Units.Where(u => u.SideId == B).ToList();
        List<AutoResolve.Outcome> there = Fights(near, catalog, seeds: 200);
        Assert.True(there.All(o => o.Destroyed.Contains(bear) || tomcats.All(t => Fired(o, t.Tag, w => catalog.Weapon(w).Aaw) == catalog.Aircraft("usn_f-14a").Loadout("AirToAirLongRange").Weapons.Values.Sum())),
            "the Bear escapes only from F-14s that have fired everything");
        Assert.True(there.Count(o => o.Destroyed.Contains(bear)) >= 190, $"shot down in {there.Count(o => o.Destroyed.Contains(bear))} of 200 (177 before)");
    }

    // --- 4. D7: air-to-air missiles ignore the band's range ------------------------------------------------------------------------

    // An F-4E pair (4 AIM-7F of 38 nm, 4 AIM-9P) and a MiG-23MLD pair (AA-7C 27 nm, AA-8 6.5 nm) at 40 nm: nothing reaches, nothing is
    // fired; at 12 nm the Sparrows and AA-7s, never a Sidewinder or an AA-8 (A2: AIM-9 and AA-8 fired before the close band:
    // 0 %). An F-14's Phoenix (110 nm) fires at 100 nm.
    public static void AirToAirMissilesOnlyInTheBandsTheyReach()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Aircraft(B, "usaf_f-4e", 2, "AirToAir").Aircraft(R, "wp_mig-23mld", 2, "AirToAir").Plan;
        bool Aam(string ammo) => catalog.Weapon(ammo).Aaw && catalog.Weapon(ammo).Missile;
        Assert.True(Fights(plan, catalog, firstBand: WeaponExchange.Band(40), bands: 1).All(o => plan.Units.Sum(u => Fired(o, u.Tag, Aam)) == 0), "40 nm: none fired");
        List<AutoResolve.Outcome> at12 = Fights(plan, catalog, firstBand: WeaponExchange.Band(12), bands: 1);
        Assert.True(at12.All(o => plan.Units.All(u => Fired(o, u.Tag, w => Aam(w) && catalog.Weapon(w).RangeNm < 12) == 0))
                    && at12.Any(o => plan.Units.Sum(u => Fired(o, u.Tag, Aam)) > 0), "12 nm: the Sparrows and AA-7s only");
        // ((0.26, auto-resolve step 5) With an E-2C's track: a fighter's own radar sees 50 nm, the map's, A1.)
        BattlePlan phoenix = new PlanBuilder(catalog).Aircraft(B, "usn_f-14a", 2, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW").Aircraft(R, "wp_tu-142m", 1, "ASW").Plan;
        Assert.True(Fights(phoenix, catalog, bands: 1).All(o => phoenix.Units.Where(u => u.SideId == B).All(u => Fired(o, u.Tag, w => Aam(w) && catalog.Weapon(w).RangeNm < 100) == 0))
                    && Fights(phoenix, catalog, bands: 1).Any(o => phoenix.Units.Sum(u => Fired(o, u.Tag, Aam)) > 0), "100 nm: only the Phoenix");
    }

    // --- 5. D1: a striker released at its shortest-ranged weapon ---------------------------------------------------------------------

    // Four A-6Es in the game's AntiShip loadout (2 Harpoons, 4 Rockeyes) against two Kresta I and a Kresta II: the Harpoons go from their
    // own release point (52 nm), beyond the Krestas' SAMs; the Rockeyes never, the Krestas still fighting back, so the A-6Es go home with
    // them (before, they all flew over the target with their Harpoons: 3.17 of 4 lost against a Sovremenny and an Udaloy, A3). Against
    // unarmed freighters the Rockeyes go in.
    public static void MixedLoadsReleaseTheirStandOffMissilesFirst()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Aircraft(B, "usn_a-6e", 4, "AntiShip").Ships(R, "wp_rkr_kresta1", 2).Ships(R, "wp_bpk_kresta2").Plan;
        List<BattleUnit> intruders = plan.Units.Where(u => u.SideId == B).ToList();
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, launch: false);
        Assert.True(outcomes.All(o => intruders.All(a => Fired(o, a.Tag, "usn_rockeye") == 0)), "no Rockeye over a Kresta that fights back");
        Assert.True(outcomes.All(o => intruders.All(a => o.Destroyed.Contains(a.Tag) || Fired(o, a.Tag, "usn_agm-84c") == 2)), "every A-6E that lives let its Harpoons go");
        double lost = outcomes.Average(o => intruders.Count(a => o.Destroyed.Contains(a.Tag)));
        Assert.True(lost < 0.5, $"{lost:0.00} A-6Es lost a battle (3.17 before against a Sovremenny group)");

        BattlePlan freighters = new PlanBuilder(catalog).Aircraft(B, "usn_a-6e", 2, "AntiShip").Ships(R, "civ_ms_freighter_a", 2).Plan;
        Assert.True(Fights(freighters, catalog, launch: false).Any(o => freighters.Units.Where(u => u.SideId == B).Any(a => Fired(o, a.Tag, "usn_rockeye") > 0)),
            "over freighters that can't fight back, the Rockeyes go in");
    }

    // --- 6. D2: helicopters strike ships instead of hunting submarines ---------------------------------------------------------------

    // (Helicopters hunt submarines first and never bomb warships; helicopters with anti-ship missiles may still fire
    // them.) A Ka-27 (ASW, Strike: 6 FAB-250) flies its ASW loadout with an enemy submarine about, ships or not, and nothing against ships
    // alone (before: the FAB-250 strike, A4_HelicoptersStrikeShips). A Ka-27 flight sent with its Strike loadout drops no bomb on a ship.
    // A helicopter whose anti-ship loadout carries missiles flies it against ships.
    public static void HelicoptersHuntSubmarinesAndNeverBombShips()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        AircraftSpec ka27 = catalog.Aircraft("wp_ka-27");
        Assert.True(ka27.Helicopter, "(a helicopter)");
        Assert.True(WeaponExchange.AirWingLoadout(ka27, false, true, true, catalog: catalog)?.Name == "ASW", "ships and a submarine: it hunts the submarine");
        Assert.True(WeaponExchange.AirWingLoadout(ka27, false, true, false, catalog: catalog) == null, "ships alone: it stays aboard, its bombs never at a warship");
        Assert.True(WeaponExchange.AirWingLoadout(ka27, false, true, false)?.Name == "Strike", "(without a catalogue, the battle AI's reach estimate, as before)");

        BattlePlan plan = new PlanBuilder(catalog).Aircraft(R, "wp_ka-27", 2, "Strike").Ships(B, "usn_ffg_oliver_hazard_perry").Plan;
        Assert.True(Fights(plan, catalog, launch: false).All(o => plan.Units.Where(u => u.SideId == R).All(u => Fired(o, u.Tag, "wp_fab-250") == 0)), "no FAB-250 at the Perry");

        FixedCatalog.ExtraLoadouts = ini => ini.Contains("sh-60")
            ? new[] { new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 60, Weapons = { ["asm"] = 2 }, FuelKg = 2000 } }
            : new LoadoutSpec[0];
        try
        {
            var fixedCatalog = new FixedCatalog();
            AircraftSpec seahawk = fixedCatalog.Aircraft("usn_sh-60b");
            Assert.True(seahawk.Helicopter && WeaponExchange.AirWingLoadout(seahawk, false, true, false, catalog: fixedCatalog)?.Name == "AntiShip",
                "a helicopter with anti-ship missiles flies them against ships");
            BattlePlan missiles = new BattlePlan { Engagement = new Engagement { Id = 9620, PlayerSideId = B, EnemySideId = R } };
            missiles.Units.Add(new BattleUnit { Tag = "seahawk", SideId = B, UnitIni = "usn_sh-60b", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip" });
            missiles.Units.Add(new BattleUnit { Tag = "target", SideId = R, UnitIni = "wp_skr_krivak1", Kind = BattleUnitKind.Ship });
            Assert.True(Fights(missiles, fixedCatalog, launch: false).All(o => Fired(o, "seahawk", "asm") == 2), "and fires them");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // --- 7. D4: one SAM budget used twice a band -------------------------------------------------------------------------------------

    // A Knox of the test catalogue (2 SAM channels: 4 shots a band) meets four Tu-16s bombing over her and eight missiles from two ships in
    // the same band (40 nm): the bombers draw on her SAMs first, the missiles get what is left. She fires 4 SAMs at most in the band (up to
    // 8 before: a fresh budget for each).
    public static void OneSamBudgetABand()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            var catalog = new FixedCatalog();
            var plan = new BattlePlan { Engagement = new Engagement { Id = 9630, PlayerSideId = B, EnemySideId = R } };
            var hull = new Hull { Id = 9631, UnitIni = "usn_ff_knox", Name = "Knox" };
            Logistics.Fill(hull, catalog.Ship(hull.UnitIni));
            // ((0.26, auto-resolve step 5) Radiating: in EMCON she would open fire from silence and hold the raid off for the band.)
            plan.Units.Add(new BattleUnit { Tag = "knox", SideId = B, UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, Hull = hull, Silent = false });
            for (int i = 0; i < 4; i++)
                plan.Units.Add(new BattleUnit { Tag = $"badger{i}", SideId = R, UnitIni = "wp_tu-16k", Kind = BattleUnitKind.Aircraft, LoadoutName = "StrikeHeavy" });
            for (int i = 0; i < 2; i++)
                plan.Units.Add(new BattleUnit { Tag = $"krivak{i}", SideId = R, UnitIni = "wp_skr_krivak1", Kind = BattleUnitKind.Ship });
            int budget = WeaponExchange.SamChannelsOf(catalog.Ship("usn_ff_knox"), catalog) * WeaponExchange.SamShotsPerChannel;
            List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, firstBand: WeaponExchange.Band(40), bands: 1, launch: false);
            // ((0.26, auto-resolve step 6) The Krivaks hold their fire when the Badgers' bombs are expected to cripple her (the commander's
            // fire spread): they fire in the runs the bombs fall wide, not in all.)
            Assert.True(outcomes.All(o => Fired(o, "knox", "sam") <= budget) && outcomes.Any(o => Fired(o, "knox", "sam") == budget)
                        && outcomes.Any(o => plan.Units.Where(u => u.Tag.StartsWith("krivak")).Sum(u => Fired(o, u.Tag, "ssm")) > 0),
                $"her SAMs a band: {budget} at most, raiders and missiles together (most: {outcomes.Max(o => Fired(o, "knox", "sam"))})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // --- 8. D5: what destroyed units fired isn't counted -----------------------------------------------------------------------------

    // A Knox of the test catalogue against three Kirovs: in the battles she is sunk, what she fired is in Outcome.Fired too (before, only
    // the survivors'). Applied, the stocks are charged for the survivors only (an F-15 lost brings nothing back, the other its unfired
    // missiles; a ship sunk is gone with her magazine), and "Our ships fired" counts the sunk ship's rounds.
    public static void WhatTheLostFiredIsCounted()
    {
        var catalog = new FixedCatalog();
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9640, PlayerSideId = B, EnemySideId = R } };
        var knox = new Hull { Id = 9641, UnitIni = "usn_ff_knox", Name = "Knox" };
        Logistics.Fill(knox, catalog.Ship(knox.UnitIni));
        plan.Units.Add(new BattleUnit { Tag = "knox", SideId = B, UnitIni = knox.UnitIni, Kind = BattleUnitKind.Ship, Hull = knox });
        for (int i = 0; i < 3; i++)
            plan.Units.Add(new BattleUnit { Tag = $"kirov{i}", SideId = R, UnitIni = "wp_rkr_kirov", Kind = BattleUnitKind.Ship });
        // ((0.26, auto-resolve step 7) Fighting to the end: outmatched, she would break off after the first band, unsunk.)
        List<AutoResolve.Outcome> sunk = Fights(plan, catalog, launch: false, fightToEnd: true).Where(o => o.Destroyed.Contains("knox")).ToList();
        Assert.True(sunk.Count > 0 && sunk.All(o => Fired(o, "knox", "ssm") > 0), $"sunk in {sunk.Count} of {Seeds}: what she fired counted");

        CampaignSim sim = TestWorld.NewSim();
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 9642, Point = new GeoPoint(27.5, 125.0), PlayerSideId = B, EnemySideId = R };
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan battle = sim.Battles.Plan(engagement, deployment);
        BaseStock kadena = sim.State.StockOf("kadena");
        int aam = kadena.AmmoOf("AirToAir");
        List<BattleUnit> ships = battle.Units.Where(u => u.TaskForce == tarawa).ToList();
        List<BattleUnit> up = battle.Units.Where(u => u.Squadron == eagles).ToList();
        var fired = new Dictionary<string, Dictionary<string, int>>
        {
            [ships[0].Tag] = new Dictionary<string, int> { ["ssm"] = 4 },
            [ships[1].Tag] = new Dictionary<string, int> { ["ssm"] = 3 },
            [up[0].Tag] = new Dictionary<string, int> { ["aam"] = 1 },
            [up[1].Tag] = new Dictionary<string, int> { ["aam"] = 2 },
        };
        sim.Battles.Apply(battle, new HashSet<string> { ships[1].Tag, up[1].Tag }, 1, fired, autoResolved: true);
        Assert.True(ships[0].Hull.Ammo["ssm"] == 4, "the survivor charged its 4");
        Assert.True(kadena.AmmoOf("AirToAir") == aam - 8 + 3, $"two F-15s armed (8), the lost one brings nothing back, the other its 3: {kadena.AmmoOf("AirToAir")}");
        Assert.True(sim.State.Messages.Any(m => m.Text == "Our ships fired 7 ssm."), "the report counts the sunk ship's 3 too");
    }

    // --- 9. D6: the odds window leaves out carrier aircraft losses -------------------------------------------------------------------

    // Kitty Hawk with eight F-14As aboard (the test catalogue's, their missiles reaching every band) against eight MiG-23s: the expected
    // loss counts her aircraft shot down, at their value (before: only ships destroyed or damaged, so a strike that lost about 9 aircraft
    // looked cheap), and her side's force counts the aircraft aboard.
    public static void TheOddsCountCarrierAircraftLost()
    {
        var catalog = new LongAamCatalog(new WingCatalog());
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9650, PlayerSideId = B, EnemySideId = R } };
        plan.Units.Add(new BattleUnit { Tag = "hawk", SideId = B, UnitIni = "usn_cv_kitty_hawk", Kind = BattleUnitKind.Ship });
        for (int i = 0; i < 8; i++)
            plan.Units.Add(new BattleUnit { Tag = $"mig{i}", SideId = R, UnitIni = "wp_mig-23mld", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir" });
        AutoResolve.Estimate estimate = AutoResolve.EstimateOf(plan, catalog, 3);
        double tomcat = Scoring.AircraftValue(catalog.Aircraft("usn_f-14a"));
        double wingLost = 0, shipLost = 0;
        double hawk = AutoResolve.RatingOf(catalog, plan.Units[0]).Value;
        for (int run = 0; run < AutoResolve.EstimateRuns; run++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, catalog, unchecked(3 * 31 + run + 1));
            wingLost += o.AirWingLost.Count(l => l.SideId == B) * tomcat / AutoResolve.EstimateRuns;
            shipLost += (o.Destroyed.Contains("hawk") ? hawk : o.Damage.TryGetValue("hawk", out double d) ? hawk * d : 0) / AutoResolve.EstimateRuns;
        }
        AutoResolve.SideEstimate ours = estimate.Sides[B];
        Assert.True(wingLost > 0 && Math.Abs(ours.ExpectedLoss - (shipLost + wingLost)) < 1e-6,
            $"our expected loss {ours.ExpectedLoss:0.0}: the carrier's {shipLost:0.0} and her F-14s' {wingLost:0.0}");
        Assert.True(Math.Abs(ours.Value - (hawk + 8 * tomcat)) < 1e-6 && Math.Abs(AutoResolve.WingValue(catalog, plan.Units[0]) - 8 * tomcat) < 1e-6,
            $"our force: the carrier and her eight F-14s ({ours.Value:0})");
    }

    // A mission writer's stores whose "ssm" sits in a magazine, WeaponSystem1's Ammunition1 (of 8): a unit short of them gets that section
    // written with what it has aboard.
    private sealed class BatteryStores : DynamicCampaignMod.Game.Battle.MissionWriter.IShipStores
    {
        public string Loadout(string unitIni, string loadout) => null;
        public IEnumerable<(string WeaponSystem, string Key, string Value)> Depleted(string unitIni, string loadout, IReadOnlyDictionary<string, int> aboard, ShipFit fit)
        {
            if (aboard.TryGetValue("ssm", out int n) && n < 8)
                yield return ("WeaponSystem1", "Ammunition1_Count", n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        public IReadOnlyDictionary<string, string> AirWing(string unitIni, Hull hull, bool whole = false, IReadOnlyCollection<ParkedReady> ready = null) => null;
        public IReadOnlyDictionary<string, string> ShipAirGroup(string unitIni, Hull hull, string variant) => null;
        public bool PartialStrikes(string unitIni, Hull hull) => false;
        public IEnumerable<(string Key, string Value)> FlightDeck(string unitIni, Hull hull, IReadOnlyCollection<ParkedReady> ready = null) => Enumerable.Empty<(string, string)>();
        public bool Known(string unitIni) => true;
    }

    // The test catalogue with eight F-14As aboard Kitty Hawk.
    private sealed class WingCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni == "usn_cv_kitty_hawk")
                spec.AirGroup.Add(("usn_f-14a", 8));
            return spec;
        }

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            if (unitIni == "usn_f-14a")
                spec.Roles.Add("Fighter");
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // --- 10. D10: SAMs with an anti-ship mode fire at batteries ashore -----------------------------------------------------------------

    // A Perry's SM-1 (its ShoreTargetsOnly mode reads as one able to strike ashore) never at units ashore: two Perrys against T-72s and a
    // SAM site in the 12 and 3 nm bands fire no SM-1 at them (before: 19 SM-1 a battle at a Redut, C1); at a ship, close in, they may.
    public static void SamsNeverFireTheirAntiShipModeAshore()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry", 2).Land(R, "wp_mbt_t-72a", 2).Plan;
        List<BattleUnit> perrys = plan.Units.Where(u => u.SideId == B).ToList();
        Assert.True(Fights(plan, catalog, firstBand: WeaponExchange.Band(12), launch: false).All(o => perrys.Sum(p => Fired(o, p.Tag, "usn_rim-66e")) == 0), "no SM-1 at tanks ashore");
        BattlePlan ship = new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry", 2, h => h.Ammo["usn_rgm-84c"] = 0).Ships(R, "wp_skr_krivak1").Plan;
        Assert.True(Fights(ship, catalog, firstBand: WeaponExchange.Band(12), launch: false).Any(o => ship.Units.Where(u => u.SideId == B).Sum(p => Fired(o, p.Tag, "usn_rim-66e")) > 0),
            "(their Harpoons gone, at a ship close in they do)");
    }
}
