using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.22.1: the fixes after the first public alpha's feedback (release A).
internal static class HotfixTests
{
    // F5: a loadout counts for a role only if it carries what the role needs: the Su-24M's empty "Gun" (named for air
    // superiority) is no fighter loadout, nor a gun-only one an anti-ship or strike loadout.
    public static void AiLoadoutsMustBeArmedForTheirRole()
    {
        var catalog = new FixedCatalog();
        LoadoutSpec L(string name, params (string Ammo, int Count)[] weapons)
        {
            var l = new LoadoutSpec { Name = name };
            foreach (var (ammo, count) in weapons)
                l.Weapons[ammo] = count;
            return l;
        }
        Assert.True(!AirRoles.For(L("Gun"), AirRole.AirSuperiority, catalog), "the Su-24M's empty Gun loadout isn't air superiority");
        Assert.True(!AirRoles.For(L("Gun", ("shell", 200)), AirRole.AirSuperiority, catalog), "nor a gun alone");
        Assert.True(AirRoles.For(L("AirToAir", ("aam", 4)), AirRole.AirSuperiority, catalog), "air-to-air missiles are");
        Assert.True(!AirRoles.For(L("AirToAir", ("aam", 0)), AirRole.AirSuperiority, catalog), "none of them left: not armed");
        Assert.True(!AirRoles.For(L("AntiShip", ("shell", 200)), AirRole.AntiShip, catalog) && AirRoles.For(L("AntiShip", ("asm", 2)), AirRole.AntiShip, catalog),
            "anti-ship needs a weapon that hits ships, not a gun");
        Assert.True(AirRoles.For(L("StrikeHeavy", ("bomb", 12)), AirRole.Strike, catalog) && AirRoles.For(L("Strike", ("tlam", 2)), AirRole.Strike, catalog)
                    && !AirRoles.For(L("Strike", ("aam", 2)), AirRole.Strike, catalog), "strike: bombs or land-attack missiles, not AAMs");
        Assert.True(AirRoles.For(L("ASW", ("mk46", 8)), AirRole.Asw, catalog) && !AirRoles.For(L("ASW", ("aam", 2)), AirRole.Asw, catalog), "ASW needs torpedoes or ASW weapons");
        Assert.True(AirRoles.For(L("Recon"), AirRole.Recon, catalog), "reconnaissance needs nothing");
        Assert.True(!AirRoles.For(L("AirToAir", ("aam", 4)), AirRole.AntiShip, catalog), "and the name still decides the role");
        Assert.True(!AirRoles.For(null, AirRole.Recon, catalog), "no loadout, no role");

        // The game's other kinds, as UnitCatalog.Weapon makes them: sonobuoys and depth charges hunt submarines; rockets
        // (TargetType ASuW, unaimed so Land too) strike; an anti-radar missile (ASuW) is SEAD, an ECM pod (Other) isn't.
        var more = new MoreWeapons(catalog);
        Assert.True(AirRoles.For(L("ASW", ("buoy", 16)), AirRole.Asw, more) && AirRoles.For(L("ASWDepthCharge", ("dc", 4)), AirRole.Asw, more),
            "sonobuoys alone, or depth charges, are an ASW loadout");
        Assert.True(AirRoles.For(L("CAS", ("rocket", 32)), AirRole.Strike, more), "rockets strike");
        Assert.True(AirRoles.For(L("SEAD", ("arm", 2)), AirRole.Sead, more) && !AirRoles.For(L("SEAD", ("ecm", 1), ("aam", 2)), AirRole.Sead, more),
            "SEAD needs a weapon that hits radars, not an ECM pod or AAMs");

        // (1.0.1 d2-loadouts, the optional) An anti-ship mission flies the longest-reaching anti-ship loadout, not the first in the file:
        // bombs (10 nm) first, a missile (60 nm) second: the missile; equals keep the file's order; any other role the first, as before.
        var loadouts = new List<LoadoutSpec> { L("AntiShipBombs", ("bomb", 6)), L("AntiShip", ("asm", 2)), L("AntiShipHeavy", ("asm", 4)) };
        Assert.True(AirRoles.Pick(loadouts, AirRole.AntiShip, catalog)?.Name == "AntiShip", $"the missile, the first of the two equals ({AirRoles.Pick(loadouts, AirRole.AntiShip, catalog)?.Name})");
        Assert.True(AirRoles.Pick(loadouts, AirRole.AntiShip, catalog, l => l.Name != "AntiShip")?.Name == "AntiShipHeavy", "what fits only");
        var fighters = new List<LoadoutSpec> { L("AirToAirShort", ("aa11", 2)), L("AirToAir", ("aam", 4)) };
        Assert.True(AirRoles.Pick(fighters, AirRole.AirSuperiority, catalog)?.Name == "AirToAirShort", "another role: the first, as before");
    }

