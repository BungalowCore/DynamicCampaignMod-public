using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The campaign recap (0.24.1, F4; State/Recap, Sim/Recaps): kills and losses by type, the weapons used and the units with the most
// kills, counted where a result is applied (a battle played or auto-resolved, an air strike on a base), none in an older save.
internal static class RecapTests
{
    // DESRON 15 at sea against the East Sea Fleet flotilla (as LauncherStockTests).
    internal static (CampaignSim Sim, BattlePlan Plan) Battle()
    {
        CampaignSim sim = TestWorld.NewSim();
        var engagement = new Engagement { Id = 996, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(eastSea);
        sim.Orders.Sortie(desron);
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        desron.Position = GeoPoint.Offset(engagement.Point, 120, 40);
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        plan.Units.RemoveAll(u => u.FieldSortie);
        return (sim, plan);
    }

    // The kills credited to our units (0.25, Batch 10: in their own records, State/CampaignLog).
    private static int Credited(CampaignSim sim) => sim.State.Log.Honours.Values.Sum(h => h.Kills);

    internal static List<BattleUnit> Ships(BattlePlan plan, string side) =>
        plan.Units.Where(u => u.SideId == side && u.Hull != null && u.Kind == BattleUnitKind.Ship).ToList();

    // A battle's result: the enemy's ships destroyed counted by class, ours lost, the missiles and torpedoes fired by name (not the
    // guns nor the chaff), the kills credited to the ship that fired anti-ship missiles (the SAM-only ship and the gun after it).
    public static void ABattleIsCounted()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> ours = Ships(plan, "blue"), theirs = Ships(plan, "red");
        Assert.True(ours.Count >= 2 && theirs.Count >= 2, $"ships on both sides ({ours.Count}, {theirs.Count})");
        BattleUnit shooter = ours[0], other = ours[1];
        var fired = new Dictionary<string, Dictionary<string, int>>
        {
            [shooter.Tag] = new Dictionary<string, int> { ["ssm"] = 6, ["torp"] = 2, ["shell"] = 100, ["chaff"] = 4 },
            [other.Tag] = new Dictionary<string, int> { ["sam"] = 5, ["shell"] = 300 },
        };
        var destroyed = new HashSet<string> { theirs[0].Tag, theirs[1].Tag, ours[ours.Count - 1].Tag };
        string sunkClass = sim.Catalog.DisplayName(theirs[0].UnitIni), sunkClass2 = sim.Catalog.DisplayName(theirs[1].UnitIni), ourClass = sim.Catalog.DisplayName(ours[ours.Count - 1].UnitIni);
        ours.Remove(ours[ours.Count - 1]);
        // (The last of ours is lost, and is neither of the two that fired.)
        Assert.True(ours.Count >= 2 && !destroyed.Contains(shooter.Tag) && !destroyed.Contains(other.Tag), "two shooters survive");
        sim.Battles.Apply(plan, destroyed, 1, fired);

        CampaignRecap recap = sim.State.Recap;
        Assert.True(recap.KillsOf(RecapKind.Ship) == 2 && recap.Kills.Values.Sum() == 2, $"two enemy ships: {string.Join(", ", recap.Kills)}");
        Assert.True(recap.Kills[CampaignRecap.Key(RecapKind.Ship, sunkClass)] >= 1 && (sunkClass != sunkClass2 || recap.Kills[CampaignRecap.Key(RecapKind.Ship, sunkClass)] == 2),
            "by class");
        Assert.True(recap.LossesOf(RecapKind.Ship) == 1 && recap.Losses[CampaignRecap.Key(RecapKind.Ship, ourClass)] == 1 && recap.Losses.Values.Sum() == 1, "one of ours lost");
        Assert.True(recap.Weapons.Count == 3 && recap.Weapons["ssm"] == 6 && recap.Weapons["torp"] == 2 && recap.Weapons["sam"] == 5 && !recap.Weapons.ContainsKey("shell")
                    && !recap.Weapons.ContainsKey("chaff"), $"missiles and torpedoes by name: {string.Join(", ", recap.Weapons)}");
        // ((0.25, Batch 10) In her own record, by her hull's id: no longer by name in the recap's Credits.)
        Assert.True(Credited(sim) == 2 && sim.State.Log.Honours[CampaignLogs.KeyOf(shooter.Hull)].Kills == 2 && recap.Credits.Count == 0,
            $"both kills to the ship that fired anti-ship missiles: {string.Join(", ", sim.State.Log.Honours.Values.Select(h => $"{h.Name} {h.Kills}"))}");
        Assert.True(recap.Counted == 1, "one result counted");
        Recaps.Lines text = Recaps.Text(sim.State);
        Assert.True(text.KilledTitle == "Enemy destroyed: 2" && text.LostTitle == "Our losses: 1" && text.WeaponsTitle == "Weapons used: 13", $"{text.KilledTitle}; {text.LostTitle}; {text.WeaponsTitle}");
        Assert.True(text.Killed.StartsWith("Ships 2: ") && text.Weapons.StartsWith("6 × ssm\n5 × sam\n2 × torp") && text.Top == $"{shooter.Hull.Name}: 2 kills", $"{text.Killed} | {text.Weapons} | {text.Top}");
    }

