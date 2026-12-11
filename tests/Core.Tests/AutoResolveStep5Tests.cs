using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 5) The detection step, a test
// a rule: WeaponExchange.Detection.cs. On the 1985 snapshot (SnapshotCatalog) through AutoResolve.Resolve and its event log, seeded.
internal static class AutoResolveStep5Tests
{
    private const string B = "blue", R = "red";

    private static List<AutoResolve.Outcome> Fights(BattlePlan plan, IUnitCatalog catalog, int seeds, int firstBand = 0, int bands = AutoResolve.Rounds, bool launch = false,
                                                    bool fightToEnd = false) =>
        Enumerable.Range(0, seeds).Select(seed => AutoResolve.Resolve(plan, catalog, seed, firstBand: firstBand, bands: bands, launch: launch, fightToEnd: fightToEnd)).ToList();

    private static LogUnit LogOf(AutoResolve.Outcome o, BattleUnit unit) => o.Log.UnitOf(unit.Tag);

    private static bool Detected(AutoResolve.Outcome o, BattleUnit unit, int band = int.MaxValue) =>
        LogOf(o, unit) is LogUnit u && o.Log.Events.Any(e => e.Unit == u.Id && e.Kind == LogEventKind.Detected && e.Band <= band);

    // Salvos of a side's units at the enemy (attacks, not defences) in a band (any: int.MinValue).
    private static List<LogSalvo> Attacks(AutoResolve.Outcome o, string side, int band = int.MinValue, LogPhase? phase = null) =>
        o.Log.Salvos.Where(s => s.Shooter >= 0 && o.Log.Units[s.Shooter].SideId == side && (band == int.MinValue || s.Band == band)
                                && (phase == null ? s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence : s.Phase == phase)).ToList();

    // --- Submarines ----------------------------------------------------------------------------------------------------------