    // F1: a flight read back from a played battle keeps what the battle read, not what it came in with less the whole battle's
    // burn on station (which a flight gone home at bingo after minutes never flew); a reading above what it came in with is
    // capped there (no free refuel) unless a tanker of ours was in the battle, whose load then pays for what it took.
    public static void AFlightKeepsTheFuelTheBattleRead()
    {
        // Two F/A-18s 150 nm from Atsugi with 1,200 of 1,500 nm, out of a 2-hour battle that read 60 % (900 nm).
        var (sim, fighters, _) = FuelBattleWorld(tankerLoad: null);
        double burnt = 2 * sim.Catalog.Aircraft(fighters.UnitIni).LoiterBurnNmPerHour;
        Assert.True(1200 - burnt < 900, $"(the old charge, {1200 - burnt:0} nm, was below the reading)");
        ApplyRead(sim, fighters, 2, 0.6);
        Assert.True(sim.State.Flights.Contains(fighters) && Math.Abs(fighters.FuelNm - 900) < 1e-6, $"the reading: {fighters.FuelNm:0} nm");

        // Read full, no tanker: what it came in with, no more.
        (sim, fighters, _) = FuelBattleWorld(tankerLoad: null);
        ApplyRead(sim, fighters, 2, 1.0);
        Assert.True(Math.Abs(fighters.FuelNm - 1200) < 1e-6, $"no free refuel: {fighters.FuelNm:0} nm");

        // Read full with a KC-10 of ours in the battle: the 300 nm taken (2 jets x 6 t over 1,500 nm: 2.4 t) come off its load.
        (sim, fighters, Flight tanker) = FuelBattleWorld(tankerLoad: 90);
        ApplyRead(sim, fighters, 2, 1.0);
        Assert.True(Math.Abs(fighters.FuelNm - 1500) < 1e-6 && Math.Abs(tanker.TankerFuelT - (90 - 2.4)) < 1e-6,
            $"refuelled in the battle: {fighters.FuelNm:0} nm, the tanker's load {tanker.TankerFuelT:0.00} t");

        // A tanker with only 1 t left gives what it has: 125 nm.
        (sim, fighters, tanker) = FuelBattleWorld(tankerLoad: 1);
        ApplyRead(sim, fighters, 2, 1.0);
        Assert.True(Math.Abs(fighters.FuelNm - 1325) < 1e-6 && tanker.TankerFuelT < 1e-9, $"as far as its load goes: {fighters.FuelNm:0} nm, {tanker.TankerFuelT:0.00} t left");

        // A tanker shot down later in the battle had given that fuel: kept, whichever comes first in the plan.
        foreach (bool tankerFirst in new[] { false, true })
        {
            (sim, fighters, tanker) = FuelBattleWorld(tankerLoad: 90);
            ApplyRead(sim, fighters, 2, 1.0, tankerFirst, tankerDown: true);
            Assert.True(Math.Abs(fighters.FuelNm - 1500) < 1e-6 && !sim.State.Flights.Contains(tanker),
                $"its fuel given before it went down ({(tankerFirst ? "tanker first" : "fighters first")}): {fighters.FuelNm:0} nm");
        }
    }

    // F1: bingo counts the game's extra burn for what an aircraft carries. (0.22.1 held it in the battle only by what could hurt it,
    // BattleFuel.HoldsBingo; (0.25, battle fixes item 2) nothing holds it now but a weapon coming at it: it leaves at its way home.)
    public static void BingoCountsTheLoad()
    {
        Assert.True(Math.Abs(BattleFuel.BurnFactor(5000, 10000) - 1.5) < 1e-9 && BattleFuel.BurnFactor(0, 10000) == 1 && BattleFuel.BurnFactor(5000, 0) == 1
                    && BattleFuel.BurnFactor(30000, 10000) == BattleFuel.MaxBurnFactor, "the game's 1 + load over empty mass, at most 2");
        var unit = new BattleUnit { Kind = BattleUnitKind.Aircraft, FullFuelNm = 1000, ReserveNm = 80, HomeField = new GeoPoint(30, 140) };
        GeoPoint at = GeoPoint.Offset(new GeoPoint(30, 140), 270, 300);
        Assert.True(!BattleFuel.Bingo(unit, at, 0.40) && BattleFuel.Bingo(unit, at, 0.40, 1.5),
            "300 nm out at 40 % (400 nm): not yet clean, but home at 1.5 times the burn takes 450 nm and the reserve: it goes");
    }

