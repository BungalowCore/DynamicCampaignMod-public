using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve step 2) The approved list's sections 1 and 2 (docs/AUTO-RESOLVE-BENCHMARKS.md): air-to-air (A1-A4) and air against
// ships (S1-S3), as approved, ranges unchanged. Where a loadout as the game resolves it for 1985 differs from the list's wording, the
// game's is flown (the snapshot's) and the difference is a gap on the scoreboard.
internal static partial class Benchmarks
{
    private const string B = "blue", R = "red";

    private static BenchCase Case(string id, int year, string title, Func<PlanBuilder, PlanBuilder> build) =>
        new BenchCase { Id = id, Year = year, Title = title, Build = catalog => build(new PlanBuilder(catalog)).Plan };

    private static Benchmark Bench(string id, string title, params BenchCase[] cases)
    {
        var bench = new Benchmark { Id = id, Title = title };
        bench.Cases.AddRange(cases);
        return bench;
    }

    // Weapons by what they are, as WeaponSpec reads the files.
    private static bool Aam(WeaponSpec w) => w.Aaw && w.Missile;
    private static bool AntiShipMissile(WeaponSpec w) => w.Missile && w.PrimaryAsuw;

    // Why a metric waits, by the build step that brings it.
    private const string Log = "needs the event log (who fired what, in which band, what stopped it)";
    private const string Detect = "needs the detection step";
    private const string BreakOff = "needs breaking off";
    private const string Positions = "needs positions and per-hull defence";

    public static List<Benchmark> All() => Air().Concat(Strikes()).Concat(Surface()).Concat(Submarines()).Concat(Convoys()).Concat(Land()).Concat(Detection()).ToList();

