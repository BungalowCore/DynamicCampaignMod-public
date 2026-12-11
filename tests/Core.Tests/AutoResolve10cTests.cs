using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve 10c) Torpedoes by guidance x situation,
// the target's decoys and the game's reliability (WeaponExchange.TorpedoChance, TorpedoDecoy); stand-off aircraft, AEW and escort jammers,
// that stay while their side fights, out of the enemy's SAMs and behind their fighters (Leave, Geometry.AirNm, the air combat). On the 1985
// snapshot (SnapshotCatalog), seeded.
internal static class AutoResolve10cTests
{
    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);

    private static WeaponExchange.Unit Sub(string ini = "wp_ssn_victor3", string side = R) =>
        new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Submarine, SideId = side, Battle = new BattleUnit { Tag = side + "-" + ini, SideId = side, UnitIni = ini, Kind = BattleUnitKind.Submarine } };

    private static WeaponExchange.Unit Ship(string ini, string side = B) =>
        new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Ship, SideId = side, Battle = new BattleUnit { Tag = side + "-" + ini, SideId = side, UnitIni = ini, Kind = BattleUnitKind.Ship } };

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;

    // Option B: a wire-guided homing torpedo (Mk 48 ADCAP: GuidanceType 10, MidCourseCorrection 2), a homing one (53-65K: wake homing) and a
    // straight-runner (GuidanceType 0: a 53-56V-like spec) at their base chances, times the game's seeker and warhead reliability.
    public static void TorpedoesHitByTheirGuidanceAndReliability()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec mk48 = catalog.Weapon("usn_mk48_mod4_adcap"), k53 = catalog.Weapon("wp_53-65K");
        var straight = new WeaponSpec { Key = "straight", Category = AmmoCategory.Torpedo, Asuw = true, SpeedPenalty = 1, GuidanceType = 0, WarheadReliability = 0.85 };
        Assert.True(WeaponExchange.TorpedoGuidanceOf(mk48) == WeaponExchange.TorpedoGuidance.Wire, "the Mk 48 ADCAP is wire-guided");
        Assert.True(WeaponExchange.TorpedoGuidanceOf(k53) == WeaponExchange.TorpedoGuidance.Homing, "the 53-65K homes (on the wake)");
        Assert.True(WeaponExchange.TorpedoGuidanceOf(straight) == WeaponExchange.TorpedoGuidance.Straight, "GuidanceType 0 runs straight");
        Assert.True(Near(mk48.SeekerReliability, 0.95) && Near(mk48.WarheadReliability, 0.95) && Near(k53.SeekerReliability, 0.85), "the game's reliability read");
        WeaponExchange.Unit sub = Sub();
        Assert.True(Near(WeaponExchange.TorpedoChance(mk48, sub, 5, true), 0.70 * 0.95 * 0.95), $"Mk 48 unseen at 5 nm: {WeaponExchange.TorpedoChance(mk48, sub, 5, true):0.###}");
        Assert.True(Near(WeaponExchange.TorpedoChance(k53, sub, 5, true), 0.60 * 0.85 * 0.85), "53-65K unseen at 5 nm");
        Assert.True(Near(WeaponExchange.TorpedoChance(straight, sub, 5, true), 0.35 * 0.85), "a straight-runner unseen at 5 nm (no seeker: its warhead's reliability only)");
        // (Reliability: half the warhead's, half the chance.)
        var unreliable = new WeaponSpec { Key = "u", Category = AmmoCategory.Torpedo, SpeedPenalty = 1, GuidanceType = 8, SeekerReliability = 1, WarheadReliability = 0.5 };
        Assert.True(Near(WeaponExchange.TorpedoChance(unreliable, sub, 5, true), 0.60 * 0.5), "a warhead reliability of 0.5 halves the chance");
        // (A hand-made spec, its file not read: the flat TorpedoHit as before.)
        Assert.True(Near(WeaponExchange.TorpedoChance(new WeaponSpec { Key = "h", Category = AmmoCategory.Torpedo }, sub, 5, true), WeaponExchange.TorpedoHit), "a hand-made torpedo keeps TorpedoHit");
    }

    // Option B's situation: an undetected submarine at 12 nm or less x1, farther x0.75, detected (or a surface ship, an aircraft, a torpedo
    // whose shooter isn't known) x0.6.
    public static void TorpedoesHitByTheSituation()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponSpec mk48 = catalog.Weapon("usn_mk48_mod4_adcap");
        double best = WeaponExchange.TorpedoChance(mk48, Sub(), 12, true);
        Assert.True(Near(WeaponExchange.TorpedoChance(mk48, Sub(), 20, true), best * WeaponExchange.TorpedoFarFactor), "unseen beyond 12 nm: x0.75");
        Assert.True(Near(WeaponExchange.TorpedoChance(mk48, Sub(), 5, false), best * WeaponExchange.TorpedoDetectedFactor), "detected: x0.6");
        Assert.True(Near(WeaponExchange.TorpedoChance(mk48, Ship("usn_dd_spruance"), 5, true), best * WeaponExchange.TorpedoDetectedFactor), "a surface ship's: x0.6");
        Assert.True(Near(WeaponExchange.TorpedoChance(mk48, null, 0, false), best * WeaponExchange.TorpedoDetectedFactor), "one running as a battle was left: x0.6");
    }

    // Decoys from the game data: a Perry tows a Nixie (0.85) and carries 20 ADC Mk 1 (0.7); an Udaloy only the noisemakers. A Mk 48's
    // seeker (passive at ships, AntiCountermeasuresBonus 0.25, WireCountermeasureBonus 0.4 from a submarine) is spoofed at 0.85 - 0.65 by
    // the Nixie and the Udaloy's noisemakers at 0.7 - 0.65, both only when the ship is alerted (an unseen
    // submarine's torpedoes meet neither). A wake homer (65-76, 53-65K) and
    // a ship without decoys: never.
    public static void DecoysTakeAcousticTorpedoesOnly()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponExchange.Unit perry = Ship("usn_ffg_oliver_hazard_perry"), udaloy = Ship("wp_bpk_udaloy", R), freighter = Ship("civ_ms_freighter_a");
        WeaponExchange.Defences(new List<WeaponExchange.Unit> { perry, udaloy, freighter }, catalog, catalog.Weapon);
        Assert.True(Near(perry.TowedDecoySpoof, 0.85) && perry.NoisemakersLeft == 20 && Near(perry.NoisemakerSpoof, 0.7), $"the Perry's decoys: Nixie {perry.TowedDecoySpoof}, {perry.NoisemakersLeft} x {perry.NoisemakerSpoof}");
        Assert.True(Near(udaloy.TowedDecoySpoof, 0) && udaloy.NoisemakersLeft > 0, "the Udaloy: noisemakers, no Nixie");
        WeaponSpec mk48 = catalog.Weapon("usn_mk48_mod4_adcap"), k65 = catalog.Weapon("wp_65-76"), k53 = catalog.Weapon("wp_53-65K");
        WeaponExchange.Unit la = Sub("usn_ssn_los_angeles", B), victor = Sub();
        Assert.True(WeaponExchange.TorpedoDecoy(mk48, la, perry, true).Chance == 0, "Mk 48 unseen at a Perry: no decoy");
        var (atPerry, noise1) = WeaponExchange.TorpedoDecoy(mk48, la, perry, false);
        Assert.True(Near(atPerry, 0.85 - 0.25 - 0.4) && !noise1, $"Mk 48 detected, at a Perry: its Nixie {atPerry:0.##}");
        Assert.True(Near(WeaponExchange.TorpedoDecoy(mk48, la, udaloy, true).Chance, 0), "unseen at an Udaloy: no noisemaker (nobody heard it)");
        int before = udaloy.NoisemakersLeft;
        var (alerted, noise2) = WeaponExchange.TorpedoDecoy(mk48, la, udaloy, false);
        Assert.True(Near(alerted, Math.Max(WeaponExchange.DecoyFloor, 0.7 - 0.25 - 0.4)) && noise2, $"detected, at an Udaloy: its noisemakers {alerted:0.##}");
        Assert.True(udaloy.NoisemakersLeft == before, "asking uses nothing (Decoyed uses a round)");
        Assert.True(WeaponExchange.TorpedoDecoy(k65, victor, perry, false).Chance == 0 && WeaponExchange.TorpedoDecoy(k53, victor, perry, false).Chance == 0, "wake homers ignore decoys");
        Assert.True(WeaponExchange.TorpedoDecoy(mk48, la, freighter, false).Chance == 0, "a freighter has none");
        // (Through the exchange: an Udaloy pair counter-attacks the Los Angeles, which is detected after its first shots: some of its Mk 48s
        // are decoyed, logged so.)
        int decoyed = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(R, "wp_bpk_udaloy", 2).Ships(B, "usn_ssn_los_angeles").Plan;
            decoyed += AutoResolve.Resolve(plan, catalog, seed).Log.Salvos.SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.Decoyed && r.ByWeapon == ExchangeLog.NoisemakerKey);
        }
        // (A Soviet SET-65 (passive homing, AntiCountermeasuresBonus 0.1, no wire) at the Perry: her Nixie takes 0.75 of them.)
        Assert.True(Near(WeaponExchange.TorpedoDecoy(catalog.Weapon("wp_set-65"), victor, perry, false).Chance, 0.85 - 0.1), "SET-65 at an alerted Perry: 0.75");
        // (At a boat: a Mk 46 Mod 5 (AntiCountermeasuresBonus 0.2) dropped on a Los Angeles, alerted, meets her ADC Mk 1s (0.7): 0.5; its
        // chance AswTorpedoHit x 0.9 x 0.9.)
        WeaponExchange.Unit boat = Sub("usn_ssn_los_angeles", R);
        WeaponExchange.Defences(new List<WeaponExchange.Unit> { boat }, catalog, catalog.Weapon);
        WeaponSpec mk46 = catalog.Weapon("usn_mk46_mod5_air");
        var (atBoat, boatNoise) = WeaponExchange.TorpedoDecoy(mk46, perry, boat, true);
        Assert.True(Near(atBoat, 0.7 - 0.2) && boatNoise, $"a Mk 46 at a Los Angeles: her noisemakers {atBoat:0.##}");
        Assert.True(Near(WeaponExchange.AswTorpedoChance(mk46), WeaponExchange.AswTorpedoHit * 0.9 * 0.9), "a Mk 46's chance at a boat");
        Assert.True(decoyed > 0, $"Mk 48s decoyed by the Udaloys' noisemakers in 200 runs: {decoyed}");
    }

    // The A1 video: the E-2C went home after the first half hour. Now an AEW aircraft stays while its side fights: never gone before both
    // F-14As are done (lost or gone home).
    public static void AnAewAircraftStaysWhileItsFightersFight()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        for (int seed = 0; seed < 200; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Aircraft(B, "usn_f-14a", 2, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW").Aircraft(R, "wp_tu-142m", 1, "ASW").Plan;
            ExchangeLog log = AutoResolve.Resolve(plan, catalog, seed, firstBand: 0, bands: WeaponExchange.BandNm.Length).Log;
            int Done(string tag)
            {
                int id = log.UnitOf(tag).Id;
                return log.Events.Where(e => e.Unit == id && (e.Kind == LogEventKind.Left || e.Kind == LogEventKind.Lost)).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min();
            }
            int e2 = Done("blue-usn_e-2c-0"), fighters = Math.Max(Done("blue-usn_f-14a-0"), Done("blue-usn_f-14a-1"));
            Assert.True(e2 >= fighters, $"seed {seed}: the E-2C left in band {e2}, before the F-14As ({fighters})");
            if (seed == 948 % 200)
                Assert.True(e2 != log.Bands.First() || fighters == log.Bands.First(), "the E-2C no longer goes home after the first band");
        }
    }

    // Stand-off: an E-2C with two F-4Es against four MiG-23MLDs is behind its fighters, no MiG fires at it while an armed F-4 is up (before the
    // close band an F-4E still has missiles); over a group it stays beyond the enemy's SAMs (a Sovremenny's SA-N-7): its SAMs, which do
    // fire in that battle, never hit it.
    public static void AStandOffAircraftIsBehindItsFightersAndOutOfTheSams()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        for (int seed = 0; seed < 100; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Aircraft(B, "usaf_f-4e", 2, "AirToAir").Aircraft(B, "usn_e-2c", 1, "AEW").Aircraft(R, "wp_mig-23mld", 4, "AirToAir").Plan;
            ExchangeLog log = AutoResolve.Resolve(plan, catalog, seed, firstBand: 1, bands: 4).Log;
            int e2 = log.UnitOf("blue-usn_e-2c-0").Id;
            var f4 = new[] { log.UnitOf("blue-usaf_f-4e-0").Id, log.UnitOf("blue-usaf_f-4e-1").Id };
            // (Up to the band the F-4Es first fire in: none of them is in its parting band yet, which screens nothing, and
            // the log doesn't tell one.)
            int opened = log.Salvos.Where(x => f4.Contains(x.Shooter) && x.Phase == LogPhase.Air).Select(x => x.Band).DefaultIfEmpty(int.MaxValue).Min();
            foreach (LogSalvo s in log.Salvos.Where(s => s.Phase == LogPhase.Air && s.Aim == e2 && s.Band <= opened))
            {
                bool f4Up = f4.Any(f => !log.Events.Any(e => e.Unit == f && (e.Kind == LogEventKind.Lost || e.Kind == LogEventKind.Left) && e.Band < s.Band));
                Assert.True(!f4Up, $"seed {seed}: a MiG fired at the E-2C in band {s.Band} with an F-4E still up");
            }
        }
        int hit = 0, sams = 0;
        for (int seed = 0; seed < 100; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Ships(B, "usn_dd_spruance").Aircraft(B, "usn_e-2c", 1, "AEW").Ships(R, "wp_em_sovremenny").Plan;
            foreach (BattleUnit u in plan.Units)
                u.Position = u.SideId == B ? Here : GeoPoint.Offset(Here, 90, 40);
            ExchangeLog log = AutoResolve.Resolve(plan, catalog, seed, launch: false).Log;
            int e2 = log.UnitOf("blue-usn_e-2c-0").Id;
            hit += log.Salvos.Where(s => s.Phase == LogPhase.AirDefence).SelectMany(s => s.Results).Count(r => r.Fate == RoundFate.Hit && r.Target == e2);
            int sov = log.UnitOf("red-wp_em_sovremenny-0").Id;
            sams += log.Salvos.Where(s => s.Shooter == sov && (s.Phase == LogPhase.AirDefence || s.Phase == LogPhase.MissileDefence)).Sum(s => s.Rounds);
        }
        Assert.True(sams > 0, "the Sovremenny fires its SAMs in that battle");
        Assert.True(hit == 0, $"the Sovremenny's SAMs hit the standing-off E-2C {hit} times");
    }

    // An escort jammer (EA-6B) stays and jams while its side's aircraft fight: never gone before the F-4Es, and its ALQ-99s cover them
    // (Escorts: CoverJammers, the burn-through).
    public static void AJammerStaysAndJams()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        for (int seed = 0; seed < 100; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Aircraft(B, "usaf_f-4e", 2, "AirToAir").Aircraft(B, "usn_ea-6b", 1, "EW").Aircraft(R, "wp_mig-23mld", 2, "AirToAir").Plan;
            ExchangeLog log = AutoResolve.Resolve(plan, catalog, seed, firstBand: 1, bands: 4).Log;
            int Done(string tag)
            {
                int id = log.UnitOf(tag).Id;
                return log.Events.Where(e => e.Unit == id && (e.Kind == LogEventKind.Left || e.Kind == LogEventKind.Lost)).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min();
            }
            int jammer = Done("blue-usn_ea-6b-0"), fighters = Math.Max(Done("blue-usaf_f-4e-0"), Done("blue-usaf_f-4e-1"));
            Assert.True(jammer >= fighters, $"seed {seed}: the EA-6B left in band {jammer}, before the F-4Es ({fighters})");
        }
        var ea6b = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, SideId = B, Battle = new BattleUnit { Tag = "j", SideId = B, UnitIni = "usn_ea-6b", Kind = BattleUnitKind.Aircraft, LoadoutName = "EW" } };
        var f4 = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, SideId = B, Battle = new BattleUnit { Tag = "f", SideId = B, UnitIni = "usaf_f-4e", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir" } };
        var both = new List<WeaponExchange.Unit> { ea6b, f4 };
        WeaponExchange.Defences(both, catalog, catalog.Weapon);
        WeaponExchange.Escorts(both);
        Assert.True(ea6b.StandsOff && f4.CoverJammers.Count > 0, $"the EA-6B stands off and covers the F-4E: {f4.CoverJammers.Count} jammers");
    }

    // (A SEAD EA-6B (SEADAdvanced: 2 AGM-88A) holds no stand-off while its HARMs are aboard: it flies in to release them
    // as any striker (Unit.HoldsStrike), and fires them at a Kresta group.)
    public static void ASeadJammerFliesInWithItsHarms()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var sead = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, SideId = B, Battle = new BattleUnit { Tag = "s", SideId = B, UnitIni = "usn_ea-6b", Kind = BattleUnitKind.Aircraft, LoadoutName = "SEADAdvanced" } };
        WeaponExchange.Defences(new List<WeaponExchange.Unit> { sead }, catalog, catalog.Weapon);
        sead.HoldsStrike = true;
        Assert.True(!sead.StandsOff, "with its HARMs aboard it doesn't stand off");
        sead.HoldsStrike = false;
        Assert.True(sead.StandsOff, "once they are gone it does");
        int fired = 0;
        for (int seed = 0; seed < 50; seed++)
        {
            BattlePlan plan = new PlanBuilder(catalog).Aircraft(B, "usn_ea-6b", 1, "SEADAdvanced").Aircraft(B, "usn_a-6e", 2, "AntiShipHeavy")
                .Ships(R, "wp_rkr_kresta1", 2).Ships(R, "wp_bpk_kresta2").Plan;
            foreach (BattleUnit u in plan.Units)
                u.Position = u.SideId == B ? Here : GeoPoint.Offset(Here, 90, 60);
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, catalog, seed, launch: false);
            fired += o.Log.Salvos.Where(s => s.Weapon == "usn_agm-88a").Sum(s => s.Rounds);
        }
        Assert.True(fired > 0, $"HARMs fired in 50 runs: {fired}");
    }

    // (The game never spoofs a seeker whose rejection bonus is above 0.999, before its 0.01 floor: a torpedo whose file
    // gives no AntiCountermeasuresBonus (the game's 1) is never decoyed. A wire-guided torpedo running as a battle was left (its shooter
    // unknown) has its wire bonus, as inside the exchange.)
    public static void DecoyRulesFollowTheGame()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        WeaponExchange.Unit perry = Ship("usn_ffg_oliver_hazard_perry");
        WeaponExchange.Defences(new List<WeaponExchange.Unit> { perry }, catalog, catalog.Weapon);
        var immune = new WeaponSpec { Key = "i", Category = AmmoCategory.Torpedo, SpeedPenalty = 1, GuidanceType = 8, AntiChaff = 1 };
        Assert.True(WeaponExchange.TorpedoDecoy(immune, null, perry, false).Chance == 0, "a bonus of 1 is never spoofed (no 0.01 floor)");
        WeaponSpec mk48 = catalog.Weapon("usn_mk48_mod4_adcap");
        Assert.True(Near(WeaponExchange.TorpedoDecoy(mk48, null, perry, false).Chance, WeaponExchange.TorpedoDecoy(mk48, Sub("usn_ssn_los_angeles", B), perry, false).Chance),
                    "an ADCAP in flight is decoyed as one fired on the wire (0.20)");
    }
}