    // Two F/A-18s of Atsugi's squadron 150 nm off with 1,200 of 1,500 nm, and (with `tankerLoad`) a KC-10 of ours beside them.
    private static (CampaignSim Sim, Flight Fighters, Flight Tanker) FuelBattleWorld(double? tankerLoad)
    {
        const string kc10 = "usaf_kc-10";
        CampaignSim sim = TestWorld.NewSim(c => c.tankers[kc10] = new TankerDefinition { fuelT = 90 });
        sim.State.AiSides.Clear();
        GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Base("atsugi")), 135, 150);
        Squadron home = sim.State.Squadrons.First(s => s.BaseId == "atsugi");
        var fighters = new Flight
        {
            Id = sim.State.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at, SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = 1200,
        };
        for (int i = 0; i < 2; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            home.Airframes.Add(airframe);
            fighters.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(fighters);
        Flight tanker = null;
        if (tankerLoad is double load)
        {
            var squadron = new Squadron { Id = sim.State.NextId(), Name = "9th ARS Detachment", SideId = "blue", BaseId = "atsugi" };
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = kc10, Status = AirframeStatus.Airborne };
            squadron.Airframes.Add(airframe);
            sim.State.Squadrons.Add(squadron);
            AircraftSpec spec = sim.Catalog.Aircraft(kc10);
            tanker = new Flight
            {
                Id = sim.State.NextId(), Name = "Shell 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = kc10, LoadoutName = "Default",
                Position = GeoPoint.Offset(at, 270, 20), SpeedKnots = spec.CruiseKnots, FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm, TankerFuelT = load,
            };
            tanker.Airframes.Add(airframe);
            sim.State.Flights.Add(tanker);
        }
        return (sim, fighters, tanker);
    }

    // A played battle of `hours` with the fighters in it (and the tanker, if any: first in the plan with `tankerFirst`, shot
    // down with `tankerDown`), the fighters read back at `share`.
    private static void ApplyRead(CampaignSim sim, Flight fighters, double hours, double share, bool tankerFirst = false, bool tankerDown = false)
    {
        var engagement = new Engagement { Id = sim.State.NextId(), Point = fighters.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.AddRange(tankerFirst ? sim.State.Flights.Where(f => f != fighters).Append(fighters) : sim.State.Flights);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        var fuel = plan.Units.Where(u => u.Flight == fighters).ToDictionary(u => u.Tag, u => new FlightExit { FuelShare = share });
        var destroyed = new System.Collections.Generic.HashSet<string>(tankerDown ? plan.Units.Where(u => u.Tanker).Select(u => u.Tag) : Enumerable.Empty<string>());
        sim.Battles.Apply(plan, destroyed, hours, flights: fuel);
    }

    // U12: one verdict on leaving a battle, the exit's (Settle) and the debrief's Exit question alike: free after the first half hour
    // with no enemy within 40 nm (0.23: within it, none within 110 nm), or at once with the enemy gone; else it says what holds
    // us (the nearest pair, how far, the minutes of the first half hour left).
    public static void LeavingABattleHasOneVerdict()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 997, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        GeoPoint ourFirst = plan.Units.First(u => u.SideId == "blue").Position;
        System.Collections.Generic.Dictionary<string, GeoPoint> At(double enemyNm) =>
            plan.Units.ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(ourFirst, 90, enemyNm));
        var none = new System.Collections.Generic.HashSet<string>();
        // (0.23) What the battle reads back as it is left, `hours` in.
        // (B2b: `enemyAircraft`, the enemy's aircraft in flight that aren't campaign units, each a Yak-38 of no carrier here with two
        // bombs: the helicopter below too, though since 0.22.1 no helicopter is read, AircraftCounts.)
        BattleExit.Readback Read(double hours, System.Collections.Generic.Dictionary<string, GeoPoint> alive, System.Collections.Generic.ICollection<string> destroyed = null,
                                 System.Collections.Generic.List<GeoPoint> enemyAircraft = null, System.Collections.Generic.ICollection<string> contacts = null) =>
            new BattleExit.Readback { Hours = hours, Alive = alive, Destroyed = destroyed ?? none, Contacts = contacts,
                                      EnemyAircraft = enemyAircraft?.Select(p => new BattleExit.Airborne { Position = p, UnitIni = "sov_yak-38",
                                                                                                             Weapons = new System.Collections.Generic.Dictionary<string, int> { ["bomb"] = 2 } }).ToList() };

        // ((1.0.1 package 5, item 18: only what's close fights on) 12 min in, 80 nm off: free now (was held within 110 nm).)
        BattleExit.LeaveVerdict early = BattleExit.Verdict(plan, Read(0.2, At(80)));
        Assert.True(early.Free && early.Early && !early.InReach && early.WithinNm == BattleExit.ReachNm && System.Math.Abs(early.EarlyMinutesLeft - 18) < 1e-6,
                    $"12 min in, enemy 80 nm off: free, 18 min left ({early.EarlyMinutesLeft:0.0})");
        BattleExit.LeaveVerdict free = BattleExit.Verdict(plan, Read(1, At(80)));
        Assert.True(free.Free && !free.Early && !free.EnemyGone && free.Nm > 40, $"an hour in, enemy 80 nm off: free ({free.Nm:0} nm)");
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Read(1, At(25)));
        Assert.True(!held.Free && held.InReach && held.Nm <= 25 && held.EnemyTag != null && plan.Units.Single(u => u.Tag == held.EnemyTag).SideId == "red"
                    && plan.Units.Single(u => u.Tag == held.OurTag).SideId == "blue", $"enemy 25 nm off: held, by {held.EnemyTag} {held.Nm:0} nm from {held.OurTag}");

        // The nearest pair, worked out here on its own: every unit of ours against every enemy (no land units in this battle).
        var at25 = At(25);
        double nearest = plan.Units.Where(u => u.SideId == "blue").Min(o => plan.Units.Where(u => u.SideId == "red").Min(e => GeoPoint.DistanceNm(at25[o.Tag], at25[e.Tag])));
        Assert.True(System.Math.Abs(held.Nm.Value - nearest) < 1e-9, $"the nearest pair: {held.Nm:0.00} nm, {nearest:0.00} worked out");

        // Settle goes by it: free, nothing settled; held, those in reach fight one round (0.23), its text from that distance once
        // that enemy is held (a contact).
        Assert.True(BattleExit.Settle(plan, Read(1, At(80)), sim.Catalog).Settled == null, "free: left as it is");
        var red = new System.Collections.Generic.HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        Assert.True(BattleExit.Settle(plan, Read(1, at25, contacts: red), sim.Catalog).Settled == $"withdrew under fire: {held.OursFighting} of ours fought one round at {nearest:0} nm",
                    "held: those in reach fought one round");

        // Every enemy sunk, a helicopter of its sunk carrier (no campaign unit) still 15 nm from us: nothing of the enemy left to
        // settle, so free, as Settle has it (the findings' Ka-27 off the sunk Kiev). (B2b: read as an aircraft in flight, armed,
        // it is still free: nothing of the enemy is left, whatever is in the air.)
        var enemies = new System.Collections.Generic.HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        var oursOnly = At(25).Where(a => !enemies.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value);
        var helicopter = new System.Collections.Generic.List<GeoPoint> { GeoPoint.Offset(ourFirst, 180, 15) };
        BattleExit.LeaveVerdict sunk = BattleExit.Verdict(plan, Read(1, oursOnly, enemies, helicopter));
        Assert.True(sunk.Free && sunk.EnemyGone, "every enemy sunk: free, its homeless helicopter nearby or not");
        Assert.True(BattleExit.Settle(plan, Read(1, oursOnly, enemies, helicopter), sim.Catalog).Settled == null, "and Settle agrees");

        // The enemy drawn off farther than it started (its field's sorties came from 459 nm), early: gone, free at once; but not
        // with one of its aircraft that isn't a campaign unit (a carrier's strike) 20 nm from us (0.22: that was escaped).
        BattleExit.LeaveVerdict gone = BattleExit.Verdict(plan, Read(0.1, At(520)));
        Assert.True(gone.Free && gone.EnemyGone, "the enemy drawn off: free, however early");
        var strike = new System.Collections.Generic.List<GeoPoint> { GeoPoint.Offset(ourFirst, 0, 20) };
        BattleExit.LeaveVerdict struck = BattleExit.Verdict(plan, Read(0.1, At(520), enemyAircraft: strike));
        Assert.True(!struck.Free && !struck.EnemyGone && struck.EnemyTag == null && struck.Nm <= 20, $"its strike 20 nm out: held ({struck.Nm:0} nm, an aircraft)");
        // (0.23: Settle resolved the rest against its units 520 nm off. Only the units in reach of each other fight now; B2a held
        // the leave by the strike and fought nothing; B2b: only the strike is resolved, as itself, against ours within 110 nm of it,
        // from its band down, not its ships.)
        BattleExit.Result left = BattleExit.Settle(plan, Read(0.1, At(520), enemyAircraft: strike), sim.Catalog);
        var touched = new System.Collections.Generic.HashSet<string>(left.Fired.Keys.Concat(left.Destroyed).Concat(left.Damage.Keys));
        Assert.True(left.Settled == $"left after 6 min: {struck.OursFighting} of ours fought on" && struck.AircraftFighting == 1 && left.Hours > 0.1,
                    $"and Settle fights the strike ({left.Settled}, {left.Hours:0.00} h)");
        Assert.True(touched.Count > 0 && !touched.Overlaps(red), $"our ships fought it, its ships 520 nm off didn't ({string.Join(", ", touched)})");
    }

    // F11: flights armed at a base and held for launch (READY in AIR OPS): one notice for the base, pausing by its own box;
    // the AI's never; aircraft back from maintenance a panel line a base.
    public static void FlightsArmedAndWaitingAreTold()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: false, out _);
        sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 2", launchWhenReady: false, out _);
        Squadron red = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => a.Status == AirframeStatus.Ready));
        PendingFlight theirs = sim.Air.Prepare(red, red.Airframes.First(a => a.Status == AirframeStatus.Ready).UnitIni, "AirToAir", 1, "Red 1", launchWhenReady: false, out string why);
        Assert.True(theirs != null, $"(an AI flight held for launch too: {why})");
        int before = sim.State.Feed.Count, messages = sim.State.Messages.Count;
        sim.Advance(sim.State.Now.AddMinutes(20));
        var told = sim.State.Feed.Skip(before).Where(m => m.FlightReady).ToList();
        Assert.True(told.Count == 1 && told[0].Level == MessageLevel.Notice && told[0].Text.Contains("Eagle 1") && told[0].Text.Contains("Eagle 2")
                    && told[0].Text.Contains("waiting to launch"), $"one notice for the base, both flights: {string.Join(" | ", told.Select(m => m.Text))}");
        Assert.True(!sim.State.Messages.Skip(messages).Any(m => m.FlightReady && m.SideId != "blue") && !told[0].Text.Contains("Red 1"), "none for the AI's");
        Assert.True(told[0].Text.Contains("Eagle 1 (2 ") && told[0].Text.Contains(" and Eagle 2 ("), $"in prose: {told[0].Text}");
        // (The airwing launched and ready is a small pop-up) A toast that never pauses, whatever the boxes.
        Assert.True(!new PauseChoices().Pauses(told[0]) && !new PauseChoices { Air = true, Alerts = true }.Pauses(told[0]), "a toast, never a pause");
        sim.Advance(sim.State.Now.AddMinutes(20));
        Assert.True(!sim.State.Feed.Skip(before).Any(m => m.FlightReady && m != told[0]), "told once, not again while it waits");
    }

    // F12: the player's aircraft sent from a field into a battle head for the contact (up to 60 nm on the way), not hold over
    // their field.
    public static void FieldSortiesHeadForTheContact()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 996, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        GeoPoint field = sim.State.Position(sim.State.Base(eagles.BaseId));
        var sortie = plan.Units.Where(u => u.Squadron == eagles && u.Flight == null).ToList();
        Assert.True(sortie.Count == 2 && sortie.All(u => u.Waypoint is GeoPoint w
                    && GeoPoint.DistanceNm(w, engagement.Point) < GeoPoint.DistanceNm(field, engagement.Point) - 1
                    && GeoPoint.DistanceNm(field, w) <= 60.5), "each heads for the contact, up to 60 nm on");

        // A contact 30 nm off its field: the waypoint is the contact itself.
        var near = new Engagement { Id = 995, Point = GeoPoint.Offset(field, 90, 30), PlayerSideId = "blue", EnemySideId = "red" };
        var nearDeployment = new Deployment();
        nearDeployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan nearPlan = sim.Battles.Plan(near, nearDeployment);
        Assert.True(nearPlan.Units.Where(u => u.Squadron == eagles && u.Flight == null).All(u => u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, near.Point) < 0.5),
            "a contact within 60 nm: the waypoint on it");
    }

    // No red airlift unless the campaign asks for it (enemyAirlifts; Pacific 1985 doesn't): no fleets at the
    // enemy's depots, no airlift flown in two days; the player's fleets as ever.
    public static void NoEnemyAirliftUnlessTheCampaignSaysSo()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.enemyAirlifts = false;
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.Base("vladivostok").depot = true;
            c.Base("knevichi").port = "vladivostok";
        });
        Assert.True(!sim.State.Squadrons.Any(s => s.AirliftOf != null && s.SideId == "red"), "no enemy airlift fleet");
        Assert.True(sim.State.Squadrons.Any(s => s.AirliftOf != null && s.SideId == "blue"), "the player's, as ever");
        sim.Advance(sim.State.Now.AddDays(3));
        Assert.True(!sim.State.Flights.Any(f => f.Airlift != null && f.SideId == "red") && !sim.State.PendingFlights.Any(p => p.Airlift != null),
            "no enemy airlift flown");
        Assert.True(TestWorld.NewSim().State.Definition.enemyAirlifts, "(the test campaign keeps its airlifts, for the airlift tests)");
    }

    // A group with a carrier makes contact at 120 nm (either side's, CVS too), not against a submarine group.
    public static void CarriersMakeContactAt120()
    {
        // (0.23: the nearest start is 60 nm, no longer the waters' own: AiInBattleTests.ACarrierPairStarts60To120NmOff.)
        Assert.True(ContactRanges.Coastal.WithCarrier().ContactNm == 120 && ContactRanges.OpenSea.WithCarrier().ContactNm == 120
                    && ContactRanges.Coastal.WithCarrier().CloseMinNm == ContactRanges.CarrierCloseMinNm, "120 nm wherever the waters; no nearer start than 60 nm");
        Assert.True(ContactRanges.OpenSea.WithSubmarine().WithCarrier().ContactNm == ContactRanges.SubmarineContactNm, "not against a submarine");

        GeoPoint at = new GeoPoint(25, 135);
        CampaignSim sim = null;
        TaskForce AtSea(string name, GeoPoint position)
        {
            TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
            sim.Orders.Sortie(group);
            group.Position = position;
            group.Route.Clear();
            return group;
        }
        Engagement Meet(string ours, string theirs, double nm, Action redCarrier = null)
        {
            sim = TestWorld.NewSim();
            sim.State.Definition.fogOfWar = false;
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            AtSea(ours, at);
            AtSea(theirs, GeoPoint.Offset(at, 90, nm));
            redCarrier?.Invoke();
            return sim.Battles.Detect();
        }
        // ((1.0.4 contact rings, S1: "A carrier group with none of her aircraft in the air uses the surface rows"; S6.1: against a submarine a
        // group's own ring) Re-pinned to the rings: the US carrier group on Far, 110 nm with no aircraft up, 130 with one; DESRON 15 and the East
        // Sea Fleet on Medium, 80; the contact distance the ring's.)
        const string Destroyers = "East Sea Fleet Destroyer Flotilla";
        Assert.True(Meet("CVBG Kitty Hawk", Destroyers, 120) == null, "a carrier group 120 nm off, no aircraft of hers up: none (110)");
        Engagement carrier = Meet("CVBG Kitty Hawk", Destroyers, 120, () =>
        {
            TaskForce hawk = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
            Hull deck = hawk.Ships.First(h => sim.Catalog.Ship(h.UnitIni).HasRole("Carrier"));
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
            var up = new Flight { Id = sim.State.NextId(), Name = "Deck 1", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir",
                                  Position = GeoPoint.Offset(at, 270, 30), SpeedKnots = 450, FuelNm = 1500, MaxFuelNm = 1500, CarrierHullId = deck.Id };
            up.Airframes.Add(wing.Airframes[0]);
            wing.Airframes[0].Status = AirframeStatus.Airborne;
            sim.State.Flights.Add(up);
        });
        Assert.True(carrier != null && carrier.Ranges.ContactNm == 130 && carrier.RingNm == 130, $"an aircraft of hers up, 120 nm off: contact at her 130 ({carrier?.Ranges.ContactNm} nm)");
        Assert.True(Meet("DESRON 15", Destroyers, 110) == null, "a destroyer squadron 110 nm off in open sea: none (80 nm)");
        Assert.True(Meet("DESRON 15", Destroyers, 75) != null, "(75 nm: contact)");
        Assert.True(Meet("ARG Tarawa", Destroyers, 105) != null, "a CVS (the Tarawa, Landing,CVS) counts as a US carrier group: Far, 110");
        Assert.True(Meet("DESRON 15", "Minsk Group", 105, () => sim.State.TaskForces.First(t => t.Name == "Minsk Group").Ships[0].UnitIni = "wp_cv_test") != null,
            "the enemy's carrier too (Far, 110)");
        Assert.True(Meet("CVBG Kitty Hawk", "East Sea Fleet Submarine Flotilla", 115) == null && Meet("CVBG Kitty Hawk", "East Sea Fleet Submarine Flotilla", 100) != null,
            "a submarine group: the carrier group's own ring (S6.1), 110");

        // In a carrier's contact only what is inside its must-fight area (110 nm of the stretch between the two) is drawn in: not a submarine group
        // 120 nm the other side of her, not a destroyer squadron 115 nm beyond the destroyers.
        Engagement chained = Meet("CVBG Kitty Hawk", Destroyers, 105, () =>
        {
            AtSea("East Sea Fleet Submarine Flotilla", GeoPoint.Offset(at, 270, 120));
            AtSea("DESRON 15", GeoPoint.Offset(at, 90, 220));
        });
        Assert.True(chained != null && chained.Contacts.Count == 2, $"only the carrier and the destroyers ({string.Join(", ", chained?.Contacts.Select(m => m.Name) ?? new string[0])})");

        // A flight keeps the waters' range (100 nm in open sea): 115 nm from an enemy carrier group (110), none.
        Meet("DESRON 15", "Minsk Group", 300, () => sim.State.TaskForces.First(t => t.Name == "Minsk Group").Ships[0].UnitIni = "wp_cv_test");
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Eagle 1", SideId = "blue", Nation = "US", SquadronId = eagles.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir",
            Position = GeoPoint.Offset(at, 90, 185), SpeedKnots = 450, FuelNm = 1500, MaxFuelNm = 1500,
        };
        flight.Airframes.Add(eagles.Airframes[0]);
        eagles.Airframes[0].Status = AirframeStatus.Airborne;
        flight.Route.Add(new RoutePoint { Point = GeoPoint.Offset(at, 90, 400), IsWaypoint = true });
        sim.State.Flights.Add(flight);
        Assert.True(sim.Battles.Detect() == null, "a flight 115 nm from an enemy carrier: none");
    }

    // An enemy flight passing by (a strike at a base, a scout, a ferry) makes no contact with our ships, nor
    // joins a battle it isn't in; a strike at the group does, and a fighter joins.
    public static void EnemyFlightsPassingByMakeNoContactWithShips()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(25, 135);
        desron.Route.Clear();
        Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
        var raid = new Flight
        {
            Id = sim.State.NextId(), Name = "Raid 1", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "StrikeHeavy",
            Position = GeoPoint.Offset(desron.Position, 0, 40), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
        };
        foreach (Airframe a in badgers.Airframes.Take(4))
        {
            a.Status = AirframeStatus.Airborne;
            raid.Airframes.Add(a);
        }
        raid.Route.Add(new RoutePoint { Point = GeoPoint.Offset(desron.Position, 0, 300), IsWaypoint = true });
        sim.State.Flights.Add(raid);
        var task = new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.StrikeBase, MoverId = raid.Id, BaseId = "yokosuka" };
        sim.AI.Memory("red").Tasks.Add(task);
        foreach (AirMission passing in new[] { AirMission.StrikeBase, AirMission.Search, AirMission.Ferry })
        {
            task.Mission = passing;
            Assert.True(sim.Battles.Detect() == null, $"{passing} 40 nm from our ships: no contact");
        }

        task.Mission = AirMission.Strike;
        task.TargetId = desron.Id;
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact?.Contacts.Contains(raid) == true, "a strike at them: contact");

        // Who joins a battle it isn't in: not a strike at another group, nor one passing by; a fighter does. ((0.25) Beyond
        // Battles.AlwaysJoinNm: within it, every one joins.)
        contact.Contacts.Remove(raid);
        GeoPoint near = raid.Position;
        raid.Position = GeoPoint.Offset(contact.Point, 0, 150);
        task.TargetId = -1;
        Assert.True(!sim.Battles.InReach(contact, "red").Contains(raid), "a strike at another group doesn't join");
        task.Mission = AirMission.StrikeBase;
        Assert.True(!sim.Battles.InReach(contact, "red").Contains(raid), "a strike at a base doesn't join");
        // ((1.0.4 contact rings, S4: "An enemy flight beyond the must-fight ring, within 250 nm: only when this fight is its own mission
        // (intercepting, covering this group, striking it)") A fighter on CAP over a point no longer joins; one intercepting ours in it does.)
        task.Mission = AirMission.Cap;
        Assert.True(!sim.Battles.InReach(contact, "red").Contains(raid), "a fighter on CAP over a point: stays out");
        task.Mission = AirMission.Intercept;
        task.TargetId = desron.Id;
        Assert.True(sim.Battles.InReach(contact, "red").Contains(raid), "a fighter intercepting our group in it joins");
        task.Mission = AirMission.Strike;
        task.TargetId = desron.Id;
        Assert.True(sim.Battles.InReach(contact, "red").Contains(raid), "a strike at a group in the contact joins");

        // A strike at a convoy of ours that may join the battle (kept out of the contact itself) joins too.
        TaskForce convoy = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(convoy);
        convoy.Convoy = new Convoy { FromBaseId = "maizuru", ToBaseId = "maizuru", Ships = convoy.Ships.Count };
        convoy.Position = GeoPoint.Offset(desron.Position, 180, 30);
        convoy.Route.Clear();
        task.TargetId = convoy.Id;
        Assert.True(!contact.Contacts.Contains(convoy) && sim.Battles.InReach(contact, "blue").Contains(convoy), "(our convoy is offered, not in the contact)");
        Assert.True(sim.Battles.InReach(contact, "red").Contains(raid), "a strike at our convoy offered joins");

        // ((0.25: all contact within 100 nm joins; (1.0.4 contact rings, S4) the must-fight area of the ring that opened it in place
        // of the 100 nm core) Inside it, a strike at a base joins all the same.)
        raid.Position = near;
        task.Mission = AirMission.StrikeBase;
        Assert.True(Battles.MustFight(contact, raid.Position) && sim.Battles.InReach(contact, "red").Contains(raid),
                    "inside the must-fight area: a strike at a base joins too");
    }

    // Carriers lead: in a battle an enemy group's carrier leads it, so the game flies its aircraft (a CVS
    // only flies when it leads); its escorts on the default 2 nm screen round it. A group led by its carrier already keeps its
    // stations; the campaign's order is untouched.
    public static void EnemyCarriersLeadTheirGroupInBattle()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Definition.fogOfWar = false;
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        GeoPoint at = new GeoPoint(25, 135);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        foreach (TaskForce t in new[] { desron, frunze })
        {
            sim.Orders.Sortie(t);
            t.Route.Clear();
        }
        desron.Position = at;
        frunze.Position = GeoPoint.Offset(at, 90, 60);
        Hull carrier = frunze.Ships[2];
        carrier.UnitIni = "wp_lha_test";   // (the test catalogue's CVS: Landing,CVS)
        Hull submarine = frunze.Ships[3];
        submarine.UnitIni = "wp_ss_test";
        frunze.Stations[frunze.Ships[1].Id] = new Station { Right = 6, Ahead = 0 };
        List<Hull> campaignOrder = frunze.Ships.ToList();
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.Contacts.Contains(frunze), "(the contact)");
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        List<BattleUnit> group = plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).ToList();
        Assert.True(group.Count == 4 && group[0].Hull == carrier && group.Select(u => u.Hull).Distinct().Count() == 4, "the carrier leads, every ship once");
        Assert.True(plan.Units.IndexOf(group[0]) < plan.Units.IndexOf(group[1]), "written first in its formation");
        List<BattleUnit> escorts = group.Skip(1).Where(u => u.Hull != submarine).ToList();
        Assert.True(escorts.Count == 2 && escorts.All(u => u.Station is Station s && Math.Abs(Math.Sqrt(s.Right * s.Right + s.Ahead * s.Ahead) - Formations.ScreenNm) < 0.01
                                                          && GeoPoint.DistanceNm(u.Position, group[0].Position) <= Formations.ScreenNm + 0.1)
                    && escorts.Select(u => u.Station).SequenceEqual(new Station?[] { Formations.Default(1, 3), Formations.Default(2, 3) }), "its surface escorts on the 2 nm screen round it");
        Assert.True(escorts.All(u => u.Waypoint == null), "its escorts follow it (no waypoint of their own)");
        Assert.True(group.Single(u => u.Hull == submarine).Station.Equals(Formations.StationOf(frunze, 3)), "the submarine on its own station");
        Assert.True(frunze.Ships.SequenceEqual(campaignOrder) && frunze.Stations.ContainsKey(frunze.Ships[1].Id), "the campaign's order and stations untouched");

        // A carrier already in the lead: the group as it is, its stations kept.
        frunze.Ships.Remove(carrier);
        frunze.Ships.Insert(0, carrier);
        plan = sim.Battles.Plan(contact, deployment);
        group = plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).ToList();
        Assert.True(group.Select(u => u.Hull).SequenceEqual(frunze.Ships) && group.First(u => u.Hull == campaignOrder[1]).Station?.Right == 6, "led by its carrier already: as it is");
    }

    // The test catalogue with the weapon kinds it lacks (F5's test).
    private sealed class MoreWeapons : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        public MoreWeapons(IUnitCatalog inner) => _inner = inner;

        public WeaponSpec Weapon(string ammo) => ammo switch
        {
            "buoy" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Sonobuoy },
            "dc" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.AntiSubmarine, Asw = true },
            "rocket" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Rocket, Asuw = true, Land = true },
            "arm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Asuw = true, AirLaunched = true },
            "ecm" => new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Other },
            _ => _inner.Weapon(ammo),
        };

        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public ShipSpec Ship(string unitIni) => _inner.Ship(unitIni);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    // U2: reports waiting are shown oldest first, the player's only, and a shown one never again.
    public static void UnseenReportsComeOldestFirst()
    {
        CampaignSim sim = TestWorld.NewSim();
        DateTime now = sim.State.Now;
        sim.State.Reports.Add(new BattleReport { Where = "first", At = now, PlayerSideId = "blue" });
        sim.State.Reports.Add(new BattleReport { Where = "theirs", At = now.AddMinutes(5), PlayerSideId = "red" });
        sim.State.Reports.Add(new BattleReport { Where = "seen", At = now.AddMinutes(10), PlayerSideId = "blue", Seen = true });
        sim.State.Reports.Add(new BattleReport { Where = "third", At = now.AddMinutes(30), PlayerSideId = "blue" });
        // (Made after the third but earlier in time: a battle's report is made when the battle is left.)
        sim.State.Reports.Add(new BattleReport { Where = "second", At = now.AddMinutes(20), PlayerSideId = "blue" });

        var unseen = sim.State.UnseenReports("blue");
        Assert.True(unseen.Select(r => r.Where).SequenceEqual(new[] { "first", "second", "third" }), $"oldest first, ours only: {string.Join(", ", unseen.Select(r => r.Where))}");
        unseen[0].Seen = true;
        Assert.True(sim.State.UnseenReports("blue").First().Where == "second", "the next one once the first is shown");
    }

    // F2: a route line across the date line is counted on from its first point, each point from the one before, so it is
    // drawn the short way: from Pearl Harbor (202, the game's -158) west to Yokosuka, east from Guam to Pearl.
    public static void RouteLinesCrossTheDateLineTheShortWay()
    {
        var pearl = new GeoPoint(21.35, 202.05);
        var midway = new GeoPoint(28.2, 182.6);
        var yokosuka = new GeoPoint(35.29, 139.67);
        var lons = RouteLine.Longitudes(pearl, new[] { midway, yokosuka });
        Assert.True(Math.Abs(lons[0] - (182.6 - 360)) < 1e-9 && Math.Abs(lons[1] - (139.67 - 360)) < 1e-9,
            $"from Pearl (-157.95): Midway at -177.4, Yokosuka at -220.33 (west across 180), got {string.Join(", ", lons)}");
        Assert.True(lons.Zip(lons.Skip(1), (a, b) => Math.Abs(a - b)).All(d => d < 180) && Math.Abs(lons[0] - GeoPoint.Lon180(pearl.Lon)) < 180,
            "no leg jumps a turn");

        // From Guam (144.65, already in -180..180) east to Pearl: 202.05, not -157.95 round the world.
        var guam = new GeoPoint(13.44, 144.65);
        Assert.True(Math.Abs(RouteLine.LonAlong(guam, pearl) - 202.05) < 1e-9, $"Guam to Pearl drawn east: {RouteLine.LonAlong(guam, pearl)}");
        // The same point given in another turn (-157.95) comes out the same.
        Assert.True(Math.Abs(RouteLine.LonAlong(guam, new GeoPoint(21.35, -157.95)) - 202.05) < 1e-9, "whatever turn the point is given in");

        // The turn a group is drawn in changes as it crosses 180°, so its line is rebuilt then.
        Assert.True(RouteLine.Turn(new GeoPoint(30, 179.5)) == 0 && RouteLine.Turn(new GeoPoint(30, 180.5)) == -1, "the turn changes at 180°");
        Assert.True(RouteLine.Turn(new GeoPoint(30, -170)) == 0, "a longitude already in -180..180 is turn 0");
        Assert.True(RouteLine.Turn(new GeoPoint(30, 180)) == 0 && RouteLine.Turn(new GeoPoint(30, -180)) == 0, "exactly 180 stays in its turn (as the game's WrapAngle)");

        // A route that goes out east past 180° and comes back west stays one line.
        var back = RouteLine.Longitudes(guam, new[] { new GeoPoint(20, 190), new GeoPoint(25, 205), new GeoPoint(30, 170) });
        Assert.True(back.SequenceEqual(new[] { 190.0, 205.0, 170.0 }), $"out and back across 180°: {string.Join(", ", back)}");
        var fromPearl = RouteLine.Longitudes(pearl, new[] { new GeoPoint(20, 190), new GeoPoint(25, 205), new GeoPoint(30, 170) });
        Assert.True(fromPearl.Zip(new[] { -170.0, -155.0, -190.0 }, (a, b) => Math.Abs(a - b)).All(d => d < 1e-9),
            $"the same from Pearl (-157.95): {string.Join(", ", fromPearl)}");

        // Over the whole theatre (90E-150W, continuous 90..210) the same as 0.22's fixed shift (from's game longitude less its
        // own), which was right in the theatre's frame: only the constructor's wrap was wrong.
        for (double a = 90; a <= 210; a += 5)
            for (double b = 90; b <= 210; b += 5)
            {
                var from = new GeoPoint(0, a);
                double old = b + (GeoPoint.Lon180(a) - a);
                Assert.True(Math.Abs(RouteLine.LonAlong(from, new GeoPoint(0, b)) - old) < 1e-9, $"from {a} to {b}: {RouteLine.LonAlong(from, new GeoPoint(0, b))}, 0.22 gave {old}");
            }
    }
}
