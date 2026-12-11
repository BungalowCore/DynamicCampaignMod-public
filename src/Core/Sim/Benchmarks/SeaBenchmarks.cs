using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve step 2) The approved list's sections 3 and 4: ship against ship (N1-N6), submarines and ASW (U1-U5).
internal static partial class Benchmarks
{
    private static IEnumerable<Benchmark> Surface()
    {
        yield return Bench("N1", "Kirov SAG vs 2 Spruance",
            Case("N1", 1985, "Kirov, Sovremenny, Udaloy vs 2 Spruance", p => p
                    .Ships(R, "wp_rkr_kirov").Ships(R, "wp_em_sovremenny").Ships(R, "wp_bpk_udaloy").Ships(B, "usn_dd_spruance", 2)
                    .Aircraft(R, "wp_ka-25ts", 1, "AEW").Aircraft(B, "usn_sh-2f", 1, "ASW"))
                .StartAt(100)
                .Gap("(0.26, step 5) the Ka-25RT and LAMPS tracks: a Ka-25Ts (AEW loadout) and an SH-2F (ASW) of the plan spot for them; the ships fly their own helicopters too (today's AirWing)")
                .Rate("at least one Spruance sunk", 90, 100, r => r.Lost(B) >= 1)
                .Rate("both Spruance sunk", 65, 90, r => r.Lost(B) == 2)
                .Rate("Kirov sunk", 0, 3, r => r.Lost(R, "wp_rkr_kirov") > 0)
                .Rate("any Soviet ship hit", 15, 50, r => r.Hit(R) > 0).Pending("the Spruances, outranged, break off after the first band")
                .NotYet("SS-N-19 fired inside 30 nm", "0 %", 4, Log)
                .NotYet("SS-N-22 fired beyond 50 nm", "0 %", 4, Log));

        yield return Bench("N2", "Slava vs Ticonderoga",
            Case("N2", 1985, "Slava vs Ticonderoga (1985 Default: RIM-66C)", p => p.Ships(R, "wp_rkr_slava").Ships(B, "usn_cg_ticonderoga")
                    .Aircraft(R, "wp_tu-95rt", 1, "Recon").Aircraft(B, "usn_sh-2f", 1, "ASW"))
                .StartAt(100)
                .Gap("(0.26, step 5) the Tu-95RT and LAMPS cues: a Tu-95RT (Recon) and an SH-2F (ASW) of the plan spot for them")
                .Rate("Ticonderoga sunk", 60, 90, r => r.Lost(B) > 0)
                .Rate("Ticonderoga hit at least once", 75, 95, r => r.Hit(B) > 0)
                .NotYet("SS-N-12 stopped", "55-80 % of those fired", 4, Log)
                .Rate("Slava hit at least once", 30, 60, r => r.Hit(R) > 0)
                .Rate("Slava sunk", 20, 45, r => r.Lost(R) > 0)
                .FireMean("SS-N-12 fired a run", 8, 16, r => r.Of(R), r => r.Fired(R, "wp_ss-n-12")));

        yield return Bench("N3", "Luda pair vs Knox",
            Case("N3", 1985, "2 Luda I vs Knox (1984)", p => p.Ships(R, "plan_dd_luda1", 2).Ships(B, "usn_ff_knox_84").Aircraft(B, "usn_sh-2f", 1, "ASW"))
                .StartAt(70)
                                .FireRate("Knox fires 3 or more of her Harpoons", 90, 100, r => r.Of(B), r => r.Fired(B, "usn_rgm-84c") >= 3)
                .Rate("at least one Luda hit", 70, 95, r => r.Hit(R) > 0)
                .Rate("at least one Luda sunk", 30, 65, r => r.Lost(R) >= 1)
                .Rate("Knox sunk", 15, 50, r => r.Lost(B) > 0)
                .Rate("both Ludas sunk", 0, 10, r => r.Lost(R) == 2)
                .NotYet("each Luda's guns stop Harpoons", "<= 25 %", 4, Log));

        yield return Bench("N4", "Mirror match (report: \"every auto-resolve = 100 % own losses\")",
            Case("N4", 1985, "2 Perry (Late) vs 2 Perry (Late), blue the player", p => p.Ships(B, "usn_ffg_oliver_hazard_perry", 2).Ships(R, "usn_ffg_oliver_hazard_perry", 2))
                .StartAt(60)
                .Points("ship-loss rate blue - red (points)", -3, 3, r => 50.0 * (r.Lost(B) - r.Lost(R)))
                .Rate("both sides wiped out", 0, 10, r => r.Lost(B) == 2 && r.Lost(R) == 2)
                .Rate("each side keeps a survivor", 60, 90, r => r.Lost(B) < 2 && r.Lost(R) < 2));

        yield return Bench("N5", "A favourable fight costs the player little",
            Case("N5", 1985, "Ticonderoga + 2 Spruance vs Kresta I + Krivak I", p => p
                    .Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_dd_spruance", 2).Ships(R, "wp_rkr_kresta1").Ships(R, "wp_skr_krivak1"))
                .StartAt(100)
                .Mean("player ships lost a run", 0, 0.4, r => r.Lost(B))
                // ((Game 0.9) 5-30 -> 1-25 % (measured 3.6): game 0.9.x's close-in guns stop two missiles in
                // three, and the mount limit of 4 does not act on the Kresta's salvos of one to four SS-N-3B.)
                .Rate("at least one player ship sunk", 1, 25, r => r.Lost(B) > 0)
                .Rate("Kresta I sunk", 0, 15, r => r.Lost(R, "wp_rkr_kresta1") > 0)
                // ((0.26, step 7) Measured: every salvo of hers at ships (missiles, guns, torpedoes) in a band of her 76 mm's 8.6 nm or less.)
                .Rate("Krivak fires at ships only in gun reach, nothing when she breaks off", 100, 100, r =>
                {
                    LogUnit krivak = r.Outcome.Log.UnitOf(r.Of(R, "wp_skr_krivak1").Single().Tag);
                    return krivak == null || r.Outcome.Log.Salvos.Where(s => s.Shooter == krivak.Id && (s.Phase == LogPhase.Missile || s.Phase == LogPhase.Gun || s.Phase == LogPhase.Torpedo))
                        .All(s => ExchangeLog.NmOf(s.Band) <= 8.6 + 0.5);
                }));

        yield return Bench("N6", "A damaged ship retires",
            Case("N6", 1985, "2 Spruance (one at 60 % damage) vs Sovremenny", p => p
                    .Ships(B, "usn_dd_spruance", 1, h => h.Damage = 0.6).Ships(B, "usn_dd_spruance").Ships(R, "wp_em_sovremenny"))
                .StartAt(60)
                // ((0.26, step 7) Measured: she broke off after the first band, out by the end of her parting band, the second fought.)
                // ((0.26, step 8: retired or sunk in band 1) Or lost by then.)
                .Rate("the damaged Spruance retired or sunk in band 1", 100, 100, r =>
                    r.Outcome.Log.Bands.Count > 0
                    && r.FirstEvent(r.Unit("blue-usn_dd_spruance-0"), LogEventKind.BrokeOff, LogEventKind.Lost) <= r.Outcome.Log.Bands[System.Math.Min(1, r.Outcome.Log.Bands.Count - 1)])
                .Rate("the damaged Spruance survives", 70, 95, r => !r.Lost(r.Unit("blue-usn_dd_spruance-0")))
                .Rate("Sovremenny sunk", 25, 60, r => r.Lost(R) > 0).Pending("the Spruances outrange her (Harpoon 65 nm, SS-N-22 50 nm)")
                .Rate("the sound Spruance sunk", 0, 15, r => r.Lost(r.Unit("blue-usn_dd_spruance-1"))));
    }

    private static IEnumerable<Benchmark> Submarines()
    {
        yield return Bench("U1", "Los Angeles vs an escorted Soviet convoy (undetected submarine)",
            Case("U1", 1985, "Los Angeles (Late) vs 4 Poltava, 2 Kommunist, Krivak I, Grisha III", p => p
                    .Ships(B, "usn_ssn_los_angeles").Ships(R, "civ_ms_poltava", 4).Ships(R, "civ_ms_kommunist", 2).Ships(R, "wp_skr_krivak1").Ships(R, "wp_mpk_grisha3"))
                .StartAt(15)
                .NotYet("LA's first salvo before any escort ASW weapon", "100 %", 4, Log)
                // ((Torpedoes by guidance, decoys, reliability) 1.5-3.5 -> 3-5: an undetected LA's Mk 48 ADCAPs.)
                .Mean("merchants sunk a run", 3, 5, r => r.LostWhere(R, Merchant))
                .Rate("at least one merchant sunk", 85, 100, r => r.LostWhere(R, Merchant) > 0)
                .NotYet("each Mk 48 hit on a merchant <= 13,000 t sinks it", "60-90 % of hits", 6, "needs damage by chance and the event log")
                .Rate("LA lost", 5, 25, r => r.Lost(B) > 0).Pending("the locked detection: escorts rarely find a quiet SSN"));

        yield return Bench("U2", "Victor III vs a lone Spruance",
            Case("U2", 1985, "Victor III vs Spruance (2 SH-2F aboard)", p => p.Ships(R, "wp_ssn_victor3").Ships(B, "usn_dd_spruance"))
                .StartAt(20)
                .Rate("Spruance sunk", 30, 60, r => r.Lost(B) > 0).Pending("the locked detection: the Victor attacks band after band unfound")
                .Rate("Victor III lost", 15, 45, r => r.Lost(R) > 0).Pending("as Spruance sunk")
                .Rate("neither harmed", 15, 40, r => r.Hit(B) == 0 && r.Hit(R) == 0).Pending("as Spruance sunk")
                .NotYet("Victor fires first", ">= 80 %", 4, Log)
                .NotYet("ASROC fired at the Victor beyond 6 nm", "0 %", 4, Log + "; I1 below catches it when no band of 6 nm or less was fought"));

        yield return Bench("U3", "Diesel submarine vs unescorted merchants",
            Case("U3", 1985, "Kilo vs 4 freighters", p => p.Ships(R, "wp_ss_kilo").Ships(B, "civ_ms_freighter_a", 4))
                .StartAt(12)
                .Rate("Kilo lost", 0, 0, r => r.Lost(R) > 0)
                .Mean("merchants sunk a run", 1.5, 3.0, r => r.Lost(B))
                .Rate("at least one merchant sunk", 90, 100, r => r.Lost(B) > 0)
                // ((Torpedoes by guidance, decoys, reliability) 3-30 -> 3-35 %.)
                .Rate("all 4 merchants sunk", 3, 35, r => r.Lost(B) == 4)
                .Rate("merchants fire nothing", 100, 100, r => r.Fired(B) == 0, "merchants carry no weapon"));

        yield return Bench("U4", "P-3C vs a Foxtrot", U4("U4", "P-3C ASW vs Foxtrot (Late), calm", null));

        yield return Bench("U5", "Udaloy pair vs a Los Angeles",
            Case("U5", 1985, "2 Udaloy (Ka-27s aboard) vs Los Angeles (Late)", p => p.Ships(R, "wp_bpk_udaloy", 2).Ships(B, "usn_ssn_los_angeles"))
                .StartAt(25)
                .Rate("at least one Udaloy hit", 85, 100, r => r.Hit(R) > 0)
                // ((On the realistic ASW search's numbers) 70-98 -> 70-99 %.)
                .Rate("at least one Udaloy sunk", 70, 99, r => r.Lost(R) > 0)
                // ((Torpedoes by guidance, decoys, reliability, re-acquisition) 15-40 -> 12-40 %; (on the realistic ASW
                // search's numbers) -> 3-40 %.)
                .Rate("LA lost", 3, 40, r => r.Lost(B) > 0)
                // ((0.26, step 7) Measured: the LA withdrew, over the runs it survives.)
                .RateWhen("LA breaks off after its first counter-attack (when it survives)", 50, 100, r => r.Lost(B) == 0, r => r.BrokeOff(r.Of(B).Single())).Pending("an undetected boat with torpedoes keeps attacking (step 7 rule)"));
    }

    // (0.26, step 5) The same run without the weather (D3a's calm rate on its seed): the seed is the run's index, as BenchmarkRunner fights
    // them (BenchRun.Seed).
    private static bool CalmDetected(BenchRun r)
    {
        var calm = new BattlePlan { Engagement = r.Plan.Engagement, Dispersed = r.Plan.Dispersed };
        calm.Units.AddRange(r.Plan.Units);
        AutoResolve.Outcome outcome = AutoResolve.Resolve(calm, r.Catalog, r.Seed);
        var run = new BenchRun { Plan = calm, Outcome = outcome, Catalog = r.Catalog, Seed = r.Seed };
        return run.Detected(calm.Units.Single(u => u.SideId == R));
    }

    // U4, and D3a on the same seeds in heavy weather (`weather`).
    private static BenchCase U4(string id, string title, DynamicCampaignMod.Core.Sim.BattleWeather weather)
    {
        BattleUnit Foxtrot(BenchRun r) => r.Of(R).Single();
        BenchCase c = Case(id, 1985, title, p => p.Aircraft(B, "usn_p-3c", 1, "ASW").Ships(R, "wp_ss_foxtrot").With(plan => plan.Weather = weather))
            .StartAt(100);
        // ((0.26, step 5) Detected: a Detected event on it in the log. The calm rate on the same seeds: the run fought again without the weather.)
        if (weather != null)
            c.Rate("Foxtrot detected", 70, 95, r => r.Detected(Foxtrot(r)))
             .Mean("detected - 0.95 x detected in calm (rate points, <= 0: at most 0.95 x the calm rate)", -100, 0,
                   r => 100 * ((r.Detected(Foxtrot(r)) ? 1 : 0) - 0.95 * (CalmDetected(r) ? 1 : 0)))
             .Rate("Foxtrot sunk", 40, 70, r => r.Lost(R) > 0)
             .Rate("P-3C lost", 0, 0, r => r.Lost(B) > 0);
        else
            c.Rate("Foxtrot detected", 85, 99, r => r.Detected(Foxtrot(r)))
             .Rate("Foxtrot sunk", 50, 75, r => r.Lost(R) > 0)
             .Rate("P-3C lost", 0, 0, r => r.Lost(B) > 0)
             .Rate("no torpedo dropped before detection", 100, 100, r => r.FirstFire(B, LogPhase.Asw) >= r.FirstDetected(Foxtrot(r)));
        return c;
    }
}
