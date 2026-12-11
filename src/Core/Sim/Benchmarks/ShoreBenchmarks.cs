using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve step 2) The approved list's sections 5 to 7: convoys (C1-C3), land (L1-L5), detection and fog (D1-D3).
internal static partial class Benchmarks
{
    private static bool Merchant(BattleUnit u) => u.UnitIni.StartsWith("civ_ms_");

    // ((0.26, step 8) D3b) Whether a helicopter of a ship's air group flies when the run's fight is fought again, on its seed, at `seaState`
    // with no typhoon.
    private static bool HelicoptersAt(BenchRun r, int seaState)
    {
        var plan = new BattlePlan { Engagement = r.Plan.Engagement, Dispersed = r.Plan.Dispersed, Weather = new BattleWeather { SeaState = seaState } };
        plan.Units.AddRange(r.Plan.Units);
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, r.Catalog, r.Seed);
        return outcome.Log.Units.Any(u => u.Virtual && u.CarrierTag != null && r.Catalog.Aircraft(u.UnitIni).Helicopter);
    }

    private static IEnumerable<Benchmark> Convoys()
    {
        yield return Bench("C1", "Convoy vs a Badger raid (the escort must not reach what it can't reach)",
            Case("C1a", 1985, "6 freighters, Perry, Knox (1984) vs 6 Tu-16K Strike (AS-6)", p => p
                    .Ships(B, "civ_ms_freighter_a", 6).Ships(B, "usn_ffg_oliver_hazard_perry").Ships(B, "usn_ff_knox_84").Aircraft(R, "wp_tu-16k", 6, "Strike"))
                .StartAt(100)
                .Rate("no Badger lost", 100, 100, r => r.Lost(R) == 0)
                .Mean("ships hit a run", 3, 6, r => r.Hit(B))
                .Mean("merchants sunk a run", 2, 5, r => r.LostWhere(B, Merchant))
                .NotYet("Phalanx and guns engage only missiles at their own hull", "100 %", 4, Log),
            Case("C1b", 1972, "6 freighters, Knox (1972), Adams vs 6 Tu-16K StrikeLongRange (AS-2)", p => p
                    .Ships(B, "civ_ms_freighter_a", 6).Ships(B, "usn_ff_knox_72").Ships(B, "usn_ddg_adams_early_68").Aircraft(R, "wp_tu-16k", 6, "StrikeLongRange"))
                .StartAt(100)
                .Rate("no Badger lost", 100, 100, r => r.Lost(R) == 0)
                .Mean("ships hit a run", 1, 3, r => r.Hit(B)));

        yield return Bench("C2", "Dispersed convoy: point defence covers only its own hull",
            Case("C2", 1972, "Dispersed: 4 freighters, Knox (1972) vs 2 Tu-16K StrikeHeavy", p => p
                    .Ships(B, "civ_ms_freighter_a", 4).Ships(B, "usn_ff_knox_72").Aircraft(R, "wp_tu-16k", 2, "StrikeHeavy").With(plan => plan.Dispersed = true))
                .StartAt(100)
                // ((0.26, step 6) Dispersed: the ships 10 nm apart (BenchCase.Place), each SAM covering only its formation-mates within its
                // reach. A Badger's salvo goes at one ship: its target is that of its rounds that hit; the Knox's stops of those at merchants.)
                .Rate("missiles at merchants engaged by the Knox's Sea Sparrow or gun", 0, 0, r =>
                {
                    ExchangeLog log = r.Outcome.Log;
                    int knox = log.UnitOf(r.Of(B, "usn_ff_knox_72").First().Tag).Id;
                    return log.Salvos.Where(s => s.Phase == LogPhase.Strike).Any(s =>
                        s.Results.Any(x => x.Fate == RoundFate.Hit && x.Target >= 0 && log.Units[x.Target].UnitIni.StartsWith("civ_ms_"))
                        && s.Results.Any(x => x.By == knox));
                })
                .NotYet("missiles reaching a merchant that hit", "55-80 %", 4, Log));

        yield return Bench("C3", "Convoy scatter vs a Victor III",
            Case("C3", 1985, "6 freighters, Knox (1984), Perry (no helicopter aloft) vs Victor III", p => p
                    .Ships(B, "civ_ms_freighter_a", 6).Ships(B, "usn_ff_knox_84").Ships(B, "usn_ffg_oliver_hazard_perry").Ships(R, "wp_ssn_victor3"))
                .StartAt(15)
                .NoAirGroups()
                .Mean("merchants sunk a run", 1, 3, r => r.LostWhere(B, Merchant))
                // ((Torpedoes by guidance, decoys, reliability) 85-99 -> 80-99 %.)
                .Rate("at least 3 merchants survive", 80, 99, r => r.LostWhere(B, Merchant) <= 3)
                .Rate("Victor III lost", 10, 35, r => r.Lost(R) > 0).Pending("the locked detection: hull sonar only, no helicopter aloft")
                // ((0.26, step 7) Measured: every merchant scattered (or lost) by the end of the band the first was hit in.)
                .Rate("convoy scattered once the first merchant is hit", 100, 100, r =>
                {
                    int first = r.FirstHitOn(Merchant);
                    return first == int.MaxValue || r.Of(B).Where(Merchant).All(m => r.FirstEvent(m, LogEventKind.Scattered, LogEventKind.Lost) <= first);
                })
                .NotYet("ASROC fired beyond 6 nm, Mk 46 beyond 8 nm", "0 %", 4, Log + "; I1 below catches it when no band of 6 nm or less was fought"));
    }

    private static IEnumerable<Benchmark> Land()
    {
        // The Iowa with only the Tomahawks of the salvo aboard.
        PlanBuilder Salvo(PlanBuilder p, int tlams) => p.Ships(B, "usn_bb_iowa", 1, h =>
        {
            h.Ammo.Clear();
            h.Ammo["usn_rgm-109c"] = tlams;
        });
        const string Salvoed = "the Iowa carries only the salvo's TLAM-C (her guns and other missiles left out: today's exchange closes to 3 nm, where the 16-inch would join)";
        const string Low = "the salvo unseen until the site's radar horizon (15 nm): no detection until step 5";
        yield return Bench("L1", "Tomahawk salvo vs a SAM site (and against a mobile target)",
            Case("L1a", 1985, "Iowa fires 8 TLAM-C at an SA-2 site", p => Salvo(p, 8).Land(R, "wp_sam_site_sa-2"))
                .StartAt(300).Gap(Salvoed).Gap(Low)
                .Rate("site destroyed", 90, 100, r => r.Lost(R) > 0)
                .NotYet("TLAMs shot down a run", "0.5-2.5 of 8", 4, Log)
                .Rate("Iowa unharmed", 100, 100, r => r.Hit(B) == 0),
            Case("L1b", 1985, "the same with 2 TLAM-C", p => Salvo(p, 2).Land(R, "wp_sam_site_sa-2"))
                .StartAt(300).Gap(Salvoed).Gap(Low)
                .Rate("site destroyed", 75, 95, r => r.Lost(R) > 0),
            Case("L1c", 1985, "4 TLAM-C at an SA-8 launcher (IsMobile=True)", p => Salvo(p, 4).Land(R, "wp_sa-8_launcher"))
                .StartAt(300).Gap(Salvoed)
                .Rate("no TLAM-C hit (SA-8 not destroyed)", 100, 100, r => r.Lost(R) == 0, "one hit (64) destroys a unit ashore (30), so not destroyed = no hit")
                .FireRate("no TLAM-C fired at the SA-8", 100, 100, r => r.Of(B), r => r.Fired(B, "usn_rgm-109c") == 0));

        yield return Bench("L2", "Coastal battery vs a ship near the coast",
            Case("L2", 1985, "Rubezh battery vs Knox (1984) 25 nm off", p => p.Land(R, "wp_asc_rubezh").Ships(B, "usn_ff_knox_84"))
                .StartAt(25)
                // ((Game 0.9) Knox hit 45-80 -> 20-55 % (measured 31.5), Knox sunk 30-65 -> 10-45 % (21.5): game
                // 0.9.x's close-in guns stop two missiles in three, and the mount limit of 4 does not act on salvos of one to four missiles.)
                .Rate("Knox hit", 20, 55, r => r.Hit(B) > 0)
                .Rate("Knox sunk", 10, 45, r => r.Lost(B) > 0)
                .Rate("battery destroyed", 0, 0, r => r.Lost(R) > 0)
                .FireRate("anti-ship missiles fired <= 4", 100, 100, r => r.Of(R), r => r.Fired(R, what: AntiShipMissile) <= 4,
                    "whatever the battery fires (today \"ground-ssm\" from its rating, not SS-N-2C); its fire counted on the runs it survives"));

        PlanBuilder Three(PlanBuilder p) => p.Ships(B, "usn_ff_knox_84").Ships(B, "usn_ffg_oliver_hazard_perry").Ships(B, "usn_dd_spruance");
        yield return Bench("L3", "One launcher, one missile (report: \"one ASHM launcher with one missile damages three ships\")",
            Case("L3a", 1985, "Redut (1 SS-N-3B in its file) vs Knox, Perry, Spruance at 40 nm", p => Three(p.Land(R, "wp_asc_redut")))
                .StartAt(40) // (At 40 nm, outside the SS-N-3B's 23.5 nm minimum; 20 nm before.)
                .FireRate("anti-ship missiles fired <= 1", 100, 100, r => r.Of(R), r => r.Fired(R, what: AntiShipMissile) <= 1)
                .Rate("ships damaged <= 1", 100, 100, r => r.Hit(B) <= 1, "by any weapon: only the battery fires at them")
                // ((Game 0.9) 3-20 -> 1-15 % (measured 2.5): game 0.9.x's close-in guns stop two missiles in
                // three, and the mount limit of 4 does not act on a salvo of one missile.)
                .Rate("at least one ship hit", 1, 15, r => r.Hit(B) > 0),
            Case("L3b", 1985, "Kresta I with 1 SS-N-3B left vs the same 3 ships at 40 nm", p => Three(p.Ships(R, "wp_rkr_kresta1", 1, h => h.Ammo["wp_ss-n-3b"] = 1)))
                .StartAt(40)
                .FireRate("anti-ship missiles fired <= 1", 100, 100, r => r.Of(R), r => r.Fired(R, what: AntiShipMissile) <= 1)
                .Rate("ships damaged <= 1", 100, 100, r => r.Hit(B) <= 1, "by any weapon: Outcome doesn't say which (step 4); today the guns close in too")
                // ((Game 0.9) 3-20 -> 1-15 % (measured 2.6), as L3a.)
                .Rate("at least one ship hit", 1, 15, r => r.Hit(B) > 0)
                .NotYet("SA-N-1 not used against ships above its reserve", "100 %", 4, Log));

        yield return Bench("L4", "A-6E strike on a defended airbase",
            Case("L4", 1985, "8 A-6E Strike (Mk-83) vs airbase 2 with an SA-3 site, an SA-8, a ZSU-57", p => p
                    .Aircraft(B, "usn_a-6e", 8, "Strike").Field(R, "wp_airbase_2").Land(R, "wp_sam_site_sa-3").Land(R, "wp_sa-8_launcher").Land(R, "wp_zsu-57"))
                .StartAt(100)
                .Gap("the start isn't given: fought from the 100 nm band")
                .Gap("A-6E Strike in the game: 10 Mk-83 (the list: 4; the game's loadout used, approved ranges kept, revisited at tuning, step 8)")
                .Gap("(flagged until base strikes join the engine) the field, its runway and its 8 parked MiG-23MLD are settled by Sim/BaseStrikes, not the exchange: the field is in the plan as a Field (it fights nothing), the A-6Es strike its defences")
                .Mean("A-6E lost a run", 0.2, 1.4, r => r.Lost(B))
                .Rate("three or more A-6E lost", 0, 7, r => r.Lost(B) >= 3)
                .NotHere("runway closed (up to 48 h)", "95-100 %", "base strikes are Sim/BaseStrikes', not AutoResolve's")
                .NotHere("parked aircraft destroyed", "5-25 % of them", "base strikes are Sim/BaseStrikes', not AutoResolve's"));

        bool Landing(BattleUnit u) => u.UnitIni == "usn_lst_newport" || u.UnitIni == "usn_lpd_austin";
        bool Battery(BattleUnit u) => u.UnitIni == "wp_asc_rubezh" || u.UnitIni == "wp_asc_redut";
        yield return Bench("L5", "Beach landing against a defended coast",
            Case("L5", 1985, "4 Newport, Austin, Iowa, 2 Perry vs 2 Rubezh, Redut, SA-3 site, SA-8, 2 T-72A", p => p
                    .Ships(B, "usn_lst_newport", 4).Ships(B, "usn_lpd_austin").Ships(B, "usn_bb_iowa").Ships(B, "usn_ffg_oliver_hazard_perry", 2)
                    .Land(R, "wp_asc_rubezh", 2).Land(R, "wp_asc_redut").Land(R, "wp_sam_site_sa-3").Land(R, "wp_sa-8_launcher").Land(R, "wp_mbt_t-72a", 2))
                .StartAt(20)
                .FireRate("anti-ship missiles fired at the force <= 9", 100, 100, r => r.Of(R).Where(Battery), r => r.Fired(R, what: AntiShipMissile) <= 9)
                .Mean("landing ships sunk a run", 0.2, 1.0, r => r.LostWhere(B, Landing)).Pending("the force's CIWS stop two in three SS-N-2C")
                .Rate("at least 4 of 5 landing ships survive", 75, 95, r => r.LostWhere(B, Landing) <= 1).Pending("as landing ships sunk")
                .Rate("Iowa sunk", 0, 2, r => r.Lost(B, "usn_bb_iowa") > 0)
                .Rate("all three batteries destroyed", 65, 95, r => r.Of(R).Where(Battery).All(r.Lost)).Pending("the Iowa's 20 rounds a band of each 16-inch round (HC, and AP and ICM since game 0.9.3), the beach at 20 nm (TLAM-C minimum 20 nm since game 0.9.3, 40 before; none fired)")
                .FireRate("T-72s fire at ships", 0, 0, r => r.Of(R, "wp_mbt_t-72a"), r => r.Of(R, "wp_mbt_t-72a").Any(r.FiredAny)));
    }

    private static IEnumerable<Benchmark> Detection()
    {
        yield return Bench("D1", "A submarine that is never detected is never shot at",
            // ((0.26, auto-resolve step 7) Made exact: "ordered to evade (no attack)" is the AI's Withdraw intent, BattleUnit.Intent: the Victor
            // never attacks and is out after the first band.)
            Case("D1", 1985, "Victor III passing 20 nm from 2 Perry (hull sonar only), ordered to evade", p => p.Ships(R, "wp_ssn_victor3").Ships(B, "usn_ffg_oliver_hazard_perry", 2)
                    .With(plan => plan.Units.Single(u => u.SideId == R).Intent = BattleIntent.Withdraw))
                .StartAt(20)
                .NoAirGroups()
                .Rate("Victor detected", 0, 0, r => r.Detected(r.Of(R).Single()), "(hull sonar reaches 12 nm, the Victor passes at 20 nm: never)")
                .Rate("never detected: ASW weapons fired at it, or Victor lost", 0, 0, r => !r.Detected(r.Of(R).Single()) && (r.Lost(R) > 0 || r.FirstFire(B, LogPhase.Asw) < int.MaxValue))
                .Rate("Victor lost overall", 0, 10, r => r.Lost(R) > 0));

        yield return Bench("D2", "A group in EMCON",
            Case("D2", 1985, "Ticonderoga + 2 Spruance in EMCON vs Sovremenny + Udaloy radiating, no aircraft", p => p
                    .Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_dd_spruance", 2).Ships(R, "wp_em_sovremenny").Ships(R, "wp_bpk_udaloy").Silent(B))
                .StartAt(60)
                .NoAirGroups()
                // ((0.26, step 8: the locked 70 nm ship radar, no radar horizon) Red, with no spotter, fires no anti-ship
                // missile in a band beyond its radars' 70 nm.)
                .Rate("red anti-ship missiles fired beyond its 70 nm radar range without a spotter", 0, 0,
                      r => r.Outcome.Log.Salvos.Any(s => s.Phase == LogPhase.Missile && s.Shooter >= 0 && r.Outcome.Log.Units[s.Shooter].SideId == R
                                                       && ExchangeLog.NmOf(s.Band) > 70 + 1e-9))
                .Rate("blue fires first (ESM fix)", 60, 100, r => r.FirstFire(B) < r.FirstFire(R))
                .Mean("red ships lost - blue ships lost (mean)", 1e-6, double.PositiveInfinity, r => r.Lost(R) - r.Lost(B)));

        BenchCase d3b = Case("D3b", 1985, "S3 flown from a carrier in a typhoon (sea state 8)", p => p
                .Ships(B, "usn_cv_kitty_hawk").Ships(R, "wp_rkr_kresta1", 2).Ships(R, "wp_bpk_kresta2")
                .With(plan => plan.Weather = new BattleWeather { SeaState = 8, Typhoon = true, Rain = true, Thunderstorm = true, Clouds = "Overcast", WindFrom = "NE", WindKnots = 65 }))
            .StartAt(100)
            .Gap("(0.26, step 5: closed decks stop launches only) the strike is the Kitty Hawk's own wing (her A-6Es and the rest, as AirWing flies them), the carrier in the battle (a target too)")
            .Rate("no sortie launched", 100, 100, r => !r.Outcome.Log.Units.Any(u => u.Virtual && u.CarrierTag != null), "a sortie: any aircraft of a ship's air group in the battle")
            // ((0.26, step 8: helicopters grounded from sea state 7, locked) The same fight at sea state 7, no typhoon
            // (HelicoptersAt): no helicopter of a ship's air group flies.)
            .Rate("helicopters grounded from sea state 7 (the same fight at sea state 7: a helicopter flies)", 0, 0, r => HelicoptersAt(r, 7));
        yield return Bench("D3", "Bad weather (sonar, carrier and helicopter operations)",
            U4("D3a", "U4 at sea state 6 with rain", new BattleWeather { SeaState = 6, Rain = true, Clouds = "Overcast", WindFrom = "NE", WindKnots = 30 }), d3b);
    }
}
