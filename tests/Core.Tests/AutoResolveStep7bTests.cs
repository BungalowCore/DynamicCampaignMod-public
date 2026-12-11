using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 7b) Countermeasures from the game data,
// a test a rule: Core/Data/Countermeasures and Sim/WeaponExchange.Countermeasures.cs, on the 1985 snapshot's figures (SnapshotCatalog), and
// through WeaponExchange.InFlight (one band of missile defence against missiles in flight, seeded) where the exchange must show it.
internal static class AutoResolveStep7bTests
{
    private const string B = "blue", R = "red";

    private static WeaponExchange.Unit Ship(IUnitCatalog catalog, string ini, string side = R) =>
        new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Ship, SideId = side, Battle = new BattleUnit { Tag = side + "-" + ini, SideId = side, UnitIni = ini, Kind = BattleUnitKind.Ship } };

    private static WeaponExchange.Unit Aircraft(IUnitCatalog catalog, string ini, string loadout, string side = B)
    {
        var unit = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, SideId = side, Battle = new BattleUnit { Tag = side + "-" + ini, SideId = side, UnitIni = ini, Kind = BattleUnitKind.Aircraft, LoadoutName = loadout } };
        foreach (var w in catalog.Aircraft(ini).Loadout(loadout).Weapons)
            unit.Load(w.Key, w.Value, w.Value);
        return unit;
    }

    private static void Defend(IUnitCatalog catalog, params WeaponExchange.Unit[] units) => WeaponExchange.Defences(units.ToList(), catalog, catalog.Weapon);

    // The share of `runs` single missiles of `ammo` that hit a lone `ship` (InFlight: one band of its defence, each seed one missile).
    private static double HitRate(SnapshotCatalog catalog, string ship, string ammo, int runs = 400)
    {
        int hits = 0;
        for (int seed = 0; seed < runs; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, ship).Plan;
            WeaponExchange.InFlight(plan, catalog, seed, new[] { (ammo, $"{R}-{ship}-0") }, null, null, out List<string> hit);
            hits += hit.Count;
        }
        return hits / (double)runs;
    }

    // Rule 1: each CIWS by its own MissileInterceptChance (weapons.ini), not a flat 0.45: a Spruance's two Phalanx (Mk 15, 65), a
    // Sovremenny's AK-630s (40), a Luda's 25 mm 2M-3 (-1: engages no missile, as the game's AI skips it). Two mounts at most a missile.
    // (Game 0.9.2: the game's figures rose, Phalanx Mk 15 40 -> 65, AK-630 20 -> 40, and the SS-N-22 lost its evasiveness
    // 45 -> 0; the SS-N-19's 15 is now the evasion the test shows.)
    public static void EachCiwsByItsOwnInterceptChance()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponExchange.Unit spruance = Ship(catalog, "usn_dd_spruance"), sovremenny = Ship(catalog, "wp_em_sovremenny"), luda = Ship(catalog, "plan_dd_luda1");
        Defend(catalog, spruance, sovremenny, luda);
        Assert.True(spruance.CiwsPct.Count == 2 && spruance.CiwsPct.All(p => p == 65), $"Spruance: two Phalanx at 65 ({string.Join("/", spruance.CiwsPct)})");
        Assert.True(sovremenny.CiwsPct.Count >= 2 && sovremenny.CiwsPct.All(p => p == 40), $"Sovremenny: AK-630s at 40 ({string.Join("/", sovremenny.CiwsPct)})");
        Assert.True(luda.CiwsPct.Count == 0, $"Luda: its 25 mm engages no missile ({string.Join("/", luda.CiwsPct)})");
        WeaponSpec harpoonA = catalog.Weapon("usn_rgm-84a");
        double phalanx = WeaponExchange.CiwsStop(spruance, harpoonA, 1), ak630 = WeaponExchange.CiwsStop(sovremenny, harpoonA, 1), none = WeaponExchange.CiwsStop(luda, harpoonA, 1);
        Assert.True(Math.Abs(phalanx - (1 - 0.35 * 0.35)) < 0.01 && Math.Abs(ak630 - (1 - 0.6 * 0.6)) < 0.01 && none == 0,
            $"against a Harpoon A (the reference's speed and size): Phalanx pair {phalanx:0.###} (0.88), AK-630 pair {ak630:0.###} (0.64), 25 mm 0");
        // (Speed and evasion in points, the game's scorer: an SS-N-22 at 1,555 kn about 8 points off; an SS-N-19, slower at 1,100 kn but
        // jinking (evasiveness 15), more; an SS-N-2C, big and slow, a little more than the reference.)
        double ssn22 = Countermeasures.CiwsChance(65, catalog.Weapon("wp_ss-n-22")), ssn19 = Countermeasures.CiwsChance(65, catalog.Weapon("wp_ss-n-19"));
        Assert.True(ssn22 < 0.6 && ssn22 > 0.5, $"a Phalanx against an SS-N-22: its speed only ({ssn22:0.###})");
        Assert.True(ssn19 < ssn22 && ssn19 < 0.65 - 0.15, $"a Phalanx against an SS-N-19: its speed and its 15 of evasion ({ssn19:0.###})");
        Assert.True(Countermeasures.CiwsChance(40, catalog.Weapon("wp_ss-n-2c")) > 0.4, "a Phalanx against an SS-N-2C: a little over 40 %");
    }

    // Rule 1: chaff is a soft kill of its own with rounds that run out: a ship with two rounds decoys at most two missiles a battle; with
    // her own more, against sixty SS-N-2s (radar, AntiCountermeasuresBonus -0.15). The rounds are a ship's own figures (Mk 36 SRBOC
    // launchers, 35 rounds each; all_ship_chaff_late's SpoofChance 0.5). (Game 0.9.2: twenty became sixty. Chaff comes after
    // the CIWS, and the Iowa's Phalanx went from 40 to 65, so of twenty SS-N-2s only one or two still reached her chaff.)
    public static void ChaffRunsOut()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        ShipSpec iowa = catalog.Ship("usn_bb_iowa");
        Assert.True(iowa.ChaffRounds > 2 && iowa.ChaffSpoof > 0, $"an Iowa has chaff ({iowa.ChaffRounds} rounds, {iowa.ChaffSpoof})");
        int Chaffed(int rounds, int seed)
        {
            iowa.ChaffRounds = rounds;
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, "usn_bb_iowa").Plan;
            var missiles = Enumerable.Repeat(("wp_ss-n-2", "red-usn_bb_iowa-0"), 60).ToList();
            AutoResolve.Outcome o = WeaponExchange.InFlight(plan, catalog, seed, missiles, null, null, out _);
            return o.Log.Salvos.SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.Decoyed && r.ByWeapon == ExchangeLog.ChaffKey);
        }
        int full = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            Assert.True(Chaffed(2, seed) <= 2, "two rounds: two missiles decoyed at most");
            full = Math.Max(full, Chaffed(70, seed));
        }
        Assert.True(full > 2, $"seventy rounds: more ({full} at most in a run)");
        Assert.True(Chaffed(0, 1) == 0, "none left: no chaff");
    }

    // Rule 2: seekers matter. An IR missile (SS-N-2C) ignores a ship's jammer and ((the game's rule) is decoyed by her
    // chaff, which has an IR signature); a radar one (SS-N-9) meets both; an anti-radiation one neither; an aircraft's dispenser is flares
    // too, so an IR air-to-air missile is decoyed by it.
    public static void AnIrMissileIgnoresJammingNotChaff()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec ir = catalog.Weapon("wp_ss-n-2c"), radar = catalog.Weapon("wp_ss-n-9"), arm = catalog.Weapon("wp_as-12"), aim9 = catalog.Weapon("usn_aim-9m");
        Assert.True(ir.GuidanceType == 1 && radar.GuidanceType == 3 && arm.GuidanceType == 4, "the seekers as the files give them");
        Assert.True(Countermeasures.ShipChaffVsIr && Math.Abs(Countermeasures.SpoofChance(ir, 0.5, Countermeasures.ShipChaffVsIr) - (0.5 - ir.AntiChaff)) < 1e-9
                    && Countermeasures.JamChance(ir, 0.45) == 0, "IR: a ship's chaff less its ACM, no jamming");
        Assert.True(Countermeasures.SpoofChance(radar, 0.5, false) > 0 && Countermeasures.JamChance(radar, 0.45) > 0, "radar: both");
        Assert.True(Countermeasures.SpoofChance(arm, 0.5, true) == 0 && Countermeasures.JamChance(arm, 0.45) == 0, "anti-radiation: neither");
        Assert.True(Math.Abs(Countermeasures.SpoofChance(aim9, 0.4, true) - (0.4 - aim9.AntiChaff)) < 1e-9 && Countermeasures.JamChance(aim9, 0.45) == 0,
            "an AIM-9M at an aircraft's dispenser: flares, less its ACM; no jamming");
        // (In the exchange: an SS-N-2C at a Ticonderoga (SLQ-32, chaff) is never jammed in 300 runs, sometimes decoyed by her chaff.)
        int chaffed = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, "usn_cg_ticonderoga").Plan;
            AutoResolve.Outcome o = WeaponExchange.InFlight(plan, catalog, seed, new[] { ("wp_ss-n-2c", "red-usn_cg_ticonderoga-0") }, null, null, out _);
            List<LogRound> rounds = o.Log.Salvos.SelectMany(s => s.Results).ToList();
            Assert.True(!rounds.Any(r => r.Fate == RoundFate.Decoyed && r.ByWeapon == ExchangeLog.EcmKey), "an IR SS-N-2C is never jammed");
            chaffed += rounds.Count(r => r.Fate == RoundFate.Decoyed && r.ByWeapon == ExchangeLog.ChaffKey);
        }
        Assert.True(chaffed > 0, $"her chaff decoys some ({chaffed})");
    }

    // Rule 2: a jammer's chance by its JamChance less the missile's AntiJammerBonus; a home-on-jam missile (the files' Secondary-
    // PassiveRadarGuidanceType) is drawn by the jamming: the chance at HomeOnJamShare (the game's scorer's 0.65).
    public static void HomeOnJamMissilesAreDrawnByTheJamming()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec harpoonA = catalog.Weapon("usn_rgm-84a"), as4 = catalog.Weapon("wp_as-4");
        Assert.True(harpoonA.HomeOnJam && !as4.HomeOnJam, "the Harpoon homes on a jammer, the AS-4 doesn't (the files)");
        double slq32 = 0.45;
        Assert.True(Math.Abs(Countermeasures.JamChance(harpoonA, slq32) - (0.45 * 0.65 - 0.15)) < 1e-9, "SLQ-32 against a Harpoon A: 0.45 x 0.65 - 0.15 (the game's scorer's order)");
        Assert.True(Math.Abs(Countermeasures.JamChance(as4, slq32) - (0.45 - as4.AntiJam)) < 1e-9, "against an AS-4: the full 0.45 less its AJ");
        // (A Ticonderoga's own jammer, the SLQ-32's 0.45, read for her; a Spruance has none in the game's files.)
        WeaponExchange.Unit ticonderoga = Ship(catalog, "usn_cg_ticonderoga"), spruance = Ship(catalog, "usn_dd_spruance");
        Defend(catalog, ticonderoga, spruance);
        Assert.True(ticonderoga.Jam == 0.45 && spruance.Jam == 0, $"a Ticonderoga jams at the SLQ-32's 0.45 ({ticonderoga.Jam}), a Spruance not ({spruance.Jam})");
    }

    // Rule 3: an aircraft's own jammer (built-in, or a pod in its loadout) and its dispenser make a SAM at it miss more; a radar SAM meets
    // both, an IR missile only the flares; a round is used a missile.
    public static void AircraftPodsAndFlaresSpoilMissiles()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        string podded = catalog.Aircraft("usaf_f-4e").Loadouts.First(l => l.Weapons.ContainsKey("usaf_alq-119")).Name;
        string bare = catalog.Aircraft("usaf_f-4e").Loadouts.First(l => !l.Weapons.ContainsKey("usaf_alq-119") && l.Weapons.Count > 0).Name;
        WeaponExchange.Unit withPod = Aircraft(catalog, "usaf_f-4e", podded), without = Aircraft(catalog, "usaf_f-4e", bare), tomcat = Aircraft(catalog, "usn_f-14a", "AirToAirIntercept");
        Defend(catalog, withPod, without, tomcat);
        Assert.True(withPod.Jam == 0.3 && without.Jam == 0, $"an F-4E with an ALQ-119 pod jams at 0.3, without one not ({withPod.Jam}, {without.Jam})");
        Assert.True(tomcat.Jam == 0.25 && tomcat.ChaffLeft == catalog.Aircraft("usn_f-14a").ChaffRounds && tomcat.ChaffSpoof == 0.4,
            $"an F-14A: its DECM 0.25 and its dispenser ({tomcat.Jam}, {tomcat.ChaffLeft} rounds at {tomcat.ChaffSpoof})");
        WeaponSpec sm1 = catalog.Weapon("usn_rim-66b"), aim9 = catalog.Weapon("usn_aim-9m");
        int rounds = withPod.ChaffLeft;
        double through = WeaponExchange.Through(sm1, withPod);
        Assert.True(Math.Abs(through - (1 - (0.3 - 0.15)) * (1 - (0.4 - 0.2))) < 1e-9 && withPod.ChaffLeft == rounds - 1,
            $"an SM-1 at the podded F-4E: x{through:0.###} (jam 0.15 left, chaff 0.2), a round used");
        Assert.True(WeaponExchange.Through(sm1, without) > through, "without the pod more SM-1s hit");
        double flares = WeaponExchange.Through(aim9, withPod);
        Assert.True(Math.Abs(flares - (1 - (0.4 - aim9.AntiChaff))) < 1e-9, $"an AIM-9M: the flares only (x{flares:0.###})");
        withPod.ChaffLeft = 0;
        Assert.True(WeaponExchange.Through(aim9, withPod) == 1, "out of rounds: nothing against an IR missile");
    }

    // Rule 3 ((like the game) an escort jammer shortens the enemy's radar detection of the aircraft it covers, no
    // jam roll): a dedicated escort jammer (EA-6B ALQ-99 0.45, Tu-16P Buket 0.25) covers its side's aircraft in the fight; an SM-1 at an
    // A-6E meets only the A-6E's own jammer; a carrier's wing is covered by the EW jammers of her air group (the Nimitz's EA-6Bs), which
    // stand off and aren't in the exchange. In a battle, the enemy's radars find the escorted aircraft later.
    public static void AnEscortJammerCoversItsStrike()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        Assert.True(WeaponExchange.EscortJamOf(catalog.Aircraft("usn_ea-6b")) == 0.45 && WeaponExchange.EscortJamOf(catalog.Aircraft("wp_tu-16p")) == 0.25
                    && WeaponExchange.EscortJamOf(catalog.Aircraft("usn_f-14a")) == 0, "EA-6B 0.45, Tu-16P 0.25, an F-14A none");
        string strike = catalog.Aircraft("usn_a-6e").Loadouts.First(l => l.Weapons.Count > 0).Name;
        WeaponExchange.Unit intruder = Aircraft(catalog, "usn_a-6e", strike), alone = Aircraft(catalog, "usn_a-6e", strike, side: R),
                            prowler = Aircraft(catalog, "usn_ea-6b", catalog.Aircraft("usn_ea-6b").Loadouts.First().Name);
        Defend(catalog, intruder, alone, prowler);
        WeaponExchange.Escorts(new[] { intruder, alone, prowler });
        Assert.True(intruder.EscortJam == 0.45 && alone.EscortJam == 0, "the EA-6B covers its own side's A-6E only");
        // (The game's burn-through, ECM.JamUnit: an SPS-48 (2,400 kW, 41 dB, S-band) against an A-6E (50 m²) under the
        // EA-6B's three ALQ-99 (11 kW, 5 dB, S-band among theirs) 40 nm off: about 11 nm; an X-band-only jammer covers nothing.)
        var sps48 = new SensorFact { Kind = "Radar", Name = "SPS-48", PeakPowerKw = 2400, GainDb = 41, Frequency = "S-Band" };
        Assert.True(prowler.OwnJammers.Count == 3 && intruder.CoverJammers.Count == 3 && catalog.Aircraft("usn_a-6e").RcsM2 == 50, "three ALQ-99 over the A-6E (50 m²)");
        double burn = Countermeasures.BurnThroughNm(sps48, intruder.CoverJammers, 50, 40, catalog.Aircraft("usn_a-6e").BurnThroughRatio);
        Assert.True(burn > 10 && burn < 12.5, $"burn-through {burn:0.#} nm");
        Assert.True(double.IsPositiveInfinity(Countermeasures.BurnThroughNm(sps48, new[] { new SensorFact { Kind = "ECM", PeakPowerKw = 11, GainDb = 5, Frequencies = "X-Band" } }, 50, 40, 30)),
            "a jammer not on the radar's band: no cut");
        WeaponSpec sm1 = catalog.Weapon("usn_rim-66b");
        intruder.ChaffLeft = alone.ChaffLeft = 0;
        Assert.True(WeaponExchange.Through(sm1, intruder) == WeaponExchange.Through(sm1, alone), "no jam roll for the escort: an SM-1's chance the same");
        // (A carrier's wing aloft: covered by her group's EA-6Bs.)
        var nimitz = new BattleUnit { Tag = "n", SideId = B, UnitIni = "usn_cvn_nimitz", Kind = BattleUnitKind.Ship };
        var wing = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, SideId = B, Virtual = true, Carrier = nimitz, AircraftIni = "usn_a-6e" };
        Defend(catalog, wing);
        WeaponExchange.Escorts(new[] { wing });
        Assert.True(wing.WingEscort == 0.45 && wing.EscortJam == 0.45, "a Nimitz's A-6E aloft: under her EA-6Bs' 0.45");
        // (In a battle: two F-14As 60 nm from a Kirov, with and without an EA-6B: her radars hold them later with it.)
        int Found(bool escorted, int seed)
        {
            var builder = new PlanBuilder(catalog).Aircraft(B, "usn_f-14a", 2, "AirToAirIntercept");
            if (escorted)
                builder.Aircraft(B, "usn_ea-6b", 1, catalog.Aircraft("usn_ea-6b").Loadouts.First().Name);
            BattlePlan plan = builder.Ships(R, "wp_rkr_kirov").Plan;
            var here = new DynamicCampaignMod.Core.Geo.GeoPoint(20, 130);
            foreach (BattleUnit u in plan.Units)
                u.Position = u.SideId == B ? here : DynamicCampaignMod.Core.Geo.GeoPoint.Offset(here, 90, 60);
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, catalog, seed, launch: false, fightToEnd: true);
            LogUnit f14 = o.Log.UnitOf("blue-usn_f-14a-0");
            int band = o.Log.Events.Where(e => e.Unit == f14.Id && e.Kind == LogEventKind.Detected).Select(e => o.Log.Bands.IndexOf(e.Band)).DefaultIfEmpty(99).Min();
            return band;
        }
        var pairs = Enumerable.Range(0, 20).Select(s => (Bare: Found(false, s), Covered: Found(true, s))).ToList();
        Assert.True(pairs.All(p => p.Covered >= p.Bare) && pairs.Any(p => p.Covered > p.Bare),
            $"found later under the EA-6B ({string.Join(" ", pairs.Select(p => $"{p.Bare}/{p.Covered}"))})");
    }

    // Rule 4: the missile's side. A Harpoon D (7 ft, ACM 0.4, AJ 0.35, defence bonus 0.05) beats an A (50 ft, pop-up, 0.2, 0.15): an SM-1's
    // altitude factor 0.16 x 0.95 against 0.82, a Sovremenny's jammer and chaff nothing against much (the game's floor, 0.01); through one
    // band of a Sovremenny's defence, D gets through far more often. Its rating's penetration 1.7, the C's 1.5. (Game 0.9.2:
    // D's evasiveness 10 -> 0, so a Phalanx meets D and A alike, where it was 30 % against 40 %, and D's penetration 1.9 -> 1.7.)
    public static void AHarpoonDBeatsAnA()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec a = catalog.Weapon("usn_rgm-84a"), c = catalog.Weapon("usn_rgm-84c"), d = catalog.Weapon("usn_rgm-84d"), sm1 = catalog.Weapon("usn_rim-66b");
        Assert.True(a.AltitudeFt == 50 && c.AltitudeFt == 15 && d.AltitudeFt == 7 && d.Evasion == 0 && d.SamDefence == 0.05 && d.AntiChaff == 0.4 && d.AntiJam == 0.35,
            "the files' figures: A 50 ft, C 15 ft, D 7 ft, evasiveness 0 (game 0.9.2; 10 before), bonus 0.05, ECCM 0.4 / 0.35");
        double fa = Countermeasures.SamFactor(sm1, a), fd = Countermeasures.SamFactor(sm1, d);
        Assert.True(Math.Abs(fa - 0.82) < 0.005 && Math.Abs(fd - 0.1523 * 0.95) < 0.005, $"an SM-1's factor: A {fa:0.###}, D {fd:0.###}");
        // (Game 0.9.2: the Harpoon D's evasiveness 10 -> 0, so a Phalanx meets D as it meets A; D's edge is its height and ECCM.)
        Assert.True(Math.Abs(Countermeasures.CiwsChance(40, d) - Countermeasures.CiwsChance(40, a)) < 1e-9, "a Phalanx: the same against D as against A");
        Assert.True(Countermeasures.JamChance(d, 0.35) == Countermeasures.JamFloor && Countermeasures.SpoofChance(d, 0.4, false) == Countermeasures.JamFloor
                    && Countermeasures.JamChance(a, 0.35) > 0.05 && Countermeasures.SpoofChance(a, 0.4, false) > 0.1,
            "a 0.35 jammer and 0.4 chaff: the game's floor (0.01) against D, much against A");
        // (Game 0.9.2: D's 1.9 -> 1.7, its evasiveness gone from the reference Phalanx's 40: (0.6 / 0.7)^0.7 = 0.90.)
        Assert.True(Math.Abs(Countermeasures.Penetration(a) - 1) < 1e-9 && Math.Abs(Countermeasures.Penetration(c) - 1.54) < 0.01 && Math.Abs(Countermeasures.Penetration(d) - 1.7) < 0.01,
            $"rating penetration A 1, C {Countermeasures.Penetration(c):0.##}, D {Countermeasures.Penetration(d):0.##}");
        double hitA = HitRate(catalog, "wp_em_sovremenny", "usn_rgm-84a"), hitD = HitRate(catalog, "wp_em_sovremenny", "usn_rgm-84d");
        // (Game 0.9.2: her AK-630s at 40, not 20, stop more of both, D 17 % and A 7 %; "far more often" is now twice as often,
        // where it was 10 points more.)
        Assert.True(hitD > 2 * hitA, $"at a Sovremenny: D hits {hitD:P0}, A {hitA:P0}");
    }

    // A missile's own jammer jams the SAMs fired at it
    // (SS-N-19_ECM 0.4 against an SM-1's AJ 0.15: x0.75); each CIWS against an aircraft by its own AircraftInterceptChance (two Phalanx at
    // 75: 1 - 0.25^2). MaxAttackVelocity is no limit, a penalty as the game's: the defence meets a missile at its terminal speed (an AS-4's
    // 1,550 kn, not its 2,400), an SM-1 (1,600) at it x0.67; a Sea Sparrow (RIM-7M, 1,000 kn) above its own, at the floor of 0, still fired
    // (MissileSamFloor); in battle a Perry's SM-1s do shoot AS-4s down. Below a SAM's MinAttackAltitude a penalty too, no ban: a Kirov's
    // SA-N-6 (82 ft) still stops Harpoon Ds at 7 ft, at x0.23 (game 0.9.2; x0.13 on 0.8.7's penalty of 0.45).
    public static void SelfJammersCiwsAgainstAircraftAndSamSpeedLimits()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec sm1 = catalog.Weapon("usn_rim-66b"), ssn19 = catalog.Weapon("wp_ss-n-19"), ssn12 = catalog.Weapon("wp_ss-n-12"), as4 = catalog.Weapon("wp_as-4"),
                   ssn22 = catalog.Weapon("wp_ss-n-22"), harpoon = catalog.Weapon("usn_rgm-84a"), seaSparrow = catalog.Weapon("usn_rim-7m"),
                   sa6 = catalog.Weapon("wp_sa-n-6"), harpoonD = catalog.Weapon("usn_rgm-84d");
        Assert.True(ssn19.SelfJam == 0.4 && ssn12.SelfJam == 0.3 && harpoon.SelfJam == 0, "SS-N-19 0.4, SS-N-12 0.3, Harpoon none (the files)");
        double plain = Countermeasures.AltitudeFactor(sm1, ssn19.AltitudeFt) * (1 - ssn19.SamDefence);
        Assert.True(Math.Abs(Countermeasures.SamFactor(sm1, ssn19) - plain * (1 - (0.4 - 0.15))) < 1e-9, "an SM-1 at an SS-N-19: x0.75 for her jammer");
        Assert.True(as4.TerminalKnots == 1550 && as4.DefenceKnots == 1550 && as4.SpeedKnots == 2400, "an AS-4 met at its TerminalVelocity, 1,550 kn");
        double f4 = Countermeasures.SpeedFactor(sm1, as4.DefenceKnots), f22 = Countermeasures.SpeedFactor(sm1, ssn22.DefenceKnots);
        Assert.True(sm1.MaxAttackKnots == 1600 && Math.Abs(f4 - (1 - 2 * Math.Min(0.5, 0.5 * sm1.SpeedPenalty * (1550 - 800) / 3200.0))) < 1e-9 && f4 < 0.7 && f4 > 0.6
                    && f22 < 0.7 && Countermeasures.SpeedFactor(sm1, harpoon.DefenceKnots) == 1, $"the speed term: AS-4 x{f4:0.##}, SS-N-22 x{f22:0.##}, Harpoon x1");
        // (Above the SAM's MaxAttackVelocity the excess counts too: (min(v, L) - L/2) / 2L + (v - L) / L.)
        double over = Countermeasures.SpeedFactor(seaSparrow, as4.DefenceKnots);
        double cost = Math.Min(0.5, 0.5 * seaSparrow.SpeedPenalty * ((1000 - 500) / 2000.0 + (1550 - 1000) / 1000.0));
        Assert.True(seaSparrow.MaxAttackKnots == 1000 && Math.Abs(over - (1 - 2 * cost)) < 1e-9, $"a Sea Sparrow at an AS-4, above its limit: x{over:0.##}, no ban");
        Assert.True(WeaponExchange.VsMissile(0.3 * over, seaSparrow, as4) >= WeaponExchange.MissileSamFloor, "still fired, at the floor at least");
        double low = Countermeasures.AltitudeFactor(sa6, harpoonD.AltitudeFt);
        // (Game 0.9.2: the SA-N-6's InterceptOutOfAltitudePenalty 0.45 -> 0.4, so x0.23 where it was x0.13.)
        Assert.True(sa6.MinAttackFt == 82 && sa6.AltitudePenalty == 0.4 && low > 0.2 && low < 0.3, $"an SA-N-6 at a Harpoon D under its floor: x{low:0.##}, a penalty, no ban");
        // (In battle: a Perry's SM-1s shoot AS-4s down; a Kirov's SA-N-6s stop Harpoon Ds.)
        int Stopped(string ship, string ammo, string sam)
        {
            int n = 0;
            for (int seed = 0; seed < 150; seed++)
            {
                BattlePlan plan = new PlanBuilder(catalog).Ships(R, ship).Plan;
                AutoResolve.Outcome o = WeaponExchange.InFlight(plan, catalog, seed, new[] { (ammo, $"{R}-{ship}-0") }, null, null, out _);
                n += o.Log.Salvos.SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.ShotDown && r.ByWeapon == sam);
            }
            return n;
        }
        int perry = Stopped("usn_ffg_oliver_hazard_perry", "wp_as-4", "usn_rim-66e"), kirov = Stopped("wp_rkr_kirov", "usn_rgm-84d", "wp_sa-n-6");
        Assert.True(perry > 0 && kirov > 0, $"a Perry's SM-1s stop AS-4s ({perry} of 150), a Kirov's SA-N-6s Harpoon Ds ({kirov})");
        WeaponExchange.Unit spruance = Ship(catalog, "usn_dd_spruance"), luda = Ship(catalog, "plan_dd_luda1");
        Defend(catalog, spruance, luda);
        Assert.True(spruance.CiwsAirPct.Take(2).All(p => p == 75) && Math.Abs(WeaponExchange.CiwsVsAircraft(spruance, 1) - (1 - 0.25 * 0.25)) < 1e-9,
            $"a Spruance's Phalanx against an aircraft over her: 75 each ({WeaponExchange.CiwsVsAircraft(spruance, 1):0.###})");
        Assert.True(Math.Abs(WeaponExchange.CiwsVsAircraft(spruance, 0.5) - 0.5 * (1 - 0.25 * 0.25)) < 1e-9, "an escort's at half");
        Assert.True(luda.CiwsPct.Count == 0 && luda.CiwsAirPct.Count > 0, "a Luda's 25 mm: no missile, but aircraft");
    }

    // The flat values gone for ships read from the game's files, kept for a hand-rated one (a test's catalogue): its Ecm at EcmPk, its CIWS
    // at CiwsPk (Legacy).
    public static void HandRatedShipsKeepTheFlatValues()
    {
        var catalog = new FixedCatalog();
        var unit = Ship(catalog, "usn_cv_kitty_hawk");
        unit.Ciws = catalog.Ship("usn_cv_kitty_hawk").Ciws;
        Defend(catalog, unit);
        Assert.True(unit.Legacy && unit.ChaffLeft == 0 && unit.Jam == 0 && unit.Ciws == 2, "a hand-rated carrier: the flat values (Legacy)");
        var missile = new WeaponSpec { Key = "ssm", Category = AmmoCategory.Missile, SpeedKnots = 600 };
        Assert.True(Math.Abs(WeaponExchange.CiwsStop(unit, missile, 1) - (1 - Math.Pow(1 - WeaponExchange.CiwsPk, 2))) < 1e-9, "its two CIWS at the flat 0.45");
    }

    // ((Units 0.9.2) A close-in mount engages CiwsEngagementsPerMount (4) of the missiles reaching its
    // ship in a band, no more; each missile spends an engagement of every mount it meets. Fewer than that change nothing. A one-mount ship
    // meets four at its chance, the fifth at none; a ship with two Phalanxes meets four at both mounts' chance, the fifth at none; with
    // three mounts the third takes over, alone. Without the band's count (the tests' plain CiwsStop) every missile meets them all, as
    // before. The missiles in flight as a played battle is left are counted alike: a Perry's one Phalanx stops four of them at most.
    public static void ACiwsMountEngagesOnlySoManyOfABandsMissiles()
    {
        var missile = new WeaponSpec { Key = "ssm", Category = AmmoCategory.Missile, SpeedKnots = 600 };
        int n = WeaponExchange.CiwsEngagementsPerMount;
        Assert.True(n == 4, $"the approved limit: 4 ({n})");
        WeaponExchange.Unit Mounts(int count) => new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Ship, CiwsPct = Enumerable.Repeat(65.0, count).ToList() };
        var engaged = new Dictionary<WeaponExchange.Unit, int[]>();
        List<double> Band(WeaponExchange.Unit ship, int missiles)
        {
            engaged.Clear();
            return Enumerable.Range(0, missiles).Select(_ => WeaponExchange.CiwsStop(ship, missile, 1, engaged)).ToList();
        }
        string Show(List<double> band) => string.Join(" / ", band.Select(c => c.ToString("0.###")));
        // (One mount.)
        WeaponExchange.Unit single = Mounts(1);
        double one = WeaponExchange.CiwsStop(single, missile, 1);
        List<double> alone = Band(single, n + 1);
        Assert.True(one > 0 && alone.Take(n).All(c => Math.Abs(c - one) < 1e-12) && alone[n] == 0 && engaged[single][0] == n,
                    $"one mount: {Show(alone)} (unlimited {one:0.###})");
        // (Two mounts: each missile spends one engagement of both.)
        WeaponExchange.Unit two = Mounts(2);
        double pair = WeaponExchange.CiwsStop(two, missile, 1);
        List<double> band = Band(two, n + 1);
        Assert.True(pair > one && band.Take(n).All(c => Math.Abs(c - pair) < 1e-12) && band[n] == 0 && WeaponExchange.CiwsStop(two, missile, 1) == pair,
                    $"two mounts, {n} engagements each: {Show(band)} (unlimited {pair:0.###})");
        // (Fewer than the limit: every one meets them all, as without it; each mount has spent one engagement a missile.)
        List<double> few = Band(two, n - 1);
        Assert.True(few.All(c => Math.Abs(c - pair) < 1e-12) && engaged[two].All(e => e == n - 1), $"{n - 1} missiles at two mounts: {Show(few)}");
        // (Three mounts: the best two meet the first four, the third the fifth, alone.)
        List<double> more = Band(Mounts(3), n + 1);
        Assert.True(more.Take(n).All(c => Math.Abs(c - pair) < 1e-12) && Math.Abs(more[n] - one) < 1e-12, $"three mounts: {Show(more)} (one mount {one:0.###})");
        // (In flight as a played battle is left: twenty SS-N-2Cs at a lone Perry (one Phalanx); her Phalanx stops four at most in any run.)
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        const string perry = "usn_ffg_oliver_hazard_perry";
        WeaponExchange.Unit her = Ship(catalog, perry);
        Defend(catalog, her);
        Assert.True(her.CiwsPct.Count == 1, $"a Perry: one Phalanx ({string.Join("/", her.CiwsPct)})");
        var stops = new List<int>();
        for (int seed = 0; seed < 40; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, perry).Plan;
            var missiles = Enumerable.Repeat(("wp_ss-n-2c", $"{R}-{perry}-0"), 20).ToList();
            AutoResolve.Outcome o = WeaponExchange.InFlight(plan, catalog, seed, missiles, null, null, out _);
            stops.Add(o.Log.Salvos.SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.Ciws));
        }
        Assert.True(stops.All(s => s <= n) && stops.Max() > 0, $"her Phalanx's stops a run: {string.Join(" ", stops)}");
    }
}
