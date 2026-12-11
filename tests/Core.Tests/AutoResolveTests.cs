using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class AutoResolveTests
{
    // A battle east of Taiwan against the East Sea Fleet flotilla (4 ships), with the given task forces of ours.
    private static (CampaignSim Sim, BattlePlan Plan) Battle(params string[] ours)
    {
        CampaignSim sim = TestWorld.NewSim();
        var engagement = new Engagement { Id = 996, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(eastSea);
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        foreach (string name in ours)
        {
            TaskForce taskForce = sim.State.TaskForces.First(t => t.Name == name);
            sim.Orders.Sortie(taskForce);
            taskForce.Position = GeoPoint.Offset(engagement.Point, 120, 40);
            deployment.TaskForces.Add(taskForce);
        }
        return (sim, sim.Battles.Plan(engagement, deployment));
    }

    // Aircraft are rated by their loadout's weapons and their sensors ((0.26, own ratings) the mod's own formula, Data/Ratings: the
    // approved table's F-14A, Tu-22M2 and P-3C; before 0.26 a table by the loadout's role, 6 / 7 / 6).
    public static void AircraftAreRatedByLoadout()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        AircraftSpec f14 = catalog.Aircraft("usn_f-14a"), backfire = catalog.Aircraft("wp_tu-22m2"), p3 = catalog.Aircraft("usn_p-3c");
        Assert.True(AutoResolve.AircraftRating(catalog, f14, "AirToAirIntercept") == (9, 0, 0), "six Phoenix: AAW 9");
        Assert.True(AutoResolve.AircraftRating(catalog, f14, "AirToAirLongRange") == (7, 0, 0), "fewer: 7");
        // ((0.26, auto-resolve step 7b) 8, not 9: the AS-4's penetration (Countermeasures.Penetration) 0.77, its ECCM 0.15 / 0.1, no
        // home-on-jam, no low run: the approved table regenerated.)
        Assert.True(AutoResolve.AircraftRating(catalog, backfire, "AntiShipHeavy") == (0, 8, 0), "three AS-4: ASuW 8");
        Assert.True(AutoResolve.AircraftRating(catalog, p3, "ASW") == (0, 0, 9), "a P-3C hunting: ASW 9");
        var ferry = new AircraftSpec { Roles = { "MPA", "Bomber" }, Loadouts = { new LoadoutSpec { Name = "Ferry" } } };
        Assert.True(AutoResolve.AircraftRating(catalog, ferry, "Ferry") == (0, 0, 0), "a ferry loadout, no weapons: nothing");
    }

    // The same battle settles the same way; another seed can settle it differently.
    public static void ResolutionIsSeeded()
    {
        var (sim, plan) = Battle("CVBG Kitty Hawk", "DESRON 15");
        AutoResolve.Outcome a = AutoResolve.Resolve(plan, new FixedCatalog(), 42), b = AutoResolve.Resolve(plan, new FixedCatalog(), 42);
        Assert.True(a.Destroyed.SetEquals(b.Destroyed) && a.Hours == b.Hours, "same seed, same result");
        Assert.True(a.Hours > 0 && a.Hours <= AutoResolve.Rounds * AutoResolve.RoundHours, $"lasts {a.Hours} h");
        Assert.True(a.Fired.Values.Any(f => f.ContainsKey("ssm")), "ships fire their anti-ship missiles");
        Assert.True(a.Fired.Values.All(f => !f.ContainsKey("tlam")), "not a land-attack missile at ships");
    }

    // More ships, better odds: seven of ours against four lose less value than one against four.
    public static void StrongerForceExpectsSmallerLosses()
    {
        var (_, big) = Battle("CVBG Kitty Hawk", "DESRON 15");
        var (_, small) = Battle("Submarine Flotilla 1");
        AutoResolve.Estimate strong = AutoResolve.EstimateOf(big, new FixedCatalog(), 7), weak = AutoResolve.EstimateOf(small, new FixedCatalog(), 7);
        Assert.True(strong.Sides["blue"].OrderOfBattle.Count > 0 && strong.Sides["blue"].Aaw > weak.Sides["blue"].Aaw, "ratings summed per side");
        Assert.True(strong.Sides["red"].ExpectedLoss > strong.Sides["blue"].ExpectedLoss,
            $"7 against 4: enemy loses {strong.Sides["red"].ExpectedLoss:0}, we lose {strong.Sides["blue"].ExpectedLoss:0}");
        Assert.True(strong.Sides["red"].ExpectedLoss > weak.Sides["red"].ExpectedLoss, "the enemy loses more to the bigger force");
    }

    // Applied as a fought battle: losses leave the campaign, a report marked auto-resolved.
    public static void AutoResolvedBattleIsApplied()
    {
        var (sim, plan) = Battle("CVBG Kitty Hawk", "DESRON 15");
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, new FixedCatalog(), 3);
        sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true);
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.AutoResolved && sim.State.PendingEngagement == null, "reported as auto-resolved");
        int lost = plan.Units.Count(u => outcome.Destroyed.Contains(u.Tag));
        Assert.True(report.Player.Lost.Count + report.Enemy.Lost.Count == lost, "every loss reported");
        Assert.True(plan.Units.Where(u => outcome.Destroyed.Contains(u.Tag) && u.TaskForce != null).All(u => !u.TaskForce.Ships.Contains(u.Hull)), "sunk ships are gone");
    }

    // The fixed catalogue, with patrol aircraft that have a Ferry loadout (no weapons) and an AntiShip one.
    private sealed class PatrolCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            spec.Loadouts.Add(new LoadoutSpec { Name = "Ferry", FuelKg = 20000 });
            spec.Loadouts.Add(new LoadoutSpec { Name = "AntiShip", Weapons = { ["asm"] = 4 }, FuelKg = 20000 });
            spec.Loadouts.Add(new LoadoutSpec { Name = "Strike", Weapons = { ["bomb"] = 8 }, FuelKg = 20000 });
            spec.Loadouts.Add(new LoadoutSpec { Name = "Asw", Weapons = { ["mk46"] = 4 }, FuelKg = 20000 });
            return spec;
        }

        public ShipSpec Ship(string unitIni) => _fixed.Ship(unitIni);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
    }

    // Four P-3Cs against the East Sea Fleet flotilla, flying `loadout`.
    private static BattlePlan PatrolAgainstFlotilla(string loadout)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        var engagement = new Engagement { Id = 995, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(eastSea);
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 40);
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "VP-40"), "usn_p-3c", "AirToAir", 4, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight eagles = sim.State.Flights.Single(f => f.SideId == "blue");
        eagles.Position = GeoPoint.Offset(engagement.Point, 120, 40);
        var deployment = new Deployment();
        deployment.TaskForces.Add(eastSea);
        deployment.Flights.Add(eagles);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        // (0.22 R4: the patrol against the flotilla alone, without the enemy fields' sorties within reach, Battles.EnemySorties.)
        plan.Units.RemoveAll(u => u.FieldSortie);
        // ((0.26, auto-resolve step 6) The flotilla is in the plan twice, as the contact's enemy and through the deployment (its hulls the
        // same), 40 nm apart: with places, the second's SAMs reached the patrol's release point at the first. Once, as the test means it.)
        var hulls = new System.Collections.Generic.HashSet<Hull>();
        plan.Units.RemoveAll(u => u.Hull != null && !hulls.Add(u.Hull));
        foreach (BattleUnit unit in plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft))
            unit.LoadoutName = loadout;
        return plan;
    }

    // Unarmed patrol aircraft sink nothing, and ships' missiles don't reach them; armed ones strike, and are shot at.
    public static void UnarmedAircraftCannotWin()
    {
        var catalog = new PatrolCatalog();
        BattlePlan ferry = PatrolAgainstFlotilla("Ferry");
        Assert.True(ferry.Units.Any(u => u.Kind == BattleUnitKind.Aircraft) && ferry.Units.Any(u => u.SideId == "red"), "both sides in the plan");
        Assert.True(ferry.Units.Where(u => u.Kind == BattleUnitKind.Aircraft).All(u => AutoResolve.RatingOf(catalog, u).Asuw == 0), "a ferry loadout rates nothing");
        for (int seed = 0; seed < 30; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(ferry, catalog, seed);
            Assert.True(outcome.Destroyed.Count == 0, $"seed {seed}: nothing lost ({outcome.Destroyed.Count})");
        }
        // Harpoons launched from 48 nm (0.23: 80 % of their 60 nm; 30 nm before), beyond the flotilla's 25 nm SAMs: ships
        // sunk, no aircraft lost.
        BattlePlan strike = PatrolAgainstFlotilla("AntiShip");
        int sunk = 0, downed = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(strike, catalog, seed);
            sunk += strike.Units.Count(u => u.SideId == "red" && outcome.Destroyed.Contains(u.Tag));
            downed += strike.Units.Count(u => u.SideId == "blue" && outcome.Destroyed.Contains(u.Tag));
        }
        Assert.True(sunk > 0 && downed == 0, $"a stand-off strike sinks ships ({sunk}) out of their SAMs' reach ({downed} aircraft lost) over 30 battles");
        // Bombs: over the ships, into their SAMs and guns.
        BattlePlan bombers = PatrolAgainstFlotilla("Strike");
        sunk = downed = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(bombers, catalog, seed);
            sunk += bombers.Units.Count(u => u.SideId == "red" && outcome.Destroyed.Contains(u.Tag));
            downed += bombers.Units.Count(u => u.SideId == "blue" && outcome.Destroyed.Contains(u.Tag));
        }
        Assert.True(sunk > 0 && downed > 0, $"bombers sink ships ({sunk}) and are shot down ({downed}) over 30 battles");
    }

    // Weapons go only at what they can hit: a flotilla meeting aircraft alone fires SAMs, never its anti-ship missiles or
    // torpedoes; aircraft meeting only ships fire no air-to-air missiles.
    public static void WeaponsOnlyAtWhatTheyCanHit()
    {
        var catalog = new PatrolCatalog();
        BattlePlan plan = PatrolAgainstFlotilla("Strike");
        foreach (BattleUnit ship in plan.Units.Where(u => u.Hull != null))
            ship.Hull.Ammo["torp"] = 6;
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            foreach (BattleUnit ship in plan.Units.Where(u => u.Hull != null && outcome.Fired.ContainsKey(u.Tag)))
                Assert.True(!outcome.Fired[ship.Tag].ContainsKey("torp") && !outcome.Fired[ship.Tag].ContainsKey("ssm"),
                    $"seed {seed}: {ship.Tag} fired {string.Join(", ", outcome.Fired[ship.Tag].Keys)} at aircraft");
            foreach (BattleUnit aircraft in plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && outcome.Fired.ContainsKey(u.Tag)))
                Assert.True(!outcome.Fired[aircraft.Tag].ContainsKey("aam"), $"seed {seed}: air-to-air missiles fired with no enemy aircraft");
        }
    }

    // Each weapon only at what its file says it is for: a land-attack Tomahawk is never fired at ships; an anti-submarine
    // Mk 46 neither, from ships or aircraft; a Mk 48 (ASW first, ASuW second, its reach from its fuel) is, close in; a
    // SAM's anti-ship mode only once the anti-ship missiles are gone, and never below half the ship's SAMs.
    public static void WeaponsAsTheirFilesSay()
    {
        var catalog = new PatrolCatalog();
        var (_, plan) = Battle("DESRON 15");
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue" && u.Hull != null).ToList();
        foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == "red" && u.Hull != null))
            ship.Hull.Ammo.Clear();
        // ((0.26, auto-resolve step 7) The enemy's groups a base's defenders, sortied from its port (they fight on): unarmed, they would
        // break off after the first band, having nothing to hurt ours with, before ours are close enough for their torpedoes.)
        plan.Engagement.Landing = new Landing { Approach = true, AttackerSideId = "blue" };
        foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == "red" && u.TaskForce == null && u.GroupId == 0))
            ship.GroupId = 77;
        plan.Engagement.Landing.Sortied.AddRange(plan.Units.Where(u => u.SideId == "red").Select(u => u.TaskForce?.Id ?? u.GroupId).Distinct());
        Dictionary<string, int> Fired(string ammo, int load, params (string Ammo, int Count)[] also)
        {
            var fired = new Dictionary<string, int>();
            for (int seed = 0; seed < 20; seed++)
            {
                foreach (BattleUnit ship in ours)
                {
                    ship.Hull.Ammo.Clear();
                    ship.Hull.Ammo[ammo] = load;
                    foreach (var (other, count) in also)
                        ship.Hull.Ammo[other] = count;
                }
                // ((0.26, auto-resolve step 7) Ours fighting to the end too: armed with one kind of weapon, they may count as outmatched.)
                AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed, fightToEnd: true);
                foreach (BattleUnit ship in ours)
                    if (outcome.Fired.TryGetValue(ship.Tag, out Dictionary<string, int> f))
                        foreach (var shot in f)
                            fired[$"{ship.Tag}/{seed}/{shot.Key}"] = shot.Value;
            }
            return fired;
        }
        Assert.True(!Fired("tlam", 8).Keys.Any(k => k.EndsWith("/tlam")), "no Tomahawk (land attack) fired at ships");
        Assert.True(!Fired("mk46", 6).Keys.Any(k => k.EndsWith("/mk46")), "no Mk 46 (anti-submarine) fired at ships");
        Assert.True(Fired("torp", 6).Keys.Any(k => k.EndsWith("/torp")), "Mk 48s fired at ships close in");
        // A ship's Mk 46 Mod 5 (ASW first, ASuW second): at ships only with no submarine about.
        Assert.True(Fired("mk46s", 6).Keys.Any(k => k.EndsWith("/mk46s")), "Mod 5s fired at ships when no submarine is about");
        var kilo = new BattleUnit { Tag = "red-kilo", SideId = "red", UnitIni = "wp_ss_kilo", Kind = BattleUnitKind.Submarine };
        plan.Units.Add(kilo);
        Dictionary<string, int> withSub = Fired("mk46s", 6);
        plan.Units.Remove(kilo);
        Assert.True(!withSub.Keys.Any(k => k.EndsWith("/mk46s")) || withSub.Where(k => k.Key.EndsWith("/mk46s")).All(k => k.Value <= 2 * WeaponExchange.AswShots),
            "with a submarine about, Mod 5s are kept for it (no more than its ASW shots in the two close bands)");
        Dictionary<string, int> mixed = Fired("sam", 40, ("ssm", 1));
        List<KeyValuePair<string, int>> sams = mixed.Where(k => k.Key.EndsWith("/sam")).ToList();
        Assert.True(sams.All(k => k.Value <= 20), $"SAMs at ships never below half: {string.Join(", ", sams.Select(k => k.Value))}");
        Assert.True(sams.All(k => mixed.TryGetValue(k.Key.Replace("/sam", "/ssm"), out int ssm) && ssm == 1), "SAMs at ships only once the Harpoons are gone");
        Assert.True(sams.Count > 0, "with the Harpoons gone, SAMs are fired at ships close in");
        // Anti-submarine aircraft don't strike ships.
        BattlePlan asw = PatrolAgainstFlotilla("Asw");
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(asw, catalog, seed);
            Assert.True(!asw.Units.Any(u => u.SideId == "red" && outcome.Destroyed.Contains(u.Tag)) && !outcome.Fired.Values.Any(f => f.ContainsKey("mk46")),
                $"seed {seed}: ASW aircraft struck ships");
        }
    }

    // A convoy can't fight bombers off: four bombers over an unescorted convoy sink merchants and lose nothing.
    public static void BombersBeatAConvoy()
    {
        var catalog = new PatrolCatalog();
        BattlePlan plan = PatrolAgainstFlotilla("Strike");
        foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == "red"))
        {
            ship.UnitIni = "civ_ms_bulk";
            ship.Hull.Ammo.Clear();
        }
        int sunk = 0, downed = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            sunk += plan.Units.Count(u => u.SideId == "red" && outcome.Destroyed.Contains(u.Tag));
            downed += plan.Units.Count(u => u.SideId == "blue" && outcome.Destroyed.Contains(u.Tag));
        }
        Assert.True(sunk >= 20 && downed == 0, $"merchants sunk ({sunk} over 20 battles), no bomber lost ({downed})");
    }

    // Missile defence: the same salvo does less to a ship with SAMs, CIWS and ECM than to one without.
    public static void DefencesStopMissiles()
    {
        var catalog = new PatrolCatalog();
        BattlePlan plan = PatrolAgainstFlotilla("AntiShip");
        double Hurt(bool defended)
        {
            double hurt = 0;
            foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == "red"))
                ship.Hull.Ammo["sam"] = defended ? 40 : 0;
            for (int seed = 0; seed < 40; seed++)
            {
                AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
                hurt += plan.Units.Where(u => u.SideId == "red").Sum(u => outcome.Destroyed.Contains(u.Tag) ? 1 : outcome.Damage.TryGetValue(u.Tag, out double d) ? d : 0);
            }
            return hurt;
        }
        double open = Hurt(false), guarded = Hurt(true);
        Assert.True(guarded < open, $"SAMs stop missiles: {guarded:0.0} ships' worth hurt with them, {open:0.0} without");
    }

    // (0.23, matching played battles) Where a raider lets its missiles go: 80 % of their range, at most the
    // first band's 100 nm, never nearer than their minimum. An AS-4 (250 nm, not inside 100) and an AS-6 (160, 100) from
    // 100 nm, a 110 nm missile not inside 100 from 100 (not 88), a Harpoon (65) from 52, the fixture's (60) from 48; over the
    // target (0) with a 3 nm missile, bombs or a torpedo. Before, 30 nm at most. The same in a battle left nearer: four
    // Backfires with the fixture's Harpoons, fought from 12 nm, still let go from 48, beyond a Knox's 25 nm SAMs (none lost).
    public static void StandOffMissilesLetGoFromTheirRange()
    {
        WeaponSpec Missile(double rangeNm, double minNm) => new WeaponSpec { Category = AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = rangeNm, MinRangeNm = minNm };
        bool Is(double nm, double expected) => System.Math.Abs(nm - expected) < 1e-9;
        var catalog = new FixedCatalog();
        Assert.True(Is(WeaponExchange.ReleaseNm(Missile(250, 100)), 100) && Is(WeaponExchange.ReleaseNm(Missile(160, 100)), 100)
                    && Is(WeaponExchange.ReleaseNm(Missile(110, 100)), 100), "an AS-4 and an AS-6 from 100 nm, never inside their minimum");
        Assert.True(Is(WeaponExchange.ReleaseNm(Missile(65, 3.5)), 52) && Is(WeaponExchange.ReleaseNm(catalog.Weapon("asm")), 48),
            "Harpoons from 52 and 48 nm");
        Assert.True(new[] { Missile(3, 0.5), catalog.Weapon("bomb"), catalog.Weapon("torp") }.All(w => WeaponExchange.ReleaseNm(w) == 0),
            "over the target with a 3 nm missile, bombs or a torpedo");

        var raid = new BattlePlan { Engagement = new Engagement { Id = 993, PlayerSideId = "blue", EnemySideId = "red" } };
        raid.Units.Add(new BattleUnit { Tag = "ff", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship });
        for (int i = 0; i < 4; i++)
            raid.Units.Add(new BattleUnit { Tag = $"raid-{i}", SideId = "red", UnitIni = "wp_tu-22m2", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip" });
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome near = AutoResolve.Resolve(raid, catalog, seed, firstBand: 2, bands: 1);
            int launched = raid.Units.Count(r => r.SideId == "red" && !near.Destroyed.Contains(r.Tag) && near.Fired.TryGetValue(r.Tag, out var f) && f.TryGetValue("asm", out int n) && n == 2);
            Assert.True(launched == 4, $"seed {seed}, fought from 12 nm: {launched} of 4 raiders launched both Harpoons from 48 nm");
        }
    }

    // (0.23) Two Backfires with AS-4s (launched from 100 nm) against two cruisers with 90 nm SAMs (an SM-2 class,
    // a Ticonderoga's 5 channels): no SAM reaches where they let go, so no raider is lost and every one launches; the SAMs
    // fire at the missiles instead, and stop some (the cruisers hurt less than with no SAMs aboard). Before, released at
    // 30 nm, the SAMs shot raiders down. A raid whose missiles go from inside their reach (the fixture's Harpoons, from
    // 48 nm) is still shot at.
    public static void StandOffRaidersOutrangeTheSams()
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 994, PlayerSideId = "blue", EnemySideId = "red" } };
        for (int i = 0; i < 2; i++)
        {
            plan.Units.Add(new BattleUnit { Tag = $"cg-{i}", SideId = "blue", UnitIni = "usn_cg_ticonderoga", Kind = BattleUnitKind.Ship });
            plan.Units.Add(new BattleUnit { Tag = $"raid-{i}", SideId = "red", UnitIni = "wp_tu-22m2", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip" });
        }
        List<BattleUnit> raiders = plan.Units.Where(u => u.SideId == "red").ToList(), cruisers = plan.Units.Where(u => u.SideId == "blue").ToList();
        double hurt = 0, unguarded = 0;
        int samsFired = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, new StandOffCatalog(), seed);
            int launched = raiders.Count(r => !outcome.Destroyed.Contains(r.Tag) && outcome.Fired.TryGetValue(r.Tag, out var f) && f.TryGetValue("as-4", out int n) && n == 2);
            Assert.True(launched == raiders.Count, $"seed {seed}: {raiders.Count(r => outcome.Destroyed.Contains(r.Tag))} raiders lost, {launched} launched both AS-4s");
            samsFired += cruisers.Sum(c => outcome.Fired.TryGetValue(c.Tag, out var f) && f.TryGetValue("sm-2", out int n) ? n : 0);
            hurt += cruisers.Sum(c => outcome.Destroyed.Contains(c.Tag) ? 1 : outcome.Damage.TryGetValue(c.Tag, out double d) ? d : 0);
            AutoResolve.Outcome open = AutoResolve.Resolve(plan, new StandOffCatalog { Sams = false }, seed);
            unguarded += cruisers.Sum(c => open.Destroyed.Contains(c.Tag) ? 1 : open.Damage.TryGetValue(c.Tag, out double d) ? d : 0);
        }
        Assert.True(samsFired > 0 && hurt < unguarded, $"SAMs fired at the missiles ({samsFired} over 40 battles): {hurt:0.0} cruisers' worth hurt, {unguarded:0.0} with none aboard");
        int harpoonRaidersLost = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, new StandOffCatalog { Missile = "asm" }, seed);
            harpoonRaidersLost += raiders.Count(r => outcome.Destroyed.Contains(r.Tag));
        }
        Assert.True(harpoonRaidersLost > 0, "Harpoon raiders, letting go from 48 nm, are shot at by 90 nm SAMs");
    }

    // (0.23, matching played battles) A raid joining a contact on the
    // coast (55 nm), not one of its groups, with only stand-off missiles strikes from the first band when it starts within where it
    // lets them go and 10 nm, as a played battle starts it (Battles.StandOffStart) and it launches at once: two Backfires with AS-4s
    // (from 100 nm) 110 nm from two Ticonderogas launch both in a battle of the first band alone. 125 nm off, or 110 nm off with
    // bombs (dropped over the target), they come a band late, out of that battle; so do those that launched their AS-4s already in
    // a battle fought in part.
    public static void AJoiningStandOffRaidStrikesInTheFirstBand()
    {
        var point = new GeoPoint(27.5, 125.0);
        BattlePlan Raid(double nm)
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = 995, Point = point, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.Coastal } };
            for (int i = 0; i < 2; i++)
            {
                // ((0.26, auto-resolve step 5) Radiating: the Backfires, whose own radar sees 50 nm, find them by ESM; in EMCON the raid would
                // have no target at 100 nm, AutoResolveStep5Tests.)
                plan.Units.Add(new BattleUnit { Tag = $"cg-{i}", SideId = "blue", UnitIni = "usn_cg_ticonderoga", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(point, 90, i), Silent = false });
                plan.Units.Add(new BattleUnit { Tag = $"raid-{i}", SideId = "red", UnitIni = "wp_tu-22m2", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip",
                                                Position = GeoPoint.Offset(point, 0, nm) });
            }
            return plan;
        }
        int Launched(BattlePlan plan, string missile, StandOffCatalog catalog) => Enumerable.Range(0, 10).Sum(seed =>
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed, bands: 1);
            return plan.Units.Count(u => u.SideId == "red" && outcome.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue(missile, out int n) && n == 2);
        });
        int launched = Launched(Raid(110), "as-4", new StandOffCatalog());
        Assert.True(launched == 20, $"110 nm off: every Backfire launched both AS-4s in the first band ({launched} of 20)");
        Assert.True(Launched(Raid(125), "as-4", new StandOffCatalog()) == 0, "125 nm off: a band late");
        Assert.True(Launched(Raid(110), "bomb", new StandOffCatalog { Missile = "bomb" }) == 0, "with bombs: a band late");
        var spent = new Dictionary<string, Dictionary<string, int>> { ["raid-0"] = new Dictionary<string, int> { ["as-4"] = 2 }, ["raid-1"] = new Dictionary<string, int> { ["as-4"] = 2 } };
        BattlePlan left = Raid(110);
        List<AutoResolve.Outcome> outcomes = Enumerable.Range(0, 10).Select(seed => AutoResolve.Resolve(left, new StandOffCatalog(), seed, spent, bands: 1)).ToList();
        Assert.True(outcomes.All(o => !o.Fired.Keys.Any(k => k.StartsWith("raid-")) && !o.Destroyed.Any(k => k.StartsWith("raid-"))), "launched already: a band late, out of it");
    }

    // The fixed catalogue with the Backfires' AntiShip loadout carrying two of `Missile` (an AS-4 by default: 250 nm, not
    // inside 100, 2,400 knots, as the game's file), and the Ticonderogas an SM-2 class SAM (90 nm, KillProbability 0.75; none
    // with `Sams` off) and their AAW_Capability 9.
    private sealed class StandOffCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        public string Missile = "as-4";
        public bool Sams = true;

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            LoadoutSpec antiShip = spec.Loadouts.FirstOrDefault(l => l.Name == "AntiShip");
            if (unitIni == "wp_tu-22m2" && antiShip != null)
            {
                antiShip.Weapons.Clear();
                antiShip.Weapons[Missile] = 2;
            }
            return spec;
        }

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni == "usn_cg_ticonderoga")
            {
                spec.Ammo.Remove("sam");
                if (Sams)
                    spec.Ammo["sm-2"] = 80;
                spec.HandAaw = 9;
            }
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => ammo switch
        {
            "as-4" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 250, MinRangeNm = 100, SpeedKnots = 2400, Power = 93, AirLaunched = true },
            "sm-2" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "AAW", Aaw = true, Asuw = true, RangeNm = 90, MinRangeNm = 2.5, SpeedKnots = 2000, Power = 24, GunKill = 0.75 },
            _ => _fixed.Weapon(ammo),
        };

        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // A carrier's aircraft aloft fight: alone against a raid, a carrier with an air group downs raiders; without it, far fewer.
    // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only, after the raid has struck.)
    public static void CarrierAirWingsFight()
    {
        var catalog = new LongAamCatalog(new WingCatalog());
        var (sim, plan) = Battle("CVBG Kitty Hawk");
        foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == "red").ToList())
            plan.Units.Remove(ship);
        // (0.23: at the contact, 40 nm from the carrier; left at 0 N 0 E, neither they nor its wing would ever get there: WeaponExchange.Arrival.)
        for (int i = 0; i < 6; i++)
            plan.Units.Add(new BattleUnit { Tag = $"raid-{i}", SideId = "red", UnitIni = "wp_tu-22m2", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip",
                                            Position = plan.Engagement.Point });
        int Downed(IUnitCatalog c)
        {
            int n = 0;
            for (int seed = 0; seed < 30; seed++)
                n += AutoResolve.Resolve(plan, c, seed).Destroyed.Count(t => t.StartsWith("raid-"));
            return n;
        }
        int withWing = Downed(catalog), without = Downed(new LongAamCatalog(new PatrolCatalog()));
        Assert.True(withWing > without, $"raiders downed over 30 battles: {withWing} with the air wing, {without} without");
        // Air combat comes before the strike: raiders shot down fire nothing, so the fleet is hurt less.
        double Hurt(IUnitCatalog c)
        {
            double hurt = 0;
            for (int seed = 0; seed < 30; seed++)
            {
                AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, c, seed);
                hurt += plan.Units.Where(u => u.SideId == "blue").Sum(u => outcome.Destroyed.Contains(u.Tag) ? 1 : outcome.Damage.TryGetValue(u.Tag, out double d) ? d : 0);
            }
            return hurt;
        }
        double covered = Hurt(catalog), open = Hurt(new LongAamCatalog(new PatrolCatalog()));
        Assert.True(covered < open, $"the air wing covers the fleet: {covered:0.00} ships' worth hurt with it, {open:0.00} without");
        BattleUnit carrier = plan.Units.First(u => u.UnitIni == "usn_cv_kitty_hawk");
        Assert.True(AutoResolve.RatingOf(catalog, carrier).Aaw > AutoResolve.RatingOf(new PatrolCatalog(), carrier).Aaw, "and the carrier's rating shows it");
    }

    // A carrier's aircraft shot down by enemy fighters are listed (0.22: AutoResolve.Outcome.AirWingLost, by the carrier's
    // tag and type), taken off its wing and scored (Scoring.CountAirWingLosses, on since the carriers keep their wings:
    // CarrierWingTests).
    public static void CarrierAircraftLostAreListed()
    {
        var catalog = new WingCatalog();
        var (sim, plan) = Battle("CVBG Kitty Hawk");
        foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == "red").ToList())
            plan.Units.Remove(ship);
        for (int i = 0; i < 8; i++)
            plan.Units.Add(new BattleUnit { Tag = $"fighter-{i}", SideId = "red", UnitIni = "wp_mig-23mld", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir",
                                            Position = plan.Engagement.Point });
        BattleUnit carrier = plan.Units.First(u => u.UnitIni == "usn_cv_kitty_hawk");
        var lost = Enumerable.Range(0, 30).SelectMany(seed => AutoResolve.Resolve(plan, catalog, seed).AirWingLost).ToList();
        Assert.True(lost.Count > 0 && lost.All(l => l.SideId == "blue" && l.CarrierTag == carrier.Tag && l.UnitIni == "usn_f-14a"),
            $"{lost.Count} F-14s lost over 30 battles, by their carrier");
        Assert.True(Scoring.CountAirWingLosses, "scored, now that the carriers keep their losses");
    }

    // (0.23) A battle of aircraft made by hand round P (27.5 N 125 E; open sea, contact at 100 nm), each line `nm` north of P,
    // tagged "<side>-<ini>-<nm>-<i>".
    private static BattlePlan Air(params (string Side, string Ini, int Count, string Loadout, double Nm)[] lines)
    {
        var point = new GeoPoint(27.5, 125.0);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 993, Point = point, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (var (side, ini, count, loadout, nm) in lines)
            for (int i = 0; i < count; i++)
                plan.Units.Add(new BattleUnit { Tag = $"{side}-{ini}-{nm:0}-{i}", SideId = side, UnitIni = ini, Kind = BattleUnitKind.Aircraft, LoadoutName = loadout,
                                                Position = GeoPoint.Offset(point, 0, nm) });
        return plan;
    }

    // Whether any of `units` fired or was lost.
    private static bool Fought(AutoResolve.Outcome outcome, IEnumerable<BattleUnit> units) =>
        units.Any(u => outcome.Fired.ContainsKey(u.Tag) || outcome.Destroyed.Contains(u.Tag));

    // The most air-to-air missiles one of `units` fired (one shot down counts none).
    private static int MostAam(AutoResolve.Outcome outcome, IEnumerable<BattleUnit> units) =>
        units.Max(u => outcome.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("aam", out int n) ? n : 0);

    // (0.23, players: an intercept auto-resolved against every enemy fighter within 300 nm at once; late arrivals by flying
    // time) Four fighters of ours meet four Tu-16s 30 nm off, and four MiG-23s farther off
    // (540 kn here, 270 nm a band). Ours, near the bombers, fire their AamShots at them in the first band; a battle of that band
    // alone leaves out MiGs 300 nm off, which can't arrive in it. Against those MiGs alone (a fighter sweep: ours wait for them,
    // Leave), MiGs 300 nm off come in the second band, 700 nm off in the fourth: in a battle of two bands, or of all four, they
    // fight its last band only, none firing more than one band's AamShots (at the contact, they fire more). A group that made the
    // contact is in it at once, however far; so is a stand-in for one not identified (AutoResolve.Assumed), which has only its
    // group's id.
    public static void FarAircraftJoinLate()
    {
        // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only.)
        var catalog = new LongAamCatalog(new FixedCatalog());
        BattlePlan Plan(double nm) => Air(("blue", "usaf_f-15c", 4, "AirToAir", 0), ("red", "wp_tu-16k", 4, "AntiShip", 30), ("red", "wp_mig-23mld", 4, "AirToAir", nm));
        BattlePlan Sweep(double nm) => Air(("blue", "usaf_f-15c", 4, "AirToAir", 0), ("red", "wp_mig-23mld", 4, "AirToAir", nm));
        List<BattleUnit> Migs(BattlePlan p) => p.Units.Where(u => u.UnitIni == "wp_mig-23mld").ToList();
        BattlePlan plan = Plan(300);
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList(), migs = Migs(plan);
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome first = AutoResolve.Resolve(plan, catalog, seed, bands: 1);
            Assert.True(!Fought(first, migs), $"seed {seed}: the MiGs 300 nm off fought in a battle of the first band alone");
            // ((0.26, auto-resolve step 6) A pair each, one bomber each: the four fighters share the four bombers.)
            Assert.True(ours.All(u => first.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("aam", out int n) && n == WeaponExchange.AamPair),
                $"seed {seed}: ours, near the bombers, fired their {WeaponExchange.AamPair} missiles in the first band");
        }
        // ((0.26, auto-resolve step 6) Five bands now: MiGs 700 nm off, in from the fourth, are in the last of four. "No more than a band's
        // worth" is told by the log: every salvo of theirs in the last band.)
        foreach (var (nm, bands) in new[] { (300.0, 2), (700.0, 4) })
        {
            BattlePlan far = Sweep(nm), near = Sweep(0);
            List<AutoResolve.Outcome> runs = Enumerable.Range(0, 20).Select(seed => AutoResolve.Resolve(far, catalog, seed, bands: bands)).ToList();
            bool LastOnly(AutoResolve.Outcome o) => o.Log.Salvos.Where(s => s.Shooter >= 0 && o.Log.Units[s.Shooter].UnitIni == "wp_mig-23mld" && s.Phase == LogPhase.Air)
                .All(s => s.Band == o.Log.Bands.Last());
            List<int> most = runs.Select(o => MostAam(o, Migs(far))).ToList();
            Assert.True(runs.All(LastOnly) && most.Any(n => n > 0),
                $"MiGs {nm} nm off, {bands} bands: they fight the last band only (most fired: {string.Join(", ", most)})");
            Assert.True(Enumerable.Range(0, 20).Any(seed => MostAam(AutoResolve.Resolve(near, catalog, seed, bands: bands), Migs(near)) > WeaponExchange.AamPair),
                $"{bands} bands: (at the contact, the MiGs fire more)");
        }

        var flight = new Flight { Id = 9930, Name = "MiGs", SideId = "red", UnitIni = "wp_mig-23mld", LoadoutName = "AirToAir" };
        foreach (BattleUnit mig in migs)
            mig.Flight = flight;
        plan.Engagement.Contacts.Add(flight);
        Assert.True(Enumerable.Range(0, 20).All(seed => Fought(AutoResolve.Resolve(plan, catalog, seed, bands: 1), migs)), "in the contact, they fight from the first band");
        foreach (BattleUnit mig in migs)
        {
            mig.Flight = null;
            mig.GroupId = flight.Id;
        }
        Assert.True(Enumerable.Range(0, 20).All(seed => Fought(AutoResolve.Resolve(plan, catalog, seed, bands: 1), migs)), "stand-ins, by their group's id: the same");
    }

    // A raid that comes in late strikes in the band it arrives in: four Tu-16s 300 nm from a frigate of ours (a band late), nothing
    // of ours in the air, the frigate's SAMs short of where the raid lets go. In every battle each fires its two missiles; the
    // frigate is hit.
    public static void ALateRaidStrikesAsItArrives()
    {
        var catalog = new FixedCatalog();
        BattlePlan plan = Air(("red", "wp_tu-16k", 4, "AntiShip", 300));
        plan.Units.Add(new BattleUnit { Tag = "frigate", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, Position = plan.Engagement.Point });
        List<BattleUnit> raid = plan.Units.Where(u => u.SideId == "red").ToList();
        List<AutoResolve.Outcome> outcomes = Enumerable.Range(0, 20).Select(seed => AutoResolve.Resolve(plan, catalog, seed)).ToList();
        Assert.True(outcomes.All(o => raid.All(u => o.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("asm", out int n) && n == 2)), "each strikes as it arrives");
        Assert.True(outcomes.Any(o => o.Destroyed.Contains("frigate") || o.Damage.ContainsKey("frigate")), "the frigate hit");
    }

    // A carrier's wing is armed against the enemy aircraft that can get there before the end: Kitty Hawk's A-7Es (multirole here,
    // so that one in three aloft flies cover when enemy aircraft are about) strike a frigate 30 nm off. With MiG-23s 300 nm off,
    // which come in, one of the three covers and two strike (4 Harpoons); with them 1,100 nm off, out of the battle, all three
    // strike (6). ((0.26, auto-resolve step 6, the doctrines' CapReserve: the generic navy's 2 fighters kept for the deck's CAP) With the MiGs
    // coming, two of the three cover and one strikes: 2 Harpoons.)
    // ((0.26, auto-resolve 10d C: her first wave by her doctrine, WeaponExchange.FirstWave) Half her 10 A-7Es strike either way (the
    // generic navy's StrikeWaveShare: 10 Harpoons); with the MiGs coming her F-14As fly, the CAP's 2 and 3 escorts (EscortRatio 0.5 of 5
    // strikers), none with them out of the battle.)
    public static void ACarriersWingIsArmedForWhatComes()
    {
        var catalog = new MultiroleWingCatalog();
        foreach (var (nm, harpoons, tomcats) in new[] { (300.0, 10, 5), (1100.0, 10, 0) })
        {
            BattlePlan plan = Air(("red", "wp_mig-23mld", 4, "AirToAir", nm));
            plan.Units.Add(new BattleUnit { Tag = "blue-carrier", SideId = "blue", UnitIni = "usn_cv_kitty_hawk", Kind = BattleUnitKind.Ship, Position = plan.Engagement.Point });
            plan.Units.Add(new BattleUnit { Tag = "red-frigate", SideId = "red", UnitIni = "wp_ff_krivak", Kind = BattleUnitKind.Ship,
                                            Position = GeoPoint.Offset(plan.Engagement.Point, 180, 30) });
            for (int seed = 0; seed < 10; seed++)
            {
                AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
                int drawn = outcome.WingUsed.TryGetValue("blue-carrier", out WingDraw used) && used.Stores.TryGetValue("Harpoon", out int n) ? n : 0;
                // ((C: air pursuit) A wave armed again after (the frigate broken off and pursued, Rearm) draws more: the launch's
                // arming is the first.)
                bool rearmed = outcome.Log.Events.Any(e => e.Kind == LogEventKind.Returned);
                Assert.True(rearmed ? drawn >= harpoons : drawn == harpoons, $"MiGs {nm} nm off, seed {seed}: {drawn} Harpoons fired, not {harpoons}");
                int flown = outcome.Log.Units.Count(u => u.Virtual && u.UnitIni == "usn_f-14a");
                Assert.True(tomcats > 0 ? flown >= tomcats : flown == 0, $"MiGs {nm} nm off, seed {seed}: {flown} F-14As up, not {tomcats}");
            }
        }
    }

    // The carrier wing catalogue (CarrierWingTests) with its A-7Es multirole (Attack and Fighter: AntiShip, AirToAir cover).
    private sealed class MultiroleWingCatalog : IUnitCatalog
    {
        private readonly CarrierWingTests.WingCatalog _wing = new CarrierWingTests.WingCatalog();

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _wing.Aircraft(unitIni);
            if (unitIni == "usn_a-7e")
                spec.Roles.Add("Fighter");
            return spec;
        }

        public ShipSpec Ship(string unitIni) => _wing.Ship(unitIni);
        public string DisplayName(string unitIni) => _wing.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _wing.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _wing.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _wing.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _wing.AmmoCategory(ammo);
        public WeaponSpec Weapon(string ammo) => _wing.Weapon(ammo);
    }

    // MiG-23s 1,100 nm off can't get there in the battle's two hours: in no battle do they fire or are they lost.
    public static void AircraftThatCantArriveAreUnharmed()
    {
        var catalog = new FixedCatalog();
        BattlePlan plan = Air(("blue", "usaf_f-15c", 4, "AirToAir", 0), ("red", "wp_tu-16k", 2, "AntiShip", 30), ("red", "wp_mig-23mld", 4, "AirToAir", 1100));
        List<BattleUnit> migs = plan.Units.Where(u => u.UnitIni == "wp_mig-23mld").ToList();
        for (int seed = 0; seed < 20; seed++)
            Assert.True(!Fought(AutoResolve.Resolve(plan, catalog, seed), migs), $"seed {seed}: MiGs 1,100 nm off fought");
    }

    // A carrier's aircraft aloft start at their carrier: four MiG-23s meet two F-15Cs of ours 10 nm off, Kitty Hawk 300 nm away. Its
    // F-14s can't arrive in a battle of the first band alone (none lost in it, while the MiGs fight the F-15s), and come into a
    // longer one; with her 40 nm off, they are in the first band.
    public static void ACarriersWingComesFromItsCarrier()
    {
        // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only.)
        var catalog = new LongAamCatalog(new WingCatalog());
        foreach (double nm in new[] { 300.0, 40.0 })
        {
            BattlePlan plan = Air(("red", "wp_mig-23mld", 4, "AirToAir", 0), ("blue", "usaf_f-15c", 2, "AirToAir", 10));
            plan.Units.Add(new BattleUnit { Tag = "blue-carrier", SideId = "blue", UnitIni = "usn_cv_kitty_hawk", Kind = BattleUnitKind.Ship,
                                            Position = GeoPoint.Offset(plan.Engagement.Point, 180, nm) });
            List<BattleUnit> migs = plan.Units.Where(u => u.SideId == "red").ToList();
            List<AutoResolve.Outcome> first = Enumerable.Range(0, 20).Select(seed => AutoResolve.Resolve(plan, catalog, seed, bands: 1)).ToList();
            Assert.True(first.All(o => Fought(o, migs)), $"{nm} nm: (the MiGs fight the F-15s from the first band)");
            if (nm > 100)
            {
                Assert.True(first.All(o => o.AirWingLost.Count == 0), "300 nm off: its F-14s not in the first band");
                Assert.True(Enumerable.Range(0, 20).Any(seed => AutoResolve.Resolve(plan, catalog, seed).AirWingLost.Count > 0), "they come in later");
            }
            else
                Assert.True(first.Any(o => o.AirWingLost.Count > 0), "40 nm off: its F-14s fight from the first band");
        }
    }

    // Your own field's sorties come in late too: two F-15Cs off Kadena, which Battles.Plan puts
    // over their field 160 nm from a raid on a carrier of ours at the contact, come in the second band, once the raid has struck
    // and (Leave) gone home: a battle of the first band alone leaves them out, and they never meet that raid. A second raid, 300 nm
    // off the other way, comes in the second band too: each fires one band's AamShots at it, not two.
    public static void OurFieldSortiesComeLateToo()
    {
        CampaignSim sim = TestWorld.NewSim();
        var engagement = new Engagement { Id = 992, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = sim.State.Squadrons.First(s => s.Name == "18th TFW"), UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        plan.Units.RemoveAll(u => u.SideId == "red");
        for (int i = 0; i < 4; i++)
            plan.Units.Add(new BattleUnit { Tag = $"raid-{i}", SideId = "red", UnitIni = "wp_tu-16k", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip", Position = engagement.Point });
        for (int i = 0; i < 2; i++)
            plan.Units.Add(new BattleUnit { Tag = $"late-{i}", SideId = "red", UnitIni = "wp_tu-16k", Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip",
                                            Position = GeoPoint.Offset(engagement.Point, 300, 300) });
        plan.Units.Add(new BattleUnit { Tag = "carrier", SideId = "blue", UnitIni = "usn_cv_kitty_hawk", Kind = BattleUnitKind.Ship, Position = engagement.Point });
        List<BattleUnit> eagles = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Aircraft).ToList();
        List<BattleUnit> raid = plan.Units.Where(u => u.Tag.StartsWith("raid-")).ToList();
        Assert.True(eagles.Count == 2 && eagles.All(u => GeoPoint.DistanceNm(u.Position, engagement.Point) > WeaponExchange.ArriveNm(engagement)),
            $"(the sorties start over Kadena, {GeoPoint.DistanceNm(eagles[0].Position, engagement.Point):0} nm off)");
        // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only.)
        var catalog = new LongAamCatalog(new FixedCatalog());
        Assert.True(Enumerable.Range(0, 20).All(seed => !Fought(AutoResolve.Resolve(plan, catalog, seed, bands: 1), eagles)), "not in a battle of the first band alone");
        int met = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            // ((0.26, auto-resolve step 7) Fighting to the end: the carrier, hit by the first raid, would break off and leave the second
            // raid nothing to strike, so that the Eagles meet it twice.)
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed, fightToEnd: true);
            Assert.True(raid.All(u => !outcome.Destroyed.Contains(u.Tag) && outcome.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("asm", out int n) && n == 2),
                $"seed {seed}: the first raid struck and went home before they came");
            // ((0.26, auto-resolve step 8) A carrier sunk by the first raid (MissileHit's rolls: seed 0) ends the battle before the second
            // raid comes: no Eagle fight in that run to check; most runs still have it.)
            if (outcome.Destroyed.Contains("carrier") && !eagles.Any(u => outcome.Fired.ContainsKey(u.Tag)))
                continue;
            met++;
            // ((0.26, auto-resolve step 6) A pair each at one of the two: AamPair.)
            Assert.True(eagles.All(u => outcome.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("aam", out int n) && n == WeaponExchange.AamPair),
                $"seed {seed}: in the second band only, at the second raid");
        }
        Assert.True(met >= 15, $"the Eagles met the second raid in {met} of 20 runs");
    }

    // A battle left after its first half hour (BattleExit.Settle): MiG-23s that took off 300 nm off and are now 20 nm from ours
    // fight their round from where they are; counted from their field, they would have come too late for it.
    public static void ALeaveCountsAircraftFromWhereTheyAre()
    {
        // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" doesn't reach the 40 nm band the leave's round is fought in.)
        var catalog = new LongAamCatalog(new FixedCatalog());
        BattlePlan plan = Air(("blue", "usaf_f-15c", 2, "AirToAir", 0), ("red", "wp_mig-23mld", 4, "AirToAir", 300));
        var alive = plan.Units.ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(plan.Engagement.Point, 0, 20));
        List<BattleUnit> migs = plan.Units.Where(u => u.SideId == "red").ToList();
        for (int id = 0; id < 10; id++)
        {
            plan.Engagement.Id = 980 + id;
            BattleExit.Result result = BattleExit.Settle(plan, new BattleExit.Readback { Hours = 1, Alive = alive }, catalog);
            // ((0.26, auto-resolve step 6, "2 AAMs per target") Four MiGs against two Eagles: two of them pair the two, the others hold their
            // fire that band; the MiGs over the fight fight, fire or lost, two at least.)
            Assert.True(result.Settled != null && migs.Count(m => result.Destroyed.Contains(m.Tag) || result.Fired.TryGetValue(m.Tag, out var f) && f.ContainsKey("aam")) >= 2,
                $"battle {plan.Engagement.Id}: the MiGs over the fight fought ({result.Settled})");
        }
    }

    // (0.23) `count` new aircraft of `unitIni` of a squadron in the air at `at` in `loadout`, armed in full.
    private static Flight Aloft(CampaignSim sim, string squadronName, string unitIni, int count, string loadout, GeoPoint at)
    {
        Squadron squadron = sim.State.Squadrons.Single(s => s.Name == squadronName);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"{squadronName} 1", SideId = squadron.SideId, Nation = squadron.SideId == "red" ? "Soviet" : "Japan", SquadronId = squadron.Id,
            UnitIni = unitIni, LoadoutName = loadout, Position = at, SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000,
        };
        for (int i = 0; i < count; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = unitIni, Status = AirframeStatus.Airborne };
            squadron.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        return flight;
    }

    // (0.23, players: "auto-resolve loses all my fighters" against a bomber raid; going home when
    // done) Four F-4EJs of ours meet four Tu-16Ks on their way, 200 nm from Sokol, no ships about; Battles.Plan calls up
    // Sokol's Su-15s against our fighters, which come in the second round. Ours chase the bombers through the first round, some of
    // them shot down, then turn for home before the Su-15s arrive, and the bombers, nothing to strike there, fly on out of the
    // fight: in 40 battles none of ours is lost (before, the Su-15s found them still there).
    public static void UnescortedBombersCostInterceptorsNothing()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Base("sokol")), 120, 200);
        Flight phantoms = Aloft(sim, "2nd Air Wing", "jasdf_f-4ej", 4, "AirToAir", at);
        Flight badgers = Aloft(sim, "Backfire Regiment", "wp_tu-16k", 4, "AntiShip", GeoPoint.Offset(at, 0, 20));
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(phantoms);
        engagement.Contacts.Add(badgers);
        var deployment = new Deployment();
        deployment.Flights.Add(phantoms);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> ours = plan.Units.Where(u => u.Flight == phantoms).ToList(), raid = plan.Units.Where(u => u.Flight == badgers).ToList();
        List<BattleUnit> sorties = plan.Units.Where(u => u.FieldSortie).ToList();
        Assert.True(ours.Count == 4 && raid.Count == 4 && plan.Units.All(u => u.Kind == BattleUnitKind.Aircraft || u.Kind == BattleUnitKind.Field),
            "(four of ours, four bombers, no ships)");
        Assert.True(sorties.Count > 0 && sorties.All(u => u.UnitIni == "wp_su-15" && ours.All(o => GeoPoint.DistanceNm(u.Position, o.Position) > WeaponExchange.ArriveNm(engagement) + 50)),
            $"(Sokol's Su-15s called up, 200 nm off: {sorties.Count})");
        // ((0.26, step 3, D7) Over LongAamCatalog: with the fixture's 20 nm "aam" ours couldn't fire before turning for home.)
        var catalog = new LongAamCatalog(new FixedCatalog());
        int lost = 0, downed = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            lost += ours.Count(u => outcome.Destroyed.Contains(u.Tag));
            downed += raid.Count(u => outcome.Destroyed.Contains(u.Tag));
            Assert.True(!Fought(outcome, sorties), $"seed {seed}: the Su-15s fought");
        }
        Assert.True(lost == 0 && downed > 0, $"over 40 battles: {lost} of ours lost (none), {downed} bombers down (some)");
    }

    // Escorts and interceptors trade losses: four F-4Es of ours against four Tu-16Ks with two MiG-23s escorting, no ships about. Our
    // fighters' missiles go one at an escort, one at a bomber (in a battle of the first round alone, escorts go down too: before, the
    // bombers drew every missile first); the escorts shoot back. Ours chase the bombers while they have missiles, the escorts stay
    // with them: over 40 battles both sides lose aircraft, ours 2.2 a battle (2.6 before), the escorts 1.5 (0.05 before).
    public static void EscortsAndInterceptorsTradeLosses()
    {
        // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only.)
        var catalog = new LongAamCatalog(new FixedCatalog());
        BattlePlan plan = Air(("blue", "usaf_f-4e", 4, "AirToAir", 0), ("red", "wp_tu-16k", 4, "AntiShip", 30), ("red", "wp_mig-23mld", 2, "AirToAir", 30));
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList(), escorts = plan.Units.Where(u => u.UnitIni == "wp_mig-23mld").ToList();
        Assert.True(Enumerable.Range(0, 40).Any(seed => escorts.Any(u => AutoResolve.Resolve(plan, catalog, seed, bands: 1).Destroyed.Contains(u.Tag))),
            "in the first round, escorts shot down");
        int lost = 0, escortsDown = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            lost += ours.Count(u => outcome.Destroyed.Contains(u.Tag));
            escortsDown += escorts.Count(u => outcome.Destroyed.Contains(u.Tag));
        }
        Assert.True(lost > 0 && lost / 40.0 < 2.4 && escortsDown / 40.0 > 0.5,
            $"over 40 battles: {lost / 40.0:0.0} of ours lost a battle (some, under 2.4), {escortsDown / 40.0:0.0} escorts down a battle (over 0.5)");
    }

    // Interceptors chase a raid on its way ("Aircraft leave when their job is done (bombers down, or their strike released)"):
    // four F-4Es of ours against four unescorted Tu-16Ks with nothing to strike there, no enemy fighters coming. The bombers stay in
    // the fight while ours have missiles: over 40 battles more than three of the four are down a battle, none of ours lost, and
    // ours fire a second round where bombers are left (a raid let fly on after the first round lost two).
    public static void InterceptorsChaseARaidOnItsWay()
    {
        var catalog = new FixedCatalog();
        BattlePlan plan = Air(("blue", "usaf_f-4e", 4, "AirToAir", 0), ("red", "wp_tu-16k", 4, "AntiShip", 30));
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList(), raid = plan.Units.Where(u => u.SideId == "red").ToList();
        // ((0.26, auto-resolve step 7) Fuel for the whole battle: the test catalogue's 1,000 nm would send both home at bingo after four bands.)
        foreach (BattleUnit unit in plan.Units)
            unit.FullFuelNm = 5000;
        List<AutoResolve.Outcome> outcomes = Enumerable.Range(0, 40).Select(seed => AutoResolve.Resolve(plan, catalog, seed)).ToList();
        double downed = outcomes.Average(o => raid.Count(u => o.Destroyed.Contains(u.Tag)));
        Assert.True(outcomes.All(o => !ours.Any(u => o.Destroyed.Contains(u.Tag))) && downed > 3 && outcomes.Any(o => MostAam(o, ours) == 2 * WeaponExchange.AamShots),
            $"over 40 battles: {downed:0.00} bombers down a battle (over 3), ours lost in {outcomes.Count(o => ours.Any(u => o.Destroyed.Contains(u.Tag)))} (none)");
    }

    // A battle left after the raid released (BattleExit.Settle: what they fired is off what they carry) still had a raid: four
    // F-15Cs of ours against four Tu-16Ks that have fired their missiles and two MiG-23s escorting them, four more MiGs 300 nm off
    // coming in the second round. With no striker left, the bombers, their escorts and ours go home after the first round: the MiGs
    // on their way never fight, and ours fire one round's missiles at most (before, the rest was fought as a fighter sweep).
    public static void ABattleLeftAfterTheReleaseSendsTheFightersHome()
    {
        var catalog = new FixedCatalog();
        BattlePlan plan = Air(("blue", "usaf_f-15c", 4, "AirToAir", 0), ("red", "wp_tu-16k", 4, "AntiShip", 20), ("red", "wp_mig-23mld", 2, "AirToAir", 20),
                              ("red", "wp_mig-23mld", 4, "AirToAir", 300));
        var fired = plan.Units.Where(u => u.UnitIni == "wp_tu-16k").ToDictionary(u => u.Tag, u => new Dictionary<string, int> { ["asm"] = 2 });
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList(), late = plan.Units.Where(u => u.Tag.Contains("-300-")).ToList();
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed, fired);
            Assert.True(!Fought(outcome, late) && MostAam(outcome, ours) <= WeaponExchange.AamShots,
                $"seed {seed}: the MiGs on their way {(Fought(outcome, late) ? "fought" : "didn't fight")}, ours fired {MostAam(outcome, ours)} at most");
        }
    }

    // Spent aircraft go home: two F-15Cs of ours with one missile left each, against two MiG-23s at the contact that have fired all
    // theirs, and four more MiG-23s 500 nm off, which would come in the third round. Ours fire theirs in the first round and go home,
    // as do the MiGs with nothing left; those on their way find no one: in 40 battles they fire nothing and none of ours is lost
    // (before, ours stayed in the fight, unarmed).
    // ((0.26, step 3, report 2) With two left each, as before: a fighter now shoots at lone non-fighters until they are down and no more,
    // so when the first F-15 downed both spent MiGs the second kept its pair, stayed as a fighter sweep and met the late MiGs, as Leave
    // has a fighter with missiles do. One each: both are spent whatever the first does.)
    public static void SpentAircraftLeaveUnharmed()
    {
        // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only.)
        var catalog = new LongAamCatalog(new FixedCatalog());
        BattlePlan plan = Air(("blue", "usaf_f-15c", 2, "AirToAir", 0), ("red", "wp_mig-23mld", 2, "AirToAir", 20), ("red", "wp_mig-23mld", 4, "AirToAir", 500));
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList(), late = plan.Units.Where(u => u.Tag.Contains("-500-")).ToList();
        var fired = plan.Units.Where(u => u.SideId == "blue" || u.Tag.Contains("-20-"))
            .ToDictionary(u => u.Tag, u => new Dictionary<string, int> { ["aam"] = u.SideId == "blue" ? 3 : 4 });
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed, fired);
            Assert.True(!ours.Any(u => outcome.Destroyed.Contains(u.Tag)) && !Fought(outcome, late),
                $"seed {seed}: {ours.Count(u => outcome.Destroyed.Contains(u.Tag))} of ours lost, the MiGs on their way {(Fought(outcome, late) ? "fought" : "didn't fight")}");
            Assert.True(ours.All(u => outcome.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("aam", out int n) && n == 1), $"seed {seed}: (ours fired theirs)");
        }
    }

    // Interceptors go home once the raid is done: four F-15Cs of ours over a frigate meet two Tu-16Ks there, which strike if they get
    // through; four MiG-23s 500 nm off would come in the third round. With no raid left after the first, ours go home, and the MiGs
    // find no one: in 40 battles ours fire one round's missiles at most, and none is lost.
    public static void InterceptorsGoHomeOnceTheRaidIsDone()
    {
        var catalog = new FixedCatalog();
        BattlePlan plan = Air(("blue", "usaf_f-15c", 4, "AirToAir", 0), ("red", "wp_tu-16k", 2, "AntiShip", 0), ("red", "wp_mig-23mld", 4, "AirToAir", 500));
        plan.Units.Add(new BattleUnit { Tag = "frigate", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, Position = plan.Engagement.Point });
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Aircraft).ToList(), migs = plan.Units.Where(u => u.UnitIni == "wp_mig-23mld").ToList();
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            Assert.True(!ours.Any(u => outcome.Destroyed.Contains(u.Tag)) && !Fought(outcome, migs) && MostAam(outcome, ours) <= WeaponExchange.AamShots,
                $"seed {seed}: {ours.Count(u => outcome.Destroyed.Contains(u.Tag))} of ours lost, the MiGs {(Fought(outcome, migs) ? "fought" : "didn't fight")}, ours fired {MostAam(outcome, ours)} at most");
        }
    }

    // A raid's own air-to-air missiles are for itself (for self-defence against fighters
    // only, 1 shot a round): four Backfires carrying two each strike a frigate of ours. Against two P-3Cs hunting submarines there,
    // not fighters, they fire none, and no P-3 is lost; against two F-15Cs, one each at most (before, two each at whatever was there).
    public static void StrikersShootOnlyInSelfDefence()
    {
        FixedCatalog.ExtraLoadouts = ini => ini.Contains("tu-22m")
            ? new[] { new LoadoutSpec { Name = "AntiShipSelfDefence", ReadyUpMinutes = 30, CoolDownMinutes = 180, Weapons = { ["asm"] = 2, ["aam"] = 2 }, FuelKg = 20000 } }
            : ini.Contains("p-3") ? new[] { new LoadoutSpec { Name = "AswOnly", ReadyUpMinutes = 30, CoolDownMinutes = 180, Weapons = { ["mk46"] = 8 }, FuelKg = 20000 } }
            : new LoadoutSpec[0];
        try
        {
            // ((0.26, step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only.)
            var catalog = new LongAamCatalog(new FixedCatalog());
            foreach (var (ini, loadout) in new[] { ("usn_p-3c", "AswOnly"), ("usaf_f-15c", "AirToAir") })
            {
                BattlePlan plan = Air(("red", "wp_tu-22m2", 4, "AntiShipSelfDefence", 0), ("blue", ini, 2, loadout, 0));
                plan.Units.Add(new BattleUnit { Tag = "frigate", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, Position = plan.Engagement.Point });
                List<BattleUnit> raid = plan.Units.Where(u => u.SideId == "red").ToList(), ours = plan.Units.Where(u => u.UnitIni == ini).ToList();
                List<AutoResolve.Outcome> outcomes = Enumerable.Range(0, 20).Select(seed => AutoResolve.Resolve(plan, catalog, seed)).ToList();
                if (ini == "usn_p-3c")
                    Assert.True(outcomes.All(o => MostAam(o, raid) == 0 && !ours.Any(u => o.Destroyed.Contains(u.Tag))), "against P-3s: no missile fired, none lost");
                else
                    Assert.True(outcomes.All(o => MostAam(o, raid) <= 1) && outcomes.Any(o => MostAam(o, raid) == 1),
                        $"against F-15s: one each at most ({string.Join(", ", outcomes.Select(o => MostAam(o, raid)))})");
            }
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Fighters that come late don't find a raid that has struck: four Backfires release at a frigate of ours (beyond its SAMs' reach)
    // in the first round; Kitty Hawk, 150 nm off, flies her F-14s in from the second. The raid has gone home by then: no Backfire is
    // lost (nothing else here reaches them; before, the F-14s shot the raid down on its way home).
    public static void ALateCapFindsTheRaidGone()
    {
        var catalog = new WingCatalog();
        BattlePlan plan = Air(("red", "wp_tu-22m2", 4, "AntiShip", 0));
        plan.Units.Add(new BattleUnit { Tag = "frigate", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, Position = plan.Engagement.Point });
        plan.Units.Add(new BattleUnit { Tag = "blue-carrier", SideId = "blue", UnitIni = "usn_cv_kitty_hawk", Kind = BattleUnitKind.Ship,
                                        Position = GeoPoint.Offset(plan.Engagement.Point, 180, 150) });
        List<BattleUnit> raid = plan.Units.Where(u => u.SideId == "red").ToList();
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            Assert.True(!raid.Any(u => outcome.Destroyed.Contains(u.Tag)), $"seed {seed}: {raid.Count(u => outcome.Destroyed.Contains(u.Tag))} Backfires lost");
            Assert.True(raid.All(u => outcome.Fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("asm", out int n) && n == 2), $"seed {seed}: (the raid released)");
        }
    }

    // (0.23, the auto-resolve window adds a 'with possible others' expected loss) Under
    // the fog, Knevichi's Backfires, 150 nm off our two ships, come as a surprise: the estimate leaves them out (Assumed), the one
    // with possible others (WithOthers) has them in as the median class of the enemy's aircraft (of a MiG-23, a Tu-16 and a
    // Backfire in its catalogue here: the Tu-16), in their role's loadout, where they are; with them, our expected loss is higher.
    // With nothing unseen, none.
    public static void PossibleOthersHaveTheirOwnEstimate()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            foreach (string unit in new[] { "wp_mig-23mld", "wp_tu-16k", "wp_tu-22m2" })
                c.catalogue.Add(new CatalogueEntry { unit = unit, side = "red", nation = "Soviet", aircraft = true });
        });
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var at = new GeoPoint(41.5, 133.5);
        var group = new TaskForce { Id = sim.State.NextId(), Name = "TG 70.1", SideId = "blue", Nation = "US", Position = at, SpeedKnots = 20 };
        foreach (string unit in new[] { "usn_dd_spruance", "usn_ff_knox_84" })
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"TG 70.1 {group.Ships.Count + 1}" };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        sim.State.TaskForces.Add(group);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(group);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> sorties = plan.Units.Where(u => u.FieldSortie).ToList();
        Assert.True(sorties.Count > 0 && AutoResolve.Unseen(plan, sim.State) > 0 && AutoResolve.Assumed(plan, sim.State, sim.Catalog).Units.All(u => !u.FieldSortie),
            $"({sorties.Count} sorties unseen, out of the estimate)");
        BattlePlan others = AutoResolve.WithOthers(plan, sim.State, sim.Catalog);
        string median = AutoResolve.MedianClass(sim.State, sim.Catalog, "red", BattleUnitKind.Aircraft);
        List<BattleUnit> standing = others.Units.Where(u => u.SideId == "red").ToList();
        Assert.True(median == "wp_tu-16k" && standing.Count == plan.Units.Count(u => u.SideId == "red")
                    && sorties.All(s => standing.Any(u => u.Tag == s.Tag && u.UnitIni == median && u.LoadoutName == "AntiShip" && u.Position.Equals(s.Position))),
            $"with possible others: the sorties in, each a {median} where it is ({string.Join(", ", sorties.Select(s => s.UnitIni))})");
        double Loss(BattlePlan p) => AutoResolve.EstimateOf(p, sim.Catalog, 7).Sides["blue"].ExpectedLoss;
        double without = Loss(AutoResolve.Assumed(plan, sim.State, sim.Catalog)), with = Loss(others);
        Assert.True(with > without, $"our expected loss with possible others {with:0} (without them {without:0})");
        sim.State.IntelOf("blue").Bases["knevichi"] = new BaseSighting { Holder = "red", At = sim.State.Now, ForcesAt = sim.State.Now.AddHours(-2), Aircraft = 12 };
        Assert.True(AutoResolve.WithOthers(plan, sim.State, sim.Catalog) == null, "the field's aircraft seen lately: no possible others");
    }

    // ((A package O3 bug) An identified enemy group held as a datum now, every enemy unit Known: not in the odds of what the
    // player can weigh, only among the possible others, under one tag; the estimate of each runs (a duplicate tag threw, no window opened).
    public static void AnIdentifiedGroupHeldAsADatumIsOnlyAPossibleOther()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            foreach (string unit in new[] { "wp_em_sovremenny", "wp_bpk_udaloy", "wp_bpk_kara" })
                c.catalogue.Add(new CatalogueEntry { unit = unit, side = "red", nation = "Soviet" });
        });
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var at = new GeoPoint(30, 150);
        TaskForce Group(string side, string nation, string unit)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = $"TG {side}", SideId = side, Nation = nation, Position = at, SpeedKnots = 15 };
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{side} 1" };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
            sim.State.TaskForces.Add(group);
            return group;
        }
        TaskForce ours = Group("blue", "US", "usn_dd_spruance"), theirs = Group("red", "Soviet", "wp_bpk_udaloy");
        SideIntel intel = sim.State.IntelOf("blue");
        intel.Contacts[theirs.Id] = new Contact { MoverId = theirs.Id, Kind = ContactKind.Surface, Position = at, LastSeen = sim.State.Now, Count = 1, Identified = true };
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(ours);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(plan.Units.Count(u => u.TaskForce == theirs) == 1 && ReferenceEquals(AutoResolve.Assumed(plan, sim.State, sim.Catalog), plan), "(identified and held: the plan itself)");
        intel.Datums[theirs.Id] = new Contact { MoverId = theirs.Id, Kind = ContactKind.Surface, Position = at, LastSeen = sim.State.Now, DatumOuterNm = 60 };
        BattlePlan assumed = AutoResolve.Assumed(plan, sim.State, sim.Catalog), others = AutoResolve.WithOthers(plan, sim.State, sim.Catalog);
        string tag = plan.Units.Single(u => u.TaskForce == theirs).Tag;
        Assert.True(assumed.Units.All(u => u.Tag != tag) && others != null && others.Units.Count(u => u.Tag == tag) == 1 && others.Units.Select(u => u.Tag).Distinct().Count() == others.Units.Count,
                    $"held as a datum: out of the odds, once among the others ({assumed.Units.Count} / {others?.Units.Count})");
        Assert.True(AutoResolve.EstimateOf(others, sim.Catalog, 7).Sides["red"].Value > 0, "the estimate runs");
    }

    // (Audit M20) Under the fog the odds weigh a group as its contact last showed it, not as it is now: an unidentified one as its contact's
    // count of stand-ins, an identified one as the classes its contact holds (a ship joined or lost out of sight isn't known).
    public static void TheOddsSeeAGroupAsLastSeen()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            foreach (string unit in new[] { "wp_em_sovremenny", "wp_bpk_udaloy", "wp_bpk_kara" })
                c.catalogue.Add(new CatalogueEntry { unit = unit, side = "red", nation = "Soviet" });
        });
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var at = new GeoPoint(30, 150);
        TaskForce Group(string side, string nation, params string[] units)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = $"TG {side}", SideId = side, Nation = nation, Position = at, SpeedKnots = 15 };
            foreach (string unit in units)
            {
                var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{side} {group.Ships.Count + 1}" };
                Logistics.Fill(ship, sim.Catalog.Ship(unit));
                group.Ships.Add(ship);
            }
            sim.State.TaskForces.Add(group);
            return group;
        }
        TaskForce ours = Group("blue", "US", "usn_dd_spruance"), theirs = Group("red", "Soviet", "wp_bpk_udaloy", "wp_bpk_kara", "wp_em_sovremenny");
        var contact = new Contact { MoverId = theirs.Id, Kind = ContactKind.Surface, Position = at, LastSeen = sim.State.Now, Count = 1 };
        sim.State.IntelOf("blue").Contacts[theirs.Id] = contact;
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(ours);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> real = plan.Units.Where(u => u.TaskForce == theirs).ToList();
        Assert.True(real.Count == 3, $"(the group's three ships in the plan: {real.Count})");
        List<BattleUnit> Theirs() => AutoResolve.Assumed(plan, sim.State, sim.Catalog).Units.Where(u => u.SideId == "red").ToList();
        string median = AutoResolve.MedianClass(sim.State, sim.Catalog, "red", BattleUnitKind.Ship);

        List<BattleUnit> one = Theirs();
        Assert.True(one.Count == 1 && one[0].UnitIni == median, $"unidentified, seen as 1: one stand-in ({one.Count})");
        contact.Count = 5;
        List<BattleUnit> five = Theirs();
        Assert.True(five.Count == 5 && five.All(u => u.UnitIni == median) && five.Select(u => u.Tag).Distinct().Count() == 5, $"seen as 5: five stand-ins, each its own tag ({five.Count})");
        var (aaw5, asuw5, asw5) = AutoResolve.ShownRatings(plan, sim.State, sim.Catalog);
        contact.Count = 1;
        var (aaw1, asuw1, asw1) = AutoResolve.ShownRatings(plan, sim.State, sim.Catalog);
        Assert.True(aaw5 == 5 * aaw1 && asuw5 == 5 * asuw1 && asw5 == 5 * asw1, $"the figures as the rows: {aaw1}/{asuw1}/{asw1} vs {aaw5}/{asuw5}/{asw5}");

        contact.Identified = true;
        contact.Units.Add("wp_bpk_udaloy");
        List<BattleUnit> stale = Theirs();
        Assert.True(stale.Count == 1 && ReferenceEquals(stale[0], real.First(u => u.UnitIni == "wp_bpk_udaloy")), "identified with one ship: that ship alone, as it is");
        contact.Units.AddRange(new[] { "wp_bpk_udaloy", "wp_bpk_kara", "wp_em_sovremenny" });
        List<BattleUnit> more = Theirs();
        Assert.True(more.Count == 4 && more.Count(u => u.UnitIni == "wp_bpk_udaloy") == 2 && more.Select(u => u.Tag).Distinct().Count() == 4 && real.All(more.Contains),
                    $"identified with a ship more than it has: its own three and a stand-in for the fourth ({more.Count})");
        contact.Units.RemoveAt(0);
        Assert.True(ReferenceEquals(AutoResolve.Assumed(plan, sim.State, sim.Catalog), plan), "identified as it is: the plan itself");
        Assert.True(AutoResolve.EstimateOf(AutoResolve.Assumed(plan, sim.State, sim.Catalog), sim.Catalog, 7).Sides["red"].Value > 0, "the estimate runs");
    }

    // The fixed catalogue with a Kitty Hawk air group of fighters (usn_f-14a: its AirToAir loadout, a fighter).
    private sealed class WingCatalog : IUnitCatalog
    {
        private readonly PatrolCatalog _patrol = new PatrolCatalog();

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _patrol.Aircraft(unitIni);
            if (unitIni == "usn_f-14a")
                spec.Roles.Add("Fighter");
            return spec;
        }

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _patrol.Ship(unitIni);
            if (unitIni == "usn_cv_kitty_hawk")
                spec.AirGroup.Add(("usn_f-14a", 24));
            return spec;
        }

        public string DisplayName(string unitIni) => _patrol.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _patrol.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _patrol.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _patrol.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _patrol.AmmoCategory(ammo);
        public WeaponSpec Weapon(string ammo) => _patrol.Weapon(ammo);
    }

    // A ship with its missiles spent fights at a quarter of its rating.
    public static void EmptyMagazinesWeakenShips()
    {
        var (sim, plan) = Battle("DESRON 15");
        BattleUnit unit = plan.Units.First(u => u.SideId == "blue" && u.Hull != null);
        var catalog = new FixedCatalog();
        int full = AutoResolve.RatingOf(catalog, unit).Asuw;
        unit.Hull.Ammo["sam"] = 0;
        unit.Hull.Ammo["ssm"] = 0;
        int missiles = AutoResolve.RatingOf(catalog, unit).Asuw;
        unit.Hull.Ammo["shell"] = 0;
        int empty = AutoResolve.RatingOf(catalog, unit).Asuw;
        // ((0.26, own ratings) A rating stands until that weapon is gone: out of its missiles, its gun still fights ships (the
        // hand-rated catalogue counts by kind; the game's units by weapon, RatingsTests); out of everything, nothing. Before: 1, a
        // quarter for guns only.)
        Assert.True(full == 4 && missiles == 4 && empty == 0, $"ASuW {full} full, {missiles} out of missiles, {empty} empty");
    }
}
