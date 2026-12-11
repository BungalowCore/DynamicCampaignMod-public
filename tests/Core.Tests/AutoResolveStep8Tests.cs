using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 8) The rules added while the benchmarks were tuned: a
// submarine's surprise spread, sonobuoys as the search, guns spreading their fire like the commander, no installation-only weapon at a
// mobile unit ashore, a site's own SAMs. On the 1985 snapshot through AutoResolve.Resolve and its event log, seeded.
internal static class AutoResolveStep8Tests
{
    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);

    private static BattlePlan Placed(BattlePlan plan, double east)
    {
        foreach (BattleUnit unit in plan.Units)
            unit.Position = unit.SideId == B ? Here : GeoPoint.Offset(Here, 90, east);
        return plan;
    }

    private static List<AutoResolve.Outcome> Fights(Func<BattlePlan> plan, int seeds, IReadOnlyDictionary<string, Dictionary<string, int>> fired = null) =>
        Enumerable.Range(0, seeds).Select(seed => AutoResolve.Resolve(plan(), SnapshotCatalog.Load(1985), seed, alreadyFired: fired, launch: false)).ToList();

    private static List<LogSalvo> Salvos(AutoResolve.Outcome o, string tag, LogPhase phase) =>
        o.Log.UnitOf(tag) is LogUnit u ? o.Log.Salvos.Where(s => s.Shooter == u.Id && s.Phase == phase && s.Rounds > 0).ToList() : new List<LogSalvo>();

    // The ships a salvo's rounds hit or (missed) were aimed at: a hit names its target; the commander's aim is the salvo's Count in the
    // log. Here: the distinct targets hit in the first band, over many runs, and the salvos of that band.
    // (In its surprise band a submarine fires a spread at SEVERAL ships at once, as many targets as it has tubes ready, about
    // 1-2 torpedoes each, merchants and escorts alike by value; afterwards normal targeting.) A Kilo unseen 8 nm from four freighters: in its
    // first band it fires one salvo at each of several of them (one torpedo or two each), nothing more that band.
    public static void ASubmarineSpreadsItsSurprise()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (AutoResolve.Outcome o in Fights(() => Placed(new PlanBuilder(catalog).Ships(R, "wp_ss_kilo").Ships(B, "civ_ms_freighter_a", 4).Plan, 8), 30))
        {
            List<LogSalvo> torpedoes = Salvos(o, "red-wp_ss_kilo-0", LogPhase.Torpedo);
            int first = torpedoes.Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
            List<LogSalvo> spread = torpedoes.Where(s => s.Band == first).ToList();
            Assert.True(spread.Count >= 2 && spread.All(s => s.Rounds <= 2), $"the spread: {string.Join(", ", spread.Select(s => s.Rounds))} torpedoes in its first band's salvos");
        }
    }

    // (An ASW aircraft finds submarines by dropping sonobuoys; with no buoys left it cannot find a submarine; helicopters with dipping
    // sonar don't need buoys.) A P-3C over a Victor III (nuclear: no snorkel to see) finds it with its buoys; the same P-3C come in with every
    // buoy already used never finds it. A Ka-27 with its buoys used still finds it with its dipping sonar.
    public static void SonobuoysAreTheSearch()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan P3() => new PlanBuilder(catalog).Aircraft(B, "usn_p-3c", 1, "ASW").Ships(R, "wp_ssn_victor3").Plan;
        Dictionary<string, Dictionary<string, int>> NoBuoys(string tag, params string[] buoys) =>
            new Dictionary<string, Dictionary<string, int>> { [tag] = buoys.ToDictionary(b => b, _ => 999) };
        bool Found(AutoResolve.Outcome o) => o.Log.Events.Any(e => e.Kind == LogEventKind.Detected && e.Unit == o.Log.UnitOf("red-wp_ssn_victor3-0").Id);
        string p3 = P3().Units.Single(u => u.SideId == B).Tag;
        int with = Fights(P3, 100).Count(Found);
        int without = Fights(P3, 100, NoBuoys(p3, "usn_ssq-41", "usn_ssq-53", "usn_ssq-62")).Count(Found);
        // ((0.26, auto-resolve 10c: the barrier patrol) Its buoy pattern reaches WeaponExchange.BuoyPatternNm (10 nm)
        // round where it is on its barrier ahead, no longer 50 nm round its ships: found in fewer runs than the 50 before, still in some.)
        Assert.True(with >= 10 && without == 0, $"a P-3C finds the Victor III in {with} runs with its buoys, {without} without");
        BattlePlan Ka27() => new PlanBuilder(catalog).Aircraft(B, "wp_ka-27", 1, "ASW").Ships(R, "wp_ssn_victor3").Plan;
        string ka = Ka27().Units.Single(u => u.SideId == B).Tag;
        // ((10c) Its VGS-3 dipping sonar hears 6 km (3.2 nm) round where it is: fought in the 3 nm band, where it reaches.)
        int dipping = Enumerable.Range(0, 100).Select(seed => AutoResolve.Resolve(Ka27(), catalog, seed, alreadyFired: NoBuoys(ka, "wp_rgb-nm1"), launch: false,
                                                                                   firstBand: WeaponExchange.Band(3), bands: 1)).Count(Found);
        Assert.True(dipping > 0, $"a Ka-27 with no buoys left finds it with its dipping sonar in {dipping} runs (a P-3C without buoys {without})");
    }

    // (Guns spread their fire like the commander.) An Iowa 10 nm off a coast of five sites: her 16-inch rounds of a band
    // go at more than one of them (each until expected destroyed), not the whole burst at one.
    public static void GunsSpreadTheirFireLikeTheCommander()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        int spread = 0;
        foreach (AutoResolve.Outcome o in Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_bb_iowa").Land(R, "wp_mbt_t-72a", 5)
                                                                .With(p => p.Engagement.Landing = null).Plan, 10), 20))
        {
            List<LogSalvo> guns = Salvos(o, "blue-usn_bb_iowa-0", LogPhase.Gun).Where(s => s.Weapon == "usn_cal_406mm").ToList();
            if (guns.GroupBy(s => s.Band).Any(g => g.Count() >= 2))
                spread++;
        }
        Assert.True(spread >= 15, $"the 16-inch burst spread over several targets in a band in {spread} of 20 runs");
    }

    // (TLAM-C never at mobile targets, read from the game's files.) A TLAM-C (LandAttackCapability Installation) is never fired at
    // an SA-8 launcher ([General] IsMobile=True), and the SA-8 fires its own SA-8s (its file's 18), not a missile made from its rating.
    public static void InstallationOnlyWeaponsSpareMobileUnits()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        Assert.True(catalog.Ship("wp_sa-8_launcher").IsMobile && !catalog.Ship("wp_sam_site_sa-3").IsMobile, "IsMobile read: the SA-8 moves, an SA-3 site doesn't");
        Assert.True(catalog.Weapon("usn_rgm-109c").LandInstallationOnly && !catalog.Weapon("usn_mk-83").LandInstallationOnly, "a TLAM-C strikes installations only, a bomb anything");
        foreach (AutoResolve.Outcome o in Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_bb_iowa").Land(R, "wp_sa-8_launcher").Plan, 60), 10))
        {
            Assert.True(!(o.Fired.TryGetValue("blue-usn_bb_iowa-0", out var f) && f.ContainsKey("usn_rgm-109c")), "no TLAM-C at the SA-8");
            Assert.True(o.Fired.Values.SelectMany(w => w.Keys).All(k => !k.StartsWith("ground-")), "nothing made from a rating fired");
        }
        Assert.True(WeaponExchange.SiteAirDefence(catalog, "wp_sam_site_sa-3").SequenceEqual(new Dictionary<string, int> { ["wp_sa-3"] = 32 })
                    && WeaponExchange.SiteAirDefence(catalog, "wp_zsu-57").ContainsKey("wp_cal_57mm_zsu"), "a site's own: 32 SA-3; a ZSU-57's 57 mm guns");
    }

    // (Air strikes open the battle in the 200 nm opening band: a strike within its radius, AircraftSpec.RangeNm / 2,
    // of a target its side sees that far strikes in the opening band if its flight to its release point fits the half hour at its cruise speed,
    // else one band later; land-based strikers within radius alike.) A Perry 180 nm from a Luda I (HY-1A, 43 nm), an E-2C over her (it sees
    // 200 nm), and A-6Es with Harpoons (released at 52 nm) coming from where they are: one 190 nm from the Luda (138 nm to fly, within the
    // half hour: it strikes in the opening band), one 300 nm off (248 nm: within its radius, too far for the half hour: exactly one band
    // later). The same with the sides' roles swapped (the A-6Es the enemy's). Without the A-6Es nobody reaches at 180 nm: no opening band; one
    // beyond its radius opens none either, and beside one that does, it doesn't strike in the opening band.
    public static void StrikesOpenTheBattle()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        AircraftSpec a6 = catalog.Aircraft("usn_a-6e");
        double radius = WeaponExchange.StrikeRadiusNm(a6, a6.Loadout("AntiShipHeavy"));
        GeoPoint luda = GeoPoint.Offset(Here, 90, 180);
        BattlePlan Plan(bool enemyStrikes, params double[] a6At)
        {
            var builder = new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry").Aircraft(B, "usn_e-2c", 1, "AEW");
            if (a6At.Length > 0)
                builder = builder.Aircraft(B, "usn_a-6e", a6At.Length, "AntiShipHeavy");
            BattlePlan plan = builder.Ships(R, "plan_dd_luda1").Plan;
            foreach (BattleUnit unit in plan.Units)
                unit.Position = unit.SideId == R ? luda : Here;
            List<BattleUnit> a6s = plan.Units.Where(u => u.UnitIni == "usn_a-6e").ToList();
            for (int i = 0; i < a6s.Count; i++)
                a6s[i].Position = GeoPoint.Offset(luda, 270, a6At[i]);
            if (enemyStrikes)
            {
                plan.Engagement.PlayerSideId = R;
                plan.Engagement.EnemySideId = B;
            }
            return plan;
        }
        Assert.True(radius >= 300 && a6.CruiseKnots * AutoResolve.RoundHours >= 138 && a6.CruiseKnots * AutoResolve.RoundHours < 248,
            $"the set-up: an A-6E's strike radius {radius:0} nm, {a6.CruiseKnots * AutoResolve.RoundHours:0} nm in half an hour");
        foreach (AutoResolve.Outcome o in Fights(() => Plan(false), 10).Concat(Fights(() => Plan(false, radius + 40), 10)))
            Assert.True(o.Log.Bands[0] == ExchangeLog.KeyOf(100), $"no striker in its radius: the battle starts at 100 nm (first band {ExchangeLog.NmOf(o.Log.Bands[0]):0} nm)");
        int First(AutoResolve.Outcome o, string tag) => Salvos(o, tag, LogPhase.Strike).Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
        int later = 0;
        foreach (bool enemyStrikes in new[] { false, true })
            foreach (AutoResolve.Outcome o in Fights(() => Plan(enemyStrikes, 190, 300), 20))
            {
                int opening = o.Log.Bands[0];
                string side = enemyStrikes ? "the enemy's" : "ours";
                Assert.True(opening < ExchangeLog.KeyOf(100), $"{side}: the opening band fought (first band {ExchangeLog.NmOf(opening):0} nm)");
                Assert.True(First(o, "blue-usn_a-6e-0") == opening, $"{side}: the A-6E 190 nm off strikes in the opening band ({First(o, "blue-usn_a-6e-0")}, opening {opening})");
                // (Unless the opening band ended it: the Luda sunk or gone.)
                if (o.Log.Bands.Count < 2)
                    continue;
                later++;
                Assert.True(First(o, "blue-usn_a-6e-1") == o.Log.Bands[1],
                    $"{side}: the A-6E 300 nm off strikes exactly one band later ({First(o, "blue-usn_a-6e-1")}, the second band {o.Log.Bands[1]})");
            }
        Assert.True(later >= 10, $"a second band fought in {later} of 40 runs");
        foreach (AutoResolve.Outcome o in Fights(() => Plan(false, 190, radius + 40), 20))
            Assert.True(o.Log.Bands[0] < ExchangeLog.KeyOf(100) && First(o, "blue-usn_a-6e-1") != o.Log.Bands[0],
                $"one beyond its radius strikes nothing in the opening band ({First(o, "blue-usn_a-6e-1")})");
    }

    // (An air-only raid on ships gets the opening band at the raid's real distance (up to 200 nm) when a spotter sees
    // the target and a striker is within its radius, even with no enemy surface ships.) Eight Backfires (AS-4, released at 100 nm) 300 nm from
    // a Kitty Hawk and a Ticonderoga, launched on a fresh contact of them (BattleUnit.Tracked): the battle opens with the 200 nm band and the
    // AS-4s go in it; with no track (no spotter: nothing of red sees them at 200 nm) the battle starts at 100 nm.
    public static void AnAirOnlyRaidOpensTheBattle()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan(bool tracked)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga").Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.Position = unit.SideId == R ? GeoPoint.Offset(Here, 90, 300) : Here;
                unit.Tracked = tracked && unit.SideId == B;
            }
            return plan;
        }
        foreach (AutoResolve.Outcome o in Fights(() => Plan(true), 10))
        {
            int first = o.Log.Salvos.Where(s => s.Phase == LogPhase.Strike).Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
            Assert.True(o.Log.Bands[0] == ExchangeLog.KeyOf(200) && first == o.Log.Bands[0],
                $"tracked: the 200 nm band fought first ({ExchangeLog.NmOf(o.Log.Bands[0]):0} nm), the AS-4s in it ({ExchangeLog.NmOf(first):0} nm)");
        }
        foreach (AutoResolve.Outcome o in Fights(() => Plan(false), 10))
            Assert.True(o.Log.Bands[0] == ExchangeLog.KeyOf(100), $"no spotter: from 100 nm ({ExchangeLog.NmOf(o.Log.Bands[0]):0} nm)");
    }

    // (CAP fighters stand at their DOCTRINE CAP STATION distance from their group (US 150 nm, Soviet 25, Chinese 15)
    // and engage raiders once the raiders are within their air-to-air missile reach of that station, in any band, the opening band included.)
    // Six US F-14A over a Kitty Hawk and a Ticonderoga meet eight Backfires launched 300 nm off in the 200 nm opening band, before they release
    // (their AS-4s at 100 nm: the way in passes the 150 nm station): Phoenixes fired at them there, some shot down before release. A Soviet CAP
    // at 25 nm doesn't reach a raid releasing at 60 nm: 35 nm to go, beyond a MiG-23MLD's longest missile.
    public static void CapMeetsTheRaidAtItsStation()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        Assert.True(WeaponExchange.CapReachNm(150, 100, 200) == 0 && WeaponExchange.CapReachNm(25, 60, 100) == 35 && WeaponExchange.CapReachNm(150, 0, 40) == 110,
            "the reach a CAP station needs: on the raid's way 0; 35 nm short of its release; 110 beyond the band");
        double migReach = catalog.Aircraft("wp_mig-23mld").Loadout("AirToAir").Weapons.Keys.Select(catalog.Weapon).Where(w => w.Aaw && w.Missile).Max(w => w.RangeNm);
        Assert.True(WeaponExchange.CapReachNm(Doctrine.Soviet.CapNm, 60, 100) > migReach && Doctrine.UsNavy.CapNm == 150,
            $"a Soviet CAP (25 nm) and a raid releasing at 60 nm: {WeaponExchange.CapReachNm(Doctrine.Soviet.CapNm, 60, 100):0} nm, the MiG-23MLD reaches {migReach:0}");
        BattlePlan Plan()
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga").Aircraft(B, "usn_f-14a", 6, "AirToAirLongRange")
                .Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.Position = unit.SideId == R ? GeoPoint.Offset(Here, 90, 300) : Here;
                unit.Tracked = unit.SideId == B && unit.Kind == BattleUnitKind.Ship;
                if (unit.SideId == B)
                    unit.Nation = "USA";
            }
            return plan;
        }
        int downBefore = 0;
        foreach (AutoResolve.Outcome o in Fights(Plan, 20))
        {
            int opening = o.Log.Bands[0];
            List<LogSalvo> phoenixes = o.Log.Salvos.Where(s => s.Phase == LogPhase.Air && s.Weapon == "usn_aim-54a" && s.Band == opening).ToList();
            Assert.True(opening == ExchangeLog.KeyOf(200) && phoenixes.Count > 0, $"Phoenixes in the 200 nm opening band ({phoenixes.Count} salvos, first band {ExchangeLog.NmOf(opening):0} nm)");
            if (o.Log.Events.Any(e => e.Kind == LogEventKind.Lost && e.Band == opening && o.Log.Units[e.Unit].UnitIni == "wp_tu-22m2"))
                downBefore++;
        }
        Assert.True(downBefore >= 10, $"Backfires shot down in the opening band in {downBefore} of 20 runs");
    }

    // An aircraft given another band to join in by the opening band's strikes has its bingo counted from that
    // band (WeaponExchange.JoinsBand), not from the one PrepareBreakOff set it from.
    public static void AnOpeningStrikesBingoCountsFromItsBand()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var unit = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, Battle = new BattleUnit { Tag = "a6", UnitIni = "usn_a-6e", LoadoutName = "AntiShipHeavy", Kind = BattleUnitKind.Aircraft } };
        WeaponExchange.JoinsBand(unit, 0, catalog);
        int fromFirst = unit.BingoRound;
        WeaponExchange.JoinsBand(unit, 1, catalog);
        Assert.True(unit.JoinsAt == 1 && unit.BingoRound == fromFirst + 1 && fromFirst >= 0, $"bingo after band {fromFirst} joining in the first band, {unit.BingoRound} joining a band later");
    }

    // (Sonobuoys carry over only.) Buoys laid count within the battle and come off what a battle
    // continued (BattleExit: alreadyFired) carries, but they aren't a stocked item: none in what the exchange reports fired (Outcome.Fired).
    // And (D3b, the locked rule) helicopters fly at sea state 6, not from 7.
    public static void BuoysCarryOverOnlyAndHelicoptersStayDownFromSeaState7()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (AutoResolve.Outcome o in Fights(() => new PlanBuilder(catalog).Aircraft(B, "usn_p-3c", 1, "ASW").Ships(R, "wp_ssn_victor3").Plan, 20))
            Assert.True(o.Fired.Values.SelectMany(w => w.Keys).All(k => catalog.Weapon(k).Category != AmmoCategory.Sonobuoy), "no sonobuoy in Outcome.Fired");
        bool Helicopters(int sea) => Enumerable.Range(0, 10).Any(seed =>
        {
            // (A Victor III about: the helicopters' job; without a submarine the wings fly no helicopter.)
            BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Ships(R, "wp_bpk_kresta2").Ships(R, "wp_ssn_victor3").Plan, 40);
            plan.Weather = new BattleWeather { SeaState = sea };
            return AutoResolve.Resolve(plan, catalog, seed).Log.Units.Any(u => u.Virtual && u.CarrierTag != null && catalog.Aircraft(u.UnitIni).Helicopter);
        });
        Assert.True(Helicopters(6) && !Helicopters(7), $"helicopters fly at sea state 6 ({Helicopters(6)}), not at 7 ({Helicopters(7)})");
    }
}