    // ((1.0.3, B12; AeonCypher: the Berkeley lent to him got every kill, two made by other ships' helicopters' torpedoes) A ship's own
    // helicopters' rounds (BattlePlan.DeckFired, by her tag) count as hers for the credit: the kills shared with the ship that fired too;
    // never charged to her stock.
    public static void AShipsHelicoptersRoundsAreHersForTheCredit()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> ours = Ships(plan, "blue"), theirs = Ships(plan, "red");
        BattleUnit shooter = ours[0], host = ours[1];
        var fired = new Dictionary<string, Dictionary<string, int>> { [shooter.Tag] = new Dictionary<string, int> { ["ssm"] = 2 } };
        plan.DeckFired = new Dictionary<string, Dictionary<string, int>> { [host.Tag] = new Dictionary<string, int> { ["ssm"] = 2 } };
        var destroyed = new HashSet<string> { theirs[0].Tag, theirs[1].Tag };
        int aboard = Logistics.Aboard(host.Hull, "ssm");
        sim.Battles.Apply(plan, destroyed, 1, fired);
        int Kills(BattleUnit u) => sim.State.Log.Honours.TryGetValue(CampaignLogs.KeyOf(u.Hull), out UnitHonours h) ? h.Kills : 0;
        Assert.True(Kills(shooter) == 1 && Kills(host) == 1, $"one each: {string.Join(", ", sim.State.Log.Honours.Values.Select(h => $"{h.Name} {h.Kills}"))}");
        Assert.True(sim.State.Recap.Weapons["ssm"] == 4, "her helicopters' rounds among the weapons used");
        Assert.True(Logistics.Aboard(host.Hull, "ssm") == aboard, "never charged to her stock");
        // (A round read both as the ship's (armed from her magazine) and as her helicopter's counts once: only the
        // helicopters' rounds beyond hers.)
        var both = new Dictionary<string, Dictionary<string, int>> { [host.Tag] = new Dictionary<string, int> { ["ssm"] = 2, ["torp"] = 1 } };
        plan.DeckFired = new Dictionary<string, Dictionary<string, int>> { [host.Tag] = new Dictionary<string, int> { ["ssm"] = 3, ["torp"] = 1 } };
        var merged = Recaps.WithDeck(both, plan).ToList();
        Assert.True(merged.Count == 2 && merged[1].Key == host.Tag && merged[1].Value.Count == 1 && merged[1].Value["ssm"] == 1,
                    $"never twice: {string.Join(" | ", merged.Select(m => $"{m.Key}: {string.Join(", ", m.Value)}"))}");
    }

    // An auto-resolved battle is counted through the same place: whatever the resolver destroys and fires.
    public static void AnAutoResolvedBattleIsCounted()
    {
        var (sim, plan) = Battle();
        AutoResolve.Outcome outcome = null;
        string player = "blue";
        // (A seed where we sink something and our survivors fire missiles or torpedoes, so that every count is more than zero.)
        for (int seed = 1; seed <= 400; seed++)
        {
            outcome = AutoResolve.Resolve(plan, sim.Catalog, seed);
            if (plan.Units.Any(u => u.SideId != player && outcome.Destroyed.Contains(u.Tag))
                && outcome.Fired.Any(f => plan.Units.Any(u => u.Tag == f.Key && u.SideId == player) && f.Value.Keys.Any(k => k != "shell" && k != "chaff")))
                break;
        }
        Assert.True(plan.Units.Any(u => u.SideId != player && outcome.Destroyed.Contains(u.Tag)), "a seed where we sink something");
        int theirLost = plan.Units.Count(u => u.SideId != player && u.Kind != BattleUnitKind.Field && outcome.Destroyed.Contains(u.Tag));
        int ourLost = plan.Units.Count(u => u.SideId == player && u.Kind != BattleUnitKind.Field && outcome.Destroyed.Contains(u.Tag));
        int missiles = outcome.Fired.Where(f => plan.Units.Any(u => u.Tag == f.Key && u.SideId == player))
            .Sum(f => f.Value.Where(a => sim.Catalog.AmmoCategory(a.Key) != AmmoCategory.Gun && sim.Catalog.AmmoCategory(a.Key) != AmmoCategory.Countermeasure).Sum(a => a.Value));
        sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage, airWingLost: outcome.AirWingLost, wingUsed: outcome.WingUsed);
        CampaignRecap recap = sim.State.Recap;
        BattleReport report = sim.State.Reports.Last();
        Assert.True(recap.Kills.Values.Sum() == theirLost && recap.Losses.Values.Sum() == ourLost, $"as the resolver left it ({recap.Kills.Values.Sum()}/{theirLost}, {recap.Losses.Values.Sum()}/{ourLost})");
        Assert.True(recap.Kills.Values.Sum() >= report.Enemy.Lost.Count - outcome.AirWingLost.Count(l => l.SideId != player) && recap.Weapons.Values.Sum() == missiles,
            $"weapons {recap.Weapons.Values.Sum()} of {missiles}");
        Assert.True(recap.Kills.Values.Sum() > 0 && recap.Weapons.Values.Sum() > 0 && Credited(sim) > 0, "(the seed gave something of each)");
        Assert.True(Credited(sim) <= recap.Kills.Values.Sum(), "no more credits than kills");
        Assert.True(recap.Counted == 1 && sim.State.War.Battles == 1, "counted once");
    }

    // ((Sunk enemies are identified in the kill stats, so that the player can see them) Under the fog of
    // war an enemy ship sunk is counted under her class, identified in the battle or not (Recaps.SunkIsKnown); an aircraft shot down
    // unidentified stays "Unidentified aircraft".
    public static void SunkShipsAreNamedWhateverTheFog()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> theirs = Ships(plan, "red");
        var destroyed = new HashSet<string> { theirs[0].Tag, theirs[1].Tag };
        var flight = new BattleUnit { Tag = "fogged-flight", SideId = "red", UnitIni = "wp_mig-23", Kind = BattleUnitKind.Aircraft };
        plan.Units.Add(flight);
        destroyed.Add(flight.Tag);
        Recaps.Count(sim.State, sim.Catalog, plan, destroyed, sight: u => u.Tag == theirs[0].Tag ? Scoring.Sight.Identified : Scoring.Sight.Seen);
        CampaignRecap recap = sim.State.Recap;
        var byClass = new[] { theirs[0], theirs[1] }.GroupBy(u => sim.Catalog.DisplayName(u.UnitIni)).ToDictionary(g => g.Key, g => g.Count());
        Assert.True(byClass.All(c => recap.Kills.TryGetValue(CampaignRecap.Key(RecapKind.Ship, c.Key), out int n) && n == c.Value)
                    && !recap.Kills.Keys.Any(k => k.Contains("Unidentified ship")), $"both ships under their classes: {string.Join(", ", recap.Kills)}");
        Assert.True(Recaps.SunkIsKnown(theirs[1]) && !Recaps.SunkIsKnown(flight) && recap.Kills.Where(k => k.Key.StartsWith(RecapKind.Aircraft + "|")).Sum(k => k.Value) == 1
                    && !recap.Kills.ContainsKey(CampaignRecap.Key(RecapKind.Aircraft, sim.Catalog.DisplayName(flight.UnitIni))),
                    $"the aircraft not seen for what it was stays unnamed: {string.Join(", ", recap.Kills)}");
        Assert.True(Credited(sim) == 0 && recap.Credits.Count == 0, "nobody fired: no credit");
        // The kill log, written with the recap: the ship sunk unidentified by her class with her unit file, and what the report called her
        // kept beside (SeenAs: the report's own rows show that); the identified one with none; the aircraft unnamed, with no unit file.
        List<LogEntry> kills = sim.State.Log.Kills;
        LogEntry fogged = kills.Single(k => k.SeenAs != null), air = kills.Single(k => k.Kind == RecapKind.Aircraft);
        Assert.True(fogged.Name == sim.Catalog.DisplayName(theirs[1].UnitIni) && fogged.UnitIni == theirs[1].UnitIni && fogged.SeenAs == "Unidentified ship",
                    $"the ship sunk unidentified: {fogged.Name} / {fogged.UnitIni} / seen as {fogged.SeenAs}");
        Assert.True(air.Name == Scoring.UnidentifiedAircraft && air.UnitIni == null && air.SeenAs == null
                    && kills.Where(k => k.Kind == RecapKind.Ship).All(k => k.UnitIni != null && !k.Name.StartsWith("Unidentified")),
                    $"the aircraft unnamed in the log too: {string.Join(" / ", kills.Select(k => $"{k.Name} [{k.UnitIni}]"))}");
    }

    // Kills are shared in whole numbers by the rounds fired of the best-fitting weapon, ties by name; a kind nobody fired for has no credit.
    public static void KillsAreSharedByRoundsFired()
    {
        Assert.True(string.Join(",", Recaps.Share(7, new Dictionary<string, double> { ["a"] = 1, ["b"] = 1, ["c"] = 1 }).OrderBy(s => s.Key).Select(s => s.Value)) == "3,2,2", "7 among 3");
        var shares = Recaps.Share(1, new Dictionary<string, double> { ["a"] = 1, ["b"] = 3 });
        Assert.True(shares["a"] == 0 && shares["b"] == 1, "the bigger remainder");
        var catalog = new FixedCatalog();
        var shooters = new Dictionary<string, Dictionary<string, int>>
        {
            ["S|Alpha"] = new Dictionary<string, int> { ["ssm"] = 3, ["sam"] = 40 },
            ["S|Beta"] = new Dictionary<string, int> { ["ssm"] = 1, ["shell"] = 900 },
            ["A|Eagles"] = new Dictionary<string, int> { ["aam"] = 4, ["asm"] = 8 },
        };
        var kills = new Dictionary<RecapKind, int> { [RecapKind.Ship] = 4, [RecapKind.Aircraft] = 2, [RecapKind.Submarine] = 3 };
        Dictionary<string, int> credit = Recaps.Credit(catalog, kills, shooters);
        // Ships: the anti-ship missiles (3:1 of 4 plus the Eagles' 8 asm: 3, 1, 8 of 12 for 4); aircraft: the air-to-air missiles
        // first (Eagles' 4 aam), then the SAMs are not used; submarines: nobody fired a weapon that can hit one.
        Assert.True(credit.GetValueOrDefault("S|Alpha") + credit.GetValueOrDefault("S|Beta") + credit.GetValueOrDefault("A|Eagles") == 6, $"six credited ({string.Join(", ", credit)})");
        Assert.True(credit["A|Eagles"] >= 2 && credit.GetValueOrDefault("S|Alpha") >= 1, $"by rounds ({string.Join(", ", credit)})");
    }

    // (A Sturgeon's four kills went missing from the honours in a battle started by a P-3) A heavy torpedo's file puts
    // ASW first and ASuW second, so one Harpoon from the P-3 was the only "made for it" weapon and took every ship. A submarine's torpedo
    // counts as made for a ship: 4 torpedoes and 1 missile, 4 ships, 3 to the boat and 1 to the P-3. A SAM with an anti-ship mode still comes
    // after them. (Not anyone's: an SH-3's and an escort's Mk 46 Mod 5 have the same flags and go at submarines, so 12 of them
    // and 6 Harpoons leave all 3 ships to the Harpoons. Through a battle's count too: the boat's by its unit kind.)
    public static void ASubmarinesTorpedoesShareTheShipsItSank()
    {
        var catalog = new FixedCatalog();
        var kills = new Dictionary<RecapKind, int> { [RecapKind.Ship] = 4 };
        var boat = new HashSet<(string, string)> { ("S|Sturgeon", "torp") };
        Dictionary<string, int> credit = Recaps.Credit(catalog, kills, new Dictionary<string, Dictionary<string, int>>
        {
            ["S|Sturgeon"] = new Dictionary<string, int> { ["torp"] = 4 },
            ["A|Orion"] = new Dictionary<string, int> { ["asm"] = 1 },
        }, boat);
        Assert.True(credit.GetValueOrDefault("S|Sturgeon") == 3 && credit.GetValueOrDefault("A|Orion") == 1, $"by rounds fired ({string.Join(", ", credit)})");
        credit = Recaps.Credit(catalog, kills, new Dictionary<string, Dictionary<string, int>>
        {
            ["S|Sturgeon"] = new Dictionary<string, int> { ["torp"] = 2 },
            ["S|Coontz"] = new Dictionary<string, int> { ["sam"] = 40 },
        }, boat);
        Assert.True(credit.GetValueOrDefault("S|Sturgeon") == 4 && !credit.ContainsKey("S|Coontz"), $"the SAMs after the torpedoes ({string.Join(", ", credit)})");
        credit = Recaps.Credit(catalog, new Dictionary<RecapKind, int> { [RecapKind.Ship] = 3 }, new Dictionary<string, Dictionary<string, int>>
        {
            ["A|Seahawk"] = new Dictionary<string, int> { ["torp"] = 12 },
            ["A|Intruder"] = new Dictionary<string, int> { ["asm"] = 6 },
        });
        Assert.True(credit.GetValueOrDefault("A|Intruder") == 3 && !credit.ContainsKey("A|Seahawk"), $"an ASW helicopter's torpedoes are not for ships ({string.Join(", ", credit)})");
        credit = Recaps.Credit(catalog, new Dictionary<RecapKind, int> { [RecapKind.Submarine] = 2 }, new Dictionary<string, Dictionary<string, int>>
        {
            ["S|Sturgeon"] = new Dictionary<string, int> { ["torp"] = 2 },
        }, boat);
        Assert.True(credit.GetValueOrDefault("S|Sturgeon") == 2, $"and a submarine, as before ({string.Join(", ", credit)})");

        var (sim, plan) = Battle();
        List<BattleUnit> ours = Ships(plan, "blue"), theirs = Ships(plan, "red");
        BattleUnit sturgeon = ours[0], escort = ours[1];
        sturgeon.Kind = BattleUnitKind.Submarine;
        var fired = new Dictionary<string, Dictionary<string, int>>
        {
            [sturgeon.Tag] = new Dictionary<string, int> { ["torp"] = 4 },
            [escort.Tag] = new Dictionary<string, int> { ["ssm"] = 1 },
        };
        sim.Battles.Apply(plan, new HashSet<string> { theirs[0].Tag, theirs[1].Tag }, 1, fired);
        Assert.True(sim.State.Log.Honours[CampaignLogs.KeyOf(sturgeon.Hull)].Kills == 2, $"counted through a battle: {string.Join(", ", sim.State.Log.Honours.Values.Select(h => $"{h.Name} {h.Kills}"))}");
    }

    // The panel's lines: sorted by count, only the first few classes with "+ N more", empty as "None yet.".
    public static void TheLinesAreCompact()
    {
        CampaignSim sim = TestWorld.NewSim();
        Recaps.Lines empty = Recaps.Text(sim.State);
        Assert.True(empty.Killed == "None yet." && empty.Weapons == "None yet." && empty.Top == "None yet." && empty.KilledTitle == "Enemy destroyed: 0", "empty");
        CampaignRecap recap = sim.State.Recap;
        for (int i = 1; i <= 8; i++)
            CampaignRecap.Add(recap.Kills, CampaignRecap.Key(RecapKind.Aircraft, $"MiG-{20 + i}"), i);
        CampaignRecap.Add(recap.Kills, CampaignRecap.Key(RecapKind.Ship, "Kresta II"), 3);
        CampaignRecap.Add(recap.Kills, CampaignRecap.Key(RecapKind.Submarine, "Victor"), 1);
        for (int i = 1; i <= 10; i++)
            CampaignRecap.Add(recap.Weapons, $"Weapon {i:00}", i);
        for (int i = 1; i <= 7; i++)
            CampaignRecap.Add(recap.Credits, CampaignRecap.ShipCredit + $"Ship {i}", i);
        recap.Counted = 1;
        Recaps.Lines lines = Recaps.Text(sim.State);
        string[] killed = lines.Killed.Split('\n');
        Assert.True(killed.Length == 3 && killed[0] == "Ships 3: 3 × Kresta II" && killed[1] == "Submarines 1: 1 × Victor", $"a line a kind: {lines.Killed}");
        Assert.True(killed[2] == "Aircraft 36: 8 × MiG-28, 7 × MiG-27, 6 × MiG-26, 5 × MiG-25, 4 × MiG-24, + 3 more", killed[2]);
        string[] weapons = lines.Weapons.Split('\n');
        Assert.True(weapons.Length == 9 && weapons[0] == "10 × Weapon 10" && weapons[8] == "+ 2 more", $"{weapons.Length}: {lines.Weapons}");
        string[] top = lines.Top.Split('\n');
        Assert.True(top.Length == 6 && top[0] == "Ship 7: 7 kills" && top[5] == "+ 2 more" && lines.KilledTitle == "Enemy destroyed: 40", $"{lines.Top}");
        Assert.True(!lines.Note.Contains("before this recap"), "no battles missing from it");
        sim.State.War.Battles = 3;
        Assert.True(Recaps.Text(sim.State).Note.Contains("before this recap was added"), "an older save's battles are not in it, and it says so");
    }

    // ---- Air strikes on bases ----

    internal static void InWorld(Action<CampaignSim> test)
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = TestWorld.NewSim(campaign =>
            {
                campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher", "pla_hy-1_launcher" };
                campaign.ground.garrisons["US"] = new List<string> { "usa_spa_m110a1", "usa_spa_m109a2" };
                campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
                campaign.ground.airDefence["US"] = new List<string> { "usa_sam_site_nike_hercules" };
                campaign.ground.troops["China"] = new List<string> { "pla_lt_type_63", "pla_aaa_type65", "pla_apc_type63" };
                campaign.ground.troops["US"] = new List<string> { "usa_mbt_m60", "usa_aaa_vulcan", "usa_apc_m113" };
            });
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    internal static Flight Bombers(CampaignSim sim, string baseId, double nm, string loadout)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = "kadena";
        GeoPoint at = sim.State.Position(sim.State.Definition.Base(baseId));
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Buff {sim.State.Flights.Count + 1}", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_b-52g",
            LoadoutName = loadout, Position = GeoPoint.Offset(at, 90, nm), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
        };
        foreach (Airframe a in wing.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(4))
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        flight.Weapons[loadout == "StrikeHeavy" ? "bomb" : "tlam"] = 12 * flight.Airframes.Count;
        sim.State.Flights.Add(flight);
        return flight;
    }

    // Our strike on a base: the parked aircraft it destroys are kills, credited to the raiders' squadron, the bombs dropped are
    // counted by name, the raiders its SAM sites shot down are losses.
    // ((1.0.1, the squadron rule for every side) The strike's rolls go by its flight's id, and one squadron a type moved the frozen campaign's
    // ids at its start (its mixed Bear Regiment made two): the first of a few worlds, each with one more id spent first, whose strike does
    // something of each is the one counted.)
    public static void AStrikeOnABaseIsCounted()
    {
        bool done = false;
        for (int spent = 0; spent < 8 && !done; spent++)
        InWorld(sim =>
        {
            for (int i = 0; i < spent; i++)
                sim.State.NextId();
            foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base("longtian")))
            {
                sim.State.StockOf(b.id).Clear();
                sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id));
            }
            Flight flight = Bombers(sim, "longtian", 3, "StrikeHeavy");
            Squadron fighters = sim.State.Squadrons.First(s => s.BaseId == "longtian");
            int parked = fighters.Airframes.Count, stored = sim.Invasions.StoredAt(sim.State.Definition.Base("longtian")).Count;
            Assert.True(sim.Missions.StrikeBase(flight, sim.State.Definition.Base("longtian")) == null, "strike ordered");
            BattleReport report = sim.State.Reports.Last();
            CampaignRecap recap = sim.State.Recap;
            int destroyed = parked - fighters.Airframes.Count, downed = 4 - flight.Airframes.Count, defenders = stored - sim.Invasions.StoredAt(sim.State.Definition.Base("longtian")).Count;
            if (destroyed == 0 || downed == 0)
                return;
            done = true;
            Assert.True(report.Strike != null && recap.Counted == 1 && sim.State.War.Strikes == 1 && destroyed > 0 && downed > 0, $"a strike counted, with something of each ({destroyed}, {downed})");
            // (And its stored defenders the strike destroyed.)
            Assert.True(recap.KillsOf(RecapKind.Aircraft) == destroyed && recap.Kills.Values.Sum() == destroyed + defenders, $"the parked aircraft destroyed ({destroyed}), {defenders} defenders: {string.Join(", ", recap.Kills)}");
            Assert.True(recap.LossesOf(RecapKind.Aircraft) == downed && recap.Losses.Values.Sum() == downed, $"the raiders shot down ({downed}): {string.Join(", ", recap.Losses)}");
            Assert.True(recap.Weapons.GetValueOrDefault("bomb") == 12 * flight.Airframes.Count, $"the bombs dropped by those through ({string.Join(", ", recap.Weapons)})");
            Squadron wing = sim.State.Squadron(flight.SquadronId);
            Assert.True(sim.State.Log.Honours[CampaignLogs.KeyOf(wing)].Kills == destroyed + defenders && Credited(sim) == destroyed + defenders && wing.Name == "43rd Bomb Wing",
                $"the kills to the raiders' squadron ({string.Join(", ", sim.State.Log.Honours.Values.Select(h => $"{h.Name} {h.Kills}"))})");
        });
        Assert.True(done, "a strike with something of each in one of the worlds");
    }

    // Stand-off missiles let
    // go are counted as they are released, the salvo kept with its squadron; the enemy's are not ours to count.
    public static void AStandOffStrikeCountsItsMissiles()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Flight flight = Bombers(sim, "longtian", 300, "LandAttack");
            int missiles = flight.Weapons["tlam"];
            sim.Strikes.Release(flight, longtian);
            Assert.True(sim.State.Recap.Weapons.GetValueOrDefault("tlam") == missiles && missiles > 0, $"the Tomahawks counted as they go ({string.Join(", ", sim.State.Recap.Weapons)})");
            Salvo salvo = sim.State.Salvos.First();
            Assert.True(salvo.SquadronId == flight.SquadronId, "the salvo knows its squadron");
            sim.Strikes.Arrive(salvo);
            CampaignRecap recap = sim.State.Recap;
            Assert.True(recap.Counted == 1 && Credited(sim) == recap.Kills.Values.Sum(), $"counted on arrival ({string.Join(", ", recap.Kills)}; {Credited(sim)})");

            // The enemy's weapons are not ours.
            Flight red = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = "usaf_b-52g", SquadronId = 0 };
            red.Weapons["tlam"] = 5;
            Recaps.CountWeapons(sim.State, sim.Catalog, red.SideId, "tlam", 5);
            Assert.True(sim.State.Recap.Weapons.GetValueOrDefault("tlam") == missiles, "the enemy's missiles are not counted");
        });
    }

    // ---- Saves ----

    // A new campaign's recap is empty, shown as such; saved with one, it comes back as it was. ((Rework P1) It read the 0.21.1 save, which had
    // none: that save went with the saves from before the enemy rework, refused now; the empty recap is a new campaign's.)
    public static void TheRecapStartsEmptyAndIsSaved()
    {
        CampaignSim sim = TestWorld.NewSim();
        Assert.True(sim.State.Recap != null && sim.State.Recap.IsEmpty && sim.State.Recap.Counted == 0 && sim.State.Recap.Credits.Count == 0, "empty, not missing");
        string refused;
        Recaps.Lines lines = Recaps.Text(sim.State);
        Assert.True(lines.Killed == "None yet." && lines.Top == "None yet." && lines.KilledTitle == "Enemy destroyed: 0", "and shown as such");

        CampaignRecap recap = sim.State.Recap;
        CampaignRecap.Add(recap.Kills, CampaignRecap.Key(RecapKind.Aircraft, "MiG-23"), 12);
        CampaignRecap.Add(recap.Losses, CampaignRecap.Key(RecapKind.Ship, "Knox"), 1);
        CampaignRecap.Add(recap.Weapons, "RGM-84 Harpoon", 48);
        CampaignRecap.Add(recap.Credits, CampaignRecap.AirCredit + "VF-84", 7);
        recap.Counted = 5;
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Recap", SavedAt = new DateTime(2026, 10, 9, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId });
        Assert.True(saved.Contains("\"Recap\""), "written");
        CampaignState back = CampaignSave.Read(saved, TestWorld.Campaign, out _, out refused);
        Assert.True(back != null, $"read ({refused})");
        CampaignRecap again = back.Recap;
        Assert.True(again.Kills[CampaignRecap.Key(RecapKind.Aircraft, "MiG-23")] == 12 && again.Losses[CampaignRecap.Key(RecapKind.Ship, "Knox")] == 1
                    && again.Weapons["RGM-84 Harpoon"] == 48 && again.Credits[CampaignRecap.AirCredit + "VF-84"] == 7 && again.Counted == 5, "as it was");
    }
}
