using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve 10c, "The outer air battle check") A: a CAP's
// reach against a raider runs along its way in from where it started, not from the band's range; C1: a carrier's wing fighters fly CAP
// from the first band against a raid; C2: against a bomber raid they take their intercept loadout. On the 1985 snapshot, seeded.
internal static class OuterAirBattleTests
{
    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);

    private static List<AutoResolve.Outcome> Fights(Func<BattlePlan> plan, int seeds, bool launch) =>
        Enumerable.Range(0, seeds).Select(seed => AutoResolve.Resolve(plan(), SnapshotCatalog.Load(1985), seed, launch: launch)).ToList();

    private static int FirstRelease(AutoResolve.Outcome o) =>
        o.Log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && o.Log.Units[s.Shooter].UnitIni == "wp_tu-22m2").Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();

    private static bool AtBackfire(AutoResolve.Outcome o, LogSalvo s) => s.Aim >= 0 && o.Log.Units[s.Aim].UnitIni == "wp_tu-22m2";

    // (A) Six US F-14A ("AirToAirLongRange": 1 AIM-54A, 2 AIM-7M, 2 AIM-9M) over a Kitty Hawk and a Ticonderoga, an Oscar 80 nm off (the
    // battle starts at 80 nm, no opening band) and eight Backfires launched 300 nm off, which join a band late, in the 40 nm band. Their way
    // in from 300 nm to their release at 100 passes the 150 nm station: the CAP needs no reach, so its Sparrows fire at them in the band
    // they release in, not only its Phoenixes (before: the way in taken as [40, 100], the station 50 nm off it, beyond an AIM-7M's 38 nm).
    public static void TheCapMeetsARaidOnItsWayInFromBeyondTheBand()
    {
        Assert.True(WeaponExchange.CapReachNm(150, 100, Math.Max(40, 300)) == 0 && WeaponExchange.CapReachNm(150, 100, 40) == 50,
            "the station on a way in from 300 nm needs no reach; on [40, 100] it needed 50 nm");
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan()
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga").Aircraft(B, "usn_f-14a", 6, "AirToAirLongRange")
                .Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Ships(R, "wp_ssgn_oscar1").Plan;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.Position = unit.SideId == B ? Here : unit.Kind == BattleUnitKind.Aircraft ? GeoPoint.Offset(Here, 90, 300) : GeoPoint.Offset(Here, 80, 80);
                unit.Tracked = unit.SideId == B && unit.Kind == BattleUnitKind.Ship;
                if (unit.SideId == B)
                    unit.Nation = "US";
            }
            return plan;
        }
        int sparrows = 0, runs = 0;
        foreach (AutoResolve.Outcome o in Fights(Plan, 20, launch: false))
        {
            int release = FirstRelease(o);
            if (release == int.MaxValue)
                continue;
            runs++;
            Assert.True(ExchangeLog.NmOf(o.Log.Bands[0]) < 100 && ExchangeLog.NmOf(release) < 100,
                $"the battle from the Oscar's 80 nm, the raid releasing in a nearer band ({ExchangeLog.NmOf(o.Log.Bands[0]):0}, {ExchangeLog.NmOf(release):0} nm)");
            sparrows += o.Log.Salvos.Count(s => s.Phase == LogPhase.Air && s.Weapon == "usn_aim-7m" && s.Band == release && AtBackfire(o, s));
        }
        Assert.True(runs >= 15 && sparrows >= runs, $"AIM-7M salvos at the Backfires in their release band: {sparrows} over {runs} runs");
    }

    // (C1) A pure Backfire raid from 300 nm on a Kitty Hawk with her wing (nothing else of the enemy nearer): her F-14s are on her CAP from
    // the first band, so they meet the raid in the band it releases in (the 200 nm opening band) and down some before release. Before, they
    // came in by her distance from the raid, a band late, after it had released and gone home.
    public static void AWingInterceptsAPureRaidBeforeRelease()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan()
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga").Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.Position = unit.SideId == R ? GeoPoint.Offset(Here, 90, 300) : Here;
                unit.Tracked = unit.SideId == B;
                unit.Nation = unit.SideId == B ? "US" : "USSR";
            }
            return plan;
        }
        int downBefore = 0;
        foreach (AutoResolve.Outcome o in Fights(Plan, 20, launch: true))
        {
            int release = FirstRelease(o);
            List<LogSalvo> wing = o.Log.Salvos.Where(s => s.Phase == LogPhase.Air && o.Log.Units[s.Shooter].UnitIni == "usn_f-14a" && o.Log.Units[s.Shooter].Virtual
                                                          && s.Band == release && AtBackfire(o, s)).ToList();
            Assert.True(release == o.Log.Bands[0] && wing.Count > 0, $"the wing's F-14s fire at the raid in its release band ({wing.Count} salvos, release {ExchangeLog.NmOf(release):0} nm)");
            var released = new HashSet<int>(o.Log.Salvos.Where(s => s.Phase == LogPhase.Strike).Select(s => s.Shooter));
            if (o.Log.Events.Any(e => e.Kind == LogEventKind.Lost && o.Log.Units[e.Unit].UnitIni == "wp_tu-22m2" && !released.Contains(e.Unit)))
                downBefore++;
        }
        Assert.True(downBefore >= 15, $"Backfires shot down before release in {downBefore} of 20 runs");
    }

    // (C2) Against a bomber raid a carrier wing's fighters fly their intercept loadout where the type has one (AirRoles.Intercept): an
    // F-14A's "AirToAirIntercept" (4 AIM-54A), a multirole F-4J's cover its 6 Sparrows; an F/A-18, which has none, as before; with no raid
    // (a fighter sweep) the F-14A keeps its first air-to-air loadout. In a battle: the wing's F-14s fire more than one Phoenix each at a
    // Backfire raid, never more than one at a MiG-23 sweep.
    public static void AWingFliesItsInterceptLoadoutAgainstBombers()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        AircraftSpec tomcat = catalog.Aircraft("usn_f-14a"), phantom = catalog.Aircraft("usn_f-4j"), hornet = catalog.Aircraft("usn_fa-18a");
        Assert.True(WeaponExchange.AirWingLoadout(tomcat, true, true, false, catalog: catalog, bombers: true)?.Name == "AirToAirIntercept"
                    && WeaponExchange.AirWingLoadout(tomcat, true, true, false, catalog: catalog)?.Name == "AirToAirLongRange",
            "an F-14A: its intercept loadout against bombers, its first air-to-air one otherwise");
        Assert.True(WeaponExchange.AirWingLoadout(phantom, true, false, false, catalog: catalog, bombers: true)?.Name == "AirToAirIntercept"
                    && WeaponExchange.AirWingLoadout(hornet, true, false, false, catalog: catalog, bombers: true)?.Name == WeaponExchange.AirWingLoadout(hornet, true, false, false, catalog: catalog)?.Name
                    && WeaponExchange.AirWingLoadout(hornet, true, true, false, catalog: catalog, bombers: true)?.Name == WeaponExchange.AirWingLoadout(hornet, true, true, false, catalog: catalog)?.Name,
            $"an F-4J's cover its intercept loadout ({WeaponExchange.AirWingLoadout(phantom, true, false, false, catalog: catalog, bombers: true)?.Name}); an F/A-18 (none) as before, striking ships as before");
        BattlePlan Plan(string enemy, string loadout, double nm)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_kitty_hawk").Aircraft(R, enemy, 6, loadout).Plan;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.Position = unit.SideId == R ? GeoPoint.Offset(Here, 90, nm) : Here;
                unit.Tracked = unit.SideId == B;
                unit.Nation = unit.SideId == B ? "US" : "USSR";
            }
            return plan;
        }
        int Phoenixes(AutoResolve.Outcome o) => o.Log.Units.Where(u => u.UnitIni == "usn_f-14a" && u.Virtual)
            .Select(u => o.Log.Salvos.Where(s => s.Shooter == u.Id && s.Weapon == "usn_aim-54a").Sum(s => s.Rounds)).DefaultIfEmpty(0).Max();
        List<AutoResolve.Outcome> raid = Fights(() => Plan("wp_tu-22m2", "AntiShip", 300), 10, launch: true);
        List<AutoResolve.Outcome> sweep = Fights(() => Plan("wp_mig-23mld", "AirToAir", 30), 10, launch: true);
        Assert.True(raid.Any(o => Phoenixes(o) > 1) && sweep.All(o => Phoenixes(o) <= 1) && sweep.Any(o => o.Log.Salvos.Any(s => s.Weapon == "usn_aim-54a")),
            $"Phoenixes an F-14A fires: {raid.Max(Phoenixes)} at the Backfires, {sweep.Max(Phoenixes)} at the MiG-23 sweep");
        // (A raid that never comes into the battle (8 Backfires 1,500 nm off) is no raid: against the MiG-23 sweep
        // beside it the F-14As keep their "AirToAirLongRange" loadout, one Phoenix each.)
        List<AutoResolve.Outcome> far = Fights(() =>
        {
            BattlePlan plan = Plan("wp_mig-23mld", "AirToAir", 30);
            foreach (int i in Enumerable.Range(0, 8))
                plan.Units.Add(new BattleUnit { Tag = $"far-backfire-{i}", SideId = R, UnitIni = "wp_tu-22m2", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip",
                                                Nation = "USSR", Position = GeoPoint.Offset(Here, 90, 1500) });
            return plan;
        }, 10, launch: true);
        Assert.True(far.All(o => Phoenixes(o) <= 1) && far.Any(o => o.Log.Salvos.Any(s => s.Weapon == "usn_aim-54a")) && far.All(o => !o.Log.Salvos.Any(s => s.Phase == LogPhase.Strike)),
            $"a raid that never arrives: Phoenixes an F-14A fires {far.Max(Phoenixes)}");
    }

    // (The scope of C1: a multirole-only wing (the Forrestal's F-4Js) still comes in by its carrier's distance against a
    // raid, so it meets none of a pure raid from 300 nm in the band the raid releases in; and a linked carrier far off (Arrival.Remote: 250 nm
    // west of her group, beyond its 200 nm join range) doesn't put her F-14As on the group's CAP from the first band either.
    public static void TheWingCapRuleKeepsItsScope()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Forrestal()
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cv_forrestal_75").Ships(B, "usn_cg_ticonderoga").Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.Position = unit.SideId == R ? GeoPoint.Offset(Here, 90, 300) : Here;
                unit.Tracked = unit.SideId == B;
                unit.Nation = unit.SideId == B ? "US" : "USSR";
            }
            return plan;
        }
        int WingAtRaid(AutoResolve.Outcome o, string type) =>
            o.Log.Salvos.Count(s => s.Phase == LogPhase.Air && o.Log.Units[s.Shooter].UnitIni == type && o.Log.Units[s.Shooter].Virtual && s.Band == FirstRelease(o) && AtBackfire(o, s));
        List<AutoResolve.Outcome> f4 = Fights(Forrestal, 10, launch: true);
        Assert.True(f4.All(o => FirstRelease(o) != int.MaxValue && WingAtRaid(o, "usn_f-4j") == 0),
            $"the Forrestal's F-4Js at the raid in its release band: {f4.Max(o => WingAtRaid(o, "usn_f-4j"))} salvos");

        BattlePlan Linked()
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_cv_kitty_hawk").Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
            var group = new TaskForce { Id = 1, SideId = B };
            var carrier = new TaskForce { Id = 2, SideId = B };
            plan.Engagement.Point = Here;
            plan.Engagement.Contacts.Add(group);
            plan.Engagement.Contacts.Add(carrier);
            plan.Engagement.Linked.Add(carrier.Id);
            foreach (BattleUnit unit in plan.Units)
            {
                bool cv = unit.UnitIni == "usn_cv_kitty_hawk";
                unit.Position = unit.SideId == R ? GeoPoint.Offset(Here, 90, 300) : cv ? GeoPoint.Offset(Here, 270, 250) : Here;
                unit.Tracked = unit.SideId == B && !cv;
                unit.Nation = unit.SideId == B ? "US" : "USSR";
                if (unit.SideId == B)
                    unit.TaskForce = cv ? carrier : group;
            }
            return plan;
        }
        List<AutoResolve.Outcome> linked = Fights(Linked, 10, launch: true);
        Assert.True(linked.All(o => FirstRelease(o) != int.MaxValue && WingAtRaid(o, "usn_f-14a") == 0),
            $"a linked carrier 250 nm off: her F-14As at the raid in its release band: {linked.Max(o => WingAtRaid(o, "usn_f-14a"))} salvos");
    }
}
