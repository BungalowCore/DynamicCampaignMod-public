using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Auto-resolve against numbers from the game's own files (0.17): match-ups fought 40 times each (the Backfire raids 200),
// with the outcomes they should give (a raid on a lone Kirov, bombers on a lone frigate, a Backfire raid on a carrier group).
// The ranges are what the ships and aircraft are: a strong raid has a fair chance at a Kirov and pays for it, a lone
// Knox rarely survives four bombers. (0.23, matching played battles) A Backfire raid launches beyond a
// Ticonderoga's reach, so only the carrier's fighters aloft make it costly; it is fought 200 times, against tight bands.
internal static class CalibrationTests
{
    // (0.26, auto-resolve step 1) Hand-written figures, some unlike the game's files (SM-2 at 90 nm for the 1985 Ticonderoga's 40 nm
    // RIM-66C, SS-N-19 Power 150 for 82, Kitty Hawk's 3 CIWS for none, a Sea Sparrow on the Knox): the bands below were tuned on them, so
    // they stay until the benchmark harness, on the game's own data (SnapshotCatalog, UnitSnapshotTests), replaces these tests.
    // (0.26, auto-resolve step 2) Not yet: the harness is a scoreboard until step 8 makes its benchmarks hard tests, and it doesn't cover
    // all of these. S1 and S1b fight the Backfire raids on the real fits (a Spruance pair and a Perry with them, the F-14s as flights), but
    // the raid on a Kirov, bombers on a lone Knox, Coral Sea's multirole Hornets and the minimum-range checks have no benchmark. Retired in
    // step 8, once the benchmarks that guard the same things fail the suite.
    private sealed class GameCatalog : IUnitCatalog
    {
        // (0.23) Kitty Hawk with her 21 F-14As (her [AirGroup]: two squadrons of 11 and 10), a quarter of them aloft.
        public bool Fighters;

        internal static readonly Dictionary<string, WeaponSpec> Weapons = new[]
        {
            new WeaponSpec { Key = "sa-n-6", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 50, MinRangeNm = 2, SpeedKnots = 3500, Power = 30, GunKill = 0.8 },
            new WeaponSpec { Key = "ss-n-19", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 300, MinRangeNm = 30, SpeedKnots = 1500, Power = 150 },
            new WeaponSpec { Key = "ak-130", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Gun, Primary = "ASuW", Asuw = true, Aaw = true, Land = true, RangeNm = 12, Power = 3, GunKill = 0.01 },
            new WeaponSpec { Key = "rim-7", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, Asuw = true, RangeNm = 4.5, MinRangeNm = 1.2, SpeedKnots = 1500, Power = 19, GunKill = 0.65 },
            new WeaponSpec { Key = "sm-2", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, Asuw = true, RangeNm = 90, MinRangeNm = 2.5, SpeedKnots = 2000, Power = 24, GunKill = 0.75 },
            new WeaponSpec { Key = "rgm-84", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 65, MinRangeNm = 3.5, SpeedKnots = 540, Power = 45 },
            new WeaponSpec { Key = "agm-84", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 65, MinRangeNm = 3.5, SpeedKnots = 540, Power = 45 },
            new WeaponSpec { Key = "mk45", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Gun, Primary = "ASuW", Asuw = true, Aaw = true, Land = true, RangeNm = 12, Power = 5, GunKill = 0.015 },
            new WeaponSpec { Key = "mk-82", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Bomb, Primary = "ASuW", Asuw = true, Land = true, RangeNm = 10, MinRangeNm = 0.01, Power = 28 },
            new WeaponSpec { Key = "as-4", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 250, MinRangeNm = 100, SpeedKnots = 2400, Power = 93 },
            new WeaponSpec { Key = "aim-9", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 10, MinRangeNm = 0.1, SpeedKnots = 1500, Power = 5 },
            new WeaponSpec { Key = "sa-n-7", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, Asuw = true, RangeNm = 16, MinRangeNm = 0.5, SpeedKnots = 1600, Power = 25, GunKill = 0.7 },
            new WeaponSpec { Key = "ss-n-22", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 60, MinRangeNm = 3, SpeedKnots = 1500, Power = 90 },
            new WeaponSpec { Key = "set-65", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Torpedo, Primary = "ASW", Asw = true, RangeNm = 8, MinRangeNm = 0.5, SpeedKnots = 40, Power = 50 },
            new WeaponSpec { Key = "aim-54", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 110, MinRangeNm = 2, SpeedKnots = 2250, Power = 23, GunKill = 0.8 },
            new WeaponSpec { Key = "aim-7", Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, RangeNm = 38, MinRangeNm = 0.8, SpeedKnots = 1600, Power = 19, GunKill = 0.75 },
        }.ToDictionary(w => w.Key);

