using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 6) Positions, fire rates, the commander's fire, SAMs, damage by chance and the national doctrines in the exchange,
// a test a rule: WeaponExchange.Positions.cs and
// WeaponExchange.cs. On the 1985 snapshot (SnapshotCatalog) through AutoResolve.Resolve and its event log, seeded.
internal static class AutoResolveStep6Tests
{
    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);

    // Each side's units where given: `east` nm east of Here for red's, at Here for blue's (`blue` and `red`: by tag, nm north of that).
    private static BattlePlan Placed(BattlePlan plan, double east, IReadOnlyDictionary<string, double> north = null)
    {
        foreach (BattleUnit unit in plan.Units)
        {
            GeoPoint at = unit.SideId == B ? Here : GeoPoint.Offset(Here, 90, east);
            unit.Position = north != null && north.TryGetValue(unit.Tag, out double nm) ? GeoPoint.Offset(at, 0, nm) : at;
        }
        return plan;
    }

    private static List<AutoResolve.Outcome> Fights(BattlePlan plan, IUnitCatalog catalog, int seeds, int firstBand = 0, int bands = AutoResolve.Rounds, bool launch = false,
                                                    bool fightToEnd = false) =>
        Enumerable.Range(0, seeds).Select(seed => AutoResolve.Resolve(plan, catalog, seed, firstBand: firstBand, bands: bands, launch: launch, fightToEnd: fightToEnd)).ToList();

    private static int Fired(AutoResolve.Outcome o, string tag, string ammo) => o.Fired.TryGetValue(tag, out var f) && f.TryGetValue(ammo, out int n) ? n : 0;

    private static List<LogSalvo> SalvosOf(AutoResolve.Outcome o, BattleUnit unit, LogPhase? phase = null) =>
        o.Log.UnitOf(unit.Tag) is LogUnit u ? o.Log.Salvos.Where(s => s.Shooter == u.Id && (phase == null || s.Phase == phase)).ToList() : new List<LogSalvo>();

    // --- Bands ---------------------------------------------------------------------------------------------------------------

    // (A band between 40 and 12 nm so that SS-N-14 Silex (27 nm) and ships' SM-1MR (25 nm) can fire: the standard bands are
    // 100 / 40 / 25 / 12 / 3 (plus the 200 nm opening band when its condition holds; a start at 60 nm fights 60/40/25/12/3).) Schedule: the
    // standard bands; a real start's; a start within 2 nm of a band is that band; the opening band beyond 100 nm, at 200 at most; a battle
    // fought on from a band (or with no places) the standard bands from it; `bands` counts the standard part.
    public static void TheBandsStartAtTheRealSeparation()
    {
        Assert.True(WeaponExchange.BandNm.SequenceEqual(new double[] { 100, 40, 25, 12, 3 }) && AutoResolve.Rounds == 5 && WeaponExchange.Band(12) == 3,
            "the standard bands, 25 nm added");
        List<double> S(double? nm, int first = 0, int bands = AutoResolve.Rounds, bool fixedStart = false) => WeaponExchange.Schedule(nm, first, bands, fixedStart, out _);
        Assert.True(S(60).SequenceEqual(new double[] { 60, 40, 25, 12, 3 }), $"60 nm: {string.Join("/", S(60))}");
        Assert.True(S(15).SequenceEqual(new double[] { 15, 12, 3 }) && S(41).SequenceEqual(new double[] { 40, 25, 12, 3 }) && S(101).SequenceEqual(WeaponExchange.BandNm),
            $"15 nm: {string.Join("/", S(15))}; 41 nm: {string.Join("/", S(41))}; 101 nm: {string.Join("/", S(101))}");
        WeaponExchange.Schedule(150, 0, AutoResolve.Rounds, false, out bool opens);
        Assert.True(opens && S(150).SequenceEqual(new double[] { 150, 100, 40, 25, 12, 3 }) && S(300)[0] == WeaponExchange.OpeningNm,
            $"150 nm: {string.Join("/", S(150))} (opening {opens}); 300 nm from {S(300)[0]}");
        Assert.True(S(60, 3, 2, fixedStart: true).SequenceEqual(new double[] { 12, 3 }) && S(null, 1).SequenceEqual(new double[] { 40, 25, 12, 3 })
                    && S(60, 0, 2).SequenceEqual(new double[] { 60, 40 }), "fought on from a band, or with no places: the standard bands from it");
    }

    // (Handle the index shift safely: saved reports and BattleExit's firstBand must not break, old saves' band indexes must still
    // render/settle correctly.) A band's key in the log is its range (ExchangeLog.KeyOf), in the order fought; a saved report of the 4-band
    // engine (keys 0-3: 100/40/12/3) still renders, as do a new log's bands (60, 25 nm). BattleExit's band of a pair 20 nm apart is the
    // 25 nm one now, and a battle left early fights from it.
    public static void OldReportsStillRead()
    {
        Assert.True(ExchangeLog.KeyOf(100) == 9000 && ExchangeLog.KeyOf(3) == 9970 && ExchangeLog.KeyOf(200) < ExchangeLog.KeyOf(100)
                    && ExchangeLog.NmOf(ExchangeLog.KeyOf(25)) == 25 && ExchangeLog.NmOf(ExchangeLog.KeyOf(60)) == 60, "keys by range, in the order fought");
        Assert.True(ExchangeLog.NmOf(0) == 100 && ExchangeLog.NmOf(1) == 40 && ExchangeLog.NmOf(2) == 12 && ExchangeLog.NmOf(3) == 3
                    && double.IsNaN(ExchangeLog.NmOf(ExchangeLog.InFlightBand)), "a 4-band log's keys: 100/40/12/3");
        var catalog = new FixedCatalog();
        var plan = new BattlePlan { Engagement = new Engagement { Id = 4, PlayerSideId = B, EnemySideId = R } };
        var knox = new BattleUnit { Tag = "knox", SideId = B, UnitIni = "us_ff", Kind = BattleUnitKind.Ship, Hull = new Hull { Name = "Knox" } };
        plan.Units.Add(knox);
        string Titles(params int[] bands)
        {
            var log = new ExchangeLog();
            int k = log.Add(knox, B, BattleUnitKind.Ship, "us_ff", null, 60, 0).Id;
            foreach (int band in bands)
            {
                log.Bands.Add(band);
                log.Salvo(band, LogPhase.Missile, k, "ssm", 1).Miss();
            }
            log.Hours = bands.Length * AutoResolve.RoundHours;
            BattleLogs.View view = BattleLogs.Render(new BattleReport { PlayerSideId = B, AutoResolved = true, Log = BattleLogs.Store(log, plan, catalog, null) });
            return string.Join(" | ", view.Tables.Select(t => t.Title)) + " || " + string.Join(" ", view.Summary);
        }
        string old = Titles(0, 1, 2, 3);
        Assert.True(old.Contains("100 nm, long range") && old.Contains("40 nm, medium range") && old.Contains("12 nm, short range") && old.Contains("3 nm, close range")
                    && old.Contains("fought from 100 nm in to 3 nm, 4 bands"), $"a saved 4-band report: {old}");
        string now = Titles(ExchangeLog.KeyOf(60), ExchangeLog.KeyOf(25));
        Assert.True(now.Contains("60 nm, long range") && now.Contains("25 nm, medium range") && now.Contains("fought from 60 nm in to 25 nm"), $"a new one: {now}");
        Assert.True(Titles(ExchangeLog.KeyOf(200)).Contains("200 nm, stand-off range"), "the opening band");
        Assert.True(BattleExit.BandOf(20) == WeaponExchange.Band(25) && BattleExit.BandOf(30) == WeaponExchange.Band(40) && BattleExit.BandOf(10) == WeaponExchange.Band(12),
            "BattleExit's bands: 20 nm in the 25 nm band, 30 in the 40, 10 in the 12");
    }

    // (An opening stand-off band at 200 nm, fought only when a side has a spotter seeing the enemy that far AND weapons that
    // reach.) A Kirov 180 nm from two Spruances: radiating, they are heard at 225 nm (ESM) and the SS-N-19s (270 nm) fly in a first band at
    // 180 nm; in EMCON nothing of hers sees them that far, so the battle starts at 100 nm; two Perrys 150 nm apart have nothing that
    // reaches: from 100 nm too.
    public static void TheOpeningBandOnlyWhenItOpens()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Kirov(bool silent) => Placed(new PlanBuilder(catalog).Ships(R, "wp_rkr_kirov").Ships(B, "usn_dd_spruance", 2)
                                                .With(p => p.Units.Where(u => u.SideId == B).ToList().ForEach(u => u.Silent = silent)).Plan, 180);
        List<AutoResolve.Outcome> heard = Fights(Kirov(false), catalog, 20, bands: 1);
        BattleUnit kirov = Kirov(false).Units.Single(u => u.SideId == R);
        // (The flat map's 180 nm: within a tenth of a mile.)
        Assert.True(heard.All(o => Math.Abs(ExchangeLog.NmOf(o.Log.Bands[0]) - 180) <= 0.11 && o.Log.Salvos.Any(s => s.Band == o.Log.Bands[0] && s.Weapon == "wp_ss-n-19")),
            $"heard at 180 nm: the opening band, the Granits fly ({string.Join(",", heard[0].Log.Bands)})");
        Assert.True(Fights(Kirov(true), catalog, 20, bands: 1).All(o => o.Log.Bands[0] == ExchangeLog.KeyOf(100)), "unseen: from 100 nm");
        BattlePlan perrys = Placed(new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry").Ships(R, "usn_ffg_oliver_hazard_perry").Plan, 150);
        Assert.True(Fights(perrys, catalog, 10, bands: 1).All(o => o.Log.Bands[0] == ExchangeLog.KeyOf(100)), "nothing that reaches: from 100 nm");
    }

    // --- Positions -----------------------------------------------------------------------------------------------------------

    // (Land units fight only at their real distance from the ships (a battery 25 nm inland is never within a 5-inch gun's
    // reach).) A Knox passing 25 nm off a Rubezh: three bands (25, 12, 3 nm: time, not distance), the Knox's 5-inch (12.4 nm) never fires at
    // the battery, the battery's SS-N-2Cs (50 nm) do fire at her; her Harpoons can't hit units ashore.
    public static void UnitsAshoreFightAtTheirRealDistance()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84").Land(R, "wp_asc_rubezh").Plan, 25);
        BattleUnit knox = plan.Units.Single(u => u.SideId == B), battery = plan.Units.Single(u => u.SideId == R);
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 50);
        Assert.True(outcomes.All(o => o.Log.Bands.First() == ExchangeLog.KeyOf(25)), "from 25 nm");
        // (Her gun fires at the incoming missiles, MissileDefence: never a shot at the battery, LogPhase.Gun.)
        Assert.True(outcomes.All(o => SalvosOf(o, knox, LogPhase.Gun).Count == 0 && !o.Destroyed.Contains(battery.Tag)), "her gun never at the battery 25 nm inland");
        Assert.True(outcomes.Any(o => Fired(o, battery.Tag, "wp_ss-n-2c") > 0), "the battery fires");
    }

    // (Every group starts at its REAL campaign-map position (joiners from up to 200 nm) ... groups close band by band at their
    // speed. Each shooter uses its OWN real distance to its target.) A Perry and a Sovremenny in the contact 40 nm apart; a Spruance of ours,
    // not in it, 90 nm from the Sovremenny: she closes at her speed (half an hour a band), so her Harpoons (65 nm) can't fire in the first band
    // and do once she is within their reach; the contact's own Perry fires hers from the first.
    public static void JoinersCloseAtTheirSpeed()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var contactBlue = new TaskForce { Id = 1, SideId = B, Name = "Perry" };
        var contactRed = new TaskForce { Id = 2, SideId = R, Name = "Sovremenny" };
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry").Ships(B, "usn_dd_spruance").Ships(R, "wp_em_sovremenny").With(p =>
        {
            p.Engagement.Contacts.Add(contactBlue);
            p.Engagement.Contacts.Add(contactRed);
            foreach (BattleUnit u in p.Units)
                u.GroupId = u.UnitIni == "usn_ffg_oliver_hazard_perry" ? 1 : u.UnitIni == "wp_em_sovremenny" ? 2 : 3;
        }).Plan;
        Placed(plan, 40, new Dictionary<string, double> { [plan.Units.Single(u => u.UnitIni == "usn_dd_spruance").Tag] = -80 });
        BattleUnit spruance = plan.Units.Single(u => u.UnitIni == "usn_dd_spruance"), perry = plan.Units.Single(u => u.UnitIni == "usn_ffg_oliver_hazard_perry");
        double knots = catalog.ShipSpeedKnots("usn_dd_spruance");
        // ((0.26, auto-resolve step 7) Neither side breaking off, so that the joiner comes within reach: ours fighting to the end, the
        // Sovremenny a base's defender (sortied from its port: it fights on).)
        plan.Engagement.Landing = new Landing { Approach = true, AttackerSideId = B };
        plan.Engagement.Landing.Sortied.Add(2);
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 40, fightToEnd: true);
        Assert.True(outcomes.All(o => !SalvosOf(o, spruance, LogPhase.Missile).Any(s => s.Band == ExchangeLog.KeyOf(40))), $"the joiner ({knots:0} kn) not in reach in the first band");
        Assert.True(outcomes.Any(o => SalvosOf(o, spruance, LogPhase.Missile).Any()), "within reach later, she fires");
        Assert.True(outcomes.All(o => SalvosOf(o, perry, LogPhase.Missile).Any(s => s.Band == ExchangeLog.KeyOf(40))), "the contact's Perry from the first band");
    }

    // (Torpedoes fire in every band they reach (the 65-76 from 54 nm), not only at 12/3 nm.) A Victor III 40 nm from four
    // freighters with nothing to find it: its 65-76s (54 nm) fly in the 40 nm band.
    public static void TorpedoesFireInEveryBandTheyReach()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "civ_ms_freighter_a", 4).Ships(R, "wp_ssn_victor3").Plan, 40);
        BattleUnit victor = plan.Units.Single(u => u.SideId == R);
        Assert.True(Fights(plan, catalog, 20, bands: 1).All(o => SalvosOf(o, victor, LogPhase.Torpedo).Any(s => s.Weapon == "wp_65-76" && s.Band == ExchangeLog.KeyOf(40))),
            "the 65-76s at 40 nm");
    }

    // --- Fire rates ----------------------------------------------------------------------------------------------------------

    // (Fire rates from the game's launcher data: launchers x their reload/fire rate from the game files (a Kirov's cells can all
    // go in one band; a Mk 26 twin-arm ~2 every 10 s; single-rail launchers slower).) LauncherRounds on the snapshot's launchers: a Kirov's 20
    // SS-N-19 cells (no reload, the game's defaults) all in a band; a Ticonderoga's Mk 26 in the 2-minute defence window 2 + 2 x 17 = 36
    // (7 s a reload); a Spruance's Mk 29 (8 rails, 900 s) 24 a band; her ASROC (4 x 2, 600 s, 3 a minute) 32; an RBU-6000 a pattern of 12 a
    // launch; the Redut's single rail 1 + 3 reloads (but its magazine holds 1).
    public static void FireRatesComeFromLaunchers()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        LauncherFact L(string ship, string name) => catalog.Ship(ship).Facts.Launchers[catalog.Ship(ship).DefaultLoadout].First(l => l.Name == name);
        Assert.True(WeaponExchange.LauncherRounds(L("wp_rkr_kirov", "SS-N-19"), WeaponExchange.AttackWindowS) == 20 && L("wp_rkr_kirov", "SS-N-19").Defaulted,
            "the Kirov's 20 cells (the game's defaults)");
        Assert.True(WeaponExchange.LauncherRounds(L("usn_cg_ticonderoga", "MK26"), WeaponExchange.DefenceWindowS) == 36, "a Mk 26 in the defence window");
        Assert.True(WeaponExchange.LauncherRounds(L("usn_dd_spruance", "MK29"), WeaponExchange.AttackWindowS) == 24
                    && WeaponExchange.LauncherRounds(L("usn_dd_spruance", "ASROC"), WeaponExchange.AttackWindowS) == 32
                    && WeaponExchange.LauncherRounds(L("usn_dd_spruance", "MK141"), WeaponExchange.AttackWindowS) == 4, "a Spruance's Mk 29, ASROC and Mk 141");
        Assert.True(L("wp_bpk_udaloy", "RBU6000").Salvo == 12 && WeaponExchange.LauncherRounds(L("wp_asc_redut", "SS-N-3_Redut"), WeaponExchange.AttackWindowS) == 4,
            "an RBU-6000's pattern; the Redut's rail");

        // In the exchange: the Kirov puts far more than the flat 4 of before into her first band at two Spruances (her VMF salvo, its reserve
        // kept), never more than her 20 cells; a test catalogue's ship with no launchers read keeps the flat Salvo a band.
        BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_rkr_kirov").Ships(B, "usn_dd_spruance", 2).Plan;
        string kirov = plan.Units.Single(u => u.SideId == R).Tag;
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 20, bands: 1);
        Assert.True(outcomes.All(o => Fired(o, kirov, "wp_ss-n-19") > WeaponExchange.Salvo && Fired(o, kirov, "wp_ss-n-19") <= 20),
            $"SS-N-19s in the first band: {string.Join(", ", outcomes.Select(o => Fired(o, kirov, "wp_ss-n-19")))}");
        var fixedCatalog = new FixedCatalog();
        var flat = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = B, EnemySideId = R } };
        flat.Units.Add(new BattleUnit { Tag = "kresta", SideId = R, UnitIni = "wp_rkr_kresta", Kind = BattleUnitKind.Ship, Silent = false });
        flat.Units.Add(new BattleUnit { Tag = "knox", SideId = B, UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, Silent = false });
        Assert.True(Fights(flat, fixedCatalog, 20, firstBand: WeaponExchange.Band(40), bands: 1).All(o => o.Fired.Values.All(f => f.Where(a => fixedCatalog.Weapon(a.Key).Missile && fixedCatalog.Weapon(a.Key).PrimaryAsuw).Sum(a => a.Value) <= WeaponExchange.Salvo)),
            "no launcher read: the flat Salvo a band");
    }

    // --- The commander's fire ------------------------------------------------------------------------------------------------

    // (Fire spread like a commander: the most valuable target first until it's expected to be crippled, then the next, with a
    // share kept for the biggest threat.) Two Spruances' Harpoons at three Ludas: spread over more than one ship, no ship given more than it
    // takes to cripple it and a salvo's worth; at a carrier group (a Kitty Hawk with a Ticonderoga, the AAW ship the bigger threat), most at
    // the carrier and a quarter or so at the Ticonderoga.
    public static void FireIsSpreadLikeACommander()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        // ((The reserve of the band's start) A VMF Slava's salvo against a Perry's group defence (24) is all it may fire
        // in a band; two US Spruances' doctrine salvos at Ludas, which have no SAMs, are MinSalvo 2: the commander puts them on one Luda until
        // it is expected crippled, then on the next.)
        BattlePlan ludas = new PlanBuilder(catalog).Ships(B, "usn_dd_spruance", 2).Ships(R, "plan_dd_luda1", 3).Plan;
        List<AutoResolve.Outcome> spread = Fights(ludas, catalog, 40, bands: 2);
        int Targets(AutoResolve.Outcome o) => o.Log.Salvos.Where(s => s.Weapon == "usn_rgm-84c").SelectMany(s => s.Results).Where(r => r.Target >= 0).Select(r => r.Target).Distinct().Count();
        Assert.True(spread.Count(o => Targets(o) > 1) > spread.Count / 2, $"Harpoons on more than one Luda in most runs ({spread.Count(o => Targets(o) > 1)} of {spread.Count})");

        // The commander itself (WeaponExchange.Aim): a carrier (value 100, capacity 260) and its AAW ship, the bigger threat (value 50, capacity
        // 94): of eight rounds of 95 Power at half through each (MissileLeak), the first at the threat (its quarter), then the carrier until
        // she is expected crippled (her capacity: six rounds), the rest at the threat; a quarter of them about at it while the carrier is open.
        var carrier = new WeaponExchange.Unit { Value = 100, Capacity = 260 };
        var tico = new WeaponExchange.Unit { Value = 50, Capacity = 94 };
        var pending = new Dictionary<WeaponExchange.Unit, double>();
        var rng = new Random(1);
        var aimed = new List<string>();
        int fired = 0, atThreat = 0;
        for (int i = 0; i < 9; i++)
        {
            WeaponExchange.Unit target = WeaponExchange.Aim(new List<WeaponExchange.Unit> { carrier, tico }, pending, tico, fired, atThreat, rng);
            if (target == null)
                break;
            aimed.Add(target == carrier ? "C" : "T");
            pending[target] = (pending.TryGetValue(target, out double p) ? p : 0) + 95 * WeaponExchange.MissileLeak;
            fired++;
            atThreat += target == tico ? 1 : 0;
        }
        string order = string.Join("", aimed);
        Assert.True(order.StartsWith("T") && order.Count(c => c == 'C') == 6 && order.Substring(0, order.LastIndexOf('C') + 1).Count(c => c == 'T') == 2,
            $"the commander's order: {order} (T the threat, C the carrier)");
        // All expected crippled: it holds its fire.
        Assert.True(WeaponExchange.Aim(new List<WeaponExchange.Unit> { carrier }, new Dictionary<WeaponExchange.Unit, double> { [carrier] = 260 }, null, 0, 0, rng) == null,
            "every target expected crippled: no target");
        Assert.True(WeaponExchange.ThreatShare == 0.25 && WeaponExchange.CrippledShare == 1.0, "a quarter for the threat; crippled at its capacity");
    }

    // --- SAMs ----------------------------------------------------------------------------------------------------------------

    // (A ship's area SAMs protect ships OF ITS OWN FORMATION that sit inside the SAM's reach (from its formation station); ships
    // outside get no cover.) A Ticonderoga out of SAMs (the raid's target: the most valuable, its biggest threat still, both Backfires' four
    // missiles hers to cripple her; her own SAMs, which would fire first, gone) and a Perry against two Backfires'
    // AS-4s: the Perry's SM-1s (25 nm) stop missiles at the Ticonderoga when she is in the Ticonderoga's group 2 nm off; never when she is
    // another group's, nor when she is 30 nm off.
    public static void AreaSamsCoverTheirFormationInReach()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan(bool sameGroup, double apart)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cg_ticonderoga", 1, h => h.Ammo["usn_rim-66c"] = 0).Ships(B, "usn_ffg_oliver_hazard_perry")
                .Aircraft(R, "wp_tu-22m2", 2, "AntiShip").Plan;
            BattleUnit tico = plan.Units.Single(u => u.UnitIni == "usn_cg_ticonderoga"), perry = plan.Units.Single(u => u.UnitIni == "usn_ffg_oliver_hazard_perry");
            tico.GroupId = 1;
            perry.GroupId = sameGroup ? 1 : 2;
            // (A freighter of red's far off gives the plan places, the ships where set; it fires nothing.)
            plan.Units.Add(new BattleUnit { Tag = "freighter", SideId = R, UnitIni = "civ_ms_freighter_a", Kind = BattleUnitKind.Ship, Silent = false });
            Placed(plan, 190, new Dictionary<string, double> { [perry.Tag] = apart });
            return plan;
        }
        int Covered(BattlePlan plan)
        {
            BattleUnit perry = plan.Units.Single(u => u.UnitIni == "usn_ffg_oliver_hazard_perry");
            return Fights(plan, catalog, 100, bands: 3).Sum(o => o.Log.Salvos.Where(s => s.Phase == LogPhase.Strike)
                .SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.ShotDown && r.By >= 0 && o.Log.Units[r.By].Tag == perry.Tag));
        }
        int near = Covered(Plan(true, 2)), other = Covered(Plan(false, 2)), far = Covered(Plan(true, 30));
        Assert.True(near > 0 && other == 0 && far == 0, $"stopped by the Perry: her group 2 nm off {near}, another group's {other}, 30 nm off {far}");
    }

    // (ESCORTS HELP FIRST: an area-SAM escort engages missiles aimed at a ship it covers BEFORE that
    // ship's own short-range SAMs (outer layer first).) A Spruance (Sea Sparrow, 10 nm) and a Perry (SM-1MR, 25 nm) of her group 2 nm off,
    // against one Backfire's two AS-4s at the Spruance: the Perry's SM-1s go first, so she stops some of them though the Spruance's own SAMs
    // are full; with the Perry another group's, never.
    public static void EscortsHelpFirst()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        int Stopped(bool sameGroup)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_dd_spruance").Ships(B, "usn_ffg_oliver_hazard_perry").Aircraft(R, "wp_tu-22m2", 1, "AntiShip").Plan;
            BattleUnit spruance = plan.Units.Single(u => u.UnitIni == "usn_dd_spruance"), perry = plan.Units.Single(u => u.UnitIni == "usn_ffg_oliver_hazard_perry");
            spruance.GroupId = 1;
            perry.GroupId = sameGroup ? 1 : 2;
            plan.Units.Add(new BattleUnit { Tag = "freighter", SideId = R, UnitIni = "civ_ms_freighter_a", Kind = BattleUnitKind.Ship, Silent = false });
            Placed(plan, 190, new Dictionary<string, double> { [perry.Tag] = 2 });
            return Fights(plan, catalog, 200, bands: 3).Sum(o => o.Log.Salvos.Where(s => s.Phase == LogPhase.Strike
                                                                                          && !s.Results.Any(r => r.Target >= 0 && o.Log.Units[r.Target].Tag == perry.Tag))
                .SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.ShotDown && r.By >= 0 && o.Log.Units[r.By].Tag == perry.Tag));
        }
        int same = Stopped(true), other = Stopped(false);
        Assert.True(same > 0 && other == 0, $"stopped by the Perry, her group's escort first: {same}; another group's: {other}");
    }

    // (Ships' SAMs engage any aircraft in reach (shadowers, Bears, ASW aircraft, helicopters), one SAM budget a band shared with
    // missile defence.) A Ka-27 of an Udaloy hunting a Los Angeles that sails with a Ticonderoga: at the submarine, it is within the
    // Ticonderoga's SM-2s, which shoot it down in some battles (before, ships' SAMs fired only at strikers).
    public static void ShipsSamsEngageAnyAircraftInReach()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "usn_ssn_los_angeles").Ships(B, "usn_cg_ticonderoga").Ships(R, "wp_bpk_udaloy")
            .Aircraft(R, "wp_ka-27", 2, "ASW").Plan, 40);
        BattleUnit tico = plan.Units.Single(u => u.UnitIni == "usn_cg_ticonderoga");
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 60);
        bool HelicopterDown(AutoResolve.Outcome o) => SalvosOf(o, tico, LogPhase.AirDefence).Any(s => s.Results.Any(r => r.Fate == RoundFate.Hit && r.Target >= 0
                                                                                                                       && o.Log.Units[r.Target].UnitIni == "wp_ka-27"));
        Assert.True(outcomes.Any(HelicopterDown), "a Ka-27 hunting by the Ticonderoga shot down by her SAMs");
    }

    // --- Damage ---------------------------------------------------------------------------------------------------------------

    // (Below 50 % of capacity a ship never sinks; between 50 % and 150 % each further hit has a growing chance to sink it ...; past
    // 150 % it sinks. Heavyweight torpedoes ... count x1.5 against warships and x2 against merchants. Submarines get their own capacity and
    // take damage like ships.) SinkChance linear 0 at 50 %, 1 at 150 %; through weapons in flight (WeaponExchange.InFlight, no defence
    // against torpedoes): a Mk 46 (27) never sinks a Ticonderoga (94); a Mk 48 (68, 1,565 kg) counts 136 on a freighter (77: sunk) and 102 on
    // an Udaloy; a 65-76 (94, 4,500 kg) 141 on a Spruance (88: past 150 %, sunk); a Mk 46 on a Los Angeles (capacity half a ship's: 36)
    // sinks her sometimes and damages her other times.
    public static void DamageIsByChance()
    {
        Assert.True(WeaponExchange.SinkChance(0.4) == 0 && WeaponExchange.SinkChance(0.5) == 0 && Math.Abs(WeaponExchange.SinkChance(1) - 0.5) < 1e-9
                    && WeaponExchange.SinkChance(1.5) == 1 && WeaponExchange.SinkChance(2) == 1, "the curve: 0 to 50 %, linear to 1 at 150 %");
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cg_ticonderoga").Ships(B, "civ_ms_freighter_a").Ships(B, "wp_bpk_udaloy").Ships(B, "usn_dd_spruance")
            .Ships(B, "usn_ssn_los_angeles").Ships(R, "wp_ssn_victor3").Plan;
        string Tag(string ini) => plan.Units.First(u => u.UnitIni == ini).Tag;
        AutoResolve.Outcome Shot(string ammo, string ini, int seed) => WeaponExchange.InFlight(plan, catalog, seed, new[] { (ammo, Tag(ini)) }, null, null, out _);
        double Power(AutoResolve.Outcome o) => o.Log.Salvos.SelectMany(s => s.Results).Where(r => r.Fate == RoundFate.Hit).Sum(r => r.Power);
        List<AutoResolve.Outcome> tico = Enumerable.Range(0, 40).Select(s => Shot("usn_mk46_mod5_ship", "usn_cg_ticonderoga", s)).ToList();
        Assert.True(tico.All(o => !o.Destroyed.Contains(Tag("usn_cg_ticonderoga"))) && tico.Any(o => o.Damage.ContainsKey(Tag("usn_cg_ticonderoga"))), "a Mk 46 never sinks a Ticonderoga");
        List<AutoResolve.Outcome> freighter = Enumerable.Range(0, 40).Select(s => Shot("usn_mk48_mod4_adcap", "civ_ms_freighter_a", s)).Where(o => Power(o) > 0).ToList();
        Assert.True(freighter.Count > 0 && freighter.All(o => Math.Abs(Power(o) - 136) < 1e-6 && o.Destroyed.Contains(Tag("civ_ms_freighter_a"))), "a Mk 48 hit: 136 on a merchant, sunk");
        List<AutoResolve.Outcome> udaloy = Enumerable.Range(0, 40).Select(s => Shot("usn_mk48_mod4_adcap", "wp_bpk_udaloy", s)).Where(o => Power(o) > 0).ToList();
        Assert.True(udaloy.Count > 0 && udaloy.All(o => Math.Abs(Power(o) - 102) < 1e-6), "102 on a warship");
        List<AutoResolve.Outcome> spruance = Enumerable.Range(0, 40).Select(s => Shot("wp_65-76", "usn_dd_spruance", s)).Where(o => Power(o) > 0).ToList();
        Assert.True(spruance.Count > 0 && spruance.All(o => o.Destroyed.Contains(Tag("usn_dd_spruance"))), "a 65-76 hit: past 150 % of a Spruance, sunk");
        List<AutoResolve.Outcome> boat = Enumerable.Range(0, 200).Select(s => Shot("usn_mk46_mod5_ship", "usn_ssn_los_angeles", s)).Where(o => Power(o) > 0).ToList();
        Assert.True(boat.Any(o => o.Destroyed.Contains(Tag("usn_ssn_los_angeles"))) && boat.Any(o => o.Damage.ContainsKey(Tag("usn_ssn_los_angeles"))),
            $"a Mk 46 on a Los Angeles: sunk {boat.Count(o => o.Destroyed.Contains(Tag("usn_ssn_los_angeles")))}, damaged {boat.Count(o => o.Damage.ContainsKey(Tag("usn_ssn_los_angeles")))} of {boat.Count}");
        Assert.True(boat.All(o => o.Log.Check(o) == null) && tico.All(o => o.Log.Check(o) == null), "the logs add up (I8)");
    }

    // (An RBU/ASW-rocket PATTERN = one salvo attack: one roll with a better hit chance than a single rocket and the power of
    // several rockets.) An Udaloy (its SS-N-14s and SET-65s spent) close in on a Los Angeles: each RBU-6000 attack fires its pattern of 12
    // rockets (SalvoFireAmount) as one salvo, a hit worth √12 rockets: 14 × 3.46 = 48.5 Power, the chance 1 − 0.88^3.46 = 36 %.
    public static void AnRbuPatternIsOneAttack()
    {
        Assert.True(Math.Abs(WeaponExchange.PatternRockets(12) - Math.Sqrt(12)) < 1e-9 && WeaponExchange.PatternRockets(1) == 1, "√ of the pattern's rockets");
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_bpk_udaloy", 1, h => { h.Ammo["wp_ss-n-14b"] = 0; h.Ammo["wp_set-65"] = 0; }).Ships(B, "usn_ssn_los_angeles").Plan;
        BattleUnit udaloy = plan.Units.Single(u => u.SideId == R);
        List<LogSalvo> rbu = Fights(plan, catalog, 300, firstBand: WeaponExchange.Band(3), bands: 1).SelectMany(o => SalvosOf(o, udaloy, LogPhase.Asw)).Where(s => s.Weapon == "wp_rgb-60").ToList();
        double power = 14 * Math.Sqrt(12);
        Assert.True(rbu.Count > 0 && rbu.All(s => s.Rounds == 12) && rbu.SelectMany(s => s.Results).Where(r => r.Fate == RoundFate.Hit).All(r => Math.Abs(r.Power - power) < 0.01)
                    && rbu.Any(s => s.Results.Any(r => r.Fate == RoundFate.Hit)), $"{rbu.Count} patterns of 12, a hit {power:0.0} Power");
    }

    // --- The doctrines ---------------------------------------------------------------------------------------------------------

    // (New SAM doctrine values ... US 25 % reserve, shoot-look-shoot (1 SAM, a 2nd only if it missed) but a ripple of 2 against
    // fast missiles; Japan and Australia 20 % SLS; Soviet 10 % ripple of 2; China 0 % ripple of 2; generic 15 % SLS.) The tables, and NATO's
    // and Coastal's, copied from the RAN's and the PLAN's.
    public static void SamDoctrinesByNation()
    {
        foreach (var (nation, keep, ripple, fast) in new[] { ("US", 0.25, false, true), ("Japan", 0.20, false, false), ("Australia", 0.20, false, false),
                                                           ("Soviet", 0.10, true, true), ("China", 0.0, true, true), ("Iran", 0.15, false, false), ("UK", 0.20, false, false),
                                                           ("Norway", 0.0, true, true) })
        {
            Doctrine d = Doctrine.Of(nation);
            Assert.True(Math.Abs(d.SamKeep - keep) < 1e-9 && d.SamRipple == ripple && (d.SamRipple || d.SamRippleVsFast == fast), $"{nation} ({d.Name}): {d.SamKeep} {d.SamRipple} {d.SamRippleVsFast}");
        }
    }

    // How each navy fires its SAMs in the exchange (Unit.Doctrine by its flag): two Sovremennys' SS-N-22s (fast) and two Ludas' HY-1As (slow) at
    // a US Spruance: two SAMs at once at the fast ones, one at a time at the slow ones; a Soviet Udaloy ripples at everything; a JMSDF
    // Hatsuyuki fires one at a time at the fast ones too.
    public static void SamFiringModesByNation()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        int Most(string ship, string attacker, int count, string sam)
        {
            BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, ship).Ships(R, attacker, count).Plan, 25);
            BattleUnit defender = plan.Units.Single(u => u.SideId == B);
            return Fights(plan, catalog, 30, bands: 1).SelectMany(o => SalvosOf(o, defender, LogPhase.MissileDefence)).Where(s => s.Weapon == sam).Select(s => s.Rounds).DefaultIfEmpty(0).Max();
        }
        Assert.True(Most("usn_dd_spruance", "wp_em_sovremenny", 2, "usn_rim-7m") == 2, "US against fast missiles: a ripple of two");
        Assert.True(Most("usn_dd_spruance", "plan_dd_luda1", 2, "usn_rim-7m") == 1, "US against slow missiles: shoot-look-shoot");
        Assert.True(Most("wp_bpk_udaloy", "plan_dd_luda1", 2, "wp_sa-n-9") == 2, "VMF: a ripple of two at everything");
    }

    // A ship keeps its doctrine's SamKeep for later raids: down to it, it still fires at a missile coming at itself, not at one at its
    // formation-mate. A US Ticonderoga with 20 % of her SM-2s left (below her 25 %) and a Kitty Hawk 2 nm off in her group, against a
    // raid: she stops missiles at herself, never at the carrier; full, she covers the carrier too.
    public static void SamsAreKeptForLaterRaids()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        int CoverOfCarrier(double left, out int self)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga", 1, h => h.Ammo["usn_rim-66c"] = (int)Math.Round(h.Ammo["usn_rim-66c"] * left))
                .Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
            plan.Units.Add(new BattleUnit { Tag = "kresta", SideId = R, UnitIni = "wp_rkr_kresta1", Kind = BattleUnitKind.Ship, Silent = false });
            BattleUnit tico = plan.Units.Single(u => u.UnitIni == "usn_cg_ticonderoga"), carrier = plan.Units.Single(u => u.UnitIni == "usn_cv_kitty_hawk");
            carrier.GroupId = tico.GroupId = 1;
            Placed(plan, 190, new Dictionary<string, double> { [tico.Tag] = 2 });
            int covered = 0, own = 0;
            foreach (AutoResolve.Outcome o in Fights(plan, catalog, 60, bands: 1))
            {
                int t = o.Log.UnitOf(tico.Tag).Id, c = o.Log.UnitOf(carrier.Tag).Id;
                // (A missile's target: its hit's, or for one stopped, the salvo's other rounds' targets: a striker's salvo goes at one ship.)
                foreach (LogSalvo salvo in o.Log.Salvos.Where(s => s.Phase == LogPhase.Strike))
                {
                    int target = salvo.Results.Where(r => r.Target >= 0).Select(r => r.Target).FirstOrDefault(-1);
                    int stopped = salvo.Results.Count(r => r.Fate == RoundFate.ShotDown && r.By == t);
                    if (target == c)
                        covered += stopped;
                    else if (target == t)
                        own += stopped;
                }
            }
            self = own;
            return covered;
        }
        int full = CoverOfCarrier(1, out _), low = CoverOfCarrier(0.2, out int self);
        Assert.True(full > 0 && low == 0, $"her SM-2s at missiles at the carrier: full {full}, at 20 % {low} (kept for later raids)");
    }

    // (The auto-resolve fires by the SAME national doctrines as the battle AI ... integrate with rule 6's commander fire spread
    // (doctrine sets salvo size and reserve; rule 6 picks targets).) The salvo doctrine in band terms: MassBands (the VMF's 20 min and the
    // PLAN's 10 in half-hour bands: one; none for a navy that fires when ready); a US Spruance keeps a quarter of her Harpoons for a second
    // salvo (8: 6 at most in the first band it reaches, from 100 nm in to 40, at a Kresta), none at a carrier; a VMF Slava's at a carrier is all she has (AllInOnCarrier); a Soviet
    // submarine's torpedo shot is TorpedoSalvoHvu (4) at a carrier, TorpedoSalvo (2) at a frigate.
    public static void SalvoDoctrinesByNation()
    {
        Assert.True(WeaponExchange.MassBands(Doctrine.Soviet) == 1 && WeaponExchange.MassBands(Doctrine.Chinese) == 1 && WeaponExchange.MassBands(Doctrine.UsNavy) == 0,
            "massing: one band for the VMF and the PLAN, none for the US Navy");
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        int Most(BattlePlan plan, string shooter, string ammo, int seeds = 20, int bands = 2) =>
            // ((0.26, auto-resolve step 7) Ours fighting to the end: a Spruance in the Kiev's SS-N-12 reach is outmatched and would break off
            // before her Harpoons reach.)
            Fights(plan, catalog, seeds, bands: bands, fightToEnd: true).Max(o => Fired(o, plan.Units.First(u => u.UnitIni == shooter).Tag, ammo));
        BattlePlan kresta = new PlanBuilder(catalog).Ships(B, "usn_dd_spruance").Ships(R, "wp_rkr_kresta1").Plan;
        BattlePlan carrier = new PlanBuilder(catalog).Ships(B, "usn_dd_spruance").Ships(R, "wp_takr_kiev").Plan;
        Assert.True(Most(kresta, "usn_dd_spruance", "usn_rgm-84c") <= 6 && Most(carrier, "usn_dd_spruance", "usn_rgm-84c") == 8,
            $"a Spruance: {Most(kresta, "usn_dd_spruance", "usn_rgm-84c")} at a Kresta (a quarter kept), {Most(carrier, "usn_dd_spruance", "usn_rgm-84c")} at a carrier");
        BattlePlan slava = new PlanBuilder(catalog).Ships(R, "wp_rkr_slava").Ships(B, "usn_cv_kitty_hawk").Plan;
        Assert.True(Most(slava, "wp_rkr_slava", "wp_ss-n-12") == 16, $"a Slava at a carrier: all 16 ({Most(slava, "wp_rkr_slava", "wp_ss-n-12")})");
        BattlePlan Torpedoes(string target) => Placed(new PlanBuilder(catalog).Ships(R, "wp_ssn_victor3").Ships(B, target).Plan, 12);
        // ((0.26, auto-resolve step 8) After its surprise band: in that one its spread goes from the tubes ready, one or two a ship; the
        // doctrine's shot is the bands after it.)
        int Spread(string target) => Fights(Torpedoes(target), catalog, 20, bands: 2)
            .SelectMany(o => SalvosOf(o, Torpedoes(target).Units.Single(u => u.SideId == R), LogPhase.Torpedo).Where(s => s.Band != o.Log.Bands[0]))
            .Select(s => s.Rounds).DefaultIfEmpty(0).Max();
        Assert.True(Spread("usn_cv_kitty_hawk") == Doctrine.Soviet.TorpedoSalvoHvu && Spread("usn_ffg_oliver_hazard_perry") == Doctrine.Soviet.TorpedoSalvo,
            $"a Victor's shots: {Spread("usn_cv_kitty_hawk")} at a carrier, {Spread("usn_ffg_oliver_hazard_perry")} at a frigate");
    }

    // ((Units 0.9.2) The massing hold never waits for a target that will not be there (WeaponExchange.cs, Stays):
    // benchmark N1's Kirov group, 16 SS-N-19 ready of the 18 its doctrine wants at a Spruance (game 0.9.2's data: her AAW 4), fires them
    // rather than hold, because the two Spruances, outmatched and in the Kirov's reach, break off after the band: holding would lose the shot.
    public static void TheMassingHoldNeverWaitsForATargetThatLeaves()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BenchCase c = Benchmarks.All().SelectMany(b => b.Cases).Single(x => x.Id == "N1");
        BattlePlan plan = c.Build(catalog);
        int fired = 0;
        for (int seed = 0; seed < 20; seed++)
            fired += BenchmarkScoring.Resolve(plan, catalog, c, seed).Fired.Values.Sum(d => d.TryGetValue("wp_ss-n-19", out int n) ? n : 0) > 0 ? 1 : 0;
        Assert.True(fired == 20, $"the Kirov fires her SS-N-19 at the Spruances in {fired} of 20 runs");
    }

    // (Fire order decides 'under attack'.) A Kresta with a Backfire that strikes a Spruance in the first band, the
    // Spruance's Harpoons back at the Kresta in the same band: she keeps her US quarter (6 of 8 at most) whichever side is the player's, the
    // order the sides fire in; the reserve is of what she had as the band began, not eaten by a second salvo.
    public static void TheReserveDoesNotHangOnFireOrder()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        int Most(bool swapped)
        {
            BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "wp_rkr_kresta1").Aircraft(B, "wp_tu-22m2", 1, "AntiShip").Ships(R, "usn_dd_spruance").Plan, 40);
            string spruance = plan.Units.Single(u => u.SideId == R).Tag;
            if (swapped)
            {
                plan.Engagement.PlayerSideId = R;
                plan.Engagement.EnemySideId = B;
                plan.Units.Reverse();
            }
            return Fights(plan, catalog, 40, bands: 1).Max(o => Fired(o, spruance, "usn_rgm-84c"));
        }
        int asBuilt = Most(false), swappedSides = Most(true);
        Assert.True(asBuilt == swappedSides && asBuilt <= 6, $"the Spruance's Harpoons in the band: {asBuilt} red the enemy, {swappedSides} red the player");
    }

    // (Close-band ASW must not ignore real distance.) An Udaloy (its SS-N-14s and SET-65s spent) in the 3 nm band with a Ka-27
    // that finds a Los Angeles 20 nm off, not in the contact: her RBU-6000s (3 nm) never fire at it.
    public static void CloseAswStillNeedsReach()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var contactRed = new TaskForce { Id = 1, SideId = R, Name = "Udaloy" };
        var contactBlue = new TaskForce { Id = 2, SideId = B, Name = "Perry" };
        BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_bpk_udaloy", 1, h => { h.Ammo["wp_ss-n-14b"] = 0; h.Ammo["wp_set-65"] = 0; })
            .Aircraft(R, "wp_ka-27", 2, "ASW").Ships(B, "usn_ffg_oliver_hazard_perry").Ships(B, "usn_ssn_los_angeles").With(p =>
            {
                p.Engagement.Contacts.Add(contactRed);
                p.Engagement.Contacts.Add(contactBlue);
                foreach (BattleUnit u in p.Units.Where(u => u.Kind != BattleUnitKind.Aircraft))
                    u.GroupId = u.SideId == R ? 1 : u.UnitIni == "usn_ssn_los_angeles" ? 3 : 2;
            }).Plan;
        BattleUnit la = plan.Units.Single(u => u.UnitIni == "usn_ssn_los_angeles"), udaloy = plan.Units.Single(u => u.UnitIni == "wp_bpk_udaloy");
        Placed(plan, 3, new Dictionary<string, double> { [la.Tag] = 20 });
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 200, firstBand: WeaponExchange.Band(3), bands: 1);
        bool Found(AutoResolve.Outcome o) => o.Log.Events.Any(e => e.Kind == LogEventKind.Detected && e.Unit == o.Log.UnitOf(la.Tag).Id);
        Assert.True(outcomes.Any(Found), "(the Ka-27s find it in some runs)");
        // ((0.26, auto-resolve step 7) In the band fought at 3 nm, while the boat is 20 nm off: a pursuit band may follow, the LA closing.)
        Assert.True(outcomes.All(o => SalvosOf(o, udaloy, LogPhase.Asw).All(s => s.Weapon != "wp_rgb-60" || s.Band != ExchangeLog.KeyOf(3))), "no RBU at a boat 20 nm off");
    }

    // ((0.26, step 6) The exchange stays fast with places, launchers and doctrines: a typical battle well under 2 ms (the step-5 test's Kirov
    // group and two Spruances, now 60 nm apart, every band fought, air groups flown; warmed up as a campaign's run of auto-resolves is).)
    public static void StepSixStaysFast()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(R, "wp_rkr_kirov").Ships(R, "wp_em_sovremenny").Ships(R, "wp_bpk_udaloy").Ships(B, "usn_dd_spruance", 2).Plan, 60);
        for (int seed = 1; seed <= 50; seed++)
            AutoResolve.Resolve(plan, catalog, -seed);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int seed = 0; seed < 200; seed++)
            AutoResolve.Resolve(plan, catalog, seed);
        double ms = timer.Elapsed.TotalMilliseconds / 200;
        Assert.True(ms < 1.5, $"{ms:0.000} ms a resolution");
    }
}