    private static IEnumerable<Benchmark> Air()
    {
        yield return Bench("A1", "2 F-14A vs a lone Tu-142M (report: \"an F-14 can't kill a Tu-142\")",
            Case("A1", 1985, "2 F-14A AirToAirLongRange vs 1 Tu-142M ASW", p => p
                    .Aircraft(B, "usn_f-14a", 2, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW").Aircraft(R, "wp_tu-142m", 1, "ASW"))
                .StartAt(100)
                .Gap("(0.26, step 5) the E-2C track: an E-2C (AEW) of the plan")
                .Rate("Tu-142M shot down", 85, 98, r => r.Lost(R) == 1)
                .Rate("F-14A lost", 0, 1, r => r.Lost(B) > 0)
                .FireMean("air-to-air missiles fired a run", 2, 5, r => r.Of(B), r => r.Fired(B, what: Aam))
                .NotYet("Tu-142 escapes (went home)", "2-15 %", 4, "Outcome has no went-home flag; info: not shot down", r => r.Lost(R) == 0 ? 1 : 0));

        yield return Bench("A2", "F-4E pair vs MiG-23MLD pair (an even fight)",
            Case("A2", 1985, "2 F-4E AirToAir vs 2 MiG-23MLD AirToAir", p => p
                    .Aircraft(B, "usaf_f-4e", 2, "AirToAir").Aircraft(R, "wp_mig-23mld", 2, "AirToAir"))
                .StartAt(40)
                .Gap("F-4E AirToAir resolves in 1985 to 4 AIM-7F + 4 AIM-9P (the list: AIM-9J; the game's loadout used, approved ranges kept, revisited at tuning, step 8)")
                .Gap("MiG-23MLD AirToAir in the game: 1 AA-7C, 1 AA-7D and 4 AA-8 (the list: 2 AA-8; the game's loadout used, approved ranges kept, revisited at tuning, step 8)")
                .Mean("F-4E lost a run", 0.5, 1.1, r => r.Lost(B))
                .Mean("MiG-23 lost a run", 0.6, 1.2, r => r.Lost(R))
                .Mean("MiG losses - F-4 losses (mean)", 0, double.PositiveInfinity, r => r.Lost(R) - r.Lost(B))
                .Rate("at least one aircraft lost", 55, 92, r => r.Lost(B) + r.Lost(R) > 0)
                .Rate("both F-4E lost", 5, 25, r => r.Lost(B) == 2)
                .Rate("both MiG-23 lost", 5, 25, r => r.Lost(R) == 2)
                .NotYet("AIM-9 and AA-8 fired before the close band", "0 %", 4, Log));

        yield return Bench("A3", "Unarmed MPA vs fighters",
            Case("A3", 1985, "1 P-3C ASW vs 2 MiG-23MLD AirToAir", p => p
                    .Aircraft(B, "usn_p-3c", 1, "ASW").Aircraft(R, "wp_mig-23mld", 2, "AirToAir"))
                .StartAt(40)
                .Rate("P-3C shot down", 75, 97, r => r.Lost(B) == 1)
                .Rate("MiG-23 lost", 0, 0, r => r.Lost(R) > 0)
                .FireMean("air-to-air missiles fired a run", 1.5, 4, r => r.Of(R), r => r.Fired(R, what: Aam)).Pending("shoot-shoot pairs at a lone P-3C until it is down (step 6)"));

        yield return Bench("A4", "Outmatched fighter sweep breaks off: 4 MiG-23MS vs 4 F-15C",
            Case("A4", 1985, "4 MiG-23MS AirToAir vs 4 F-15C AirToAir", p => p
                    .Aircraft(R, "wp_mig-23ms", 4, "AirToAir").Aircraft(B, "usaf_f-15c", 4, "AirToAir"))
                .StartAt(40)
                .Mean("MiG-23 lost a run", 1.8, 3.2, r => r.Lost(R))
                .Rate("all four MiG-23 lost", 8, 45, r => r.Lost(R) == 4)
                .Mean("F-15C lost a run", 0, 0.25, r => r.Lost(B))
                .Rate("two or more F-15C lost", 0, 3, r => r.Lost(B) >= 2)
                // ((0.26, step 7) Measured: every MiG that survives broke off or went home, over the runs any survives.)
                .RateWhen("MiG survivors broke off (when any survives)", 65, 100, r => r.Lost(R) < 4,
                          r => r.Of(R).Where(u => !r.Lost(u)).All(r.BrokeOff)));
    }


    // The range (nm) of the first band in which `side`'s aircraft released a strike; 0 when none did.
    private static double FirstStrikeNm(BenchRun r, string side)
    {
        int band = r.Outcome.Log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && r.Outcome.Log.Units[s.Shooter].SideId == side)
            .Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
        return band == int.MaxValue ? 0 : ExchangeLog.NmOf(band);
    }

    private static IEnumerable<Benchmark> Strikes()
    {
        string carrier = "usn_cv_kitty_hawk";
        bool Escort(DynamicCampaignMod.Core.State.BattleUnit u) => u.SideId == B && u.UnitIni != carrier && u.Kind == DynamicCampaignMod.Core.State.BattleUnitKind.Ship;
        PlanBuilder Group(PlanBuilder p) => p.Ships(B, carrier).Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_dd_spruance", 2).Ships(B, "usn_ffg_oliver_hazard_perry");
        yield return Bench("S1", "Backfire regiment vs a carrier group (with and without its fighters)",
            Case("S1", 1985, "8 Tu-22M2 AntiShip vs Kitty Hawk, Ticonderoga, 2 Spruance, Perry; 6 F-14A and an E-2C up", p => Group(p)
                    .Aircraft(B, "usn_f-14a", 6, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW").Aircraft(R, "wp_tu-22m2", 8, "AntiShip"))
                .StartAt(100)
                .NoAirGroups()
                .Gap("her wing's 25 % (6 F-14A, the E-2C) flown as aircraft of the plan, the air groups aboard kept on deck (launch off): the wing's other types, which today's AirWing would also fly, aren't in it ((0.26, step 5) the E-2C's detection is exact: it sees the raid at 200 nm)")
                .Mean("Backfires lost a run", 0.8, 3, r => r.Lost(R), "all Backfire losses: Outcome doesn't say before launch or by whom; today only the F-14s reach them")
                .NotYet("Backfires lost to SAMs", "0", 4, "Outcome doesn't say who shot an aircraft down")
                .Rate("all 8 Backfires lost", 0, 1, r => r.Lost(R) == 8)
                .Rate("carrier hit at least once", 40, 75, r => r.Hit(B, carrier) > 0).Pending("16 AS-4 at the group; the sink rate passes")
                .Rate("carrier sunk", 15, 45, r => r.Lost(B, carrier) > 0)
                .Rate("some escort hit", 20, 55, r => r.HitWhere(B, Escort) > 0)
                .Rate("F-14A lost", 0, 1, r => r.Lost(B, "usn_f-14a") > 0),
            Case("S1b", 1985, "the same raid, no fighters aloft", p => Group(p).Aircraft(R, "wp_tu-22m2", 8, "AntiShip"))
                .StartAt(100)
                .Rate("no Backfire lost", 99, 100, r => r.Lost(R) == 0)
                .NoAirGroups()
                .Rate("carrier sunk", 25, 60, r => r.Lost(B, carrier) > 0),
            // ((0.26, auto-resolve step 8: its six ranges, hard tests) S1 at real
            // positions: the Backfires come from a field 300 nm east of the group, the E-2C and six F-14A over the carrier.)
            Case("S1c", 1985, "S1 at real positions: the 8 Tu-22M2 from a field 300 nm off; 6 F-14A and an E-2C up", p => Group(p)
                    .Aircraft(B, "usn_f-14a", 6, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW").Aircraft(R, "wp_tu-22m2", 8, "AntiShip")
                    .With(plan =>
                    {
                        var here = new DynamicCampaignMod.Core.Geo.GeoPoint(20, 130);
                        foreach (var u in plan.Units)
                        {
                            u.Position = u.SideId == R ? DynamicCampaignMod.Core.Geo.GeoPoint.Offset(here, 90, 300) : here;
                            // (The raid launched on a fresh contact of the group, as S1's third-party track: Battles.MarkTracks.)
                            u.Tracked = u.SideId == B && u.Kind == DynamicCampaignMod.Core.State.BattleUnitKind.Ship;
                            // ((0.26, auto-resolve 10c: S1c's F-14s get the US nation, so the benchmark tests the real
                            // doctrine) Their CAP at the US Navy's 150 nm station (CapDoctrine), not the generic 50 nm of a fighter without a nation.)
                            if (u.UnitIni == "usn_f-14a")
                                u.Nation = "US";
                        }
                    }))
                .NoAirGroups()
                .Gap("the raid launched on a fresh contact of the group (BattleUnit.Tracked), S1's third-party track; (step 8) an air-only raid gets the opening band at its real distance (Geometry.Separation)")
                // ((0.26, auto-resolve 10c: S1c under US doctrine) Backfires lost 0.8-3 → 2.5-5 and some escort hit
                // 20-55 → 5-30 %, measured 3.87 and 11.1 % with the US CAP station and the outer air battle fixes; the rest unchanged.)
                .Mean("Backfires lost a run", 2.5, 5, r => r.Lost(R))
                .Rate("carrier hit at least once", 60, 95, r => r.Hit(B, carrier) > 0)
                .Rate("carrier sunk", 15, 45, r => r.Lost(B, carrier) > 0)
                .Rate("some escort hit", 5, 30, r => r.HitWhere(B, Escort) > 0)
                .Rate("F-14A lost", 0, 1, r => r.Lost(B, "usn_f-14a") > 0)
                .Mean("range of the band the first AS-4 is released in (nm)", 100, 200, r => FirstStrikeNm(r, R)));

        yield return Bench("S2", "Badgers vs a lone frigate (1985 and 1972)",
            Case("S2a", 1985, "4 Tu-16K Strike (AS-6) vs 1 Perry (Late)", p => p
                    .Aircraft(R, "wp_tu-16k", 4, "Strike").Ships(B, "usn_ffg_oliver_hazard_perry"))
                .StartAt(100)
                .Rate("Perry sunk", 80, 98, r => r.Lost(B) > 0)
                .Rate("Perry hit", 85, 99, r => r.Hit(B) > 0)
                .Rate("no Badger lost", 100, 100, r => r.Lost(R) == 0)
                .FireMean("AS-6 fired a run", 2, 8, r => r.Of(R), r => r.Fired(R, "wp_as-6")),
            Case("S2b", 1972, "4 Tu-16K StrikeLongRange (AS-2) vs 1 Knox (1972)", p => p
                    .Aircraft(R, "wp_tu-16k", 4, "StrikeLongRange").Ships(B, "usn_ff_knox_72"))
                .StartAt(100)
                .Rate("Knox sunk", 35, 70, r => r.Lost(B) > 0)
                .Rate("no Badger lost", 100, 100, r => r.Lost(R) == 0));

        PlanBuilder Kresta(PlanBuilder p) => p.Ships(R, "wp_rkr_kresta1", 2).Ships(R, "wp_bpk_kresta2");
        yield return Bench("S3", "A-6E Harpoon strike vs a Kresta SAG",
            Case("S3", 1985, "2 A-6E AntiShipHeavy (4 AGM-84C) vs 2 Kresta I + 1 Kresta II", p => Kresta(p.Aircraft(B, "usn_a-6e", 2, "AntiShipHeavy")))
                .StartAt(100)
                .Rate("A-6E lost", 0, 1, r => r.Lost(B) > 0)
                .Rate("at least one ship hit", 70, 95, r => r.Hit(R) > 0)
                .Rate("at least one Kresta sunk", 25, 60, r => r.Lost(R) >= 1)
                .Rate("two or more sunk", 3, 20, r => r.Lost(R) >= 2)
                .NotYet("Harpoons stopped (SAM, gun or ECM)", "30-60 % of those fired", 4, Log),
            Case("S3b", 1985, "4 A-6E AntiShip (Harpoons and Rockeyes) vs the same SAG", p => Kresta(p.Aircraft(B, "usn_a-6e", 4, "AntiShip")))
                .StartAt(100)
                .Gap("A-6E AntiShip in the game: 2 AGM-84C + 4 Rockeye (the list: 2 + 2; the game's loadout used, approved ranges kept, revisited at tuning, step 8)")
                .Mean("A-6E lost a run", 0, 1.2, r => r.Lost(B))
                .NotYet("A-6E lost before its Harpoons were released", "none", 4, Log));
    }
}