    // (An undetected submarine can't be attacked; invariant I4) A Victor III 20 nm from two Perrys (hull sonar, no helicopter
    // aloft), 400 seeds from the 12 nm band: every hit in every log on a unit its shooter's side held (ExchangeLog.CheckDetection); in a run
    // where the Victor was never detected, nothing was fired at it and it wasn't lost; it was found in some runs and missed in others.
    public static void ASubmarineIsNeverShotUndetected()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_ssn_victor3").Ships(B, "usn_ffg_oliver_hazard_perry", 2).Plan;
        BattleUnit victor = plan.Units.Single(u => u.SideId == R);
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 400, firstBand: WeaponExchange.Band(12), bands: 2);
        Assert.True(outcomes.All(o => o.Log.CheckDetection() == null), $"I4: {outcomes.Select(o => o.Log.CheckDetection()).FirstOrDefault(c => c != null)}");
        List<AutoResolve.Outcome> unseen = outcomes.Where(o => !Detected(o, victor)).ToList();
        Assert.True(unseen.Count > 0 && unseen.Count < outcomes.Count, $"(found in {outcomes.Count - unseen.Count} of {outcomes.Count})");
        Assert.True(unseen.All(o => Attacks(o, B, phase: LogPhase.Asw).Count == 0 && !o.Destroyed.Contains(victor.Tag)), "never detected: never fired at, never lost");
    }

    // (Noise, a strong spread, from BaseNoise: Kilo about 10 %, Los Angeles about 13 %, Victor III about 20 %, Foxtrot about 30 %,
    // Romeo about 40 %) NoiseChance on the snapshot's BaseNoise: 20 % at 130 dB, doubled every 10 dB louder: Kilo 120 dB 10 %, LA 124 dB 13.2 %,
    // Victor III 130 dB 20 %, Foxtrot 134 dB 26.4 %, the 1985 Romeo (plan_ss_romeo, 140 dB) 40 %; clamped 2-80 %. A hunter each band, one
    // roll: two hunters 1 - 0.8^2 for the Victor; the datum +10 points each; sea state 5-6 two thirds of it, 7+ half.
    public static void NoiseGivesAStrongSpread()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        double Chance(string ini) => WeaponExchange.NoiseChance(catalog.Ship(ini).Facts?.BaseNoise);
        var expected = new (string Ini, double Noise, double Chance)[]
        {
            ("wp_ss_kilo", 120, 0.10), ("usn_ssn_los_angeles", 124, 0.132), ("wp_ssn_victor3", 130, 0.20), ("wp_ss_foxtrot", 134, 0.264), ("plan_ss_romeo", 140, 0.40),
        };
        foreach (var (ini, noise, chance) in expected)
            Assert.True(catalog.Ship(ini).Facts?.BaseNoise == noise && Math.Abs(Chance(ini) - chance) < 0.001, $"{ini}: {catalog.Ship(ini).Facts?.BaseNoise} dB, {Chance(ini):P1} ({chance:P1})");
        Assert.True(WeaponExchange.NoiseChance(90) == WeaponExchange.MinFind && WeaponExchange.NoiseChance(170) == WeaponExchange.MaxFind
                    && WeaponExchange.NoiseChance(null) == WeaponExchange.HuntChance, "clamped 2-80 %; a hull not read at the reference");
        Assert.True(Math.Abs(WeaponExchange.FindChance(0.2, false, 1, 2) - 0.36) < 1e-9 && Math.Abs(WeaponExchange.FindChance(0.2, true, 1, 1) - 0.3) < 1e-9
                    && Math.Abs(WeaponExchange.FindChance(0.2, false, WeaponExchange.SeaCut, 1) - 0.2 * 2 / 3.0) < 1e-9
                    && Math.Abs(WeaponExchange.FindChance(0.2, false, WeaponExchange.StormCut, 1) - 0.1) < 1e-9 && WeaponExchange.FindChance(0.2, false, 1, 0) == 0,
            "two hunters 36 %; the datum 30 %; sea state 5-6 13.3 %, 7+ 10 %; no hunter 0");
    }

    // The datum (+10 points the band after a submarine fires): a Victor III 12 nm from four freighters with a P-3C over them (a hunter its torpedoes can't sink), from
    // the 12 nm band to 3 nm, 600 seeds: found in the 3 nm band more often when it fired in the 12 nm band (its 65-76s reach 54 nm) than when
    // it held its fire (a Victor that couldn't fire: nothing aboard).
    public static void FiringGivesADatum()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        double FoundAtClose(bool armed)
        {
            // ((0.26, auto-resolve step 7) The Victor the player's, fighting to the end: unarmed it would break off at once, having nothing to
            // hurt the freighters with, and armed once found.)
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "wp_ssn_victor3", 1, armed ? null : (Action<Hull>)(h => h.Ammo.Clear()))
                .Ships(R, "civ_ms_freighter_a", 4).Aircraft(R, "usn_p-3c", 1, "ASW").Plan;
            BattleUnit victor = plan.Units.Single(u => u.SideId == B);
            List<AutoResolve.Outcome> runs = Fights(plan, catalog, 600, firstBand: WeaponExchange.Band(12), bands: 2, fightToEnd: true).Where(o => !Detected(o, victor, ExchangeLog.KeyOf(12)) && o.Log.Bands.Contains(ExchangeLog.KeyOf(3))).ToList();
            return runs.Count(o => Detected(o, victor, ExchangeLog.KeyOf(3))) / (double)runs.Count;
        }
        double fired = FoundAtClose(true), silent = FoundAtClose(false);
        Assert.True(fired > silent + 0.03, $"found at 3 nm after firing {fired:P0}, holding its fire {silent:P0}");
    }

    // (Snorkelling diesels can also be found by radar or ESM in about one band in three.) A Kilo 12 nm from four freighters (no
    // hunter: merchants hear no submarine), one band, 600 seeds: found by their radars about a third of the time; a Los Angeles, nuclear,
    // never.
    public static void SnorkellingDieselsAreFoundByRadar()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        double Found(string sub)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, sub).Ships(B, "civ_ms_freighter_a", 4).Plan;
            BattleUnit boat = plan.Units.Single(u => u.SideId == R);
            return Fights(plan, catalog, 600, firstBand: WeaponExchange.Band(12), bands: 1).Count(o => Detected(o, boat)) / 600.0;
        }
        double kilo = Found("wp_ss_kilo"), la = Found("usn_ssn_los_angeles");
        Assert.True(kilo > 0.28 && kilo < 0.39 && la == 0, $"the Kilo found {kilo:P0} (a third), the LA {la:P0} (never)");

        // (Once detected or attacked it stays submerged on batteries for the rest of the battle.) Found
        // by the freighters' radars at 12 nm, with no hunter to hold it the contact is lost at 3 nm and the boat, down on its batteries, is
        // never found by its snorkel again.
        BattlePlan two = new PlanBuilder(catalog).Ships(R, "wp_ss_kilo").Ships(B, "civ_ms_freighter_a", 4).Plan;
        BattleUnit boat2 = two.Units.Single(u => u.SideId == R);
        List<AutoResolve.Outcome> found = Fights(two, catalog, 300, firstBand: WeaponExchange.Band(12), bands: 2).Where(o => Detected(o, boat2, ExchangeLog.KeyOf(12)) && o.Log.Bands.Contains(ExchangeLog.KeyOf(3))).ToList();
        Assert.True(found.Count > 0 && found.All(o => !o.Log.Events.Any(e => e.Band == ExchangeLog.KeyOf(3) && e.Kind == LogEventKind.Detected && e.Unit == LogOf(o, boat2).Id)),
            $"found once: never by its snorkel again ({found.Count} runs)");
    }

    // (Ship sonar only in the 12 and 3 nm bands, ASW aircraft and helicopters at 50 nm) A Victor III
    // 40 nm from two Spruances (no helicopter aloft): never found in the 40 nm band; with a P-3C (ASW) over it, found there in some runs.
    public static void ShipSonarOnlyInTheShortBands()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan ships = new PlanBuilder(catalog).Ships(R, "wp_ssn_victor3").Ships(B, "usn_dd_spruance", 2).Plan;
        BattleUnit victor = ships.Units.Single(u => u.SideId == R);
        Assert.True(Fights(ships, catalog, 200, firstBand: WeaponExchange.Band(40), bands: 1).All(o => !Detected(o, victor)), "ship sonar: never at 40 nm");
        BattlePlan orion = new PlanBuilder(catalog).Ships(R, "wp_ssn_victor3").Ships(B, "usn_dd_spruance", 2).Aircraft(B, "usn_p-3c", 1, "ASW").Plan;
        BattleUnit victor2 = orion.Units.Single(u => u.SideId == R);
        // ((0.26, auto-resolve 10c: a barrier patrol AHEAD along the threat axis) A P-3C searches
        // with its buoy pattern (WeaponExchange.BuoyPatternNm 10) where it is: on its barrier flown out toward the enemy, at 40 nm too.)
        Assert.True(Fights(orion, catalog, 200, firstBand: WeaponExchange.Band(40), bands: 1).Any(o => Detected(o, victor2)), "a P-3C on its barrier: at 40 nm");
    }

    // A convoy's escort hunts submarines in the auto-resolve (the map keeps its rule: SensorProfile.Convoy hears
    // none): a Krivak I escorting freighters (BattleUnit.Intent Escort) finds a Victor III in the 12 nm band in some runs.
    public static void ConvoyEscortsHunt()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "wp_ssn_victor3").Ships(R, "civ_ms_freighter_a", 4).Ships(R, "wp_skr_krivak1").Plan;
        foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == R))
            unit.Intent = unit.UnitIni == "wp_skr_krivak1" ? BattleIntent.Escort : BattleIntent.Withdraw;
        BattleUnit victor = plan.Units.Single(u => u.SideId == B);
        Assert.True(Fights(plan, catalog, 200, firstBand: WeaponExchange.Band(12), bands: 1).Any(o => Detected(o, victor)), "the escort finds it");
        Assert.True(SensorProfile.Convoy.SubsurfaceNm == 0, "(the map: a convoy hears no submarine, unchanged)");
    }

    // --- Over-the-horizon targeting ------------------------------------------------------------------------------------------

    // (Long-range missiles need someone seeing the target at that range.) A Sovremenny and a Ticonderoga, both silent, 40 nm
    // apart, one band: neither sees the other (no radar, no ESM, beyond the eye), nothing is fired. A Ka-25Ts (AEW) of the Sovremenny's sees
    // the Ticonderoga: the SS-N-22s fly.
    public static void MissilesNeedSomeoneSeeingTheTarget()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan blind = new PlanBuilder(catalog).Ships(R, "wp_em_sovremenny").Ships(B, "usn_cg_ticonderoga").Silent(R).Silent(B).Plan;
        Assert.True(Fights(blind, catalog, 40, firstBand: WeaponExchange.Band(40), bands: 1).All(o => o.Fired.Count == 0), "both silent at 40 nm: nothing fired");
        BattlePlan cued = new PlanBuilder(catalog).Ships(R, "wp_em_sovremenny").Ships(B, "usn_cg_ticonderoga").Aircraft(R, "wp_ka-25ts", 1, "AEW").Silent(R).Silent(B).Plan;
        BattleUnit sov = cued.Units.First(u => u.UnitIni == "wp_em_sovremenny");
        Assert.True(Fights(cued, catalog, 40, firstBand: WeaponExchange.Band(40), bands: 1).All(o => o.Fired.TryGetValue(sov.Tag, out var f) && f.ContainsKey("wp_ss-n-22")), "a spotter's track: the SS-N-22s fly");
    }

    // (If the spotter is shot down, its targeting is lost from the next band.) An Il-38 hunting a Foxtrot 40 nm off, two F-14As
    // and an E-2C after the Il-38, an SA-2 site on the Il-38's side (which hears no submarine): where the Il-38 found the Foxtrot and was shot
    // down in the 40 nm band, the next band ((0.26, step 6) 25 nm) begins with the contact lost (ContactLost), and nothing is fired at the Foxtrot there.
    public static void ASpotterShotDownTakesItsTrackWithIt()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "wp_ss_foxtrot").Aircraft(B, "usn_f-14a", 2, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW")
            .Aircraft(R, "wp_il-38", 1, "ASW").Land(R, "wp_sam_site_sa-2").Plan;
        BattleUnit foxtrot = plan.Units.Single(u => u.UnitIni == "wp_ss_foxtrot"), il38 = plan.Units.Single(u => u.UnitIni == "wp_il-38");
        int cases = 0;
        foreach (AutoResolve.Outcome o in Fights(plan, catalog, 400, firstBand: WeaponExchange.Band(40), bands: 2, fightToEnd: true))
        {
            LogUnit spotter = LogOf(o, il38), sub = LogOf(o, foxtrot);
            bool lostSpotter = o.Log.Events.Any(e => e.Unit == spotter.Id && e.Kind == LogEventKind.Lost && e.Band == ExchangeLog.KeyOf(40));
            if (!lostSpotter || !Detected(o, foxtrot, ExchangeLog.KeyOf(40)) || !o.Log.Bands.Contains(ExchangeLog.KeyOf(25)))
                continue;
            cases++;
            Assert.True(o.Log.Events.Any(e => e.Unit == sub.Id && e.Kind == LogEventKind.ContactLost && e.Band == ExchangeLog.KeyOf(25)), "the spotter down: its contact lost from the next band");
            Assert.True(!o.Log.Salvos.Any(s => s.Band == ExchangeLog.KeyOf(25) && s.Results.Any(r => r.Target == sub.Id)), "nothing at the Foxtrot then");
        }
        Assert.True(cases > 0, $"(runs where the Il-38 found it and was shot down: {cases})");
    }

    // (Low-flying strikers are seen by ships at short range unless an AEW aircraft is up.) Two A-6Es (AntiShipHeavy, Harpoons
    // released at 52 nm) against two Kresta I and a Kresta II radiating, from the 100 nm band: the Krestas never hold them in the long band
    // (a low flyer: ships see it at 12 nm); with a Ka-25Ts (AEW) of theirs up, they do. Four Tu-16Ks (HeavyBomber, high) are seen at 100 nm.
    public static void LowFlyersAreSeenLateUnlessAnAewIsUp()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        PlanBuilder Kresta(PlanBuilder p) => p.Ships(R, "wp_rkr_kresta1", 2).Ships(R, "wp_bpk_kresta2");
        BattlePlan low = Kresta(new PlanBuilder(catalog).Aircraft(B, "usn_a-6e", 2, "AntiShipHeavy")).Plan;
        Assert.True(Fights(low, catalog, 20, bands: 1).All(o => low.Units.Where(u => u.SideId == B).All(a => !Detected(o, a, ExchangeLog.KeyOf(100)))), "low: unseen at 100 nm");
        BattlePlan aew = Kresta(new PlanBuilder(catalog).Aircraft(B, "usn_a-6e", 2, "AntiShipHeavy")).Aircraft(R, "wp_ka-25ts", 1, "AEW").Plan;
        Assert.True(Fights(aew, catalog, 20, bands: 1).All(o => aew.Units.Where(u => u.UnitIni == "usn_a-6e").All(a => Detected(o, a, ExchangeLog.KeyOf(100)))), "with an AEW up: seen at 100 nm");
        BattlePlan high = new PlanBuilder(catalog).Aircraft(R, "wp_tu-16k", 4, "Strike").Ships(B, "usn_ffg_oliver_hazard_perry").Plan;
        Assert.True(Fights(high, catalog, 20, bands: 1).All(o => high.Units.Where(u => u.SideId == R).All(a => Detected(o, a, ExchangeLog.KeyOf(100)))), "a Badger, high: seen at 100 nm");
    }

    // --- EMCON -----------------------------------------------------------------------------------------------------------------

    // (A silent group facing a radiating enemy shoots first (ESM fix): ONE FREE BAND,
    // cancelled when the radiating enemy detects the silent group in that same band, it happens only when the silent side really fires
    // unseen) A silent Kirov (its own group) and a radiating Knox (another) against a radiating Slava, from 100 nm: the Kirov hears the Slava
    // (ESM), the Slava's radar can't see her at 100 nm but hears the Knox: the Kirov's SS-N-19s fly and the Slava fires nothing in that
    // band; the Kirov's radars on after it (RadarsOn). With a fresh campaign track on the Kirov (Tracked), no free band: the Slava fires at
    // 100 nm. A Ticonderoga and two Spruances in EMCON against a radiating Sovremenny and Udaloy at 40 nm: red's radars
    // find them in that band, so both fire in it, as when both radiate.
    // ((0.26, auto-resolve step 7b) The Kirov with two SS-N-19s left, not twenty, and the Slava the player's, fighting to the end: with
    // their game figures (15 deg/s of jink against her AK-630s, 32 ft against her SA-N-6's 82 ft floor) a full salvo sank her in the free
    // band in every run, and a hurt Slava broke off: either left her no band to reply in.)
    public static void ASilentGroupGetsAFreeBand()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Ambush(bool tracked) => new PlanBuilder(catalog, R).Ships(B, "wp_rkr_kirov", hull: h => h.Ammo["wp_ss-n-19"] = 2).Ships(B, "usn_ff_knox_84").Ships(R, "wp_rkr_slava").With(p =>
        {
            BattleUnit kirov = p.Units.Single(u => u.UnitIni == "wp_rkr_kirov"), knox = p.Units.Single(u => u.UnitIni == "usn_ff_knox_84");
            kirov.Silent = true;
            kirov.GroupId = 1;
            knox.GroupId = 2;
            kirov.Tracked = tracked;
        }).Plan;
        List<AutoResolve.Outcome> silent = Fights(Ambush(false), catalog, 40, bands: 2, fightToEnd: true);
        Assert.True(silent.All(o => Attacks(o, B, ExchangeLog.KeyOf(100)).Any(s => s.Weapon == "wp_ss-n-19") && Attacks(o, R, ExchangeLog.KeyOf(100)).Count == 0), "unseen: the Kirov fires at 100 nm, the Slava holds its fire");
        Assert.True(silent.All(o => o.Log.Events.Any(e => e.Kind == LogEventKind.RadarsOn && o.Log.Units[e.Unit].UnitIni == "wp_rkr_kirov")), "her radars on, logged");
        Assert.True(silent.Any(o => Attacks(o, R, ExchangeLog.KeyOf(40)).Count > 0) && silent.All(o => o.Log.CheckDetection() == null), "the Slava replies in the next band (I4)");
        Assert.True(Fights(Ambush(true), catalog, 40, bands: 1).All(o => Attacks(o, R, ExchangeLog.KeyOf(100)).Count > 0), "a fresh track on her: no free band");

        PlanBuilder Forces(PlanBuilder p) => p.Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_dd_spruance", 2).Ships(R, "wp_em_sovremenny").Ships(R, "wp_bpk_udaloy");
        List<AutoResolve.Outcome> seen = Fights(Forces(new PlanBuilder(catalog)).Silent(B).Plan, catalog, 40, firstBand: WeaponExchange.Band(40), bands: 1);
        Assert.True(seen.All(o => Attacks(o, B, ExchangeLog.KeyOf(40)).Count > 0 && Attacks(o, R, ExchangeLog.KeyOf(40)).Count > 0), "found by red's radars in the band: both fire");
        List<AutoResolve.Outcome> open = Fights(Forces(new PlanBuilder(catalog)).Plan, catalog, 40, firstBand: WeaponExchange.Band(40), bands: 1);
        Assert.True(open.All(o => Attacks(o, B, ExchangeLog.KeyOf(40)).Count > 0 && Attacks(o, R, ExchangeLog.KeyOf(40)).Count > 0), "both radiating: both fire at once");
    }

    // (A battle left early, continued by BattleExit.Settle, must not start blind nor fall back to the player's EMCON)
    // The rest of a battle (`continued`): a Ticonderoga and two Spruances (no emission state given) against a radiating Sovremenny and
    // Udaloy, from 100 nm, where neither side's radar reaches: every unit is held by the other side from the first band, no free band, and
    // nothing switches its radars on as if from silence.
    public static void AContinuedBattleCarriesItsContacts()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_dd_spruance", 2).Ships(R, "wp_em_sovremenny").Ships(R, "wp_bpk_udaloy")
            .With(p => p.Units.ForEach(u => u.Silent = null)).Plan;
        foreach (int seed in Enumerable.Range(0, 20))
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, catalog, seed, firstBand: WeaponExchange.Band(100), bands: 2, launch: false, continued: true);
            Assert.True(plan.Units.All(u => Detected(o, u, ExchangeLog.KeyOf(100))), $"seed {seed}: all held from the first band");
            Assert.True(!o.Log.Events.Any(e => e.Kind == LogEventKind.RadarsOn), $"seed {seed}: no EMCON imposed");
            Assert.True(Attacks(o, B, ExchangeLog.KeyOf(40)).Count > 0 && Attacks(o, R, ExchangeLog.KeyOf(40)).Count > 0, $"seed {seed}: no free band, both fire at 40 nm");
        }
    }

    // (The held side still defends.) In the free band the held side's fighters still meet the silent side's strikers:
    // the silent Kirov with four Tu-16Ks (AS-6) of hers against a radiating Slava with two F-14As: the Slava's air radar holds the Badgers
    // at 100 nm, the F-14s' Phoenixes fly at them, while the Slava's missiles wait for the next band.
    public static void TheHeldSideStillDefends()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(B, "wp_rkr_kirov").Aircraft(B, "wp_tu-16k", 4, "Strike")
            .Ships(R, "wp_rkr_slava").Aircraft(R, "usn_f-14a", 2, "AirToAirLongRange").Silent(B).Plan;
        List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 40, bands: 1);
        Assert.True(outcomes.All(o => Attacks(o, R, ExchangeLog.KeyOf(100), LogPhase.Missile).Count == 0), "the Slava held");
        Assert.True(outcomes.All(o => Attacks(o, R, ExchangeLog.KeyOf(100), LogPhase.Air).Count > 0), "her fighters still engage the strikers");
    }

    // (A submarine's surprise is only the sub's own attack: it fires first and its target can't
    // counter-attack it that band; the rest of the battle is fought normally.) A Kilo attacking four freighters escorted by a Perry: in the
    // band of its first attack, unfound, nothing is fired at it; the Perry isn't silenced as a whole (no free band).
    public static void ASubmarinesSurpriseIsItsOwnAttack()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan kilo = new PlanBuilder(catalog).Ships(R, "wp_ss_kilo").Ships(B, "civ_ms_freighter_a", 4).Ships(B, "usn_ffg_oliver_hazard_perry").Plan;
        BattleUnit boat = kilo.Units.Single(u => u.SideId == R);
        int First(AutoResolve.Outcome o) => Attacks(o, R).Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
        List<AutoResolve.Outcome> surprised = Fights(kilo, catalog, 200, firstBand: WeaponExchange.Band(12), bands: 2).Where(o => First(o) < int.MaxValue && !Detected(o, boat, First(o))).ToList();
        Assert.True(surprised.Count > 0 && surprised.All(o => !o.Log.Salvos.Any(s => s.Band == First(o) && s.Results.Any(r => r.Target == LogOf(o, boat).Id))),
            $"its first attack unfound: nothing at it in that band ({surprised.Count} runs)");
    }

    // Both silent, no aircraft: found at 12 nm and closer; a silent group that has found nothing by the short band
    // searches actively (its radars on, logged); in fog the eye's 12 nm is cut by a third, so there only the radars find them. Two Perrys
    // against two Perrys, both silent, from 40 nm: nothing in the 40 nm band; both seen in the 12 nm band, by eye in clear weather, by
    // their radars switched on in fog.
    public static void SilentForcesMeetAtShortRange()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan(BattleWeather weather) => new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry", 2).Ships(R, "usn_ffg_oliver_hazard_perry", 2)
            .Silent(B).Silent(R).With(p => p.Weather = weather).Plan;
        foreach (BattleWeather weather in new[] { null, new BattleWeather { Fog = true, SeaState = 1, Clouds = "Overcast", WindFrom = "N", WindKnots = 5 } })
        {
            BattlePlan plan = Plan(weather);
            // ((0.26, step 6) Three bands from 40 nm: 40, 25, 12.)
            List<AutoResolve.Outcome> outcomes = Fights(plan, catalog, 20, firstBand: WeaponExchange.Band(40), bands: 3);
            string what = weather == null ? "clear" : "fog";
            Assert.True(outcomes.All(o => o.Log.Events.All(e => e.Band != ExchangeLog.KeyOf(40) || e.Kind != LogEventKind.Detected) && Attacks(o, B, ExchangeLog.KeyOf(40)).Count == 0 && Attacks(o, R, ExchangeLog.KeyOf(40)).Count == 0),
                $"{what}: nothing seen nor fired at 40 nm");
            Assert.True(outcomes.All(o => plan.Units.All(u => Detected(o, u, ExchangeLog.KeyOf(12)))), $"{what}: all seen at 12 nm");
            Assert.True(outcomes.All(o => o.Log.Events.Any(e => e.Band == ExchangeLog.KeyOf(12) && e.Kind == LogEventKind.RadarsOn)), $"{what}: radars switched on at 12 nm (searching, or seen)");
        }
    }

    // The AI's EMCON by its doctrine (BattleOrders.Silent): silent a submarine always, an intercept, a blockade,
    // a submarine blockade, a hunt or a port's approaches, leaving or in transit; radiating an escort (a convoy's), a landing, a hold on
    // station, on patrol or on a coastal patrol. Plot puts it on every AI unit of a battle plan (BattleUnit.Silent); the player's are left
    // to the rule (null: silent).
    public static void TheAiUsesEmconByDoctrine()
    {
        bool Silent(BattleIntent intent, AiTask task = null, bool sub = false) => BattleOrders.Silent(intent, task, sub);
        Assert.True(Silent(BattleIntent.Escort, sub: true) && Silent(BattleIntent.Attack, new InterceptTask()) && Silent(BattleIntent.Withdraw) && Silent(BattleIntent.Transit),
            "silent: a submarine, an intercept, leaving, in transit");
        foreach (string kind in new[] { LaneTask.Blockade, LaneTask.SubBlockade, LaneTask.Hunt, LaneTask.Approach })
            Assert.True(Silent(BattleIntent.Hold, new LaneTask { Kind = kind }), $"silent: holding on a {kind}");
        foreach (string kind in new[] { LaneTask.Coastal, LaneTask.Scout })
            Assert.True(!Silent(BattleIntent.Hold, new LaneTask { Kind = kind }), $"radiating: holding on a {kind}");
        Assert.True(!Silent(BattleIntent.Escort, new EscortTask()) && !Silent(BattleIntent.Land, new InvasionTask()) && !Silent(BattleIntent.Hold, new StationTask())
                    && !Silent(BattleIntent.Hold, new PatrolTask()) && !Silent(BattleIntent.Hold),
            "radiating: an escort, a landing, a station, a patrol, no task");

        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 9501, Point = new DynamicCampaignMod.Core.Geo.GeoPoint(27.5, 125.0), PlayerSideId = B, EnemySideId = R };
        eastSea.Position = DynamicCampaignMod.Core.Geo.GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> ai = plan.Units.Where(u => u.SideId == R && u.Intent != null).ToList();
        Assert.True(ai.Count > 0 && ai.All(u => u.Silent == BattleOrders.Silent(u.Intent.Value, sim.State.AiSides[R].TaskOf(u.TaskForce.Id), u.Kind == BattleUnitKind.Submarine)),
            "every AI unit's EMCON by its doctrine");
        Assert.True(plan.Units.Where(u => u.SideId == B).All(u => u.Silent == null), "the player's: by the rule (silent)");
    }

    // --- Weather -----------------------------------------------------------------------------------------------------------------

    // (Sea state 7+ or a typhoon grounds helicopters; carrier wings stay on deck in a typhoon or sea state 8+; fog cuts air
    // and visual detection, sea state 5-6 sonar, snorkel spotting and small craft; closed decks stop launches only)
    // The grounding rule; an Udaloy's Ka-27s (her air group, launched) at sea state 7 stay aboard and at 6 fly, while a Ka-27 pair already
    // in the air (the plan's own) fights at 7; and two F-14As with an E-2C's track on a Tu-142M 40 nm off: in clear weather the E-2C holds
    // it, in fog too (200 x 2/3); without the E-2C, the F-14s' own 50 nm hold it in clear weather, not in fog (33 nm).
    public static void WeatherGroundsAndCuts()
    {
        BattleWeather Seas(int state, bool typhoon = false) => new BattleWeather { SeaState = state, Typhoon = typhoon, Clouds = "Overcast", WindFrom = "N", WindKnots = 30 };
        Assert.True(!WeaponExchange.Grounded(Seas(6), true, true) && WeaponExchange.Grounded(Seas(7), true, true) && WeaponExchange.Grounded(Seas(3, true), true, true),
            "helicopters launched: flying at sea state 6, aboard at 7 and in a typhoon");
        Assert.True(!WeaponExchange.Grounded(Seas(7), false, true) && WeaponExchange.Grounded(Seas(8), false, true) && WeaponExchange.Grounded(Seas(5, true), false, true)
                    && !WeaponExchange.Grounded(Seas(9), false, false) && !WeaponExchange.Grounded(Seas(9), true, false) && !WeaponExchange.Grounded(null, true, true),
            "a deck's aircraft: flying at sea state 7, aboard at 8 and in a typhoon; one already in the air never; calm, none");

        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (int state in new[] { 6, 7 })
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_bpk_udaloy").Ships(B, "usn_ssn_los_angeles").With(p => p.Weather = Seas(state)).Plan;
            bool flew = Fights(plan, catalog, 40, firstBand: WeaponExchange.Band(40), bands: 3, launch: true).Any(o => o.Log.Units.Any(u => u.Virtual && u.UnitIni == "wp_ka-27"));
            Assert.True(flew == (state < 7), $"sea state {state}: the Udaloy's Ka-27s {(flew ? "flew" : "stayed aboard")}");
        }
        BattlePlan aloft = new PlanBuilder(catalog).Aircraft(R, "wp_ka-27", 2, "ASW").Ships(R, "wp_bpk_udaloy").Ships(B, "usn_ssn_los_angeles").With(p => p.Weather = Seas(7)).Plan;
        List<BattleUnit> helos = aloft.Units.Where(u => u.UnitIni == "wp_ka-27").ToList();
        Assert.True(Fights(aloft, catalog, 10, firstBand: WeaponExchange.Band(40), bands: 1).All(o => helos.All(h => LogOf(o, h) != null)), "sea state 7: a pair already in the air fights on");

        foreach (bool fog in new[] { false, true })
            foreach (bool e2c in new[] { true, false })
            {
                PlanBuilder p = new PlanBuilder(catalog).Aircraft(B, "usn_f-14a", 2, "AirToAirLongRange").Aircraft(R, "wp_tu-142m", 1, "ASW");
                if (e2c)
                    p.Aircraft(B, "usn_e-2c", 1, "AEW");
                BattlePlan plan = p.With(x => x.Weather = fog ? new BattleWeather { Fog = true, SeaState = 1, Clouds = "Overcast", WindFrom = "N", WindKnots = 5 } : null).Plan;
                BattleUnit bear = plan.Units.Single(u => u.SideId == R);
                bool held = Fights(plan, catalog, 10, firstBand: WeaponExchange.Band(40), bands: 1).All(o => Detected(o, bear, ExchangeLog.KeyOf(40)));
                Assert.True(held == (e2c || !fog), $"{(fog ? "fog" : "clear")}, {(e2c ? "an E-2C" : "the F-14s alone")}: the Bear {(held ? "held" : "not held")} at 40 nm");
            }
    }

    // --- The map's sensors, shared --------------------------------------------------------------------------------------------------

    // (The campaign map itself must NOT change.) Intel/Detection's sensor choice, now a pure function the exchange shares
    // (ShipSensors, FlightSensors), gives what the map's private one gave for every ship and every aircraft loadout of the snapshot: the
    // map's rule, written out here as it was before step 5 (0.19.1-0.22).
    // ((Rework O1: real sensors replace the flat SensorProfile tables; was MapSensorsUnchanged) The map changed on
    // purpose: every ship's and aircraft's surface and air ranges are its real sensors' (Intel/SensorSuite over its SightFacts). (The
    // exchange keeps the flat tables, Detection.FlatShipSensors and FlatFlightSensors, the map's rule before O1: checked here too;
    // map and auto-resolve differ on purpose until a later pass.) For every ship and every aircraft loadout of the snapshot: a submarine sees by
    // its flat table as before; any other unit with sensors of its own by them (SurfaceNm and AirNm its reach on the reference destroyer and
    // fighter), its submarine range the flat table's, a carrier at least her air group's 200/200, a tanker without a radar 50/50; a unit
    // without data (the QH-50D) its flat table. The tables themselves as they were (bases, submarines, fallbacks).)
    public static void MapSensorsAreTheGameSensors()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        string Of(SensorProfile s) => $"{s.SurfaceNm}/{s.AirNm}/{s.SubsurfaceNm}";
        foreach (string ini in catalog.Data.Ships.Keys)
        {
            ShipSpec spec = catalog.Ship(ini);
            bool sub = catalog.IsSubmarine(ini);
            SensorProfile flat = sub ? SensorProfile.Submarine : spec.HasRole("Carrier") ? SensorProfile.Carrier
                : spec.HasRole("ASW") || spec.GameAsw >= 5 ? SensorProfile.AswShip : SensorProfile.Ship;
            SensorProfile real = Detection.ShipSensors(spec, sub);
            Assert.True(Of(Detection.FlatShipSensors(spec, sub)) == Of(flat), $"{ini}: the exchange's flat table {Of(Detection.FlatShipSensors(spec, sub))}, before O1 {Of(flat)}");
            SensorSuite suite = SensorSuite.Of(spec.Sight, airborne: false);
            if (sub || suite == null)
            {
                Assert.True(Of(real) == Of(flat) && real.Suite == null, $"{ini}: {Of(real)}, its flat table {Of(flat)}");
                continue;
            }
            double surface = suite.Range(ContactKind.Surface, TargetSignature.ReferenceShip), air = suite.Range(ContactKind.Air, TargetSignature.ReferenceAircraft);
            if (spec.HasRole("Carrier"))
                (surface, air) = (Math.Max(surface, 200), Math.Max(air, 200));
            Assert.True(real.Suite != null && real.SurfaceNm == surface && real.AirNm == air && real.SubsurfaceNm == flat.SubsurfaceNm,
                $"{ini}: {Of(real)}, its sensors {surface}/{air}/{flat.SubsurfaceNm}");
        }
        foreach (string ini in catalog.Data.Aircraft.Keys)
        {
            AircraftSpec spec = catalog.Aircraft(ini);
            bool Is(string role) => spec.Roles.Any(r => r.Equals(role, StringComparison.OrdinalIgnoreCase));
            SensorSuite suite = SensorSuite.Of(spec.Sight, airborne: true);
            foreach (string loadout in spec.Loadouts.Select(l => l.Name).Concat(new string[] { null }))
                foreach (bool tanker in new[] { false, true })
                {
                    AirRole role = AirRoles.Of(loadout);
                    SensorProfile flat = tanker ? SensorProfile.Aircraft
                        : Is("AEW") || role == AirRole.Support && (loadout ?? "").StartsWith("AEW", StringComparison.OrdinalIgnoreCase) ? SensorProfile.AewAircraft
                        : role == AirRole.Asw ? SensorProfile.AswAircraft
                        : Is("MPA") || role == AirRole.Recon ? SensorProfile.ReconAircraft : SensorProfile.Aircraft;
                    SensorProfile real = Detection.FlightSensors(spec, loadout, tanker);
                    Assert.True(Of(Detection.FlatFlightSensors(spec, loadout, tanker)) == Of(flat), $"{ini} {loadout} tanker {tanker}: the exchange's flat table changed");
                    string expected = suite == null || tanker && !suite.HasRadar ? Of(flat)
                        : $"{suite.Range(ContactKind.Surface, TargetSignature.ReferenceShip)}/{suite.Range(ContactKind.Air, TargetSignature.ReferenceAircraft)}/{flat.SubsurfaceNm}";
                    Assert.True(Of(real) == expected, $"{ini} {loadout} tanker {tanker}: {Of(real)}, expected {expected}");
                }
        }
        Assert.True(Of(SensorProfile.Ship) == "70/150/20" && Of(SensorProfile.AswShip) == "70/150/50" && Of(SensorProfile.Carrier) == "200/200/50"
                    && Of(SensorProfile.AewAircraft) == "200/200/0" && Of(SensorProfile.Aircraft) == "50/50/0" && Of(SensorProfile.Convoy) == "70/150/0"
                    && Of(SensorProfile.Base) == "100/200/0" && Of(SensorProfile.Submarine) == "50/20/20",
            "(the flat tables as they were)");
    }

    // (Performance: the plan's target, a typical battle well under 2 ms) A Kirov group against two Spruances with their helicopters, 200
    // seeds after a warm-up: under 2 ms a resolution on average.
    public static void TheDetectionStepStaysFast()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_rkr_kirov").Ships(R, "wp_em_sovremenny").Ships(R, "wp_bpk_udaloy").Ships(B, "usn_dd_spruance", 2).Plan;
        AutoResolve.Resolve(plan, catalog, -1);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int seed = 0; seed < 200; seed++)
            AutoResolve.Resolve(plan, catalog, seed);
        double ms = timer.Elapsed.TotalMilliseconds / 200;
        Assert.True(ms < 2, $"{ms:0.000} ms a resolution");
    }
}