        public WeaponSpec Weapon(string ammo) => Weapons.TryGetValue(ammo, out WeaponSpec w) ? w : new WeaponSpec { Key = ammo };

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = ClassOf(unitIni);
            if (Fighters && unitIni == "usn_cv_kitty_hawk")
                spec.AirGroup.Add(("usn_f-14a", 21));
            return spec;
        }

        private static ShipSpec ClassOf(string unitIni) => unitIni switch
        {
            "wp_rkr_kirov" => new ShipSpec { IniName = unitIni, DisplacementT = 24300, Armor = 1, HandAaw = 9, Ciws = 8, Ecm = true, Ammo = { ["sa-n-6"] = 96, ["ss-n-19"] = 20, ["ak-130"] = 600 } },
            "usn_ff_knox" => new ShipSpec { IniName = unitIni, DisplacementT = 4200, HandAaw = 2, Ciws = 1, Ecm = true, Ammo = { ["rim-7"] = 8, ["rgm-84"] = 8, ["mk45"] = 600 } },
            "usn_cv_kitty_hawk" => new ShipSpec { IniName = unitIni, DisplacementT = 80000, Armor = 2, HandAaw = 2, Ciws = 3, Ecm = true, Ammo = { ["rim-7"] = 48 } },
            "usn_cg_ticonderoga" => new ShipSpec { IniName = unitIni, DisplacementT = 9600, HandAaw = 9, Ciws = 2, Ecm = true, Ammo = { ["sm-2"] = 88, ["rgm-84"] = 8, ["mk45"] = 1200 } },
            // A destroyer with a helicopter aboard (torpedoes only), and a carrier of multirole Hornets.
            "wp_ddg_sovremenny" => new ShipSpec { IniName = unitIni, DisplacementT = 7900, HandAaw = 5, Ciws = 4, Ecm = true, Ammo = { ["sa-n-7"] = 48, ["ss-n-22"] = 8, ["ak-130"] = 1000 },
                                                  AirGroup = { ("wp_ka-25", 1) } },
            "usn_cv_coral_sea" => new ShipSpec { IniName = unitIni, DisplacementT = 64000, Armor = 2, HandAaw = 1, Ciws = 3, Ecm = true, AirGroup = { ("usn_fa-18a", 24) } },
            _ => new ShipSpec { IniName = unitIni },
        };

        public AircraftSpec Aircraft(string unitIni) => unitIni switch
        {
            "usn_a-7e" => Plane(unitIni, "Attack", new LoadoutSpec { Name = "Strike", Weapons = { ["mk-82"] = 12 } }),
            "usn_a-6e" => Plane(unitIni, "Attack", new LoadoutSpec { Name = "AntiShip", Weapons = { ["agm-84"] = 2 } }),
            "usn_s-3a" => Plane(unitIni, "ASW", new LoadoutSpec { Name = "AntiShip", Weapons = { ["agm-84"] = 2 } }),
            // ((0.26, auto-resolve step 5) HeavyBomber, as the game's file has it (the snapshot): a "Bomber" is an attack type, low when it
            // strikes, seen by ships at 12 nm only.)
            "wp_tu-22m2" => Plane(unitIni, "HeavyBomber", new LoadoutSpec { Name = "AntiShip", Weapons = { ["as-4"] = 2 } }),
            // As the game has them: Role=Fighter,Bomber,...
            "usn_fa-18a" => Plane(unitIni, "Fighter,Bomber", new LoadoutSpec { Name = "AirToAir", Weapons = { ["aim-9"] = 4 } },
                                  new LoadoutSpec { Name = "Strike", Weapons = { ["mk-82"] = 4, ["aim-9"] = 2 } }),
            "wp_ka-25" => Plane(unitIni, "ASW", new LoadoutSpec { Name = "ASW", Weapons = { ["set-65"] = 1 } }),
            "wp_su-27" => Plane(unitIni, "Fighter", new LoadoutSpec { Name = "AirToAir", Weapons = { ["aim-9"] = 6 } }),
            "usn_f-14a" => Plane(unitIni, "Fighter", new LoadoutSpec { Name = "AirToAirLongRange", Weapons = { ["aim-54"] = 1, ["aim-7"] = 2, ["aim-9"] = 2 } }),
            _ => Plane(unitIni, "Fighter"),
        };

        private static AircraftSpec Plane(string ini, string roles, params LoadoutSpec[] loadouts)
        {
            var spec = new AircraftSpec { IniName = ini, DisplayName = ini };
            spec.Roles.AddRange(roles.Split(','));
            spec.Loadouts.AddRange(loadouts);
            return spec;
        }

        public string DisplayName(string unitIni) => unitIni;
        public double ShipSpeedKnots(string unitIni) => 30;
        public bool IsSubmarine(string unitIni) => false;
        public string AmmoName(string ammo) => ammo;
        public AmmoCategory AmmoCategory(string ammo) => Weapon(ammo).Category;
    }

    private static BattlePlan Plan(IEnumerable<(string Ini, int Count, string Loadout)> blue, IEnumerable<(string Ini, int Count, string Loadout)> red)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (var (side, units) in new[] { ("blue", blue), ("red", red) })
            foreach (var (ini, count, loadout) in units)
                for (int i = 0; i < count; i++)
                    plan.Units.Add(new BattleUnit
                    {
                        Tag = $"{side}-{ini}-{i}",
                        SideId = side,
                        UnitIni = ini,
                        Kind = loadout != null ? BattleUnitKind.Aircraft : BattleUnitKind.Ship,
                        LoadoutName = loadout,
                        // ((0.26, auto-resolve step 5) Every ship radiating, the player's too: the calibration is of the weapons, its raids
                        // found and tracked as they were before the detection step; EMCON is AutoResolveStep5Tests'.)
                        Silent = false,
                    });
        return plan;
    }

    // (How often each unit of `ini` on `side` is lost, how many aircraft of that side are lost a battle, and how many of
    // those flying `loadout` in all the battles.)
    private static (double Sunk, double AircraftLost, int LostWith) Fight(BattlePlan plan, string sunkIni, string aircraftSide, string loadout = null)
    {
        var catalog = new GameCatalog();
        int sunk = 0, lost = 0, lostWith = 0;
        const int Battles = 40;
        for (int seed = 0; seed < Battles; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            sunk += plan.Units.Count(u => u.UnitIni == sunkIni && outcome.Destroyed.Contains(u.Tag));
            lost += plan.Units.Count(u => u.SideId == aircraftSide && u.Kind == BattleUnitKind.Aircraft && outcome.Destroyed.Contains(u.Tag));
            lostWith += loadout == null ? 0 : plan.Units.Count(u => u.SideId == aircraftSide && u.LoadoutName == loadout && outcome.Destroyed.Contains(u.Tag));
        }
        return ((double)sunk / Battles, (double)lost / Battles, lostWith);
    }

    // A quarter of Kitty Hawk's air group (5 A-7E with Mk-82s, 3 A-6E and 3 S-3A with Harpoons) against a lone Kirov
    // (SA-N-6, AK-130, CIWS): it sinks her in some battles, not all, and loses aircraft doing it. (0.23,
    // matching played battles; checked, bands kept) The A-6Es and S-3As let their Harpoons go from 52 nm (80 % of 65),
    // beyond her 50 nm SA-N-6, so only the A-7Es over her with bombs are lost: 3.6 a battle, sunk 40 % (before, launched
    // from 30 nm, 0.7 of the Harpoon carriers were lost too: 4.3, sunk 38 %).
    // ((0.26, auto-resolve step 3, D4: one SAM budget a band) The SA-N-6's channels that met the A-7Es no longer meet the Harpoons
    // afresh in the same band: sunk 62 % (40 % with the budget counted twice), 3.6 aircraft lost as before; band 20-75 %.)
    public static void RaidOnAKirov()
    {
        BattlePlan plan = Plan(new[] { ("usn_a-7e", 5, "Strike"), ("usn_a-6e", 3, "AntiShip"), ("usn_s-3a", 3, "AntiShip") },
                               new[] { ("wp_rkr_kirov", 1, (string)null) });
        var (sunk, lost, harpoons) = Fight(plan, "wp_rkr_kirov", "blue", "AntiShip");
        // ((0.26, auto-resolve step 6) Widened, until step 8 tunes on the benchmarks: damage by chance sinks her from half her capacity (85 %),
        // and her VMF doctrine's ripples of two spend her SAM budget on fewer raiders (1.3 lost; 75 % and 2.5 before).)
        Assert.True(sunk >= 0.2 && sunk <= 0.95 && lost >= 1 && lost <= 6, $"Kirov sunk in {sunk:P0} of battles (20-95 %), {lost:0.0} aircraft lost a battle (1-6)");
        Assert.True(harpoons == 0, $"{harpoons} A-6Es and S-3As lost over 40 battles: their Harpoons go from beyond the SA-N-6");
    }

    // Four A-7E with Mk-82s against a lone Knox (one Sea Sparrow launcher, a 5-inch gun, one CIWS): she is sunk in most
    // battles; the bombers lose one now and then.
    public static void BombersOnAFrigate()
    {
        BattlePlan plan = Plan(new[] { ("usn_a-7e", 4, "Strike") }, new[] { ("usn_ff_knox", 1, (string)null) });
        var (sunk, lost, _) = Fight(plan, "usn_ff_knox", "blue");
        Assert.True(sunk >= 0.7 && lost >= 0.5 && lost <= 2.5, $"Knox sunk in {sunk:P0} of battles (70 % or more), {lost:0.0} bombers lost a battle (0.5-2.5)");
    }

    // Coral Sea's multirole Hornets (Role=Fighter,Bomber) against a lone Sovremenny with a Ka-25 aboard: the helicopter
    // is no air threat, so the Hornets fly their strike loadout and hurt her in most battles (before 0.17's fix they
    // flew air-to-air against the helicopter deck and did nothing). Against enemy fighters a pure fighter covers,
    // a multirole one still strikes ships. ((0.26, auto-resolve 10d C: bombs only at a ship that can't fight back at
    // all) Their Strike loadout is bombs and the Sovremenny has SAMs, guns and CIWS: they never bomb her now (the loadout choice below is
    // what this test still proves), with or without the Flanker.)
    public static void MultiroleAircraftStrike()
    {
        BattlePlan plan = Plan(new[] { ("usn_cv_coral_sea", 1, (string)null) }, new[] { ("wp_ddg_sovremenny", 1, (string)null) });
        var catalog = new GameCatalog();
        int hurt = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            if (outcome.Destroyed.Contains("red-wp_ddg_sovremenny-0") || outcome.Damage.ContainsKey("red-wp_ddg_sovremenny-0"))
                hurt++;
        }
        Assert.True(hurt == 0, $"the Sovremenny hurt in {hurt} of 40 battles (none: no bombs over a ship that fights back)");

        AircraftSpec hornet = catalog.Aircraft("usn_fa-18a"), tomcat = new AircraftSpec { Roles = { "Fighter" } };
        tomcat.Loadouts.Add(new LoadoutSpec { Name = "AirToAir", Weapons = { ["aim-9"] = 4 } });
        Assert.True(WeaponExchange.AirWingLoadout(hornet, enemyAir: true, enemyShips: true, enemySubs: false).Name == "Strike", "a Hornet strikes ships even with enemy aircraft about");
        Assert.True(WeaponExchange.AirWingLoadout(hornet, enemyAir: true, enemyShips: false, enemySubs: false).Name == "AirToAir", "and covers when there are only aircraft");
        Assert.True(WeaponExchange.AirWingLoadout(tomcat, enemyAir: true, enemyShips: true, enemySubs: false).Name == "AirToAir", "a pure fighter covers");
        Assert.True(WeaponExchange.AirWingLoadout(hornet, false, false, false, enemyLand: true).Name == "Strike"
                    && WeaponExchange.AirWingLoadout(catalog.Aircraft("usn_s-3a"), false, false, false, enemyLand: true) == null,
            "against targets ashore only: bombs, not Harpoons");
        // With enemy fighters about too, a third of the Hornets aloft cover the rest: the Sovremenny is hurt less often.
        plan.Units.Add(new BattleUnit { Tag = "red-flanker", SideId = "red", UnitIni = "wp_su-27", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir" });
        int covered = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            if (outcome.Destroyed.Contains("red-wp_ddg_sovremenny-0") || outcome.Damage.ContainsKey("red-wp_ddg_sovremenny-0"))
                covered++;
        }
        Assert.True(covered == 0, $"with enemy fighters about: hurt in {covered} of 40 (none either)");
    }

    // Eight Tu-22M with two AS-4s each against Kitty Hawk, a Ticonderoga and a Knox, fought `Raids` times (`bands` of
    // them, all by default): how often the carrier is sunk, her damage a battle (sunk counted whole), the Backfires lost a
    // battle and the most lost in one.
    private const int Raids = 200;

    private static (double Sunk, double Damage, double Lost, int MostLost) BackfireRaid(GameCatalog catalog, int bands = AutoResolve.Rounds)
    {
        BattlePlan plan = Plan(new[] { ("usn_cv_kitty_hawk", 1, (string)null), ("usn_cg_ticonderoga", 1, null), ("usn_ff_knox", 1, null) },
                               new[] { ("wp_tu-22m2", 8, "AntiShip") });
        string carrier = plan.Units.Single(u => u.UnitIni == "usn_cv_kitty_hawk").Tag;
        int sunk = 0, lost = 0, most = 0;
        double damage = 0;
        for (int seed = 0; seed < Raids; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed, bands: bands);
            bool gone = outcome.Destroyed.Contains(carrier);
            sunk += gone ? 1 : 0;
            damage += gone ? 1 : outcome.Damage.TryGetValue(carrier, out double d) ? d : 0;
            int downed = plan.Units.Count(u => u.SideId == "red" && outcome.Destroyed.Contains(u.Tag));
            lost += downed;
            most = System.Math.Max(most, downed);
        }
        return ((double)sunk / Raids, damage / Raids, (double)lost / Raids, most);
    }

    // The raid with no fighters aloft (0.23, matching played battles; re-tuned): the Backfires launch from
    // 100 nm (the AS-4's minimum; 80 % of its 250 nm, at most 100), beyond the SM-2's 90, so none is lost (0-1 a battle,
    // the target); the ships' SAMs fire at the 16 missiles, then their CIWS, guns and ECM. Kitty Hawk (three AS-4
    // hits sink her, two leave her at 0.72) is sunk in about 60 % of battles and takes 0.82 of her capacity a battle
    // (over 2,000 battles; 54-66 % and 0.80-0.84 in each 200): bands 50-70 % and 0.75-0.88. Before, launched from 30 nm
    // inside the SM-2s' reach, 3-4 Backfires were lost a battle and she was sunk about one time in five (bands 5-45 % and
    // 2-6 lost, over 40 battles).
    public static void BackfiresOnACarrierGroup()
    {
        var (sunk, damage, lost, most) = BackfireRaid(new GameCatalog());
        Assert.True(most <= 1, $"Backfires lost: {lost:0.00} a battle, {most} at most in one (0-1)");
        // ((0.26, auto-resolve step 8) A missile through every defence hits at MissileHit 0.7: sunk 30 %, damage 0.68 over the 200. The band
        // follows the S1b range, 25-60 % (50-70 before), the damage 0.55-0.85 (0.75-0.88).)
        Assert.True(sunk >= 0.25 && sunk <= 0.6 && damage >= 0.55 && damage <= 0.85,
            $"Kitty Hawk sunk in {sunk:P0} of {Raids} battles (25-60 %), her damage {damage:0.00} a battle (0.55-0.85)");
    }

    // (0.23) The same raid with Kitty Hawk's F-14As aloft (6 of her 21, a Phoenix, two Sparrows and two
    // Sidewinders each): they meet the Backfires before they launch, 3.5 shot down then (3.5-3.7 in each 200; counted in
    // the first band alone, fought the same seed for seed, where no SAM reaches 100 nm: band 3-4.2); the carrier is sunk
    // about one time in four (21-30 % in each 200) and takes 0.55 of her capacity (0.49-0.60): lost 2 or more (the
    // target), sunk 15-40 % (a hard bound, below the 50 % least without them), damage 0.45-0.65. (The merge with the
    // auto-resolve's going home: aircraft leave when their job is done, bombers down or their strike
    // released) Those lost before they launch are all the raid loses: the Backfires that launched go home after the
    // first band, the F-14s with them (no striker left), so the battle ends there, 3.6 lost a battle over 2,000 (it was
    // about 7 before, the F-14s shooting at the raid on its way home in the later bands); carrier sunk and damage the same.
    // ((0.26, auto-resolve step 3, D7: air-to-air missiles only in the bands they reach) In the 100 nm band only the Phoenix reaches (110
    // nm); the Sparrows (38 nm) fired there before. One shot each, not two: 2.1 shot down before they launch over the 200 (3.5 with the
    // Sparrows), band 1.7-2.6, and "lost 2 or more", the target, still holds. More AS-4s come in: the carrier sunk in 36 %
    // (15-40 % kept), her damage 0.68 a battle (0.55 before): band 0.5-0.75.)
    public static void BackfiresOnACarrierGroupWithItsFighters()
    {
        var (sunk, damage, lost, _) = BackfireRaid(new GameCatalog { Fighters = true });
        var (_, _, early, _) = BackfireRaid(new GameCatalog { Fighters = true }, bands: 1);
        Assert.True(lost >= 2 && early >= 1.7 && early <= 2.6,
            $"Backfires lost to the F-14s: {lost:0.00} a battle (2 or more), {early:0.00} before they launch (1.7-2.6)");
        Assert.True(System.Math.Abs(lost - early) < 1e-9, $"none lost once they have launched: {lost:0.00} a battle in all, {early:0.00} in the first band");
        // ((0.26, auto-resolve step 6) Sunk up to 45 % (40 before): damage by chance, until step 8 tunes on the benchmarks.)
        Assert.True(sunk >= 0.15 && sunk <= 0.45 && damage >= 0.5 && damage <= 0.75,
            $"Kitty Hawk sunk in {sunk:P0} of {Raids} battles with her fighters up (15-45 %), her damage {damage:0.00} (0.5-0.75)");
    }

    // (0.23, players: B-52s with CALCMs died at 12 nm) The nearest each weapon can be fired from, as its file gives it
    // ([Guidance] MinLaunchRange): an AS-4 not inside 100 nm, a Harpoon not inside 3.5 (and it reaches 65), the fixture's
    // land-attack Tomahawk not inside 40; a shell has none. Every weapon's minimum is short of its reach.
    public static void WeaponsKnowTheirMinimumRange()
    {
        var game = new GameCatalog();
        var fixture = new FixedCatalog();
        Assert.True(game.Weapon("as-4").MinRangeNm == 100 && game.Weapon("as-4").RangeNm == 250, "AS-4: from 100 to 250 nm");
        Assert.True(game.Weapon("agm-84").MinRangeNm == 3.5 && game.Weapon("agm-84").RangeNm == 65, "AGM-84: from 3.5 to 65 nm");
        Assert.True(fixture.Weapon("tlam").MinRangeNm == 40 && fixture.Weapon("asm").MinRangeNm == 3.5 && fixture.Weapon("ssm").MinRangeNm == 3.5,
            "the fixture's Tomahawk from 40 nm, its Harpoons from 3.5");
        Assert.True(game.Weapon("mk45").MinRangeNm == 0 && fixture.Weapon("shell").MinRangeNm == 0, "a shell has no minimum");
        var all = GameCatalog.Weapons.Values
            .Concat(new[] { "sam", "ssm", "asm", "aam", "aa11", "shell", "tlam", "bomb", "torp", "mk46", "mk46s" }.Select(fixture.Weapon)).ToList();
        WeaponSpec wrong = all.FirstOrDefault(w => w.MinRangeNm < 0 || w.MinRangeNm >= w.RangeNm);
        Assert.True(wrong == null, $"{wrong?.Key}: minimum {wrong?.MinRangeNm} nm, reach {wrong?.RangeNm} nm");
        Assert.True(all.Where(w => w.Missile).All(w => w.MinRangeNm > 0), "every missile has its minimum");
    }
}
